using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Projects;

/// <summary>
/// Reads and writes the open TuneForge project format (*.tfp): a zip archive containing
/// <c>project.json</c> (metadata, maps, checksums, version list) and <c>versions/{id}.bin</c> (raw images).
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".tfp";
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record VersionEntry(Guid Id, string Name, string Comment, DateTimeOffset Created, string File, string Sha256);

    private sealed record Manifest(
        int FormatVersion,
        string Name,
        ProjectInfo Info,
        DateTimeOffset Created,
        DateTimeOffset Modified,
        string SourceFileName,
        List<VersionEntry> Versions,
        List<MapDefinition> Maps,
        List<ChecksumBlock> Checksums,
        List<Bookmark>? Bookmarks = null,
        uint BaseAddress = 0,
        FirmwareFormat SourceFormat = FirmwareFormat.Raw,
        List<SavedSelection>? Selections = null);

    public static void Save(Project project, string path)
    {
        project.Modified = DateTimeOffset.UtcNow;
        string tmp = path + ".tmp";
        using (var fs = File.Create(tmp))
            Save(project, fs);
        File.Move(tmp, path, overwrite: true); // atomic replace: a crash never leaves a half-written project
    }

    public static void Save(Project project, Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        var versions = project.Versions
            .Select(v => new VersionEntry(v.Id, v.Name, v.Comment, v.Created, $"versions/{v.Id:N}.bin", v.Image.Sha256()))
            .ToList();
        var manifest = new Manifest(FormatVersion, project.Name, project.Info, project.Created, project.Modified,
            project.SourceFileName, versions, project.Maps, project.Checksums, project.Bookmarks, project.BaseAddress, project.SourceFormat, project.Selections);

        var entry = zip.CreateEntry("project.json", CompressionLevel.Optimal);
        using (var es = entry.Open())
            JsonSerializer.Serialize(es, manifest, Json);

        foreach (var (v, e) in project.Versions.Zip(versions))
        {
            var be = zip.CreateEntry(e.File, CompressionLevel.Optimal);
            using var bs = be.Open();
            bs.Write(v.Image.Span);
        }
    }

    public static Project Load(string path)
    {
        using var fs = File.OpenRead(path);
        return Load(fs);
    }

    /// <summary>
    /// The largest image a project may hold, and the largest manifest it may declare. A .tfp is a zip, so an entry can
    /// claim to inflate to gigabytes: a few hundred bytes of crafted input would otherwise be an out-of-memory crash or a
    /// filled disk. 64 MB per version covers a 4 MB ECU many times over; the manifest is metadata and gets 16 MB.
    /// </summary>
    public const long MaxVersionBytes = 64L * 1024 * 1024;
    public const long MaxManifestBytes = 16L * 1024 * 1024;

    public static Project Load(Stream stream)
    {
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var mEntry = zip.GetEntry("project.json") ?? throw new InvalidDataException("Not a TuneForge project: project.json missing.");
        if (mEntry.Length > MaxManifestBytes)
            throw new InvalidDataException($"project.json claims {mEntry.Length:N0} bytes, more than a project manifest can be.");
        Manifest m;
        using (var ms = mEntry.Open())
            m = JsonSerializer.Deserialize<Manifest>(ms, Json) ?? throw new InvalidDataException("project.json is empty.");
        if (m.FormatVersion > FormatVersion)
            throw new InvalidDataException($"Project format {m.FormatVersion} is newer than this program supports ({FormatVersion}).");

        var p = new Project
        {
            Name = m.Name,
            Info = m.Info ?? new(),
            Created = m.Created,
            Modified = m.Modified,
            SourceFileName = m.SourceFileName ?? "",
            BaseAddress = m.BaseAddress,
            SourceFormat = m.SourceFormat,
        };
        foreach (var ve in m.Versions)
        {
            var be = zip.GetEntry(ve.File) ?? throw new InvalidDataException($"Missing version data {ve.File}.");
            if (be.Length > MaxVersionBytes)
                throw new InvalidDataException(
                    $"Version '{ve.Name}' claims {be.Length:N0} bytes, more than the {MaxVersionBytes:N0}-byte limit for a version");
            using var bs = be.Open();
            using var buf = new MemoryStream();
            // CopyTo trusts the entry's declared length; a zip can lie about it, so the copy stops at the limit too
            var chunk = new byte[81920];
            long total = 0;
            int read;
            while ((read = bs.Read(chunk, 0, chunk.Length)) > 0)
            {
                total += read;
                if (total > MaxVersionBytes)
                    throw new InvalidDataException($"Version '{ve.Name}' inflates past the {MaxVersionBytes:N0}-byte limit");
                buf.Write(chunk, 0, read);
            }
            var image = new BinaryImage(buf.ToArray());
            if (!string.Equals(image.Sha256(), ve.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Version '{ve.Name}' is corrupt (hash mismatch).");
            p.Versions.Add(new ProjectVersion { Id = ve.Id, Name = ve.Name, Comment = ve.Comment, Created = ve.Created, Image = image });
        }
        if (p.Versions.Count == 0)
            throw new InvalidDataException("Project has no versions.");
        p.Maps.AddRange(m.Maps ?? []);
        p.Checksums.AddRange(m.Checksums ?? []);
        p.Bookmarks.AddRange(m.Bookmarks ?? []);
        p.Selections.AddRange(m.Selections ?? []);
        return p;
    }
}
