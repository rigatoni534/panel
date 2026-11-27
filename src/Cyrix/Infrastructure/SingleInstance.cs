using System.IO.Pipes;

namespace Cyrix.Infrastructure;

public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\Cyrix.Instance";
    private const string PipeName = "Cyrix.Ipc";

    private readonly Mutex _mutex;
    private readonly bool _ownsMutex;
    private readonly CancellationTokenSource _cts = new();

    public bool IsFirstInstance { get; }

    public event Action<string>? CommandReceived;

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsFirstInstance = createdNew;
        _ownsMutex = createdNew;

        if (createdNew)
        {
            _ = ListenAsync(_cts.Token);
        }
    }

    public static bool TrySend(string command, int timeoutMilliseconds = 2500)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeoutMilliseconds);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(command);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync(token);
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                var line = await reader.ReadLineAsync(token);

                if (!string.IsNullOrWhiteSpace(line))
                {
                    CommandReceived?.Invoke(line.Trim());
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warn($"IPC listener stopped: {ex.Message}");
                try
                {
                    await Task.Delay(250, token);
                }
                catch
                {
                    break;
                }
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();

        if (_ownsMutex)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Ignore.
            }
        }

        _mutex.Dispose();
        _cts.Dispose();
    }
}
