using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using TuneForge.Core.Licensing;

namespace TuneForge.App.Licensing;

public enum LicenseState
{
    Licensed,
    Trial,
    TrialExpired,
}

/// <summary>
/// Licence state of this installation: a signed licence file, or a 14-day full trial after which the
/// app becomes a read-only viewer (open, inspect, compare — no saving or exporting).
/// </summary>
public sealed class LicenseManager
{
    public const int TrialDays = 14;

    // Public half of the vendor signing key (licensing-keys/public.pem). The private key never ships.
    // A deployment that runs its own licensing server can drop its own public.pem into the settings folder and rotate keys
    // with a release instead of a rebuild; see KeyFile below.
    public static string KeyFilePath => Path.Combine(AppSettings.Folder, "public.pem");

    /// <summary>The key in use: the vendor's compiled in, unless a public.pem was placed beside the settings.</summary>
    public static string EffectivePublicKeyPem()
    {
        try
        {
            if (File.Exists(KeyFilePath))
            {
                string fromFile = File.ReadAllText(KeyFilePath).Trim();
                if (fromFile.Contains("BEGIN PUBLIC KEY", StringComparison.Ordinal)) return fromFile;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a broken key file must not stop the app from starting: fall back to the compiled key and let verification fail
        }
        return PublicKeyPem;
    }

    private const string PublicKeyPem = """
        -----BEGIN PUBLIC KEY-----
        MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEcCt0W9ClKqJLFw0I3Fk0dMjd/lVU
        sZ2ilSREIbpus1zbRLrAkWMbdqDN8woFi2VTPxD7Jv9O8nv6KbB8I4/sug==
        -----END PUBLIC KEY-----
        """;

    private static string LicensePath => Path.Combine(AppSettings.Folder, "license.tflic");
    private static string TrialPath => Path.Combine(AppSettings.Folder, "trial.dat");
    private const string RegistryPath = @"Software\TuneForge";

    public LicenseState State { get; private set; }
    public LicenseInfo? License { get; private set; }
    public int TrialDaysLeft { get; private set; }
    public string MachineId { get; } = ReadMachineId();
    public string? LastError { get; private set; }

    public static LicenseManager Load()
    {
        var m = new LicenseManager();
        m.Evaluate();
        return m;
    }

    public bool Allows(Feature f) => State switch
    {
        LicenseState.Licensed => License!.Allows(f),
        LicenseState.Trial => true,
        _ => f is not (Feature.Save or Feature.Export or Feature.Library or Feature.MapFinder or Feature.Batch),
    };

    public string Describe() => State switch
    {
        LicenseState.Licensed => $"{License!.Edition} — {License.Licensee}{(License.Expires is { } e ? $" (until {e:yyyy-MM-dd})" : "")}",
        LicenseState.Trial => $"Trial — {TrialDaysLeft} day(s) left",
        _ => "Trial expired — read-only",
    };

    /// <summary>Validates and installs a licence key. Returns null on success or an error message.</summary>
    public string? Activate(string key)
    {
        var status = LicenseKey.Verify(key, EffectivePublicKeyPem(), MachineId, DateTimeOffset.UtcNow, out var info);
        if (status != LicenseStatus.Valid)
            return status switch
            {
                LicenseStatus.Malformed => "This is not a TuneForge licence key. Paste the whole key starting with TF1-.",
                LicenseStatus.BadSignature => "The licence key is invalid (signature check failed).",
                LicenseStatus.Expired => $"This licence expired on {info?.Expires:yyyy-MM-dd}.",
                LicenseStatus.WrongMachine => $"This licence is for another computer (machine {info?.MachineId}). This computer is {MachineId}.",
                _ => status.ToString(),
            };
        Directory.CreateDirectory(AppSettings.Folder);
        File.WriteAllText(LicensePath, key.Trim());
        Evaluate();
        return null;
    }

    public void Deactivate()
    {
        if (File.Exists(LicensePath)) File.Delete(LicensePath);
        Evaluate();
    }

    private void Evaluate()
    {
        License = null;
        LastError = null;
        if (File.Exists(LicensePath))
        {
            var status = LicenseKey.Verify(File.ReadAllText(LicensePath), EffectivePublicKeyPem(), MachineId, DateTimeOffset.UtcNow, out var info);
            if (status == LicenseStatus.Valid) { License = info; State = LicenseState.Licensed; return; }
            LastError = $"Installed licence not valid: {status}.";
        }
        var start = TrialStart();
        int used = (int)Math.Floor((DateTimeOffset.UtcNow - start).TotalDays);
        TrialDaysLeft = Math.Max(0, TrialDays - used);
        State = TrialDaysLeft > 0 ? LicenseState.Trial : LicenseState.TrialExpired;
    }

    /// <summary>
    /// First-run date, kept in two places (settings folder and registry), each signed with a machine-bound HMAC.
    /// The earliest valid record wins; a tampered record counts as "trial already used".
    /// </summary>
    private DateTimeOffset TrialStart()
    {
        var candidates = new List<DateTimeOffset>();
        bool tampered = false;
        foreach (var raw in new[] { ReadFile(TrialPath), ReadRegistry() })
        {
            if (raw == null) continue;
            if (TryParseRecord(raw, out var d)) candidates.Add(d);
            else tampered = true;
        }
        if (tampered) return DateTimeOffset.UtcNow.AddDays(-TrialDays - 1);
        if (candidates.Count == 0)
        {
            var now = DateTimeOffset.UtcNow;
            string rec = Record(now);
            try { Directory.CreateDirectory(AppSettings.Folder); File.WriteAllText(TrialPath, rec); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            try { using var k = Registry.CurrentUser.CreateSubKey(RegistryPath); k.SetValue("Install", rec); } catch (UnauthorizedAccessException) { } catch (IOException) { }
            return now;
        }
        var first = candidates.Min();
        return first > DateTimeOffset.UtcNow ? DateTimeOffset.UtcNow.AddDays(-TrialDays - 1) : first; // clock set back
    }

    private string Record(DateTimeOffset d)
    {
        string payload = d.ToUnixTimeSeconds().ToString();
        return payload + ":" + Mac(payload);
    }

    private bool TryParseRecord(string raw, out DateTimeOffset d)
    {
        d = default;
        var parts = raw.Trim().Split(':');
        if (parts.Length != 2 || !long.TryParse(parts[0], out long secs) || !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Mac(parts[0])), Encoding.ASCII.GetBytes(parts[1])))
            return false;
        d = DateTimeOffset.FromUnixTimeSeconds(secs);
        return true;
    }

    private string Mac(string payload) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes("TuneForge-trial|" + MachineId), Encoding.UTF8.GetBytes(payload)))[..24];

    private static string? ReadFile(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (IOException) { return null; }
    }

    private static string? ReadRegistry()
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(RegistryPath); return k?.GetValue("Install") as string; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string ReadMachineId()
    {
        string raw = "";
        try
        {
            using var k = RegistryKey64(@"SOFTWARE\Microsoft\Cryptography");
            raw = k?.GetValue("MachineGuid") as string ?? "";
        }
        catch (UnauthorizedAccessException) { }
        if (raw.Length == 0) raw = Environment.MachineName;
        return LicenseKey.MachineIdFrom(raw);
    }

    private static Microsoft.Win32.RegistryKey? RegistryKey64(string path) =>
        Microsoft.Win32.RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(path);
}

