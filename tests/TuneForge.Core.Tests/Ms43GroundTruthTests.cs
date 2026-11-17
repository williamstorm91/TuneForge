using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// A second ECU family with a known edit, from the external reference data: a Siemens MS43 (BMW M54) original and the
/// same file after one change. The two files differ in exactly six bytes at 0x74712, which is the e-fan running
/// temperature curve - every value shifted down by 20 (0xAB 0xB1 0xB8 0xBF 0xC5 0xCC becomes 0x97 0x9E 0xAA 0xB1 0xB8
/// 0xC5). That gives a ground truth the ME7 pack cannot: a table whose importance is proven by somebody having tuned it.
///
/// The layout is <c>[count = 6][six values]</c> with the axis in a separate table, which is why this file missed every
/// finder pass until axis-less curves were accepted on curvature rather than on <c>Roughness</c> - that metric expects
/// steps of about a third of the range and scores a straight six-point ramp at 0.60, above its 0.45 limit.
/// </summary>
public class Ms43GroundTruthTests
{
    private const int Edited = 0x74712, EditedEnd = 0x74718;

    private static (BinaryImage Original, BinaryImage Tuned)? Pair()
    {
        string? a = ReferenceData.File("corpus", "ecu", "ms43-base.bin");
        string? b = ReferenceData.File("corpus", "ecu", "ms43-efan70.bin");
        if (a == null || b == null) return null;
        return (new BinaryImage(File.ReadAllBytes(a)), new BinaryImage(File.ReadAllBytes(b)));
    }

    [Fact]
    public void TheTuneChangesSixBytesAtTheFanCurveAndNothingElse()
    {
        if (Pair() is not var (original, tuned)) return;

        var changed = Enumerable.Range(0, original.Length).Where(i => original[i] != tuned[i]).ToList();
        Assert.Equal(6, changed.Count);
        Assert.Equal(Enumerable.Range(Edited, EditedEnd - Edited), changed);

        // the tune shifts the curve by 20 in physical units, so the raw drop depends on the scaling: measured here
        // 171->151, 177->158, 184->170, 191->177, 197->184, 204->197 - every value lower, by 7 to 20 raw counts.
        for (int i = Edited; i < EditedEnd; i++)
        {
            int before = (int)original.ReadRaw(i, CellType.UInt8, Endianness.Big);
            int after = (int)tuned.ReadRaw(i, CellType.UInt8, Endianness.Big);
            Assert.True(after < before, $"0x{i:X}: {before} -> {after}");
            Assert.InRange(before - after, 1, 40);
        }
    }

    [Fact]
    public void TheFinderFindsTheCurveThatWasTuned()
    {
        if (Pair() is not var (original, _)) return;

        var found = MapFinder.Find(original);
        var hit = found.FirstOrDefault(f => f.Map.Address == Edited);

        Assert.True(hit != null, $"{found.Count} hits, none at 0x{Edited:X}");
        Assert.Equal(MapKind.Curve, hit!.Map.Kind);
        Assert.Equal(6, hit.Map.Columns);
        Assert.Equal(CellType.UInt8, hit.Map.CellType);
        // an axis-less curve is weaker evidence than a table with an axis, so it is reported as such and not as certain
        Assert.True(hit.Confidence is > 0 and < 80, $"confidence {hit.Confidence}");
        Assert.Contains("axis", hit.Map.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheSixValuesSitExactlyWhereTheEdgesOfTheHitAre()
    {
        if (Pair() is not var (original, _)) return;
        var hit = MapFinder.Find(original).FirstOrDefault(f => f.Map.Address == Edited);
        if (hit == null) return; // covered by the test above

        Assert.Equal(EditedEnd, hit.Map.EndAddress);
        var values = Enumerable.Range(0, 6).Select(i => original.ReadRaw(Edited + i, CellType.UInt8, Endianness.Big)).ToArray();
        Assert.Equal([0xAB, 0xB1, 0xB8, 0xBF, 0xC5, 0xCC], values);
    }
}
