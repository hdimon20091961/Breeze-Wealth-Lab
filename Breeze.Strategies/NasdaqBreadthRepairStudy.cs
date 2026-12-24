using System;
using System.Collections.Generic;
using System.Linq;
using WealthLab.Backtest;
using WealthLab.Core;

namespace BreezeHoldPosition.Strategies;

/// <summary>
/// Event study for a fast Nasdaq breadth repair: raw advancing-issues or
/// advancing-volume share moves from a configurable low zone to a configurable
/// upper zone. Run on a daily SPY chart for the S&amp;P comparison study.
/// </summary>
public sealed class NasdaqBreadthRepairStudy : UserStrategyBase
{
    private const string AdvancingSymbol = "$NASDAQ_ADVN";
    private const string DecliningSymbol = "$NASDAQ_DECLN";
    private const int ConfirmationGap = 1;

    private static readonly int[] HoldingHorizons = [16, 32, 48, 64, 96];

    private double[] _issuesRatio = [];
    private double[] _volumeRatio = [];
    private bool[] _selectedSignals = [];
    private int _holdingBars;
    private int _signalMode;

    public override string StrategyName => "Nasdaq Breadth Repair Study";

    public override string Description =>
        "Researches a rapid Nasdaq breadth reversal. Issues and advancing-volume " +
        "shares must rise from configurable low thresholds to a configurable " +
        "70..80% upper level " +
        "within 1..3 trading sessions. Modes: 0=Issues, 1=Volume, 2=both within " +
        "one session. Entries and exits use the Close. Holding horizons are " +
        "16, 32, 48, 64 and 96 sessions. No moving-average regime filter is used. " +
        "Run on daily SPY data for the S&P comparison study.";

    public NasdaqBreadthRepairStudy()
    {
        AddParameter("Signal (0=Issues, 1=Volume, 2=Both)", ParameterType.Int32, 0, 0, 2, 1);
        AddParameter("Issues low, %", ParameterType.Double, 20.0, 20.0, 30.0, 5.0);
        AddParameter("Upper level, %", ParameterType.Double, 80.0, 70.0, 80.0, 5.0);
        AddParameter("Issues wait, sessions", ParameterType.Int32, 2, 1, 3, 1);
        AddParameter("Volume low, %", ParameterType.Double, 20.0, 20.0, 30.0, 5.0);
        AddParameter("Volume wait, sessions", ParameterType.Int32, 1, 1, 3, 1);
        AddParameter("Horizon (0=16, 1=32, 2=48, 3=64, 4=96)", ParameterType.Int32, 0, 0, 4, 1);
        StartIndex = 1;
    }

    public override void Initialize(BarHistory bars)
    {
        _signalMode = Parameters[0].AsInt;
        double issuesLow = Parameters[1].AsDouble;
        double highThreshold = Parameters[2].AsDouble;
        int issuesWait = Parameters[3].AsInt;
        double volumeLow = Parameters[4].AsDouble;
        int volumeWait = Parameters[5].AsInt;
        int horizonIndex = Parameters[6].AsInt;

        ValidateParameters(
            _signalMode, issuesLow, highThreshold, issuesWait,
            volumeLow, volumeWait, horizonIndex);
        _holdingBars = HoldingHorizons[horizonIndex];

        BarHistory advancing = GetHistory(bars, AdvancingSymbol);
        BarHistory declining = GetHistory(bars, DecliningSymbol);
        if (advancing.Count == 0 || declining.Count == 0)
        {
            throw new InvalidOperationException(
                $"Add {AdvancingSymbol} and {DecliningSymbol} from Wealth-Data Market Sentiment. " +
                "Their Close fields contain issue counts and Volume fields contain advancing/declining volume.");
        }

        Dictionary<DateTime, BreadthObservation> breadthByDate = BuildBreadthByDate(advancing, declining);
        _issuesRatio = Enumerable.Repeat(double.NaN, bars.Count).ToArray();
        _volumeRatio = Enumerable.Repeat(double.NaN, bars.Count).ToArray();
        for (int index = 0; index < bars.Count; index++)
        {
            if (!breadthByDate.TryGetValue(bars.DateTimes[index].Date, out BreadthObservation breadth))
                continue;

            _issuesRatio[index] = Percent(breadth.AdvancingIssues, breadth.DecliningIssues);
            _volumeRatio[index] = Percent(breadth.AdvancingVolume, breadth.DecliningVolume);
        }

        bool[] issuesSignals = FindFastReversals(
            _issuesRatio, issuesLow, highThreshold, issuesWait);
        bool[] volumeSignals = FindFastReversals(
            _volumeRatio, volumeLow, highThreshold, volumeWait);
        bool[] confirmedSignals = ConfirmSignals(issuesSignals, volumeSignals, ConfirmationGap);
        bool[] rawSignals = _signalMode switch
        {
            0 => issuesSignals,
            1 => volumeSignals,
            _ => confirmedSignals
        };

        _selectedSignals = rawSignals;

        PlotStudy(bars, issuesLow, volumeLow, highThreshold);

        int completed = _selectedSignals
            .Select((signal, index) => signal && index + _holdingBars < bars.Count)
            .Count(value => value);
        int incomplete = _selectedSignals.Count(signal => signal) - completed;
        WriteToDebugLog(
            $"Nasdaq Breadth Repair Study: mode={SignalModeName(_signalMode)}; " +
            $"Issues <{issuesLow:F0}% -> >={highThreshold:F0}% within {issuesWait} session(s); " +
            $"Volume <{volumeLow:F0}% -> >={highThreshold:F0}% within {volumeWait} session(s); " +
            $"horizon={_holdingBars}; " +
            $"completed events={completed}, right-censored={incomplete}. " +
            "Trades use signal-day Close to horizon-day Close.");
    }

    public override void Execute(BarHistory bars, int idx)
    {
        bool hasOpenPosition = OpenPositions.Any(position =>
            !position.NSF &&
            position.PositionType == PositionType.Long &&
            string.Equals(position.Symbol, bars.Symbol, StringComparison.OrdinalIgnoreCase));

        foreach (Position position in OpenPositions
                     .Where(position => !position.NSF &&
                                        position.PositionType == PositionType.Long &&
                                        string.Equals(position.Symbol, bars.Symbol, StringComparison.OrdinalIgnoreCase))
                     .ToArray())
        {
            if (idx - position.EntryBar >= _holdingBars)
            {
                ClosePosition(
                    position,
                    OrderType.MarketClose,
                    0,
                    $"Breadth repair +{_holdingBars} sessions");
            }
        }

        if (!hasOpenPosition &&
            idx < _selectedSignals.Length &&
            _selectedSignals[idx])
        {
            PlaceTrade(
                bars,
                TransactionType.Buy,
                OrderType.MarketClose,
                0,
                $"{SignalModeName(_signalMode)} breadth repair");
        }
    }

    private void PlotStudy(
        BarHistory bars,
        double issuesLow,
        double volumeLow,
        double highThreshold)
    {
        const string issuesPane = "Nasdaq Up Issues Ratio";
        const string volumePane = "Nasdaq Up Volume Ratio";
        const string signalPane = "Nasdaq Breadth Repair Signals";

        var issues = new TimeSeries(bars.DateTimes, double.NaN);
        var volume = new TimeSeries(bars.DateTimes, double.NaN);
        var signals = new TimeSeries(bars.DateTimes, double.NaN);
        for (int index = 0; index < bars.Count; index++)
        {
            issues[index] = _issuesRatio[index];
            volume[index] = _volumeRatio[index];
            if (_selectedSignals[index])
                signals[index] = 1.0;
        }

        PlotTimeSeries(issues, "Up Issues %", issuesPane, WLColor.Blue, PlotStyle.Line);
        DrawHorzLine(issuesLow, WLColor.Red, 1, LineStyle.Dashed, issuesPane, false);
        DrawHorzLine(highThreshold, WLColor.Green, 1, LineStyle.Dashed, issuesPane, false);
        SetPaneMinMax(issuesPane, 0.0, 100.0);
        SetPaneDrawingOptions(issuesPane, 80);

        PlotTimeSeries(volume, "Up Volume %", volumePane, WLColor.Purple, PlotStyle.Line);
        DrawHorzLine(volumeLow, WLColor.Red, 1, LineStyle.Dashed, volumePane, false);
        DrawHorzLine(highThreshold, WLColor.Green, 1, LineStyle.Dashed, volumePane, false);
        SetPaneMinMax(volumePane, 0.0, 100.0);
        SetPaneDrawingOptions(volumePane, 80);

        PlotTimeSeries(signals, "Selected breadth repair", signalPane, WLColor.Green, PlotStyle.Histogram);
        SetPaneMinMax(signalPane, 0.0, 1.0);
        SetPaneDrawingOptions(signalPane, 25);
    }

    private static Dictionary<DateTime, BreadthObservation> BuildBreadthByDate(
        BarHistory advancing,
        BarHistory declining)
    {
        var advancingByDate = new Dictionary<DateTime, (double Issues, double Volume)>();
        for (int index = 0; index < advancing.Count; index++)
        {
            advancingByDate[advancing.DateTimes[index].Date] =
                (advancing.Close[index], advancing.Volume[index]);
        }

        var result = new Dictionary<DateTime, BreadthObservation>();
        for (int index = 0; index < declining.Count; index++)
        {
            DateTime date = declining.DateTimes[index].Date;
            if (!advancingByDate.TryGetValue(date, out var adv))
                continue;

            result[date] = new BreadthObservation(
                adv.Issues,
                declining.Close[index],
                adv.Volume,
                declining.Volume[index]);
        }

        return result;
    }

    private static bool[] FindFastReversals(
        IReadOnlyList<double> ratio,
        double lowThreshold,
        double highThreshold,
        int maximumWait)
    {
        var signals = new bool[ratio.Count];
        for (int index = 1; index < ratio.Count; index++)
        {
            if (!double.IsFinite(ratio[index]) ||
                ratio[index] < highThreshold ||
                double.IsFinite(ratio[index - 1]) && ratio[index - 1] >= highThreshold)
            {
                continue;
            }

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
        IReadOnlyList<bool> issues,
        IReadOnlyList<bool> volume,
        int maximumGap)
    {
        var result = new bool[issues.Count];
        for (int index = 0; index < issues.Count; index++)
        {
            if (!issues[index] && !volume[index])
                continue;

            int first = Math.Max(0, index - maximumGap);
            bool issuesRecent = false;
            bool volumeRecent = false;
            for (int candidate = first; candidate <= index; candidate++)
            {
                issuesRecent |= issues[candidate];
                volumeRecent |= volume[candidate];
            }

            result[index] = issuesRecent && volumeRecent;
        }

        return result;
    }

    private static double Percent(double advancing, double declining)
    {
        double total = advancing + declining;
        return double.IsFinite(advancing) && double.IsFinite(declining) && total > 0.0
            ? 100.0 * advancing / total
            : double.NaN;
    }

    private static void ValidateParameters(
        int signalMode,
        double issuesLow,
        double highThreshold,
        int issuesWait,
        double volumeLow,
        int volumeWait,
        int horizonIndex)
    {
        if (signalMode is < 0 or > 2)
            throw new InvalidOperationException("Signal mode must be 0, 1 or 2.");
        if (issuesLow is < 20.0 or > 30.0)
            throw new InvalidOperationException("Issues low threshold must be from 20% to 30%.");
        if (highThreshold is < 70.0 or > 80.0)
            throw new InvalidOperationException("Upper threshold must be from 70% to 80%.");
        if (highThreshold <= issuesLow || highThreshold <= volumeLow)
            throw new InvalidOperationException("Upper threshold must be greater than both low thresholds.");
        if (volumeLow is < 20.0 or > 30.0)
            throw new InvalidOperationException("Volume low threshold must be from 20% to 30%.");
        if (issuesWait is < 1 or > 3 || volumeWait is < 1 or > 3)
            throw new InvalidOperationException("Transition waits must be from 1 to 3 sessions.");
        if (horizonIndex < 0 || horizonIndex >= HoldingHorizons.Length)
            throw new InvalidOperationException("Horizon selector must be from 0 to 4.");
    }

    private static string SignalModeName(int mode) => mode switch
    {
        0 => "Issues",
        1 => "Volume",
        _ => "Issues+Volume"
    };

    private readonly record struct BreadthObservation(
        double AdvancingIssues,
        double DecliningIssues,
        double AdvancingVolume,
        double DecliningVolume);
}
