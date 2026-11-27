using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Server.Audit;

public sealed class AuditLog
{
    private const int MemoryLimit = 500;
    private const long MaxFileBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions LineOptions = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private readonly Queue<AuditEntry> _recent = new();

    public AuditLog()
    {
        Load();
    }

    public AuditEntry Record(string category, string action, string detail, SessionInfo? session = null, bool success = true)
    {
        var entry = new AuditEntry
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Timestamp = DateTimeOffset.Now,
            Category = category,
            Action = action,
            Detail = detail,
            Username = session?.Username ?? "server",
            RemoteAddress = session?.RemoteAddress ?? "local",
            Success = success,
        };

        lock (_gate)
        {
            _recent.Enqueue(entry);

            while (_recent.Count > MemoryLimit)
            {
                _recent.Dequeue();
            }

            Append(entry);
        }

        return entry;
    }

    /// <summary>Newest entries first.</summary>
    public IReadOnlyList<AuditEntry> Recent(int limit)
    {
        lock (_gate)
        {
            return _recent.Reverse().Take(Math.Clamp(limit, 1, MemoryLimit)).ToList();
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(Paths.AuditFile))
            {
                return;
            }

            foreach (var line in File.ReadLines(Paths.AuditFile).TakeLast(MemoryLimit))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                try
                {
                    var entry = JsonSerializer.Deserialize<AuditEntry>(line, LineOptions);

                    if (entry is not null)
                    {
                        _recent.Enqueue(entry);
                    }
                }
                catch
                {
                    // A torn line from a crash is not worth failing over.
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the audit log: {ex.Message}");
        }
    }

    private static void Append(AuditEntry entry)
    {
        try
        {
            Paths.Ensure();

            var file = new FileInfo(Paths.AuditFile);

            if (file.Exists && file.Length > MaxFileBytes)
            {
                File.Move(Paths.AuditFile, Paths.AuditFile + ".1", overwrite: true);
            }

            File.AppendAllText(
                Paths.AuditFile,
                JsonSerializer.Serialize(entry, LineOptions) + Environment.NewLine);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not write the audit log: {ex.Message}");
        }
    }
}
