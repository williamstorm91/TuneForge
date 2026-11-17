using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Tests;

public class MapCopiesTests
{
    private static BinaryImage WithCopies(out MapDefinition map)
    {
        var img = new BinaryImage(TestData.Dump());
        map = TestData.TestMap();
        var data = img.Span.Slice(0x10000, map.ByteLength).ToArray();
        var axes = img.Span.Slice(0xFFC0, 0x40).ToArray();
        // copy 1 with its own axes at the same distance, copy 2 without axes
        img.WriteBytes(0x30000 - 0x40, axes);
        img.WriteBytes(0x30000, data);
        img.WriteBytes(0x50002, data);
        return img;
    }

    [Fact]
    public void Finds_identical_copies_and_moves_axes_that_moved_too()
    {
        var img = WithCopies(out var map);
        Assert.Equal([0x30000, 0x50002], MapCopies.Find(img, map));

        var c1 = MapCopies.DefinitionFor(img, map, 0x30000);
        Assert.Equal((0x30000 - 0x20, 0x30000 - 0x40), (c1.XAxis.Address, c1.YAxis.Address));
        Assert.Equal(map.Id, c1.CopyOf);
        var c2 = MapCopies.DefinitionFor(img, map, 0x50002);
        Assert.Equal((0xFFE0, 0xFFC0), (c2.XAxis.Address, c2.YAxis.Address)); // shares the original's axes
    }

    [Fact]
    public void Constant_maps_are_not_searched()
    {
        var img = new BinaryImage(new byte[0x1000]);
        var map = new MapDefinition { Address = 0x100, Columns = 8, Rows = 2, CellType = CellType.UInt16 };
        Assert.Empty(MapCopies.Find(img, map));
    }

    [Fact]
    public void Writing_to_copies_is_one_undo_step()
    {
        var img = WithCopies(out var map);
        var h = new EditHistory(img);
        var copies = MapCopies.Find(img, map).Select(a => MapCopies.DefinitionFor(img, map, a)).ToList();
        var all = new List<MapDefinition> { map };
        all.AddRange(copies);
        Assert.Equal(2, MapCopies.Group(all, copies[0]).Count); // the original and the other copy

        new MapAccessor(img, map).Apply([(0, 0), (3, 4)], CellOperation.Add, 50);
        Assert.Equal(2, MapCopies.WriteToCopies(img, map, MapCopies.Group(all, map)));
        Assert.Equal(1050, new MapAccessor(img, copies[1]).Get(0, 0));
        Assert.Equal(0, MapCopies.WriteToCopies(img, map, copies));

        h.Undo();
        Assert.Equal(1000, new MapAccessor(img, copies[0]).Get(0, 0));
        Assert.Equal(1050, new MapAccessor(img, map).Get(0, 0));
    }
}
