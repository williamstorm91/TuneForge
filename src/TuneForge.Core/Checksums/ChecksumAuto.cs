using TuneForge.Core.Binary;

namespace TuneForge.Core.Checksums;

/// <summary>What the first checksum reader that recognises an image says about it.</summary>
/// <param name="Engine">Stable id: a family reader's id (see <see cref="IChecksumReader"/>), me7, generic, or none.</param>
/// <param name="Name">What to show a user, e.g. "ME7", "Generic".</param>
/// <param name="Structures">How many checksum structures the reader can check.</param>
/// <param name="Invalid">How many of them do not hold.</param>
/// <param name="Details">One line per structure, for a details view.</param>
/// <param name="Note">Why there is no reader, when there is none and something went wrong.</param>
/// <param name="UnitOne">The noun the reader counts in, singular ("region"); <paramref name="UnitMany"/> its plural.</param>
public sealed record ChecksumVerdict(string Engine, string Name, int Structures, int Invalid, IReadOnlyList<string> Details,
    string Note = "", string UnitOne = "block", string UnitMany = "blocks")
{
    public bool HasReader => Engine != "none";
    public bool AllValid => HasReader && Invalid == 0;

    /// <summary>"12 regions" / "5 blocks" – the noun each reader counts in.</summary>
    public string Unit => Structures == 1 ? UnitOne : UnitMany;

    public static ChecksumVerdict None(string note = "") => new("none", "No checksum reader", 0, 0, [], note);
}

/// <summary>
/// One place that asks every checksum reader this build has, in a fixed order – the family readers registered by
/// add-ons (<see cref="ChecksumReaders"/>), an ME7 layout read out of the ROM, then the generic detector – and lets the
/// first one that recognises the image answer. The coverage sweep, the main window's checksum badge, "Correct checksums now",
/// save and export all go through here, so they cannot disagree about a file.
/// </summary>
public static class ChecksumAuto
{
    /// <summary>
    /// Reads the verdict without changing anything. <paramref name="original"/> is where the generic detector looks
    /// for blocks (a modified version's own sums no longer line up, so they are found on the original); without it the
    /// image itself is used.
    /// </summary>
    public static ChecksumVerdict Inspect(BinaryImage image, BinaryImage? original = null, bool includeGeneric = true)
    {
        try
        {
            foreach (var reader in ChecksumReaders.All)
                if (reader.Inspect(image, original) is { } verdict) return verdict;

            if (TryMe7(image) is { } me7)
            {
                var results = me7.Verify(image);
                return new("me7", "ME7", results.Count, results.Count(r => !r.IsValid),
                    results.Select(r => $"{r.Block.Name}  {(r.IsValid ? "OK" : $"stored 0x{r.Stored:X8}, should be 0x{r.Calculated:X8}")}").ToList());
            }

            if (includeGeneric && Generic(image, original) is { Count: > 0 } blocks)
            {
                var results = blocks.Select(b => (Block: b, Result: ChecksumEngine.Verify(image, b))).ToList();
                return new("generic", "Generic", blocks.Count, results.Count(r => !r.Result.IsValid),
                    results.Select(r => $"{r.Block.Name}  {(r.Result.IsValid ? "OK" : $"stored 0x{r.Result.Stored:X8}, should be 0x{r.Result.Calculated:X8}")}").ToList());
            }
            return ChecksumVerdict.None();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OverflowException or IndexOutOfRangeException)
        {
            return ChecksumVerdict.None(ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// Corrects whatever does not hold, with the reader that recognises the image, and returns how many structures it
    /// wrote and the verdict afterwards. A file that already holds is left byte for byte as it was.
    /// </summary>
    public static (int Corrected, ChecksumVerdict After) Fix(BinaryImage image, BinaryImage? original = null, bool includeGeneric = true)
    {
        var before = Inspect(image, original, includeGeneric);
        if (!before.HasReader || before.Invalid == 0) return (0, before);

        switch (before.Engine)
        {
            case var id when ChecksumReaders.All.FirstOrDefault(r => r.Id == id) is { } reader:
                reader.Fix(image, original);
                break;
            case "me7":
                if (TryMe7(image) is { } me7) ChecksumEngine.FixAll(image, me7.Blocks);
                break;
            case "generic":
                if (Generic(image, original) is { Count: > 0 } blocks) ChecksumEngine.FixAll(image, blocks);
                break;
        }

        var after = Inspect(image, original, includeGeneric);
        return (Math.Max(0, before.Invalid - after.Invalid), after);
    }

    private static ChecksumLayout? TryMe7(BinaryImage image)
    {
        try { return ChecksumLayout.FromMe7Rom(image.Span, 0x00800000, "ME7"); }
        catch (FormatException) { return null; }
    }

    private static List<ChecksumBlock> Generic(BinaryImage image, BinaryImage? original) =>
        ChecksumDetector.Detect(original ?? image).Select(d => d.Block).ToList();
}
