using System.Diagnostics;
using Cyrix.Shared;

namespace Cyrix.Server;

public static class ProcessProbe
{
    public static IReadOnlyList<ProcessSnapshot> List()
    {
        var items = new List<ProcessSnapshot>();

        foreach (var process in Process.GetProcesses())
        {
            try
            {
                items.Add(new ProcessSnapshot
                {
                    Pid = process.Id,
                    Name = process.ProcessName,
                    MemoryBytes = process.WorkingSet64,
                    Threads = process.Threads.Count,
                    StartedAt = StartTime(process),
                    Responding = process.Responding,
                });
            }
            catch
            {
                // Protected and short-lived processes cannot always be inspected.
            }
            finally
            {
                process.Dispose();
            }
        }

        return items
            .OrderByDescending(item => item.MemoryBytes)
            .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool TryKill(int pid, out string name, out string? error)
    {
        name = pid.ToString();
        error = null;

        try
        {
            using var process = Process.GetProcessById(pid);
            name = process.ProcessName;
            process.Kill();
            return true;
        }
        catch (ArgumentException)
        {
            error = "That process is no longer running.";
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        return false;
    }

    private static DateTimeOffset? StartTime(Process process)
    {
        try
        {
            return new DateTimeOffset(process.StartTime);
        }
        catch
        {
            return null;
        }
    }
}
