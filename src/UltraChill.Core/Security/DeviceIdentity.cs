using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UltraChill.Core.Security;

/// <summary>
/// Manages the local device's long-term ECDSA P-256 identity keypair and derived Device ID.
/// </summary>
public sealed class DeviceIdentity : IDisposable
{
    private readonly ECDsa _ecdsa;

    public string DeviceId { get; }
    public byte[] PublicKeySpki { get; }
    public string PublicKeyBase64 { get; }
    public string Fingerprint { get; }

    private DeviceIdentity(ECDsa ecdsa)
    {
        _ecdsa = ecdsa;
        PublicKeySpki = ecdsa.ExportSubjectPublicKeyInfo();
        PublicKeyBase64 = Convert.ToBase64String(PublicKeySpki);
        DeviceId = DeriveDeviceId(PublicKeySpki);
        Fingerprint = ComputeFingerprint(PublicKeySpki);
    }

    public static DeviceIdentity CreateNew()
    {
        var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new DeviceIdentity(ecdsa);
    }

    public static DeviceIdentity LoadOrCreate(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (File.Exists(filePath))
        {
            try
            {
                var json = File.ReadAllText(filePath);
                var dto = JsonSerializer.Deserialize<StoredIdentity>(json);
                if (dto is not null && !string.IsNullOrEmpty(dto.PrivateKeyPkcs8Base64))
                {
                    byte[] raw = Convert.FromBase64String(dto.PrivateKeyPkcs8Base64);
                    byte[]? pkcs8Bytes = null;
                    bool migratedFromUserScope = false;

                    if (!dto.IsDpapiProtected)
                    {
                        pkcs8Bytes = raw;
                    }
                    else
                    {
                        // Try LocalMachine first (works across both Admin UI and SYSTEM Service)
                        try
                        {
                            pkcs8Bytes = ProtectedData.Unprotect(raw, null, DataProtectionScope.LocalMachine);
                        }
                        catch
                        {
                            // Fallback for legacy CurrentUser-protected files
                            pkcs8Bytes = ProtectedData.Unprotect(raw, null, DataProtectionScope.CurrentUser);
                            migratedFromUserScope = true;
                        }
                    }

                    var ecdsa = ECDsa.Create();
                    ecdsa.ImportPkcs8PrivateKey(pkcs8Bytes, out _);
                    var loaded = new DeviceIdentity(ecdsa);
                    if (migratedFromUserScope)
                    {
                        loaded.Save(filePath);
                    }
                    return loaded;
                }
            }
            catch
            {
                // Corrupt or unreadable across user boundary -> regenerate with LocalMachine scope
            }
        }

        var identity = CreateNew();
        identity.Save(filePath);
        return identity;
    }

    public void Save(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        byte[] pkcs8 = _ecdsa.ExportPkcs8PrivateKey();
        bool dpapi = false;
        byte[] toStore = pkcs8;

        try
        {
            if (OperatingSystem.IsWindows())
            {
                // Use LocalMachine scope so both interactive Admin UI and SYSTEM Service Agent can load the key
                toStore = ProtectedData.Protect(pkcs8, null, DataProtectionScope.LocalMachine);
                dpapi = true;
            }
        }
        catch
        {
            toStore = pkcs8;
            dpapi = false;
        }

        var dto = new StoredIdentity
        {
            DeviceId = DeviceId,
            PublicKeyBase64 = PublicKeyBase64,
            PrivateKeyPkcs8Base64 = Convert.ToBase64String(toStore),
            IsDpapiProtected = dpapi
        };

        File.WriteAllText(filePath, JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
    }

    public byte[] SignData(ReadOnlySpan<byte> data)
    {
        return _ecdsa.SignData(data, HashAlgorithmName.SHA256);
    }

    public static bool VerifySignature(byte[] publicKeySpki, ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(publicKeySpki, out _);
        return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
    }

    public static string DeriveDeviceId(byte[] publicKeySpki)
    {
        byte[] hash = SHA256.HashData(publicKeySpki);
        string hex = Convert.ToHexString(hash.AsSpan(0, 4));
        return $"UC-{hex[..4]}-{hex[4..8]}";
    }

    public static string ComputeFingerprint(byte[] publicKeySpki)
    {
        byte[] hash = SHA256.HashData(publicKeySpki);
        return string.Join(":", hash.Take(16).Select(b => b.ToString("X2")));
    }

    public void Dispose() => _ecdsa.Dispose();

    private sealed class StoredIdentity
    {
        public string DeviceId { get; set; } = string.Empty;
        public string PublicKeyBase64 { get; set; } = string.Empty;
        public string PrivateKeyPkcs8Base64 { get; set; } = string.Empty;
        public bool IsDpapiProtected { get; set; }
    }
}
