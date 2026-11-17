using System.Text.Json;
using System.Text.Json.Serialization;

namespace TuneForge.Core.Projects;

/// <summary>One customer: who the file belongs to, and how to reach them when they ask about it two years later.</summary>
public sealed class CustomerRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string Contact { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Vehicle { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;

    public CustomerRecord Clone() => (CustomerRecord)MemberwiseClone();

    /// <summary>What a list shows when the name is empty.</summary>
    public string Display => Name.Length > 0 ? Name : "(unnamed)";
}

/// <summary>
/// The customer book: a plain JSON file next to the settings, not a database, because a workshop's customer list is small
/// and belongs to the person who typed it. Projects carry only a customer <b>name</b>, so a project stays readable even
/// when the book is not there.
/// </summary>
public sealed class CustomerStore
{
    public const string FormatId = "tuneforge-customers";
    public const int FormatVersion = 1;

    public string Format { get; set; } = FormatId;
    public int Version { get; set; } = FormatVersion;
    public List<CustomerRecord> Customers { get; set; } = [];

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Adds or replaces by id, so editing a record cannot leave two of them behind.</summary>
    public void Upsert(CustomerRecord record)
    {
        int index = Customers.FindIndex(c => c.Id == record.Id);
        if (index >= 0) Customers[index] = record;
        else Customers.Add(record);
    }

    public bool Remove(Guid id) => Customers.RemoveAll(c => c.Id == id) > 0;

    /// <summary>Case-insensitive search over every field; empty query lists all.</summary>
    public List<CustomerRecord> Find(string query)
    {
        if (query.Trim().Length == 0) return [.. Customers.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
        bool Hit(string s) => s.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        return [.. Customers
            .Where(c => Hit(c.Name) || Hit(c.Contact) || Hit(c.Email) || Hit(c.Phone) || Hit(c.Vehicle) || Hit(c.Notes))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public CustomerRecord? ByName(string name) =>
        Customers.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.CurrentCultureIgnoreCase));

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static CustomerStore Parse(string json)
    {
        CustomerStore? store;
        try { store = JsonSerializer.Deserialize<CustomerStore>(json, Json); }
        catch (JsonException ex) { throw new FormatException($"Not a customer book: {ex.Message}", ex); }
        if (store == null) throw new FormatException("Not a customer book.");
        if (!string.Equals(store.Format, FormatId, StringComparison.Ordinal))
            throw new FormatException($"Not a TuneForge customer book (format \"{store.Format}\").");
        if (store.Version > FormatVersion)
            throw new FormatException($"Customer book version {store.Version} is newer than this build understands ({FormatVersion}).");
        return store;
    }

    /// <summary>Loads the book, or an empty one when the file does not exist yet (first run is not an error).</summary>
    public static CustomerStore LoadOrEmpty(string path) =>
        File.Exists(path) ? Parse(File.ReadAllText(path)) : new CustomerStore();

    public void Save(string path)
    {
        string? folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        File.WriteAllText(path, ToJson());
    }
}
