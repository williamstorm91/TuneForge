using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Binary;
using TuneForge.Core.Import;
using TuneForge.Core.Maps;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The glossary that translates Bosch's German map texts. Whole words only, longest phrase first - a glossary that
/// replaced inside words would corrupt every German compound, which is most of them.
/// </summary>
public class GlossaryTests
{
    [Fact]
    public void WholeWordsAreReplacedButCompoundsAreNot()
    {
        var g = new Glossary().Add("Kennfeld", "Map").Add("Einspritzung", "Injection");

        Assert.Equal("Map", g.Translate("Kennfeld"));
        Assert.Equal("Map and Injection", g.Translate("Kennfeld and Einspritzung"));
        // "Kennfeldgrenze" is one word: replacing inside it would produce "Mapgrenze"
        Assert.Equal("Kennfeldgrenze", g.Translate("Kennfeldgrenze"));
        Assert.Equal("Injection quantity", g.Translate("Einspritzung quantity"));
        // a compound is only translated when it has its own entry
        Assert.Equal("Einspritzmenge", g.Translate("Einspritzmenge"));
    }

    [Fact]
    public void TheLongestPhraseWins()
    {
        var g = new Glossary().Add("Drehzahl", "Speed").Add("Leerlaufdrehzahl", "Idle speed");
        Assert.Equal("Idle speed", g.Translate("Leerlaufdrehzahl"));
        Assert.Equal("Speed", g.Translate("Drehzahl"));
    }

    [Fact]
    public void UnitsAreTranslatedIntoTheirSymbols()
    {
        var g = Glossary.BoschGerman();
        Assert.Equal("\u00B0CA", g.Translate("Grad KW"));   // Bosch writes degrees crank angle
        Assert.Equal("\u00B0C", g.Translate("Grad C"));
        Assert.Equal("rpm", g.Translate("Upm"));
        Assert.Equal("rpm", g.Translate("U/min"));
    }

    [Fact]
    public void AMapSetIsTranslatedFieldByField()
    {
        var maps = new[]
        {
            new MapDefinition
            {
                Name = "KFZWMNKH", Description = "Kennfeld Z\u00FCndwinkel Warmlauf", Folder = "Z\u00FCndung", Unit = "Grad KW",
            },
            new MapDefinition { Name = "CWESWEZ", Description = "Schalter Einspritzung", Folder = "Einspritzung", Unit = "-" },
        };
        int changed = Glossary.BoschGerman().ApplyTo(maps);

        Assert.Equal(2, changed);
        Assert.Equal("Map Ignition angle Warm-up", maps[0].Description);
        Assert.Equal("Ignition", maps[0].Folder);
        Assert.Equal("\u00B0CA", maps[0].Unit);
        // words are translated in place, so the German word order is kept - "Schalter Einspritzung" becomes
        // "Switch Injection", which is what a glossary can honestly promise
        Assert.Equal("Switch Injection", maps[1].Description);
        Assert.Equal("KFZWMNKH", maps[0].Name);        // a name with no match is untouched
    }

    [Fact]
    public void TheCsvFormIsWhatATranslatorEdits()
    {
        string csv = "# a comment\r\nEinspritzung;Injection\r\n\r\nKennfeld;Map\r\n";
        var g = Glossary.Parse(csv);
        Assert.Equal(2, g.Entries.Count);
        Assert.Equal("Map", g.Translate("Kennfeld"));

        string round = g.ToCsv();
        Assert.Contains("Einspritzung;Injection", round);
        Assert.Equal(2, Glossary.Parse(round).Entries.Count);
    }

    [Fact]
    public void ARealGermanDamosFileBecomesReadable()
    {
        string? dam = ReferenceData.File("damos", "8D0907551M-0002.dam");
        if (dam == null) return;

        var imported = DamosReader.Load(dam, new DamosReader.Options { ImageLength = 0x100000 });
        int before = imported.Maps.Count(m => m.Description.Contains("Kennfeld", StringComparison.OrdinalIgnoreCase));
        Assert.True(before > 100, $"{before} descriptions mention Kennfeld");

        int changed = Glossary.BoschGerman().ApplyTo(imported.Maps);
        Assert.True(changed > 1000, $"{changed} definitions changed");

        // whole-word matching leaves German compounds alone, which is the point of it: the count has to fall a long
        // way, not to zero, and pretending otherwise would mean replacing inside words
        int after = imported.Maps.Count(m => m.Description.Contains("Kennfeld", StringComparison.OrdinalIgnoreCase));
        Assert.True(after < before / 5, $"{before} before, {after} after");
    }

    [Fact]
    public void AGlossaryOnDiskRoundTrips()
    {
        string path = Path.Combine(Path.GetTempPath(), "tf_glossary_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            Glossary.BoschGerman().Save(path);
            var back = Glossary.Load(path);
            Assert.True(back.Entries.Count > 40, $"{back.Entries.Count} entries");
            Assert.Equal("Injection", back.Translate("Einspritzung"));
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }
}
