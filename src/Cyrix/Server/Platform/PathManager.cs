using Cyrix.Infrastructure;

namespace Cyrix.Server.Platform;

public static class PathManager
{
    public static bool IsOnUserPath(string directory)
    {
        var path = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? string.Empty;

        return path
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Any(item => string.Equals(
                item.Trim().TrimEnd('\\'),
                directory.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase));
    }

    public static void AddToUserPath(string directory)
    {
        if (IsOnUserPath(directory))
        {
            return;
        }

        var current = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? string.Empty;
        var updated = string.IsNullOrWhiteSpace(current)
            ? directory
            : current.TrimEnd(';') + ";" + directory;

        Environment.SetEnvironmentVariable("Path", updated, EnvironmentVariableTarget.User);
        Log.Info($"Added {directory} to the user PATH");
        BroadcastEnvironmentChange();
    }

    public static void RemoveFromUserPath(string directory)
    {
        var current = Environment.GetEnvironmentVariable("Path", EnvironmentVariableTarget.User) ?? string.Empty;

        var remaining = current
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Where(item => !string.Equals(
                item.Trim().TrimEnd('\\'),
                directory.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase))
            .ToArray();

        Environment.SetEnvironmentVariable("Path", string.Join(';', remaining), EnvironmentVariableTarget.User);
        BroadcastEnvironmentChange();
    }

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            NativeMethods.SendMessageTimeout(
                new IntPtr(0xffff),
                0x001A,
                UIntPtr.Zero,
                "Environment",
                0x0002,
                1000,
                out _);
        }
        catch
        {
            // Explorer will pick the change up at next logon.
        }
    }
}
