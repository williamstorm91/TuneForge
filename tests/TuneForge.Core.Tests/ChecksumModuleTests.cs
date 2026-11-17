using System.Text;
using TuneForge.Core.Binary;
using TuneForge.Core.Checksums;

namespace TuneForge.Core.Tests;

/// <summary>A plugin as a third party would write it (loaded from this test assembly's DLL).</summary>
public sealed class TestPluginModule : IChecksumModule
{
    public string Name => "Test plugin: byte count";
    public string Description => "Number of bytes covered";
    public int ResultSize => 4;

    public uint Compute(ReadOnlySpan<byte> data, IReadOnlyList<ByteRange> ranges, bool bigEndian, uint initialValue) =>
        (uint)ranges.Sum(r => r.Length) + initialValue;
}

public class ChecksumModuleTests
{
    private static readonly byte[] Check = Encoding.ASCII.GetBytes("123456789");

    [Theory]
    [InlineData("CRC-8", 0xF4u)]
    [InlineData("CRC-8/SAE-J1850", 0x4Bu)]
    [InlineData("CRC-8/AUTOSAR", 0xDFu)]
    [InlineData("CRC-8/MAXIM", 0xA1u)]
    [InlineData("CRC-16/ARC", 0xBB3Du)]
    [InlineData("CRC-16/MODBUS", 0x4B37u)]
    [InlineData("CRC-16/CCITT-FALSE", 0x29B1u)]
    [InlineData("CRC-16/XMODEM", 0x31C3u)]
    [InlineData("CRC-16/KERMIT", 0x2189u)]
    [InlineData("CRC-16/X-25", 0x906Eu)]
    [InlineData("CRC-16/BUYPASS", 0xFEE8u)]
    [InlineData("CRC-32", 0xCBF43926u)]
    [InlineData("CRC-32/BZIP2", 0xFC891918u)]
    [InlineData("CRC-32/MPEG-2", 0x0376E6E7u)]
    [InlineData("CRC-32/POSIX", 0x765E7680u)]
    [InlineData("CRC-32/JAMCRC", 0x340BC6D9u)]
    [InlineData("CRC-32C", 0xE3069283u)]
    public void Catalogue_crcs_match_their_check_values(string name, uint expected)
    {
        var m = Assert.IsType<CrcModule>(ChecksumModules.Get(name));
        Assert.Equal(expected, m.Check());
    }

    private static ChecksumBlock Block(ChecksumAlgorithm a, int len, Endianness e = Endianness.Big, string? module = null) => new()
    {
        Algorithm = a, Module = module, Ranges = [new ByteRange(0, len)], StoreAddress = len, Endianness = e,
    };

    [Fact]
    public void Adler_and_fletcher_match_reference_values()
    {
        var img = new BinaryImage([.. Check, 0, 0, 0, 0]);
        Assert.Equal(0x091E01DEu, ChecksumEngine.Calculate(img, Block(ChecksumAlgorithm.Adler32, 9)));

        var abcde = new BinaryImage([.. "abcde"u8.ToArray(), 0, 0, 0, 0, 0]);
        Assert.Equal(0xC8F0u, ChecksumEngine.Calculate(abcde, Block(ChecksumAlgorithm.Fletcher16, 5)));
        var abcdef = new BinaryImage([.. "abcdef"u8.ToArray(), 0, 0, 0, 0]);
        Assert.Equal(0x56502D2Au, ChecksumEngine.Calculate(abcdef, Block(ChecksumAlgorithm.Fletcher32, 6, Endianness.Little)));
    }

    [Fact]
    public void Module_blocks_verify_and_correct_like_built_in_ones()
    {
        var img = new BinaryImage(new byte[0x110]);
        for (int i = 0; i < 0x100; i++) img[i] = (byte)(i * 7 + 3);
        var b = new ChecksumBlock { Name = "modbus", Algorithm = ChecksumAlgorithm.Module, Module = "CRC-16/MODBUS", Ranges = [new(0, 0x100)], StoreAddress = 0x100, Endianness = Endianness.Little };
        Assert.Equal(2, b.ResultSize);
        Assert.Equal("CRC-16/MODBUS", b.AlgorithmName);
        Assert.False(ChecksumEngine.Verify(img, b).IsValid);
        Assert.Equal(1, ChecksumEngine.FixAll(img, [b]));
        Assert.True(ChecksumEngine.Verify(img, b).IsValid);

        var missing = new ChecksumBlock { Name = "x", Algorithm = ChecksumAlgorithm.Module, Module = "Nope", Ranges = [new(0, 4)], StoreAddress = 8, StoreSize = 4 };
        Assert.Contains("not installed", Assert.Throws<InvalidOperationException>(() => ChecksumEngine.Calculate(img, missing)).Message);
    }

    [Fact]
    public void Definition_files_and_plugins_are_loaded_from_the_folder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "tf_modules_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "ecu.json"), """
                { "modules": [
                    { "type": "crc", "name": "My CRC-16", "family": "Bosch EDC17 (unverified)", "width": 16, "poly": "0x8005", "init": "0xFFFF", "refIn": true, "refOut": true, "xorOut": "0" },
                    { "type": "sum", "name": "My sum", "family": "Bosch ME7.x", "wordSize": 2, "resultSize": 4 }
                ] }
                """);
            File.WriteAllText(Path.Combine(dir, "broken.json"), "{ not json");
            File.Copy(typeof(TestPluginModule).Assembly.Location, Path.Combine(dir, "plugin.dll"));

            ChecksumModules.Load(dir);
            var familyCrc = Assert.IsType<CrcModule>(ChecksumModules.Get("My CRC-16"));
            Assert.Equal(0x4B37u, familyCrc.Check());
            Assert.Equal("Bosch EDC17 (unverified)", familyCrc.Family);
            var familySum = Assert.IsType<SumModule>(ChecksumModules.Get("My sum"));
            Assert.Equal(4, familySum.ResultSize);
            Assert.Equal("Bosch ME7.x", familySum.Family);
            Assert.NotNull(ChecksumModules.Get("Test plugin: byte count"));
            Assert.Contains(ChecksumModules.All, e => e.Module.Name == "Test plugin: byte count" && e.Source == ModuleSource.Plugin);
            Assert.Contains(ChecksumModules.LoadMessages, m => m.StartsWith("broken.json"));
            Assert.NotNull(ChecksumModules.Get("CRC-32C")); // built-ins stay

            // A user definition cannot shadow a built-in or an earlier plugin.
            File.WriteAllText(Path.Combine(dir, "shadow.json"), """
                { "modules": [
                    { "type": "crc", "name": "CRC-32C", "width": 8, "poly": "0x07" },
                    { "type": "crc", "name": "Broken parameters", "width": 7, "poly": "0x07" },
                    { "type": "crc", "name": "Good after bad", "width": 8, "poly": "0x07" }
                ] }
                """);
            ChecksumModules.Load(dir);
            Assert.Equal(0xE3069283u, ((CrcModule)ChecksumModules.Get("CRC-32C")!).Check());
            Assert.Equal(0xF4u, ((CrcModule)ChecksumModules.Get("Good after bad")!).Check());
            Assert.Contains(ChecksumModules.LoadMessages, m => m.Contains("CRC-32C") && m.Contains("duplicates"));
            Assert.Contains(ChecksumModules.LoadMessages, m => m.Contains("Broken parameters"));

            ChecksumModules.SaveDefinition(dir, new ChecksumModuleDefinition { Type = "crc", Name = "Saved", Family = "Example family", Width = 8, Poly = "0x07" });
            ChecksumModules.Load(dir);
            var saved = Assert.IsType<CrcModule>(ChecksumModules.Get("Saved"));
            Assert.Equal(0xF4u, saved.Check());
            Assert.Equal("Example family", saved.Family);
            Assert.Throws<InvalidOperationException>(() => ChecksumModules.SaveDefinition(dir,
                new ChecksumModuleDefinition { Type = "crc", Name = "CRC-32C", Width = 8, Poly = "0x07" }));
        }
        finally
        {
            ChecksumModules.Load(Path.Combine(dir, "none")); // back to built-ins only
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } // plugin DLL stays locked
        }
    }
}

/// <summary>A plugin that knows its own layout: a 16-bit sum in the last two bytes of every 4 KB bank.</summary>
public sealed class BankSumModule : IChecksumModule
{
    public const int BankSize = 0x1000;
    public string Name => "Test: 4 KB bank sum";
    public string Family => "Test ECU family";
    public string Description => "16-bit sum of each 4 KB bank, stored in its last two bytes";
    public int ResultSize => 2;

    public uint Compute(ReadOnlySpan<byte> data, IReadOnlyList<ByteRange> ranges, bool bigEndian, uint initialValue)
    {
        uint s = initialValue;
        foreach (var r in ranges)
            for (int i = r.Start; i + 1 < r.End; i += 2)
                s += bigEndian ? (uint)(data[i] << 8 | data[i + 1]) : (uint)(data[i + 1] << 8 | data[i]);
        return s & 0xFFFF;
    }

    public IReadOnlyList<ChecksumBlock> Locate(ReadOnlySpan<byte> rom)
    {
        var blocks = new List<ChecksumBlock>();
        for (int b = 0; b + BankSize <= rom.Length; b += BankSize)
            blocks.Add(new ChecksumBlock
            {
                Name = $"Bank at 0x{b:X}",
                Algorithm = ChecksumAlgorithm.Module,
                Module = Name,
                Ranges = [new ByteRange(b, b + BankSize - 2)],
                StoreAddress = b + BankSize - 2,
                StoreSize = 2,
                Endianness = Endianness.Big,
            });
        return blocks;
    }
}

/// <summary>A plugin that proposes checksums that do not reproduce the stored value.</summary>
public sealed class LyingModule : IChecksumModule
{
    public string Name => "Test: lying module";
    public string Family => "Any";
    public string Description => "Always proposes 0x1234";
    public int ResultSize => 2;
    public uint Compute(ReadOnlySpan<byte> data, IReadOnlyList<ByteRange> ranges, bool bigEndian, uint initialValue) => 0x1234;
    public IReadOnlyList<ChecksumBlock> Locate(ReadOnlySpan<byte> rom) =>
        [new() { Name = "invented", Algorithm = ChecksumAlgorithm.Module, Ranges = [new ByteRange(0, 0x100)], StoreAddress = 0x100, StoreSize = 2 }];
}

public class ChecksumProbeTests
{
    private static BinaryImage RomWithBankSums()
    {
        var data = new byte[2 * BankSumModule.BankSize];
        new Random(7).NextBytes(data);
        for (int b = 0; b < data.Length; b += BankSumModule.BankSize)
            data[b + BankSumModule.BankSize - 2] = data[b + BankSumModule.BankSize - 1] = 0; // placeholder
        var img = new BinaryImage(data);
        var module = new BankSumModule();
        foreach (var block in module.Locate(img.Span))
        {
            uint v = module.Compute(img.Span, block.Ranges, true, 0);
            img[block.StoreAddress] = (byte)(v >> 8);
            img[block.StoreAddress + 1] = (byte)v;
        }
        return img;
    }

    [Fact]
    public void A_module_that_reproduces_the_rom_is_verified()
    {
        var img = RomWithBankSums();
        ChecksumModules.Register(new BankSumModule());
        var probe = Assert.Single(ChecksumProbe.Run(img.Span), p => p.Module == "Test: 4 KB bank sum");
        Assert.True(probe.IsVerified);
        Assert.Equal(2, probe.Count);
        Assert.Equal("Test ECU family", probe.Family);
        // and every block it produced really checks out
        foreach (var d in probe.Verified)
            Assert.True(ChecksumEngine.Verify(img, d.Block).IsValid);

        // a single flipped byte inside a bank breaks that bank and the probe notices
        var broken = new BinaryImage(img.ToArray());
        broken[0x10] ^= 0xFF;
        var after = Assert.Single(ChecksumProbe.Run(broken.Span), p => p.Module == "Test: 4 KB bank sum");
        Assert.Equal(1, after.Count);
        Assert.Single(after.Rejected);
    }

    [Fact]
    public void A_module_that_invents_checksums_is_rejected()
    {
        ChecksumModules.Register(new LyingModule());
        var probe = Assert.Single(ChecksumProbe.Run(new byte[0x400]), p => p.Module == "Test: lying module");
        Assert.False(probe.IsVerified);
        Assert.Single(probe.Rejected);
        Assert.Empty(ChecksumProbe.Blocks([probe]));
    }

    [Fact]
    public void Detection_also_finds_module_checksums_stored_at_a_region_end()
    {
        // no plugin needed: the catalogue's CRC-16/MODBUS over a 64 KB region, stored in its last two bytes
        var data = new byte[2 * 0x10000];
        new Random(11).NextBytes(data);
        for (int r = 0; r < data.Length; r += 0x10000)
        {
            var module = ChecksumModules.Get("CRC-16/MODBUS")!;
            uint v = module.Compute(data, [new ByteRange(r, r + 0x10000 - 2)], false, 0);
            data[r + 0x10000 - 2] = (byte)(v >> 8);
            data[r + 0x10000 - 1] = (byte)v;
        }
        var found = ChecksumDetector.Detect(new BinaryImage(data));
        var hit = Assert.Single(found, f => f.Block.StoreAddress == 0x10000 - 2);
        Assert.Equal("CRC-16/MODBUS", hit.Block.Module);
    }
}
