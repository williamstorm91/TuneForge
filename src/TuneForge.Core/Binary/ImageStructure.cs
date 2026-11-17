namespace TuneForge.Core.Binary;

/// <summary>What happened to one definition when bytes were inserted or removed.</summary>
public enum ShiftOutcome
{
    /// <summary>The definition lies before the change and keeps its address.</summary>
    Unchanged,
    /// <summary>The definition moved and is still whole.</summary>
    Moved,
    /// <summary>The definition lay inside the removed bytes and no longer exists.</summary>
    Removed,
    /// <summary>The change cut through the definition, so its address moved but its contents are now wrong.</summary>
    Broken,
}

/// <summary>The new address of a definition, and whether to trust it.</summary>
public readonly record struct Shifted(int Address, ShiftOutcome Outcome);

/// <summary>
/// Inserting and removing bytes, which every follow-up address depends on. WinOLS calls this "Insert/Delete window" and
/// "Change project size"; here it produces a <b>new</b> image, so the version you had before still exists and nothing is
/// lost if the change was a mistake.
///
/// Addresses are shifted for the caller: a definition after the change moves with the data, one before it stays, one
/// inside removed bytes is gone, and one the change cuts through is reported as broken rather than silently relocated.
/// </summary>
public static class ImageStructure
{
    /// <summary>Inserts bytes at <paramref name="offset"/> and returns the new image data.</summary>
    public static byte[] Insert(ReadOnlySpan<byte> data, int offset, ReadOnlySpan<byte> bytes)
    {
        if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset), $"0x{offset:X} is outside the {data.Length:N0}-byte image.");
        if (bytes.Length == 0) return data.ToArray();
        var result = new byte[data.Length + bytes.Length];
        data[..offset].CopyTo(result);
        bytes.CopyTo(result.AsSpan(offset));
        data[offset..].CopyTo(result.AsSpan(offset + bytes.Length));
        return result;
    }

    /// <summary>Removes <paramref name="length"/> bytes at <paramref name="offset"/> and returns the new image data.</summary>
    public static byte[] Remove(ReadOnlySpan<byte> data, int offset, int length)
    {
        if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset), $"0x{offset:X} is outside the {data.Length:N0}-byte image.");
        if (length < 0 || offset + length > data.Length) throw new ArgumentOutOfRangeException(nameof(length), $"0x{length:X} bytes at 0x{offset:X} run past the end of the image.");
        if (length == 0) return data.ToArray();
        var result = new byte[data.Length - length];
        data[..offset].CopyTo(result);
        data[(offset + length)..].CopyTo(result.AsSpan(offset));
        return result;
    }

    /// <summary>
    /// Where a definition that covered <c>[address, end)</c> ends up after <paramref name="count"/> bytes were inserted at
    /// (<paramref name="at"/>, or removed when <paramref name="count"/> is negative).
    /// </summary>
    public static Shifted Shift(int address, int end, int at, int count)
    {
        if (count == 0 || end <= at) return new Shifted(address, ShiftOutcome.Unchanged);
        if (count > 0)   // insert
        {
            int shifted = address >= at ? address + count : address;
            bool broken = address < at && end > at;      // the new bytes landed inside the definition
            return new Shifted(shifted, broken ? ShiftOutcome.Broken : address == shifted ? ShiftOutcome.Unchanged : ShiftOutcome.Moved);
        }

        int removed = -count, removeEnd = at + removed;
        if (address >= removeEnd) return new Shifted(address - removed, ShiftOutcome.Moved);
        if (end <= at) return new Shifted(address, ShiftOutcome.Unchanged);
        if (address >= at && end <= removeEnd) return new Shifted(address, ShiftOutcome.Removed);
        // overlaps the removed range but does not lie inside it: it lost or gained bytes it was made of
        int newAddress = address < at ? address : at;
        return new Shifted(newAddress, ShiftOutcome.Broken);
    }
}
