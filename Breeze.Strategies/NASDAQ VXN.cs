using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using WealthLab.Backtest;
using WealthLab.Core;
using WealthLab.Data;

namespace BreezeHoldPosition.Strategies;

/// <summary>
/// Trades the active chart symbol after the VXN range rank falls below the buy level
/// following a reading at or above the selected upper level.
/// </summary>
public sealed class NasdaqVxn : UserStrategyBase
{
    private const string VxnSymbol = "^VXN";
    private double[] _ranks = [];
    private double _buyBelow;
    private double _armAt;
    private int _transitionSessions;
    private int _entryDayAfterSignal;
    private int _holdingPeriod;
    private int _earlyExitSessions;
    private int _redCrossBar = -1;
    private int _signalBar = -1;

    public override string StrategyName => "NASDAQ VXN";

    public override string Description =>
        "Runs on the active daily symbol. Buys when the ^VXN range rank crosses the red line downward " +
        "and then crosses the green line downward within the selected number of sessions. " +
        "Entry can be delayed by 0 through 4 complete sessions, while the exit remains anchored " +
        "to the end of the selected window counted from the signal. " +
        "An optional checkpoint exits at the next open when the position has no positive close-to-entry result. " +
        "Orders execute at the next market open.";

    public NasdaqVxn()
    {
        AddParameter("VXN range, sessions", ParameterType.Int32, 8, 8, 16, 4);
        AddParameter("Buy below, %", ParameterType.Double, 25.0, 20.0, 50.0, 5.0);
        AddParameter("Arm at or above, %", ParameterType.Double, 98.0, 94.0, 98.0, 2.0);
        AddParameter("Red-to-green, max sessions", ParameterType.Int32, 3, 3, 4, 1);
        AddParameter("Entry delay after signal, sessions", ParameterType.Int32, 0, 0, 4, 1);
        AddParameter("Signal window, sessions", ParameterType.Int32, 9, 9, 9, 1);
        AddParameter("Early exit if no profit, sessions (0=off)", ParameterType.Int32, 0, 0, 9, 1);
        StartIndex = 1;
    }

    public override void Initialize(BarHistory bars)
    {
        int range = Parameters[0].AsInt;
        _buyBelow = Parameters[1].AsDouble;
        _armAt = Parameters[2].AsDouble;
        _transitionSessions = Parameters[3].AsInt;
        _entryDayAfterSignal = Parameters[4].AsInt;
        _holdingPeriod = Parameters[5].AsInt;
        _earlyExitSessions = Parameters[6].AsInt;
        _redCrossBar = -1;
        _signalBar = -1;

        LogInputHistorySource(bars);
        BarHistory vxn = LoadVxnHistory(bars, range, out string vxnSource);

        var ranksByDate = new Dictionary<DateTime, double>();
        for (int index = range - 1; index < vxn.Count; index++)
        {
            double low = double.PositiveInfinity;
            double high = double.NegativeInfinity;
            for (int candidate = index - range + 1; candidate <= index; candidate++)
            {
                low = Math.Min(low, vxn.Close[candidate]);
                high = Math.Max(high, vxn.Close[candidate]);
            }

            double rank = high > low ? 100.0 * (vxn.Close[index] - low) / (high - low) : double.NaN;
            DateTime date = vxn.DateTimes[index].Date;
            ranksByDate[date] = rank;
        }

        _ranks = new double[bars.Count];
        Array.Fill(_ranks, double.NaN);
        var rankSeries = new TimeSeries(bars.DateTimes, double.NaN);
        for (int index = 0; index < bars.Count; index++)
        {
            DateTime date = bars.DateTimes[index].Date;
            if (ranksByDate.TryGetValue(date, out double rank))
            {
                _ranks[index] = rank;
                rankSeries[index] = rank;
            }
        }

        // Исследовательский расчёт не создаёт и не изменяет торговые приказы. Он использует
        // уже построенный ряд VXN Range Rank и фактическую историю активного инструмента.
        LogDrawdownEffectivenessResearch(bars);

        const string pane = "VXN Range Rank";
        PlotTimeSeries(rankSeries, $"{VxnSymbol} range rank ({range})", pane, WLColor.Blue, PlotStyle.Line);
        DrawHorzLine(_armAt, WLColor.Red, 1, LineStyle.Dotted, pane, false);
        DrawHorzLine(_buyBelow, WLColor.Green, 2, LineStyle.Dashed, pane, false);
        SetPaneMinMax(pane, 0.0, 100.0);
        SetPaneDrawingOptions(pane, 80);

        WriteToDebugLog(
            $"NASDAQ VXN: range={range}; red={_armAt:F1}%; green={_buyBelow:F1}%; " +
            $"red-to-green={_transitionSessions}; entry-delay={_entryDayAfterSignal}; " +
            $"signal-window={_holdingPeriod}; early-exit={_earlyExitSessions}; " +
            $"traded symbol={bars.Symbol}; volatility symbol={VxnSymbol}; source={vxnSource}.");
    }

    public override void Execute(BarHistory bars, int idx)
    {
        Position? position = OpenPositions.FirstOrDefault(open =>
            !open.NSF && open.PositionType == PositionType.Long &&
            string.Equals(open.Symbol, bars.Symbol, StringComparison.OrdinalIgnoreCase));

        if (position != null)
        {
            _redCrossBar = -1;
            int completedSessions = idx - position.EntryBar + 1;
            if (_earlyExitSessions > 0 &&
                completedSessions == _earlyExitSessions &&
                bars.Close[idx] <= position.EntryPrice)
            {
                ClosePosition(
                    position,
                    OrderType.Market,
                    0,
                    $"VXN no profit after {_earlyExitSessions} sessions");
                _signalBar = -1;
                return;
            }
            if (_signalBar >= 0 && idx - _signalBar >= _holdingPeriod)
            {
                ClosePosition(
                    position,
                    OrderType.Market,
                    0,
                    $"VXN signal window +{_holdingPeriod} sessions");
                _signalBar = -1;
            }
            return;
        }

        if (_signalBar >= 0)
        {
            int elapsed = idx - _signalBar;
            if (elapsed == _entryDayAfterSignal)
            {
                PlaceTrade(
                    bars,
                    TransactionType.Buy,
                    OrderType.Market,
                    0,
                    $"VXN entry delayed {_entryDayAfterSignal} sessions after signal");
            }
            else if (elapsed >= _holdingPeriod)
            {
                _signalBar = -1;
            }
            return;
        }

        bool redCross = CrossedDown(idx, _armAt);
        bool greenCross = CrossedDown(idx, _buyBelow);

        if (_transitionSessions == 0 && redCross && greenCross)
        {
            BeginSignal(bars, idx);
            _redCrossBar = -1;
            return;
        }

        if (_redCrossBar >= 0)
        {
            int elapsed = idx - _redCrossBar;
            if (elapsed >= 1 && elapsed <= _transitionSessions && greenCross)
            {
                BeginSignal(bars, idx);
                _redCrossBar = -1;
                return;
            }

            if (elapsed >= _transitionSessions)
                _redCrossBar = -1;
        }

        if (redCross)
            _redCrossBar = idx;
    }

    private void BeginSignal(BarHistory bars, int idx)
    {
        _signalBar = idx;
        if (_entryDayAfterSignal != 0)
            return;

        PlaceTrade(
            bars,
            TransactionType.Buy,
            OrderType.Market,
            0,
            "VXN entry without delay after signal");
    }

    private bool CrossedDown(int idx, double level)
    {
        return idx > 0 &&
               double.IsFinite(_ranks[idx - 1]) &&
               double.IsFinite(_ranks[idx]) &&
               _ranks[idx - 1] >= level &&
               _ranks[idx] < level;
    }

    private BarHistory LoadVxnHistory(
        BarHistory bars,
        int minimumBars,
        out string source)
    {
        var attempts = new List<string>();
        WriteToDebugLog(
            $"NASDAQ VXN DATA | VXN search started | symbol={VxnSymbol}; " +
            $"minimum synchronized bars={minimumBars}; execution DataSet={FormatValue(ExecutionDataSetName)}.");

        BarHistory? current = TryGetVxn(bars, null, "current DataSet", attempts);
        if (current is not null && current.Count >= minimumBars)
        {
            source = $"current DataSet ({ExecutionDataSetName})";
            WriteToDebugLog(
                $"NASDAQ VXN DATA | VXN selected | source={source}; bars={current.Count}; " +
                $"dates={FormatHistoryDates(current)}.");
            return current;
        }

        List<DataSet> allDataSets = WLHost.Instance.DataSets
            .OrderBy(dataSet => dataSet.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        WriteToDebugLog(
            $"NASDAQ VXN DATA | DataSet inventory inspected | total={allDataSets.Count}; " +
            $"sets={string.Join("; ", allDataSets.Select(DescribeDataSet))}.");

        List<DataSet> candidates = allDataSets
            .Where(dataSet => dataSet.Symbols.Any(symbol =>
                string.Equals(symbol, VxnSymbol, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(dataSet => string.Equals(
                dataSet.PreferredDataProviderName,
                "WealthData",
                StringComparison.OrdinalIgnoreCase))
            .ThenBy(dataSet => dataSet.IsHidden)
            .ThenBy(dataSet => dataSet.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        WriteToDebugLog(
            candidates.Count == 0
                ? $"NASDAQ VXN DATA | No registered DataSet declares {VxnSymbol}."
                : $"NASDAQ VXN DATA | VXN candidate DataSets={string.Join("; ", candidates.Select(DescribeDataSet))}.");

        foreach (DataSet dataSet in candidates)
        {
            string[] identifiers = [dataSet.Name, dataSet.QualifiedName];
            foreach (string identifier in identifiers
                         .Where(value => !string.IsNullOrWhiteSpace(value))
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string label = $"{dataSet.QualifiedName} via '{identifier}'";
                BarHistory? history = TryGetVxn(bars, identifier, label, attempts);
                if (history is null || history.Count < minimumBars)
                    continue;

                source = dataSet.QualifiedName;
                WriteToDebugLog(
                    $"NASDAQ VXN DATA | VXN selected | source={source}; identifier={identifier}; " +
                    $"bars={history.Count}; dates={FormatHistoryDates(history)}.");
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
            string result = history is null
                ? "not found"
                : $"{history.Count} bars; dates={FormatHistoryDates(history)}";
            attempts.Add($"{label}: {result}");
            WriteToDebugLog(
                $"NASDAQ VXN DATA | VXN attempt | location={label}; " +
                $"GetHistory DataSet argument={FormatValue(dataSetName)}; result={result}.");
            return history;
        }
        catch (Exception exception)
        {
            attempts.Add($"{label}: {exception.Message}");
            WriteToDebugLog(
                $"NASDAQ VXN DATA | VXN attempt | location={label}; " +
                $"GetHistory DataSet argument={FormatValue(dataSetName)}; " +
                $"error={exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    #region Исследование эффективности VXN Reversal в зависимости от глубины коррекции

    /// <summary>
    /// Исследует зависимость результата сигнала от расстояния фактического входа до максимального
    /// Close предыдущих 100 торговых сессий. Все результаты отправляются в Wealth-Lab Debug Log.
    /// Дополнительно тот же текст сохраняется во временный файл, чтобы полный отчёт можно было
    /// проверить независимо от размера видимой области Debug Log.
    /// </summary>
    private void LogDrawdownEffectivenessResearch(BarHistory bars)
    {
        const int lookback = 100;
        const int primaryHorizon = 9;
        const int maximumHorizon = 11;
        List<VxnResearchEvent> events = BuildVxnResearchEvents(
            bars,
            lookback,
            primaryHorizon,
            maximumHorizon);

        var lines = new List<string>
        {
            $"VXN DD RESEARCH | symbol={bars.Symbol}; price source={FormatValue(ExecutionDataSetName)}; " +
            $"lookback={lookback} closes; entry=next open; returns=exit open after 9/10/11 sessions; " +
            $"range={Parameters[0].AsInt}; red={_armAt:F1}; green={_buyBelow:F1}; " +
            $"red-to-green={_transitionSessions}; non-overlapping 9-session signals; events={events.Count}.",
            "VXN DD RESEARCH | Correction = max(0, 100 * (1 - entry open / highest known Close over signal day and prior 99 sessions))."
        };

        foreach (int horizon in new[] { 9, 10, 11 })
        {
            double pearson = PearsonCorrelation(
                events.Select(item => item.DrawdownPercent).ToArray(),
                events.Select(item => item.ReturnForHorizon(horizon)).ToArray());
            double spearman = SpearmanCorrelation(
                events.Select(item => item.DrawdownPercent).ToArray(),
                events.Select(item => item.ReturnForHorizon(horizon)).ToArray());
            lines.Add(
                $"VXN DD CORRELATION | horizon={horizon}; N={events.Count}; " +
                $"Pearson(drawdown,return)={FormatMetric(pearson)}; " +
                $"Spearman(drawdown,return)={FormatMetric(spearman)}.");
        }

        // Для окончательного выбора границы веса BRIS разбиваем глубину коррекции максимально
        // подробно — на неперекрывающиеся интервалы шириной ровно один процентный пункт.
        // Верхняя граница определяется по фактическому максимуму данной выборки, поэтому отчёт
        // не обрезает редкие глубокие коррекции и одновременно не печатает лишние пустые строки.
        int maximumBandLower = events.Count == 0
            ? 0
            : (int)Math.Floor(events.Max(item => item.DrawdownPercent));
        lines.Add(
            $"VXN DD DETAIL | one-percent bands and cumulative thresholds; " +
            $"observed drawdown range=0..{FormatMetric(events.Count == 0 ? double.NaN : events.Max(item => item.DrawdownPercent))}%.");
        lines.Add("VXN DD INTERVALS | Band      | H |    N | Avg % | Med % | Win % | PF    | AvgWin | AvgLoss | Min % | Max % | Win95% low..high");
        for (int lowerPercent = 0; lowerPercent <= maximumBandLower; lowerPercent++)
        {
            double lower = lowerPercent;
            double upper = lowerPercent + 1.0;
            string label = $"{lowerPercent}-<{lowerPercent + 1}%";
            List<VxnResearchEvent> bandEvents = events
                .Where(item => item.DrawdownPercent >= lower && item.DrawdownPercent < upper)
                .ToList();
            AppendResearchStats(lines, "VXN DD INTERVAL", label, bandEvents);
        }

        // Эти накопительные группы сразу дают точную статистику для формулировок вида
        // «коррекция от нуля до 3/4/5 процентов». Это особенно важно для Profit Factor:
        // его нельзя корректно получить простым усреднением PF соседних однопроцентных строк.
        lines.Add("VXN DD BELOW | Range     | H |    N | Avg % | Med % | Win % | PF    | AvgWin | AvgLoss | Min % | Max % | Win95% low..high");
        for (int upperPercent = 1; upperPercent <= maximumBandLower + 1; upperPercent++)
        {
            List<VxnResearchEvent> belowEvents = events
                .Where(item => item.DrawdownPercent < upperPercent)
                .ToList();
            AppendResearchStats(lines, "VXN DD BELOW", $"0-<{upperPercent}%", belowEvents);
        }

        lines.Add("VXN DD THRESHOLDS | Threshold | H |    N | Avg % | Med % | Win % | PF    | AvgWin | AvgLoss | Min % | Max % | Win95% low..high");
        for (int thresholdPercent = 0; thresholdPercent <= maximumBandLower; thresholdPercent++)
        {
            double threshold = thresholdPercent;
            List<VxnResearchEvent> thresholdEvents = events
                .Where(item => item.DrawdownPercent >= threshold)
                .ToList();
            AppendResearchStats(lines, "VXN DD THRESHOLD", $">={thresholdPercent}%", thresholdEvents);
        }

        // Равные по числу наблюдений половины дают простую проверку устойчивости во времени,
        // не создавая крайне малую раннюю выборку из-за начала истории VXN только в 2017 году.
        int half = events.Count / 2;
        List<VxnResearchEvent> early = events.Take(half).ToList();
        List<VxnResearchEvent> late = events.Skip(half).ToList();
        lines.Add("VXN DD STABILITY | Period half | H |    N | Avg % | Med % | Win % | PF    | AvgWin | AvgLoss | Min % | Max % | Win95% low..high");
        AppendResearchStats(lines, "VXN DD STABILITY", "early half", early);
        AppendResearchStats(lines, "VXN DD STABILITY", "late half", late);

        foreach (string line in lines)
            WriteToDebugLog(line);

        try
        {
            string reportPath = Path.Combine(
                Path.GetTempPath(),
                $"NASDAQ_VXN_Drawdown_{bars.Symbol.ToUpperInvariant()}.txt");
            File.WriteAllLines(reportPath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            WriteToDebugLog($"VXN DD RESEARCH | Full report saved to {reportPath}");
        }
        catch (Exception exception)
        {
            WriteToDebugLog(
                $"VXN DD RESEARCH | Temporary report could not be saved: " +
                $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    /// <summary>
    /// Восстанавливает сигналы тем же автоматом красная-линия/зелёная-линия, который применяется
    /// торговой частью стратегии. После принятого сигнала новые сигналы не рассматриваются до
    /// завершения стандартного девятисессионного окна позиции.
    /// </summary>
    private List<VxnResearchEvent> BuildVxnResearchEvents(
        BarHistory bars,
        int lookback,
        int primaryHorizon,
        int maximumHorizon)
    {
        var result = new List<VxnResearchEvent>();
        int redCrossBar = -1;
        int nextEligibleSignalScanBar = 1;

        for (int index = 1; index < bars.Count; index++)
        {
            if (index < nextEligibleSignalScanBar)
                continue;

            bool redCross = CrossedDown(index, _armAt);
            bool greenCross = CrossedDown(index, _buyBelow);
            bool signal = false;

            if (_transitionSessions == 0 && redCross && greenCross)
            {
                signal = true;
                redCrossBar = -1;
            }
            else
            {
                if (redCrossBar >= 0)
                {
                    int elapsed = index - redCrossBar;
                    if (elapsed >= 1 && elapsed <= _transitionSessions && greenCross)
                    {
                        signal = true;
                        redCrossBar = -1;
                    }
                    else if (elapsed >= _transitionSessions)
                    {
                        redCrossBar = -1;
                    }
                }

                if (!signal && redCross)
                    redCrossBar = index;
            }

            if (!signal)
                continue;

            int entryIndex = index + 1;
            int exit9Index = entryIndex + 9;
            int exit10Index = entryIndex + 10;
            int exit11Index = entryIndex + maximumHorizon;
            if (entryIndex >= bars.Count || exit11Index >= bars.Count)
                continue;

            int maximumStart = Math.Max(0, index - lookback + 1);
            double maximumClose = double.NegativeInfinity;
            for (int candidate = maximumStart; candidate <= index; candidate++)
                maximumClose = Math.Max(maximumClose, bars.Close[candidate]);

            double entryOpen = bars.Open[entryIndex];
            if (!double.IsFinite(maximumClose) || maximumClose <= 0.0 ||
                !double.IsFinite(entryOpen) || entryOpen <= 0.0)
                continue;

            double drawdown = Math.Max(0.0, 100.0 * (1.0 - entryOpen / maximumClose));
            result.Add(new VxnResearchEvent(
                bars.DateTimes[entryIndex].Date,
                drawdown,
                PercentReturn(entryOpen, bars.Open[exit9Index]),
                PercentReturn(entryOpen, bars.Open[exit10Index]),
                PercentReturn(entryOpen, bars.Open[exit11Index])));

            // Торговая стратегия закрывает девятисессионную позицию на открытии index+10.
            // С этой даты автомат снова может начинать поиск следующей красной линии.
            nextEligibleSignalScanBar = index + primaryHorizon + 1;
            redCrossBar = -1;
        }

        return result;
    }

    private static double PercentReturn(double entry, double exit)
    {
        return double.IsFinite(exit) && exit > 0.0
            ? 100.0 * (exit / entry - 1.0)
            : double.NaN;
    }

    private static void AppendResearchStats(
        ICollection<string> lines,
        string prefix,
        string label,
        IReadOnlyCollection<VxnResearchEvent> events)
    {
        foreach (int horizon in new[] { 9, 10, 11 })
        {
            ResearchStatistics stats = CalculateResearchStatistics(
                events.Select(item => item.ReturnForHorizon(horizon)));
            lines.Add(
                $"{prefix} | {label,-10} | {horizon,1} | {stats.Count,4} | " +
                $"{FormatMetric(stats.Average),5} | {FormatMetric(stats.Median),5} | " +
                $"{FormatMetric(stats.WinRate),5} | {FormatMetric(stats.ProfitFactor),5} | " +
                $"{FormatMetric(stats.AverageWin),6} | {FormatMetric(stats.AverageLoss),7} | " +
                $"{FormatMetric(stats.Minimum),5} | {FormatMetric(stats.Maximum),5} | " +
                $"{FormatMetric(stats.WinRateLow)}..{FormatMetric(stats.WinRateHigh)}");
        }
    }

    private static ResearchStatistics CalculateResearchStatistics(IEnumerable<double> source)
    {
        double[] values = source.Where(double.IsFinite).OrderBy(value => value).ToArray();
        if (values.Length == 0)
            return ResearchStatistics.Empty;

        double[] wins = values.Where(value => value > 0.0).ToArray();
        double[] losses = values.Where(value => value <= 0.0).ToArray();
        double winRate = 100.0 * wins.Length / values.Length;
        double positiveSum = wins.Sum();
        double negativeSum = -losses.Where(value => value < 0.0).Sum();
        double profitFactor = negativeSum > 0.0
            ? positiveSum / negativeSum
            : positiveSum > 0.0 ? double.PositiveInfinity : double.NaN;
        double median = values.Length % 2 == 1
            ? values[values.Length / 2]
            : 0.5 * (values[values.Length / 2 - 1] + values[values.Length / 2]);

        (double low, double high) = WilsonInterval(wins.Length, values.Length);
        return new ResearchStatistics(
            values.Length,
            values.Average(),
            median,
            winRate,
            profitFactor,
            wins.Length == 0 ? double.NaN : wins.Average(),
            losses.Length == 0 ? double.NaN : losses.Average(),
            values[0],
            values[^1],
            low,
            high);
    }

    private static (double Low, double High) WilsonInterval(int successes, int total)
    {
        if (total <= 0)
            return (double.NaN, double.NaN);

        const double z = 1.959963984540054;
        double p = (double)successes / total;
        double denominator = 1.0 + z * z / total;
        double center = (p + z * z / (2.0 * total)) / denominator;
        double half = z / denominator * Math.Sqrt(
            p * (1.0 - p) / total + z * z / (4.0 * total * total));
        return (100.0 * Math.Max(0.0, center - half), 100.0 * Math.Min(1.0, center + half));
    }

    private static double PearsonCorrelation(double[] x, double[] y)
    {
        int count = Math.Min(x.Length, y.Length);
        if (count < 2)
            return double.NaN;
        double meanX = x.Take(count).Average();
        double meanY = y.Take(count).Average();
        double covariance = 0.0;
        double varianceX = 0.0;
        double varianceY = 0.0;
        for (int index = 0; index < count; index++)
        {
            double dx = x[index] - meanX;
            double dy = y[index] - meanY;
            covariance += dx * dy;
            varianceX += dx * dx;
            varianceY += dy * dy;
        }
        return varianceX > 0.0 && varianceY > 0.0
            ? covariance / Math.Sqrt(varianceX * varianceY)
            : double.NaN;
    }

    private static double SpearmanCorrelation(double[] x, double[] y)
    {
        return PearsonCorrelation(AverageRanks(x), AverageRanks(y));
    }

    private static double[] AverageRanks(double[] values)
    {
        var indexed = values
            .Select((value, index) => (Value: value, Index: index))
            .OrderBy(item => item.Value)
            .ToArray();
        var ranks = new double[values.Length];
        int start = 0;
        while (start < indexed.Length)
        {
            int end = start + 1;
            while (end < indexed.Length && indexed[end].Value.Equals(indexed[start].Value))
                end++;
            double rank = 0.5 * (start + 1 + end);
            for (int index = start; index < end; index++)
                ranks[indexed[index].Index] = rank;
            start = end;
        }
        return ranks;
    }

    private static string FormatMetric(double value)
    {
        if (double.IsPositiveInfinity(value))
            return "inf";
        return double.IsFinite(value)
            ? value.ToString("0.00", CultureInfo.InvariantCulture)
            : "n/a";
    }

    private sealed record VxnResearchEvent(
        DateTime EntryDate,
        double DrawdownPercent,
        double Return9,
        double Return10,
        double Return11)
    {
        public double ReturnForHorizon(int horizon) => horizon switch
        {
            9 => Return9,
            10 => Return10,
            11 => Return11,
            _ => double.NaN
        };
    }

    private sealed record ResearchStatistics(
        int Count,
        double Average,
        double Median,
        double WinRate,
        double ProfitFactor,
        double AverageWin,
        double AverageLoss,
        double Minimum,
        double Maximum,
        double WinRateLow,
        double WinRateHigh)
    {
        public static ResearchStatistics Empty { get; } = new(
            0, double.NaN, double.NaN, double.NaN, double.NaN,
            double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
    }

    #endregion

    #region Диагностика источников ETF в Wealth-Lab Debug Log

    /// <summary>
    /// Записывает в Debug Log две связанные части диагностики источников котировок.
    ///
    /// Первая часть описывает объект <paramref name="bars"/>, который Wealth-Lab уже передал
    /// стратегии как основную историю текущего запуска. Это принципиально важно: стратегия
    /// самостоятельно не выбирает основной торгуемый инструмент. Выбор производится в окне
    /// Backtest, а Initialize получает уже загруженную историю выбранного символа.
    ///
    /// Вторая часть вызывает построение подробной таблицы для полного исследуемого перечня
    /// рыночных, факторных, отраслевых и волатильностных ETF. Таблица
    /// исследует не только активный DataSet, но все DataSet, зарегистрированные в Wealth-Lab.
    /// Благодаря этому в журнал попадают как стандартные наборы провайдеров WealthData/Yahoo,
    /// так и пользовательские наборы из раздела My DataSets.
    /// </summary>
    /// <param name="bars">
    /// Основная синхронизирующая история, переданная Wealth-Lab текущему запуску стратегии.
    /// Если запуск выполнен на SPY, это одновременно и фактически используемая ценовая история
    /// SPY. Если запуск выполнен, например, на QQQ, метод честно сообщает, что SPY данным запуском
    /// в качестве основного инструмента не считывается.
    /// </param>
    private void LogInputHistorySource(BarHistory bars)
    {
        // Формируем человекочитаемое пояснение роли активной истории. Проверка выполняется без
        // учёта регистра, поскольку разные провайдеры или пользовательские DataSet теоретически
        // могут хранить тикер как SPY, Spy или spy, хотя обычно Wealth-Lab использует верхний регистр.
        string role = string.Equals(bars.Symbol, "SPY", StringComparison.OrdinalIgnoreCase)
            ? "SPY is the active history supplied by Wealth-Lab"
            : $"SPY is not read by this run; the active history is {bars.Symbol}";

        // Здесь собирается справочный перечень ВСЕХ зарегистрированных DataSet, в описании которых
        // присутствует активный символ. Это ещё не означает, что каждая из найденных копий реально
        // использовалась для текущего bars: фактический источник текущего запуска сообщает свойство
        // ExecutionDataSetName. Перечень нужен для выявления дубликатов одного тикера в разных
        // провайдерах и пользовательских наборах.
        string matchingDataSets = string.Join(
            "; ",
            WLHost.Instance.DataSets
                .Where(dataSet => dataSet.Symbols.Any(symbol =>
                    string.Equals(symbol, bars.Symbol, StringComparison.OrdinalIgnoreCase)))
                .Select(DescribeDataSet));

        // Фиксируем свойства уже полученной основной истории: символ, число баров, первую и
        // последнюю дату, имя DataSet исполнения и его роль. Эта строка отвечает на вопрос
        // «откуда стратегия получила торгуемый ряд», тогда как таблица ниже отвечает на вопрос
        // «где ещё в Wealth-Lab зарегистрированы копии интересующих нас символов».
        WriteToDebugLog(
            $"NASDAQ VXN DATA | Active price history | symbol={bars.Symbol}; bars={bars.Count}; " +
            $"dates={FormatHistoryDates(bars)}; execution DataSet={FormatValue(ExecutionDataSetName)}; " +
            $"role={role}; registered DataSets containing symbol=" +
            $"{(string.IsNullOrWhiteSpace(matchingDataSets) ? "none" : matchingDataSets)}.");

        // Таблица всегда строится для полного фиксированного набора символов, независимо от того,
        // какой инструмент выбран для Backtest. Поэтому один запуск позволяет сразу сравнить
        // доступность и свежесть полного заданного списка ETF во всех зарегистрированных
        // источниках. Порядок здесь одновременно является порядком групп в Debug Log.
        LogSymbolDataSetLocationsTable(
            "QQQ", "RSP", "SMH", "SPY", "SSO", "TQQQ", "VTV", "VXZ", "XSD",
            "XLB", "XLC", "XLE", "XLF", "XLI", "XLK", "XLP", "XLRE", "XLU", "XLV", "XLY");
    }

    /// <summary>
    /// Строит в Debug Log моноширинную таблицу размещения заданных символов по DataSet.
    /// Одна строка таблицы соответствует одной паре «символ — DataSet». Если один символ
    /// присутствует одновременно, например, в WealthData, Yahoo и My DataSets, для него будут
    /// напечатаны три отдельные строки.
    /// </summary>
    /// <param name="symbols">
    /// Список тикеров, которые необходимо проверить. Порядок параметров одновременно задаёт
    /// логический состав отчёта; строки внутри каждого тикера дополнительно сортируются по имени
    /// DataSet и QualifiedName для воспроизводимого вывода.
    /// </param>
    private void LogSymbolDataSetLocationsTable(params string[] symbols)
    {
        // WLHost.Instance.DataSets является актуальным реестром DataSet открытого Wealth-Lab.
        // Мы перебираем его отдельно для каждого тикера и проверяем коллекцию Symbols самого
        // DataSet. На этом этапе обращение за котировками ещё НЕ выполняется: определяется только,
        // какие наборы заявляют наличие данного символа в своём составе.
        List<(string Symbol, DataSet DataSet)> matches = symbols
            .SelectMany(symbol => WLHost.Instance.DataSets
                .Where(dataSet =>
                    !string.Equals(dataSet.Name, "SIN16_32", StringComparison.OrdinalIgnoreCase) &&
                    dataSet.Symbols.Any(candidate =>
                        string.Equals(candidate, symbol, StringComparison.OrdinalIgnoreCase)))
                .Select(dataSet => (Symbol: symbol, DataSet: dataSet)))
            .OrderBy(item => item.Symbol, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.DataSet.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.DataSet.QualifiedName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var loadedHistories = new List<LoadedDataSetHistory>();

        // Заголовок и ширина колонок фиксированы. Debug Log удобнее читать моноширинным шрифтом:
        // выравнивание сохраняет вертикальные границы даже при большом числе найденных DataSet.
        // Значение каждой колонки:
        //   Symbol         — проверяемый тикер;
        //   DataSet Name   — короткое имя набора, видимое пользователю;
        //   Qualified Name — квалифицированное имя, позволяющее отличить одноимённые наборы;
        //   Provider       — поставщик истории, например WealthData или Yahoo;
        //   Records        — реально загруженное число дневных баров из этого DataSet;
        //   Last Date      — дата последнего реально загруженного бара;
        //   Hidden         — скрыт ли DataSet в обычном интерфейсе Wealth-Lab;
        //   Status         — итог чтения либо сокращённый текст исключения.
        WriteToDebugLog(
            $"NASDAQ VXN DATA | {string.Join(" / ", symbols)} DataSet locations");
        WriteToDebugLog(
            $"{"Symbol",-7} | {"DataSet Name",-22} | {"Qualified Name",-32} | " +
            $"{"Provider",-16} | {"Records",8} | {"Last Date",-10} | Hidden | Status");
        WriteToDebugLog(new string('-', 132));

        foreach (string symbol in symbols)
        {
            // Выделяем строки только текущего тикера. Отдельная группировка нужна, чтобы даже
            // полностью отсутствующий символ получил собственную диагностическую строку.
            List<(string Symbol, DataSet DataSet)> symbolMatches = matches
                .Where(item => string.Equals(item.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (symbolMatches.Count == 0)
            {
                // Символ не объявлен ни в одном зарегистрированном DataSet. Важно отличать эту
                // ситуацию от ошибки загрузки: здесь Wealth-Lab даже не имеет подходящего источника,
                // поэтому запрос котировок не производится.
                WriteToDebugLog(
                    $"{symbol,-7} | {"<not found>",-22} | {"-",-32} | {"-",-16} | " +
                    $"{"-",8} | {"-",-10} | -      | not found");
                continue;
            }

            foreach ((string _, DataSet dataSet) in symbolMatches)
            {
                // Для каждой найденной пары выполняется отдельный прямой запрос истории именно
                // к данному DataSet. Благодаря DataRequestOptions результат не зависит от того,
                // какой набор выбран в окне текущего Backtest.
                DataSetHistorySummary summary = LoadDataSetHistorySummary(dataSet, symbol);
                if (summary.History is not null)
                    loadedHistories.Add(new LoadedDataSetHistory(symbol, dataSet, summary.History));

                // Длинные названия ограничиваются FitColumn только при печати. Само имя DataSet
                // и выбор источника не изменяются; сокращение служит исключительно выравниванию
                // таблицы в Debug Log.
                WriteToDebugLog(
                    $"{symbol,-7} | {FitColumn(dataSet.Name, 22),-22} | " +
                    $"{FitColumn(dataSet.QualifiedName, 32),-32} | " +
                    $"{FitColumn(dataSet.PreferredDataProviderName, 16),-16} | " +
                    $"{summary.RecordCount,8} | {summary.LastDate,-10} | " +
                    $"{(dataSet.IsHidden ? "yes" : "no"),-6} | {FitColumn(summary.Status, 24)}");
            }
        }

        // Контрольная строка показывает число DataSet, которые ОБЪЯВИЛИ каждый символ. Это не
        // обязательно число успешно загруженных историй: результат фактической загрузки виден
        // отдельно в колонке Status каждой строки.
        WriteToDebugLog(
            $"NASDAQ VXN DATA | DataSet table totals | " +
            $"{string.Join("; ", symbols.Select(symbol => $"{symbol}={matches.Count(item => string.Equals(item.Symbol, symbol, StringComparison.OrdinalIgnoreCase))}"))}.");

        // После инвентаризации используем уже загруженные истории повторно и строим вторую
        // таблицу — сравнение котировок разных DataSet. Повторных обращений к провайдерам здесь
        // нет: сравниваются те же объекты BarHistory, по которым выше показаны Records/Last Date.
        // По отдельному требованию сравнительная часть ограничена двумя рыночными ETF:
        // SPY представляет S&P 500, QQQ представляет Nasdaq 100. Остальные ETF остаются в
        // первой справочной таблице наличия данных, но не загромождают попарное сравнение,
        // назначение которого по-прежнему ограничено SPY и QQQ.
        LogHistoryComparisonTable(["SPY", "QQQ"], loadedHistories);
    }

    /// <summary>
    /// Выполняет симметричное попарное сравнение: каждый DataSet SPY сравнивается с каждым другим
    /// DataSet SPY, а каждый DataSet QQQ — с каждым другим DataSet QQQ. Единой базы здесь нет.
    /// Каждая уникальная неупорядоченная пара выводится ровно один раз.
    /// </summary>
    /// <param name="symbols">Тикеры в требуемом порядке вывода.</param>
    /// <param name="loadedHistories">
    /// Уже загруженные прямыми запросами истории вместе с их DataSet. Истории с ошибкой или
    /// нулевым числом баров сюда не попадают и, следовательно, не участвуют в сравнении цен.
    /// </param>
    private void LogHistoryComparisonTable(
        IEnumerable<string> symbols,
        IReadOnlyCollection<LoadedDataSetHistory> loadedHistories)
    {
        // Сюда собираются все наблюдения Close из всех попарных сравнений. После основной
        // сводной таблицы из них будут выбраны десять максимальных расхождений отдельно
        // для SPY и отдельно для QQQ.
        var closeDifferenceObservations = new List<CloseDifferenceObservation>();

        WriteToDebugLog("NASDAQ VXN DATA | Pairwise comparison | SPY each-to-each; QQQ each-to-each");
        WriteToDebugLog(
            $"{"Symbol",-6} | {"DataSet A",-25} | {"DataSet B",-25} | {"Window",6} | " +
            $"{"Date same",9} | {"Date diff",9} | {"Close>=1c",9} | {"OHLC>=1c",8} | " +
            $"{"Close>=5c",9} | {"OHLC>=5c",8} | {"Sum|Close|$",12} | {"Sum|OHLC|$",12} | Result");
        WriteToDebugLog(new string('-', 190));

        foreach (string symbol in symbols)
        {
            // Сортировка нужна только для стабильного порядка строк. Она не придаёт первому
            // источнику статуса базы: сравнение A/B полностью симметрично.
            List<LoadedDataSetHistory> histories = loadedHistories
                .Where(item =>
                    string.Equals(item.Symbol, symbol, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(item.DataSet.Name, "SIN16_32", StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.DataSet.QualifiedName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (histories.Count < 2)
            {
                WriteToDebugLog(
                    $"{symbol,-6} | {"<fewer than 2 histories>",-25} | {"-",-25} | {"-",6} | " +
                    $"{"-",9} | {"-",9} | {"-",9} | {"-",8} | {"-",9} | {"-",8} | " +
                    $"{"-",12} | {"-",12} | UNAVAILABLE");
                continue;
            }

            // Два вложенных индекса образуют все сочетания C(n,2): (0,1), (0,2), ...,
            // но никогда не создают обратный дубль (1,0) и не сравнивают источник сам с собой.
            for (int leftIndex = 0; leftIndex < histories.Count - 1; leftIndex++)
            {
                for (int rightIndex = leftIndex + 1; rightIndex < histories.Count; rightIndex++)
                {
                    LoadedDataSetHistory left = histories[leftIndex];
                    LoadedDataSetHistory right = histories[rightIndex];
                    PairHistoryComparison comparison = CompareHistoryPair(
                        left.History,
                        right.History,
                        252);
                    closeDifferenceObservations.AddRange(GetCloseDifferenceObservations(
                        symbol,
                        left,
                        right,
                        252));

                    WriteToDebugLog(
                        $"{symbol,-6} | {FitColumn(left.DataSet.QualifiedName, 25),-25} | " +
                        $"{FitColumn(right.DataSet.QualifiedName, 25),-25} | " +
                        $"{comparison.WindowBars,6} | {comparison.DateSameBars,9} | " +
                        $"{comparison.DateDifferenceBars,9} | " +
                        $"{comparison.CloseDifferenceBarsOneCent,9} | " +
                        $"{comparison.OhlcDifferenceBarsOneCent,8} | " +
                        $"{comparison.CloseDifferenceBarsFiveCents,9} | " +
                        $"{comparison.OhlcDifferenceBarsFiveCents,8} | " +
                        $"{comparison.AbsoluteCloseDifferenceSum,12:F2} | " +
                        $"{comparison.AbsoluteOhlcDifferenceSum,12:F2} | " +
                        $"{BuildComparisonVerdict(comparison, 252)}");
                }
            }
        }

        WriteToDebugLog(
            "NASDAQ VXN DATA | Pairwise rules | The last 252 bars of A are aligned by position with the last 252 bars of B; " +
            "Date same/diff explicitly count equal and unequal calendar dates by position; " +
            "prices are compared only when dates are equal; differences are counted from $0.01 and from $0.05; " +
            "Close is calculated separately in Close>=1c, Close>=5c and Sum|Close|$; " +
            "Sum|OHLC|$ independently sums absolute O/H/L/C differences; " +
            "SIN16_32 is excluded from pairwise comparison; " +
            "MATCH OHLC means all 252 dates and OHLC match; MATCH CLOSE means all dates and Close match.");

        LogTopCloseDifferences(symbols, closeDifferenceObservations, 10);
    }

    /// <summary>
    /// Выводит отдельную компактную таблицу крупнейших абсолютных расхождений Close.
    /// Рейтинг строится независимо для каждого тикера, поэтому большие значения SPY не могут
    /// вытеснить из отчёта десять крупнейших расхождений QQQ.
    /// </summary>
    private void LogTopCloseDifferences(
        IEnumerable<string> symbols,
        IReadOnlyCollection<CloseDifferenceObservation> observations,
        int topCount)
    {
        WriteToDebugLog(
            $"NASDAQ VXN DATA | Top {topCount} distinct-date absolute Close differences by symbol | " +
            "one row per date; last 252 bars; matching dates only; SIN16_32 excluded");
        WriteToDebugLog(
            $"{"Symbol",-6} | {"Rank",4} | {"Date",-10} | {"DataSet A",-25} | {"DataSet B",-25} | " +
            $"{"Close A",12} | {"Close B",12} | {"Abs diff",12}");
        WriteToDebugLog(new string('-', 132));

        foreach (string symbol in symbols)
        {
            List<CloseDifferenceObservation> top = observations
                .Where(item =>
                    string.Equals(item.Symbol, symbol, StringComparison.OrdinalIgnoreCase) &&
                    item.AbsoluteDifference > 0.0)
                // Один и тот же ценовой ряд может присутствовать в нескольких DataSet одного
                // провайдера. Поэтому одинаковое рыночное событие раньше занимало несколько мест
                // рейтинга. Группировка по дате оставляет для каждой торговой сессии только одну
                // строку — пару с максимальным абсолютным расхождением Close на этой дате.
                .GroupBy(item => item.Date)
                .Select(group => group
                    .OrderByDescending(item => item.AbsoluteDifference)
                    .ThenBy(item => item.DataSetA, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(item => item.DataSetB, StringComparer.OrdinalIgnoreCase)
                    .First())
                .OrderByDescending(item => item.AbsoluteDifference)
                .ThenByDescending(item => item.Date)
                .Take(topCount)
                .ToList();

            if (top.Count == 0)
            {
                WriteToDebugLog(
                    $"{symbol,-6} | {"-",4} | {"-",-10} | {"<no Close differences>",-25} | " +
                    $"{"-",-25} | {"-",12} | {"-",12} | {"0.0000",12}");
                continue;
            }

            for (int index = 0; index < top.Count; index++)
            {
                CloseDifferenceObservation item = top[index];
                WriteToDebugLog(
                    $"{symbol,-6} | {index + 1,4} | {item.Date:yyyy-MM-dd} | " +
                    $"{FitColumn(item.DataSetA, 25),-25} | {FitColumn(item.DataSetB, 25),-25} | " +
                    $"{item.CloseA,12:F4} | {item.CloseB,12:F4} | {item.AbsoluteDifference,12:F4}");
            }
        }
    }

    /// <summary>
    /// Возвращает наблюдения Close для одной пары на тех позициях последних 252 баров,
    /// где календарные даты A и B совпадают. Несовпавшие даты не смешиваются с ценовыми
    /// различиями и уже отражены отдельной колонкой Date diff основной таблицы.
    /// </summary>
    private static IEnumerable<CloseDifferenceObservation> GetCloseDifferenceObservations(
        string symbol,
        LoadedDataSetHistory left,
        LoadedDataSetHistory right,
        int requestedWindow)
    {
        int windowBars = Math.Min(
            requestedWindow,
            Math.Min(left.History.Count, right.History.Count));
        int leftStart = left.History.Count - windowBars;
        int rightStart = right.History.Count - windowBars;

        for (int offset = 0; offset < windowBars; offset++)
        {
            int leftIndex = leftStart + offset;
            int rightIndex = rightStart + offset;
            DateTime leftDate = left.History.DateTimes[leftIndex].Date;
            DateTime rightDate = right.History.DateTimes[rightIndex].Date;
            if (leftDate != rightDate)
                continue;

            double closeA = left.History.Close[leftIndex];
            double closeB = right.History.Close[rightIndex];
            double absoluteDifference = AbsolutePriceDifference(closeA, closeB);
            if (!double.IsFinite(absoluteDifference))
                continue;

            yield return new CloseDifferenceObservation(
                symbol,
                left.DataSet.QualifiedName,
                right.DataSet.QualifiedName,
                leftDate,
                closeA,
                closeB,
                absoluteDifference);
        }
    }

    /// <summary>
    /// Возвращает однозначный итог симметричного сравнения пары.
    /// </summary>
    private static string BuildComparisonVerdict(PairHistoryComparison comparison, int requestedWindow)
    {
        if (comparison.WindowBars < requestedWindow)
            return "INCOMPLETE";
        if (comparison.DateDifferenceBars > 0)
            return "DATE DIFFER";
        if (comparison.OhlcDifferenceBarsOneCent == 0)
            return "MATCH OHLC";
        if (comparison.CloseDifferenceBarsOneCent == 0)
            return "MATCH CLOSE";
        return "DIFFER";
    }

    /// <summary>
    /// Сопоставляет последние requestedWindow баров двух историй позиция к позиции. Сначала
    /// сравнивается календарная дата каждой позиции. Цены сравниваются только при одинаковой
    /// дате, поэтому строка отчёта отдельно и однозначно отвечает на два вопроса:
    /// совпадает ли торговый календарь и совпадают ли котировки на одинаковых датах.
    /// </summary>
    private static PairHistoryComparison CompareHistoryPair(
        BarHistory left,
        BarHistory right,
        int requestedWindow)
    {
        int windowBars = Math.Min(requestedWindow, Math.Min(left.Count, right.Count));
        int leftStart = left.Count - windowBars;
        int rightStart = right.Count - windowBars;
        int dateSameBars = 0;
        int dateDifferenceBars = 0;
        int closeDifferenceBarsOneCent = 0;
        int ohlcDifferenceBarsOneCent = 0;
        int closeDifferenceBarsFiveCents = 0;
        int ohlcDifferenceBarsFiveCents = 0;
        double absoluteCloseDifferenceSum = 0.0;
        double absoluteOhlcDifferenceSum = 0.0;

        for (int offset = 0; offset < windowBars; offset++)
        {
            int leftIndex = leftStart + offset;
            int rightIndex = rightStart + offset;
            if (left.DateTimes[leftIndex].Date != right.DateTimes[rightIndex].Date)
            {
                dateDifferenceBars++;
                continue;
            }

            dateSameBars++;

            double openDifference = AbsolutePriceDifference(left.Open[leftIndex], right.Open[rightIndex]);
            double highDifference = AbsolutePriceDifference(left.High[leftIndex], right.High[rightIndex]);
            double lowDifference = AbsolutePriceDifference(left.Low[leftIndex], right.Low[rightIndex]);
            double closeDifference = AbsolutePriceDifference(left.Close[leftIndex], right.Close[rightIndex]);

            absoluteCloseDifferenceSum += closeDifference;
            absoluteOhlcDifferenceSum += openDifference + highDifference + lowDifference + closeDifference;

            bool closeDiffersOneCent = DifferenceReachesThreshold(closeDifference, 0.01);
            bool closeDiffersFiveCents = DifferenceReachesThreshold(closeDifference, 0.05);
            bool anyOhlcDiffersOneCent =
                DifferenceReachesThreshold(openDifference, 0.01) ||
                DifferenceReachesThreshold(highDifference, 0.01) ||
                DifferenceReachesThreshold(lowDifference, 0.01) ||
                closeDiffersOneCent;
            bool anyOhlcDiffersFiveCents =
                DifferenceReachesThreshold(openDifference, 0.05) ||
                DifferenceReachesThreshold(highDifference, 0.05) ||
                DifferenceReachesThreshold(lowDifference, 0.05) ||
                closeDiffersFiveCents;

            if (closeDiffersOneCent)
                closeDifferenceBarsOneCent++;
            if (anyOhlcDiffersOneCent)
                ohlcDifferenceBarsOneCent++;
            if (closeDiffersFiveCents)
                closeDifferenceBarsFiveCents++;
            if (anyOhlcDiffersFiveCents)
                ohlcDifferenceBarsFiveCents++;
        }

        return new PairHistoryComparison(
            windowBars,
            dateSameBars,
            dateDifferenceBars,
            closeDifferenceBarsOneCent,
            ohlcDifferenceBarsOneCent,
            closeDifferenceBarsFiveCents,
            ohlcDifferenceBarsFiveCents,
            absoluteCloseDifferenceSum,
            absoluteOhlcDifferenceSum);
    }

    /// <summary>
    /// Возвращает абсолютную величину расхождения двух цен. Для равных не-конечных значений
    /// возвращается ноль; несовпадающее не-конечное значение даёт бесконечность и тем самым
    /// гарантированно попадает в оба пороговых счётчика.
    /// </summary>
    private static double AbsolutePriceDifference(double left, double right)
    {
        if (!double.IsFinite(left) || !double.IsFinite(right))
            return left.Equals(right) ? 0.0 : double.PositiveInfinity;

        return Math.Abs(left - right);
    }

    /// <summary>
    /// Проверяет достижение заданного денежного порога с минимальной компенсацией двоичного
    /// представления десятичных значений 0.01 и 0.05 типом double.
    /// </summary>
    private static bool DifferenceReachesThreshold(double absoluteDifference, double threshold)
    {
        const double floatingPointBoundaryTolerance = 1e-10;
        return absoluteDifference >= threshold - floatingPointBoundaryTolerance;
    }

    /// <summary>
    /// Загружает полную доступную дневную историю одного символа строго из указанного DataSet
    /// и превращает результат в компактное описание для одной строки диагностической таблицы.
    /// </summary>
    /// <remarks>
    /// Здесь намеренно используется WLHost.Instance.GetHistory, а не стратегический
    /// GetHistory(bars, symbol). Стратегический вариант синхронизирует внешний ряд с периодом
    /// основной истории Backtest и поэтому мог бы показать не реальное количество записей
    /// DataSet, а только число дат, попавших в текущий тест. Прямой запрос с DataRequestOptions
    /// привязывает чтение к конкретному DataSet и позволяет оценить его фактическую глубину и
    /// свежесть.
    /// </remarks>
    private static DataSetHistorySummary LoadDataSetHistorySummary(DataSet dataSet, string symbol)
    {
        try
        {
            // Запрашиваем дневной масштаб от 1900-01-01. Эта дата заведомо предшествует началу
            // торгов перечисленных ETF, поэтому охватывает всю существующую историю
            // проверяемых инструментов.
            // Верхняя граница установлена на начало следующего календарного дня: так сегодняшний
            // завершённый бар не будет потерян из-за трактовки конечной границы провайдером.
            // Параметр maxBars равен 0, то есть искусственное ограничение числа возвращаемых баров
            // не задаётся.
            BarHistory? history = WLHost.Instance.GetHistory(
                symbol,
                HistoryScale.Daily,
                new DateTime(1900, 1, 1),
                DateTime.Today.AddDays(1),
                0,
                new DataRequestOptions { DataSet = dataSet });

            // Некоторые провайдеры вместо исключения возвращают null или пустую историю. Для
            // пользователя это отдельный корректно распознаваемый результат: DataSet объявляет
            // символ, но фактических дневных записей получить не удалось.
            if (history is null || history.Count == 0)
                return new DataSetHistorySummary("0", "-", "empty history", null);

            // Count берётся непосредственно из загруженного BarHistory. Последняя дата — дата
            // последнего элемента DateTimes, поскольку Wealth-Lab хранит бары хронологически.
            // Формат yyyy-MM-dd выбран для однозначности и правильной визуальной сортировки дат.
            return new DataSetHistorySummary(
                history.Count.ToString(),
                history.DateTimes[^1].ToString("yyyy-MM-dd"),
                "loaded",
                history);
        }
        catch (Exception exception)
        {
            // Ошибка одного провайдера не должна прерывать инициализацию торговой стратегии и
            // скрывать остальные источники. Поэтому исключение преобразуется в диагностические
            // значения ERR / «-» и текст статуса. В таблице сразу видно, какой именно DataSet
            // оказался недоступен и какой тип ошибки вернул Wealth-Lab или поставщик данных.
            return new DataSetHistorySummary(
                "ERR",
                "-",
                $"{exception.GetType().Name}: {exception.Message}",
                null);
        }
    }

    /// <summary>
    /// Подготавливает текст для фиксированной колонки Debug Log: заменяет пустое значение
    /// на явную метку и при необходимости сокращает длинную строку с многоточием.
    /// Метод влияет только на представление отчёта и никогда не изменяет реальные имена DataSet.
    /// </summary>
    private static string FitColumn(string? value, int width)
    {
        string text = string.IsNullOrWhiteSpace(value) ? "<empty>" : value.Trim();
        return text.Length <= width ? text : text[..(width - 3)] + "...";
    }

    /// <summary>
    /// Внутренний неизменяемый результат одного запроса истории для строки таблицы.
    /// Строковый тип RecordCount выбран намеренно: кроме числа колонка должна уметь показывать
    /// специальное значение ERR, когда поставщик завершил запрос исключением.
    /// </summary>
    private sealed record DataSetHistorySummary(
        string RecordCount,
        string LastDate,
        string Status,
        BarHistory? History);

    /// <summary>Связывает загруженную историю с тикером и точным DataSet-источником.</summary>
    private sealed record LoadedDataSetHistory(string Symbol, DataSet DataSet, BarHistory History);

    /// <summary>Числовой результат попарного сравнения двух историй за последние сессии.</summary>
    private sealed record PairHistoryComparison(
        int WindowBars,
        int DateSameBars,
        int DateDifferenceBars,
        int CloseDifferenceBarsOneCent,
        int OhlcDifferenceBarsOneCent,
        int CloseDifferenceBarsFiveCents,
        int OhlcDifferenceBarsFiveCents,
        double AbsoluteCloseDifferenceSum,
        double AbsoluteOhlcDifferenceSum);

    /// <summary>Одна строка исходных данных для рейтинга максимальных расхождений Close.</summary>
    private sealed record CloseDifferenceObservation(
        string Symbol,
        string DataSetA,
        string DataSetB,
        DateTime Date,
        double CloseA,
        double CloseB,
        double AbsoluteDifference);

    #endregion

    private static string DescribeDataSet(DataSet dataSet)
    {
        return $"name='{dataSet.Name}', qualified='{dataSet.QualifiedName}', " +
               $"provider='{dataSet.PreferredDataProviderName}', hidden={dataSet.IsHidden}";
    }

    private static string FormatHistoryDates(BarHistory history)
    {
        return history.Count == 0
            ? "empty"
            : $"{history.DateTimes[0]:yyyy-MM-dd}..{history.DateTimes[^1]:yyyy-MM-dd}";
    }

    private static string FormatValue(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? "<not specified>" : $"'{value}'";
    }

}
