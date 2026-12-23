using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
using WealthLab.Core;
using WealthLab.Data;

namespace BreezeVL;

internal sealed record VxnReversalPoint(
    DateTime Date,
    bool IsKnown,
    double RangeRank,
    bool IsSignal,
    bool IsActive,
    int ActiveAge,
    double ScoreValue)
{
    /// <summary>
    /// Просадка QQQ от максимального Close последних 100 торговых сессий,
    /// зафиксированная в день подтверждения VXN Reversal. После подтверждения
    /// значение не пересчитывается: оно является атрибутом уже состоявшегося события.
    /// </summary>
    public double SignalQqqDrawdownPercent { get; init; } = double.NaN;

    /// <summary>
    /// Коэффициент V-образной шкалы: 1,0 в сильных зонах QQQ (&lt;1% и ≥5%)
    /// либо 0,5 в промежуточной слабой зоне 1–&lt;5%.
    /// </summary>
    public double DrawdownMultiplier { get; init; }
}

internal sealed record VxnReversalSeries(
    string Source,
    string Warning,
    IReadOnlyList<VxnReversalPoint> Points)
{
    public bool HasWarning => !string.IsNullOrWhiteSpace(Warning);
}

internal sealed record VxnHistoryLoadResult(
    BarHistory? History,
    string Source,
    string Error);

internal static class VxnReversalCalculator
{
    internal const string Symbol = "^VXN";
    internal static readonly int RangeSessions = Catalog.Int("VxnReversal", "RangeSessions");
    internal static readonly double BuyBelow = Catalog.Number("VxnReversal", "BuyBelow");
    internal static readonly double ArmAtOrAbove = Catalog.Number("VxnReversal", "ArmAtOrAbove");
    internal static readonly int RedToGreenMaximum = Catalog.Int("VxnReversal", "RedToGreenMaximum");
    internal static readonly int FullWeightSessions = Catalog.Int("VxnReversal", "FullWeightSessions");
    internal static readonly int FadeSessions = Catalog.Int("VxnReversal", "FadeSessions");
    internal static int ActiveSessions => FullWeightSessions + FadeSessions;
    internal static double Rules1Weight => BreezeRuleCatalog.Current.ById("B16").StandardWeight;
    internal static double FadeRules1Weight => Rules1Weight * Catalog.Number("VxnReversal", "FadeMultiplier");
    internal static readonly int QqqDrawdownLookback = Catalog.Int("VxnReversal", "QqqDrawdownLookback");
    internal static readonly double NearHighMaximum = Catalog.Number("VxnReversal", "NearHighMaximum");
    internal static readonly double DeepCorrectionMinimum = Catalog.Number("VxnReversal", "DeepCorrectionMinimum");
    internal static readonly double WeakZoneMultiplier = Catalog.Number("VxnReversal", "WeakZoneMultiplier");

    internal static VxnHistoryLoadResult LoadHistory(
        IEnumerable<DataSet> dataSets,
        DateTime startDate,
        DateTime endDate)
    {
        DataSet[] candidates = dataSets
            .Where(dataSet => dataSet.Symbols.Any(symbol =>
                string.Equals(symbol, Symbol, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(dataSet => string.Equals(
                dataSet.PreferredDataProviderName, "WealthData", StringComparison.OrdinalIgnoreCase))
            .ThenBy(dataSet => dataSet.IsHidden)
            .ThenBy(dataSet => dataSet.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (candidates.Length == 0)
        {
            return new VxnHistoryLoadResult(
                null,
                string.Empty,
                $"Rules1: символ {Symbol} не найден ни в одном зарегистрированном DataSet. " +
                "Фактор B16 VXN принудительно равен 0.");
        }

        var failures = new List<string>();
        foreach (DataSet candidate in candidates)
        {
            try
            {
                BarHistory? loaded = WLHost.Instance.GetHistory(
                    Symbol,
                    HistoryScale.Daily,
                    startDate,
                    endDate,
                    0,
                    new DataRequestOptions { DataSet = candidate });
                BarHistory history = loaded is { Count: > 0 }
                    ? loaded
                    : throw new InvalidOperationException($"{Symbol} history could not be loaded.");
                if (history.Count >= RangeSessions)
                    return new VxnHistoryLoadResult(history, candidate.QualifiedName, string.Empty);
                failures.Add($"{candidate.QualifiedName}: только {history.Count} баров");
            }
            catch (Exception exception)
            {
                failures.Add($"{candidate.QualifiedName}: {exception.Message}");
            }
        }

        return new VxnHistoryLoadResult(
            null,
            string.Empty,
            $"Rules1: {Symbol} найден, но история не загружена. Фактор B16 VXN принудительно равен 0. " +
            string.Join("; ", failures));
    }

    internal static VxnReversalSeries Calculate(
        VxnHistoryLoadResult load,
        IReadOnlyList<DateTime> masterDates,
        PriceSeries qqqPrice)
    {
        if (load.History is null)
        {
            return new VxnReversalSeries(
                load.Source,
                load.Error,
                masterDates.Select(date => Unknown(date.Date)).ToArray());
        }

        BarHistory history = load.History;
        IReadOnlyDictionary<DateTime, double> qqqDrawdownByDate =
            BuildQqqDrawdownByDate(qqqPrice);
        var ranksByDate = new Dictionary<DateTime, double>();
        for (int index = RangeSessions - 1; index < history.Count; index++)
        {
            double low = double.PositiveInfinity;
            double high = double.NegativeInfinity;
            for (int candidate = index - RangeSessions + 1; candidate <= index; candidate++)
            {
                double close = history.Close[candidate];
                if (!double.IsFinite(close))
                {
                    low = double.NaN;
                    high = double.NaN;
                    break;
                }
                low = Math.Min(low, close);
                high = Math.Max(high, close);
            }
            double rank = double.IsFinite(low) && double.IsFinite(high) && high > low
                ? 100.0 * (history.Close[index] - low) / (high - low)
                : double.NaN;
            ranksByDate[history.DateTimes[index].Date] = rank;
        }

        var points = new List<VxnReversalPoint>(masterDates.Count);
        double previousRank = double.NaN;
        int redCrossIndex = -1;
        int activeRemaining = 0;
        int activeAge = -1;
        double activeQqqDrawdown = double.NaN;
        double activeDrawdownMultiplier = WeakZoneMultiplier;
        for (int index = 0; index < masterDates.Count; index++)
        {
            DateTime date = masterDates[index].Date;
            bool known = ranksByDate.TryGetValue(date, out double rank) && double.IsFinite(rank);

            // Once confirmed, the event is immutable. Its age follows the master
            // SPY calendar even if a later VXN observation is temporarily absent.
            if (activeRemaining > 0)
            {
                activeAge++;
                points.Add(new VxnReversalPoint(
                    date,
                    known,
                    known ? rank : double.NaN,
                    false,
                    true,
                    activeAge,
                    ScoreValueForAge(activeAge, activeDrawdownMultiplier))
                {
                    SignalQqqDrawdownPercent = activeQqqDrawdown,
                    DrawdownMultiplier = activeDrawdownMultiplier
                });
                activeRemaining--;
                redCrossIndex = -1;
                previousRank = known ? rank : double.NaN;
                continue;
            }

            if (!known)
            {
                // Before confirmation, missing VXN means that a new crossing cannot be
                // established. It does not manufacture or forward-fill a signal.
                points.Add(Unknown(date));
                previousRank = double.NaN;
                redCrossIndex = -1;
                activeAge = -1;
                continue;
            }

            bool redCross = double.IsFinite(previousRank) &&
                            previousRank >= ArmAtOrAbove && rank < ArmAtOrAbove;
            bool greenCross = double.IsFinite(previousRank) &&
                              previousRank >= BuyBelow && rank < BuyBelow;
            bool signal = false;
            if (redCrossIndex >= 0)
            {
                int elapsed = index - redCrossIndex;
                if (elapsed >= 1 && elapsed <= RedToGreenMaximum && greenCross)
                {
                    signal = true;
                    activeRemaining = ActiveSessions - 1;
                    activeAge = 0;
                    activeQqqDrawdown = qqqDrawdownByDate.TryGetValue(date, out double drawdown)
                        ? drawdown
                        : double.NaN;
                    activeDrawdownMultiplier = DrawdownMultiplierFor(activeQqqDrawdown);
                    redCrossIndex = -1;
                }
                else if (elapsed >= RedToGreenMaximum)
                {
                    redCrossIndex = -1;
                }
            }
            if (!signal && redCross)
                redCrossIndex = index;

            points.Add(new VxnReversalPoint(
                date,
                true,
                rank,
                signal,
                signal,
                signal ? 0 : -1,
                signal ? ScoreValueForAge(0, activeDrawdownMultiplier) : 0.0)
            {
                SignalQqqDrawdownPercent = signal ? activeQqqDrawdown : double.NaN,
                DrawdownMultiplier = signal ? activeDrawdownMultiplier : 0.0
            });
            previousRank = rank;
        }

        VxnReversalPoint? latest = points.LastOrDefault();
        string warning = latest is not null && !latest.IsKnown
            ? latest.IsActive
                ? $"Rules1: значение {Symbol} неизвестно на {latest.Date:yyyy-MM-dd}. " +
                  $"Подтверждённый сигнал продолжает действовать: день {latest.ActiveAge + 1} " +
                  $"из {ActiveSessions}, вклад +{latest.ScoreValue * Rules1Weight:F0} баллов."
                : $"Rules1: значение {Symbol} неизвестно на {latest.Date:yyyy-MM-dd}. " +
                  "Новый сигнал определить нельзя; вклад B16 равен 0."
            : load.Error;
        return new VxnReversalSeries(load.Source, warning, points);
    }

    internal static double ScoreValueForAge(int activeAge, double drawdownMultiplier)
    {
        double ageMultiplier = activeAge >= 0 && activeAge < FullWeightSessions
            ? 1.0
            : activeAge < ActiveSessions ? Catalog.Number("VxnReversal", "FadeMultiplier") : 0.0;
        return Math.Clamp(drawdownMultiplier, 0.0, 1.0) * ageMultiplier;
    }

    internal static double DrawdownMultiplierFor(double qqqDrawdownPercent) =>
        !double.IsFinite(qqqDrawdownPercent)
            ? WeakZoneMultiplier
            : qqqDrawdownPercent < NearHighMaximum || qqqDrawdownPercent >= DeepCorrectionMinimum
                ? 1.0
                : WeakZoneMultiplier;

    internal static string DrawdownZoneText(double qqqDrawdownPercent) =>
        !double.IsFinite(qqqDrawdownPercent)
            ? "просадка QQQ неизвестна — консервативный половинный вес"
            : qqqDrawdownPercent < NearHighMaximum
                ? "QQQ менее чем на 1% ниже 100-дневного максимума — сильная зона"
                : qqqDrawdownPercent < DeepCorrectionMinimum
                    ? "QQQ на 1–<5% ниже 100-дневного максимума — слабая зона"
                    : "QQQ не менее чем на 5% ниже 100-дневного максимума — сильная зона";

    private static IReadOnlyDictionary<DateTime, double> BuildQqqDrawdownByDate(PriceSeries qqqPrice)
    {
        PricePoint[] prices = qqqPrice.Points
            .Where(point => double.IsFinite(point.Close) && point.Close > 0.0)
            .OrderBy(point => point.Date)
            .ToArray();
        var result = new Dictionary<DateTime, double>(prices.Length);
        for (int index = 0; index < prices.Length; index++)
        {
            int first = Math.Max(0, index - QqqDrawdownLookback + 1);
            double maximumClose = double.NegativeInfinity;
            for (int candidate = first; candidate <= index; candidate++)
                maximumClose = Math.Max(maximumClose, prices[candidate].Close);
            if (double.IsFinite(maximumClose) && maximumClose > 0.0)
            {
                result[prices[index].Date.Date] = Math.Max(
                    0.0,
                    100.0 * (1.0 - prices[index].Close / maximumClose));
            }
        }
        return result;
    }

    private static VxnReversalPoint Unknown(DateTime date) =>
        new(date, false, double.NaN, false, false, -1, 0.0)
        {
            SignalQqqDrawdownPercent = double.NaN,
            DrawdownMultiplier = 0.0
        };
}
