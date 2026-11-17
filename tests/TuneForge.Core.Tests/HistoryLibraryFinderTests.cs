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
    public void Random_data_gives_no_usable_hits(int seed)
    {
        // Random bytes hold the occasional short monotone run, which an axis-less curve pass cannot tell from a real
        // six-byte table. Those are reported at low confidence; nothing that looks like a map may come out of noise.
        Assert.DoesNotContain(MapFinder.Find(RandomImage(seed)), f => f.Confidence >= 60 || f.Map.Kind == MapKind.Map);
    }

    [Fact]
    public void Finds_map_with_axes_but_no_count_fields()
    {
        // the WinOLS-style test dump: Y axis at 0xFFC0, X axis at 0xFFE0, 16x16 data at 0x10000, nothing else but noise
        var img = new BinaryImage(TestData.Dump());
        var hit = Assert.Single(MapFinder.Find(img), f => f.Map.Address == 0x10000);
        Assert.Equal((16, 16), (hit.Map.Columns, hit.Map.Rows));
        // evenly spaced axes give no hint, so the axis right in front of the data (10..160) is X, as in WinOLS
        Assert.Equal((0xFFE0, 0xFFC0), (hit.Map.XAxis.Address, hit.Map.YAxis.Address));
    }

    [Fact]
    public void Non_square_map_without_counts_gets_the_right_orientation()
    {
        var img = RandomImage(5);
        int o = 0x3000;
        var t = CellType.UInt16; var e = Endianness.Big;
        for (int i = 0; i < 10; i++) img.WriteRaw(o + 2 * i, t, e, 600 + 400 * i);          // 10 rpm points
        for (int i = 0; i < 6; i++) img.WriteRaw(o + 20 + 2 * i, t, e, 5 + 15 * i);         // 6 load points
        int d = o + 32;
        for (int r = 0; r < 6; r++)
            for (int c = 0; c < 10; c++)
                img.WriteRaw(d + 2 * (r * 10 + c), t, e, 2000 + 90 * r + 30 * c + (r * c) % 4);

        var hit = Assert.Single(MapFinder.Find(img), f => f.Map.Address == d);
        Assert.Equal((10, 6, o, o + 20), (hit.Map.Columns, hit.Map.Rows, hit.Map.XAxis.Address, hit.Map.YAxis.Address));
    }

    [Fact]
    public void Square_map_orientation_follows_an_uneven_axis()
    {
        var img = RandomImage(6);
        var t = CellType.UInt16; var e = Endianness.Big;
        int[] rpm = [500, 800, 1200, 1800, 2600, 3600, 4800, 6200];   // uneven: the X axis, stored first
        int[] load = [10, 20, 30, 40, 50, 60, 70, 80];                 // even: Y, stored right in front of the data
        int o = 0x5000;
        img.WriteRaw(o - 2, t, e, 60000);
        for (int i = 0; i < 8; i++) { img.WriteRaw(o + 2 * i, t, e, rpm[i]); img.WriteRaw(o + 16 + 2 * i, t, e, load[i]); }
        int d = o + 32;
        for (int r = 0; r < 8; r++)
            for (int c = 0; c < 8; c++)
                img.WriteRaw(d + 2 * (r * 8 + c), t, e, 3000 + rpm[c] / 4 + 25 * r);   // value follows rpm along each row

        var hit = Assert.Single(MapFinder.Find(img), f => f.Map.Address == d);
        Assert.Equal((o, o + 16), (hit.Map.XAxis.Address, hit.Map.YAxis.Address));
    }

    [Fact]
    public void Finds_data_only_maps_by_shape()
    {
        var img = RandomImage(9);
        // 16-bit LoHi 12x8 with no axes anywhere
        for (int r = 0; r < 8; r++)
            for (int c = 0; c < 12; c++)
                img.WriteRaw(0x6000 + 2 * (r * 12 + c), CellType.UInt16, Endianness.Little, 3000 + 150 * r + 40 * c + (r + c) % 3);
        // 8-bit 8x8 ignition-like map with its X axis directly in front (preceded by a 0 so the run starts there)
        img[0x900B] = 0;
        for (int i = 0; i < 8; i++) img[0x900C + i] = (byte)(20 + 12 * i);
        for (int r = 0; r < 8; r++)
            for (int c = 0; c < 8; c++)
                img[0x9014 + r * 8 + c] = (byte)(60 + 6 * r - 3 * c);

        var found = MapFinder.Find(img);
        var lohi = Assert.Single(found, f => f.Map.Address == 0x6000);
        Assert.Equal((12, 8, Endianness.Little, AxisSource.Index), (lohi.Map.Columns, lohi.Map.Rows, lohi.Map.Endianness, lohi.Map.XAxis.Source));
        var ign = Assert.Single(found, f => f.Map.Address == 0x9014);
        Assert.Equal((8, 8, CellType.UInt8), (ign.Map.Columns, ign.Map.Rows, ign.Map.CellType));
        Assert.Equal((AxisSource.Image, 0x900C), (ign.Map.XAxis.Source, ign.Map.XAxis.Address));
    }

    [Fact]
    public void Smooth_one_dimensional_data_is_not_taken_for_a_map()
    {
        var img = RandomImage(4);
        for (int i = 0; i < 400; i++) img.WriteRaw(0x4000 + 2 * i, CellType.UInt16, Endianness.Big, 1000 + 7 * i); // long ramp
        Assert.DoesNotContain(MapFinder.Find(img), f => f.Map.Address >= 0x4000 && f.Map.Address < 0x4000 + 800 && f.Map.Kind == MapKind.Map);
    }

    [Fact]
    public void Finder_work_grows_with_the_file_not_with_its_square()
    {
        // An absolute second count says more about the machine than about the finder: the same 4 MB scan measured
        // 18 s and 48 s on this box within one afternoon, depending on what else was running. What matters is the
        // shape of the cost, so the small file is the yardstick for the large one: eight times the bytes may not cost
        // more than eight times the time, which rules out the quadratic scan this pass was written to replace.
        static BinaryImage Random(int mb)
        {
            var b = new byte[mb << 20];
            new Random(1).NextBytes(b);
            return new BinaryImage(b);
        }

        var small = Random(1);
        var large = Random(4);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var onSmall = MapFinder.Find(small);
        double smallSeconds = sw.Elapsed.TotalSeconds;

        sw.Restart();
        var onLarge = MapFinder.Find(large);
        double largeSeconds = sw.Elapsed.TotalSeconds;

        // Four megabytes of noise yield a handful of low-confidence short curves and nothing that looks certain.
        Assert.DoesNotContain(onSmall, f => f.Confidence >= 60);
        Assert.True(onLarge.Count <= 20, $"{onLarge.Count} hits on random data");
        Assert.DoesNotContain(onLarge, f => f.Confidence >= 60);

        Assert.True(largeSeconds < Math.Max(2.0, smallSeconds * 8),
            $"1 MB took {smallSeconds:F1} s, 4 MB took {largeSeconds:F1} s");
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

/// <summary>
/// Quality floor for the map finder, measured against a WinOLS map pack for the very ROM being searched (the pack's
/// addresses are the ones the file really has, unlike an A2L of a sibling software version). The pack lives in the
/// external reference data, so this passes without it; when it is present, a change that makes the finder worse fails.
/// </summary>
public class MapFinderQualityTests
{
    [Fact]
    public void KeepsItsPrecisionAndRecallOnARealRom()
    {
        string? romPath = ReferenceData.File("roms", "8N0906018CB.bin");
        string? packPath = ReferenceData.File("kp", "8N0906018CB.kp");
        if (romPath == null || packPath == null) return;

        var image = new BinaryImage(File.ReadAllBytes(romPath));
        var known = TuneForge.Core.Import.KpReader.Load(packPath, new TuneForge.Core.Import.KpReader.Options { ImageLength = image.Length })
            .Maps.Where(m => m.CellCount >= 4).ToList();
        var found = MapFinder.Find(image);

        int onKnown = found.Count(f => known.Any(k => Math.Abs(f.Map.Address - k.Address) <= 16));
        int exact = known.Count(k => found.Any(f => f.Map.Address == k.Address && f.Map.Columns == k.Columns && f.Map.Rows == k.Rows));
        double precision = (double)onKnown / Math.Max(1, found.Count);
        double recall = (double)exact / Math.Max(1, known.Count);

        Assert.True(known.Count > 900, $"{known.Count} known maps");
        // Measured 2026-11-19 after the finder was rewritten to read cells from one pass over the bytes and to accept
        // axis-less curves on curvature: precision 69.8%, recall 15.7% (was 63.2% and 10.3% before both changes).
        Assert.True(precision >= 0.65, $"precision {precision:P0} ({onKnown} of {found.Count} hits on a known map)");
        Assert.True(recall >= 0.13, $"recall {recall:P0} ({exact} of {known.Count} known maps)");

        // Two-dimensional maps are the number worth growing, and two separate things are measured because they point at
        // different work: finding the block at all, and getting the shape of it right. Measured on this ROM the finder
        // locates 90 of the 295 at the right address but only 56 of those with the right shape - the values block is
        // found, and then the row and column lengths are guessed wrong, because the axes of a ME7 table are shared
        // axis-point series stored somewhere else (DAMOS types 7 and 8) rather than a count in front of the values.
        var twoD = known.Where(m => m.Rows >= 4 && m.Columns >= 4).ToList();
        int twoDAtAddress = twoD.Count(k => found.Any(f => f.Map.Address == k.Address));
        int twoDShape = twoD.Count(k => found.Any(f => f.Map.Address == k.Address && f.Map.Columns == k.Columns && f.Map.Rows == k.Rows));
        Assert.True(twoDAtAddress >= 88, $"{twoDAtAddress} of {twoD.Count} two-dimensional maps found at their address");
        Assert.True(twoDShape >= 54, $"{twoDShape} of {twoD.Count} two-dimensional maps found with the right shape");
    }
}
