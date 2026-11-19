using System;
using System.IO;
using System.Linq;
using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The map database: rules learned from a definition set that fits a ROM, then applied to images with no definitions.
///
/// The synthetic ROM is written here field by field so the expected behaviour is arithmetic, not opinion. The real
/// measurement - how much of a WinOLS pack's 4,266 maps a database learned from that same pack recovers - is in
/// <see cref="RealMapDatabaseTests"/>.
/// </summary>
public class MapDatabaseTests
{
    private const string Software = "0261206795 8N0906018CB 24QVCGB1.HEX";

    /// <summary>A 64 KB image with the software string near the start and three tables at known places.</summary>
    private static BinaryImage Rom(byte seed = 1)
    {
        var data = new byte[0x10000];
        new Random(seed).NextBytes(data);
        Encoding.Latin1.GetBytes(Software).CopyTo(data, 0x100);
        // 8x8 16-bit big-endian table at 0x1000, values 100..163 (distinct, inside a narrow range)
        for (int i = 0; i < 64; i++) data[0x1000 + 2 * i] = (byte)((100 + i) >> 8);
        for (int i = 0; i < 64; i++) data[0x1001 + 2 * i] = (byte)(100 + i);
        // 4x4 8-bit curve at 0x2000, values 40..55
        for (int i = 0; i < 16; i++) data[0x2000 + i] = (byte)(40 + i);
        // a single 8-bit value at 0x3000
        data[0x3000] = 42;
        return new BinaryImage(data);
    }

    private static MapDefinition[] Definitions() =>
    [
        new() { Name = "KFMIOP", Folder = "Einspritzung", Unit = "%", Address = 0x1000, Columns = 8, Rows = 8,
                CellType = CellType.UInt16, Endianness = Endianness.Big, Scaling = new Scaling(0.01, -5) },
        new() { Name = "KFLDRL", Folder = "Füllung", Address = 0x2000, Columns = 4, Rows = 4,
                CellType = CellType.UInt8, Endianness = Endianness.Big, Scaling = new Scaling(2, 0) },
        new() { Name = "CWESWEZ", Folder = "Schalter", Address = 0x3000, Columns = 1, Rows = 1,
                CellType = CellType.UInt8, Endianness = Endianness.Big },
    ];

    [Fact]
    public void LearnsTheAnchorByItself()
    {
        var rom = Rom();
        var anchor = MapDatabase.BestAnchor(rom.Span);
        Assert.Equal(Software, anchor);   // the longest unique printable run is the software string
    }

    [Fact]
    public void LearnAndApplyReproducesEveryDefinition()
    {
        var rom = Rom();
        var db = MapDatabase.Learn(Definitions(), rom, Software, "test db", "CB");

        Assert.Equal(3, db.Rules.Count);
        Assert.All(db.Rules, r => Assert.NotNull(r.AddressDelta));

        var result = db.Apply(rom);
        Assert.Empty(result.Warnings);
        Assert.Equal(3, result.PositionMatches);
        Assert.Equal(0, result.ShapeMatches);

        var kfm = result.Maps.Single(m => m.Name == "KFMIOP");
        Assert.Equal(0x1000, kfm.Address);
        Assert.Equal((8, 8), (kfm.Columns, kfm.Rows));
        Assert.Equal(CellType.UInt16, kfm.CellType);
        Assert.Equal(0.01, kfm.Scaling.Factor, 9);
        Assert.Equal(-5, kfm.Scaling.Offset, 9);
        Assert.Equal("Einspritzung", kfm.Folder);
    }

    [Fact]
    public void ADatabaseWrittenAndReadBackIsTheSame()
    {
        var rom = Rom();
        var db = MapDatabase.Learn(Definitions(), rom, Software, "test db");
        var again = MapDatabase.Parse(db.ToJson());

        Assert.Equal(db.Rules.Count, again.Rules.Count);
        Assert.Equal(db.Anchors[0].Text, again.Anchors[0].Text);
        Assert.Equal(db.Apply(rom).Maps.Select(m => (m.Name, m.Address)),
                     again.Apply(rom).Maps.Select(m => (m.Name, m.Address)));
    }

    [Fact]
    public void ADatabaseForOneSoftwareVersionStaysOutOfAnother()
    {
        var rom = Rom();
        var db = MapDatabase.Learn(Definitions(), rom, Software);

        // the same tables, but the version string replaced: the anchors are gone, so nothing may match
        var other = Rom();
        other.WriteBytes(0x100, Encoding.Latin1.GetBytes(new string('X', Software.Length)));
        var result = db.Apply(other);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public void EditedValuesStillMatchBecauseTheLearnedRangeCarriesAMargin()
    {
        var rom = Rom();
        var db = MapDatabase.Learn(Definitions(), rom, Software);

        // a tune that shifts every table value by 20 percent, as a real edit would
        var tuned = Rom();
        for (int i = 0; i < 64; i++)
        {
            int v = 100 + i;
            int changed = (int)Math.Round(v * 1.2);
            tuned.WriteBytes(0x1000 + 2 * i, [(byte)(changed >> 8), (byte)changed]);
        }
        var result = db.Apply(tuned);
        Assert.Equal(3, result.PositionMatches);
    }

    [Fact]
    public void WithoutAPositionItFallsBackToShapeAndSaysSo()
    {
        var rom = Rom();
        var db = MapDatabase.Learn(Definitions(), rom, Software);
        foreach (var rule in db.Rules) rule.AddressDelta = null;      // as if the version had moved

        // shape matches run against candidates, which in the app are the blocks the map finder proposed
        var result = db.Apply(rom, candidates: Definitions());
        Assert.Equal(3, result.Matches.Count);
        Assert.All(result.Matches, m => Assert.Equal(RuleMatchKind.Shape, m.Kind));
        Assert.All(result.Matches, m => Assert.InRange(m.Score, 1, 100));
        Assert.Contains(result.Warnings, w => w.Contains("matched by shape"));
    }

    [Fact]
    public void PositionOnlyRefusesTheShapeFallback()
    {
        var rom = Rom();
        var db = MapDatabase.Learn(Definitions(), rom, Software);
        foreach (var rule in db.Rules) rule.AddressDelta = null;

        Assert.Empty(db.Apply(rom, positionOnly: true).Matches);
    }

    [Fact]
    public void AMovedImageStillMatchesBecausePositionsAreRelativeToTheAnchor()
    {
        // the same software dumped with 0x800000 of padding in front: absolute addresses would all be wrong
        var plain = Rom();
        var padded = new byte[0x1000 + plain.Length];
        plain.ToArray().CopyTo(padded, 0x1000);
        var shifted = MapDatabase.Learn(Definitions().Select(d => Move(d, 0x1000)), new BinaryImage(padded), Software);

        var result = shifted.Apply(new BinaryImage(padded));
        Assert.Equal(3, result.PositionMatches);
        Assert.Equal(0x2000, result.Maps.Single(m => m.Name == "KFMIOP").Address);

        static MapDefinition Move(MapDefinition map, int by) => new()
        {
            Name = map.Name, Folder = map.Folder, Address = map.Address + by, Columns = map.Columns, Rows = map.Rows,
            CellType = map.CellType, Endianness = map.Endianness, Scaling = map.Scaling,
        };
    }

    [Fact]
    public void ASingleRuleCanBePreviewedBeforeTheWholeDatabaseIsApplied()
    {
        var rom = Rom();
        var db = MapDatabase.Learn(Definitions(), rom, Software);

        // the editor previews one rule at a time, and must agree with what a full apply does
        foreach (var rule in db.Rules)
        {
            var preview = db.ApplyRule(rule, rom);
            Assert.NotNull(preview);
            Assert.Equal(RuleMatchKind.Position, preview!.Kind);
        }
        var full = db.Apply(rom);
        Assert.Equal(full.Matches.Select(m => m.Map.Address).Order(), db.Rules.Select(r => db.ApplyRule(r, rom)!.Map.Address).Order());

        // a rule whose anchor is not in the image previews as no match, which is what the editor shows
        var other = Rom();
        other.WriteBytes(0x100, Encoding.Latin1.GetBytes(new string('Z', Software.Length)));
        Assert.All(db.Rules, r => Assert.Null(db.ApplyRule(r, other)));
    }

    [Fact]
    public void AFileThatIsNotADatabaseIsRefusedByName()
    {
        Assert.Throws<FormatException>(() => MapDatabase.Parse("{\"format\":\"something-else\"}"));
        Assert.Throws<FormatException>(() => MapDatabase.Parse("{ not json"));
    }
}

/// <summary>
/// The real measurement: learn a database from the WinOLS pack for the reference ROM and apply it back, then apply it to
/// a different ECU where its anchors do not exist.
/// </summary>
public class RealMapDatabaseTests
{
    [Fact]
    public void ADatabaseLearnedFromAWinolsPackRecoversIt()
    {
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        if (kp == null || rom == null) return;

        var image = new BinaryImage(File.ReadAllBytes(rom));
        var pack = KpReader.Load(kp, new KpReader.Options { ImageLength = image.Length });
        var db = MapDatabase.Learn(pack.Maps, image, name: "8N0906018CB", software: "8N0906018CB");

        Assert.True(db.Rules.Count > 4000, $"{db.Rules.Count} rules learned");
        Assert.NotEmpty(db.Anchors);

        var result = db.Apply(image);
        int expected = db.Rules.Count;
        double recovered = (double)result.Matches.Count / expected;
        Assert.True(recovered >= 0.99, $"{result.Matches.Count} of {expected} rules matched ({recovered:P1})");

        // and they land where the pack says they are
        var byName = pack.Maps.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
        int exact = result.Matches.Count(m => byName.TryGetValue(m.Map.Name, out var k) && k.Address == m.Map.Address);
        Assert.True(exact >= expected * 0.99, $"{exact} of {expected} matched at the pack's address");
    }

    [Fact]
    public void ABulkRunNamesEveryFileTheDatabaseKnowsAndLeavesTheRestAlone()
    {
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        string? ms43 = ReferenceData.File("corpus", "ecu", "ms43-base.bin");
        if (kp == null || rom == null || ms43 == null) return;

        var image = new BinaryImage(File.ReadAllBytes(rom));
        var db = MapDatabase.Learn(KpReader.Load(kp, new KpReader.Options { ImageLength = image.Length }).Maps, image);

        string work = Path.Combine(Path.GetTempPath(), "tf_bulk_" + Guid.NewGuid().ToString("N"));
        string input = Path.Combine(work, "in"), output = Path.Combine(work, "out");
        Directory.CreateDirectory(input);
        try
        {
            File.Copy(rom, Path.Combine(input, "known.bin"));
            File.Copy(ms43, Path.Combine(input, "foreign.bin"));

            var result = MapDatabaseBulk.Run(input, db, output);
            Assert.Equal(2, result.Files.Count);
            Assert.Equal(1, result.Named);
            var known = result.Files.Single(f => f.Path.EndsWith("known.bin"));
            Assert.True(known.PositionMatches > 4000, $"{known.PositionMatches} by position");
            Assert.True(File.Exists(known.OutputPath));
            Assert.Contains("KF", File.ReadAllText(known.OutputPath));      // a real WinOLS map list, with names in it

            var foreign = result.Files.Single(f => f.Path.EndsWith("foreign.bin"));
            Assert.Equal(0, foreign.Total);
            Assert.False(File.Exists(foreign.OutputPath) && foreign.OutputPath.Length > 0 && File.Exists(foreign.OutputPath));
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void ADatabaseDoesNotFireOnAnotherEcu()
    {
        string? kp = ReferenceData.File("kp", "8N0906018CB.kp");
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        string? ms43 = ReferenceData.File("corpus", "ecu", "ms43-base.bin");
        if (kp == null || rom == null || ms43 == null) return;

        var image = new BinaryImage(File.ReadAllBytes(rom));
        var db = MapDatabase.Learn(KpReader.Load(kp, new KpReader.Options { ImageLength = image.Length }).Maps, image);

        // a Siemens MS43 image has none of this database's anchors, and must not be silently given Bosch maps
        var other = new BinaryImage(File.ReadAllBytes(ms43));
        var result = db.Apply(other);
        Assert.Empty(result.Matches);
    }

    [Fact]
    public void ARuleAddedFromOneMapFindsThatMapInTheNextFile()
    {
        var image = new BinaryImage(TestData.Dump());
        var map = TestData.TestMap();

        var db = new MapDatabase { Name = "grown one rule at a time" };
        var rule = db.AddRule(map, image);

        Assert.NotNull(rule);
        Assert.Single(db.Rules);
        Assert.Equal("TestMap16x16", rule!.MapName);
        Assert.Equal(16, rule.Columns);
        Assert.Equal(16, rule.Rows);
        Assert.NotNull(rule.AddressDelta);                       // positioned from an anchor
        Assert.NotNull(rule.MinRaw);                             // and bounded by what the map holds
        Assert.Single(db.Anchors);                               // the anchor was learned with it

        // the same read, moved by 4 KB (the anchor moves with it): the rule should land on the table again
        var data = TestData.Dump();
        var moved = new byte[data.Length + 0x1000];
        Array.Fill(moved, (byte)0xFF);
        data.CopyTo(moved, 0x1000);
        var applied = db.Apply(new BinaryImage(moved));
        var match = Assert.Single(applied.Matches);
        Assert.Equal(0x10000 + 0x1000, match.Map.Address);
    }

    [Fact]
    public void ReAddingAMapReplacesItsRuleInsteadOfListingItTwice()
    {
        var image = new BinaryImage(TestData.Dump());
        var db = new MapDatabase();
        db.AddRule(TestData.TestMap(), image);

        int first = db.Rules[0].AddressDelta ?? 0;
        var moved = TestData.TestMap();
        moved.Address += 0x10;
        var again = db.AddRule(moved, image);

        var rule = Assert.Single(db.Rules);
        Assert.Equal(first + 0x10, rule.AddressDelta);
        Assert.Equal(rule.MapName, again!.MapName);
    }

    [Fact]
    public void AMapOutsideTheImageAddsNothing()
    {
        var image = new BinaryImage(TestData.Dump());
        var db = new MapDatabase();
        var map = TestData.TestMap();
        map.Address = image.Length - 4;                          // runs past the end

        Assert.Null(db.AddRule(map, image));
        Assert.Empty(db.Rules);
    }
}
