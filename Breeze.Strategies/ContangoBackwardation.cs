using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using WealthLab.Backtest;
using WealthLab.Core;

namespace BreezeHoldPosition.Strategies;

/// <summary>
/// Visual-only study of the VIX futures curve. It plots the average prices of
/// the first four, five and six contracts over the active chart history.
/// </summary>
public sealed class ContangoBackwardation : UserStrategyBase
{
    public const string DefaultCurveFile = @"D:\fear_greed_close\vix_term_structure.csv";
    public const string DefaultStateFile = @"D:\fear_greed_close\Breeze\contango_market_state.csv";

    private const string CurvePane = "VIX futures M4/M5/M6 averages";
    private const string StatePane = "Contango / Backwardation";

    public override string StrategyName => "Contango Backwardation";

    public override string Description =>
        "Visual study only. Plots average VIX futures prices (M1..M4)/4, " +
        "(M1..M5)/5 and (M1..M6)/6, plus the shared Rules1/Rules2 VIX-curve " +
        "state ribbon, on the active chart. It places no orders. " +
        "The intended primary chart is SPY, but the study does not enforce a symbol.";

    public ContangoBackwardation()
    {
        StartIndex = 0;
    }

    public override void Initialize(BarHistory bars)
    {
        Dictionary<DateTime, CurveSums> curveByDate = LoadCurveSums(DefaultCurveFile);
        Dictionary<DateTime, CurveState> stateByDate = LoadCurveStates(DefaultStateFile);

        var m4 = new TimeSeries(bars.DateTimes, double.NaN);
        var m5 = new TimeSeries(bars.DateTimes, double.NaN);
        var m6 = new TimeSeries(bars.DateTimes, double.NaN);
        var stateRibbon = new TimeSeries(bars.DateTimes, double.NaN);
        var states = new CurveState?[bars.Count];
        int matchingBars = 0;

        for (int index = 0; index < bars.Count; index++)
        {
            if (!curveByDate.TryGetValue(bars.DateTimes[index].Date, out CurveSums sums))
                continue;

            m4[index] = sums.M4;
            m5[index] = sums.M5;
            m6[index] = sums.M6;
            matchingBars++;

            if (stateByDate.TryGetValue(bars.DateTimes[index].Date, out CurveState state))
            {
                stateRibbon[index] = 1.0;
                states[index] = state;
            }
        }

        if (matchingBars == 0)
        {
            throw new InvalidOperationException(
                $"VIX curve data in '{DefaultCurveFile}' has no dates in common with {bars.Symbol}.");
        }

        PlotTimeSeries(m4, "M4 average (M1..M4)/4", CurvePane, WLColor.Blue, PlotStyle.Line);
        PlotTimeSeries(m5, "M5 average (M1..M5)/5", CurvePane, WLColor.Orange, PlotStyle.Line);
        PlotTimeSeries(m6, "M6 average (M1..M6)/6", CurvePane, WLColor.Purple, PlotStyle.Line);
        SetPaneDrawingOptions(CurvePane, 200);

        PlotTimeSeries(
            stateRibbon,
            "VIX curve state shared by Rules1 and Rules2",
            StatePane,
            WLColor.Gray,
            PlotStyle.Histogram);
        for (int index = 0; index < states.Length; index++)
        {
            if (states[index].HasValue)
                SetSeriesBarColor(stateRibbon, index, StateColor(states[index]!.Value));
        }
        SetPaneMinMax(StatePane, 0.0, 1.0);
        SetPaneDrawingOptions(StatePane, 25);

        WriteToDebugLog(
            $"Contango Backwardation: plotted M4/M5/M6 average VIX futures prices; " +
            $"{matchingBars} dates match {bars.Symbol}. No orders are generated.");
    }

    public override void Execute(BarHistory bars, int idx)
    {
        // This strategy is a visual study only and intentionally places no orders.
    }

    private static Dictionary<DateTime, CurveSums> LoadCurveSums(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("VIX term-structure file was not found.", path);

        using var reader = new StreamReader(path);
        string? headerLine = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(headerLine))
            throw new InvalidDataException($"VIX term-structure file '{path}' has no header.");

        string[] headers = headerLine.Split(',');
        int dateColumn = FindColumn(headers, "Date");
        var priceColumns = new int[6];
        for (int contract = 1; contract <= priceColumns.Length; contract++)
            priceColumns[contract - 1] = FindColumn(headers, $"M{contract}_Price");

        int requiredColumn = dateColumn;
        foreach (int column in priceColumns)
            requiredColumn = Math.Max(requiredColumn, column);

        var result = new Dictionary<DateTime, CurveSums>();
        int lineNumber = 1;
        while (reader.ReadLine() is { } line)
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] fields = line.Split(',');
            if (fields.Length <= requiredColumn ||
                !DateTime.TryParseExact(
                    fields[dateColumn].Trim(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime date))
            {
                continue;
            }

            var prices = new double[priceColumns.Length];
            bool complete = true;
            for (int contract = 0; contract < priceColumns.Length; contract++)
            {
                if (!double.TryParse(
                        fields[priceColumns[contract]].Trim(),
                        NumberStyles.Float,
                        CultureInfo.InvariantCulture,
                        out prices[contract]) ||
                    !double.IsFinite(prices[contract]))
                {
                    complete = false;
                    break;
                }
            }

            if (!complete)
                continue;

            double sum4 = prices[0] + prices[1] + prices[2] + prices[3];
            double sum5 = sum4 + prices[4];
            double sum6 = sum5 + prices[5];
            double m4 = sum4 / 4.0;
            double m5 = sum5 / 5.0;
            double m6 = sum6 / 6.0;
            result[date.Date] = new CurveSums(m4, m5, m6);
        }

        if (result.Count == 0)
        {
            throw new InvalidDataException(
                $"VIX term-structure file '{path}' contains no complete M1..M6 rows.");
        }

        return result;
    }

    private static Dictionary<DateTime, CurveState> LoadCurveStates(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Contango state file was not found.", path);

        using var reader = new StreamReader(path);
        string? headerLine = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(headerLine))
            throw new InvalidDataException($"Contango state file '{path}' has no header.");

        string[] headers = headerLine.Split(',');
        int dateColumn = FindColumn(headers, "Date");
        int stateColumn = FindColumn(headers, "State");
        int requiredColumn = Math.Max(dateColumn, stateColumn);
        var result = new Dictionary<DateTime, CurveState>();

        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] fields = line.Split(',');
            if (fields.Length <= requiredColumn ||
                !DateTime.TryParseExact(
                    fields[dateColumn].Trim(),
                    "yyyy-MM-dd",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTime date))
            {
                continue;
            }

            result[date.Date] = fields[stateColumn].Trim() switch
            {
                "Strong contango" => CurveState.Contango,
                "Contango" => CurveState.Contango,
                "Backwardation" => CurveState.Backwardation,
                "Broad backwardation" => CurveState.Backwardation,
                _ => CurveState.Mixed
            };
        }

        return result;
    }

    private static WLColor StateColor(CurveState state) => state switch
    {
        CurveState.Contango => WLColor.FromArgb(128, WLColor.Green),
        CurveState.Backwardation => WLColor.FromArgb(128, WLColor.Red),
        _ => WLColor.FromArgb(128, WLColor.Gray)
    };

    private static int FindColumn(IReadOnlyList<string> headers, string name)
    {
        for (int index = 0; index < headers.Count; index++)
        {
            if (string.Equals(headers[index].Trim(), name, StringComparison.OrdinalIgnoreCase))
                return index;
        }

        throw new InvalidDataException($"Required column '{name}' is missing from the VIX curve file.");
    }

    private readonly record struct CurveSums(double M4, double M5, double M6);

    private enum CurveState
    {
        Mixed,
        Contango,
        Backwardation
    }
}
