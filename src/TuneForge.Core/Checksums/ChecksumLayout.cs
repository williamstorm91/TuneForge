using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using TuneForge.Core.Binary;

namespace TuneForge.Core.Checksums;

/// <summary>One block of a layout that does not verify: what was stored, what it should be.</summary>
public sealed record LayoutBlockResult(ChecksumBlock Block, uint Stored, uint Calculated, bool IsValid);

/// <summary>
/// A set of checksum blocks that belong to one ECU and software version, portable between projects and machines.
///
/// Why a separate file instead of discovering the checksums: real ECUs keep their checksum layout in code, not in a
/// pattern that can be recognised. Bosch ME7.x, for example, stores the covered ranges as per-ROM constants that its
/// own checksum routine reads, so two ROMs of the same family can differ. A layout records what a working tool or a
/// tuner has established for a specific ROM, and this class can read one straight out of an ME7Sum <c>.ini</c> file.
///
/// Files are JSON (see <c>docs/checksum-layouts.md</c>):
/// <code>
/// { "format": "tuneforge-checksum-layout", "version": 1, "name": "Bosch ME7.5 8D0907551M",
///   "family": "Bosch ME7.x", "source": "ME7Sum 8D0907551M.ini", "baseAddress": 2147483648,
///   "imageSize": 524288, "blocks": [ … ChecksumBlock … ] }
/// </code>
/// </summary>
public sealed class ChecksumLayout
{
    public const string FormatId = "tuneforge-checksum-layout";
    public const int CurrentVersion = 1;
    public const string Extension = ".tfchk";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Always <see cref="FormatId"/>; checked on load so a wrong file fails loudly.</summary>
    public string Format { get; set; } = FormatId;
    public int Version { get; set; } = CurrentVersion;
    public string Name { get; set; } = "";

    /// <summary>ECU family the layout is for, e.g. "Bosch ME7.x"; informational.</summary>
    public string Family { get; set; } = "";

    /// <summary>Where the layout came from, e.g. "ME7Sum 8D0907551M.ini" or the project it was exported from.</summary>
    public string Source { get; set; } = "";

    /// <summary>Address of the image's first byte (0 for raw dumps, 0x80000000 for ME7 flash).</summary>
    public uint BaseAddress { get; set; }

    /// <summary>Image size the layout was made for; 0 means "any".</summary>
    public int ImageSize { get; set; }

    public List<ChecksumBlock> Blocks { get; set; } = [];

    /// <summary>Things the reader had to skip or could not read (e.g. a range outside the file it was built from).</summary>
    public List<string> Warnings { get; set; } = [];

    public static ChecksumLayout FromProject(Projects.Project project, string name = "")
    {
        var layout = new ChecksumLayout
        {
            Name = name.Length > 0 ? name : project.Name,
            Family = project.Info.EcuName,
            Source = $"project {project.Name}",
            BaseAddress = project.BaseAddress,
            ImageSize = project.Original.Image.Length,
            Blocks = project.Checksums.Select(b => b.Clone()).ToList(),
        };
        return layout;
    }

    // ---------------- verification ----------------

    /// <summary>Checks every block against an image and returns the details, in list order.</summary>
    public List<LayoutBlockResult> Verify(BinaryImage image)
    {
        var results = new List<LayoutBlockResult>(Blocks.Count);
        foreach (var b in Blocks)
        {
            try
            {
                var r = ChecksumEngine.Verify(image, b);
                results.Add(new LayoutBlockResult(b, r.Stored, r.Calculated, r.IsValid));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                results.Add(new LayoutBlockResult(b, 0, 0, false));
            }
        }
        return results;
    }

    /// <summary>True if the layout fits the image's size (or states no size) and the image is at least as large as the highest block.</summary>
    public bool Fits(BinaryImage image) =>
        (ImageSize == 0 || ImageSize == image.Length)
        && Blocks.All(b => b.StoreAddress + b.ResultSize <= image.Length
                           && b.Ranges.All(r => r.Start >= 0 && r.End <= image.Length)
                           && (b.ComplementAddress is not { } c || c + b.ResultSize <= image.Length));

    // ---------------- ME7Sum ini ----------------

    /// <summary>
    /// Builds a layout from an ME7Sum configuration file (the <c>*.ini</c> that ships with that tool for a ROM).
    /// The ini names where the ROM keeps its descriptor tables; the ranges themselves are read from the ROM, exactly
    /// as ME7Sum reads them, so the resulting layout is verified against the file it was built from.
    ///
    /// ME7 semantics, taken from me7sum.c: a block checksum is the sum of 16-bit <b>little-endian</b> words from
    /// <c>start/2</c> to <c>end/2</c> inclusive in a 32-bit accumulator, stored as a <c>value/~value</c> pair; the three
    /// CRCs are standard CRC-32 over <c>[start, end]</c> inclusive with the value stored as a little-endian u32.
    /// </summary>
    public static ChecksumLayout FromMe7SumIni(string iniPath, ReadOnlySpan<byte> rom, string name = "")
    {
        var ini = IniFile.Parse(File.ReadAllText(iniPath));
        return FromMe7SumIni(ini, rom, name.Length > 0 ? name : Path.GetFileNameWithoutExtension(iniPath), Path.GetFileName(iniPath));
    }

    private static ChecksumLayout FromMe7SumIni(IniFile ini, ReadOnlySpan<byte> rom, string name, string source)
    {
        uint baseAddr = ini.Uint("rom_firmware_start");
        uint mainTable = ini.Uint("rom_checksum_offset");
        uint mainFinal = ini.Uint("rom_checksum_final");
        uint blockStart = ini.Uint("rom_checksum_block_start");
        int blockLen = (int)ini.Uint("rom_checksum_block_len", 0x10);
        if (blockLen < 16 || blockLen > 0x100) throw new FormatException($"rom_checksum_block_len {blockLen} is not a sensible descriptor size.");

        var layout = new ChecksumLayout
        {
            Name = name, Family = "Bosch ME7.x", Source = source,
            BaseAddress = baseAddr, ImageSize = rom.Length,
        };

        int length = rom.Length;
        bool InFile(uint address, out int offset)
        {
            long o = address >= baseAddr && baseAddr != 0 ? address - baseAddr : address;
            offset = (int)Math.Clamp(o, int.MinValue, int.MaxValue);
            return o >= 0 && o < length;
        }
        int Offset(uint address, string what)
        {
            if (InFile(address, out int o)) return o;
            throw new FormatException($"{what} 0x{address:X} is outside the {length:N0}-byte file.");
        }

        // main ROM checksum: two ranges, one value/~value pair
        if (mainTable != 0 && mainFinal != 0)
        {
            int t = Offset(mainTable, "rom_checksum_offset");
            if (t + 16 > rom.Length) throw new FormatException("The checksum table does not fit in the file.");
            var ranges = new List<ByteRange>(2);
            for (int k = 0; k < 2; k++)
            {
                uint start = ChecksumMath.ReadU32(rom, t + k * 8, false);
                uint end = ChecksumMath.ReadU32(rom, t + k * 8 + 4, false);
                if (start == end) continue; // an unused half of the table
                if (!InFile(start, out int rs) || !InFile(end, out int re) || re <= rs)
                {
                    layout.Warnings.Add($"Checksum table entry {k + 1} (0x{start:X}-0x{end:X}) is not inside this file; the ini does not belong to it.");
                    continue;
                }
                ranges.Add(Me7Range(rs, re));
            }
            if (ranges.Count > 0)
            {
                int store = Offset(mainFinal, "rom_checksum_final");
                layout.Blocks.Add(new ChecksumBlock
                {
                    Name = "Main checksum",
                    Algorithm = ChecksumAlgorithm.Sum16Wide,
                    Ranges = ranges,
                    StoreAddress = store,
                    StoreSize = 4,
                    Endianness = Endianness.Little,
                    // the value is the sum itself; the engine writes its inverse to ComplementAddress
                    ComplementAddress = store + 4,
                    IncludeStoredBytes = true,
                });
            }
        }

        // multipoint blocks: 16-byte descriptors of start, end, value, ~value, terminated by 0xFFFFFFFF
        if (blockStart != 0)
        {
            int at = Offset(blockStart, "rom_checksum_block_start");
            for (int i = 0; i < 64 && at + 16 <= rom.Length; i++, at += blockLen)
            {
                uint start = ChecksumMath.ReadU32(rom, at, false);
                if (start == 0xFFFFFFFF) break; // terminator
                uint end = ChecksumMath.ReadU32(rom, at + 4, false);
                if (start >= end) break;       // not a descriptor: stop rather than invent one
                if (!InFile(start, out int rs) || !InFile(end, out int re) || re <= rs)
                {
                    layout.Warnings.Add($"Multipoint descriptor {i + 1} (0x{start:X}-0x{end:X}) is not inside this file; stopping there.");
                    break;
                }
                layout.Blocks.Add(new ChecksumBlock
                {
                    Name = $"Block {i + 1} 0x{rs:X}-0x{re:X}",
                    Algorithm = ChecksumAlgorithm.Sum16Wide,
                    Ranges = [Me7Range(rs, re)],
                    StoreAddress = at + 8,
                    StoreSize = 4,
                    Endianness = Endianness.Little,
                    ComplementAddress = at + 12,
                    // the descriptor for the block that holds this table sits inside its own range
                    IncludeStoredBytes = true,
                });
            }
        }

        // three CRC-32 ranges stored as plain little-endian u32
        for (int i = 1; i <= 3; i++)
        {
            uint start = ini.Uint($"rom_crc{i}_start");
            uint end = ini.Uint($"rom_crc{i}_end");
            uint store = ini.Uint($"rom_crc{i}");
            if (start == 0 || end == 0 || store == 0) continue;
            int rs = Offset(start, $"rom_crc{i}_start"), re = Offset(end, $"rom_crc{i}_end"), st = Offset(store, $"rom_crc{i}");
            if (re < rs) throw new FormatException($"rom_crc{i}: end 0x{end:X} is before start 0x{start:X}.");
            layout.Blocks.Add(new ChecksumBlock
            {
                Name = $"CRC {i} 0x{rs:X}-0x{re:X}",
                Algorithm = ChecksumAlgorithm.Crc32,
                Ranges = [new ByteRange(rs, re + 1)], // ME7 sums the end address too
                StoreAddress = st,
                StoreSize = 4,
                Endianness = Endianness.Little,
            });
        }

        if (layout.Blocks.Count == 0)
            throw new FormatException(layout.Warnings.Count > 0
                ? "None of the checksums this ini describes are inside the file: " + layout.Warnings[0]
                : "The ini defines no checksums (no rom_checksum_offset/final, rom_checksum_block_start or rom_crc*).");
        return layout;
    }

    /// <summary>
    /// ME7 sums 16-bit words from start/2 to end/2 inclusive, so an odd end address still pulls in the following byte
    /// and the range always starts on the even byte before <paramref name="start"/>.
    /// </summary>
    private static ByteRange Me7Range(int start, int end) => new(start & ~1, (end & ~1) + 2);

    // ---------------- ME7, read out of the ROM itself ----------------

    /// <summary>What <see cref="FromMe7Rom"/> found in a ROM.</summary>
    public sealed record Me7Discovery(
        int MultipointTable, int MultipointBlocks, int MainTable, int MainStore,
        List<ByteRange> MainRanges, List<string> Notes);

    /// <summary>
    /// Builds a layout from the checksum tables inside a Bosch ME7 ROM, so no per-ECU <c>.ini</c> is needed.
    ///
    /// Two things are looked for, both of them structures rather than values, because a ROM whose map data has been
    /// edited carries stale checksums and their values can never be matched:
    ///
    ///  * the multipoint table: the longest run of 16-byte descriptors <c>start, end, value, ~value</c> at a fixed
    ///    stride, with both addresses inside the image and the pair complementary, ended by 0xFFFFFFFF;
    ///  * the main checksum's table: a 16-byte window of two ranges where the first starts at the firmware base and the
    ///    second ends at the last byte of the image. ME7 skips the calibration window in between, so exactly one such
    ///    window exists in a ME7.5 image; the value/~value pair is then the complementary pair stored inside that gap.
    ///
    /// The blocks are ordered so that nested checksums are written before the checksums that cover them: multipoint
    /// blocks in table order first, the main checksum last.
    /// </summary>
    public static ChecksumLayout FromMe7Rom(ReadOnlySpan<byte> rom, uint baseAddress = 0x00800000, string name = "") =>
        FromMe7Rom(rom, baseAddress, name, out _);

    public static ChecksumLayout FromMe7Rom(ReadOnlySpan<byte> rom, uint baseAddress, string name, out Me7Discovery discovery)
    {
        int length = rom.Length;
        long last = baseAddress + length - 1L;
        var notes = new List<string>();

        // ---- multipoint descriptors: the longest plausible chain -------------------------------
        int tableAt = -1, count = 0;
        const int MaxDescriptors = 4096;      // a 1 MB ROM needs 64; the cap bounds the walk on a crafted file
        for (int o = 0; o + 16 <= length; o += 2)
        {
            int run = 0;
            for (int at = o; at + 16 <= length && run < MaxDescriptors; at += 16, run++)
            {
                uint start = ChecksumMath.ReadU32(rom, at, false);
                uint end = ChecksumMath.ReadU32(rom, at + 4, false);
                uint value = ChecksumMath.ReadU32(rom, at + 8, false);
                uint inverse = ChecksumMath.ReadU32(rom, at + 12, false);
                if (!Plausible(start, end) || inverse != ~value) break;
            }
            if (run > count) { count = run; tableAt = o; }
            bool Plausible(uint start, uint end) =>
                start >= baseAddress && end > start && end <= last && (end - baseAddress) < length;
        }
        if (count < 4) { tableAt = -1; count = 0; notes.Add("no multipoint descriptor table found"); }
        else notes.Add($"{count} multipoint descriptors at 0x{tableAt:X}");

        // ---- main checksum: two ranges, first at the base, second ending at the last byte -------
        int mainTable = -1, mainStore = -1;
        var mainRanges = new List<ByteRange>();
        for (int o = 0; o + 16 <= length && mainTable < 0; o += 2)
        {
            uint s1 = ChecksumMath.ReadU32(rom, o, false), e1 = ChecksumMath.ReadU32(rom, o + 4, false);
            uint s2 = ChecksumMath.ReadU32(rom, o + 8, false), e2 = ChecksumMath.ReadU32(rom, o + 12, false);
            if (s1 != baseAddress || e2 < last - 0x2000 || e2 > last) continue;
            if (!(s1 < e1 && e1 < s2 && s2 <= e2)) continue;
            if ((e1 - baseAddress) >= length || (e2 - baseAddress) >= length) continue;
            mainTable = o;
            mainRanges.Add(Me7Range((int)(s1 - baseAddress), (int)(e1 - baseAddress)));
            mainRanges.Add(Me7Range((int)(s2 - baseAddress), (int)(e2 - baseAddress)));

            // The pair is stored inside one of the two ranges it covers, so v and ~v are part of the sum and cancel.
            //
            // ME7 keeps it in the last 32 bytes of the image (1 MB: 0xFFFE0, 512 KB: 0x7FFE0), so that is where it is
            // looked for first. Scanning for the first complementary pair instead is not good enough: several ROMs
            // carry a second copy of the pair further up, and taking that one produced a checksum definition that
            // reported a correct ROM as broken.
            int tail = length - 0x20;
            if (tail >= 0 && tail + 8 <= length)
            {
                uint tailValue = ChecksumMath.ReadU32(rom, tail, false);
                if (tailValue != 0 && tailValue != 0xFFFFFFFF && ChecksumMath.ReadU32(rom, tail + 4, false) == ~tailValue)
                    mainStore = tail;
            }
            foreach (var r in mainRanges)
            {
                for (int at = r.Start & ~1; at + 8 <= r.End && mainStore < 0; at += 2)
                {
                    uint value = ChecksumMath.ReadU32(rom, at, false);
                    if (value == 0 || value == 0xFFFFFFFF) continue;
                    if (ChecksumMath.ReadU32(rom, at + 4, false) == ~value) mainStore = at;
                }
                if (mainStore >= 0) break;
            }
            if (mainStore < 0) notes.Add("the main checksum table was found but its value/~value pair was not");
            else notes.Add($"main checksum over 0x{mainRanges[0].Start:X}-0x{mainRanges[0].End - 1:X} and " +
                           $"0x{mainRanges[1].Start:X}-0x{mainRanges[1].End - 1:X}, stored at 0x{mainStore:X}");
        }
        if (mainTable < 0) notes.Add("no main checksum range table found");

        if (tableAt < 0 && mainStore < 0)
            throw new FormatException("No ME7 checksum tables found in this file: " + string.Join("; ", notes));

        var layout = new ChecksumLayout
        {
            Name = name.Length > 0 ? name : "ME7 (from the ROM)",
            Family = "Bosch ME7.x",
            Source = tableAt >= 0 ? $"multipoint table at 0x{tableAt:X}" : "main range table",
            BaseAddress = baseAddress,
            ImageSize = length,
        };
        layout.Warnings.AddRange(notes);

        // descriptor order is address order, so a block that contains this table is written after the values it covers
        for (int i = 0; i < count; i++)
        {
            int at = tableAt + i * 16;
            uint start = ChecksumMath.ReadU32(rom, at, false);
            int rs = (int)(start - baseAddress), re = (int)(ChecksumMath.ReadU32(rom, at + 4, false) - baseAddress);
            layout.Blocks.Add(new ChecksumBlock
            {
                Name = $"Block {i + 1} 0x{(uint)(rs + (int)baseAddress):X}-0x{(uint)(re + (int)baseAddress):X}",
                Algorithm = ChecksumAlgorithm.Sum16Wide,
                Ranges = [Me7Range(rs, re)],
                StoreAddress = at + 8,
                StoreSize = 4,
                Endianness = Endianness.Little,
                ComplementAddress = at + 12,
                IncludeStoredBytes = true,
            });
        }
        if (mainStore >= 0)
            layout.Blocks.Add(new ChecksumBlock
            {
                Name = "Main checksum",
                Algorithm = ChecksumAlgorithm.Sum16Wide,
                Ranges = mainRanges,
                StoreAddress = mainStore,
                StoreSize = 4,
                Endianness = Endianness.Little,
                ComplementAddress = mainStore + 4,
                IncludeStoredBytes = true,
            });

        discovery = new Me7Discovery(tableAt, count, mainTable, mainStore, mainRanges, notes);
        return layout;
    }

    /// <summary>
    /// Reads the layout out of a ROM and hands it back only if it explains every checksum in that file exactly - the same
    /// rule as everywhere else, that a checksum definition is trusted because it reproduces an original byte for byte,
    /// not because it came from a file that looks like the right one. A ROM whose map data was edited after its
    /// checksums were written therefore yields nothing: those checksums are stale, and adopting them would make the app
    /// report a correct file as broken.
    /// </summary>
    public static bool TryAdoptFromMe7Rom(BinaryImage original, uint baseAddress, out ChecksumLayout layout, out string reason)
    {
        try
        {
            layout = FromMe7Rom(original.Span, baseAddress, "ME7 (read from this ROM)");
        }
        catch (FormatException ex)
        {
            layout = null!;
            reason = ex.Message;
            return false;
        }

        var results = layout.Verify(original);
        int bad = results.Count(r => !r.IsValid);
        if (results.Count < 4)
        {
            reason = $"only {results.Count} checksum(s) were found";
            return false;
        }
        if (bad > 0)
        {
            reason = $"{bad} of {results.Count} checksums do not reproduce this file, so it has been edited since they " +
                     "were written; they are not adopted";
            return false;
        }
        reason = $"{results.Count} checksums, all correct on this file";
        return true;
    }

    // ---------------- file I/O ----------------

    public static ChecksumLayout Load(string path) => Parse(File.ReadAllText(path));

    public static ChecksumLayout Parse(string json)
    {
        var layout = JsonSerializer.Deserialize<ChecksumLayout>(json, Json)
                     ?? throw new InvalidDataException("The layout file is empty.");
        if (layout.Format != FormatId)
            throw new InvalidDataException($"Not a TuneForge checksum layout (format '{layout.Format}').");
        if (layout.Version > CurrentVersion)
            throw new InvalidDataException($"The layout was written by a newer TuneForge (version {layout.Version}).");
        return layout;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public void Save(string path) => File.WriteAllText(path, ToJson());

    // ---------------- tiny INI reader ----------------

    /// <summary>Reads the <c>key = value</c> files ME7Sum uses: sections in brackets, <c>;</c> and <c>#</c> comments, hex or decimal numbers.</summary>
    private sealed class IniFile(Dictionary<string, string> values)
    {
        public static IniFile Parse(string text)
        {
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line[0] is ';' or '#' or '[') continue; // section names carry no information we need
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line[..eq].Trim();
                string value = line[(eq + 1)..];
                int comment = value.IndexOfAny([';', '#']);
                if (comment >= 0) value = value[..comment];
                if (key.Length > 0) values[key] = value.Trim();
            }
            return new IniFile(values);
        }

        public uint Uint(string key, uint fallback = 0)
        {
            if (!values.TryGetValue(key, out var text) || text.Length == 0) return fallback;
            text = text.Trim();
            if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return uint.Parse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            // ME7Sum writes some values as plain 8000 hex without a prefix; a bare number with letters is hex
            if (text.Any(char.IsLetter))
                return uint.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return uint.Parse(text, CultureInfo.InvariantCulture);
        }

        public string Text(string key) => values.GetValueOrDefault(key, "");
    }
}
