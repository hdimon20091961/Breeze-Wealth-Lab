// Wealth-Lab 8 benchmark strategy for Rules 1.
// The feature calculation and Standard weights are taken directly from Breeze.dll.
#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using WealthLab.Backtest;
using WealthLab.Core;
using BreezeHoldPosition.Strategies;

namespace BreezeRules1.Research;

public sealed class Rules1ResearchStrategy : UserStrategyBase
{
    public const string DefaultDataDirectory = @"D:\fear_greed_close\Breeze";
    public const string CurvePath = @"D:\fear_greed_close\vix_term_structure.csv";
    private const double BiasPct = 50.0;
    private const int StandardProfile = 1;
    private const int FixedLevelEngine = 1;
    private const int LevelPercent = 50;
    private const int FullContracts = 10;
    private const double WeightScale = 25.0;
    private static readonly HashSet<string> FixedNonzeroFeatureIds = new(StringComparer.Ordinal)
    {
        "T06", // normalized 0.40, raw 10
        "R03", // normalized 0.60, raw 15
        "B02", // normalized 0.80, raw 20
        "B03"  // normalized 0.20, raw 5
    };

    public override string StrategyName => "Breeze Rules 1 Research — DLL Standard benchmark";
    public override string Description =>
        "Rules 1 research strategy using BreezeEventModelNew from Breeze.dll. Twenty-eight nonzero Standard weights are exposed inside [-1,+1] with a common scale of 25 and ±5% ranges. T06, R03, B02 and B03 remain fixed at their Standard values; the other 43 feature weights remain fixed zeroes.";

    private IReadOnlyList<BreezeEventModelNew.Row> _model = null!;
    private int[] _sourceIndexByBar = Array.Empty<int>();
    private double[] _activeRawWeights = Array.Empty<double>();
    private TimeSeries _score = null!;
    private TimeSeries _targetContracts = null!;
    private TimeSeries _actualContracts = null!;
    private bool _loggedExecutionStart;

    public Rules1ResearchStrategy()
    {
        StartIndex = 0;
        double[] standard = BreezeEventModelNew.PresetWeights(StandardProfile);
        if (standard.Length != BreezeEventModelNew.Features.Length)
            throw new InvalidDataException("Breeze.dll returned an invalid Rules 1 Standard profile.");
        for (int i = 0; i < standard.Length; i++)
        {
            if (standard[i] == 0 || FixedNonzeroFeatureIds.Contains(BreezeEventModelNew.Features[i].Id))
                continue;
            double normalized = standard[i] / WeightScale;
            double delta = Math.Abs(normalized) * 0.05;
            AddParameter($"R1 {i + 1:00} {BreezeEventModelNew.Features[i].Id}", ParameterType.Double,
                normalized, Math.Max(-1, normalized - delta), Math.Min(1, normalized + delta), delta);
        }
    }

    public override void Initialize(BarHistory bars)
    {
        _loggedExecutionStart = false;
        if (!string.Equals(bars.Symbol, "SPY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Rules 1 benchmark supports SPY Daily only.");
        for (int i = 1; i < bars.Count; i++)
            if (bars.DateTimes[i].Date <= bars.DateTimes[i - 1].Date)
                throw new InvalidOperationException("Daily bars with unique increasing dates are required.");

        _model = BreezeEventModelNew.LoadCached(DefaultDataDirectory, CurvePath);
        double[] benchmarkRawWeights = BreezeEventModelNew.PresetWeights(StandardProfile);
        int expectedVariableCount = benchmarkRawWeights.Select((weight, i) => (weight, i))
            .Count(item => item.weight != 0
                && !FixedNonzeroFeatureIds.Contains(BreezeEventModelNew.Features[item.i].Id));
        if (benchmarkRawWeights.Length != BreezeEventModelNew.Features.Length
            || Parameters.Count != expectedVariableCount)
            throw new InvalidDataException("Breeze.dll returned an invalid Rules 1 Standard profile.");
        _activeRawWeights = new double[benchmarkRawWeights.Length];
        int parameterIndex = 0;
        for (int i = 0; i < benchmarkRawWeights.Length; i++)
        {
            string featureId = BreezeEventModelNew.Features[i].Id;
            if (benchmarkRawWeights[i] == 0 || FixedNonzeroFeatureIds.Contains(featureId))
            {
                _activeRawWeights[i] = benchmarkRawWeights[i];
                continue;
            }
            _activeRawWeights[i] = Parameters[parameterIndex++].AsDouble * WeightScale;
        }
        double maximumDefaultDifference = benchmarkRawWeights
            .Select((weight, i) => Math.Abs(weight - _activeRawWeights[i])).Max();

        var byDate = _model.Select((row, i) => (row.Date, i))
            .ToDictionary(x => x.Date, x => x.i);
        _sourceIndexByBar = Enumerable.Repeat(-1, bars.Count).ToArray();
        _score = new TimeSeries(bars.DateTimes, double.NaN);
        _targetContracts = new TimeSeries(bars.DateTimes, double.NaN);
        _actualContracts = new TimeSeries(bars.DateTimes, double.NaN);

        int valid = 0, missing = 0, previousSourceIndex = -1;
        for (int i = 0; i < bars.Count; i++)
        {
            if (byDate.TryGetValue(bars.DateTimes[i].Date, out int sourceIndex))
            {
                if (previousSourceIndex >= 0 && sourceIndex != previousSourceIndex + 1)
                    throw new InvalidOperationException(
                        "The SPY chart skips source trading dates; use unfiltered Daily data.");
                previousSourceIndex = sourceIndex;
                var row = _model[sourceIndex];
                if (Math.Abs(bars.Close[i] / row.Close - 1) > 0.001)
                    throw new InvalidOperationException(
                        $"SPY price differs from the Breeze source on {row.Date:yyyy-MM-dd}. Use the same adjustment/export.");
                _sourceIndexByBar[i] = sourceIndex;
                if (row.Ready)
                {
                    _score[i] = BreezeEventModelNew.ScoreRow(row, _activeRawWeights, BiasPct);
                    _targetContracts[i] = BreezeEventModelNew.TradingContracts(
                        _score[i], FixedLevelEngine, LevelPercent, FullContracts);
                    valid++;
                }
                else missing++;
            }
            else missing++;
        }
        if (valid == 0)
            throw new InvalidOperationException(
                "No usable Rules 1 dates; check the SPY range, Breeze source files and 252-bar warm-up.");

        const string scorePane = "Rules 1 DLL score";
        PlotTimeSeries(_score, "Rules 1 Standard %", scorePane, WLColor.Blue, PlotStyle.Line);
        DrawHorzLine(LevelPercent, WLColor.Orange, 1, LineStyle.Dashed, scorePane, false);
        SetPaneMinMax(scorePane, 0, 100);

        const string positionPane = "Rules 1 contracts";
        PlotTimeSeries(_targetContracts, "Target contracts", positionPane, WLColor.Orange, PlotStyle.Line);
        PlotTimeSeries(_actualContracts, "Actual contracts", positionPane, WLColor.Blue, PlotStyle.Line);
        SetPaneMinMax(positionPane, 0, FullContracts);

        var assembly = typeof(BreezeEventModelNew).Assembly;
        WriteToDebugLog(
            $"Rules 1 DLL benchmark: {valid} usable bars, {missing} unavailable/warm-up bars; " +
            $"engine={assembly.GetName().Name} {assembly.GetName().Version}, path={assembly.Location}; " +
            $"profile={BreezeEventModelNew.PresetName(StandardProfile)}, features={_activeRawWeights.Length}, " +
            $"variable nonzero weights={Parameters.Count}, fixed nonzero weights=" +
            $"{string.Join(",", FixedNonzeroFeatureIds.OrderBy(id => id))}, " +
            $"fixed zero weights={_activeRawWeights.Count(weight => weight == 0)}, " +
            $"Bias={BiasPct:F0}, fixed Level={LevelPercent}, target=0/{FullContracts}, orders=next Open. " +
            $"Normalized weights use common scale {WeightScale:F0}; maximum difference from DLL Standard defaults=" +
            $"{maximumDefaultDifference:G17}. DLL receives normalizedWeight*{WeightScale:F0}.");
    }

    public override void Execute(BarHistory bars, int idx)
    {
        if (!_loggedExecutionStart)
        {
            WriteToDebugLog(
                $"Rules 1 DLL benchmark execution begins {bars.DateTimes[idx]:yyyy-MM-dd}; " +
                $"last loaded bar {bars.DateTimes[bars.Count - 1]:yyyy-MM-dd}.");
            _loggedExecutionStart = true;
        }

        _actualContracts[idx] = OpenQuantity;
        int sourceIndex = _sourceIndexByBar[idx];
        if (sourceIndex < 0 || !_model[sourceIndex].Ready) return;

        // Recalculate through the DLL in Execute, exactly as BreezeHoldPositionStrategy_new.
        double percent = BreezeEventModelNew.ScoreRow(_model[sourceIndex], _activeRawWeights, BiasPct);
        int target = BreezeEventModelNew.TradingContracts(
            percent, FixedLevelEngine, LevelPercent, FullContracts);
        _score[idx] = percent;
        _targetContracts[idx] = target;

        double actual = OpenQuantity;
        if (actual < 0 || Math.Abs(actual - Math.Round(actual)) > 0.000001)
            throw new InvalidOperationException("Rules 1 benchmark requires integer long quantities.");
        int current = (int)Math.Round(actual);
        while (current < target)
        {
            var order = PlaceTrade(bars, TransactionType.Buy, OrderType.Market, 0,
                $"Rules1 Standard {percent:F1}% -> {target}/{FullContracts}");
            order.Quantity = 1;
            current++;
        }
        foreach (var position in OpenPositions.ToArray())
        {
            if (current <= target) break;
            if (Math.Abs(position.Quantity - 1) > 0.000001)
                throw new InvalidOperationException(
                    "Expected separate one-contract positions; run this strategy by itself.");
            ClosePosition(position, OrderType.Market, 0,
                $"Rules1 Standard {percent:F1}% -> {target}/{FullContracts}");
            current--;
        }
    }
}
