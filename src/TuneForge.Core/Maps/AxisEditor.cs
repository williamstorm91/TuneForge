using TuneForge.Core.Binary;

namespace TuneForge.Core.Maps;

/// <summary>
/// The numbers along a map's edges. An axis is one of three things: cells in the image (an address and a cell type), a
/// fixed list kept in the definition, or nothing at all (0, 1, 2 …). This is the arithmetic behind "edit axis values",
/// "make it a fixed axis", "straighten it" and "reverse it", kept out of the dialog so it can be tested on its own.
///
/// Editing an axis that lives in the image writes to the binary, which is an ordinary undoable edit; editing a fixed axis
/// only touches the definition, which is the caller's undo step. Writing an axis point never changes the map's own cells.
/// </summary>
public static class AxisEditor
{
    /// <summary>An axis as the dialog shows it: what it holds now, where it comes from, and whether it can be typed into.</summary>
    public sealed record Values(AxisDefinition Axis, int Count, double[] Items, bool Editable, string Why)
    {
        public bool Rising => AxisEditor.IsRising(Items);

        /// <summary>An axis that goes nowhere is usually a wrong address or a wrong cell type.</summary>
        public bool Flat => Items.Length > 1 && Items.Distinct().Count() == 1;
    }

    public static Values Read(AxisDefinition axis, int count, BinaryImage? image)
    {
        var items = new double[Math.Max(0, count)];
        for (int i = 0; i < items.Length; i++) items[i] = ValueAt(axis, i, image);

        bool editable = CanEdit(axis, count, image);
        string why = axis.Source switch
        {
            AxisSource.Image when image == null => "no binary to read the axis from",
            AxisSource.Image when axis.CellType.Size() * count > 0 && !image!.Contains(axis.Address, axis.CellType.Size() * count)
                => $"the axis is outside the {image.Length:N0}-byte image",
            AxisSource.Image => "stored in the binary: editing it changes the file",
            AxisSource.Fixed => "kept in the definition: editing it changes the map, not the file",
            _ => "no axis data: the values are 0, 1, 2 … until the axis is given a source",
        };
        return new Values(axis, count, items, editable, why);
    }

    /// <summary>One axis value, in physical units. An index axis answers with its own position.</summary>
    public static double ValueAt(AxisDefinition axis, int index, BinaryImage? image)
    {
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(index), index, "Axis index must not be negative.");
        int size = axis.CellType.Size();
        return axis.Source switch
        {
            AxisSource.Image when image != null && image.Contains(axis.Address + index * size, size) =>
                axis.Scaling.ToPhysical(image.ReadRaw(axis.Address + index * size, axis.CellType, axis.Endianness)),
            AxisSource.Fixed when index < axis.FixedValues.Count => axis.FixedValues[index],
            _ => index,
        };
    }

    public static bool CanEdit(AxisDefinition axis, int count, BinaryImage? image) => axis.Source switch
    {
        AxisSource.Fixed => true,
        AxisSource.Image => image != null && count > 0 && image.Contains(axis.Address, axis.CellType.Size() * count),
        _ => false,
    };

    /// <summary>Writes one axis value. Returns false when this axis cannot hold values; throws when the index is outside it.</summary>
    public static bool SetValue(AxisDefinition axis, int count, int index, double physical, BinaryImage? image)
    {
        if ((uint)index >= (uint)count)
            throw new ArgumentOutOfRangeException(nameof(index), $"Axis point {index} is outside the {count}-point axis.");
        switch (axis.Source)
        {
            case AxisSource.Fixed:
                while (axis.FixedValues.Count < count) axis.FixedValues.Add(axis.FixedValues.Count);
                axis.FixedValues[index] = physical;
                return true;
            case AxisSource.Image:
                if (image == null) return false;
                int size = axis.CellType.Size();
                int addr = axis.Address + index * size;
                if (!image.Contains(addr, size)) return false;
                image.WriteRaw(addr, axis.CellType, axis.Endianness, axis.Scaling.ToRaw(physical));
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Copies the axis values the map shows now into the definition and switches it to a fixed axis, so an axis that
    /// only exists as 0, 1, 2 … (or as cells in a file that must not be touched) can be edited at all. The binary is
    /// not written: the numbers move from the file to the definition, and they are the same numbers.
    /// </summary>
    public static void MakeFixed(AxisDefinition axis, int count, BinaryImage? image)
    {
        var items = Read(axis, count, image).Items;
        axis.FixedValues = [.. items];
        axis.Source = AxisSource.Fixed;
    }

    /// <summary>True when every step goes the same way and none of them is zero.</summary>
    public static bool IsRising(IReadOnlyList<double> values)
    {
        for (int i = 1; i < values.Count; i++)
            if (!(values[i] > values[i - 1])) return false;
        return true;
    }

    public static bool IsFalling(IReadOnlyList<double> values)
    {
        for (int i = 1; i < values.Count; i++)
            if (!(values[i] < values[i - 1])) return false;
        return true;
    }

    /// <summary>
    /// Writes the values back to front, which is what "reverse this axis" means: the same points, the other way round.
    /// Returns how many points changed.
    /// </summary>
    public static int Reverse(AxisDefinition axis, int count, BinaryImage? image)
    {
        var items = Read(axis, count, image).Items;
        int written = 0;
        for (int i = 0; i < count; i++)
        {
            double wanted = items[count - 1 - i];
            if (Math.Abs(items[i] - wanted) <= 0) continue;
            if (SetValue(axis, count, i, wanted, image)) written++;
        }
        return written;
    }

    /// <summary>
    /// Spreads the axis evenly between its present first and last value - "make this axis linear", the usual fix for a
    /// scaling that was typed in by hand and does not grow smoothly. Returns how many points changed.
    /// </summary>
    public static int FitLinear(AxisDefinition axis, int count, BinaryImage? image)
    {
        var items = Read(axis, count, image).Items;
        if (count < 2) return 0;
        double first = items[0], last = items[^1], step = (last - first) / (count - 1);
        int written = 0;
        for (int i = 0; i < count; i++)
        {
            double wanted = first + step * i;
            if (Math.Abs(items[i] - wanted) < 1e-9) continue;
            if (SetValue(axis, count, i, wanted, image)) written++;
        }
        return written;
    }

    /// <summary>
    /// What the axis would have to be for the map to be evenly spaced, as text - offered in the dialog so the user can
    /// see the numbers before writing them ("10, 20, 30 … 160" instead of "make it linear" and a guess).
    /// </summary>
    public static string Describe(IReadOnlyList<double> values, string unit = "")
    {
        if (values.Count == 0) return "(no values)";
        static string N(double v) => v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
        string suffix = unit.Length > 0 ? " " + unit : "";
        if (values.Count == 1) return N(values[0]) + suffix;
        string head = string.Join(", ", values.Take(3).Select(N));
        return values.Count <= 3
            ? head + suffix
            : $"{head} … {N(values[^1])}{suffix}  ({values.Count} points)";
    }
}
