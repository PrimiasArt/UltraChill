using System.Text.Json;

namespace UltraChill.Core.Security;

public sealed class TrustedDevice
{
    public string DeviceId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string PublicKeyBase64 { get; set; } = string.Empty;
    public string Fingerprint { get; set; } = string.Empty;
    public DateTime AddedAtUtc { get; set; } = DateTime.UtcNow;
    public DateTime? LastSeenUtc { get; set; }
}

public sealed class SavedPeer
{
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 7890;
    public string? ExpectedDeviceId { get; set; }
    public string? ExpectedPublicKeyBase64 { get; set; }
    public DateTime LastConnectedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class UltraChillConfig
{
    public int ListenPort { get; set; } = 7890;
    public string? CustomFixedId { get; set; }
    public string? FixedAccessPasswordHash { get; set; }
    public string? MasterPinHash { get; set; }
    public bool RequireTrustedDevice { get; set; } = true;
    public bool AllowPinFallbackAuth { get; set; } = true;
    public bool AutoBlockInputOnConnect { get; set; } = false;
    public bool AutoBlankScreenOnConnect { get; set; } = false;
    public int JpegQuality { get; set; } = 70;
    public int TargetFps { get; set; } = 24;
    public List<TrustedDevice> TrustedDevices { get; set; } = [];
    public List<SavedPeer> SavedPeers { get; set; } = [];
}

/// <summary>
/// Thread-safe configuration and trusted-device whitelist store.
/// </summary>
public sealed class ConfigStore
{
    private readonly string _filePath;
    private readonly object _lock = new();
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public UltraChillConfig Config { get; private set; }

    public static string DefaultDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "UltraChill");

    public static string DefaultConfigPath => Path.Combine(DefaultDataDirectory, "config.json");
    public static string DefaultIdentityPath => Path.Combine(DefaultDataDirectory, "identity.json");

    public ConfigStore(string? filePath = null)
    {
        _filePath = filePath ?? DefaultConfigPath;
        Config = LoadInternal();
    }

    public void Reload()
    {
        lock (_lock)
        {
            Config = LoadInternal();
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            var dir = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(_filePath, JsonSerializer.Serialize(Config, JsonOptions));
        }
    }

    public bool IsTrustedPublicKey(byte[] publicKeySpki)
    {
        string b64 = Convert.ToBase64String(publicKeySpki);
        lock (_lock)
        {
            return Config.TrustedDevices.Any(d =>
                string.Equals(d.PublicKeyBase64, b64, StringComparison.Ordinal));
        }
    }

    public void AddOrUpdateTrustedDevice(string name, byte[] publicKeySpki)
    {
        string b64 = Convert.ToBase64String(publicKeySpki);
        string deviceId = DeviceIdentity.DeriveDeviceId(publicKeySpki);
        string fp = DeviceIdentity.ComputeFingerprint(publicKeySpki);

        lock (_lock)
        {
            var existing = Config.TrustedDevices.FirstOrDefault(d => d.PublicKeyBase64 == b64);
            if (existing is not null)
            {
                existing.Name = name;
                existing.LastSeenUtc = DateTime.UtcNow;
            }
            else
            {
                Config.TrustedDevices.Add(new TrustedDevice
                {
                    DeviceId = deviceId,
                    Name = name,
                    PublicKeyBase64 = b64,
                    Fingerprint = fp,
                    AddedAtUtc = DateTime.UtcNow,
                    LastSeenUtc = DateTime.UtcNow
                });
            }
        }
        Save();
    }

    public bool RemoveTrustedDevice(string deviceId)
    {
        bool removed;
        lock (_lock)
        {
            removed = Config.TrustedDevices.RemoveAll(d =>
                string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) > 0;
        }
        if (removed) Save();
        return removed;
    }

    public void TouchTrustedDevice(byte[] publicKeySpki)
    {
        string b64 = Convert.ToBase64String(publicKeySpki);
        lock (_lock)
        {
            var existing = Config.TrustedDevices.FirstOrDefault(d => d.PublicKeyBase64 == b64);
            if (existing is not null)
            {
                existing.LastSeenUtc = DateTime.UtcNow;
                Save();
            }
        }
    }

    private UltraChillConfig LoadInternal()
    {
        if (!File.Exists(_filePath))
            return new UltraChillConfig();

        try
        {
            var json = File.ReadAllText(_filePath);
            return JsonSerializer.Deserialize<UltraChillConfig>(json) ?? new UltraChillConfig();
        }
        catch
        {
            return new UltraChillConfig();
        }
    }
}
