using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Real A2Ls from more than one ECU family, read without a ROM. Until now every A2L check ran against one Bosch ME7
/// file, which is exactly the situation that hides a layout assumption: that file happens to use 0x800000-based
/// addresses and no 64-bit tables, so the importer could be wrong about both and still look perfect.
///
/// The files live in the external reference data (not in the repository) and are skipped when it is absent:
///
///   corpus/a2l/03L906018CG_..._EDC17CP46_2.7.a2l   Bosch EDC17CP46, 15.7 MB, 0x80020000-based addresses
///   corpus/a2l/03G906021KE_..._EDC16U34_3.41.a2l   Bosch EDC16U34, 12.2 MB
///   corpus/a2l/4B0906018CM-0008.A2L                Bosch ME7.5 (Audi A4), 4.9 MB
///   corpus/a2l/4B0906018DH-0002.A2L                Bosch ME7.5, 1.8 MB
///   corpus/a2l/022906032CE-6733.A2L                Bosch ME7.x (1.8T), 6.3 MB
///   corpus/a2l/ASAP2_Demo_V161.a2l                 ASAM's own demo file, contains a FLOAT64_IEEE table
///
/// The assertions are census figures, which is what a definition-set import can be judged on without a matching ROM:
/// a family that silently drops half its characteristics, or reports every address outside the image, fails here.
/// </summary>
public class RealA2lCorpusTests
{
    private static ImportResult Import(string fileName)
    {
        string path = ReferenceData.ExistingFile("corpus", "a2l", fileName)!;
        return A2lImporter.Load(path, new A2lImporter.Options());
    }

    [Theory]
    [InlineData("03L906018CG_5152_504704_P643_X5F5_EDC17CP46_2.7.a2l", 25_000, 1_000, true)]
    [InlineData("03G906021KE_9970_501409_P447_HAXN_EDC16U34_3.41.a2l", 11_000, 500, true)]
    [InlineData("4B0906018CM-0008.A2L", 4_000, 300, true)]
    [InlineData("022906032CE-6733.A2L", 5_000, 300, true)]
    // this file's FUNCTION blocks list no characteristics at all, so it genuinely has no folders to assign
    [InlineData("4B0906018DH-0002.A2L", 1_500, 100, false)]
    public void ReadsTheCharacteristicsOfRealBoschFiles(string file, int minMaps, int minTwoDimensional, bool expectFolders)
    {
        if (ReferenceData.Root == null) return;
        var r = Import(file);

        Assert.True(r.Maps.Count >= minMaps, $"{file}: {r.Maps.Count} characteristics, expected at least {minMaps}");
        int twoD = r.Maps.Count(m => m.Kind == MapKind.Map);
        Assert.True(twoD >= minTwoDimensional, $"{file}: {twoD} two-dimensional maps, expected at least {minTwoDimensional}");

        // every definition has to be representable: a real offset, a cell type the engine can read, a positive shape
        Assert.All(r.Maps, m =>
        {
            Assert.True(m.Address >= 0, $"{file}: {m.Name} at 0x{m.Address:X}");
            Assert.InRange(m.CellType, CellType.UInt8, CellType.Float32);
            Assert.True(m.Columns > 0 && m.Rows > 0, $"{file}: {m.Name} has shape {m.Columns}x{m.Rows}");
            Assert.True(m.EndAddress > m.Address, $"{file}: {m.Name} ends before it starts");
        });

        // values and axes carry something, otherwise the file was parsed but not understood
        Assert.Contains(r.Maps, m => m.Unit.Length > 0);
        Assert.Contains(r.Maps, m => !m.Scaling.IsLinear || m.Scaling.Factor != 1);

        // Bosch groups its characteristics with FUNCTION blocks, which name their members in DEF_CHARACTERISTIC.
        // Reading GROUP alone - ASAM's block, which these files do not contain - left every characteristic unfolded;
        // the measured figure now is complete coverage for every file that has function references at all.
        int folded = r.Maps.Count(m => m.Folder.Length > 0);
        if (expectFolders)
        {
            Assert.True(folded >= r.Maps.Count * 0.99, $"{file}: {folded} of {r.Maps.Count} characteristics in a folder");
            Assert.True(r.Maps.Select(m => m.Folder).Distinct().Count() > 100, $"{file}: folders are too coarse");
        }
        else Assert.Equal(0, folded);
    }

    [Fact]
    public void TheEdc17FileIsReadWithItsOwnAddressBase()
    {
        if (ReferenceData.Root == null) return;
        var r = Import("03L906018CG_5152_504704_P643_X5F5_EDC17CP46_2.7.a2l");

        // this file addresses 0x80020000 and up; rebasing it used to overflow an int and lose all 26,000 definitions
        Assert.Contains(r.Warnings, w => w.Contains("rebased by"));
        Assert.Contains(r.Maps, m => m.Name == "ACCI_aDesLimPos_CUR");

        // Most definitions land inside the calibration area. A few percent address a different memory region outright
        // (data flash and similar), which no rebasing can put inside a calibration file - so the check is on the bulk.
        int inside = r.Maps.Count(m => m.Address < 0x0100_0000);
        Assert.True(inside >= r.Maps.Count * 0.95, $"{inside} of {r.Maps.Count} characteristics address below 16 MB");
    }

    [Fact]
    public void TheAsamDemoFileKeepsIts63BitTableOutAndItsOtherCharacteristicsIn()
    {
        if (ReferenceData.Root == null) return;
        var r = Import("ASAP2_Demo_V161.a2l");

        // one FLOAT64_IEEE table used to abort the whole file; now it is the only thing missing
        Assert.InRange(r.Maps.Count, 40, 60);
        Assert.Contains(r.Warnings, w => w.Contains("FLOAT64_IEEE") && w.Contains("no cell type"));
        Assert.Contains(r.Maps, m => m.Kind == MapKind.Map);
        Assert.Contains(r.Maps, m => m.Kind == MapKind.Curve);
    }
}
