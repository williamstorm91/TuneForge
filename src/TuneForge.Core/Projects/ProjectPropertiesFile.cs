using System.Text.Json;
using System.Text.Json.Serialization;

namespace TuneForge.Core.Projects;

/// <summary>
/// A project's descriptive properties as a small JSON file, so they can be filled in once and reused: a workshop that
/// does twenty B48s should not retype the vehicle, the ECU numbers and the customer every time.
///
/// Deliberately *only* the description: no maps, no ROM, no checksums. A properties file is safe to email, keep in a
/// customer's folder and version, and applying it never touches the binary.
/// </summary>
public sealed class ProjectPropertiesFile
{
    public const string FormatId = "tuneforge-project-properties";
    public const int FormatVersion = 1;

    public string Format { get; set; } = FormatId;
    public int Version { get; set; } = FormatVersion;

    /// <summary>Where the properties came from, for the person reading the file later.</summary>
    public string Source { get; set; } = "";

    public DateTimeOffset Saved { get; set; } = DateTimeOffset.UtcNow;

    public string VehicleType { get; set; } = "";
    public string Make { get; set; } = "";
    public string Model { get; set; } = "";
    public string Engine { get; set; } = "";
    public string EcuManufacturer { get; set; } = "";
    public string EcuName { get; set; } = "";
    public string HardwareNumber { get; set; } = "";
    public string SoftwareNumber { get; set; } = "";
    public string Customer { get; set; } = "";
    public string Notes { get; set; } = "";

    /// <summary>Free-form extras a caller wants to carry along (a tune stage, a dyno result, an invoice number).</summary>
    public Dictionary<string, string> Extra { get; set; } = [];

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ProjectPropertiesFile From(ProjectInfo info, string source = "") => new()
    {
        Source = source,
        VehicleType = info.VehicleType,
        Make = info.Make,
        Model = info.Model,
        Engine = info.Engine,
        EcuManufacturer = info.EcuManufacturer,
        EcuName = info.EcuName,
        HardwareNumber = info.HardwareNumber,
        SoftwareNumber = info.SoftwareNumber,
        Customer = info.Customer,
        Notes = info.Notes,
    };

    /// <summary>Writes these properties into a project's info. Fields left empty here do not erase what is there.</summary>
    public void ApplyTo(ProjectInfo info)
    {
        if (VehicleType.Length > 0) info.VehicleType = VehicleType;
        if (Make.Length > 0) info.Make = Make;
        if (Model.Length > 0) info.Model = Model;
        if (Engine.Length > 0) info.Engine = Engine;
        if (EcuManufacturer.Length > 0) info.EcuManufacturer = EcuManufacturer;
        if (EcuName.Length > 0) info.EcuName = EcuName;
        if (HardwareNumber.Length > 0) info.HardwareNumber = HardwareNumber;
        if (SoftwareNumber.Length > 0) info.SoftwareNumber = SoftwareNumber;
        if (Customer.Length > 0) info.Customer = Customer;
        if (Notes.Length > 0) info.Notes = Notes;
    }

    /// <summary>Fields this file would change in an existing project, for a confirmation dialog.</summary>
    public List<string> Differences(ProjectInfo info)
    {
        var list = new List<string>();
        void Check(string name, string incoming, string current)
        {
            if (incoming.Length > 0 && incoming != current) list.Add($"{name}: \"{current}\" → \"{incoming}\"");
        }
        Check("Vehicle", VehicleType, info.VehicleType);
        Check("Make", Make, info.Make);
        Check("Model", Model, info.Model);
        Check("Engine", Engine, info.Engine);
        Check("ECU maker", EcuManufacturer, info.EcuManufacturer);
        Check("ECU", EcuName, info.EcuName);
        Check("Hardware", HardwareNumber, info.HardwareNumber);
        Check("Software", SoftwareNumber, info.SoftwareNumber);
        Check("Customer", Customer, info.Customer);
        Check("Notes", Notes, info.Notes);
        return list;
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static ProjectPropertiesFile Parse(string json)
    {
        ProjectPropertiesFile? file;
        try { file = JsonSerializer.Deserialize<ProjectPropertiesFile>(json, Json); }
        catch (JsonException ex) { throw new FormatException($"Not a properties file: {ex.Message}", ex); }
        if (file == null) throw new FormatException("Not a properties file.");
        if (!string.Equals(file.Format, FormatId, StringComparison.Ordinal))
            throw new FormatException($"Not a TuneForge properties file (format \"{file.Format}\").");
        if (file.Version > FormatVersion)
            throw new FormatException($"Properties version {file.Version} is newer than this build understands ({FormatVersion}).");
        return file;
    }

    public void Save(string path) => File.WriteAllText(path, ToJson());

    public static ProjectPropertiesFile Load(string path) => Parse(File.ReadAllText(path));
}
