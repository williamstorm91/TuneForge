using TuneForge.Core.Binary;
using TuneForge.Core.Identification;
using TuneForge.Core.Import;

namespace TuneForge.Core.Maps;

/// <summary>One file of a bulk run.</summary>
public sealed record BulkFile(
    string Path,
    string OutputPath,
    int PositionMatches,
    int ShapeMatches,
    int Rules,
    string Note)
{
    public int Total => PositionMatches + ShapeMatches;
}

/// <summary>What a bulk run did.</summary>
public sealed record BulkResult(List<BulkFile> Files, List<string> Warnings)
{
    public int Named => Files.Count(f => f.Total > 0);
    public int Maps => Files.Sum(f => f.Total);
}

/// <summary>
/// Applies one map database to every ECU read in a folder and writes a WinOLS map list for each file it recognises.
/// This is the workshop job the database exists for: a folder of originals goes in, a folder of named definition sets
/// comes out, and the files the database does not know are listed rather than labelled with somebody else's maps.
/// </summary>
public static class MapDatabaseBulk
{
    public sealed class Options
    {
        public bool Recursive { get; set; } = true;

        /// <summary>Write a WinOLS map list (.csv) per recognised file.</summary>
        public bool WriteMapLists { get; set; } = true;

        /// <summary>Also copy the matched definitions into one combined map list, with the file name in the folder column.</summary>
        public bool WriteCombined { get; set; }

        /// <summary>Files larger than this are skipped.</summary>
        public long MaxBytes { get; set; } = 16 * 1024 * 1024;
    }

    public static BulkResult Run(string folder, MapDatabase database, string outputFolder, Options? options = null)
    {
        options ??= new Options();
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException($"No such folder: {folder}");
        Directory.CreateDirectory(outputFolder);

        var files = new List<BulkFile>();
        var warnings = new List<string>();
        var combined = new List<MapDefinition>();

        foreach (var path in FolderScan.Run(folder, null, new FolderScan.Options
                 {
                     Recursive = options.Recursive, MaxBytes = options.MaxBytes,
                 }).Select(f => f.Path))
        {
            byte[] data;
            try { data = File.ReadAllBytes(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"{Path.GetFileName(path)}: {ex.Message}");
                continue;
            }

            var image = new BinaryImage(data);
            var applied = database.Apply(image);
            string name = Path.GetFileNameWithoutExtension(path);
            string output = Path.Combine(outputFolder, name + ".maps.csv");
            string note;
            if (applied.Matches.Count == 0)
            {
                note = database.Anchors.Count > 0
                    ? "not this database: the anchor is absent"
                    : "no rule matched";
            }
            else
            {
                note = $"{applied.PositionMatches} by position, {applied.ShapeMatches} by shape";
                if (options.WriteMapLists)
                {
                    try
                    {
                        WinOlsCsv.Save(output, applied.Maps, new WinOlsCsv.Options());
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warnings.Add($"{Path.GetFileName(path)}: could not write the map list: {ex.Message}");
                        output = "";
                    }
                }
                if (options.WriteCombined)
                    foreach (var map in applied.Maps)
                        combined.Add(new MapDefinition
                        {
                            Name = map.Name, Folder = name + " / " + map.Folder, Unit = map.Unit, Description = map.Description,
                            Address = map.Address, Columns = map.Columns, Rows = map.Rows, CellType = map.CellType,
                            Endianness = map.Endianness, Scaling = map.Scaling, Min = map.Min, Max = map.Max,
                        });
            }

            files.Add(new BulkFile(path, output, applied.PositionMatches, applied.ShapeMatches, database.Rules.Count, note));
        }

        if (options.WriteCombined && combined.Count > 0)
        {
            string path = Path.Combine(outputFolder, "all-maps.csv");
            try { WinOlsCsv.Save(path, combined, new WinOlsCsv.Options()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"combined map list: {ex.Message}");
            }
        }

        return new BulkResult(files, warnings);
    }
}
