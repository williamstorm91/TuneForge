using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TuneForge.Core.Licensing;

public enum Edition
{
    /// <summary>Editor: projects, maps, hex/2D/3D, compare, checksums, XDF/A2L import.</summary>
    Standard,

    /// <summary>Standard plus the ori/mod library with patch engine and the automatic map finder.</summary>
    Pro,
}

public enum Feature
{
    Save,
    Export,
    Library,
    MapFinder,
    Batch,
}

/// <summary>The signed content of a licence key.</summary>
public sealed record LicenseInfo
{
    public string Serial { get; init; } = "";
    public string Licensee { get; init; } = "";
    public string Email { get; init; } = "";
    public Edition Edition { get; init; } = Edition.Standard;
    public DateTimeOffset Issued { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Null = perpetual.</summary>
    public DateTimeOffset? Expires { get; init; }

    /// <summary>Null = not bound to a machine.</summary>
    public string? MachineId { get; init; }

    public bool Allows(Feature f) => f switch
    {
        Feature.Library or Feature.MapFinder or Feature.Batch => Edition == Edition.Pro,
        _ => true,
    };
}

public enum LicenseStatus
{
    Valid,
    Malformed,
    BadSignature,
    Expired,
    WrongMachine,
}

/// <summary>
/// Licence keys are <c>TF1-&lt;base64url payload&gt;.&lt;base64url ECDSA P-256 signature&gt;</c>.
/// The application only holds the public key; keys are issued with the private key by the licence tool.
/// </summary>
public static class LicenseKey
{
    public const string Prefix = "TF1-";

    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Issue(LicenseInfo info, string privateKeyPem)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(privateKeyPem);
        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(info, Json);
        byte[] sig = ecdsa.SignData(payload, HashAlgorithmName.SHA256);
        return Prefix + B64(payload) + "." + B64(sig);
    }

    public static LicenseStatus Verify(string key, string publicKeyPem, string machineId, DateTimeOffset now, out LicenseInfo? info)
    {
        info = null;
        key = new string(key.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (!key.StartsWith(Prefix, StringComparison.Ordinal)) return LicenseStatus.Malformed;
        var parts = key[Prefix.Length..].Split('.');
        if (parts.Length != 2) return LicenseStatus.Malformed;
        byte[] payload, sig;
        try
        {
            payload = FromB64(parts[0]);
            sig = FromB64(parts[1]);
        }
        catch (FormatException)
        {
            return LicenseStatus.Malformed;
        }

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(publicKeyPem);
        if (!ecdsa.VerifyData(payload, sig, HashAlgorithmName.SHA256)) return LicenseStatus.BadSignature;
        try
        {
            info = JsonSerializer.Deserialize<LicenseInfo>(payload, Json);
        }
        catch (JsonException)
        {
            return LicenseStatus.Malformed;
        }
        if (info == null) return LicenseStatus.Malformed;
        if (info.Expires is { } exp && now > exp) return LicenseStatus.Expired;
        if (!string.IsNullOrEmpty(info.MachineId) && !string.Equals(info.MachineId, machineId, StringComparison.OrdinalIgnoreCase))
            return LicenseStatus.WrongMachine;
        return LicenseStatus.Valid;
    }

    /// <summary>Creates a new signing key pair (PEM). The private key must never ship with the application.</summary>
    public static (string PrivatePem, string PublicPem) CreateKeyPair()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (ecdsa.ExportPkcs8PrivateKeyPem(), ecdsa.ExportSubjectPublicKeyInfoPem());
    }

    /// <summary>Formats a raw machine identifier (e.g. Windows MachineGuid) as a short, readable id.</summary>
    public static string MachineIdFrom(string raw)
    {
        var h = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("TuneForge|" + raw.Trim().ToLowerInvariant())))[..16];
        return $"{h[..4]}-{h[4..8]}-{h[8..12]}-{h[12..16]}";
    }

    public static string NewSerial() => "TF-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6));

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromB64(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
