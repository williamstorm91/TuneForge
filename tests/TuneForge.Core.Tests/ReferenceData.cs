using System;
using System.IO;

namespace TuneForge.Core.Tests;

/// <summary>
/// Finds the external reference data (real ROMs, A2Ls, DAMOS files and map packs) that the verification tests read.
/// It is deliberately not part of the repository, and it does not sit under it either, so the tests walk upwards from
/// the test binary looking for <c>testdata/external</c>; <c>TUNEFORGE_TESTDATA</c> overrides that with an explicit path.
///
/// A test that needs this data returns quietly when it is absent - but <see cref="Require"/> exists so that a test
/// which is *supposed* to have the data fails instead of passing without checking anything.
/// </summary>
internal static class ReferenceData
{
    private static readonly Lazy<string?> RootPath = new(Locate);

    /// <summary>The directory itself, or null when the data is not installed on this machine.</summary>
    public static string? Root => RootPath.Value;

    public static string? Path(params string[] parts) =>
        Root is { } root ? System.IO.Path.Combine([root, .. parts]) : null;

    /// <summary>An existing file, or null. Tests use this to decide whether to run.</summary>
    public static string? File(params string[] parts)
    {
        string? path = Path(parts);
        return path != null && System.IO.File.Exists(path) ? path : null;
    }

    /// <summary>The file, or null when the reference data is not installed at all - but a missing file inside an
    /// installed copy is a failure, because it means a file was renamed or moved.</summary>
    public static string? ExistingFile(params string[] parts)
    {
        string? path = Path(parts);
        if (path == null) return null;
        if (!System.IO.File.Exists(path))
            throw new FileNotFoundException($"The reference data is at {Root} but '{string.Join('/', parts)}' is missing.", path);
        return path;
    }

    private static string? Locate()
    {
        if (Environment.GetEnvironmentVariable("TUNEFORGE_TESTDATA") is { Length: > 0 } configured)
            return Directory.Exists(configured) ? configured : null;

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int level = 0; level < 12 && dir != null; level++, dir = dir.Parent)
        {
            string candidate = System.IO.Path.Combine(dir.FullName, "testdata", "external");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }
}
