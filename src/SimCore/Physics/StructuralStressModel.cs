using Apogee.SimCore.Math;

namespace Apogee.SimCore.Physics;

public readonly record struct StructuralStressReport(
    double GLoad,
    double MaxQFraction,
    bool IsOverstressed,
    string? WarningMessage);

/// <summary>
/// Analytical structural G-load and dynamic pressure stress evaluator.
/// Replaces fragile PhysX spring-joint wobbling with deterministic, predictable structural envelopes.
/// </summary>
public static class StructuralStressModel
{
    public const double MaxSafeGLoad = 16.0;
    public const double MaxSafeDynamicPressurePa = 95_000.0;

    public static StructuralStressReport Evaluate(Vector3d nonGravitationalAccelWorld, double dynamicPressurePa)
    {
        double gLoad = nonGravitationalAccelWorld.Length / AstroConstants.StandardGravity;
        double qFrac = dynamicPressurePa / MaxSafeDynamicPressurePa;

        bool overG = gLoad > MaxSafeGLoad;
        bool overQ = qFrac > 1.25;

        string? warning = null;
        if (overG)
            warning = $"CRITICAL G-LOAD: {gLoad:F1}G (limit {MaxSafeGLoad:F0}G)";
        else if (overQ)
            warning = $"EXTREME MAX-Q: {dynamicPressurePa / 1000.0:F1} kPa";
        else if (gLoad > MaxSafeGLoad * 0.75)
            warning = $"High G-Load ({gLoad:F1}G)";

        return new StructuralStressReport(gLoad, qFrac, overG || overQ, warning);
    }
}
