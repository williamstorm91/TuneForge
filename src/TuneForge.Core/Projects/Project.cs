using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Projects;

/// <summary>Vehicle / ECU identification for a project.</summary>
public sealed class ProjectInfo
{
    public string VehicleType { get; set; } = "";
    public string Make { get; set; } = "";
    public string Model { get; set; } = "";
    public string Engine { get; set; } = "";
    public string EcuManufacturer { get; set; } = "";
    public string EcuName { get; set; } = "";
    public string HardwareNumber { get; set; } = "";
    public string SoftwareNumber { get; set; } = "";
    public string Customer { get; set; } = "";
    public string Notes { get; set; } = "";
}

/// <summary>A marked address with a note (WinOLS "marker"/"comment").</summary>
public sealed class Bookmark
{
    public int Offset { get; set; }
    public string Note { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>One saved state of the binary. Version 0 is always the untouched original.</summary>
public sealed class ProjectVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Comment { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public BinaryImage Image { get; set; } = new([]);
}

/// <summary>
/// A named cell selection on one map: "the top row of KFMIOP", saved so it can be selected again. WinOLS keeps these with
/// the project, and so does this - a selection is part of how somebody works on a file, not a setting of the program.
/// </summary>
public sealed class SavedSelection
{
    public string Name { get; set; } = "";
    public Guid MapId { get; set; }
    public int Row0 { get; set; }
    public int Col0 { get; set; }
    public int Row1 { get; set; }
    public int Col1 { get; set; }

    public SavedSelection Clone() => (SavedSelection)MemberwiseClone();

    /// <summary>Shape of the selection, for a list: "4x1 at (0,0)".</summary>
    public string Describe() => $"{Math.Abs(Row1 - Row0) + 1}x{Math.Abs(Col1 - Col0) + 1} at ({Row0},{Col0})";
}

/// <summary>A tuning project: the original read, its modified versions, map definitions and checksum setup.</summary>
public sealed class Project
{
    public const string OriginalVersionName = "Original";

    public string Name { get; set; } = "";
    public ProjectInfo Info { get; set; } = new();
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset Modified { get; set; } = DateTimeOffset.UtcNow;
    public string SourceFileName { get; set; } = "";

    /// <summary>ECU address of the image's first byte (from an Intel HEX / S-record file; 0 for raw dumps).</summary>
    public uint BaseAddress { get; set; }

    /// <summary>Format the original came in, offered again on export.</summary>
    public FirmwareFormat SourceFormat { get; set; } = FirmwareFormat.Raw;
    public List<ProjectVersion> Versions { get; } = [];
    public List<MapDefinition> Maps { get; } = [];
    public List<ChecksumBlock> Checksums { get; } = [];
    public List<Bookmark> Bookmarks { get; } = [];

    /// <summary>Named cell selections, kept with the project so they travel with the file.</summary>
    public List<SavedSelection> Selections { get; } = [];

    /// <summary>Adds a bookmark, or removes the one already at that offset. Returns the new bookmark or null.</summary>
    public Bookmark? ToggleBookmark(int offset, string note = "")
    {
        var existing = Bookmarks.FirstOrDefault(b => b.Offset == offset);
        if (existing != null) { Bookmarks.Remove(existing); return null; }
        var b = new Bookmark { Offset = offset, Note = note };
        Bookmarks.Add(b);
        Bookmarks.Sort((x, y) => x.Offset.CompareTo(y.Offset));
        return b;
    }

    /// <summary>Next bookmark after (or before) an offset, wrapping around.</summary>
    public Bookmark? NextBookmark(int offset, bool forward = true)
    {
        if (Bookmarks.Count == 0) return null;
        var ordered = Bookmarks.OrderBy(b => b.Offset).ToList();
        return forward
            ? ordered.FirstOrDefault(b => b.Offset > offset) ?? ordered[0]
            : ordered.LastOrDefault(b => b.Offset < offset) ?? ordered[^1];
    }

    public ProjectVersion Original => Versions[0];

    /// <summary>Creates a project from a raw dump. The dump becomes the read-only original plus a working version.</summary>
    public static Project FromBinary(byte[] data, string name, string sourceFileName = "")
    {
        var p = new Project { Name = name, SourceFileName = sourceFileName };
        p.Versions.Add(new ProjectVersion { Name = OriginalVersionName, Comment = $"Imported from {sourceFileName}", Image = new BinaryImage((byte[])data.Clone()) });
        p.Versions.Add(new ProjectVersion { Name = "Version 1", Image = new BinaryImage((byte[])data.Clone()) });
        return p;
    }

    public ProjectVersion AddVersion(string name, ProjectVersion basedOn, string comment = "")
    {
        var v = new ProjectVersion { Name = name, Comment = comment, Image = basedOn.Image.Clone() };
        Versions.Add(v);
        return v;
    }
}
