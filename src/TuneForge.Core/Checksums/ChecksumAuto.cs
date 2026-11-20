using TuneForge.Core.Binary;

namespace TuneForge.Core.Checksums;

/// <summary>What the first checksum reader that recognises an image says about it.</summary>
/// <param name="Engine">Stable id: edc16, medc17, edc15, mjd, marelli, me7, generic, or none.</param>
/// <param name="Name">What to show a user: "EDC16", "MED17/EDC17", "EDC15P v4.1 (classic)", "ME7", "Generic".</param>
/// <param name="Structures">How many checksum structures the reader can check.</param>
/// <param name="Invalid">How many of them do not hold.</param>
/// <param name="Details">One line per structure, for a details view.</param>
/// <param name="Note">Why there is no reader, when there is none and something went wrong.</param>
public sealed record ChecksumVerdict(string Engine, string Name, int Structures, int Invalid, IReadOnlyList<string> Details, string Note = "")
{
    public bool HasReader => Engine != "none";
    public bool AllValid => HasReader && Invalid == 0;

    /// <summary>"12 regions" / "5 blocks" – the noun each reader counts in.</summary>
    public string Unit => Engine switch
    {
        "edc16" or "edc15" => Structures == 1 ? "region" : "regions",
        "medc17" => Structures == 1 ? "structure" : "structures",
        "mjd" => Structures == 1 ? "checksum" : "checksums",
        _ => Structures == 1 ? "block" : "blocks",
    };

    public static ChecksumVerdict None(string note = "") => new("none", "No checksum reader", 0, 0, [], note);
}

/// <summary>
/// One place that asks every checksum reader this build has, in a fixed order – EDC16 regions, MED17/EDC17 block
/// tables, EDC15P v4.1 regions, Magneti Marelli MJD and IAW headers, an ME7 layout read out of the ROM, then the generic detector – and lets the first one
/// that recognises the image answer. The coverage sweep, the main window's checksum badge, "Correct checksums now",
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
            var edc16 = Edc16Scanner.Scan(image.Span);
            if (edc16.Regions.Count > 0)
                return new("edc16", "EDC16", edc16.Regions.Count, edc16.Regions.Count - edc16.VerifiedCount,
                    edc16.Regions.Select(r => $"{r.Range}  {(r.Valid ? "OK" : $"stored 0x{r.Stored:X8}, should be 0x{r.Expected:X8}")}").ToList());

            var medc17 = Medc17Scanner.Scan(image.Span);
            if (medc17.Blocks.Count > 0)
                return new("medc17", "MED17/EDC17", medc17.CheckableCount, medc17.CheckableCount - medc17.VerifiedCount,
                    medc17.Blocks.Select(b => $"0x{b.Offset:X6} {b.BlockName}  " +
                                              (b.Unprogrammed ? "reserved" : $"{b.VerifiedCount}/{b.Structures.Count} hold")).ToList());

            var edc15 = Edc15Scanner.Scan(image.Span);
            if (edc15.Regions.Count > 0)
                return new("edc15", edc15.Variant, edc15.CheckableCount, edc15.CheckableCount - edc15.VerifiedCount,
                    edc15.Regions.Where(r => !r.Empty)
                        .Select(r => $"{r.Range}  {(r.Valid ? "OK" : $"stored 0x{r.Stored:X8}, should be 0x{r.Calculated:X8}")}").ToList());

            if (MjdScanner.Scan(image.Span, original == null ? default : original.Span) is { CheckableCount: > 0 } mjd)
                return new("mjd", "Marelli " + mjd.Family, mjd.CheckableCount, mjd.CheckableCount - mjd.VerifiedCount,
                    mjd.Fields.Select(f => $"{f.Name} at 0x{f.Offset:X}  " + (f.Calculated is not { } calc ? $"not checked: {f.How}"
                        : f.Valid ? $"OK ({f.How})" : $"stored 0x{f.Stored:X4}, should be 0x{calc:X4} ({f.How})")).ToList(),
                    string.Join(" ", mjd.Notes));

            var marelli = MarelliScanner.Scan(image.Span);
            if (marelli.Checksums.Count > 0)
                return new("marelli", "Marelli " + marelli.Layout, marelli.Checksums.Count, marelli.Checksums.Count - marelli.VerifiedCount,
                    marelli.Checksums.Select(c => $"{c.Describe()}  " +
                                                  (c.Valid ? "OK" : $"stored 0x{c.Stored:X4}, should be 0x{c.Calculated:X4}")).ToList());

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
            case "edc16":
                Edc16Scanner.Fix(image, Edc16Scanner.Scan(image.Span).Regions);
                break;
            case "medc17":
                Medc17Fixer.Fix(image, Medc17Scanner.Scan(image.Span).Blocks);
                break;
            case "edc15":
                Edc15Scanner.Fix(image, Edc15Scanner.Scan(image.Span).Regions);
                break;
            case "mjd":
                MjdScanner.Fix(image, original == null ? default : original.Span);
                break;
            case "marelli":
                MarelliScanner.Fix(image, MarelliScanner.Scan(image.Span).Checksums);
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
