using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Cyrix.Infrastructure;

namespace Cyrix.Client;

public sealed class DeviceProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Label { get; set; } = string.Empty;

    public string Address { get; set; } = string.Empty;

    public string Username { get; set; } = Environment.UserName;

    public bool RememberPassword { get; set; }

    public string? ProtectedPassword { get; set; }

    public string? CertificateFingerprint { get; set; }

    public DateTimeOffset? LastConnectedAt { get; set; }

    public string? LastServerName { get; set; }

    [JsonIgnore]
    public string Title => !string.IsNullOrWhiteSpace(Label)
        ? Label
        : !string.IsNullOrWhiteSpace(LastServerName)
            ? LastServerName!
            : string.IsNullOrWhiteSpace(Address) ? "New device" : Address;

    [JsonIgnore]
    public string Subtitle => $"{Username} · {Address}";

    [JsonIgnore]
    public string LastSeen => LastConnectedAt is null
        ? "Never connected"
        : $"Last connected {LastConnectedAt.Value.LocalDateTime:MMM d, HH:mm}";
}

public sealed class ClientProfileFile
{
    public List<DeviceProfile> Devices { get; set; } = new();

    public string? LastDeviceId { get; set; }
}

public sealed class DeviceProfileStore
{
    private readonly ClientProfileFile _file;

    private DeviceProfileStore(ClientProfileFile file)
    {
        _file = file;
    }

    public IReadOnlyList<DeviceProfile> Devices => _file.Devices;

    public string? LastDeviceId => _file.LastDeviceId;

    public static DeviceProfileStore Load()
    {
        var file = JsonFile.Read<ClientProfileFile>(Paths.ClientConfig) ?? new ClientProfileFile();
        file.Devices ??= new List<DeviceProfile>();

        foreach (var device in file.Devices.Where(device => string.IsNullOrWhiteSpace(device.Id)))
        {
            device.Id = Guid.NewGuid().ToString("N")[..8];
        }

        return new DeviceProfileStore(file);
    }

    public void Save()
    {
        Paths.Ensure();
        JsonFile.Write(Paths.ClientConfig, _file);
    }

    public void Upsert(DeviceProfile profile)
    {
        if (!_file.Devices.Contains(profile))
        {
            _file.Devices.Add(profile);
        }

        _file.LastDeviceId = profile.Id;
        Save();
    }

    public void Remove(DeviceProfile profile)
    {
        _file.Devices.Remove(profile);

        if (_file.LastDeviceId == profile.Id)
        {
            _file.LastDeviceId = null;
        }

        Save();
    }

    public void Touch(DeviceProfile profile)
    {
        _file.LastDeviceId = profile.Id;
        Save();
    }

    public string? ReadPassword(DeviceProfile profile)
    {
        if (!profile.RememberPassword)
        {
            return null;
        }

        return SecretProtector.Unprotect(profile.ProtectedPassword);
    }

    public void RememberPassword(DeviceProfile profile, string password)
    {
        profile.RememberPassword = true;
        profile.ProtectedPassword = SecretProtector.Protect(password);
    }

    public static void ForgetPassword(DeviceProfile profile)
    {
        profile.RememberPassword = false;
        profile.ProtectedPassword = null;
    }

    public static bool MatchesFingerprint(string? pinned, string fingerprint) =>
        !string.IsNullOrWhiteSpace(pinned) &&
        string.Equals(NormalizeFingerprint(pinned), NormalizeFingerprint(fingerprint), StringComparison.OrdinalIgnoreCase);

    public static string NormalizeFingerprint(string value) =>
        value.Replace(":", string.Empty).Replace(" ", string.Empty).Trim().ToUpperInvariant();
}

internal static class SecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Cyrix.Client.DevicePassword.v1");

    public static string? Protect(string secret)
    {
        try
        {
            var protectedBytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(secret),
                Entropy,
                DataProtectionScope.CurrentUser);

            return Convert.ToBase64String(protectedBytes);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not protect the saved password: {ex.Message}");
            return null;
        }
    }

    public static string? Unprotect(string? protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            return null;
        }

        try
        {
            var bytes = ProtectedData.Unprotect(
                Convert.FromBase64String(protectedValue),
                Entropy,
                DataProtectionScope.CurrentUser);

            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read the saved password: {ex.Message}");
            return null;
        }
    }
}
