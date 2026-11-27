namespace Cyrix.Infrastructure;

public static class Paths
{
    public static string DataRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cyrix");

    public static string ServerConfig => Path.Combine(DataRoot, "server.json");

    public static string ClientConfig => Path.Combine(DataRoot, "client.json");

    public static string LogFile => Path.Combine(DataRoot, "logs", "cyrix.log");

    public static string AuditFile => Path.Combine(DataRoot, "audit.jsonl");

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Cyrix.exe");

    public static string ExeDirectory => Path.GetDirectoryName(ExePath) ?? AppContext.BaseDirectory;

    public static void Ensure()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
    }
}
