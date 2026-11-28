// Wealth-Lab 8 research strategy: Rules 1 Standard + Nasdaq Repair age bands (RPA).
// Open this complete file in the WL8 C# editor. Requires the installed Breeze.dll.
#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using WealthLab.Backtest;
using WealthLab.Core;
using BreezeHoldPosition.Strategies;

namespace BreezeRules1Rpa.Research;

public sealed class Rules1RpaResearchStrategy : UserStrategyBase
{
    public const string DefaultDataDirectory = @"D:\fear_greed_close\Breeze";
    public const string CurvePath = @"D:\fear_greed_close\vix_term_structure.csv";

    private const string AdvancingSymbol = "$NASDAQ_ADVN";
    private const string DecliningSymbol = "$NASDAQ_DECLN";
    private const double IssuesLow = 25.0;
    private const double VolumeLow = 30.0;
    private const double PreliminaryLevel = 70.0;
    private const double ConfirmedLevel = 75.0;
    private const int MaximumWait = 3;
    private const int ConfirmationGap = 1;
    private const int ActiveBars = 96;

    private const double BiasPct = 50.0;
    private const int StandardProfile = 1;
    private const int FixedLevelEngine = 1;
    private const int LevelPercent = 50;
    private const int FullContracts = 10;
    private const double WeightScale = 25.0;
    private const string PricePane = "Price";

    public override string StrategyName => "Breeze Rules 1 + RPA — Age Bands Research";

    public override string Description =>
        "Rules 1 DLL Standard benchmark plus Nasdaq Repair (RPA). Five independently optimized " +
        "age-band contributions cover days 1-16, 17-32, 33-48, 49-64 and 65-96; Confirmed75 " +
        "adds one common boost. Parameters are normalized by 25 and converted back to Rules 1 " +
        "score points. The chart reproduces the Breeze SPY repair zones, event lines, Up Issues " +
        "and Up Volume panes. Orders execute at the next Open.";

    private IReadOnlyList<BreezeEventModelNew.Row> _model = null!;
    private int[] _sourceIndexByBar = Array.Empty<int>();
    private double[] _activeRawWeights = Array.Empty<double>();
    private RepairPoint[] _repair = Array.Empty<RepairPoint>();
    private double[] _rpaBandPoints = Array.Empty<double>();
    private double _confirmedBoostPoints;

    private TimeSeries _rules1BaseScore = null!;
    private TimeSeries _rpaContribution = null!;
    private TimeSeries _score = null!;
    private TimeSeries _targetContracts = null!;
    private TimeSeries _actualContracts = null!;
    private double _chartPriceMinimum;
    private double _chartPriceMaximum;
    private bool _loggedExecutionStart;

    public Rules1RpaResearchStrategy()
    {
        StartIndex = 0;

        // The complete Rules 1 Standard vector is deliberately fixed in this stage.
        // Only the six RPA parameters below are exposed to the WL8 optimizer.
        double[] standard = BreezeEventModelNew.PresetWeights(StandardProfile);
        if (standard.Length != BreezeEventModelNew.Features.Length)
            throw new InvalidDataException("Breeze.dll returned an invalid Rules 1 Standard profile.");

        // RPA parameters are displayed on the same normalized [-1,+1] scale as Rules 1.
        // WL8 values are multiplied by 25 immediately before scoring.
        AddParameter("RPA D01-16", ParameterType.Double, 0.00, 0.00, 0.00, 0.10);
        AddParameter("RPA D17-32", ParameterType.Double, 0.00, 0.00, 0.00, 0.10);
        AddParameter("RPA D33-48", ParameterType.Double, 0.00, 0.00, 0.00, 0.10);
        AddParameter("RPA D49-64", ParameterType.Double, 0.30, 0.30, 0.30, 0.10);
        AddParameter("RPA D65-96", ParameterType.Double, 0.20, 0.20, 0.20, 0.10);
        AddParameter("RPA Confirmed75 Boost", ParameterType.Double, 0.00, 0.00, 0.00, 0.10);
    }

    public override void Initialize(BarHistory bars)
    {
        _loggedExecutionStart = false;
        ValidatePrimaryBars(bars);

        _model = BreezeEventModelNew.LoadCached(DefaultDataDirectory, CurvePath);
        double[] benchmarkRawWeights = BreezeEventModelNew.PresetWeights(StandardProfile);
        if (benchmarkRawWeights.Length != BreezeEventModelNew.Features.Length
            || Parameters.Count != 6)
            throw new InvalidDataException("Invalid Rules 1/RPA parameter catalog.");

        _activeRawWeights = (double[])benchmarkRawWeights.Clone();

        _rpaBandPoints = new double[5];
        for (int i = 0; i < _rpaBandPoints.Length; i++)
            _rpaBandPoints[i] = Parameters[i].AsDouble * WeightScale;
        _confirmedBoostPoints = Parameters[5].AsDouble * WeightScale;

        BuildSourceIndex(bars);
        _repair = CalculateRepair(bars);
        BuildScoresAndPlots(bars);

        var assembly = typeof(BreezeEventModelNew).Assembly;
        WriteToDebugLog(
            $"Rules 1 + RPA initialized: engine={assembly.GetName().Name} {assembly.GetName().Version}; " +
            $"RPA points D01-16/D17-32/D33-48/D49-64/D65-96=" +
            $"{string.Join('/', _rpaBandPoints.Select(value => value.ToString("F1")))}; " +
            $"Confirmed75 boost={_confirmedBoostPoints:F1}; lifecycle resets on every First70 or Confirmed75; " +
            $"active={ActiveBars} sessions; score Level={LevelPercent}; target=0/{FullContracts}; next-Open orders. " +
            "Price-pane green alpha and signal-line semantics match the Breeze Nasdaq Repair chart.");
    }

    public override void Execute(BarHistory bars, int idx)
    {
        if (!_loggedExecutionStart)
        {
            WriteToDebugLog(
                $"Rules 1 + RPA execution begins {bars.DateTimes[idx]:yyyy-MM-dd}; " +
                $"last loaded bar {bars.DateTimes[bars.Count - 1]:yyyy-MM-dd}.");
            _loggedExecutionStart = true;
        }

        _actualContracts[idx] = OpenQuantity;
        int sourceIndex = _sourceIndexByBar[idx];
        if (sourceIndex < 0 || !_model[sourceIndex].Ready)
            return;

        double baseScore = BreezeEventModelNew.ScoreRow(_model[sourceIndex], _activeRawWeights, BiasPct);
        double rpaPoints = RpaContribution(_repair[idx]);
        double percent = Math.Clamp(baseScore + rpaPoints, 0.0, 100.0);
        int target = BreezeEventModelNew.TradingContracts(
            percent, FixedLevelEngine, LevelPercent, FullContracts);

        _rules1BaseScore[idx] = baseScore;
        _rpaContribution[idx] = rpaPoints;
        _score[idx] = percent;
        _targetContracts[idx] = target;

        double actual = OpenQuantity;
        if (actual < 0 || Math.Abs(actual - Math.Round(actual)) > 0.000001)
            throw new InvalidOperationException("Rules 1 + RPA requires integer long quantities.");
        int current = (int)Math.Round(actual);
        while (current < target)
        {
            var order = PlaceTrade(bars, TransactionType.Buy, OrderType.Market, 0,
                $"Rules1+RPA {percent:F1}% (base {baseScore:F1}, RPA {rpaPoints:+0.0;-0.0;0.0}) -> {target}/{FullContracts}");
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
                $"Rules1+RPA {percent:F1}% (base {baseScore:F1}, RPA {rpaPoints:+0.0;-0.0;0.0}) -> {target}/{FullContracts}");
            current--;
        }
    }

    private void BuildScoresAndPlots(BarHistory bars)
    {
        _rules1BaseScore = new TimeSeries(bars.DateTimes, double.NaN);
        _rpaContribution = new TimeSeries(bars.DateTimes, double.NaN);
        _score = new TimeSeries(bars.DateTimes, double.NaN);
        _targetContracts = new TimeSeries(bars.DateTimes, double.NaN);
        _actualContracts = new TimeSeries(bars.DateTimes, double.NaN);
        var issues = new TimeSeries(bars.DateTimes, double.NaN);
        var volume = new TimeSeries(bars.DateTimes, double.NaN);
        _chartPriceMinimum = Enumerable.Range(0, bars.Count).Min(i => bars.Low[i]);
        _chartPriceMaximum = Enumerable.Range(0, bars.Count).Max(i => bars.High[i]);

        int valid = 0;
        for (int i = 0; i < bars.Count; i++)
        {
            issues[i] = _repair[i].UpIssues;
            volume[i] = _repair[i].UpVolume;
            DrawRepairBackgroundAndSignal(bars, i, _repair[i]);

            int sourceIndex = _sourceIndexByBar[i];
            if (sourceIndex < 0 || !_model[sourceIndex].Ready)
                continue;
            double baseScore = BreezeEventModelNew.ScoreRow(
                _model[sourceIndex], _activeRawWeights, BiasPct);
            double rpaPoints = RpaContribution(_repair[i]);
            _rules1BaseScore[i] = baseScore;
            _rpaContribution[i] = rpaPoints;
            _score[i] = Math.Clamp(baseScore + rpaPoints, 0.0, 100.0);
            _targetContracts[i] = BreezeEventModelNew.TradingContracts(
                _score[i], FixedLevelEngine, LevelPercent, FullContracts);
            valid++;
        }
        if (valid == 0)
            throw new InvalidOperationException(
                "No usable Rules 1 dates; check SPY, Breeze source files and the warm-up range.");

        PlotPriceEma(bars, 20, WLColor.Red);
        PlotPriceEma(bars, 50, WLColor.DarkOrange);
        PlotPriceEma(bars, 100, WLColor.FromRgb(0, 150, 170));
        PlotPriceEma(bars, 200, WLColor.FromRgb(30, 95, 190));

        const string issuesPane = "Nasdaq Up Issues, %";
        PlotTimeSeries(issues, "Nasdaq Up Issues, %", issuesPane, WLColor.Blue, PlotStyle.Line);
        DrawHorzLine(IssuesLow, WLColor.Red, 1, LineStyle.Dashed, issuesPane, false);
        DrawHorzLine(PreliminaryLevel, WLColor.FromRgb(70, 150, 70), 1, LineStyle.Dashed, issuesPane, false);
        DrawHorzLine(ConfirmedLevel, WLColor.FromRgb(0, 110, 45), 2, LineStyle.Solid, issuesPane, false);
        SetPaneMinMax(issuesPane, 0, 100);
        SetPaneDrawingOptions(issuesPane, 80);

        const string volumePane = "Nasdaq Up Volume, %";
        PlotTimeSeries(volume, "Nasdaq Up Volume, %", volumePane, WLColor.Purple, PlotStyle.Line);
        DrawHorzLine(VolumeLow, WLColor.Red, 1, LineStyle.Dashed, volumePane, false);
        DrawHorzLine(PreliminaryLevel, WLColor.FromRgb(70, 150, 70), 1, LineStyle.Dashed, volumePane, false);
        DrawHorzLine(ConfirmedLevel, WLColor.FromRgb(0, 110, 45), 2, LineStyle.Solid, volumePane, false);
        SetPaneMinMax(volumePane, 0, 100);
        SetPaneDrawingOptions(volumePane, 80);

        const string scorePane = "Rules 1 + RPA score";
        PlotTimeSeries(_rules1BaseScore, "Rules 1 base", scorePane, WLColor.Orange, PlotStyle.Line);
        PlotTimeSeries(_score, "Rules 1 + RPA", scorePane, WLColor.Blue, PlotStyle.Line);
        DrawHorzLine(LevelPercent, WLColor.DarkOrange, 1, LineStyle.Dashed, scorePane, false);
        SetPaneMinMax(scorePane, 0, 100);

        const string contributionPane = "RPA contribution";
        PlotTimeSeries(_rpaContribution, "RPA score points", contributionPane,
            WLColor.DarkGreen, PlotStyle.Histogram);
        DrawHorzLine(0, WLColor.Gray, 1, LineStyle.Solid, contributionPane, false);

        const string positionPane = "Rules 1 + RPA contracts";
        PlotTimeSeries(_targetContracts, "Target contracts", positionPane,
            WLColor.Orange, PlotStyle.Line);
        PlotTimeSeries(_actualContracts, "Actual contracts", positionPane,
            WLColor.Blue, PlotStyle.Line);
        SetPaneMinMax(positionPane, 0, FullContracts);
    }

    private void PlotPriceEma(BarHistory bars, int period, WLColor color)
    {
        var ema = new TimeSeries(bars.DateTimes, double.NaN);
        if (bars.Count == 0)
            return;
        double alpha = 2.0 / (period + 1.0);
        double value = bars.Close[0];
        ema[0] = value;
        for (int i = 1; i < bars.Count; i++)
        {
            value = alpha * bars.Close[i] + (1.0 - alpha) * value;
            ema[i] = value;
        }
        PlotTimeSeries(ema, $"EMA {period}", PricePane, color, PlotStyle.Line);
    }

    private void DrawRepairBackgroundAndSignal(BarHistory bars, int index, RepairPoint point)
    {
        byte alpha = ActiveZoneAlpha(point);
        if (alpha > 0)
        {
            SetBackgroundColor(bars, index,
                WLColor.FromArgb(alpha, 0, 145, 45), PricePane);
        }

        if (!point.PreliminarySignal && !point.ConfirmedSignal)
            return;

        // Drawing objects do not participate in autoscaling. Using the complete chart's
        // price range therefore produces the same clipped full-height event line as Breeze.
        bool confirmed = point.ConfirmedSignal;
        DrawLine(index, _chartPriceMinimum, index, _chartPriceMaximum,
            confirmed ? WLColor.DarkRed : WLColor.Red,
            confirmed ? 3 : 1, LineStyle.Solid, PricePane,
            false, false, false);
    }

    private static byte ActiveZoneAlpha(RepairPoint point)
    {
        if (point.Stage == RepairStage.None || point.BarsSinceSignal < 0)
            return 0;
        byte confirmedAlpha = point.BarsSinceSignal switch
        {
            < 16 => 72,
            < 32 => 60,
            < 48 => 48,
            < 64 => 36,
            _ => 24
        };
        return point.Stage == RepairStage.Confirmed
            ? confirmedAlpha
            : (byte)Math.Max(16, confirmedAlpha - 18);
    }

    private double RpaContribution(RepairPoint point)
    {
        if (point.Stage == RepairStage.None || point.BarsSinceSignal < 0
            || point.BarsSinceSignal >= ActiveBars)
            return 0.0;
        int band = point.BarsSinceSignal switch
        {
            < 16 => 0,
            < 32 => 1,
            < 48 => 2,
            < 64 => 3,
            _ => 4
        };
        return _rpaBandPoints[band]
            + (point.Stage == RepairStage.Confirmed ? _confirmedBoostPoints : 0.0);
    }

    private void BuildSourceIndex(BarHistory bars)
    {
        var byDate = _model.Select((row, i) => (row.Date, i))
            .ToDictionary(x => x.Date.Date, x => x.i);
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
            var row = _model[sourceIndex];
            if (Math.Abs(bars.Close[i] / row.Close - 1) > 0.001)
                throw new InvalidOperationException(
                    $"SPY price differs from the Breeze source on {row.Date:yyyy-MM-dd}. " +
                    "Use the same adjustment/export.");
            _sourceIndexByBar[i] = sourceIndex;
        }
    }

    private RepairPoint[] CalculateRepair(BarHistory bars)
    {
        BarHistory advancing = GetHistory(bars, AdvancingSymbol);
        BarHistory declining = GetHistory(bars, DecliningSymbol);
        if (advancing.Count == 0 || declining.Count == 0)
            throw new InvalidOperationException(
                $"Add {AdvancingSymbol} and {DecliningSymbol} from Wealth-Data Market Sentiment. " +
                "Close contains issue counts and Volume contains advancing/declining volume.");

        var advancingByDate = new Dictionary<DateTime, (double Issues, double Volume)>();
        for (int i = 0; i < advancing.Count; i++)
            advancingByDate[advancing.DateTimes[i].Date] = (advancing.Close[i], advancing.Volume[i]);
        var decliningByDate = new Dictionary<DateTime, (double Issues, double Volume)>();
        for (int i = 0; i < declining.Count; i++)
            decliningByDate[declining.DateTimes[i].Date] = (declining.Close[i], declining.Volume[i]);

        var issues = Enumerable.Repeat(double.NaN, bars.Count).ToArray();
        var volume = Enumerable.Repeat(double.NaN, bars.Count).ToArray();
        for (int i = 0; i < bars.Count; i++)
        {
            DateTime date = bars.DateTimes[i].Date;
            if (!advancingByDate.TryGetValue(date, out var adv)
                || !decliningByDate.TryGetValue(date, out var dec))
                continue;
            issues[i] = Percent(adv.Issues, dec.Issues);
            volume[i] = Percent(adv.Volume, dec.Volume);
        }

        bool[] issues70 = FindFastReversals(issues, IssuesLow, PreliminaryLevel, MaximumWait);
        bool[] volume70 = FindFastReversals(volume, VolumeLow, PreliminaryLevel, MaximumWait);
        bool[] issues75 = FindFastReversals(issues, IssuesLow, ConfirmedLevel, MaximumWait);
        bool[] volume75 = FindFastReversals(volume, VolumeLow, ConfirmedLevel, MaximumWait);
        bool[] preliminary = ConfirmSignals(issues70, volume70, ConfirmationGap);
        bool[] confirmed = ConfirmSignals(issues75, volume75, ConfirmationGap);

        var result = new RepairPoint[bars.Count];
        RepairStage stage = RepairStage.None;
        int barsSinceSignal = -1;
        for (int i = 0; i < bars.Count; i++)
        {
            bool signalToday = confirmed[i] || preliminary[i];
            if (signalToday)
            {
                stage = confirmed[i] ? RepairStage.Confirmed : RepairStage.Preliminary;
                barsSinceSignal = 0;
            }
            else if (stage != RepairStage.None)
            {
                barsSinceSignal++;
                if (barsSinceSignal >= ActiveBars)
                {
                    stage = RepairStage.None;
                    barsSinceSignal = -1;
                }
            }
            result[i] = new RepairPoint(
                issues[i], volume[i], preliminary[i], confirmed[i], stage, barsSinceSignal);
        }
        return result;
    }

    private static bool[] FindFastReversals(
        IReadOnlyList<double> ratio, double lowThreshold, double highThreshold, int maximumWait)
    {
        var signals = new bool[ratio.Count];
        for (int index = 1; index < ratio.Count; index++)
        {
            if (!double.IsFinite(ratio[index]) || ratio[index] < highThreshold
                || double.IsFinite(ratio[index - 1]) && ratio[index - 1] >= highThreshold)
                continue;
            int first = Math.Max(0, index - maximumWait);
            for (int candidate = index - 1; candidate >= first; candidate--)
            {
                if (double.IsFinite(ratio[candidate]) && ratio[candidate] < lowThreshold)
                {
                    signals[index] = true;
                    break;
                }
            }
        }
        return signals;
    }

    private static bool[] ConfirmSignals(
        IReadOnlyList<bool> first, IReadOnlyList<bool> second, int maximumGap)
    {
        var result = new bool[first.Count];
        for (int index = 0; index < first.Count; index++)
        {
            if (!first[index] && !second[index])
                continue;
            int start = Math.Max(0, index - maximumGap);
            bool firstRecent = false;
            bool secondRecent = false;
            for (int candidate = start; candidate <= index; candidate++)
            {
                firstRecent |= first[candidate];
                secondRecent |= second[candidate];
            }
            result[index] = firstRecent && secondRecent;
        }
        return result;
    }

    private static double Percent(double advancing, double declining)
    {
        double total = advancing + declining;
        return double.IsFinite(advancing) && double.IsFinite(declining) && total > 0
            ? 100.0 * advancing / total
            : double.NaN;
    }

    private static void ValidatePrimaryBars(BarHistory bars)
    {
        if (!string.Equals(bars.Symbol, "SPY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Rules 1 + RPA supports SPY Daily only.");
        for (int i = 1; i < bars.Count; i++)
            if (bars.DateTimes[i].Date <= bars.DateTimes[i - 1].Date)
                throw new InvalidOperationException(
                    "Daily bars with unique increasing dates are required.");
    }

    private enum RepairStage { None, Preliminary, Confirmed }

    private readonly record struct RepairPoint(
        double UpIssues,
        double UpVolume,
        bool PreliminarySignal,
        bool ConfirmedSignal,
        RepairStage Stage,
        int BarsSinceSignal);
}
