using System.Diagnostics;
using Cyrix.Infrastructure;

namespace Cyrix.Server.Platform;

public static class StartupManager
{
    private const string TaskName = "Cyrix";

    public static bool IsInstalled() =>
        Run("schtasks", $"/Query /TN \"{TaskName}\"").ExitCode == 0;

    public static (bool Ok, string Output) Install(bool elevated)
    {
        var action = $"\"{Paths.ExePath}\" --server";
        var arguments =
            $"/Create /TN \"{TaskName}\" /SC ONLOGON /TR \"{action}\" /RL {(elevated ? "HIGHEST" : "LIMITED")} /F";

        var result = Run("schtasks", arguments);

        if (result.ExitCode == 0)
        {
            Log.Info("Start with Windows scheduled task installed");
        }
        else
        {
            Log.Warn($"Could not install the startup task: {result.Output}");
        }

        return (result.ExitCode == 0, result.Output);
    }

    public static (bool Ok, string Output) Remove()
    {
        var result = Run("schtasks", $"/Delete /TN \"{TaskName}\" /F");

        if (result.ExitCode == 0)
        {
            Log.Info("Start with Windows scheduled task removed");
        }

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
