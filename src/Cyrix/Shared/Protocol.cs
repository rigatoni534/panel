namespace Cyrix.Shared;

public sealed class HelloResponse
{
    public string App { get; set; } = "Cyrix";

    public string Version { get; set; } = "0.5.0";

    public string MachineName { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string Os { get; set; } = string.Empty;

    public int Port { get; set; }

    public bool Https { get; set; }

    public bool PasswordRequired { get; set; }

    public string CertificateFingerprint { get; set; } = string.Empty;
}

public sealed class ChallengeRequest
{
    public string Username { get; set; } = string.Empty;
}

public sealed class ChallengeResponse
{
    public string ChallengeId { get; set; } = string.Empty;

    public string Nonce { get; set; } = string.Empty;

    public string Salt { get; set; } = string.Empty;

    public int Iterations { get; set; }

    public bool PasswordRequired { get; set; }
}

public sealed class LoginRequest
{
    public string ChallengeId { get; set; } = string.Empty;

    public string Response { get; set; } = string.Empty;
}

public sealed class LoginResponse
{
    public string Token { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; set; }
}

public sealed class ApiError
{
    public string Error { get; set; } = string.Empty;
}

public sealed class DiskSnapshot
{
    public string Name { get; set; } = string.Empty;

    public ulong TotalBytes { get; set; }

    public ulong FreeBytes { get; set; }
}

public sealed class SystemSnapshot
{
    public string HostName { get; set; } = string.Empty;

    public string OsName { get; set; } = string.Empty;

    public string OsVersion { get; set; } = string.Empty;

    public string CpuName { get; set; } = string.Empty;

    public string UserName { get; set; } = string.Empty;

    public string AgentVersion { get; set; } = "0.5.0";

    public bool IsElevated { get; set; }

    public double CpuPercent { get; set; }

    public ulong TotalMemoryBytes { get; set; }

    public ulong AvailableMemoryBytes { get; set; }

    public double MemoryPercent { get; set; }

    public double DownloadBytesPerSecond { get; set; }

    public double UploadBytesPerSecond { get; set; }

    public double UptimeSeconds { get; set; }

    public bool HasBattery { get; set; }

    public int BatteryPercent { get; set; }

    public bool BatteryCharging { get; set; }

    public List<string> IpAddresses { get; set; } = new();

    public List<DiskSnapshot> Disks { get; set; } = new();

    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;
}

public sealed class ConsoleJobRequest
{
    public string Shell { get; set; } = "cmd";

    public string Command { get; set; } = string.Empty;
}

public sealed class ConsoleJobInfo
{
    public string Id { get; set; } = string.Empty;

    public string Shell { get; set; } = string.Empty;

    public string Command { get; set; } = string.Empty;

    public string Status { get; set; } = "running";

    public int? ExitCode { get; set; }

    public DateTimeOffset StartedAt { get; set; }
}

public sealed class ConsoleEvent
{
    public string Type { get; set; } = string.Empty;

    public string JobId { get; set; } = string.Empty;

    public long Seq { get; set; }

    public string? Text { get; set; }

    public string? Status { get; set; }

    public int? ExitCode { get; set; }
}

public sealed class ConsoleClientMessage
{
    public string Op { get; set; } = string.Empty;

    public string Shell { get; set; } = "cmd";

    public string Command { get; set; } = string.Empty;

    public string JobId { get; set; } = string.Empty;

    public long SinceSeq { get; set; }
}

public sealed class AgentEvent
{
    public string Type { get; set; } = string.Empty;

    public SystemSnapshot? Stats { get; set; }

    public string? Message { get; set; }
}

public sealed class ProcessSnapshot
{
    public int Pid { get; set; }

    public string Name { get; set; } = string.Empty;

    public long MemoryBytes { get; set; }

    public int Threads { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public bool Responding { get; set; } = true;
}

public sealed class SessionInfo
{
    public string Id { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    public string RemoteAddress { get; set; } = string.Empty;

    public DateTimeOffset ConnectedAt { get; set; }

    public DateTimeOffset LastSeen { get; set; }

    public bool Current { get; set; }
}

public sealed class DesktopClientMessage
{
    public string Op { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public string Button { get; set; } = "left";

    public bool Down { get; set; }

    public int Delta { get; set; }

    public double X { get; set; }

    public double Y { get; set; }

    public int VirtualKey { get; set; }

    public int MaxWidth { get; set; } = 1600;

    public int Quality { get; set; } = 60;

    public int MaxFps { get; set; } = 8;
}

public sealed class DesktopServerMessage
{
    public string Type { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public bool InputEnabled { get; set; }
}

public sealed class FileLocation
{
    public string Name { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public string Kind { get; set; } = "folder";
}

public sealed class FileEntry
{
    public string Name { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public bool IsDirectory { get; set; }

    public long Size { get; set; }

    public DateTimeOffset? ModifiedAt { get; set; }

    public bool IsHidden { get; set; }
}

public sealed class FileListing
{
    public string Path { get; set; } = string.Empty;

    public string? Parent { get; set; }

    public bool Truncated { get; set; }

    public List<FileEntry> Entries { get; set; } = new();

    public List<FileLocation> Locations { get; set; } = new();
}

public sealed class FileUploadResult
{
    public string Path { get; set; } = string.Empty;

    public long Size { get; set; }
}

public sealed class PowerRequest
{
    public string Action { get; set; } = string.Empty;

    public int DelaySeconds { get; set; }

    public bool Force { get; set; }
}

public sealed class AuditEntry
{
    public string Id { get; set; } = string.Empty;

    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.Now;

    public string Category { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public string Detail { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    public string RemoteAddress { get; set; } = string.Empty;

    public bool Success { get; set; } = true;
}
