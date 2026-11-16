using TuneForge.Core.Binary;
using TuneForge.Core.Licensing;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Tests;

public class MapToolsTests
{
    private static MapAccessor Acc(out EditHistory h)
    {
        var img = new BinaryImage(TestData.Dump());
        h = new EditHistory(img);
        return new MapAccessor(img, TestData.TestMap());
    }

    [Fact]
    public void Interpolate_row_is_linear_between_ends()
    {
        var acc = Acc(out var h);
        acc.Set(0, 0, 1000);
        acc.Set(0, 4, 2000);
        MapTools.Interpolate(acc, new CellRect(0, 0, 0, 4));
        Assert.Equal([1000.0, 1250, 1500, 1750, 2000], Enumerable.Range(0, 5).Select(c => acc.Get(0, c)));
        Assert.StartsWith("Interpolate", h.UndoName);
    }

    [Fact]
    public void Interpolate_block_is_bilinear()
    {
        var acc = Acc(out _);
        acc.Set(0, 0, 0); acc.Set(0, 2, 200); acc.Set(2, 0, 400); acc.Set(2, 2, 600);
        acc.Set(1, 1, 9999);
        MapTools.Interpolate(acc, new CellRect(0, 0, 2, 2));
        Assert.Equal(300, acc.Get(1, 1));
        Assert.Equal(100, acc.Get(0, 1));
    }

    [Fact]
    public void Smooth_removes_a_spike()
    {
        var acc = Acc(out var h);
        double before = acc.Get(5, 5);
        acc.Set(5, 5, 5000);
        MapTools.Smooth(acc, [(5, 5)]);
        Assert.InRange(acc.Get(5, 5), before, before + (5000 - before) / 9 + 1);
        h.Undo();
        Assert.Equal(5000, acc.Get(5, 5));
    }

    [Fact]
    public void Copy_from_comparison_restores_cells()
    {
        var orig = new MapAccessor(new BinaryImage(TestData.Dump()), TestData.TestMap());
        var acc = Acc(out _);
        acc.Apply(new CellRect(0, 0, 1, 1).Cells(), CellOperation.Add, 50);
        MapTools.CopyFrom(acc, orig, new CellRect(0, 0, 0, 1).Cells());
        Assert.Equal(orig.Get(0, 0), acc.Get(0, 0));
        Assert.Equal(orig.Get(1, 1) + 50, acc.Get(1, 1));
    }

    [Fact]
    public void Csv_round_trip_and_size_check()
    {
        var acc = Acc(out _);
        string csv = MapTools.ToCsv(acc);
        Assert.StartsWith(";10;20;30", csv);
        var other = new MapAccessor(new BinaryImage(new byte[0x80000]), TestData.TestMap());
        Assert.Equal(256, MapTools.FromCsv(other, csv));
        Assert.Equal(acc.Get(7, 9), other.Get(7, 9));
        Assert.Throws<FormatException>(() => MapTools.FromCsv(other, ";1;2\n5;1;2\n"));
    }
}

public class LicenseTests
{
    private static readonly (string Priv, string Pub) Keys = LicenseKey.CreateKeyPair();
    private const string Machine = "ABCD-1234-EF56-7890";

    private static string Issue(LicenseInfo i) => LicenseKey.Issue(i, Keys.Priv);

    [Fact]
    public void Valid_key_round_trips()
    {
        var key = Issue(new LicenseInfo { Serial = "TF-1", Licensee = "Shop Ltd", Edition = Edition.Pro });
        Assert.Equal(LicenseStatus.Valid, LicenseKey.Verify(key, Keys.Pub, Machine, DateTimeOffset.UtcNow, out var info));
        Assert.Equal("Shop Ltd", info!.Licensee);
        Assert.True(info.Allows(Feature.Library));
    }

    [Fact]
    public void Standard_edition_has_no_pro_features()
    {
        var info = new LicenseInfo { Edition = Edition.Standard };
        Assert.False(info.Allows(Feature.Library));
        Assert.False(info.Allows(Feature.MapFinder));
        Assert.True(info.Allows(Feature.Save));
    }

    [Fact]
    public void Tampered_key_is_rejected()
    {
        var key = Issue(new LicenseInfo { Licensee = "A", Edition = Edition.Standard });
        var parts = key[LicenseKey.Prefix.Length..].Split('.');
        var forged = LicenseKey.Issue(new LicenseInfo { Licensee = "A", Edition = Edition.Pro }, LicenseKey.CreateKeyPair().PrivatePem);
        string forgedPayload = forged[LicenseKey.Prefix.Length..].Split('.')[0];
        Assert.Equal(LicenseStatus.BadSignature, LicenseKey.Verify(LicenseKey.Prefix + forgedPayload + "." + parts[1], Keys.Pub, Machine, DateTimeOffset.UtcNow, out _));
        Assert.Equal(LicenseStatus.BadSignature, LicenseKey.Verify(forged, Keys.Pub, Machine, DateTimeOffset.UtcNow, out _));
        Assert.Equal(LicenseStatus.Malformed, LicenseKey.Verify("hello", Keys.Pub, Machine, DateTimeOffset.UtcNow, out _));
    }

    [Fact]
    public void Expiry_and_machine_binding()
    {
        var exp = Issue(new LicenseInfo { Expires = DateTimeOffset.UtcNow.AddDays(-1) });
        Assert.Equal(LicenseStatus.Expired, LicenseKey.Verify(exp, Keys.Pub, Machine, DateTimeOffset.UtcNow, out _));
        var bound = Issue(new LicenseInfo { MachineId = Machine });
        Assert.Equal(LicenseStatus.Valid, LicenseKey.Verify(bound, Keys.Pub, Machine, DateTimeOffset.UtcNow, out _));
        Assert.Equal(LicenseStatus.WrongMachine, LicenseKey.Verify(bound, Keys.Pub, "0000-0000-0000-0000", DateTimeOffset.UtcNow, out _));
    }

    [Fact]
    public void Whitespace_in_pasted_key_is_ignored()
    {
        var key = Issue(new LicenseInfo { Licensee = "B" });
        string wrapped = string.Join("\r\n", key.Chunk(40).Select(c => new string(c)));
        Assert.Equal(LicenseStatus.Valid, LicenseKey.Verify(wrapped, Keys.Pub, Machine, DateTimeOffset.UtcNow, out _));
    }

    [Fact]
    public void Machine_id_is_stable_and_formatted()
    {
        string a = LicenseKey.MachineIdFrom("1b2c3d4e-0000-1111-2222-333344445555");
        Assert.Equal(a, LicenseKey.MachineIdFrom(" 1B2C3D4E-0000-1111-2222-333344445555 "));
        Assert.Matches("^[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}$", a);
    }
}
