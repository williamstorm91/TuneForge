using TuneForge.Core.Checksums;
using TuneForge.Core.Compare;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;

namespace TuneForge.Core.Tests;

public class BookmarkReportTests
{
    [Fact]
    public void Bookmarks_toggle_navigate_and_persist()
    {
        var p = Project.FromBinary(new byte[1024], "b");
        Assert.NotNull(p.ToggleBookmark(0x200, "immo"));
        p.ToggleBookmark(0x100);
        p.ToggleBookmark(0x300);
        Assert.Equal(0x200, p.NextBookmark(0x100)!.Offset);
        Assert.Equal(0x100, p.NextBookmark(0x300)!.Offset);          // wraps
        Assert.Equal(0x300, p.NextBookmark(0x100, forward: false)!.Offset);
        Assert.Null(p.ToggleBookmark(0x300));                        // second toggle removes
        Assert.Equal(2, p.Bookmarks.Count);

        using var ms = new MemoryStream();
        ProjectFile.Save(p, ms);
        ms.Position = 0;
        var q = ProjectFile.Load(ms);
        Assert.Equal([0x100, 0x200], q.Bookmarks.Select(b => b.Offset));
        Assert.Equal("immo", q.Bookmarks[1].Note);
    }

    [Fact]
    public void Old_project_files_without_bookmarks_still_load()
    {
        var p = Project.FromBinary(new byte[64], "old");
        using var ms = new MemoryStream();
        ProjectFile.Save(p, ms);
        ms.Position = 0;
        Assert.Empty(ProjectFile.Load(ms).Bookmarks);
    }

    [Fact]
    public void Report_lists_changed_maps_unmapped_bytes_and_checksums()
    {
        var p = Project.FromBinary(TestData.Dump(), "Golf");
        p.Info.EcuName = "EDC17";
        var map = TestData.TestMap();
        map.Name = "Torque <limit>";
        map.Unit = "Nm";
        p.Maps.Add(map);
        p.Checksums.Add(new ChecksumBlock { Name = "Main", Algorithm = ChecksumAlgorithm.Sum16, Ranges = [new(0, 0x8000)], StoreAddress = 0x7FFE });
        var mod = p.Versions[1].Image;
        new MapAccessor(mod, map).Apply(new CellRect(0, 0, 1, 1).Cells(), CellOperation.Percent, 10);
        ChecksumEngine.FixAll(mod, p.Checksums);

        var r = CompareReport.Build(p, p.Original, p.Versions[1]);
        var line = Assert.Single(r.Maps);
        Assert.Equal(4, line.ChangedCells);
        Assert.Equal(10, line.MaxDeltaPercent, 1);
        Assert.Single(r.Unmapped);                     // the checksum bytes
        Assert.True(Assert.Single(r.Checksums).IsValid);

        string html = r.ToHtml();
        Assert.Contains("Torque &lt;limit&gt;", html);   // encoded
        Assert.Contains("EDC17", html);
        Assert.Contains("4 / 256", html);
        Assert.Contains("Torque <limit>", r.ToText());
    }
}
