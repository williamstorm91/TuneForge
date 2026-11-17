using TuneForge.Core.Binary;

namespace TuneForge.Core.Checksums;

/// <summary>
/// Result of asking one module to find its checksums in a ROM: the blocks it found <b>and that reproduced the stored
/// values</b>, plus the blocks it proposed that did not (a module is allowed to propose, not to assert).
/// </summary>
public sealed record ModuleProbe(ChecksumModules.Entry Entry, IReadOnlyList<DetectedChecksum> Verified, IReadOnlyList<string> Rejected)
{
    public string Module => Entry.Module.Name;
    public string Family => Entry.Module.Family;
    public int Count => Verified.Count;

    /// <summary>True when at least one checksum was found and verified against the original.</summary>
    public bool IsVerified => Verified.Count > 0;
}

/// <summary>
/// Runs every installed module's <see cref="IChecksumModule.Locate"/> against an unmodified original and keeps only the
/// blocks whose stored value the module reproduces. This is what makes an ECU-specific plugin trustworthy: it is never
/// believed on the strength of its name, only on the strength of a ROM it explains byte for byte.
/// Generic algorithms (CRC catalogue, sums) carry no layout knowledge and return nothing here — the
/// <see cref="ChecksumDetector"/> covers those.
/// </summary>
public static class ChecksumProbe
{
    public static List<ModuleProbe> Run(ReadOnlySpan<byte> rom, int maxBlocks = 256)
    {
        var image = new BinaryImage(rom.ToArray());
        var result = new List<ModuleProbe>();
        foreach (var entry in ChecksumModules.All)
        {
            List<ChecksumBlock> proposed;
            try
            {
                proposed = [.. entry.Module.Locate(rom)];
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IndexOutOfRangeException
                                          or ArgumentOutOfRangeException or OverflowException)
            {
                result.Add(new ModuleProbe(entry, [], [$"Locate failed: {ex.Message}"]));
                continue;
            }
            if (proposed.Count == 0) continue;

            var verified = new List<DetectedChecksum>();
            var rejected = new List<string>();
            foreach (var block in proposed.Take(maxBlocks))
            {
                // a module always checks with itself, whatever the proposed block said
                block.Algorithm = ChecksumAlgorithm.Module;
                block.Module = entry.Module.Name;
                if (block.Name.Length == 0) block.Name = $"{entry.Module.Name} {verified.Count + 1}";
                try
                {
                    var check = ChecksumEngine.Verify(image, block);
                    if (!check.IsValid)
                    {
                        rejected.Add($"{block.Name}: stored 0x{check.Stored:X}, module computes 0x{check.Calculated:X}");
                        continue;
                    }
                    if (check.Stored == 0 || check.Stored == block.Mask)
                    {
                        rejected.Add($"{block.Name}: stored value is all zeros or all ones");
                        continue;
                    }
                    verified.Add(new DetectedChecksum(block, entry.Module.Name, Confidence(block)));
                }
                catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IndexOutOfRangeException)
                {
                    rejected.Add($"{block.Name}: {ex.Message}");
                }
            }

            // one block per stored address, the most certain first
            var unique = verified
                .GroupBy(v => v.Block.StoreAddress)
                .Select(g => g.OrderByDescending(v => v.Confidence).First())
                .OrderBy(v => v.Block.StoreAddress)
                .ToList();
            result.Add(new ModuleProbe(entry, unique, rejected));
        }
        return result.OrderByDescending(p => p.Count).ThenBy(p => p.Module).ToList();
    }

    /// <summary>Verified checksum blocks of every module that explained the ROM, ready to add to a project.</summary>
    public static List<ChecksumBlock> Blocks(IEnumerable<ModuleProbe> probes) => probes.SelectMany(p => p.Verified.Select(v => v.Block)).ToList();

    private static DetectionConfidence Confidence(ChecksumBlock block) =>
        block.ResultSize >= 4 || block.ComplementAddress is not null ? DetectionConfidence.High : DetectionConfidence.Medium;
}
