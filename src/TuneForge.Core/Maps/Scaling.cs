namespace TuneForge.Core.Maps;

/// <summary>Linear conversion between raw and physical values: physical = raw * Factor + Offset.</summary>
public sealed record Scaling(double Factor = 1, double Offset = 0)
{
    public static readonly Scaling Identity = new();

    public double ToPhysical(double raw) => raw * Factor + Offset;

    public double ToRaw(double physical) =>
        Factor == 0 ? throw new InvalidOperationException("Scaling factor is zero.") : (physical - Offset) / Factor;
}
