using System.Reflection;

namespace TuneForge.Core.Extensions;

/// <summary>An add-on assembly's entry point: registers what it brings (checksum readers, …) when it is loaded.</summary>
public interface ITuneForgeExtension
{
    string Name { get; }

    void Register();
}

/// <summary>
/// Loads add-ons: assemblies named <c>TuneForge.Pro*.dll</c> in the application's own folder. Only that folder is
/// searched, never a user-writable one such as the settings folder, so an add-on cannot be planted by dropping a file
/// where the user can write. Without add-ons TuneForge runs with what this assembly and the app carry.
/// </summary>
public static class TuneForgeExtensions
{
    private static readonly List<Assembly> LoadedAssemblies = [];
    private static readonly List<ITuneForgeExtension> LoadedExtensions = [];
    private static readonly List<string> LoadErrors = [];
    private static bool _loaded;

    public static IReadOnlyList<ITuneForgeExtension> Loaded => LoadedExtensions;
    public static IReadOnlyList<string> Errors => LoadErrors;

    /// <summary>Loads the add-ons next to the running application, once.</summary>
    public static void LoadFromApplicationFolder() => LoadFrom(AppContext.BaseDirectory);

    public static void LoadFrom(string directory)
    {
        lock (LoadedAssemblies)
        {
            if (_loaded) return;
            _loaded = true;
            if (!Directory.Exists(directory)) return;
            foreach (string path in Directory.EnumerateFiles(directory, "TuneForge.Pro*.dll").Order(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var assembly = Assembly.LoadFrom(path);
                    LoadedAssemblies.Add(assembly);
                    foreach (var type in assembly.GetExportedTypes())
                    {
                        if (type.IsAbstract || !typeof(ITuneForgeExtension).IsAssignableFrom(type) || type.GetConstructor(Type.EmptyTypes) == null) continue;
                        var extension = (ITuneForgeExtension)Activator.CreateInstance(type)!;
                        extension.Register();
                        LoadedExtensions.Add(extension);
                    }
                }
                catch (Exception ex) when (ex is BadImageFormatException or FileLoadException or IOException or TypeLoadException
                                               or ReflectionTypeLoadException or TargetInvocationException or MissingMethodException)
                {
                    LoadErrors.Add($"{Path.GetFileName(path)}: {ex.Message}");
                }
            }
        }
    }

    /// <summary>Every public type in the loaded add-ons that implements <typeparamref name="T"/> and has a parameterless
    /// constructor, instantiated - how the app finds the add-ons' screens and commands.</summary>
    public static IEnumerable<T> Create<T>() where T : class
    {
        Assembly[] assemblies;
        lock (LoadedAssemblies) assemblies = [.. LoadedAssemblies];
        foreach (var assembly in assemblies)
            foreach (var type in assembly.GetExportedTypes())
                if (!type.IsAbstract && typeof(T).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) != null)
                    yield return (T)Activator.CreateInstance(type)!;
    }
}
