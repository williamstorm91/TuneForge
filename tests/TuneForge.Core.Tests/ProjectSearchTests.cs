using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// Searching map definitions across project files on disk: "which of my originals already defines this map". A damaged
/// file must not hide the rest, which is the case that matters when a folder has been around for years.
/// </summary>
public class ProjectSearchTests
{
    private static Project MakeProject(string name, params (string Name, string Folder, int Address)[] maps)
    {
        var project = Project.FromBinary(new byte[0x100], name);
        foreach (var (mapName, folder, address) in maps)
            project.Maps.Add(new MapDefinition
            {
                Name = mapName, Folder = folder, Address = address, Columns = 4, Rows = 4, CellType = CellType.UInt8,
            });
        return project;
    }

    private static string Write(string folder, Project project)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, project.Name + ProjectFile.Extension);
        ProjectFile.Save(project, path);
        return path;
    }

    [Fact]
    public void ItFindsAMapByNameAcrossProjects()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_search_" + Guid.NewGuid().ToString("N"));
        try
        {
            Write(dir, MakeProject("Audi", ("KFMIOP", "Injection", 0x100), ("KFLDRL", "Load", 0x200)));
            Write(Path.Combine(dir, "sub"), MakeProject("Golf", ("KFMIOP", "Injection", 0x300)));

            var result = ProjectSearch.InFolder(dir, "KFMIOP");
            Assert.Equal(2, result.Hits.Count);
            Assert.Equal(2, result.FilesWithHits);
            Assert.Empty(result.Warnings);
            Assert.Contains(result.Hits, h => h.Map.Address == 0x300);

            // the table printer says which file and which project each hit came from
            string table = ProjectSearch.ToTable(result);
            Assert.Contains("Audi", table);
            Assert.Contains("Golf", table);
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void ItSearchesFoldersDescriptionsAndUnitsToo()
    {
        var maps = new[]
        {
            new MapDefinition { Name = "A", Folder = "Injection", Description = "Einspritzmenge" },
            new MapDefinition { Name = "B", Folder = "Ignition", Unit = "Grad KW" },
        };
        Assert.True(ProjectSearch.Matches(maps[0], "injection"));      // folder
        Assert.True(ProjectSearch.Matches(maps[0], "Einspritz"));      // description
        Assert.True(ProjectSearch.Matches(maps[1], "grad"));           // unit
        Assert.False(ProjectSearch.Matches(maps[1], "injection"));
        Assert.True(ProjectSearch.Matches(maps[1], ""));               // empty query matches everything
    }

    [Fact]
    public void ADamagedProjectIsReportedAndTheRestStillSearch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_search_" + Guid.NewGuid().ToString("N"));
        try
        {
            Write(dir, MakeProject("Good", ("KFMIOP", "Injection", 0x100)));
            File.WriteAllText(Path.Combine(dir, "Broken" + ProjectFile.Extension), "{ not a project");

            var result = ProjectSearch.InFolder(dir, "KF");
            Assert.Single(result.Hits);
            Assert.Single(result.Warnings);
            Assert.Contains("Broken", result.Warnings[0]);
            Assert.Equal(1, result.FilesScanned);       // the readable one
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void TheLimitIsRespectedAndTheFolderCanBeNonRecursive()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_search_" + Guid.NewGuid().ToString("N"));
        try
        {
            Write(dir, MakeProject("Top", ("KFA", "f", 0x100), ("KFB", "f", 0x110), ("KFC", "f", 0x120)));
            Write(Path.Combine(dir, "deep"), MakeProject("Deep", ("KFD", "f", 0x200)));

            // non-recursive: only the three maps of the project in the root folder
            Assert.Equal(3, ProjectSearch.InFolder(dir, "KF", recursive: false).Hits.Count);
            Assert.Equal(2, ProjectSearch.InFolder(dir, "KF", limit: 2).Hits.Count);
            Assert.Equal(4, ProjectSearch.InFolder(dir, "KF").Hits.Count);        // plus the one in the subfolder
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }

    [Fact]
    public void NoMatchSaysSoRatherThanReturningAnEmptyList()
    {
        var result = new ProjectSearchResult([], [], 7);
        Assert.Contains("No map matched in 7 project", ProjectSearch.ToTable(result));
    }
}
