// Wealth-Lab 8 research strategy: Rules 1 Standard + short-lived VXN factor.
// Open this complete file in the WL8 C# editor. Requires the installed Breeze.dll.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WealthLab.Backtest;
using WealthLab.Core;
using BreezeHoldPosition.Strategies;

namespace BreezeRules1Vxn.Research;

public sealed class Rules1VxnResearchStrategy : UserStrategyBase
{
    public const string DefaultDataDirectory = @"D:\fear_greed_close\Breeze";
    public const string CurvePath = @"D:\fear_greed_close\vix_term_structure.csv";

    private const string VxnSymbol = "^VXN";
    private const int VxnRange = 8;
    private const double BuyBelow = 25.0;
    private const double ArmAtOrAbove = 98.0;
    private const int RedToGreenMaximum = 3;

    private const double BiasPct = 50.0;
    private const int StandardProfile = 1;
    private const int FixedLevelEngine = 1;
    private const int LevelPercent = 50;
    private const int FullContracts = 10;
    private const double WeightScale = 25.0;

    private IReadOnlyList<BreezeEventModelNew.Row> _model = null!;
    private int[] _sourceIndexByBar = Array.Empty<int>();
    private double[] _standardWeights = Array.Empty<double>();
    private double[] _vxnRanks = Array.Empty<double>();
    private bool[] _vxnSignals = Array.Empty<bool>();
    private bool[] _vxnActive = Array.Empty<bool>();
    private double _vxnFactorPoints;
    private int _activeSessions;

    private TimeSeries _baseScore = null!;
    private TimeSeries _factorContribution = null!;
    private TimeSeries _combinedScore = null!;
    private TimeSeries _targetContracts = null!;
    private TimeSeries _actualContracts = null!;
    private bool _loggedExecutionStart;

    public override string StrategyName => "Breeze Rules 1 + VXN — Factor Weight Research";

    public override string Description =>
        "Rules 1 Standard with a bullish VXN factor. The fixed VXN setup is 8-session range rank, " +
        "98% red level, 25% green level and a maximum three-session red-to-green transition. " +
        "Only the factor weight and its active lifetime are optimized. Orders execute at the next Open.";

    public Rules1VxnResearchStrategy()
    {
        StartIndex = 0;

        // A normalized weight of 0.20 is five Rules 1 score points.
        AddParameter("VXN factor weight", ParameterType.Double, 0.20, 0.00, 1.50, 0.02);
        AddParameter("VXN active sessions", ParameterType.Int32, 9, 5, 12, 1);
    }

    public override void Initialize(BarHistory bars)
    {
        _loggedExecutionStart = false;
        ValidatePrimaryBars(bars);

        _vxnFactorPoints = Parameters[0].AsDouble * WeightScale;
        _activeSessions = Parameters[1].AsInt;
        _model = BreezeEventModelNew.LoadCached(DefaultDataDirectory, CurvePath);
        _standardWeights = BreezeEventModelNew.PresetWeights(StandardProfile);
        if (_standardWeights.Length != BreezeEventModelNew.Features.Length || Parameters.Count != 2)
            throw new InvalidDataException("Invalid Rules 1/VXN parameter catalog.");

        BuildSourceIndex(bars);
        BuildVxnFactor(bars, out string vxnSource);
        BuildScoresAndPlots(bars);

        var assembly = typeof(BreezeEventModelNew).Assembly;
        WriteToDebugLog(
            $"Rules 1 + VXN initialized: engine={assembly.GetName().Name} {assembly.GetName().Version}; " +
            $"VXN fixed setup={VxnRange}/{BuyBelow:F0}/{ArmAtOrAbove:F0}/<={RedToGreenMaximum}; " +
            $"factor weight={Parameters[0].AsDouble:F2} ({_vxnFactorPoints:F1} score points); " +
            $"active={_activeSessions} sessions; source={vxnSource}; score Level={LevelPercent}; " +
            $"target=0/{FullContracts}; next-Open orders.");
    }

    public override void Execute(BarHistory bars, int idx)
    {
        if (!_loggedExecutionStart)
        {
            WriteToDebugLog(
                $"Rules 1 + VXN execution begins {bars.DateTimes[idx]:yyyy-MM-dd}; " +
                $"last loaded bar {bars.DateTimes[bars.Count - 1]:yyyy-MM-dd}.");
            _loggedExecutionStart = true;
        }

        _actualContracts[idx] = OpenQuantity;
        int sourceIndex = _sourceIndexByBar[idx];
        if (sourceIndex < 0 || !_model[sourceIndex].Ready)
            return;

        double baseScore = BreezeEventModelNew.ScoreRow(
            _model[sourceIndex], _standardWeights, BiasPct);
        double contribution = _vxnActive[idx] ? _vxnFactorPoints : 0.0;
        double percent = Math.Clamp(baseScore + contribution, 0.0, 100.0);
        int target = BreezeEventModelNew.TradingContracts(
            percent, FixedLevelEngine, LevelPercent, FullContracts);

        _baseScore[idx] = baseScore;
        _factorContribution[idx] = contribution;
        _combinedScore[idx] = percent;
        _targetContracts[idx] = target;

        double actual = OpenQuantity;
        if (actual < 0 || Math.Abs(actual - Math.Round(actual)) > 0.000001)
            throw new InvalidOperationException("Rules 1 + VXN requires integer long quantities.");
        int current = (int)Math.Round(actual);
        while (current < target)
        {
            var order = PlaceTrade(bars, TransactionType.Buy, OrderType.Market, 0,
                $"Rules1+VXN {percent:F1}% (base {baseScore:F1}, VXN {contribution:+0.0;-0.0;0.0}) -> {target}/{FullContracts}");
            order.Quantity = 1;
            current++;
        }
        foreach (var position in OpenPositions.ToArray())
        {
            if (current <= target)
                break;
            if (Math.Abs(position.Quantity - 1) > 0.000001)
                throw new InvalidOperationException(
                    "Expected separate one-contract positions; run this strategy by itself.");
            ClosePosition(position, OrderType.Market, 0,
                $"Rules1+VXN {percent:F1}% (base {baseScore:F1}, VXN {contribution:+0.0;-0.0;0.0}) -> {target}/{FullContracts}");
            current--;
        }
    }

    private void ValidatePrimaryBars(BarHistory bars)
    {
        if (!string.Equals(bars.Symbol, "SPY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Rules 1 + VXN research supports SPY Daily only.");
        for (int i = 1; i < bars.Count; i++)
        {
            if (bars.DateTimes[i].Date <= bars.DateTimes[i - 1].Date)
                throw new InvalidOperationException("Daily bars with unique increasing dates are required.");
        }
    }

    private void BuildSourceIndex(BarHistory bars)
    {
        var byDate = _model.Select((row, i) => (row.Date, i))
            .ToDictionary(item => item.Date, item => item.i);
        _sourceIndexByBar = Enumerable.Repeat(-1, bars.Count).ToArray();
        int previousSourceIndex = -1;
        for (int i = 0; i < bars.Count; i++)
        {
            if (!byDate.TryGetValue(bars.DateTimes[i].Date, out int sourceIndex))
                continue;
            if (previousSourceIndex >= 0 && sourceIndex != previousSourceIndex + 1)
                throw new InvalidOperationException(
                    "The SPY chart skips source trading dates; use unfiltered Daily data.");
            previousSourceIndex = sourceIndex;
            BreezeEventModelNew.Row row = _model[sourceIndex];
            if (Math.Abs(bars.Close[i] / row.Close - 1.0) > 0.001)
                throw new InvalidOperationException(
                    $"SPY price differs from the Breeze source on {row.Date:yyyy-MM-dd}. Use the same adjustment/export.");
            _sourceIndexByBar[i] = sourceIndex;
        }
    }

    private void BuildVxnFactor(BarHistory bars, out string source)
    {
        BarHistory vxn = LoadVxnHistory(bars, VxnRange, out source);
        var ranksByDate = new Dictionary<DateTime, double>();
        for (int index = VxnRange - 1; index < vxn.Count; index++)
        {
            double low = double.PositiveInfinity;
            double high = double.NegativeInfinity;
            for (int candidate = index - VxnRange + 1; candidate <= index; candidate++)
            {
                low = Math.Min(low, vxn.Close[candidate]);
                high = Math.Max(high, vxn.Close[candidate]);
            }
            ranksByDate[vxn.DateTimes[index].Date] = high > low
                ? 100.0 * (vxn.Close[index] - low) / (high - low)
                : double.NaN;
        }

        _vxnRanks = Enumerable.Repeat(double.NaN, bars.Count).ToArray();
        for (int i = 0; i < bars.Count; i++)
            if (ranksByDate.TryGetValue(bars.DateTimes[i].Date, out double rank))
                _vxnRanks[i] = rank;

        _vxnSignals = new bool[bars.Count];
        _vxnActive = new bool[bars.Count];
        int redCrossBar = -1;
        int activeRemaining = 0;
        for (int i = 1; i < bars.Count; i++)
        {
            // While the factor is active, new arming/crossing events are ignored, matching
            // the standalone system's rule that it does not search for a new entry in a position.
            if (activeRemaining > 0)
            {
                _vxnActive[i] = true;
                activeRemaining--;
                redCrossBar = -1;
                continue;
            }

            bool redCross = CrossedDown(i, ArmAtOrAbove);
            bool greenCross = CrossedDown(i, BuyBelow);
            if (redCrossBar >= 0)
            {
                int elapsed = i - redCrossBar;
                if (elapsed >= 1 && elapsed <= RedToGreenMaximum && greenCross)
                {
                    _vxnSignals[i] = true;
                    _vxnActive[i] = true;
                    activeRemaining = _activeSessions - 1;
                    redCrossBar = -1;
                    continue;
                }
                if (elapsed >= RedToGreenMaximum)
                    redCrossBar = -1;
            }
            if (redCross)
                redCrossBar = i;
        }
    }

    private bool CrossedDown(int index, double level)
    {
        return double.IsFinite(_vxnRanks[index - 1]) &&
               double.IsFinite(_vxnRanks[index]) &&
               _vxnRanks[index - 1] >= level &&
               _vxnRanks[index] < level;
    }

    private void BuildScoresAndPlots(BarHistory bars)
    {
        _baseScore = new TimeSeries(bars.DateTimes, double.NaN);
        _factorContribution = new TimeSeries(bars.DateTimes, double.NaN);
        _combinedScore = new TimeSeries(bars.DateTimes, double.NaN);
        _targetContracts = new TimeSeries(bars.DateTimes, double.NaN);
        _actualContracts = new TimeSeries(bars.DateTimes, double.NaN);
        var rankSeries = new TimeSeries(bars.DateTimes, double.NaN);
        var signalSeries = new TimeSeries(bars.DateTimes, double.NaN);

        int valid = 0;
        for (int i = 0; i < bars.Count; i++)
        {
            rankSeries[i] = _vxnRanks[i];
            if (_vxnSignals[i])
                signalSeries[i] = 50.0;

            int sourceIndex = _sourceIndexByBar[i];
            if (sourceIndex < 0 || !_model[sourceIndex].Ready)
                continue;
            double baseScore = BreezeEventModelNew.ScoreRow(
                _model[sourceIndex], _standardWeights, BiasPct);
            double contribution = _vxnActive[i] ? _vxnFactorPoints : 0.0;
            _baseScore[i] = baseScore;
            _factorContribution[i] = contribution;
            _combinedScore[i] = Math.Clamp(baseScore + contribution, 0.0, 100.0);
            _targetContracts[i] = BreezeEventModelNew.TradingContracts(
                _combinedScore[i], FixedLevelEngine, LevelPercent, FullContracts);
            valid++;
        }
        if (valid == 0)
            throw new InvalidOperationException(
                "No usable Rules 1 dates; check SPY, Breeze source files and the warm-up range.");

        const string rankPane = "VXN Range Rank";
        PlotTimeSeries(rankSeries, $"{VxnSymbol} range rank ({VxnRange})", rankPane,
            WLColor.Blue, PlotStyle.Line);
        PlotTimeSeries(signalSeries, "VXN factor start", rankPane,
            WLColor.Purple, PlotStyle.Histogram);
        DrawHorzLine(ArmAtOrAbove, WLColor.Red, 1, LineStyle.Dotted, rankPane, false);
        DrawHorzLine(BuyBelow, WLColor.Green, 2, LineStyle.Dashed, rankPane, false);
        SetPaneMinMax(rankPane, 0.0, 100.0);
        SetPaneDrawingOptions(rankPane, 80);

        const string scorePane = "Rules 1 + VXN score";
        PlotTimeSeries(_baseScore, "Rules 1 base", scorePane, WLColor.Orange, PlotStyle.Line);
        PlotTimeSeries(_combinedScore, "Rules 1 + VXN", scorePane, WLColor.Blue, PlotStyle.Line);
        DrawHorzLine(LevelPercent, WLColor.DarkOrange, 1, LineStyle.Dashed, scorePane, false);
        SetPaneMinMax(scorePane, 0.0, 100.0);

        const string contributionPane = "VXN contribution";
        PlotTimeSeries(_factorContribution, "VXN score points", contributionPane,
            WLColor.DarkGreen, PlotStyle.Histogram);
        DrawHorzLine(0.0, WLColor.Gray, 1, LineStyle.Solid, contributionPane, false);

        const string positionPane = "Rules 1 + VXN contracts";
        PlotTimeSeries(_targetContracts, "Target contracts", positionPane,
            WLColor.Orange, PlotStyle.Line);
        PlotTimeSeries(_actualContracts, "Actual contracts", positionPane,
            WLColor.Blue, PlotStyle.Line);
        SetPaneMinMax(positionPane, 0.0, FullContracts);
    }

    private BarHistory LoadVxnHistory(BarHistory bars, int minimumBars, out string source)
    {
        var attempts = new List<string>();
        BarHistory? current = TryGetVxn(bars, null, "current DataSet", attempts);
        if (current is not null && current.Count >= minimumBars)
        {
            source = $"current DataSet ({ExecutionDataSetName})";
            return current;
        }

        List<DataSet> candidates = WLHost.Instance.DataSets
            .Where(dataSet => dataSet.Symbols.Any(symbol =>
                string.Equals(symbol, VxnSymbol, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(dataSet => string.Equals(
                dataSet.PreferredDataProviderName, "WealthData", StringComparison.OrdinalIgnoreCase))
            .ThenBy(dataSet => dataSet.IsHidden)
            .ThenBy(dataSet => dataSet.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (DataSet dataSet in candidates)
        {
            string[] identifiers = [dataSet.Name, dataSet.QualifiedName];
            foreach (string identifier in identifiers
                         .Where(value => !string.IsNullOrWhiteSpace(value))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                BarHistory? history = TryGetVxn(
                    bars, identifier, $"{dataSet.QualifiedName} via '{identifier}'", attempts);
                if (history is null || history.Count < minimumBars)
                    continue;
                source = dataSet.QualifiedName;
                return history;
            }
        }

        string candidateText = candidates.Count == 0
            ? $"No Wealth-Lab DataSet declares symbol {VxnSymbol}."
            : "Matching DataSets: " + string.Join(", ", candidates.Select(item => item.QualifiedName)) + ".";
        throw new InvalidOperationException(
            $"Unable to load at least {minimumBars} synchronized daily bars for {VxnSymbol}. " +
            candidateText + " Attempts: " + string.Join("; ", attempts));
    }

    private BarHistory? TryGetVxn(
        BarHistory bars,
        string? dataSetName,
        string label,
        ICollection<string> attempts)
    {
        try
        {
            BarHistory? history = dataSetName is null
                ? GetHistory(bars, VxnSymbol)
                : GetHistory(bars, VxnSymbol, dataSetName);
            attempts.Add($"{label}: {(history is null ? "not found" : $"{history.Count} bars")}");
            return history;
        }
        catch (Exception exception)
        {
            attempts.Add($"{label}: {exception.Message}");
            return null;
        }
    }
}
