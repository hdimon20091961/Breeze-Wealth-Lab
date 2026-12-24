namespace BreezeVL;

internal enum TradingActiveMode
{
    ProportionalEnsembles = 0,
    IndependentDeciles = 1,
    QuantumEnsembles = 2
}

internal readonly record struct TradingActivePosition(double Value, double Percentage);

internal sealed record TradingChandelierStopGroup(
    string PackageKey,
    IReadOnlyList<double> Stops);

internal readonly record struct TradingChandelierExecution(
    double StopLevel,
    double ExecutionPrice);

internal sealed record TradingChandelierExecutionGroup(
    string PackageKey,
    IReadOnlyList<TradingChandelierExecution> Executions);

internal sealed record TradingEnsemblePoint(
    DateTime Date,
    double EnsemblePercent,
    IReadOnlyList<double> Deciles);

internal sealed record TradingForecastPoint(
    DateTime Date,
    IReadOnlyList<double> ScenarioPercentages,
    bool IsNextBar,
    IReadOnlyList<IReadOnlyList<double>>? ScenarioDeciles = null);

internal sealed record TradingModelComposition(
    int Architecture,
    int IndicatorCount,
    int Count);

internal sealed record TradingEnsembleSeries(
    string PackageName,
    IReadOnlyList<TradingEnsemblePoint> Points,
    IReadOnlyList<TradingForecastPoint> Forecasts,
    int ModelCount = 0,
    string Warning = "",
    IReadOnlyDictionary<int, int>? ArchitectureCounts = null,
    DateTime? ValidFromDate = null,
    double Last125BenchmarkPercent = double.NaN,
    IReadOnlyDictionary<int, double>? BenchmarkPercentByLookback = null,
    IReadOnlyList<TradingModelComposition>? ModelComposition = null,
    DateTime? NextSessionDate = null);

internal sealed record TradingPackageStatus(
    string PackageName,
    bool Available,
    string Message,
    int ModelCount = 0,
    DateTime? LastDate = null);

internal enum TradingModelEngine
{
    TorchSharp,
    GpuJbin,
    JordanJbin,
    Encog
}

internal sealed record TradingPackageDefinition(
    string Key,
    string DisplayName,
    string RelativeDirectory,
    int CalculationMethod,
    TradingModelEngine Engine);

internal sealed record TradingEnsembleCalculationResult(
    IReadOnlyDictionary<string, TradingEnsembleSeries> Series,
    IReadOnlyList<TradingPackageStatus> Statuses)
{
    public bool AnyAvailable => Statuses.Any(status => status.Available);
    public string Summary => string.Join("; ", Statuses.Select(status =>
        status.Available
            ? $"{status.PackageName}: готов ({status.ModelCount} моделей, до {status.LastDate:yyyy-MM-dd})" +
              (string.IsNullOrWhiteSpace(status.Message) ? "" : $", {status.Message}")
            : $"{status.PackageName}: недоступен ({status.Message})"));
}

internal static class TradingPackageCollector
{
    internal static TradingEnsembleCalculationResult Calculate(
        IReadOnlyList<TradingPackageDefinition> packages,
        Func<TradingPackageDefinition, TradingEnsembleSeries> calculate,
        Action<string>? unavailable,
        CancellationToken cancellationToken)
    {
        var series = new Dictionary<string, TradingEnsembleSeries>(StringComparer.OrdinalIgnoreCase);
        var statuses = new List<TradingPackageStatus>(packages.Count);
        foreach (TradingPackageDefinition package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                TradingEnsembleSeries item = calculate(package);
                series[package.Key] = item;
                statuses.Add(new(package.Key, true, item.Warning, item.ModelCount, item.Points.LastOrDefault()?.Date));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                statuses.Add(new(package.Key, false, ex.Message));
                unavailable?.Invoke($"{package.DisplayName} недоступен: {ex.Message}");
            }
        }
        return new(series, statuses);
    }
}
