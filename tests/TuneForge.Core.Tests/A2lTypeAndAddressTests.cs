using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// A2L characteristics whose value type the engine cannot represent, and A2Ls that address 32-bit TriCore memory.
/// Both used to lose whole files: one 64-bit table aborted the import, and every address of a 0x80000000-based file
/// overflowed an int. The files here are tiny on purpose; the real EDC17 and EDC16 files in the external corpus are
/// read by <see cref="RealA2lCorpusTests"/>.
/// </summary>
public class A2lTypeAndAddressTests
{
    /// <summary>Two characteristics sharing a layout, plus one with a 64-bit value type.</summary>
    private const string Mixed = """
        /begin PROJECT P ""
          /begin MODULE M ""
            /begin MOD_COMMON "" BYTE_ORDER MSB_FIRST /end MOD_COMMON
            /begin COMPU_METHOD CM_IDENT "" IDENTICAL "%6.0" ""
            /end COMPU_METHOD
            /begin RECORD_LAYOUT RL_16
              FNC_VALUES 1 UWORD ROW_DIR DIRECT
            /end RECORD_LAYOUT
            /begin RECORD_LAYOUT RL_64
              FNC_VALUES 1 FLOAT64_IEEE ROW_DIR DIRECT
            /end RECORD_LAYOUT
            /begin CHARACTERISTIC KEEP_A "" VALUE 0x800A1234 RL_16 0 CM_IDENT 0 65535
            /end CHARACTERISTIC
            /begin CHARACTERISTIC SKIP_64 "" VALUE 0x800A1240 RL_64 0 CM_IDENT 0 65535
            /end CHARACTERISTIC
            /begin CHARACTERISTIC KEEP_B "" VALUE 0x800A1244 RL_16 0 CM_IDENT 0 65535
            /end CHARACTERISTIC
          /end MODULE
        /end PROJECT
        """;

    [Fact]
    public void An_unsupported_value_type_skips_only_that_characteristic()
    {
        var r = A2lImporter.Parse(Mixed);

        Assert.Equal(["KEEP_A", "KEEP_B"], r.Maps.Select(m => m.Name).ToArray());
        var warning = Assert.Single(r.Warnings, w => w.StartsWith("'SKIP_64'"));
        Assert.Contains("FLOAT64_IEEE", warning);
        Assert.Contains("no cell type", warning);
    }

    [Fact]
    public void TriCore_addresses_rebase_without_overflow()
    {
        // no image: the lowest address becomes zero, so a definition set can be imported on its own
        var alone = A2lImporter.Parse(Mixed);
        Assert.Equal(0x1234, alone.Maps.Single(m => m.Name == "KEEP_A").Address);
        Assert.Equal(0x1244, alone.Maps.Single(m => m.Name == "KEEP_B").Address);
        Assert.All(alone.Maps, m => Assert.InRange(m.Address, 0, 0xFFFF));

        // with a 1 MB image the base is the power-of-two block the addresses fall in, so they land inside the file
        var image = new BinaryImage(new byte[0x100000]);
        var rebased = A2lImporter.Parse(Mixed, new A2lImporter.Options { ImageLength = image.Length, Image = image });
        Assert.Equal(0xA1234, rebased.Maps.Single(m => m.Name == "KEEP_A").Address);
        Assert.All(rebased.Maps, m => Assert.InRange(m.EndAddress, 1, image.Length));
    }

    [Fact]
    public void The_reported_base_offset_is_the_one_that_was_applied()
    {
        var r = A2lImporter.Parse(Mixed);
        Assert.Contains(r.Warnings, w => w.Contains("rebased by -0x800A0000"));
    }
}
