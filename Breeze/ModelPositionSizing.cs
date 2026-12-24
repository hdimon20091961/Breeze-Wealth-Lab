using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;

namespace BreezeVL;

public static class ModelPositionSizing
{
    public static double FixedLevel => Catalog.Scoring("Rules1").GetProperty("profiles").GetProperty("standard").GetProperty("entry").GetDouble();
    internal static int FullContracts => Catalog.Scoring("Rules1").GetProperty("contracts").GetInt32();

    // The final Wealth-Lab research selected the fixed-level engine: below 50
    // the model is flat; at 50 or above it holds all ten contracts.
    public static int TargetContracts(double holdValue)
    {
        double clamped = Math.Clamp(holdValue, 0.0, 100.0);
        return clamped >= FixedLevel ? FullContracts : 0;
    }

    internal static int TargetContracts(HoldConfidencePoint point) =>
        point.TargetPosition >= 0 ? point.TargetPosition : TargetContracts(point.Value);
}
