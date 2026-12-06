using TuneForge.Core.Binary;

namespace TuneForge.Core.Checksums;

/// <summary>
/// A checksum reader for one ECU family. <see cref="ChecksumAuto"/> asks the registered readers in order, before the
/// built-in ME7 layout and the generic detector, and the first one that recognises an image answers for it.
/// Family readers ship in add-ons (see <see cref="Extensions.TuneForgeExtensions"/>).
/// </summary>
public interface IChecksumReader
{
    /// <summary>Stable id reported as <see cref="ChecksumVerdict.Engine"/>, e.g. "edc16".</summary>
    string Id { get; }

    /// <summary>The verdict for this image, or null when the reader does not recognise it. Must not change the image.</summary>
    /// <param name="original">The project's original, when the image is a modified version of it; some families can only
    /// check certain sums by difference from it.</param>
    ChecksumVerdict? Inspect(BinaryImage image, BinaryImage? original);

    /// <summary>Corrects what does not hold. Called only after <see cref="Inspect"/> recognised the image.</summary>
    void Fix(BinaryImage image, BinaryImage? original);
}

/// <summary>The family readers this process has, in the order they are asked.</summary>
public static class ChecksumReaders
{
    private static readonly List<IChecksumReader> Registered = [];
    private static readonly object Gate = new();

    public static IReadOnlyList<IChecksumReader> All
    {
        get { lock (Gate) return [.. Registered]; }
    }

    /// <summary>Adds a reader after those already registered; a second reader with the same id replaces the first.</summary>
    public static void Register(IChecksumReader reader)
    {
        lock (Gate)
        {
            int at = Registered.FindIndex(r => r.Id == reader.Id);
            if (at >= 0) Registered[at] = reader;
            else Registered.Add(reader);
        }
    }
}
