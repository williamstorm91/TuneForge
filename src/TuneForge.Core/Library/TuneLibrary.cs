using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TuneForge.Core.Library;

/// <summary>One known tune: an original read and the tuned file made from it.</summary>
public sealed class LibraryEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Vehicle { get; set; } = "";
    public string Ecu { get; set; } = "";
    public string HardwareNumber { get; set; } = "";
    public string SoftwareNumber { get; set; } = "";
    public List<string> Options { get; set; } = [];
    public string Notes { get; set; } = "";
    public string OriSha256 { get; set; } = "";
    public string ModSha256 { get; set; } = "";
    public int Size { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public int TimesUsed { get; set; }

    [JsonIgnore] public string OptionsText => string.Join(", ", Options);
}

public sealed record LibraryMatch(LibraryEntry Entry, int Score)
{
    public string Label => Score == 100 ? "Identical" : FileMatcher.Label(Score);
}

/// <summary>
/// Folder-based ori/mod library: <c>library.json</c> plus <c>files/{id}.ori</c> and <c>files/{id}.mod</c>.
/// The folder can live on a shared network drive so a whole shop uses one library.
/// </summary>
public sealed class TuneLibrary
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly List<LibraryEntry> _entries = [];

    private TuneLibrary(string folder) => Folder = folder;

    public string Folder { get; }
    public IReadOnlyList<LibraryEntry> Entries => _entries;

    private string IndexPath => Path.Combine(Folder, "library.json");
    private string FilePath(LibraryEntry e, string ext) => Path.Combine(Folder, "files", $"{e.Id:N}.{ext}");

    public static TuneLibrary Open(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "files"));
        var lib = new TuneLibrary(folder);
        if (File.Exists(lib.IndexPath))
            lib._entries.AddRange(JsonSerializer.Deserialize<List<LibraryEntry>>(File.ReadAllText(lib.IndexPath), Json) ?? []);
        return lib;
    }

    public LibraryEntry Add(byte[] ori, byte[] mod, LibraryEntry meta)
    {
        if (ori.Length != mod.Length) throw new ArgumentException("Original and tuned file must have the same size.");
        if (ori.AsSpan().SequenceEqual(mod)) throw new ArgumentException("The tuned file is identical to the original.");
        meta.OriSha256 = Hash(ori);
        meta.ModSha256 = Hash(mod);
        meta.Size = ori.Length;
        var dup = _entries.FirstOrDefault(e => e.OriSha256 == meta.OriSha256 && e.ModSha256 == meta.ModSha256);
        if (dup != null) return dup;
        File.WriteAllBytes(FilePath(meta, "ori"), ori);
        File.WriteAllBytes(FilePath(meta, "mod"), mod);
        _entries.Add(meta);
        Save();
        return meta;
    }

    public void Update(LibraryEntry e) => Save();

    public void Remove(LibraryEntry e)
    {
        _entries.Remove(e);
        foreach (var ext in new[] { "ori", "mod" })
            if (File.Exists(FilePath(e, ext))) File.Delete(FilePath(e, ext));
        Save();
    }

    public byte[] ReadOri(LibraryEntry e) => File.ReadAllBytes(FilePath(e, "ori"));
    public byte[] ReadMod(LibraryEntry e) => File.ReadAllBytes(FilePath(e, "mod"));

    /// <summary>
    /// Library entries similar to <paramref name="original"/>: identical hash = 100, otherwise same size and
    /// block similarity ≥ <paramref name="minScore"/>. Same software number / ECU are compared first.
    /// </summary>
    public List<LibraryMatch> FindMatches(byte[] original, string ecu = "", string sw = "", int minScore = 60, int limit = 20)
    {
        string hash = Hash(original);
        var results = _entries.Where(e => e.OriSha256 == hash).Select(e => new LibraryMatch(e, 100)).ToList();
        var candidates = _entries
            .Where(e => e.Size == original.Length && e.OriSha256 != hash)
            .OrderBy(e => sw.Length > 0 && e.SoftwareNumber.Equals(sw, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(e => ecu.Length > 0 && e.Ecu.Equals(ecu, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .Take(200);
        foreach (var e in candidates)
        {
            var path = FilePath(e, "ori");
            if (!File.Exists(path)) continue;
            int score = Math.Min(99, FileMatcher.Similarity(original, File.ReadAllBytes(path)));
            if (score >= minScore) results.Add(new LibraryMatch(e, score));
        }
        return results.OrderByDescending(r => r.Score).ThenByDescending(r => r.Entry.TimesUsed).Take(limit).ToList();
    }

    /// <summary>Tries to apply the entry's tune to <paramref name="target"/> (see <see cref="PatchEngine"/>).</summary>
    public PatchResult TryApply(LibraryEntry e, byte[] target, IEnumerable<Checksums.ByteRange>? ignore = null) =>
        PatchEngine.TryApply(target, ReadOri(e), ReadMod(e), ignore: ignore);

    public void MarkUsed(LibraryEntry e)
    {
        e.TimesUsed++;
        Save();
    }

    private void Save()
    {
        string tmp = IndexPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_entries, Json));
        File.Move(tmp, IndexPath, overwrite: true);
    }

    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}
