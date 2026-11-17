using System;
using System.IO;
using System.Linq;
using TuneForge.Core.Projects;
using Xunit;

namespace TuneForge.Core.Tests;

/// <summary>
/// The customer book: a small JSON file next to the settings. A project carries only the customer's name, so a project
/// stays readable when the book is missing - the book adds detail, it does not own the link.
/// </summary>
public class CustomerStoreTests
{
    private static CustomerStore Store() => new()
    {
        Customers =
        [
            new CustomerRecord { Name = "Muster GmbH", Contact = "Herr Muster", Email = "m@example.com", Vehicle = "Audi A3 1.8T" },
            new CustomerRecord { Name = "Beispiel KG", Contact = "Frau Beispiel", Notes = "stage 2, dyno printout attached" },
        ],
    };

    [Fact]
    public void ItRoundTripsThroughJson()
    {
        var store = Store();
        var again = CustomerStore.Parse(store.ToJson());
        Assert.Equal(2, again.Customers.Count);
        Assert.Equal("m@example.com", again.Customers[0].Email);
        Assert.Contains("dyno", again.Customers[1].Notes);
    }

    [Fact]
    public void UpsertReplacesByIdAndNeverDuplicates()
    {
        var store = Store();
        var first = store.Customers[0];
        var edited = first.Clone();
        edited.Email = "new@example.com";

        store.Upsert(edited);
        Assert.Equal(2, store.Customers.Count);
        Assert.Equal("new@example.com", store.ByName("Muster GmbH")!.Email);

        store.Upsert(new CustomerRecord { Name = "Neu AG" });
        Assert.Equal(3, store.Customers.Count);
    }

    [Fact]
    public void SearchLooksInEveryField()
    {
        var store = Store();
        Assert.Single(store.Find("m@example"));
        Assert.Single(store.Find("dyno"));
        Assert.Single(store.Find("Audi"));
        Assert.Equal(2, store.Find("").Count);
        Assert.Empty(store.Find("nothing here"));
    }

    [Fact]
    public void RemovingByIdWorks()
    {
        var store = Store();
        Assert.True(store.Remove(store.Customers[0].Id));
        Assert.Single(store.Customers);
        Assert.False(store.Remove(Guid.NewGuid()));
    }

    [Fact]
    public void AMissingFileIsAnEmptyBookNotAnError()
    {
        string path = Path.Combine(Path.GetTempPath(), "tf_customers_missing_" + Guid.NewGuid().ToString("N") + ".json");
        Assert.Empty(CustomerStore.LoadOrEmpty(path).Customers);
    }

    [Fact]
    public void ItSavesAndLoadsAndRefusesAnotherKindsFile()
    {
        string path = Path.Combine(Path.GetTempPath(), "tf_customers_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Store().Save(path);
            Assert.Equal(2, CustomerStore.LoadOrEmpty(path).Customers.Count);
            Assert.Throws<FormatException>(() => CustomerStore.Parse("{\"format\":\"tuneforge-mapdb\"}"));
            Assert.Throws<FormatException>(() => CustomerStore.Parse("{ nope"));
        }
        finally { try { File.Delete(path); } catch (IOException) { } }
    }

    [Fact]
    public void AProjectsCustomerNameMatchesARecordByName()
    {
        var store = Store();
        var info = new ProjectInfo { Customer = "beispiel kg" };      // case does not matter
        var record = store.ByName(info.Customer);
        Assert.NotNull(record);
        Assert.Equal("Frau Beispiel", record!.Contact);
    }
}
