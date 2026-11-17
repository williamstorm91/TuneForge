using TuneForge.Core.Binary;
using TuneForge.Core.Maps;
using TuneForge.Core.Projects;

namespace TuneForge.Core.Tests;

public class DefinitionHistoryTests
{
    private static Project NewProject()
    {
        var p = Project.FromBinary(TestData.Dump(), "t");
        p.Maps.Add(TestData.TestMap());
        return p;
    }

    [Fact]
    public void Edit_add_delete_are_undone_in_order_and_keep_object_identity()
    {
        var p = NewProject();
        var h = new DefinitionHistory(p);
        var map = p.Maps[0];

        h.Record("Edit TestMap", () => { map.Name = "Boost"; map.Scaling = new Scaling(0.1, -5); map.XAxis.Name = "rpm"; });
        var added = new MapDefinition { Name = "Extra", Address = 0x20000 };
        h.Record("Add Extra", () => p.Maps.Add(added));
        h.Record("Delete Boost", () => p.Maps.Remove(map));

        Assert.Single(p.Maps);
        Assert.Equal("Delete Boost", h.UndoName);

        h.Undo();
        Assert.Equal(2, p.Maps.Count);
        Assert.Same(added, p.Maps[1]);
        Assert.Equal("Boost", p.Maps[0].Name);
        Assert.Equal(map.Id, p.Maps[0].Id);

        h.Undo();
        Assert.Single(p.Maps);
        Assert.Same(map, p.Maps[0]);

        h.Undo();
        Assert.Equal("TestMap16x16", map.Name);
        Assert.Equal(Scaling.Identity, map.Scaling);
        Assert.Equal("", map.XAxis.Name);
        Assert.False(h.CanUndo);

        h.Redo();
        h.Redo();
        h.Redo();
        Assert.Single(p.Maps);
        Assert.Equal("Extra", p.Maps[0].Name);
        Assert.Same(added, p.Maps[0]);
    }

    [Fact]
    public void Unchanged_commit_records_nothing()
    {
        var p = NewProject();
        var h = new DefinitionHistory(p);
        var before = h.Capture();
        Assert.False(h.Commit("Cancelled dialog", before));
        Assert.False(h.CanUndo);
    }

    [Fact]
    public void Shared_clock_orders_binary_and_definition_steps()
    {
        var p = NewProject();
        var clock = new UndoClock();
        var defs = new DefinitionHistory(p, clock);
        var data = new EditHistory(p.Versions[1].Image, clock: clock);
        object? last = null;
        clock.StepRecorded += s => last = s;

        p.Versions[1].Image[0] = 0x55;
        Assert.Same(data, last);
        defs.Record("Rename", () => p.Maps[0].Name = "X");
        Assert.Same(defs, last);

        Assert.True(defs.UndoSeq > data.UndoSeq);
        defs.Undo();
        data.Undo();
        // the most recently undone (smallest seq) is redone first
        Assert.True(data.RedoSeq < defs.RedoSeq);
    }
}
