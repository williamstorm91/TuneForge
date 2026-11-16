using TuneForge.Core.Binary;
using TuneForge.Core.Library;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Tests;

public class HistoryTests
{
    [Fact]
    public void Undo_and_redo_single_writes()
    {
        var img = new BinaryImage(new byte[8]);
        var h = new EditHistory(img);
        img[1] = 5;
        img[2] = 6;
        Assert.True(h.Undo());
        Assert.Equal(0, img[2]);
        Assert.Equal(5, img[1]);
        Assert.True(h.Redo());
        Assert.Equal(6, img[2]);
    }

    [Fact]
    public void Map_operation_is_one_undo_step()
    {
        var img = new BinaryImage(TestData.Dump());
        var h = new EditHistory(img);
        var acc = new MapAccessor(img, TestData.TestMap());
        acc.Apply(Enumerable.Range(0, 16).Select(c => (0, c)), CellOperation.Percent, 10);
        Assert.Equal(1100, acc.Get(0, 0));
        Assert.StartsWith("Percent", h.UndoName);
        h.Undo();
        Assert.Equal(1000, acc.Get(0, 0));
        Assert.Equal(1375, acc.Get(0, 15));
        Assert.False(h.CanUndo);
        Assert.True(h.CanRedo);
    }

    [Fact]
    public void New_edit_clears_redo_and_noop_writes_are_ignored()
    {
        var img = new BinaryImage(new byte[4]);
        var h = new EditHistory(img);
        img[0] = 1;
        h.Undo();
        img[0] = 0;          // same value: not recorded
        Assert.True(h.CanRedo);
        img[1] = 2;
        Assert.False(h.CanRedo);
    }

    [Fact]
    public void Nested_transactions_collapse_into_one()
    {
        var img = new BinaryImage(new byte[4]);
        var h = new EditHistory(img);
        using (h.Begin("outer"))
        {
            img[0] = 1;
            using (h.Begin("inner")) img[1] = 1;
        }
        Assert.Equal("outer", h.UndoName);
        h.Undo();
        Assert.Equal(new byte[4], img.ToArray());
    }
}

public class LibraryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tf-lib-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static (byte[] Ori, byte[] Mod) Pair()
    {
        var ori = TestData.Dump();
        var mod = (byte[])ori.Clone();
        var acc = new MapAccessor(new BinaryImage(mod), TestData.TestMap());
        acc.Apply(acc.Map is var m ? Enumerable.Range(0, 16).SelectMany(r => Enumerable.Range(0, 16).Select(c => (r, c))) : [], CellOperation.Percent, 8);
        mod[0x7FFFE] ^= 0x5A; // pretend checksum
        return (ori, mod);
    }

    [Fact]
    public void Patch_applies_to_same_software_with_other_calibration_elsewhere()
    {
        var (ori, mod) = Pair();
        var target = (byte[])ori.Clone();
        target[0x40000] ^= 0xFF;            // differs far away from any tuned region (e.g. VIN / immo data)
        var r = PatchEngine.TryApply(target, ori, mod);
        Assert.True(r.Ok, r.Reason);
        Assert.Equal(mod[0x10000], r.Data![0x10000]);
        Assert.Equal(target[0x40000], r.Data[0x40000]);  // untouched region keeps the client's bytes
    }

    [Fact]
    public void Patch_refused_when_tuned_region_differs()
    {
        var (ori, mod) = Pair();
        var target = (byte[])ori.Clone();
        target[0x10004] ^= 0x01;            // inside the torque map
        var r = PatchEngine.TryApply(target, ori, mod);
        Assert.False(r.Ok);
        Assert.Contains("does not match", r.Reason);
    }

    [Fact]
    public void Patch_refused_for_size_or_huge_changes()
    {
        var (ori, mod) = Pair();
        Assert.False(PatchEngine.TryApply(new byte[10], ori, mod).Ok);
        var all = ori.Select(b => (byte)~b).ToArray();
        Assert.Contains("limit", PatchEngine.TryApply(ori, ori, all).Reason);
    }

    [Fact]
    public void Library_stores_matches_and_applies()
    {
        var lib = TuneLibrary.Open(_dir);
        var (ori, mod) = Pair();
        var entry = lib.Add(ori, mod, new LibraryEntry { Title = "Golf Stage 1", Ecu = "EDC17C46", SoftwareNumber = "1037512345", Options = ["Stage 1"] });
        Assert.Same(entry, lib.Add(ori, mod, new LibraryEntry { Title = "dup" })); // duplicates are not stored twice

        var reopened = TuneLibrary.Open(_dir);
        var exact = Assert.Single(reopened.FindMatches(ori));
        Assert.Equal(100, exact.Score);

        var similar = (byte[])ori.Clone();
        for (int i = 0x60000; i < 0x68000; i++) similar[i] ^= 0x33;  // 32 KB of 512 KB differ → ~93 %
        var m = Assert.Single(reopened.FindMatches(similar));
        Assert.InRange(m.Score, 90, 95);
        Assert.Equal("Close", m.Label);

        var applied = reopened.TryApply(m.Entry, similar);
        Assert.True(applied.Ok, applied.Reason);
    }

    [Fact]
    public void Similarity_scores()
    {
        var a = new byte[1024];
        var b = (byte[])a.Clone();
        Assert.Equal(100, FileMatcher.Similarity(a, b));
        b[0] = 1;
        Assert.Equal(75, FileMatcher.Similarity(a, b));
    }
}

public class MapFinderTests
{
    private static BinaryImage RandomImage(int seed = 7)
    {
        var rnd = new Random(seed);
        var b = new byte[0x40000];
        rnd.NextBytes(b);
        return new BinaryImage(b);
    }

    private static void WriteBoschMap(BinaryImage img, int o, CellType t, Endianness e, int nx, int ny)
    {
        int s = t.Size();
        img.WriteRaw(o, t, e, nx);
        img.WriteRaw(o + s, t, e, ny);
        for (int i = 0; i < nx; i++) img.WriteRaw(o + 2 * s + i * s, t, e, 10 + i * 7);
        for (int i = 0; i < ny; i++) img.WriteRaw(o + 2 * s + nx * s + i * s, t, e, 20 + i * 9);
        int d = o + 2 * s + (nx + ny) * s;
        for (int r = 0; r < ny; r++)
            for (int c = 0; c < nx; c++)
                img.WriteRaw(d + (r * nx + c) * s, t, e, 30 + r * 5 + c * 3 + (r * c) % 3);
    }

    [Fact]
    public void Finds_16bit_and_8bit_inline_maps_and_curves()
    {
        var img = RandomImage();
        WriteBoschMap(img, 0x2000, CellType.UInt16, Endianness.Big, 12, 8);
        WriteBoschMap(img, 0x5001, CellType.UInt8, Endianness.Big, 10, 10);
        WriteBoschMap(img, 0x8000, CellType.UInt16, Endianness.Little, 16, 6);
        // curve: [n][axis][values]
        img.WriteRaw(0xA000, CellType.UInt16, Endianness.Big, 8);
        for (int i = 0; i < 8; i++)
        {
            img.WriteRaw(0xA002 + 2 * i, CellType.UInt16, Endianness.Big, 800 + 400 * i);
            img.WriteRaw(0xA012 + 2 * i, CellType.UInt16, Endianness.Big, 100 + 12 * i);
        }

        var found = MapFinder.Find(img);

        var m16 = Assert.Single(found, f => f.Map.Address == 0x2000 + 4 + 40);
        Assert.Equal((12, 8, CellType.UInt16, Endianness.Big), (m16.Map.Columns, m16.Map.Rows, m16.Map.CellType, m16.Map.Endianness));
        Assert.Equal(0x2004, m16.Map.XAxis.Address);
        Assert.Contains(found, f => f.Map.Address == 0x5001 + 2 + 20 && f.Map.CellType == CellType.UInt8);
        Assert.Contains(found, f => f.Map.Address == 0x8000 + 4 + 44 && f.Map.Endianness == Endianness.Little);
        Assert.Contains(found, f => f.Map.Address == 0xA012 && f.Map.Kind == MapKind.Curve);

        var acc = new MapAccessor(img, m16.Map);
        Assert.Equal(30, acc.Get(0, 0));
        Assert.Equal(10 + 7 * 11, acc.XAxisValues()[11]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(11)]
    [InlineData(42)]
    public void Random_data_gives_no_maps(int seed)
    {
        Assert.Empty(MapFinder.Find(RandomImage(seed)));
    }

    [Fact]
    public void Known_maps_are_not_suggested_again()
    {
        var img = RandomImage();
        WriteBoschMap(img, 0x2000, CellType.UInt16, Endianness.Big, 12, 8);
        var known = new MapDefinition { Address = 0x2000 + 44, Columns = 12, Rows = 8 };
        Assert.Empty(MapFinder.Find(img, known: [known]));
    }
}
