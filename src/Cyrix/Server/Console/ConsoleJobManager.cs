using System.Diagnostics;
using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Server.Console;

public sealed class ConsoleJob
{
    private readonly object _gate = new();
    private readonly List<ConsoleEvent> _events = new();
    private readonly List<Action<ConsoleEvent>> _subscribers = new();
    private Process? _process;
    private long _sequence;
    private int _characters;
    private bool _truncated;

    internal ConsoleJob(string shell, string command)
    {
        Shell = shell;
        Command = command;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];

    public string Shell { get; }

    public string Command { get; }

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    public string Status { get; private set; } = "running";

    public int? ExitCode { get; private set; }

    public ConsoleJobInfo Info
    {
        get
        {
            lock (_gate)
            {
                return new ConsoleJobInfo
                {
                    Id = Id,
                    Shell = Shell,
                    Command = Command,
                    Status = Status,
                    ExitCode = ExitCode,
                    StartedAt = StartedAt,
                };
            }
        }
    }

    internal void Attach(Process process) => _process = process;

    internal void MarkStopped()
    {
        lock (_gate)
        {
            Status = "stopped";
        }
    }

    internal void Kill()
    {
        try
        {
            _process?.Kill(entireProcessTree: true);
        }
        catch
        {
            // The process may already be gone.
        }
    }

    internal void Append(string text)
    {
        lock (_gate)
        {
            if (_truncated)
            {
                return;
            }

            _characters += text.Length + 1;
            if (_characters > 1_000_000)
            {
                _truncated = true;
                EmitLocked(new ConsoleEvent { Type = "output", Text = "[output truncated]" });
                return;
            }

            EmitLocked(new ConsoleEvent { Type = "output", Text = text });
        }
    }

    internal void Complete(int? exitCode, bool stopped)
    {
        lock (_gate)
        {
            Status = stopped ? "stopped" : "exited";
            ExitCode = exitCode;
            EmitLocked(new ConsoleEvent { Type = "exit", Status = Status, ExitCode = exitCode });
        }
    }

    internal void Emit(ConsoleEvent consoleEvent)
    {
        lock (_gate)
        {
            EmitLocked(consoleEvent);
        }
    }

    private void EmitLocked(ConsoleEvent consoleEvent)
    {
        consoleEvent.JobId = Id;
        consoleEvent.Seq = ++_sequence;
        _events.Add(consoleEvent);

        foreach (var subscriber in _subscribers.ToArray())
        {
            try
            {
                subscriber(consoleEvent);
            }
            catch
            {
                // A dead WebSocket must not stop the job.
            }
        }
    }

    public IReadOnlyList<ConsoleEvent> Since(long sequence)
    {
        lock (_gate)
        {
            return _events.Where(item => item.Seq > sequence).ToList();
        }
    }

    public IDisposable Subscribe(Action<ConsoleEvent> handler)
    {
        lock (_gate)
        {
            _subscribers.Add(handler);
        }

        return new Subscription(this, handler);
    }

    private sealed class Subscription : IDisposable
    {
        private readonly ConsoleJob _job;
        private Action<ConsoleEvent>? _handler;

        public Subscription(ConsoleJob job, Action<ConsoleEvent> handler)
        {
            _job = job;
            _handler = handler;
        }

        public void Dispose()
        {
            var handler = _handler;
            _handler = null;
            if (handler is not null)
            {
                lock (_job._gate)
                {
                    _job._subscribers.Remove(handler);
                }
            }
        }
    }
}

public sealed class ConsoleJobManager : IDisposable
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, ConsoleJob> _jobs = new();

    public ConsoleJobInfo Start(string shell, string command) => StartJob(shell, command).Info;

    public ConsoleJob StartJob(string shell, string command)
    {
        var normalized = string.Equals(shell, "powershell", StringComparison.OrdinalIgnoreCase) ? "powershell" : "cmd";
        var job = new ConsoleJob(normalized, command);
        _jobs[job.Id] = job;

        var info = new ProcessStartInfo
        {
            FileName = normalized == "powershell" ? "powershell.exe" : "cmd.exe",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };

        if (normalized == "powershell")
        {
            info.ArgumentList.Add("-NoLogo");
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-NonInteractive");
            info.ArgumentList.Add("-Command");
            info.ArgumentList.Add("[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; " + command);
        }
        else
        {
            info.ArgumentList.Add("/d");
            info.ArgumentList.Add("/s");
            info.ArgumentList.Add("/c");
            info.ArgumentList.Add("chcp 65001>nul & " + command);
        }

        var process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                job.Append(args.Data);
            }
        };
        process.ErrorDataReceived += (_, args) =>
        {
            if (args.Data is not null)
            {
                job.Append(args.Data);
            }
        };
        process.Exited += (_, _) =>
        {
            int? exitCode = null;
            try
            {
                exitCode = process.ExitCode;
            }
            catch
            {
                // Exit code is best effort.
            }

            job.Complete(exitCode, job.Status == "stopped");
            process.Dispose();
        };

        job.Attach(process);

        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch (Exception ex)
        {
            job.Append($"Cyrix could not start {info.FileName}: {ex.Message}");
            job.Complete(null, stopped: false);
        }

        return job;
    }

    public IReadOnlyList<ConsoleJobInfo> List() =>
        _jobs.Values.OrderByDescending(job => job.StartedAt).Select(job => job.Info).ToList();

    public ConsoleJob? Find(string jobId) => _jobs.TryGetValue(jobId, out var job) ? job : null;

    public bool Stop(string jobId)
    {
        if (!_jobs.TryGetValue(jobId, out var job))
        {
            return false;
        }

        job.MarkStopped();
        job.Kill();
        return true;
    }

    public void Dispose()
    {
        foreach (var job in _jobs.Values)
        {
            job.MarkStopped();
            job.Kill();
        }
    }
}
