using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Export;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The bundle sent to a customer: the binary, the definitions, the properties and the change report in one zip, plus the
/// text for the mail. "Attach to mail" cannot be done from a link, so what is tested is that the thing to attach is
/// complete and that nothing sensitive travels in it.
/// </summary>
public class ProjectBundleTests
{
    private static Project Build()
    {
        var data = new byte[0x400];
        for (int i = 0; i < data.Length - 4; i++) data[i] = (byte)(i * 5 + 1);
        var project = Project.FromBinary(data, "Test ECU");
        project.Info.Customer = "Muster GmbH";
        project.Info.EcuName = "ME7.5";
        project.Info.SoftwareNumber = "8N0906018CB";
        project.Maps.Add(new MapDefinition
        {
            Name = "KFMIOP", Folder = "Injection", Address = 0x100, Columns = 4, Rows = 4,
            CellType = CellType.UInt8, Endianness = Endianness.Big, Scaling = new Scaling(0.5, 0),
        });
        var stage = new ProjectVersion { Name = "Stage 1", Image = project.Original.Image.Clone() };
        for (int i = 0; i < 16; i++) stage.Image.WriteRaw(0x100 + i, CellType.UInt8, Endianness.Big, 90);
        project.Versions.Add(stage);
        return project;
    }

    [Fact]
    public void TheBundleHoldsEverythingTheRecipientNeeds()
    {
        var project = Build();
        var version = project.Versions.Last();
        string zip = Path.Combine(Path.GetTempPath(), "tf_bundle_" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            var entries = ProjectBundle.Create(project, version, zip);
            Assert.True(File.Exists(zip));
            Assert.Contains("maps.csv", entries);
            Assert.Contains("properties.json", entries);
            Assert.Contains("change-report.html", entries);
            Assert.Contains(entries, e => e.EndsWith(".bin"));

            using var archive = ZipFile.OpenRead(zip);
            Assert.Equal(entries.Count, archive.Entries.Count);
            Assert.All(archive.Entries, e => Assert.True(e.Length > 0, e.FullName));

            string report = Read(archive, "change-report.html");
            Assert.Contains("KFMIOP", report);

            string properties = Read(archive, "properties.json");
            Assert.Contains("8N0906018CB", properties);
            string maps = Read(archive, "maps.csv");
            Assert.Contains("KFMIOP", maps);
        }
        finally { try { File.Delete(zip); } catch (IOException) { } }
    }

    [Fact]
    public void TheBinaryInTheBundleIsTheVersionAskedFor()
    {
        var project = Build();
        var version = project.Versions.Last();
        string zip = Path.Combine(Path.GetTempPath(), "tf_bundle_" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            ProjectBundle.Create(project, version, zip);
            using var archive = ZipFile.OpenRead(zip);
            var binary = archive.Entries.Single(e => e.FullName.EndsWith(".bin"));
            using var stream = binary.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            Assert.Equal(version.Image.ToArray(), memory.ToArray());
            Assert.NotEqual(project.Original.Image.ToArray(), memory.ToArray());
        }
        finally { try { File.Delete(zip); } catch (IOException) { } }
    }

    [Fact]
    public void NothingSensitiveTravelsInTheBundle()
    {
        var project = Build();
        string zip = Path.Combine(Path.GetTempPath(), "tf_bundle_" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            ProjectBundle.Create(project, project.Versions.Last(), zip);
            using var archive = ZipFile.OpenRead(zip);
            // no checksum keys, no licence, no settings file
            Assert.DoesNotContain(archive.Entries, e =>
                e.FullName.Contains("licen", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.Contains("key", StringComparison.OrdinalIgnoreCase) ||
                e.FullName.Contains("settings", StringComparison.OrdinalIgnoreCase));
            // and the report does not carry the vendor signing key
            Assert.DoesNotContain("BEGIN", Read(archive, "change-report.html"));
        }
        finally { try { File.Delete(zip); } catch (IOException) { } }
    }

    [Fact]
    public void TheMailTextNamesTheFileAndWhatIsInside()
    {
        var project = Build();
        var version = project.Versions.Last();
        var (subject, body) = ProjectBundle.MailText(project, version, "C:/tmp/Test_Stage1.zip");

        Assert.Contains("Test ECU", subject);
        Assert.Contains("Stage 1", subject);
        Assert.Contains("Test_Stage1.zip", body);
        Assert.Contains("8N0906018CB", body);
        Assert.Contains("change-report.html", body);
    }

    [Fact]
    public void AProjectWithoutMapsStillBundles()
    {
        var project = Project.FromBinary(new byte[0x100], "Empty");
        string zip = Path.Combine(Path.GetTempPath(), "tf_bundle_" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            var entries = ProjectBundle.Create(project, project.Original, zip);
            Assert.DoesNotContain("maps.csv", entries);
            using var archive = ZipFile.OpenRead(zip);
            Assert.Equal(3, archive.Entries.Count);      // binary, properties, report
        }
        finally { try { File.Delete(zip); } catch (IOException) { } }
    }

    private static string Read(ZipArchive archive, string name)
    {
        using var stream = archive.GetEntry(name)!.Open();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
