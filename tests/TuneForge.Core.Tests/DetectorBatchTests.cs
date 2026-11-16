using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;
using TuneForge.Core.Library;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Tests;

public class ChecksumDetectorTests
{
    private static BinaryImage RandomImage(int size = 0x40000, int seed = 3)
    {
        var b = new byte[size];
        new Random(seed).NextBytes(b);
        return new BinaryImage(b);
    }

    [Fact]
    public void Wide_sum_and_complement_pair_round_trip()
    {
        var img = RandomImage();
        var block = new ChecksumBlock
        {
            Algorithm = ChecksumAlgorithm.Sum16Wide, Ranges = [new(0x1000, 0x2000)], StoreAddress = 0x30000,
            ComplementAddress = 0x30004, StoreSize = 4, Endianness = Endianness.Little,
        };
        Assert.False(ChecksumEngine.Verify(img, block).IsValid);
        ChecksumEngine.FixAll(img, [block]);
        var r = ChecksumEngine.Verify(img, block);
        Assert.True(r.IsValid);
        Assert.Equal(~r.Stored, (uint)img.ReadRaw(0x30004, CellType.UInt32, Endianness.Little));
        Assert.True(r.Stored > 0xFFFF);  // not truncated to 16 bits
    }

    [Fact]
    public void Detects_bosch_style_table_with_rebased_addresses()
    {
        var img = RandomImage();
        // table record at 0x3F000: start, end (inclusive), sum, ~sum — addresses with 0x80000000 base, little-endian
        var truth = new ChecksumBlock { Algorithm = ChecksumAlgorithm.Sum16Wide, Ranges = [new(0x8000, 0x10000)], StoreSize = 4, Endianness = Endianness.Little, StoreAddress = 0x3F008, ComplementAddress = 0x3F00C };
        img.WriteRaw(0x3F000, CellType.UInt32, Endianness.Little, 0x80008000);
        img.WriteRaw(0x3F004, CellType.UInt32, Endianness.Little, 0x8000FFFF);
        ChecksumEngine.FixAll(img, [truth]);

        var found = ChecksumDetector.Detect(img, new ChecksumDetector.Options { FindRegionChecksums = false });
        var d = Assert.Single(found);
        Assert.Equal(DetectionConfidence.High, d.Confidence);
        Assert.Equal((0x8000, 0x10000), (d.Block.Ranges[0].Start, d.Block.Ranges[0].End));
        Assert.Equal(ChecksumAlgorithm.Sum16Wide, d.Block.Algorithm);
        Assert.Equal(0x3F00C, d.Block.ComplementAddress);
    }

    [Fact]
    public void Detects_region_crc_and_inverted_sum()
    {
        var img = RandomImage();
        var crc = new ChecksumBlock { Algorithm = ChecksumAlgorithm.Crc32, Ranges = [new(0, 0x20000)], StoreAddress = 0x1FFFC, Endianness = Endianness.Big };
        var sum = new ChecksumBlock { Algorithm = ChecksumAlgorithm.Sum32, Ranges = [new(0x20000, 0x40000)], StoreAddress = 0x20000, Endianness = Endianness.Little, Complement = ChecksumComplement.Ones };
        ChecksumEngine.FixAll(img, [crc, sum]);

        var found = ChecksumDetector.Detect(img, new ChecksumDetector.Options { FindTables = false, IncludeMediumConfidence = false });
        Assert.Contains(found, f => f.Block.Algorithm == ChecksumAlgorithm.Crc32 && f.Block.StoreAddress == 0x1FFFC && f.Block.Ranges[0].End == 0x20000);
        Assert.Contains(found, f => f.Block.Algorithm == ChecksumAlgorithm.Sum32 && f.Block.StoreAddress == 0x20000 && f.Block.Complement == ChecksumComplement.Ones);

        // the detected setup corrects a modified file
        var mod = img.Clone();
        mod[0x100] ^= 0xFF;
        mod[0x30000] ^= 0xFF;
        Assert.Equal(2, ChecksumEngine.FixAll(mod, found.Select(f => f.Block)));
        Assert.Equal(ChecksumEngine.Calculate(mod, crc), ChecksumEngine.ReadStored(mod, crc));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void Random_data_has_no_high_confidence_checksums(int seed)
    {
        var found = ChecksumDetector.Detect(RandomImage(seed: seed), new ChecksumDetector.Options { IncludeMediumConfidence = false });
        Assert.Empty(found);
    }

    [Fact]
    public void Presets_fit_only_matching_originals()
    {
        string path = Path.Combine(Path.GetTempPath(), $"tf-presets-{Guid.NewGuid():N}.json");
        try
        {
            var img = RandomImage();
            var block = new ChecksumBlock { Algorithm = ChecksumAlgorithm.Crc32, Ranges = [new(0, 0x40000)], StoreAddress = 0x3FFFC };
            ChecksumEngine.FixAll(img, [block]);
            var store = ChecksumPresetStore.Open(path);
            store.Add("Test ECU", [block], img.Length);
            store.Add("Other size", [block], 0x80000);

            var reopened = ChecksumPresetStore.Open(path);
            var fit = Assert.Single(reopened.FindFits(img));
            Assert.True(fit.AllValid);
            Assert.False(Assert.Single(reopened.FindFits(RandomImage(seed: 9))).AllValid);
        }
        finally { File.Delete(path); }
    }
}

public class BatchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tf-batch-" + Guid.NewGuid().ToString("N"));
    private string Dir(string n) { var d = Path.Combine(_root, n); Directory.CreateDirectory(d); return d; }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static readonly ChecksumBlock Crc = new() { Algorithm = ChecksumAlgorithm.Crc32, Ranges = [new(0, 0x80000)], StoreAddress = 0x7FFFC };

    private static byte[] Original(int variant = 0)
    {
        var d = TestData.Dump();
        if (variant != 0) d[0x60000] ^= (byte)variant;   // different VIN/immo area, same software
        var img = new BinaryImage(d);
        ChecksumEngine.FixAll(img, [Crc]);
        return img.ToArray();
    }

    [Fact]
    public void Applies_library_tune_to_many_originals_and_fixes_checksums()
    {
        var lib = TuneLibrary.Open(Dir("lib"));
        var ori = Original();
        var mod = (byte[])ori.Clone();
        new MapAccessor(new BinaryImage(mod), TestData.TestMap()).Apply(new CellRect(0, 0, 15, 15).Cells(), CellOperation.Percent, 7);
        ChecksumEngine.FixAll(new BinaryImage(mod), [Crc]);
        lib.Add(ori, mod, new LibraryEntry { Title = "Stage 1", Options = ["Stage 1"] });

        var input = Dir("in");
        File.WriteAllBytes(Path.Combine(input, "car_a.bin"), Original(1));
        File.WriteAllBytes(Path.Combine(input, "car_b.bin"), Original(2));
        File.WriteAllBytes(Path.Combine(input, "other.bin"), new byte[1000]);

        var results = BatchProcessor.Run(Directory.GetFiles(input).OrderBy(f => f), new BatchOptions
        {
            Action = BatchAction.ApplyLibraryTune, Library = lib, OutputFolder = Dir("out"), RequiredOptions = ["stage 1"],
        }).ToList();

        Assert.Equal([BatchStatus.Ok, BatchStatus.Ok, BatchStatus.Skipped], results.Select(r => r.Status));
        foreach (var r in results.Take(2))
        {
            var outImg = new BinaryImage(File.ReadAllBytes(r.Output!));
            Assert.Equal(1070, new MapAccessor(outImg, TestData.TestMap()).Get(0, 0));      // tune applied
            Assert.True(ChecksumEngine.Verify(outImg, Crc).IsValid);                         // checksum valid for this car
            Assert.Contains("auto-detected", r.Detail);
        }
        string csv = BatchProcessor.ToCsv(results);
        Assert.Contains("car_a_tuned.bin", csv);
        Assert.Equal(4, csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Fact]
    public void Correct_checksums_with_preset_and_identify()
    {
        var input = Dir("in2");
        var bad = Original();
        bad[0x100] ^= 1;
        File.WriteAllBytes(Path.Combine(input, "mod.bin"), bad);
        var preset = new ChecksumPreset { Name = "P", FileSize = bad.Length, Blocks = [Crc] };

        var r = Assert.Single(BatchProcessor.Run([Path.Combine(input, "mod.bin")], new BatchOptions { Action = BatchAction.CorrectChecksums, Preset = preset, OutputFolder = Dir("out2") }));
        Assert.Equal(BatchStatus.Ok, r.Status);
        Assert.True(ChecksumEngine.Verify(new BinaryImage(File.ReadAllBytes(r.Output!)), Crc).IsValid);

        var id = Assert.Single(BatchProcessor.Run([Path.Combine(input, "mod.bin")], new BatchOptions { Action = BatchAction.Identify }));
        Assert.Equal(bad.Length, id.Size);
        Assert.Equal(64, id.Sha256.Length);
    }

    [Fact]
    public void Missing_requirements_are_reported_up_front()
    {
        Assert.Throws<ArgumentException>(() => BatchProcessor.Run([], new BatchOptions { Action = BatchAction.ApplyLibraryTune, OutputFolder = _root }).ToList());
        Assert.Throws<ArgumentException>(() => BatchProcessor.Run([], new BatchOptions { Action = BatchAction.CorrectChecksums, OutputFolder = _root }).ToList());
    }
}
