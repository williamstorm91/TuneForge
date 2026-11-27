using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace TuneForge.Core.Import;

/// <summary>What a slave file carries: the image, the zip entry it came from, and the job description.</summary>
public sealed record SlaveContents(byte[] Image, string ImageName, SlaveMetadata Metadata)
{
    /// <summary>SHA-256 of the image as it is in the file (upper-case hex).</summary>
    public string ComputedHash { get; } = Image.Length > 0 ? Convert.ToHexString(SHA256.HashData(Image)) : "";

    /// <summary>True when slave.xml declares a hash and it matches the image. The flashing tool checks this hash.</summary>
    public bool HashMatches => Metadata.DeclaredHash.Length > 0 && string.Equals(Metadata.DeclaredHash, ComputedHash, StringComparison.OrdinalIgnoreCase);

    /// <summary>Shannon entropy of the image in bits/byte (0–8). Near 8 means encrypted or compressed data.</summary>
    public double Entropy { get; } = ShannonEntropy(Image);

    /// <summary>
    /// The payload is not a usable ROM: it is encrypted or compressed (entropy near the 8-bit maximum). Some slave
    /// files carry a plaintext read that opens normally; others carry an encrypted image that TuneForge cannot turn
    /// into a calibration without the vendor's own tooling. Opening such an image as a ROM would just be noise.
    /// </summary>
    public bool LooksEncrypted => Image.Length >= 4096 && Entropy >= 7.9;

    private static double ShannonEntropy(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0) return 0;
        Span<long> counts = stackalloc long[256];
        foreach (byte b in data) counts[b]++;
        double e = 0, n = data.Length;
        foreach (long c in counts)
            if (c > 0) { double p = c / n; e -= p * Math.Log2(p); }
        return e;
    }
}

/// <summary>The job description in slave.xml.</summary>
public sealed record SlaveMetadata(
    string EcuName = "",
    string EcuId = "",
    string ModelId = "",
    long From = 0,
    long To = 0,
    string DataType = "",
    string DeclaredHash = "")
{
    /// <summary>Size of the address range the job declares (from and to are inclusive); 0 when no range is given.</summary>
    public long DeclaredBytes => HasRange ? To - From + 1 : 0;

    /// <summary>A range starting at address 0 is a real range, so "no range" means both ends missing or to before from.</summary>
    public bool HasRange => (From != 0 || To != 0) && To >= From;

    public string Summary()
    {
        var parts = new List<string>();
        if (EcuName.Length > 0) parts.Add(EcuName);
        if (HasRange) parts.Add($"0x{From:X8}…0x{To:X8}");
        if (DataType.Length > 0) parts.Add(DataType);
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// An Alientech slave file: a zip holding the image (<c>tuned.bin</c>, <c>original.bin</c>, …) and <c>slave.xml</c>,
/// which describes the job - the address range, the ECU, and the SHA-256 the flashing tool checks.
///
/// It is not an encrypted container, so TuneForge opens the image as an ordinary read and keeps the metadata;
/// <c>tools/slave_file.py</c> packs an edited image back into a slave file. A slave file is <b>partial by design</b>: the
/// XML declares the range the tool asked about, the image only carries the part that was sent out, and the difference is
/// reported rather than filled in.
/// </summary>
public static class SlaveFile
{
    /// <summary>Largest image accepted, counted while decompressing (the size in the zip header can lie).</summary>
    public const int MaxImageBytes = 64 << 20;

    /// <summary>Largest slave.xml accepted.</summary>
    public const int MaxXmlBytes = 1 << 20;

    private static readonly string[] ImageExtensions = [".bin", ".ori", ".mod", ".hex", ".s19"];

    public static bool LooksLikeSlave(string path)
    {
        if (!File.Exists(path)) return false;
        Span<byte> head = stackalloc byte[4];
        using var fs = File.OpenRead(path);
        return fs.ReadAtLeast(head, 4, throwOnEndOfStream: false) == 4
               && head[0] == (byte)'P' && head[1] == (byte)'K' && head[2] == 3 && head[3] == 4;
    }

    public static SlaveContents Read(string path)
    {
        using var fs = File.OpenRead(path);
        return Read(fs);
    }

    public static SlaveContents Read(Stream stream)
    {
        ZipArchive zip;
        try { zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException ex) { throw new InvalidDataException($"This is not a readable slave file: {ex.Message}", ex); }
        using (zip)
        {
            // directory entries have an empty Name; macOS adds __MACOSX/._* resource forks to zips it creates
            var files = zip.Entries.Where(e => e.Name.Length > 0 && !e.FullName.StartsWith("__MACOSX/", StringComparison.Ordinal)).ToList();
            var xmlEntry = files.FirstOrDefault(e => e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
            var candidates = files.Where(e => !e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).ToList();
            var imageEntry = candidates.FirstOrDefault(e => ImageExtensions.Any(x => e.Name.EndsWith(x, StringComparison.OrdinalIgnoreCase)))
                             ?? candidates.FirstOrDefault()
                             ?? throw new InvalidDataException("This slave file carries no image.");

            byte[] image = ReadBounded(imageEntry, MaxImageBytes, "image");
            var meta = new SlaveMetadata();
            if (xmlEntry != null)
                meta = ParseMetadata(System.Text.Encoding.UTF8.GetString(ReadBounded(xmlEntry, MaxXmlBytes, "slave.xml")));
            return new SlaveContents(image, imageEntry.Name, meta);
        }
    }

    /// <summary>Decompresses an entry, refusing it as soon as it grows past <paramref name="limit"/>.</summary>
    private static byte[] ReadBounded(ZipArchiveEntry entry, int limit, string what)
    {
        if (entry.Length > limit)
            throw new InvalidDataException($"The {what} in this slave file claims {entry.Length:N0} bytes, more than the {limit:N0} allowed.");
        using var es = entry.Open();
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = es.Read(buffer)) > 0)
        {
            if (ms.Length + n > limit)
                throw new InvalidDataException($"The {what} in this slave file decompresses to more than {limit:N0} bytes.");
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    /// <summary>Reads the job description out of slave.xml text.</summary>
    public static SlaveMetadata ParseMetadata(string xml)
    {
        static IEnumerable<string> All(string xml, string tag) =>
            Regex.Matches(xml, $@"<{Regex.Escape(tag)}(?:\s[^>]*)?>([^<]*)</{Regex.Escape(tag)}>").Select(m => m.Groups[1].Value.Trim());
        static string First(string xml, string tag) => All(xml, tag).FirstOrDefault() ?? "";
        static long Number(string text)
        {
            text = text.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return long.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long h) ? h : 0;
            return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;
        }

        // slave.xml has two <name> elements: the ECU's and the image file's ("tuned.bin"). The ECU name is the one that
        // isn't a file name.
        string ecuName = All(xml, "name").FirstOrDefault(n => !ImageExtensions.Any(x => n.EndsWith(x, StringComparison.OrdinalIgnoreCase))) ?? "";

        return new SlaveMetadata(
            EcuName: ecuName,
            EcuId: First(xml, "id"),
            ModelId: First(xml, "model-id"),
            From: Number(First(xml, "from")),
            To: Number(First(xml, "to")),
            DataType: First(xml, "type"),
            DeclaredHash: First(xml, "hash"));
    }
}
