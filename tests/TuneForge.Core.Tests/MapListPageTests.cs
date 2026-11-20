using System;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Compare;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The page made for paper: every definition with the columns a tuner needs to read a map list on a desk, and a change
/// column when a version is given. Checked as a file, which is the only way printing can be tested without a printer.
/// </summary>
public class MapListPageTests
{
    private static Project Build()
    {
        var project = Project.FromBinary(new byte[0x400], "Audi A3");
        project.Info.VehicleType = "A3 8L 1.8T";
        project.Info.EcuName = "ME7.5";
        project.Info.SoftwareNumber = "8N0906018CB";
        project.Info.Customer = "Muster GmbH";
        project.Maps.Add(new MapDefinition
        {
            Name = "KFMIOP", Description = "injection quantity", Folder = "Injection", Unit = "%",
            Address = 0x100, Columns = 16, Rows = 16, CellType = CellType.UInt16, Endianness = Endianness.Big,
            Scaling = new Scaling(0.0234, 0), Min = 0, Max = 100,
            XAxis = new AxisDefinition { Name = "nmot", Source = AxisSource.Image, Address = 0x1C05E },
            YAxis = new AxisDefinition { Name = "rl", Source = AxisSource.Fixed, FixedValues = [0, 10, 20] },
        });
        project.Maps.Add(new MapDefinition
        {
            Name = "CWESWEZ", Folder = "", Address = 0x200, Columns = 8, CellType = CellType.UInt8, Endianness = Endianness.Big,
        });
        return project;
    }

    [Fact]
    public void EveryMapAppearsUnderItsFolderWithTheColumnsThatMatter()
    {
        string page = MapListPage.Build(Build());

        Assert.Contains("Audi A3", page);
        Assert.Contains("8N0906018CB", page);
        Assert.Contains("Muster GmbH", page);
        Assert.Contains("KFMIOP", page);
        Assert.Contains("injection quantity", page);
        Assert.Contains("0x100", page);
        Assert.Contains("16×16", page);
        Assert.Contains("0.0234", page);
        Assert.Contains("nmot", page);       // the axis addresses, so the list can be checked against the file
        Assert.Contains("(no folder)", page);
    }

    [Fact]
    public void ThePageIsPrintReadyAndSelfContained()
    {
        string page = MapListPage.Build(Build());
        Assert.Contains("@media print", page);          // no navigation, sensible margins
        Assert.DoesNotContain("http://", page);         // nothing to fetch while printing
        Assert.DoesNotContain("<script", page);
        Assert.StartsWith("<!doctype html>", page);
    }

    [Fact]
    public void AComparisonVersionAddsTheChangedColumn()
    {
        var project = Build();
        var version = new ProjectVersion { Name = "Stage 1", Image = project.Original.Image.Clone() };
        for (int i = 0; i < 8; i++) version.Image.WriteRaw(0x200 + i, CellType.UInt8, Endianness.Big, 77);
        project.Versions.Add(version);

        string page = MapListPage.Build(project, version);
        Assert.Contains("Changes against Stage 1", page);
        Assert.Contains("class=\"changed\"", page);
        Assert.Contains(">8<", page);                   // eight changed cells, in the row of the map that changed
    }

    [Fact]
    public void AMapListWithNoFoldersStillGroups()
    {
        var project = Project.FromBinary(new byte[0x100], "Empty");
        project.Maps.Add(new MapDefinition { Name = "SOLO", Address = 0x10 });
        string page = MapListPage.Build(project);
        Assert.Contains("(no folder)", page);
        Assert.Contains("SOLO", page);
    }

    [Fact]
    public void HtmlInANameIsEscaped()
    {
        var project = Project.FromBinary(new byte[0x100], "X");
        project.Maps.Add(new MapDefinition { Name = "<b>KF</b> & co", Address = 0x10, Description = "<script>alert(1)</script>" });
        string page = MapListPage.Build(project);
        Assert.DoesNotContain("<script>", page);
        Assert.Contains("&lt;b&gt;KF&lt;/b&gt; &amp; co", page);
    }

    [Fact]
    public void ThePageSetupReachesThePrintedPage()
    {
        var project = new TuneForge.Core.Projects.Project { Name = "Print test" };
        project.Versions.Add(new TuneForge.Core.Projects.ProjectVersion { Name = "Original", Image = new BinaryImage(new byte[0x100]) });

        string html = MapListPage.Build(project, null, new MapListPage.Options
        {
            Paper = "Letter", Landscape = true, MarginMm = 22.5, FontPt = 9,
        });

        Assert.Contains("@page{size:Letter landscape;margin:22.5mm}", html);
        Assert.Contains("font:9pt", html);

        string a4 = MapListPage.Build(project);
        Assert.Contains("@page{size:A4;margin:14mm}", a4);
        Assert.Contains("font:11pt", a4);
    }
}
