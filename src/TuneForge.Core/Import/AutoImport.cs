using System.Text.Json;
using System.Text.Json.Serialization;
using TuneForge.Core.Identification;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

/// <summary>A file that was not in the folder last time it was checked.</summary>
public sealed record PendingFile(
    string Path,
    long Size,
    string Sha256,
    EcuIdentity Identity,
    int MapsNamed,
    bool Changed)
{
    public string Name => System.IO.Path.GetFileName(Path);

    /// <summary>"new", or "changed" when the same name holds a different read than before.</summary>
    public string Kind => Changed ? "changed" : "new";
}

/// <summary>
/// What the scanner has already seen: path to content hash. Kept as a small JSON file next to the folder it watches, so a
/// workshop's drop folder can be checked by the app, by a scheduled task, or by hand, and each of them agrees on what is new.
/// </summary>
public sealed class AutoImportState
{
    public const string FormatId = "tuneforge-autoimport";
    public const int FormatVersion = 1;

    public string Format { get; set; } = FormatId;
    public int Version { get; set; } = FormatVersion;
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>File name (not full path, so a folder can be moved) to the hash of what was processed.</summary>
    public Dictionary<string, string> Seen { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static AutoImportState Parse(string json)
    {
        AutoImportState? state;
        try { state = JsonSerializer.Deserialize<AutoImportState>(json, Json); }
        catch (JsonException ex) { throw new FormatException($"Not an AutoImport state file: {ex.Message}", ex); }
        if (state == null) throw new FormatException("Not an AutoImport state file.");
        if (!string.Equals(state.Format, FormatId, StringComparison.Ordinal))
            throw new FormatException($"Not a TuneForge AutoImport state file (format \"{state.Format}\").");
        if (state.Version > FormatVersion)
            throw new FormatException($"AutoImport state version {state.Version} is newer than this build understands ({FormatVersion}).");
        state.Seen = new Dictionary<string, string>(state.Seen, StringComparer.OrdinalIgnoreCase);
        return state;
    }

    public static AutoImportState Load(string path) =>
        File.Exists(path) ? Parse(File.ReadAllText(path)) : new AutoImportState();

    public void Save(string path)
    {
        Updated = DateTimeOffset.UtcNow;
        string? folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        File.WriteAllText(path, ToJson());
    }
}

/// <summary>
/// Works a drop folder: every ECU read that appeared since last time, identified, and (when a map database is given) with
/// the number of maps it knows for that file. The default state file lives inside the folder, so the folder is
/// self-describing wherever it is copied.
///
/// It only reports. Deciding what a new file becomes - a version, a library entry, another customer's project - is the
/// caller's job, which is what keeps this testable without a user interface.
/// </summary>
public static class AutoImport
{
    public sealed class Options
    {
        public bool Recursive { get; set; } = true;

        /// <summary>Names to ignore, e.g. a subfolder of files another tool owns.</summary>
        public string[] Ignore { get; set; } = [];

        public long MaxBytes { get; set; } = 16 * 1024 * 1024;
    }

    /// <summary>The state file a drop folder keeps about itself.</summary>
    public static string DefaultStatePath(string folder) => Path.Combine(folder, ".tuneforge-autoimport.json");

    public static List<PendingFile> Scan(string folder, AutoImportState state, MapDatabase? database = null, Options? options = null)
    {
        options ??= new Options();
        var pending = new List<PendingFile>();
        foreach (var scanned in FolderScan.Run(folder, database, new FolderScan.Options
                 {
                     Recursive = options.Recursive, MaxBytes = options.MaxBytes,
                 }))
        {
            string name = Path.GetFileName(scanned.Path);
            if (options.Ignore.Any(pattern => name.Contains(pattern, StringComparison.OrdinalIgnoreCase))) continue;
            if (scanned.Sha256.Length == 0) continue;               // unreadable or too large: FolderScan already said why

            bool known = state.Seen.TryGetValue(name, out string? hash);
            bool changed = known && !string.Equals(hash, scanned.Sha256, StringComparison.OrdinalIgnoreCase);
            if (known && !changed) continue;
            pending.Add(new PendingFile(scanned.Path, scanned.Size, scanned.Sha256, scanned.Identity, scanned.MapsNamed, changed));
        }
        return pending.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Records that these were handled, so the next scan only reports what really is new.</summary>
    public static void Remember(AutoImportState state, IEnumerable<PendingFile> handled)
    {
        foreach (var file in handled) state.Seen[file.Name] = file.Sha256;
    }

    /// <summary>Forgets files that no longer exist, so a re-dropped file is new again.</summary>
    public static int ForgetMissing(AutoImportState state, string folder)
    {
        var present = new HashSet<string>(Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .OfType<string>(), StringComparer.OrdinalIgnoreCase);
        var gone = state.Seen.Keys.Where(k => !present.Contains(k)).ToList();
        foreach (string key in gone) state.Seen.Remove(key);
        return gone.Count;
    }
}
