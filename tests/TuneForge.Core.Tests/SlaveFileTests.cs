using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using TuneForge.Core.Import;

namespace TuneForge.Core.Tests;

public class SlaveFileTests
{
    private static string Xml(string hash, long from = 0, long to = 1023) => $"""
        <slave version="2">
          <ecu><id>0x1234</id><name>Bosch EDC17C46</name><model-id>VAG 2.0 TDI</model-id></ecu>
          <data><name>tuned.bin</name><type>tuned</type><index>0</index><from>{from}</from><to>{to}</to><hash>{hash}</hash></data>
        </slave>
        """;

    private static MemoryStream Zip(params (string Name, byte[]? Data)[] entries)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, data) in entries)
            {
                var e = zip.CreateEntry(name);
                if (data != null) using (var s = e.Open()) s.Write(data);
            }
        ms.Position = 0;
        return ms;
    }

    private static byte[] Image(int n = 1024)
    {
        var b = new byte[n];
        new Random(5).NextBytes(b);
        return b;
    }

    [Fact]
    public void Reads_image_metadata_and_checks_the_declared_hash()
    {
        var img = Image();
        string hash = Convert.ToHexString(SHA256.HashData(img));
        var s = SlaveFile.Read(Zip(("tuned.bin", img), ("slave.xml", Encoding.UTF8.GetBytes(Xml(hash)))));

        Assert.Equal(img, s.Image);
        Assert.Equal("tuned.bin", s.ImageName);
        Assert.Equal("Bosch EDC17C46", s.Metadata.EcuName);       // not "tuned.bin", the other <name>
        Assert.Equal("VAG 2.0 TDI", s.Metadata.ModelId);
        Assert.Equal("tuned", s.Metadata.DataType);
        Assert.Equal(1024, s.Metadata.DeclaredBytes);               // a range starting at 0 is still a range
        Assert.Contains("0x00000000…0x000003FF", s.Metadata.Summary());
        Assert.True(s.HashMatches);

        var tampered = (byte[])img.Clone();
        tampered[10] ^= 0xFF;
        Assert.False(SlaveFile.Read(Zip(("tuned.bin", tampered), ("slave.xml", Encoding.UTF8.GetBytes(Xml(hash))))).HashMatches);
    }

    [Fact]
    public void Skips_directory_entries_and_mac_resource_forks()
    {
        var img = Image(64);
        var s = SlaveFile.Read(Zip(("job/", null), ("__MACOSX/._tuned.bin", [1, 2, 3]), ("job/tuned.bin", img), ("job/slave.xml", Encoding.UTF8.GetBytes(Xml("")))));
        Assert.Equal("tuned.bin", s.ImageName);
        Assert.Equal(img, s.Image);
        Assert.False(s.HashMatches); // no hash declared
    }

    [Fact]
    public void Refuses_an_image_that_decompresses_past_the_limit()
    {
        // 80 MB of zeros compresses to almost nothing; the limit is enforced while decompressing
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var s = zip.CreateEntry("tuned.bin", CompressionLevel.Optimal).Open())
        {
            var chunk = new byte[1 << 20];
            for (int i = 0; i < 80; i++) s.Write(chunk);
        }
        ms.Position = 0;
        var ex = Assert.Throws<InvalidDataException>(() => SlaveFile.Read(ms));
        Assert.Contains("allowed", ex.Message);
    }

    [Fact]
    public void A_zip_without_an_image_or_a_non_zip_is_refused()
    {
        Assert.Throws<InvalidDataException>(() => SlaveFile.Read(Zip(("slave.xml", Encoding.UTF8.GetBytes(Xml(""))))));
        Assert.Throws<InvalidDataException>(() => SlaveFile.Read(new MemoryStream(Encoding.ASCII.GetBytes("not a zip at all"))));
    }

    [Fact]
    public void Flags_an_encrypted_payload_and_leaves_a_plain_read_alone()
    {
        // random bytes stand in for an encrypted image: entropy ~8, so LooksEncrypted is true
        var enc = Image(4096);
        Assert.True(SlaveFile.Read(Zip(("tuned.bin", enc), ("slave.xml", Encoding.UTF8.GetBytes(Xml(""))))).LooksEncrypted);

        // a plaintext read (mostly 0xFF flash with a little structure) has low entropy and opens normally
        var plain = new byte[8192];
        Array.Fill(plain, (byte)0xFF);
        for (int i = 0; i < 400; i++) plain[i] = (byte)(i & 0x3F);
        var s = SlaveFile.Read(Zip(("original.bin", plain), ("slave.xml", Encoding.UTF8.GetBytes(Xml("")))));
        Assert.False(s.LooksEncrypted);
        Assert.True(s.Entropy < 4);
    }

    [Fact]
    public void Hex_addresses_and_missing_ranges()
    {
        var m = SlaveFile.ParseMetadata("<x><from>0x80000000</from><to>0x8001FFFF</to></x>");
        Assert.Equal((0x80000000L, 0x20000L), (m.From, m.DeclaredBytes));
        Assert.False(SlaveFile.ParseMetadata("<x></x>").HasRange);
        Assert.Equal(0, SlaveFile.ParseMetadata("<x></x>").DeclaredBytes);
    }
}
