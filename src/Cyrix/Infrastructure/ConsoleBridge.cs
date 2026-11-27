namespace Cyrix.Infrastructure;

public static class ConsoleBridge
{
    private static TextWriter? _writer;

    public static bool Attach()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (!NativeMethods.AttachConsole(NativeMethods.AttachParentProcess))
        {
            return false;
        }

        try
        {
            _writer = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true };
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void WriteLine(string text = "") => _writer?.WriteLine(text);

    public static void Detach()
    {
        try
        {
            NativeMethods.FreeConsole();
        }
        catch
        {
            // Ignore.
        }

        _writer = null;
    }
}
