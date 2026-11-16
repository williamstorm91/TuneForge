using TuneForge.Core.Maps;

namespace TuneForge.Core.Import;

public sealed class ImportResult
{
    public List<MapDefinition> Maps { get; } = [];
    public List<string> Warnings { get; } = [];
}
