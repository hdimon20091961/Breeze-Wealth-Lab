using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
using System.IO;
using M = BreezeHoldPosition.Strategies.BreezeEventModelNew;

namespace BreezeVL;

internal enum ResearchCalculationFailure
{
    None,
    SnapshotNotReady,
    Unexpected
}

/// <summary>
/// Adapter between the autonomous 77-event research model and the Breeze UI.
/// The calculation itself is compiled from the same source as the standalone
/// Wealth-Lab strategy, so the DLL cannot silently drift to a different rule.
/// </summary>
internal static class ResearchHoldConfidenceCalculator
{
    private static readonly string DataDirectory = @"D:\fear_greed_close\Breeze";
    private static readonly string CurvePath = @"D:\fear_greed_close\vix_term_structure.csv";
    private static readonly double BiasPct = Catalog.Scoring("Rules1").GetProperty("bias").GetDouble();

    public static bool TryCalculate(int profile, NasdaqRepairSeries? repairSeries,
        VxnReversalSeries? vxnSeries,
        out HoldConfidenceSeries series, out string error,
        out ResearchCalculationFailure failure,
        IReadOnlyDictionary<DateTime, int>? stockDrawdownStages = null)
    {
        try
        {
            IReadOnlyList<M.Row> rows = M.LoadCached(DataDirectory, CurvePath);
            double[] weights = BreezeRuleCatalog.Current.BreezeWeights(profile);
            string profileName = M.PresetName(profile);
            IReadOnlyDictionary<DateTime, NasdaqRepairPoint> repairByDate = repairSeries?.Points
                .ToDictionary(point => point.Date.Date)
                ?? new Dictionary<DateTime, NasdaqRepairPoint>();
            IReadOnlyDictionary<DateTime, VxnReversalPoint> vxnByDate = vxnSeries?.Points
                .ToDictionary(point => point.Date.Date)
                ?? new Dictionary<DateTime, VxnReversalPoint>();
            var points = new List<HoldConfidencePoint>(rows.Count);
            var thresholds = Catalog.Scoring("Rules1").GetProperty("profiles").GetProperty(profileName.ToLowerInvariant());
            double entry = thresholds.GetProperty("entry").GetDouble(), exit = thresholds.GetProperty("exit").GetDouble();
            bool holding = false;
            for (int i = 0; i < rows.Count; i++)
            {
                M.Row row = rows[i];
                if (!row.Ready)
                    continue;
                repairByDate.TryGetValue(row.Date.Date, out NasdaqRepairPoint? repairPoint);
                M.ApplyNasdaqRepair(row, repairPoint?.ActiveStage != NasdaqRepairStage.None,
                    repairPoint?.BarsSinceSignal ?? -1);
                vxnByDate.TryGetValue(row.Date.Date, out VxnReversalPoint? vxnPoint);
                M.ApplyVxnReversal(row, vxnPoint?.ScoreValue ?? 0.0);
                double baseScore = M.ScoreRow(row, weights, BiasPct);
                int lots = stockDrawdownStages is not null &&
                    stockDrawdownStages.TryGetValue(row.Date.Date, out int stage) ? stage : -1;
                double value = Math.Clamp(baseScore + Sp500StockDrawdowns.DefaultPoints(lots, profile), 0.0, 100.0);
                holding = holding ? value >= exit : value >= entry;
                double drawdownPoints = value - baseScore;
                var contributions = M.Features
                    .Select((feature, index) => new Contribution(
                        feature.Id, feature.Name, weights[index] * row.Get(feature.Id)))
                    .Where(item => Math.Abs(item.Value) > 0.0000001)
                    .ToList();
                if (drawdownPoints != 0)
                    contributions.Add(new Contribution(Sp500StockDrawdowns.Name,
                        Sp500StockDrawdowns.Name, drawdownPoints));
                string support = DescribeContribution(contributions
                    .Where(item => item.Value > 0)
                    .OrderByDescending(item => item.Value)
                    .FirstOrDefault(), true);
                string risk = DescribeContribution(contributions
                    .Where(item => item.Value < 0)
                    .OrderBy(item => item.Value)
                    .FirstOrDefault(), false);
                string active = string.Join("; ", contributions
                    .OrderByDescending(item => Math.Abs(item.Value))
                    .Take(6)
                    .Select(item => HumanLanguage.Contribution(item.Id, item.Value)));
                string topContributions = string.Join(Environment.NewLine, contributions
                    .OrderByDescending(item => Math.Abs(item.Value))
                    .Take(10)
                    .Select(item => "• " + HumanLanguage.Contribution(item.Id, item.Value) + "."));
                if (string.IsNullOrWhiteSpace(topContributions))
                    topContributions = "• Ненулевых вкладов в оценку модели нет.";

                points.Add(new HoldConfidencePoint(
                    row.Date,
                    value,
                    GroupState(row, weights, "T", "E"),
                    GroupState(row, weights, "B"),
                    GroupState(row, weights, "R", "C"),
                    GroupState(row, weights, "P"),
                    GroupState(row, weights, "V"),
                    GroupState(row, weights, "Z"),
                    NegativeState(row, weights, "I"),
                    NegativeState(row, weights, "T", "E", "P", "V", "C"),
                    $"{HumanLanguage.Profile(profileName)} модель: оценка {value:F1} балла из 100; " +
                    $"положительный фактор — {support}; отрицательный фактор — {risk}." +
                    DescribeNasdaqRepair(repairPoint) + DescribeVxn(vxnPoint) +
                    (lots > 0 ? $" {Sp500StockDrawdowns.Name}: +{drawdownPoints:F1} балла." : ""),
                    profileName,
                    support,
                    risk,
                    active,
                    topContributions,
                    ScoreBeforeStockDrawdowns: baseScore,
                    StockDrawdownLots: lots,
                    EntryThreshold: entry, ExitThreshold: exit, TargetPosition: holding ? ModelPositionSizing.FullContracts : 0));
            }
            if (points.Count == 0)
                throw new InvalidOperationException("The research model produced no usable dates after its 252-bar warm-up.");
            series = new HoldConfidenceSeries(points);
            error = string.Empty;
            failure = ResearchCalculationFailure.None;
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException ||
                                   ex is InvalidOperationException &&
                                   ex.Message.Contains("no usable dates", StringComparison.OrdinalIgnoreCase))
        {
            series = new HoldConfidenceSeries([]);
            error = ex.Message;
            failure = ResearchCalculationFailure.SnapshotNotReady;
            return false;
        }
        catch (Exception ex)
        {
            series = new HoldConfidenceSeries([]);
            error = ex.Message;
            failure = ResearchCalculationFailure.Unexpected;
            return false;
        }
    }

    private sealed record Contribution(string Id, string Name, double Value);

    private static string DescribeNasdaqRepair(NasdaqRepairPoint? point)
    {
        if (point?.ActiveStage == NasdaqRepairStage.None || point?.SignalDate is null)
            return string.Empty;
        int day = point.BarsSinceSignal + 1;
        string contribution = day switch
        {
            <= 48 => "Вклад Rules1 пока отложен и равен 0 до дня 49",
            <= 64 => "активно окно D49–64: +7,5 балла Rules1",
            _ => "активно окно D65–96: +5,0 балла Rules1"
        };
        return $" Nasdaq Repair начался {point.SignalDate:yyyy-MM-dd}; день {day} из 96. {contribution}.";
    }

    private static string DescribeVxn(VxnReversalPoint? point)
    {
        if (point is null)
            return " VXN неизвестен: новый сигнал определить нельзя, вклад B16 в Rules1 равен 0.";
        if (!point.IsActive)
            return point.IsKnown
                ? string.Empty
                : " VXN неизвестен: новый сигнал определить нельзя, вклад B16 в Rules1 равен 0.";
        string missing = point.IsKnown
            ? string.Empty
            : " Текущее значение VXN не поступило, но подтверждённое событие не отменяется.";
        return $" Активно окно разворота VXN: день {point.ActiveAge + 1} из " +
               $"{VxnReversalCalculator.ActiveSessions}, вклад " +
               $"+{point.ScoreValue * VxnReversalCalculator.Rules1Weight:F0} баллов Rules1; " +
               $"{VxnReversalCalculator.DrawdownZoneText(point.SignalQqqDrawdownPercent)}.{missing}";
    }

    private static string DescribeContribution(Contribution? item, bool support)
    {
        if (item is null)
            return support ? "заметной поддержки нет" : "заметного давления нет";
        return HumanLanguage.Contribution(item.Id, item.Value);
    }

    private static double GroupState(M.Row row, double[] weights, params string[] prefixes)
    {
        double contribution = 0, scale = 0;
        for (int i = 0; i < M.Features.Length; i++)
        {
            if (!prefixes.Any(prefix => M.Features[i].Id.StartsWith(prefix, StringComparison.Ordinal)))
                continue;
            contribution += weights[i] * row.Get(M.Features[i].Id);
            scale += Math.Abs(weights[i]);
        }
        return scale == 0 ? 0.5 : Math.Clamp(0.5 + contribution / (2 * scale), 0, 1);
    }

    private static double NegativeState(M.Row row, double[] weights, params string[] prefixes)
    {
        double negative = 0, scale = 0;
        for (int i = 0; i < M.Features.Length; i++)
        {
            if (!prefixes.Any(prefix => M.Features[i].Id.StartsWith(prefix, StringComparison.Ordinal)))
                continue;
            double contribution = weights[i] * row.Get(M.Features[i].Id);
            if (contribution < 0) negative -= contribution;
            scale += Math.Abs(weights[i]);
        }
        return scale == 0 ? 0 : Math.Clamp(negative / scale, 0, 1);
    }
}
