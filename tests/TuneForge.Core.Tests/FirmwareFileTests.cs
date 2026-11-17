using System.Text;
using TuneForge.Core.Binary;

namespace TuneForge.Core.Tests;

public class FirmwareFileTests
{
    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    [Fact]
    public void Parses_intel_hex_with_extended_linear_address_and_gaps()
    {
        const string hex = """
            :020000040800F2
            :0400000001020304F2
            :04000800AABBCCDDE6
            :00000001FF
            """;
        var fw = FirmwareFile.Parse(Ascii(hex));
        Assert.Equal(FirmwareFormat.IntelHex, fw.Format);
        Assert.Equal(0x08000000u, fw.BaseAddress);
        Assert.Equal([1, 2, 3, 4, 0xFF, 0xFF, 0xFF, 0xFF, 0xAA, 0xBB, 0xCC, 0xDD], fw.Data);
        Assert.Equal(4, fw.GapBytes);
    }

    [Fact]
    public void Rejects_a_bad_checksum()
    {
        var ex = Assert.Throws<InvalidDataException>(() => FirmwareFile.Parse(Ascii(":0400000001020304F3\n:00000001FF\n")));
        Assert.Contains("checksum", ex.Message);
    }

    [Fact]
    public void Parses_s_records()
    {
        // S0 header, S1 data at 0x0038, S9 end — the classic example from the S-record spec
        const string srec = """
            S00F000068656C6C6F202020202000003C
            S11F00007C0802A6900100049421FFF07C6C1B787C8C23783C6000003863000026
            S9030000FC
            """;
        var fw = FirmwareFile.Parse(Ascii(srec));
        Assert.Equal(FirmwareFormat.SRecord, fw.Format);
        Assert.Equal(0u, fw.BaseAddress);
        Assert.Equal(28, fw.Data.Length);
        Assert.Equal(0x7C, fw.Data[0]);
        Assert.Equal(0x00, fw.Data[^1]);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0x80000000u)]
    [InlineData(0x0000FFF0u)]   // crosses a 64 KB boundary
    public void Writers_round_trip(uint baseAddress)
    {
        var data = new byte[70000];
        new Random(1).NextBytes(data);
        foreach (var fmt in new[] { FirmwareFormat.IntelHex, FirmwareFormat.SRecord })
        {
            string text = fmt == FirmwareFormat.IntelHex ? FirmwareFile.WriteIntelHex(data, baseAddress) : FirmwareFile.WriteSRecord(data, baseAddress);
            var back = FirmwareFile.Parse(Ascii(text));
            Assert.Equal(fmt, back.Format);
            Assert.Equal(baseAddress, back.BaseAddress);
            Assert.Equal(data, back.Data);
            Assert.Equal(0, back.GapBytes);
        }
    }

    [Fact]
    public void Raw_dumps_stay_raw_even_with_a_hex_extension()
    {
        var raw = new byte[256];
        raw[0] = (byte)':'; raw[1] = 0x00; raw[2] = 0xFF;
        Assert.Equal(FirmwareFormat.Raw, FirmwareFile.Detect(raw));
        Assert.Equal(raw, FirmwareFile.Parse(raw).Data);
        Assert.Equal(FirmwareFormat.IntelHex, FirmwareFile.FormatForExtension("x.HEX"));
        Assert.Equal(FirmwareFormat.SRecord, FirmwareFile.FormatForExtension("x.s19"));
    }

    [Fact]
    public void Base_address_is_kept_in_the_project()
    {
        var p = TuneForge.Core.Projects.Project.FromBinary(new byte[16], "t");
        p.BaseAddress = 0x80000000; p.SourceFormat = FirmwareFormat.IntelHex;
        using var ms = new MemoryStream();
        TuneForge.Core.Projects.ProjectFile.Save(p, ms);
        ms.Position = 0;
        var back = TuneForge.Core.Projects.ProjectFile.Load(ms);
        Assert.Equal((0x80000000u, FirmwareFormat.IntelHex), (back.BaseAddress, back.SourceFormat));
    }
}
