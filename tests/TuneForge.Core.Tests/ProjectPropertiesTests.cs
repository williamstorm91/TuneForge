using System;
using System.IO;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Project properties as a small file: a workshop fills the vehicle, ECU numbers and customer in once and reuses them.
/// The file carries no binary and no maps, and applying it never erases a field with an empty one.
/// </summary>
public class ProjectPropertiesTests
{
    private static ProjectInfo Info() => new()
    {
        VehicleType = "Audi A3 8L", Make = "Audi", Model = "A3", Engine = "1.8T AUM",
        EcuManufacturer = "Bosch", EcuName = "ME7.5", HardwareNumber = "0261206795",
        SoftwareNumber = "8N0906018CB", Customer = "Muster GmbH", Notes = "stage 1",
    };

    [Fact]
    public void APropertiesFileRoundTrips()
    {
        var file = ProjectPropertiesFile.From(Info(), "cb.tfp");
        var again = ProjectPropertiesFile.Parse(file.ToJson());

        Assert.Equal(file.EcuName, again.EcuName);
        Assert.Equal(file.SoftwareNumber, again.SoftwareNumber);
        Assert.Equal(file.Customer, again.Customer);
        Assert.Equal(file.Notes, again.Notes);
        Assert.Equal(ProjectPropertiesFile.FormatId, again.Format);

        var target = new ProjectInfo();
        again.ApplyTo(target);
        Assert.Equal("ME7.5", target.EcuName);
        Assert.Equal("8N0906018CB", target.SoftwareNumber);
    }

    [Fact]
    public void AnEmptyFieldDoesNotEraseAnExistingOne()
    {
        var incoming = new ProjectPropertiesFile { EcuName = "MED17.5.2", Customer = "" };
        var target = new ProjectInfo { EcuName = "ME7.5", Customer = "Keep me" };

        incoming.ApplyTo(target);
        Assert.Equal("MED17.5.2", target.EcuName);     // replaced
        Assert.Equal("Keep me", target.Customer);      // not erased
    }

    [Fact]
    public void TheDifferencesAreListedForAConfirmation()
    {
        var incoming = new ProjectPropertiesFile { EcuName = "MED17.5.2", Customer = "New customer", Notes = "" };
        var differences = incoming.Differences(new ProjectInfo { EcuName = "ME7.5", Customer = "Old", Notes = "keep" });

        Assert.Contains(differences, d => d.StartsWith("ECU:") && d.Contains("MED17.5.2"));
        Assert.Contains(differences, d => d.StartsWith("Customer:"));
        Assert.DoesNotContain(differences, d => d.StartsWith("Notes:"));   // an empty incoming value changes nothing
    }

    [Fact]
    public void AFileOfAnotherKindIsRefusedByName()
    {
        Assert.Throws<FormatException>(() => ProjectPropertiesFile.Parse("{\"format\":\"tuneforge-mapdb\"}"));
        Assert.Throws<FormatException>(() => ProjectPropertiesFile.Parse("{ nope"));
    }

    [Fact]
    public void ItSavesAndLoadsFromDisk()
    {
        string path = Path.Combine(Path.GetTempPath(), "tf_props_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            ProjectPropertiesFile.From(Info()).Save(path);
            var back = ProjectPropertiesFile.Load(path);
            Assert.Equal("8N0906018CB", back.SoftwareNumber);
            Assert.Equal("Muster GmbH", back.Customer);
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }
}
