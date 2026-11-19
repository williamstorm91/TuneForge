using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Removing a row or a column from a map. Two things have to hold at once: the image really loses those cells and closes
/// up, and every other definition lands where its bytes went. The four layout cases (row/column, row-major/column-major)
/// are pinned separately because a column in a column-major map is one contiguous run and a row in the same map is one
/// run per column.
/// </summary>
public class MapTrimTests
{
    private static byte[] Ramp(int length) => Enumerable.Range(0, length).Select(i => (byte)(i + 1)).ToArray();

    private static MapDefinition Map(int address, int rows, int cols, bool columnMajor = false) => new()
    {
        Name = "KFMIOP",
        Address = address,
        Rows = rows,
        Columns = cols,
        CellType = CellType.UInt8,
        ColumnMajor = columnMajor,
    };

    [Fact]
    public void RemovingARowFromARowMajorMapTakesOneContiguousRun()
    {
        var map = Map(0x10, 3, 4);
        var plan = MapTrim.Plan(map, TrimAxis.Row, 1);

        Assert.Single(plan.Runs);
        Assert.Equal((0x10 + 4, 4), plan.Runs[0]);

        var data = Ramp(64);
        var trimmed = plan.Apply(data);

        Assert.Equal(data.Length - 4, trimmed.Length);
        Assert.Equal(data.Take(0x14).Concat(data.Skip(0x18)), trimmed);   // row 1 is cells 5..8
    }

    [Fact]
    public void RemovingAColumnFromARowMajorMapTakesOneCellPerRow()
    {
        var map = Map(0x10, 3, 4);
        var plan = MapTrim.Plan(map, TrimAxis.Column, 2);

        Assert.Equal(3, plan.Runs.Count);
        Assert.Equal(new[] { 0x12, 0x16, 0x1A }, plan.Runs.Select(r => r.Offset).ToArray());
        Assert.All(plan.Runs, r => Assert.Equal(1, r.Length));

        var trimmed = plan.Apply(Ramp(64));
        Assert.Equal(61, trimmed.Length);
        // Ramp values are offset+1, so the map holds 17..28: row 0 loses 19, row 1 loses 23, row 2 loses 27
        var cells = trimmed.Skip(0x10).Take(9).Select(b => (int)b).ToArray();
        Assert.Equal(new[] { 17, 18, 20, 21, 22, 24, 25, 26, 28 }, cells);
    }

    [Fact]
    public void RemovingAColumnFromAColumnMajorMapTakesOneContiguousRun()
    {
        var map = Map(0x10, 3, 4, columnMajor: true);
        var plan = MapTrim.Plan(map, TrimAxis.Column, 1);

        Assert.Single(plan.Runs);
        Assert.Equal((0x10 + 3, 3), plan.Runs[0]);          // column 1 is cells 3..5 of the stored order

        var trimmed = plan.Apply(Ramp(64));
        var cells = trimmed.Skip(0x10).Take(9).Select(b => (int)b).ToArray();
        // column 0 keeps 17 18 19, column 1 was 20 21 22 and is gone, columns 2 and 3 follow
        Assert.Equal(new[] { 17, 18, 19, 23, 24, 25, 26, 27, 28 }, cells);
    }

    [Fact]
    public void RemovingARowFromAColumnMajorMapTakesOneCellPerColumn()
    {
        var map = Map(0x10, 3, 4, columnMajor: true);
        var plan = MapTrim.Plan(map, TrimAxis.Row, 2);

        Assert.Equal(new[] { 0x12, 0x15, 0x18, 0x1B }, plan.Runs.Select(r => r.Offset).ToArray());

        var cells = plan.Apply(Ramp(64)).Skip(0x10).Take(8).Select(b => (int)b).ToArray();
        Assert.Equal(new[] { 17, 18, 20, 21, 23, 24, 26, 27 }, cells);
    }

    [Fact]
    public void TheDefinitionShrinksAndKeepsItsShape()
    {
        var map = Map(0x10, 3, 4);
        var plan = MapTrim.Plan(map, TrimAxis.Column, 1);
        plan.ApplyTo(map);

        Assert.Equal(0x10, map.Address);
        Assert.Equal(3, map.Rows);
        Assert.Equal(3, map.Columns);
        Assert.Equal(9, map.CellCount);

        var columnMajor = Map(0x10, 3, 4, columnMajor: true);
        MapTrim.Plan(columnMajor, TrimAxis.Row, 0).ApplyTo(columnMajor);
        Assert.Equal(0x10, columnMajor.Address);            // the first surviving cell starts where the old one did
        Assert.Equal(2, columnMajor.Rows);
        Assert.Equal(4, columnMajor.Columns);
    }

    [Fact]
    public void ADefinitionAfterTheTrimMovesAndOneBeforeItStays()
    {
        var trimmed = Map(0x10, 3, 4);
        var before = Map(0x00, 2, 2);
        var after = Map(0x40, 2, 2);
        var plan = MapTrim.Plan(trimmed, TrimAxis.Row, 0);

        Assert.Equal(4, plan.RemovedBytes);
        Assert.Equal(new Shifted(0x00, ShiftOutcome.Unchanged), plan.Shift(before));
        Assert.Equal(new Shifted(0x3C, ShiftOutcome.Moved), plan.Shift(after));
    }

    [Fact]
    public void ADefinitionTheTrimsBytesCutThroughIsReportedBroken()
    {
        var trimmed = Map(0x10, 3, 4);
        // this one starts a byte before the trimmed map, so the first removed cell is inside it
        var straddler = new MapDefinition { Name = "straddler", Address = 0x0F, Rows = 1, Columns = 4, CellType = CellType.UInt8 };
        var plan = MapTrim.Plan(trimmed, TrimAxis.Column, 0);

        Assert.Equal(ShiftOutcome.Broken, plan.Shift(straddler).Outcome);
    }

    [Fact]
    public void AnImageAxisLosesItsCellWhenNoOtherMapReadsIt()
    {
        var map = Map(0x100, 3, 4);
        map.XAxis = new AxisDefinition { Source = AxisSource.Image, Address = 0x100 + 12, CellType = CellType.UInt8 };
        var plan = MapTrim.Plan(map, TrimAxis.Column, 1, new[] { map });

        Assert.True(plan.DroppedAxisCell);
        Assert.Contains((0x100 + 12 + 1, 1), plan.Runs);

        plan.ApplyTo(map);
        Assert.Equal(0x100, map.Address);
        // the three cells taken out of the map sit before the axis, so the axis moves down with them
        Assert.Equal(0x100 + 12 - 3, map.XAxis.Address);
        var axis = plan.Apply(Ramp(0x200));                  // and the axis really is one value shorter
        Assert.Equal(0x200 - 4, axis.Length);
    }

    [Fact]
    public void ASharedAxisKeepsItsCell()
    {
        var map = Map(0x100, 3, 4);
        map.XAxis = new AxisDefinition { Source = AxisSource.Image, Address = 0x200, CellType = CellType.UInt8 };
        var other = Map(0x300, 3, 4);
        other.XAxis = new AxisDefinition { Source = AxisSource.Image, Address = 0x200, CellType = CellType.UInt8 };

        var plan = MapTrim.Plan(map, TrimAxis.Column, 1, new[] { map, other });

        Assert.False(plan.DroppedAxisCell);
        Assert.DoesNotContain(0x200, plan.Runs.Select(r => r.Offset));
        // nothing of the axis goes; it only follows the three cells taken out of the map before it
        Assert.Equal(0x200 - 3, plan.FirstSurviving(0x200));
    }

    [Fact]
    public void AFixedAxisDropsTheValueOfTheRemovedColumn()
    {
        var map = Map(0x10, 2, 3);
        map.XAxis = new AxisDefinition { Source = AxisSource.Fixed, FixedValues = [100, 200, 300] };

        MapTrim.Plan(map, TrimAxis.Column, 1).ApplyTo(map);

        Assert.Equal(new[] { 100.0, 300.0 }, map.XAxis.FixedValues);
        Assert.Equal(2, map.Columns);
    }

    [Fact]
    public void TheAxisEffectSaysWhatHappenedToTheValue()
    {
        var plain = Map(0x10, 2, 2);
        Assert.Equal(AxisTrim.None, MapTrim.Plan(plain, TrimAxis.Column, 0).AxisEffect);   // an index axis

        var fixedAxis = Map(0x10, 2, 2);
        fixedAxis.XAxis = new AxisDefinition { Source = AxisSource.Fixed, FixedValues = [1, 2] };
        Assert.Equal(AxisTrim.FixedValue, MapTrim.Plan(fixedAxis, TrimAxis.Column, 0).AxisEffect);

        var imageAxis = Map(0x10, 2, 2);
        imageAxis.XAxis = new AxisDefinition { Source = AxisSource.Image, Address = 0x20 };
        Assert.Equal(AxisTrim.ImageCell, MapTrim.Plan(imageAxis, TrimAxis.Column, 0).AxisEffect);

        var sharer = Map(0x30, 2, 2);
        sharer.XAxis = new AxisDefinition { Source = AxisSource.Image, Address = 0x20 };
        Assert.Equal(AxisTrim.SharedImageCell, MapTrim.Plan(imageAxis, TrimAxis.Column, 0, new[] { imageAxis, sharer }).AxisEffect);
    }

    [Fact]
    public void BadIndicesAndHalfEmptyMapsAreRefused()
    {
        var map = Map(0x10, 3, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = MapTrim.Plan(map, TrimAxis.Row, 3); });
        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = MapTrim.Plan(map, TrimAxis.Column, -1); });

        var curve = Map(0x10, 1, 4);
        Assert.Throws<InvalidOperationException>(() => { _ = MapTrim.Plan(curve, TrimAxis.Row, 0); });
        // but a single point of a curve can go
        var plan = MapTrim.Plan(curve, TrimAxis.Column, 0);
        Assert.Equal(1, plan.RemovedBytes);
    }

    [Fact]
    public void ATrimPastTheEndOfTheImageIsRefusedRatherThanClipped()
    {
        var map = Map(0x3E, 2, 2);                      // two of these cells lie past the end of a 64-byte image
        var plan = MapTrim.Plan(map, TrimAxis.Row, 1);
        Assert.Throws<ArgumentOutOfRangeException>(() => plan.Apply(Ramp(64)));
    }

    [Fact]
    public void RemovingEveryCellInTurnRebuildsTheImageFromItsNeighbours()
    {
        // a 4x4 map inside a larger image: removing all four columns one at a time must leave the rest byte-for-byte
        var data = Ramp(128);
        var maps = new[] { Map(0x20, 4, 4) };

        var image = data.ToArray();
        var map = maps[0];
        while (map.Columns > 1)
        {
            var plan = MapTrim.Plan(map, TrimAxis.Column, 0, maps);
            image = plan.Apply(image);
            plan.ApplyTo(map);
        }

        Assert.Equal(1, map.Columns);
        Assert.Equal(data.Length - 12, image.Length);
        // removing column 0 three times leaves the last column of each row: 36, 40, 44, 48
        Assert.Equal(data.Take(0x20).Concat(new byte[] { 36, 40, 44, 48 }).Concat(data.Skip(0x30)), image);
        Assert.Equal(new[] { 36, 40, 44, 48 }, image.Skip(0x20).Take(4).Select(b => (int)b).ToArray());
    }

    [Fact]
    public void ARealRomSurvivesARowTrimAndItsDefinitionsMoveWithTheData()
    {
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        if (rom == null || kp == null) return;

        var image = new BinaryImage(File.ReadAllBytes(rom));
        var maps = KpReader.Load(kp, new KpReader.Options { ImageLength = image.Length }).Maps;

        // the widest row-major table inside the calibration area, so there are definitions on both sides of it
        var map = maps.Where(m => m.Rows >= 8 && m.Columns >= 8 && !m.ColumnMajor && m.Address > 0x10000)
                      .OrderByDescending(m => m.ByteLength).ThenByDescending(m => m.Address).FirstOrDefault();
        if (map == null) return;
        var plan = MapTrim.Plan(map, TrimAxis.Row, 3, maps);
        var trimmed = plan.Apply(image.Span);
        Assert.Equal(image.Length - plan.RemovedBytes, trimmed.Length);

        int moved = 0, checkedMaps = 0;
        foreach (var other in maps)
        {
            if (ReferenceEquals(other, map)) continue;
            var shift = plan.Shift(other);
            if (shift.Outcome == ShiftOutcome.Removed) continue;       // a definition that lay inside the removed row

            if (other.EndAddress <= map.Address)
            {
                Assert.Equal(other.Address, shift.Address);           // before the trim: untouched
                continue;
            }
            Assert.Equal(other.Address - plan.RemovedBytes, shift.Address);
            if (checkedMaps >= 200) { moved++; continue; }

            var before = image.Span.Slice(other.Address, other.ByteLength);
            var after = trimmed.AsSpan(shift.Address, other.ByteLength);
            Assert.True(before.SequenceEqual(after), $"{other.Name} does not read the same bytes after the trim");
            checkedMaps++;
            moved++;
        }
        Assert.True(checkedMaps > 100, $"{checkedMaps} definitions checked");
        Assert.True(moved > 100, $"{moved} definitions moved");

        // the trimmed map itself is one row shorter and still starts where its first surviving cell is
        var copy = map.Clone();
        plan.ApplyTo(copy);
        Assert.Equal(map.Rows - 1, copy.Rows);
        Assert.Equal(map.Columns, copy.Columns);
        Assert.Equal(map.Address, copy.Address);
    }
}
