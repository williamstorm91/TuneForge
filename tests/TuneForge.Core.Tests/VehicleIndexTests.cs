using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Identification;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The vehicle index: the "Models.txt" role, where a part number or an ECU type becomes a car. Matching is literal on
/// purpose - a wrong vehicle on a customer's file is worse than an empty field - and the tests pin that.
/// </summary>
public class VehicleIndexTests
{
    private const string Csv = """
        # make;model;engine;ecu;partnumbers;notes
        Audi;A3 8L;1.8T AUM;ME7.5;8N0906018CB 0261206795;
        Audi;A3 8P;1.8 TFSI;MED17.5.2;8P0907115;stage files on the NAS
        BMW;E46 330i;M54B30;MS43;7 508 430;
        """;

    [Fact]
    public void ItParsesTheCsvAndSkipsComments()
    {
        var index = VehicleIndex.Parse(Csv);
        Assert.Equal(3, index.Entries.Count);
        Assert.Equal("Audi A3 8L 1.8T AUM", index.Entries[0].Vehicle);
        Assert.Equal(2, index.Entries[0].PartNumbers.Count);
    }

    [Fact]
    public void APartNumberFindsItsVehicleWithOrWithoutThePrintedSpacing()
    {
        var index = VehicleIndex.Parse(Csv);
        Assert.Equal("A3 8L", index.ByPartNumber("8N0906018CB")!.Model);
        Assert.Equal("A3 8L", index.ByPartNumber("0261 206 795")!.Model);     // spaces and case are ignored
        Assert.Equal("E46 330i", index.ByPartNumber("7508430")!.Model);       // BMW prints it in groups
    }

    [Fact]
    public void TooShortAPartNumberIsNotMatched()
    {
        var index = VehicleIndex.Parse(Csv);
        Assert.Null(index.ByPartNumber("795"));                              // would match half the table
        Assert.Null(index.ByPartNumber(""));
    }

    [Fact]
    public void AnEcuTypeMatchesEveryVehicleThatUsesIt()
    {
        var index = VehicleIndex.Parse(Csv);
        Assert.Single(index.ByEcu("me7.5"));
        Assert.Empty(index.ByEcu("EDC17"));
    }

    [Fact]
    public void TheBestEntryPrefersAPartNumberAndOnlyUsesAnEcuWhenItIsUnambiguous()
    {
        var index = VehicleIndex.Parse(Csv);

        var byPart = index.BestFor(new EcuIdentity { Family = "ME7.5", PartNumbers = ["0261206795"] });
        Assert.Equal("A3 8L", byPart!.Model);

        // one ME7.5 vehicle in this index, so the type is enough
        Assert.Equal("A3 8L", index.BestFor(new EcuIdentity { Family = "ME7.5" })!.Model);

        // two cars share MS43 once another is added: then the type alone is no longer evidence
        index.Add(new VehicleEntry("BMW", "E46 325i", "", "MS43", ["7 508 431"], ""));
        Assert.Equal(2, index.ByEcu("MS43").Count);
        Assert.Null(index.BestFor(new EcuIdentity { Family = "MS43" }));
        // with a part number, the ambiguity is settled
        Assert.Equal("E46 330i", index.BestFor(new EcuIdentity { Family = "MS43", PartNumbers = ["7508430"] })!.Model);
    }

    [Fact]
    public void TheCsvRoundTrips()
    {
        string path = Path.Combine(Path.GetTempPath(), "tf_vehicles_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            var index = VehicleIndex.Parse(Csv);
            index.Save(path);
            var back = VehicleIndex.Load(path);
            Assert.Equal(index.Entries.Count, back.Entries.Count);
            Assert.Equal("8N0906018CB", back.ByPartNumber("8N0906018CB")!.PartNumbers[0]);
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    [Fact]
    public void ARealRomIsMatchedThroughItsPartNumber()
    {
        string? rom = ReferenceData.File("roms", "8N0906018CB.bin");
        if (rom == null) return;

        var identity = EcuIdentifier.Identify(new BinaryImage(File.ReadAllBytes(rom)));
        var index = VehicleIndex.Parse(Csv);
        var entry = index.BestFor(identity);

        Assert.NotNull(entry);
        Assert.Equal("A3 8L", entry!.Model);
        Assert.Equal("ME7.5", entry.Ecu);
    }
}
