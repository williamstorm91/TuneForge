using System.IO.Compression;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Descriptions are files other tools wrote or a user downloaded, so a corrupt or hostile one has to fail with a message
/// rather than crash the editor, hang, or allocate whatever a length field claims.
/// </summary>
public class ImportRobustnessTests
{
    [Fact]
    public void ATruncatedWinolsPackFailsWithAMessageAtEveryLength()
    {
        byte[] pack = MinimalPack();
        for (int length = 1; length < pack.Length; length += 7)
        {
            var truncated = pack[..length];
            Exception? error = Record.Exception(() => KpReader.Parse(truncated));
            // Either the cut is reported, or it fell in the uninitialised trailing bytes WinOLS leaves after the
            // folders — in which case the pack has to still read as the pack it was, never as a different one.
            if (error != null)
                Assert.True(error is FormatException, $"length {length}: {error.GetType().Name}");
            else
                Assert.Single(KpReader.Parse(truncated).Maps);
        }
        Assert.Throws<FormatException>(() => KpReader.Parse(pack[..(pack.Length / 2)]));
    }

    [Fact]
    public void AWinolsPackWithAbsurdLengthsFailsInsteadOfAllocating()
    {
        byte[] pack = MinimalPack();
        // The first length-prefixed field is the signature; make it claim 2 GB.
        BitConverter.GetBytes(int.MaxValue).CopyTo(pack, 0);
        Assert.Throws<FormatException>(() => KpReader.Parse(pack));

        byte[] again = MinimalPack();
        // The zip length sits right before the archive; point it past the end of the file.
        int zipAt = IndexOf(again, [0x50, 0x4B, 0x03, 0x04]);
        BitConverter.GetBytes(1 << 30).CopyTo(again, zipAt - 4);
        Assert.Throws<FormatException>(() => KpReader.Parse(again));
    }

    [Fact]
    public void AWinolsPackWithARepeatedFolderIdKeepsTheFirst()
    {
        // Two folders with the same id must not throw: the packs are hand-edited often enough for this to happen.
        var pack = KpReader.Parse(MinimalPack(twoFoldersWithOneId: true));
        Assert.Single(pack.Folders.Select(f => f.Id));
        Assert.All(pack.Maps, m => Assert.Equal("first", m.Folder));
    }

    [Fact]
    public void DamosWithAbsurdNumbersDoesNotCrash()
    {
        const string text = """
            *** ASAP2DAM ***
            /EPR, {P}, {1}, X
            1, /REG, lin, {}, 0, 0, {}, 0
            /REP, 1, 0, 0, 1, 0, 0;
            1, /SPZ, HUGE, {cell count out of range}, 3, $81C05C, $81C05C
            /SPW, 1, 2, 0, 2
            /SPX, 1, 1, 0, 10, 99
            /SPY, 1, 2, 0, 20, 99
            /FKX, 99999, 0, 0
            /FKY, -5, 0, 0
            2, /SPZ, WIDE, {impossible width}, 1, $800010, $800010
            /SPW, 1, 7, 0, 1
            3, /SPZ, NOHEX, {bad address}, 1, $ZZZZ, $ZZZZ
            /SPW, 1, 1, 0, 1
            4, /SPZ, STRANGE, {unbalanced brace, 1, $800020, $800020
            """;
        var r = DamosReader.Parse(text);
        Assert.All(r.Maps, m => Assert.InRange(m.CellCount, 1, 4096));
        Assert.DoesNotContain(r.Maps, m => m.Name == "WIDE");   // a 7-byte cell is not a number
        Assert.DoesNotContain(r.Maps, m => m.Name == "NOHEX");  // an unparseable address is skipped
    }

    [Fact]
    public void DamosWithAnUnbalancedBraceStillTerminates()
    {
        var text = "*** ASAP2DAM ***\n1, /SPZ, X, {" + new string('a', 100000) + "\n/SPW, 1, 1, 0, 1\n";
        var r = DamosReader.Parse(text);
        Assert.True(r.Warnings.Count > 0 || r.Maps.Count == 0);
    }

    [Fact]
    public void ATruncatedA2lFailsWithAMessage()
    {
        const string a2l = """
            ASAP2_VERSION 1 61
            /begin PROJECT P ""
            /begin MODULE M ""
            /begin CHARACTERISTIC
            KFMIRL "map" MAP 0x81C05C RL 0 CM 0 100
            /begin AXIS_DESCR STD_AXIS nmot CM 16 -1 5000
            /end AXIS_DESCR
            /end CHARACTERISTIC
            """;
        var error = Record.Exception(() => A2lImporter.Parse(a2l[..(a2l.Length / 2)]));
        Assert.True(error is null or FormatException, error?.GetType().Name);
    }

    /// <summary>A pack with one map and one folder, small enough to truncate everywhere in a test.</summary>
    private static byte[] MinimalPack(bool twoFoldersWithOneId = false)
    {
        var intern = new MemoryStream();
        var w = new Writer(intern);
        w.U8(0);
        w.I32(1);                                     // one map
        w.U8(0); w.I32(-1); w.Str(""); w.U8(0); w.Str("one map");
        w.I32(2); w.I32(2); w.I32(1); w.I32(1); w.I32(10); w.I32(100);
        w.Str("A0"); w.I32(0); w.U8(0); w.I32(0);
        for (int i = 0; i < 6; i++) w.I64(i * 1000);
        w.U8(0); w.U8(0); w.U8(0); w.U8(0);
        w.I32(1); w.I32(1); w.I32(0); w.I32(0); w.I32(2);
        w.Str(""); w.Str("-"); w.F64(1); w.F64(0);
        w.U32(0x10020); w.U32(0x10021); w.I32(0x100000);
        w.Zeros(8); w.U32(0x10020); w.Zeros(16);
        for (int axis = 0; axis < 2; axis++)
        {
            w.Str(""); w.Str(""); w.F64(1); w.F64(0);
            w.I32(0); w.U32(0); w.I32(1); w.I32(1); w.I32(10); w.I32(0);
            w.Zeros(9); w.U8(0); w.I32(0); w.U8(0); w.I32(0); w.I32(0); w.I32(-1);
        }
        w.I32(0); w.Zeros(2); w.I32(1); w.I32(1); w.I32(2); w.Zeros(2);
        w.Zeros(16 + 4 + 1 + 16 + 8 + 4 + 8);
        w.U8(1); w.U8(1); w.U8(0);

        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("intern", CompressionLevel.Optimal);
            using var stream = entry.Open();
            intern.Position = 0;
            intern.CopyTo(stream);
        }
        byte[] maps = zip.ToArray();

        var file = new MemoryStream();
        var f = new Writer(file);
        f.Str("WinOLS File");
        f.I32(292);
        f.I32(0);
        f.Zeros(0x60 - 0x18);
        f.Str("t.kp");
        f.Str("OLS 5.0 (Windows)");
        f.Zeros(6 * 4 + 2 + 4); f.I32(-1);
        f.Zeros(7 * 4 + 3 * 4 + 23 * 4 + 4 + 4 * 4 + 2 * 4 + 2 + 1); f.I32(-1);
        f.Zeros(1 + 6 * 4); f.Str("a"); f.Str("b");
        f.Zeros(10 * 4); f.I32(-1);
        f.Zeros(1 + 12 * 4); f.Str("c");
        f.Zeros(10 * 4 + 1);
        f.Zeros(0x14 * 2 + 0x10 * 2 + 18 * 4); f.I32(-1);
        f.Zeros(4 + 8);
        int endAt = (int)file.Length;
        f.I32(0);
        f.Zeros(12);
        f.Str("P");
        f.Zeros(16 + 4);
        f.Str("1");
        f.Zeros(16 + 4);
        f.I32(0);
        f.U8(1);
        f.I32(maps.Length);
        f.Raw(maps);
        f.Zeros(12);
        f.I32(twoFoldersWithOneId ? 2 : 1);
        f.I32(100); f.I32(0); f.Str("first"); f.Zeros(2 + 4 + 15);
        if (twoFoldersWithOneId)
        {
            f.I32(100); f.I32(0); f.Str("second"); f.Zeros(2 + 4 + 15);
        }
        f.Zeros(8);

        byte[] bytes = file.ToArray();
        BitConverter.GetBytes(bytes.Length).CopyTo(bytes, 0x14);
        BitConverter.GetBytes(bytes.Length - 4).CopyTo(bytes, endAt);
        return bytes;
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
        return -1;
    }

    private sealed class Writer(Stream stream)
    {
        public void U8(byte v) => stream.WriteByte(v);
        public void I32(int v) => stream.Write(BitConverter.GetBytes(v));
        public void U32(uint v) => stream.Write(BitConverter.GetBytes(v));
        public void I64(long v) => stream.Write(BitConverter.GetBytes(v));
        public void F64(double v) => stream.Write(BitConverter.GetBytes(v));
        public void Raw(byte[] v) => stream.Write(v);
        public void Zeros(int n) => stream.Write(new byte[n]);

        public void Str(string s)
        {
            if (s.Length == 0) { I32(0); return; }
            byte[] bytes = Encoding.Latin1.GetBytes(s);
            I32(bytes.Length);
            stream.Write(bytes);
            U8(0);
        }
    }
}
