namespace Cyrix.Server;

public sealed class ServerConfig
{
    public int Port { get; set; } = 6767;

    public bool UseHttps { get; set; }

    public string? CertificateThumbprint { get; set; }

    public string? PasswordSalt { get; set; }

    public string? PasswordKey { get; set; }

    public int PasswordIterations { get; set; } = 200_000;

    public int MaxClients { get; set; } = 8;

    public bool AllowRemoteInput { get; set; } = true;

    public bool AllowFileAccess { get; set; } = true;

    public bool AllowPowerActions { get; set; } = true;

    public bool StartWithWindows { get; set; } = true;

    public bool AddToUserPath { get; set; }

    public string DisplayName { get; set; } = Environment.MachineName;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public bool HasPassword => !string.IsNullOrEmpty(PasswordSalt) && !string.IsNullOrEmpty(PasswordKey);

    public string Scheme => UseHttps ? "https" : "http";

    public string Url => $"{Scheme}://{Environment.MachineName.ToLowerInvariant()}:{Port}";
}
