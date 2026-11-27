using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cyrix.Server.Platform;

public static class PowerManager
{
    public static bool IsKnownAction(string? action) =>
        action is "lock" or "sleep" or "restart" or "shutdown" or "logoff" or "cancel";

    public static bool TryExecute(string? action, int delaySeconds, bool force, out string error)
    {
        error = string.Empty;
        var delay = Math.Clamp(delaySeconds, 0, 600);

        switch (action)
        {
            case "lock":
                if (!LockWorkStation())
                {
                    error = "Windows refused the lock request.";
                    return false;
                }

                return true;

            case "sleep":
                if (!SetSuspendState(false, force, false))
                {
                    error = "Windows refused the sleep request. The PC may not support sleep.";
                    return false;
                }

                return true;

            case "restart":
                return RunShutdown($"/r /t {delay}{(force ? " /f" : string.Empty)}", out error);

            case "shutdown":
                return RunShutdown($"/s /t {delay}{(force ? " /f" : string.Empty)}", out error);

            case "logoff":
                return RunShutdown("/l", out error);

            case "cancel":
                return RunShutdown("/a", out error);

            default:
                error = "Unknown power action.";
                return false;
        }
    }

    private static bool RunShutdown(string arguments, out string error)
    {
        error = string.Empty;

        try
        {
            using var process = Process.Start(new ProcessStartInfo("shutdown.exe", arguments)
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardError = true,
            });

            if (process is null)
            {
                error = "Windows did not start the shutdown command.";
                return false;
            }

            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(5000);

            if (process.ExitCode == 0)
            {
                return true;
            }

            error = string.IsNullOrWhiteSpace(stderr)
                ? $"Windows refused the request (shutdown.exe exit {process.ExitCode})."
                : stderr.Trim();

            return false;
        }
        catch (Exception ex)
        {
            error = $"Could not run the power action: {ex.Message}";
            return false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("powrprof.dll", SetLastError = true)]
    private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
}
