using System.Text.RegularExpressions;

namespace Cyrix.Infrastructure;

public static class Formats
{
    private static readonly Regex AnsiPattern = new("\u001B\\[[0-9;?]*[ -/]*[@-~]", RegexOptions.Compiled);

    public static string Bytes(double value)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var index = 0;
        var current = Math.Max(0, value);

        while (current >= 1024 && index < units.Length - 1)
        {
            current /= 1024;
            index++;
        }

        return index == 0 ? $"{current:0} {units[index]}" : $"{current:0.0} {units[index]}";
    }

    public static string Uptime(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));

        if (span.TotalDays >= 1)
        {
            return $"{(int)span.TotalDays}d {span.Hours}h {span.Minutes}m";
        }

        if (span.TotalHours >= 1)
        {
            return $"{span.Hours}h {span.Minutes}m";
        }

        return $"{span.Minutes}m";
    }

    public static string CleanTerminal(string? text) =>
        text is null ? string.Empty : AnsiPattern.Replace(text, string.Empty).Replace("\r", string.Empty);
}
