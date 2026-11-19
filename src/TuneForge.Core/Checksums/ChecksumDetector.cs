using TuneForge.Core.Binary;

namespace TuneForge.Core.Checksums;

public enum DetectionConfidence
{
    /// <summary>16-bit value matched — could be coincidence on large files; verify.</summary>
    Medium,

    /// <summary>32-bit value (or value + inverse pair) matched — practically certain.</summary>
    High,
}

public sealed record DetectedChecksum(ChecksumBlock Block, string Method, DetectionConfidence Confidence);

/// <summary>
/// Finds checksums in an <b>unmodified original</b> by trying common layouts and algorithms and keeping only
/// candidates whose stored value equals the calculated value. Because every result is verified against the
/// original's own data, the detector never invents a checksum — it can only miss ones it doesn't know.
/// </summary>
public static class ChecksumDetector
{
    public sealed class Options
    {
        /// <summary>Smallest aligned region tried for "checksum at the end/start of a region" (power of two).</summary>
        public int MinRegionSize { get; set; } = 0x4000;

        public bool FindTables { get; set; } = true;
        public bool FindRegionChecksums { get; set; } = true;
        public bool IncludeMediumConfidence { get; set; } = true;

        /// <summary>Also try every installed checksum module (CRC catalogue, definition files, plugins) per region.</summary>
        public bool IncludeModules { get; set; } = true;

        /// <summary>
        /// Read the checksum tables a Bosch ME7 ROM carries (multipoint descriptors and the main ranges) before trying
        /// layouts generically. When they explain the whole file they are the answer, and the generic passes are not
        /// run, because on a ME7 image they only add guesses around the tables that were just read exactly.
        /// </summary>
        public bool FindMe7Tables { get; set; } = true;
    }

    public static List<DetectedChecksum> Detect(BinaryImage original, Options? options = null)
    {
        options ??= new Options();
        if (options.FindMe7Tables && FindMe7(original) is { Count: > 0 } me7) return me7;

        var found = new List<DetectedChecksum>();
        if (options.FindTables) found.AddRange(FindTables(original));
        if (options.FindRegionChecksums) found.AddRange(FindRegionChecksums(original, options));
        if (!options.IncludeMediumConfidence) found.RemoveAll(f => f.Confidence == DetectionConfidence.Medium);

        // A stored value that is one byte repeated is a fill pattern - 0xC3C3 is Bosch's pad, 0xFFFF erased, 0x0000
        // blank - and an unprogrammed region "verifies" against it. An EDC15 file is mostly 0xC3 fill and the detector
        // reported ten verified checksums on it, every one of them empty. One real checksum equal to 0xC3C3C3C3 is a
        // 1-in-4-billion coincidence; ten in one file is a fill pattern.
        found.RemoveAll(f => IsFill(original, f.Block));

        // drop duplicates (same store address) keeping the most confident; order so that blocks covering
        // other blocks' stored values are corrected after them
        var unique = found.GroupBy(f => f.Block.StoreAddress).Select(g => g.OrderByDescending(f => f.Confidence).First()).ToList();
        int n = 1;
        var ordered = unique.OrderBy(f => f.Block.Ranges.Sum(r => r.Length)).ToList();
        foreach (var f in ordered) f.Block.Name = $"{f.Method} {n++}";
        return ordered;
    }

    /// <summary>
    /// Strategy 0: the ROM's own tables. A Bosch ME7 image states its checksums in data - 16-byte descriptors of
    /// <c>start, end, value, ~value</c> for the multipoint blocks, and a two-range table for the main checksum - so they
    /// are read rather than guessed, and only returned when every one of them reproduces the file. An image whose map
    /// data was edited has stale checksums and yields nothing here, which is what the caller needs to know: those blocks
    /// have to be repaired, not adopted.
    /// </summary>
    private static List<DetectedChecksum>? FindMe7(BinaryImage image)
    {
        if (image.Length < 0x8000) return null;
        if (!ChecksumLayout.TryAdoptFromMe7Rom(image, 0x00800000, out var layout, out _)) return null;
        int n = 1;
        var blocks = new List<DetectedChecksum>();
        foreach (var block in layout.Blocks)
        {
            block.Name = $"ME7 table {n++} 0x{block.Ranges[0].Start + layout.BaseAddress:X}-0x{block.Ranges[0].End - 1 + layout.BaseAddress:X}";
            blocks.Add(new DetectedChecksum(block, "ME7 table", DetectionConfidence.High));
        }
        return blocks;
    }

    // ---------------- strategy 1: descriptor tables ----------------

    /// <summary>
    /// Records of four 32-bit words: start, end, checksum, ~checksum (Bosch-style "multipoint" tables).
    /// The inverse pair alone filters candidates to almost nothing; the computed sum confirms them.
    /// </summary>
    private static IEnumerable<DetectedChecksum> FindTables(BinaryImage img)
    {
        byte[] span = img.ToArray(); // iterator method: spans can't live across yield
        int len = img.Length;
        long pow2 = 1;
        while (pow2 < len) pow2 <<= 1;
        for (int o = 0; o + 16 <= len; o += 4)
        {
            foreach (bool be in new[] { false, true })
            {
                uint sum = ChecksumMath.ReadU32(span, o + 8, be), inv = ChecksumMath.ReadU32(span, o + 12, be);
                if (sum != ~inv || sum == 0 || sum == 0xFFFFFFFF) continue;
                uint start = ChecksumMath.ReadU32(span, o, be), end = ChecksumMath.ReadU32(span, o + 4, be);
                if (end <= start || end - start < 16) continue;
                // ECU addresses usually carry a base (e.g. 0x80000000); rebase into the file.
                long baseAddr = start & ~(pow2 - 1);
                long s = start - baseAddr, e = end - baseAddr;
                if (s < 0 || e >= len) continue;
                foreach (bool inclusive in new[] { true, false })
                {
                    int rs = (int)s, re = (int)(inclusive ? e + 1 : e);
                    foreach (var alg in new[] { ChecksumAlgorithm.Sum16Wide, ChecksumAlgorithm.Sum8Wide, ChecksumAlgorithm.Sum32, ChecksumAlgorithm.Crc32 })
                    {
                        if (alg is ChecksumAlgorithm.Sum16Wide && (re - rs) % 2 != 0) continue;
                        if (alg is ChecksumAlgorithm.Sum32 && (re - rs) % 4 != 0) continue;
                        var block = new ChecksumBlock
                        {
                            Algorithm = alg,
                            Ranges = [new ByteRange(rs, re)],
                            StoreAddress = o + 8,
                            ComplementAddress = o + 12,
                            StoreSize = 4,
                            Endianness = be ? Endianness.Big : Endianness.Little,
                        };
                        if (Matches(img, block))
                        {
                            yield return new DetectedChecksum(block, "Table", DetectionConfidence.High);
                            goto nextRecord;
                        }
                    }
                }
            }
        nextRecord:;
        }
    }

    // ---------------- strategy 2: checksum at the end or start of an aligned region ----------------

    /// <summary>
    /// Tries "value stored in the last / first 2 or 4 bytes of an aligned region" for every power-of-two region size.
    /// Sums are computed once per region and the stored bytes subtracted arithmetically; CRCs need one pass per
    /// store location. Candidates that match arithmetically are confirmed with the real engine before being returned.
    /// </summary>
    private static IEnumerable<DetectedChecksum> FindRegionChecksums(BinaryImage img, Options opt)
    {
        int len = img.Length;
        var sizes = new List<int>();
        for (int size = Math.Min(opt.MinRegionSize, len); size < len; size *= 2) sizes.Add(size);
        sizes.Add(len);
        var span = img.Span.ToArray();
        var regions = sizes.Distinct().SelectMany(size => Enumerable.Range(0, len / size).Select(i => (Start: i * size, End: i * size + size))).ToList();
        var results = new List<DetectedChecksum>[regions.Count];
        Parallel.For(0, regions.Count, i => results[i] = RegionHits(img, span, regions[i].Start, regions[i].End, opt.IncludeModules));
        foreach (var list in results)
            foreach (var hit in list)
                yield return hit;
    }

    private static List<DetectedChecksum> RegionHits(BinaryImage img, byte[] d, int start, int end, bool includeModules)
    {
        var hits = new List<DetectedChecksum>();
        // full-region sums
        uint s8 = 0, s16be = 0, s16le = 0, s32be = 0, s32le = 0;
        bool even = (end - start) % 2 == 0, quad = (end - start) % 4 == 0;
        for (int i = start; i < end; i++) s8 += d[i];
        if (even) for (int i = start; i < end; i += 2) { s16be += (uint)(d[i] << 8 | d[i + 1]); s16le += (uint)(d[i + 1] << 8 | d[i]); }
        if (quad) for (int i = start; i < end; i += 4) { s32be += ChecksumMath.ReadU32(d, i, true); s32le += ChecksumMath.ReadU32(d, i, false); }

        foreach (int size in new[] { 4, 2 })
            foreach (int store in new[] { end - size, start })
            {
                var conf = size == 4 ? DetectionConfidence.High : DetectionConfidence.Medium;
                foreach (bool be in new[] { true, false })
                {
                    uint stored = size == 4 ? ChecksumMath.ReadU32(d, store, be) : ChecksumMath.ReadU16(d, store, be);
                    uint mask = size == 4 ? 0xFFFFFFFF : 0xFFFF;
                    if (stored == 0 || stored == mask) continue;
                    var endian = be ? Endianness.Big : Endianness.Little;

                    // sums with the stored bytes removed
                    uint h8 = s8;
                    for (int k = 0; k < size; k++) h8 -= d[store + k];
                    var sums = new List<(ChecksumAlgorithm Alg, uint Value)> { (size == 4 ? ChecksumAlgorithm.Sum8Wide : ChecksumAlgorithm.Sum8, h8) };
                    if (even && store % 2 == start % 2)
                    {
                        uint h16 = be ? s16be : s16le;
                        for (int k = 0; k < size; k += 2) h16 -= be ? (uint)(d[store + k] << 8 | d[store + k + 1]) : (uint)(d[store + k + 1] << 8 | d[store + k]);
                        sums.Add((size == 4 ? ChecksumAlgorithm.Sum16Wide : ChecksumAlgorithm.Sum16, h16));
                    }
                    if (quad && size == 4 && (store - start) % 4 == 0)
                        sums.Add((ChecksumAlgorithm.Sum32, (be ? s32be : s32le) - ChecksumMath.ReadU32(d, store, be)));

                    foreach (var (alg, raw) in sums)
                        foreach (var comp in new[] { ChecksumComplement.None, ChecksumComplement.Ones, ChecksumComplement.Twos })
                        {
                            uint v = comp switch { ChecksumComplement.Ones => ~raw, ChecksumComplement.Twos => (uint)-(int)raw, _ => raw } & mask;
                            if (v != stored) continue;
                            var c = Cand("Region", alg, start, end, store, size, endian, comp, conf);
                            if (Matches(img, c.Block)) hits.Add(c);
                        }
                }

                // CRCs (one pass per store location, both storage byte orders checked at once)
                var ranges = new List<ByteRange>();
                if (store > start) ranges.Add(new ByteRange(start, store));
                if (store + size < end) ranges.Add(new ByteRange(store + size, end));
                uint crc = size == 4
                    ? ChecksumMath.Compute(ChecksumAlgorithm.Crc32, d, ranges, true, 0)
                    : ChecksumMath.Compute(ChecksumAlgorithm.Crc16Ccitt, d, ranges, true, 0);
                foreach (bool be in new[] { true, false })
                {
                    uint stored = size == 4 ? ChecksumMath.ReadU32(d, store, be) : ChecksumMath.ReadU16(d, store, be);
                    if (stored != crc) continue;
                    var c = Cand("Region", size == 4 ? ChecksumAlgorithm.Crc32 : ChecksumAlgorithm.Crc16Ccitt, start, end, store, size,
                        be ? Endianness.Big : Endianness.Little, ChecksumComplement.None, size == 4 ? DetectionConfidence.High : DetectionConfidence.Medium);
                    if (Matches(img, c.Block)) hits.Add(c);
                }
            }
        if (includeModules) hits.AddRange(ModuleHits(img, d, start, end));
        return hits;
    }

    /// <summary>
    /// The "value stored at the end or start of an aligned region" idea computed with every installed module: the CRC
    /// catalogue, definition files and plugins. This is how a real ECU's scheme is found when nobody has written a
    /// plugin for it yet — e.g. a CRC-32/BZIP2 over a 64 KB bank with the value in the bank's last four bytes.
    /// </summary>
    private static IEnumerable<DetectedChecksum> ModuleHits(BinaryImage img, byte[] d, int start, int end)
    {
        var modules = ChecksumModules.All;
        if (modules.Count == 0) yield break;
        foreach (int size in new[] { 4, 2 })
            foreach (int store in new[] { end - size, start })
            {
                if (store < start || store + size > end) continue;
                var ranges = new List<ByteRange>();
                if (store > start) ranges.Add(new ByteRange(start, store));
                if (store + size < end) ranges.Add(new ByteRange(store + size, end));
                uint mask = size == 4 ? 0xFFFFFFFF : 0xFFFF;
                uint storedBe = size == 4 ? ChecksumMath.ReadU32(d, store, true) : ChecksumMath.ReadU16(d, store, true);
                uint storedLe = size == 4 ? ChecksumMath.ReadU32(d, store, false) : ChecksumMath.ReadU16(d, store, false);
                if ((storedBe == 0 || storedBe == mask) && (storedLe == 0 || storedLe == mask)) continue;

                foreach (var entry in modules)
                {
                    // an 8-bit result matches one region in 256 by chance, which is noise on a large image
                    if (entry.Module.ResultSize < 2) continue;
                    // word-based sums depend on the byte order; CRCs read bytes and ignore it
                    bool wordBased = entry.Module is SumModule;
                    foreach (bool be in wordBased ? new[] { true, false } : new[] { true })
                    {
                        uint value;
                        try { value = entry.Module.Compute(d, ranges, be, 0); }
                        catch (InvalidOperationException) { continue; } // range does not fit the module's word size
                        foreach (var (stored, big) in new[] { (storedBe, true), (storedLe, false) })
                        {
                            if ((value & mask) != stored || stored == 0 || stored == mask) continue;
                            var block = new ChecksumBlock
                            {
                                Algorithm = ChecksumAlgorithm.Module,
                                Module = entry.Module.Name,
                                Ranges = ranges,
                                StoreAddress = store,
                                StoreSize = size,
                                Endianness = big ? Endianness.Big : Endianness.Little,
                            };
                            if (!Matches(img, block)) continue;
                            yield return new DetectedChecksum(block, $"Module {entry.Module.Name}",
                                size == 4 ? DetectionConfidence.High : DetectionConfidence.Medium);
                        }
                    }
                }
            }
    }

    private static DetectedChecksum Cand(string method, ChecksumAlgorithm alg, int start, int end, int store, int size,
        Endianness endian, ChecksumComplement comp, DetectionConfidence conf) =>
        new(new ChecksumBlock
        {
            Algorithm = alg,
            Ranges = [new ByteRange(start, end)],
            StoreAddress = store,
            StoreSize = size,
            Endianness = endian,
            Complement = comp,
        }, method, conf);

    private static bool Matches(BinaryImage img, ChecksumBlock block)
    {
        try
        {
            var r = ChecksumEngine.Verify(img, block);
            // all-0x00 / all-0xFF filler regions "match" trivially for some sums — not a real checksum
            return r.IsValid && r.Stored != 0 && r.Stored != block.Mask;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>True when every byte stored for this block is the same fill value, i.e. nothing was written there.</summary>
    private static bool IsFill(BinaryImage image, ChecksumBlock block)
    {
        int size = Math.Max(1, Math.Min(block.StoreSize, 4));
        if (!image.Contains(block.StoreAddress, size)) return false;
        byte first = image[block.StoreAddress];
        for (int i = 1; i < size; i++)
            if (image[block.StoreAddress + i] != first) return false;
        return first is 0x00 or 0xFF or 0xC3 or 0xAF;
    }
}
