using System.Text.Json;
using System.Text.Json.Serialization;
using TuneForge.Core.Binary;

namespace TuneForge.Core.Checksums;

/// <summary>A named, reusable checksum setup (e.g. "EDC16 512 KB variant A"), matched to files by size.</summary>
public sealed class ChecksumPreset
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>File size the preset was made for (0 = any).</summary>
    public int FileSize { get; set; }

    public List<ChecksumBlock> Blocks { get; set; } = [];
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record PresetFit(ChecksumPreset Preset, int ValidBlocks, int TotalBlocks)
{
    public bool AllValid => TotalBlocks > 0 && ValidBlocks == TotalBlocks;
}

/// <summary>Preset collection stored as JSON (per user, or a shared file for a whole shop).</summary>
public sealed class ChecksumPresetStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public string Path { get; }
    public List<ChecksumPreset> Presets { get; } = [];

    private ChecksumPresetStore(string path) => Path = path;

    public static ChecksumPresetStore Open(string path)
    {
        var s = new ChecksumPresetStore(path);
        if (File.Exists(path))
            s.Presets.AddRange(JsonSerializer.Deserialize<List<ChecksumPreset>>(File.ReadAllText(path), Json) ?? []);
        return s;
    }

    public void Save()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        string tmp = Path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Presets, Json));
        File.Move(tmp, Path, overwrite: true);
    }

    public ChecksumPreset Add(string name, IEnumerable<ChecksumBlock> blocks, int fileSize, string description = "")
    {
        Presets.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var p = new ChecksumPreset { Name = name, Description = description, FileSize = fileSize, Blocks = blocks.Select(b => b.Clone()).ToList() };
        Presets.Add(p);
        Save();
        return p;
    }

    public void Remove(ChecksumPreset p)
    {
        Presets.Remove(p);
        Save();
    }

    /// <summary>
    /// Tests every preset of the right size against an unmodified original: a preset fits when the original's
    /// stored checksums are all correct under it. Best fits first.
    /// </summary>
    public List<PresetFit> FindFits(BinaryImage original)
    {
        var fits = new List<PresetFit>();
        foreach (var p in Presets.Where(p => p.FileSize == 0 || p.FileSize == original.Length))
        {
            int valid = 0;
            foreach (var b in p.Blocks)
            {
                try { if (ChecksumEngine.Verify(original, b).IsValid) valid++; }
                catch (InvalidOperationException) { }
            }
            fits.Add(new PresetFit(p, valid, p.Blocks.Count));
        }
        return fits.OrderByDescending(f => f.AllValid).ThenByDescending(f => f.ValidBlocks).ToList();
    }
}
