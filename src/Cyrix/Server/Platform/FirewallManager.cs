using System.Diagnostics;
using Cyrix.Infrastructure;

namespace Cyrix.Server.Platform;

public static class FirewallManager
{
    private const string RuleName = "Cyrix";

    public static bool RuleExists() =>
        Run("netsh", $"advfirewall firewall show rule name=\"{RuleName}\"").ExitCode == 0;

    public static (bool Ok, string Output) EnsureRule(int port)
    {
        Run("netsh", $"advfirewall firewall delete rule name=\"{RuleName}\"");

        var result = Run(
            "netsh",
            $"advfirewall firewall add rule name=\"{RuleName}\" dir=in action=allow protocol=TCP localport={port} profile=private,domain");

        if (result.ExitCode == 0)
        {
            Log.Info($"Windows Firewall rule opened TCP {port} on private and domain networks");
        }
        else
        {
            Log.Warn($"Could not add the firewall rule: {result.Output}");
        }

        return (result.ExitCode == 0, result.Output);
    }

    public static (bool Ok, string Output) RemoveRule()
    {
        var result = Run("netsh", $"advfirewall firewall delete rule name=\"{RuleName}\"");
        return (result.ExitCode == 0, result.Output);
    }

    private static (int ExitCode, string Output) Run(string file, string arguments)
    {
        try
        {
            var info = new ProcessStartInfo(file, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(info);
            if (process is null)
            {
                return (-1, $"Could not start {file}.");
            }

            var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            process.WaitForExit(8000);
            return (process.ExitCode, output.Trim());
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }
}
