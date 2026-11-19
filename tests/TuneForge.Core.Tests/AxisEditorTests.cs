using System;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The numbers along a map's edges. The three sources behave differently on purpose - an image axis writes to the file, a
/// fixed axis only to the definition, an index axis has nowhere to write - so each is pinned separately, together with the
/// two jobs tuners do most: straighten an axis and reverse it.
/// </summary>
public class AxisEditorTests
{
    private static BinaryImage Image()
    {
        var data = new byte[0x100];
        var img = new BinaryImage(data);
        for (int i = 0; i < 8; i++) img.WriteRaw(0x40 + i * 2, CellType.UInt16, Endianness.Big, 10 * (i + 1));
        return img;
    }

    private static AxisDefinition ImageAxis() => new()
    {
        Source = AxisSource.Image, Address = 0x40, CellType = CellType.UInt16, Endianness = Endianness.Big,
    };

    [Fact]
    public void AnImageAxisReadsItsCellsThroughItsOwnScaling()
    {
        var axis = ImageAxis();
        axis.Scaling = new Scaling(0.5, 3);

        var values = AxisEditor.Read(axis, 8, Image());

        Assert.Equal(new[] { 8.0, 13, 18, 23, 28, 33, 38, 43 }, values.Items);
        Assert.True(values.Editable);
        Assert.True(values.Rising);
        Assert.Contains("stored in the binary", values.Why);
    }

    [Fact]
    public void WritingAnImageAxisPointChangesTheFileAndNothingElse()
    {
        var image = Image();
        var axis = ImageAxis();
        var before = image.ToArray();

        Assert.True(AxisEditor.SetValue(axis, 8, 2, 99, image));

        Assert.Equal(99, AxisEditor.ValueAt(axis, 2, image));
        var changed = Enumerable.Range(0, before.Length).Where(i => before[i] != image[i]).ToArray();
        // exactly one cell, the third one: 30 -> 99 only moves the low byte of the big-endian word
        Assert.Equal(new[] { 0x45 }, changed);
        Assert.Equal(0x63, image[0x45]);
    }

    [Fact]
    public void AFixedAxisIsEditedWithoutTouchingTheBinary()
    {
        var image = Image();
        var axis = new AxisDefinition { Source = AxisSource.Fixed, FixedValues = [1, 2, 3] };
        var before = image.ToArray();

        Assert.True(AxisEditor.SetValue(axis, 3, 1, 42, image));

        Assert.Equal(new[] { 1.0, 42, 3 }, axis.FixedValues);
        Assert.Equal(before, image.ToArray());
    }

    [Fact]
    public void AnIndexAxisSaysItCannotBeEditedAndCanBeMadeFixed()
    {
        var image = Image();
        var axis = new AxisDefinition { Source = AxisSource.Index };

        var values = AxisEditor.Read(axis, 4, image);
        Assert.False(values.Editable);
        Assert.Equal(new[] { 0.0, 1, 2, 3 }, values.Items);
        Assert.False(AxisEditor.SetValue(axis, 4, 1, 5, image));

        AxisEditor.MakeFixed(axis, 4, image);
        Assert.Equal(AxisSource.Fixed, axis.Source);
        Assert.Equal(new[] { 0.0, 1, 2, 3 }, axis.FixedValues);
        Assert.True(AxisEditor.SetValue(axis, 4, 1, 5, image));
    }

    [Fact]
    public void AnAxisOutsideTheImageIsNotEditableAndDoesNotThrow()
    {
        var axis = new AxisDefinition { Source = AxisSource.Image, Address = 0xF0, CellType = CellType.UInt16 };
        var values = AxisEditor.Read(axis, 16, Image());     // 32 bytes from 0xF0 runs past the 0x100-byte image

        Assert.False(values.Editable);
        Assert.Contains("outside", values.Why);
        Assert.False(AxisEditor.SetValue(axis, 16, 15, 1, Image()));
    }

    [Fact]
    public void ReverseWritesTheSamePointsTheOtherWayRound()
    {
        var image = Image();
        var axis = ImageAxis();

        int written = AxisEditor.Reverse(axis, 8, image);

        Assert.Equal(8, written);                            // every point moves when eight are reversed
        Assert.Equal(Enumerable.Range(1, 8).Select(i => 10.0 * i).Reverse(), AxisEditor.Read(axis, 8, image).Items);
        Assert.False(AxisEditor.IsRising(AxisEditor.Read(axis, 8, image).Items));
        Assert.True(AxisEditor.IsFalling(AxisEditor.Read(axis, 8, image).Items));
    }

    [Fact]
    public void FitLinearSpreadsTheAxisBetweenItsEnds()
    {
        var image = Image();
        var axis = ImageAxis();
        AxisEditor.SetValue(axis, 8, 3, 999, image);         // one point out of line

        int written = AxisEditor.FitLinear(axis, 8, image);

        Assert.Equal(1, written);
        Assert.Equal(new[] { 10.0, 20, 30, 40, 50, 60, 70, 80 }, AxisEditor.Read(axis, 8, image).Items);
        Assert.Equal(0, AxisEditor.FitLinear(axis, 8, image));   // nothing left to do
    }

    [Fact]
    public void FlatAndOutOfRangeAxesAreRecognisable()
    {
        var flat = new AxisDefinition { Source = AxisSource.Fixed, FixedValues = [5, 5, 5] };
        Assert.True(AxisEditor.Read(flat, 3, null).Flat);
        Assert.False(AxisEditor.Read(flat, 3, null).Rising);

        var rising = new AxisDefinition { Source = AxisSource.Fixed, FixedValues = [5, 6, 7] };
        Assert.False(AxisEditor.Read(rising, 3, null).Flat);
        Assert.True(AxisEditor.IsRising(rising.FixedValues));
        Assert.False(AxisEditor.IsFalling(rising.FixedValues));

        var down = new AxisDefinition { Source = AxisSource.Fixed, FixedValues = [7, 6, 5] };
        Assert.True(AxisEditor.IsFalling(down.FixedValues));
    }

    [Fact]
    public void OutOfRangeIndicesAreRefusedRatherThanClamped()
    {
        var axis = new AxisDefinition { Source = AxisSource.Fixed, FixedValues = [1, 2] };
        Assert.Throws<ArgumentOutOfRangeException>(() => AxisEditor.SetValue(axis, 2, 2, 3, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => AxisEditor.ValueAt(axis, -1, null));
    }

    [Fact]
    public void DescribeShowsTheEndsAndTheCount()
    {
        var axis = new AxisDefinition { Source = AxisSource.Fixed, FixedValues = [10, 20, 30, 40, 50] };
        string text = AxisEditor.Describe(AxisEditor.Read(axis, 5, null).Items, "rpm");
        Assert.Equal("10, 20, 30 … 50 rpm  (5 points)", text);
    }
}
