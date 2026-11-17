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
                    { "type": "crc", "name": "My CRC-16", "width": 16, "poly": "0x8005", "init": "0xFFFF", "refIn": true, "refOut": true, "xorOut": "0" },
                    { "type": "sum", "name": "My sum", "wordSize": 2, "resultSize": 4 }
                ] }
                """);
            File.WriteAllText(Path.Combine(dir, "broken.json"), "{ not json");
            File.Copy(typeof(TestPluginModule).Assembly.Location, Path.Combine(dir, "plugin.dll"));

            ChecksumModules.Load(dir);
            Assert.Equal(0x4B37u, ((CrcModule)ChecksumModules.Get("My CRC-16")!).Check());
            Assert.Equal(4, ChecksumModules.Get("My sum")!.ResultSize);
            Assert.NotNull(ChecksumModules.Get("Test plugin: byte count"));
            Assert.Contains(ChecksumModules.All, e => e.Module.Name == "Test plugin: byte count" && e.Source == ModuleSource.Plugin);
            Assert.Contains(ChecksumModules.LoadMessages, m => m.StartsWith("broken.json"));
            Assert.NotNull(ChecksumModules.Get("CRC-32C")); // built-ins stay

            ChecksumModules.SaveDefinition(dir, new ChecksumModuleDefinition { Type = "crc", Name = "Saved", Width = 8, Poly = "0x07" });
            ChecksumModules.Load(dir);
            Assert.Equal(0xF4u, ((CrcModule)ChecksumModules.Get("Saved")!).Check());
        }
        finally
        {
            ChecksumModules.Load(Path.Combine(dir, "none")); // back to built-ins only
            try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } // plugin DLL stays locked
        }
    }
}
