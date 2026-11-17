using System.Globalization;
using System.Text;

namespace TuneForge.Core.Binary;

public enum FirmwareFormat
{
    Raw,
    IntelHex,
    SRecord,
}

/// <summary>A flash image read from a file, with the address its first byte belongs at.</summary>
public sealed record FirmwareImage(byte[] Data, uint BaseAddress, FirmwareFormat Format, int GapBytes = 0);

/// <summary>
/// Reads and writes raw dumps, Intel HEX and Motorola S-record files. Text formats are recognised by content, not
/// extension (some tools save raw dumps as .hex). Gaps between records are filled with 0xFF, like erased flash.
/// </summary>
public static class FirmwareFile
{
    public const byte Fill = 0xFF;

    /// <summary>Largest image a text file may describe (guards against a stray far-away record).</summary>
    public const int MaxSize = 64 << 20;

    public static FirmwareImage Load(string path) => Parse(File.ReadAllBytes(path));

    public static FirmwareImage Parse(byte[] bytes)
    {
        var format = Detect(bytes);
        if (format == FirmwareFormat.Raw) return new FirmwareImage(bytes, 0, FirmwareFormat.Raw);
        string text = Encoding.ASCII.GetString(bytes);
        var records = format == FirmwareFormat.IntelHex ? ParseIntelHex(text) : ParseSRecord(text);
        return Assemble(records, format);
    }

    /// <summary>Intel HEX if every non-empty line starts with ':', S-record if every one starts with 'S' + digit.</summary>
    public static FirmwareFormat Detect(ReadOnlySpan<byte> bytes)
    {
        int n = Math.Min(bytes.Length, 4096);
        if (n == 0) return FirmwareFormat.Raw;
        for (int i = 0; i < n; i++)
            if (bytes[i] is not ((>= 0x20 and < 0x7F) or (byte)'\r' or (byte)'\n' or (byte)'\t')) return FirmwareFormat.Raw;
        var lines = Encoding.ASCII.GetString(bytes[..n]).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (n < bytes.Length && lines.Count > 1) lines.RemoveAt(lines.Count - 1); // last line may be cut off
        if (lines.Count == 0) return FirmwareFormat.Raw;
        if (lines.All(l => l[0] == ':')) return FirmwareFormat.IntelHex;
        if (lines.All(l => l.Length >= 2 && l[0] == 'S' && char.IsDigit(l[1]))) return FirmwareFormat.SRecord;
        return FirmwareFormat.Raw;
    }

    private static FirmwareImage Assemble(List<(uint Address, byte[] Data)> records, FirmwareFormat format)
    {
        if (records.Count == 0) throw new InvalidDataException("The file contains no data records.");
        uint lo = records.Min(r => r.Address);
        ulong hi = records.Max(r => (ulong)r.Address + (ulong)r.Data.Length);
        if (hi - lo > MaxSize) throw new InvalidDataException($"The records span {(hi - lo) / (1 << 20)} MB (0x{lo:X}–0x{hi:X}); that is too large for one image.");
        var data = new byte[hi - lo];
        Array.Fill(data, Fill);
        var covered = new bool[data.Length];
        foreach (var (a, d) in records)
        {
            d.CopyTo(data, a - lo);
            Array.Fill(covered, true, (int)(a - lo), d.Length);
        }
        return new FirmwareImage(data, lo, format, covered.Count(c => !c));
    }

    // ---------- Intel HEX ----------

    private static List<(uint, byte[])> ParseIntelHex(string text)
    {
        var records = new List<(uint, byte[])>();
        uint upper = 0;
        int lineNo = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0) continue;
            var b = HexBytes(line.AsSpan(1), lineNo);
            if (b.Length < 5 || b.Length != b[0] + 5) throw new InvalidDataException($"Line {lineNo}: record length does not match.");
            if ((byte)b.Sum(x => x) != 0) throw new InvalidDataException($"Line {lineNo}: checksum error.");
            int len = b[0];
            uint offset = (uint)(b[1] << 8 | b[2]);
            switch (b[3])
            {
                case 0x00: records.Add((upper + offset, b[4..(4 + len)])); break;
                case 0x01: return records;
                case 0x02: upper = (uint)(b[4] << 8 | b[5]) << 4; break;   // extended segment address
                case 0x04: upper = (uint)(b[4] << 8 | b[5]) << 16; break;  // extended linear address
                case 0x03: case 0x05: break;                               // start address: ignored
                default: throw new InvalidDataException($"Line {lineNo}: unknown record type {b[3]:X2}.");
            }
        }
        return records;
    }

    public static string WriteIntelHex(ReadOnlySpan<byte> data, uint baseAddress, int bytesPerLine = 32)
    {
        var sb = new StringBuilder();
        uint? upper = null;
        for (int i = 0; i < data.Length;)
        {
            uint addr = baseAddress + (uint)i;
            if (upper != addr >> 16)
            {
                upper = addr >> 16;
                Record(sb, 0, 0x04, [(byte)(upper >> 8), (byte)upper.Value]);
            }
            // a line never crosses a 64 KB boundary
            int n = (int)Math.Min(Math.Min(bytesPerLine, data.Length - i), 0x10000 - (addr & 0xFFFF));
            Record(sb, (ushort)(addr & 0xFFFF), 0x00, data.Slice(i, n));
            i += n;
        }
        sb.Append(":00000001FF\r\n");
        return sb.ToString();

        static void Record(StringBuilder sb, ushort offset, byte type, ReadOnlySpan<byte> payload)
        {
            int sum = payload.Length + (offset >> 8) + (offset & 0xFF) + type;
            sb.Append(':').Append(payload.Length.ToString("X2")).Append(offset.ToString("X4")).Append(type.ToString("X2"));
            foreach (byte x in payload) { sb.Append(x.ToString("X2")); sum += x; }
            sb.Append(((byte)-sum).ToString("X2")).Append("\r\n");
        }
    }

    // ---------- Motorola S-record ----------

    private static List<(uint, byte[])> ParseSRecord(string text)
    {
        var records = new List<(uint, byte[])>();
        int lineNo = 0;
        foreach (var raw in text.Split('\n'))
        {
            lineNo++;
            var line = raw.Trim();
            if (line.Length == 0) continue;
            char type = line[1];
            var b = HexBytes(line.AsSpan(2), lineNo);
            if (b.Length < 1 || b.Length != b[0] + 1) throw new InvalidDataException($"Line {lineNo}: record length does not match.");
            if ((byte)~b[..^1].Sum(x => x) != b[^1]) throw new InvalidDataException($"Line {lineNo}: checksum error.");
            int addrLen = type switch { '1' or '9' or '5' or '0' => 2, '2' or '8' or '6' => 3, '3' or '7' => 4, _ => -1 };
            if (addrLen < 0) throw new InvalidDataException($"Line {lineNo}: unknown record type S{type}.");
            if (type is '1' or '2' or '3')
            {
                uint addr = 0;
                for (int i = 1; i <= addrLen; i++) addr = addr << 8 | b[i];
                records.Add((addr, b[(1 + addrLen)..^1]));
            }
            else if (type is '7' or '8' or '9') break;
        }
        return records;
    }

    public static string WriteSRecord(ReadOnlySpan<byte> data, uint baseAddress, string header = "TuneForge", int bytesPerLine = 32)
    {
        var sb = new StringBuilder();
        Record(sb, '0', 0, 2, Encoding.ASCII.GetBytes(header));
        ulong end = baseAddress + (ulong)data.Length;
        int addrLen = end <= 0x10000 ? 2 : end <= 0x1000000 ? 3 : 4;
        char dataType = addrLen switch { 2 => '1', 3 => '2', _ => '3' };
        int count = 0;
        for (int i = 0; i < data.Length; i += bytesPerLine, count++)
            Record(sb, dataType, baseAddress + (uint)i, addrLen, data.Slice(i, Math.Min(bytesPerLine, data.Length - i)));
        if (count <= 0xFFFF) Record(sb, '5', (uint)count, 2, []);
        Record(sb, addrLen switch { 2 => '9', 3 => '8', _ => '7' }, baseAddress, addrLen, []);
        return sb.ToString();

        static void Record(StringBuilder sb, char type, uint addr, int addrLen, ReadOnlySpan<byte> payload)
        {
            int len = addrLen + payload.Length + 1, sum = len;
            sb.Append('S').Append(type).Append(len.ToString("X2"));
            for (int i = addrLen - 1; i >= 0; i--) { byte x = (byte)(addr >> (8 * i)); sb.Append(x.ToString("X2")); sum += x; }
            foreach (byte x in payload) { sb.Append(x.ToString("X2")); sum += x; }
            sb.Append(((byte)~sum).ToString("X2")).Append("\r\n");
        }
    }

    public static void Save(string path, ReadOnlySpan<byte> data, uint baseAddress, FirmwareFormat format)
    {
        switch (format)
        {
            case FirmwareFormat.IntelHex: File.WriteAllText(path, WriteIntelHex(data, baseAddress), Encoding.ASCII); break;
            case FirmwareFormat.SRecord: File.WriteAllText(path, WriteSRecord(data, baseAddress), Encoding.ASCII); break;
            default: File.WriteAllBytes(path, data.ToArray()); break;
        }
    }

    /// <summary>Format implied by a file name's extension (for saving).</summary>
    public static FirmwareFormat FormatForExtension(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".hex" or ".ihex" or ".ihx" => FirmwareFormat.IntelHex,
        ".s19" or ".s28" or ".s37" or ".srec" or ".mot" or ".sx" => FirmwareFormat.SRecord,
        _ => FirmwareFormat.Raw,
    };

    private static byte[] HexBytes(ReadOnlySpan<char> s, int lineNo)
    {
        if (s.Length % 2 != 0) throw new InvalidDataException($"Line {lineNo}: odd number of hex digits.");
        var b = new byte[s.Length / 2];
        for (int i = 0; i < b.Length; i++)
            if (!byte.TryParse(s.Slice(2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b[i]))
                throw new InvalidDataException($"Line {lineNo}: '{s.Slice(2 * i, 2)}' is not hex.");
        return b;
    }
}
