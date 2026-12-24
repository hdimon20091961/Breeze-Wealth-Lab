using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using WealthLab.AdvancedSmoothers;
using WealthLab.Backtest;
using WealthLab.Core;
using WealthLab.Indicators;
using WealthLab.TASC;

namespace BreezeHoldPosition.Strategies;

/// <summary>
/// Standalone Wealth-Lab 8 strategy for SVXY. The position is controlled only
/// by the selected GPU-ZZ1/ZZ2/ZZ3 ensemble calculated from SPY inputs. The current
/// Contango New score exported by Daily Breeze is displayed for diagnosis and
/// never changes the selected ZZ order. Position size is delegated to Wealth-Lab.
/// </summary>
public sealed class SVXY_contango : UserStrategyBase
{
    public const string DefaultDataDirectory = @"D:\fear_greed_close";
    public const string DefaultZzPackageRoot = @"D:\TorchSharp4GPU";

    private const double ZzEntryThresholdPercent = 50.0;

    private readonly Dictionary<DateTime, double> _contangoNewScoreByDate = new();
    private readonly Dictionary<DateTime, int> _spyIndexByDate = new();
    private TimeSeries _positionSeries = null!;
    private TimeSeries _chandelierStopSeries = null!;
    private BarHistory _spyBars = null!;
    private readonly Dictionary<DateTime, bool> _zzPositionByDate = new();
    private double _chandelierStopPercent;
    private double _contangoBuyThreshold;
    private int _chandelierReentryDelayBars;
    private int _contangoMinimumHoldDays;
    private int _chandelierSource;
    private int _zzSystem;
    private int _lastChandelierExitBar = int.MinValue;

    public override string StrategyName => "SVXY_contango";

    public override string Description =>
        "Trades one long SVXY position from the selected GPU-ZZ1/ZZ2/ZZ3 ensemble: " +
        "ensemble >= 50% means 1 (hold), below 50% means 0 (flat). The ensemble " +
        "is calculated from SPY and its original input histories. A sufficiently " +
        "negative Daily Breeze Contango New CurveRegimeScore can trigger a new " +
        "contrarian purchase while the strategy is flat.";

    public SVXY_contango()
    {
        AddParameter("Chandelier Stop, %", ParameterType.Double, 3.75, 3.0, 12.0, 0.5);
        AddParameter("ZZ System (1=ZZ1, 2=ZZ2, 3=ZZ3)", ParameterType.Int32, 3, 1, 3, 1);
        AddParameter("Chandelier Source (1=SVXY, 2=SPY)", ParameterType.Int32, 1, 1, 2, 1);
        AddParameter("Contango New Buy Below", ParameterType.Double, -0.60, -1.0, 0.0, 0.05);
        AddParameter("Chandelier Re-entry Delay, days", ParameterType.Int32, 1, 0, 3, 1);
        AddParameter("Contango Buy Minimum Hold, days", ParameterType.Int32, 0, 0, 4, 1);
        StartIndex = 0;
    }

    public override void Initialize(BarHistory bars)
    {
        _chandelierStopPercent = Parameters[0].AsDouble;
        _zzSystem = Parameters[1].AsInt;
        _chandelierSource = Parameters[2].AsInt;
        _contangoBuyThreshold = Parameters[3].AsDouble;
        _chandelierReentryDelayBars = Parameters[4].AsInt;
        _contangoMinimumHoldDays = Parameters[5].AsInt;
        _lastChandelierExitBar = int.MinValue;

        if (_zzSystem is < 1 or > 3)
            throw new InvalidOperationException($"ZZ System must be 1, 2 or 3; received {_zzSystem}.");
        if (_chandelierSource is < 1 or > 2)
            throw new InvalidOperationException(
                $"Chandelier Source must be 1 (SVXY) or 2 (SPY); received {_chandelierSource}.");
        if (_chandelierReentryDelayBars is < 0 or > 3)
            throw new InvalidOperationException(
                $"Chandelier re-entry delay must be from 0 to 3; received {_chandelierReentryDelayBars}.");
        if (_contangoMinimumHoldDays is < 0 or > 4)
            throw new InvalidOperationException(
                $"Contango minimum hold must be from 0 to 4; received {_contangoMinimumHoldDays}.");

        string zzName = $"ZZ{_zzSystem}";
        string packageDirectory = Path.Combine(
            DefaultZzPackageRoot,
            $"trading_package_Jordan_{zzName}");

        if (!string.Equals(bars.Symbol, "SVXY", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"SVXY_contango must be executed on SVXY. {zzName} inputs are loaded internally from SPY.");
        }

        _spyBars = GetHistory(bars, "SPY");
        if (_spyBars.Count == 0)
            throw new InvalidOperationException($"SPY history is unavailable for the {zzName} calculation.");

        _spyIndexByDate.Clear();
        for (int spyIndex = 0; spyIndex < _spyBars.Count; spyIndex++)
            _spyIndexByDate[_spyBars.DateTimes[spyIndex].Date] = spyIndex;

        ZzInferenceResult zz = ZzInferenceEngine.Calculate(
            _spyBars,
            packageDirectory,
            _zzSystem,
            CancellationToken.None);

        LoadCurveContexts(Path.Combine(
            DefaultDataDirectory,
            "Breeze",
            "contango_market_state.csv"));

        var zzByDate = zz.Points.ToDictionary(point => point.Date, point => point.EnsemblePercent);
        _zzPositionByDate.Clear();

        _positionSeries = new TimeSeries(bars.DateTimes, false);
        foreach (DateTime date in bars.DateTimes)
        {
            bool isLong = zzByDate.TryGetValue(date.Date, out double ensemblePercent) &&
                          ensemblePercent >= ZzEntryThresholdPercent;
            _zzPositionByDate[date.Date] = isLong;
            _positionSeries.Add(isLong ? 1.0 : 0.0);
        }

        string pane = $"{zzName} Position 0-1";
        PlotTimeSeries(
            _positionSeries,
            $"GPU-{zzName} position (0/1)",
            pane,
            WLColor.Blue,
            PlotStyle.Line);
        DrawHorzLine(0.0, WLColor.Gray, 1, LineStyle.Dotted, pane, false);
        DrawHorzLine(0.5, WLColor.Gray, 1, LineStyle.Dashed, pane, false);
        DrawHorzLine(1.0, WLColor.Gray, 1, LineStyle.Dotted, pane, false);
        SetPaneMinMax(pane, 0.0, 1.0);
        SetPaneDrawingOptions(pane, 25);

        _chandelierStopSeries = new TimeSeries(bars.DateTimes, double.NaN);
        string chandelierPane = _chandelierSource == 1 ? "Price" : "SPY Chandelier";
        if (_chandelierSource == 2)
        {
            var spyCloseSeries = new TimeSeries(bars.DateTimes, false);
            foreach (DateTime date in bars.DateTimes)
            {
                spyCloseSeries.Add(_spyIndexByDate.TryGetValue(date.Date, out int spyIndex)
                    ? _spyBars.Close[spyIndex]
                    : double.NaN);
            }
            PlotTimeSeries(
                spyCloseSeries,
                "SPY Close",
                chandelierPane,
                WLColor.Gray,
                PlotStyle.Line);
            SetPaneDrawingOptions(chandelierPane, 30);
        }
        PlotTimeSeries(
            _chandelierStopSeries,
            _chandelierSource == 1 ? "SVXY Chandelier Stop" : "SPY Chandelier Stop",
            chandelierPane,
            WLColor.Red,
            PlotStyle.Dots);

        PlotContangoNewScore(bars);

        WriteToDebugLog(
            $"SVXY_contango: GPU-{zzName} models={zz.ModelCount}; threshold={ZzEntryThresholdPercent:F0}%; " +
            $"signal inputs=SPY; traded symbol={bars.Symbol}; package={packageDirectory}; " +
            $"chandelier={_chandelierStopPercent:F2}% on {(_chandelierSource == 1 ? "SVXY" : "SPY")}; " +
            $"Contango New buy below {_contangoBuyThreshold:F2}; " +
            $"re-entry delay={_chandelierReentryDelayBars} day(s). " +
            $"Contango minimum hold={_contangoMinimumHoldDays} day(s). " +
            "Contango New is an entry trigger only. Orders execute next open; " +
            "quantity is controlled by Wealth-Lab Position Size." +
            (string.IsNullOrWhiteSpace(zz.Warning) ? string.Empty : $" Warning: {zz.Warning}"));
    }

    public override void Execute(BarHistory bars, int idx)
    {
        MarkContangoEntry(bars, idx);

        if (MarkChandelierExecution(bars, idx))
            _lastChandelierExitBar = idx;

        bool zzLong = _zzPositionByDate.TryGetValue(bars.DateTimes[idx].Date, out bool value) && value;
        bool contangoBuy = _contangoNewScoreByDate.TryGetValue(
            bars.DateTimes[idx].Date,
            out double contangoScore) &&
            contangoScore < _contangoBuyThreshold;
        Position? openPosition = FindOpenPositionAllSymbols(
            bars.Symbol,
            PositionType.Long);
        bool hasLongPosition = openPosition != null;
        bool contangoHoldActive = IsContangoMinimumHoldActive(openPosition, idx);

        if (!hasLongPosition && !IsChandelierReentryBlocked(idx))
        {
            if (contangoBuy)
            {
                PlaceTrade(
                    bars,
                    TransactionType.Buy,
                    OrderType.Market,
                    0,
                    $"Contango New {contangoScore:F4} < {_contangoBuyThreshold:F2}: enter long SVXY");
            }
            else if (zzLong)
            {
                PlaceTrade(
                    bars,
                    TransactionType.Buy,
                    OrderType.Market,
                    0,
                    $"GPU-ZZ{_zzSystem} 0->1: enter long SVXY");
            }
        }
        else if (!zzLong && hasLongPosition && !contangoHoldActive)
        {
            ClosePosition(
                openPosition!,
                OrderType.Market,
                0,
                $"GPU-ZZ{_zzSystem} 1->0: exit SVXY");
        }

        UpdateChandelierStop(bars, idx, zzLong && !contangoHoldActive);
    }

    private bool IsContangoMinimumHoldActive(Position? position, int idx)
    {
        if (position is null || _contangoMinimumHoldDays == 0)
            return false;

        bool enteredByContango = (position.EntrySignalName ?? string.Empty).StartsWith(
            "Contango New",
            StringComparison.Ordinal);
        return enteredByContango && idx - position.EntryBar < _contangoMinimumHoldDays;
    }

    private void MarkContangoEntry(BarHistory bars, int idx)
    {
        bool entered = OpenPositions.Any(position =>
            !position.NSF &&
            position.EntryBar == idx &&
            (position.EntrySignalName ?? string.Empty).StartsWith(
                "Contango New",
                StringComparison.Ordinal));

        if (entered)
            SetBackgroundColorAllPanes(bars, idx, WLColor.FromArgb(96, WLColor.Green));
    }

    private void UpdateChandelierStop(BarHistory bars, int idx, bool placeOrder)
    {
        _chandelierStopSeries[idx] = double.NaN;

        Position? position = OpenPositions
            .Where(openPosition => !openPosition.NSF &&
                                   openPosition.PositionType == PositionType.Long &&
                                   string.Equals(openPosition.Symbol, bars.Symbol, StringComparison.OrdinalIgnoreCase))
            .OrderBy(openPosition => openPosition.EntryBar)
            .FirstOrDefault();
        if (position is null)
            return;

        if (_chandelierSource == 2)
            UpdateSpyChandelier(bars, idx, position, placeOrder);
        else
            UpdateSvxyChandelier(bars, idx, position, placeOrder);
    }

    private void UpdateSvxyChandelier(
        BarHistory bars,
        int idx,
        Position position,
        bool placeOrder)
    {

        int firstBar = Math.Max(0, position.EntryBar);
        if (firstBar > idx)
            return;

        double highestHigh = bars.High[firstBar];
        for (int bar = firstBar + 1; bar <= idx; bar++)
            highestHigh = Math.Max(highestHigh, bars.High[bar]);

        double stopPrice = highestHigh * (1.0 - _chandelierStopPercent / 100.0);
        _chandelierStopSeries[idx] = stopPrice;

        // The stop calculated after bar idx is active on the next session.
        // Wealth-Lab fills a gap below the stop at the actual opening price.
        if (placeOrder)
        {
            ClosePosition(
                position,
                OrderType.Stop,
                stopPrice,
                $"Chandelier SVXY {_chandelierStopPercent:F2}%: High {highestHigh:F2}, Stop {stopPrice:F2}");
        }
    }

    private void UpdateSpyChandelier(
        BarHistory bars,
        int idx,
        Position position,
        bool placeOrder)
    {
        if (!_spyIndexByDate.TryGetValue(bars.DateTimes[idx].Date, out int currentSpyBar))
            return;

        int entryBar = Math.Max(0, position.EntryBar);
        if (entryBar >= bars.Count)
            return;

        DateTime entryDate = bars.DateTimes[entryBar].Date;
        int firstSpyBar = currentSpyBar;
        while (firstSpyBar > 0 && _spyBars.DateTimes[firstSpyBar - 1].Date >= entryDate)
            firstSpyBar--;
        if (_spyBars.DateTimes[firstSpyBar].Date < entryDate)
            firstSpyBar++;
        if (firstSpyBar > currentSpyBar)
            return;

        double highestHigh = _spyBars.High[firstSpyBar];
        for (int bar = firstSpyBar + 1; bar < currentSpyBar; bar++)
            highestHigh = Math.Max(highestHigh, _spyBars.High[bar]);

        // Today's SPY bar is tested against the level known after yesterday.
        // A hit is only a signal; the actual position closed is SVXY, by market.
        if (placeOrder && currentSpyBar > firstSpyBar)
        {
            double activeStop = highestHigh * (1.0 - _chandelierStopPercent / 100.0);
            if (_spyBars.Low[currentSpyBar] <= activeStop)
            {
                _chandelierStopSeries[idx] = activeStop;
                ClosePosition(
                    position,
                    OrderType.Market,
                    0,
                    $"Chandelier SPY {_chandelierStopPercent:F2}%: Low {_spyBars.Low[currentSpyBar]:F2}, " +
                    $"Stop {activeStop:F2}");
                return;
            }
        }

        highestHigh = Math.Max(highestHigh, _spyBars.High[currentSpyBar]);
        _chandelierStopSeries[idx] = highestHigh * (1.0 - _chandelierStopPercent / 100.0);
    }

    private bool IsChandelierReentryBlocked(int idx)
    {
        if (_lastChandelierExitBar == int.MinValue)
            return false;

        // A buy submitted on idx executes on idx+1. The selected number of
        // complete trading sessions must pass before another buy is submitted.
        return idx - _lastChandelierExitBar < _chandelierReentryDelayBars;
    }

    private bool MarkChandelierExecution(BarHistory bars, int idx)
    {
        bool stopExecuted = GetPositions(false).Any(position =>
            !position.IsOpen &&
            !position.NSF &&
            position.ExitBar == idx &&
            (position.ExitSignalName ?? string.Empty).StartsWith(
                "Chandelier",
                StringComparison.Ordinal));

        if (stopExecuted)
            SetBackgroundColorAllPanes(bars, idx, WLColor.FromArgb(96, WLColor.Red));

        return stopExecuted;
    }

    private void PlotContangoNewScore(BarHistory bars)
    {
        const string pane = "Contango New numeric";
        var scoreSeries = new TimeSeries(bars.DateTimes, false);
        foreach (DateTime date in bars.DateTimes)
        {
            scoreSeries.Add(_contangoNewScoreByDate.TryGetValue(date.Date, out double score)
                ? score
                : double.NaN);
        }

        PlotTimeSeries(
            scoreSeries,
            "Contango New — CurveRegimeScore",
            pane,
            WLColor.Blue,
            PlotStyle.Line);
        DrawHorzLine(-0.60, WLColor.Gray, 1, LineStyle.Dotted, pane, false);
        DrawHorzLine(-0.18, WLColor.Gray, 1, LineStyle.Dashed, pane, false);
        DrawHorzLine(0.00, WLColor.Gray, 1, LineStyle.Solid, pane, false);
        DrawHorzLine(0.18, WLColor.Gray, 1, LineStyle.Dashed, pane, false);
        DrawHorzLine(0.60, WLColor.Gray, 1, LineStyle.Dotted, pane, false);
        DrawHorzLine(_contangoBuyThreshold, WLColor.Green, 2, LineStyle.Dashed, pane, false);
        SetPaneMinMax(pane, -1.0, 1.0);
        SetPaneDrawingOptions(pane, 25);
    }

    private void LoadCurveContexts(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException("Contango state export was not found.", path);

        _contangoNewScoreByDate.Clear();
        int lineNumber = 0;
        int dateColumn = -1;
        int scoreColumn = -1;
        foreach (string line in File.ReadLines(path))
        {
            lineNumber++;
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] columns = line.Split(',');
            if (lineNumber == 1)
            {
                dateColumn = Array.FindIndex(columns, column =>
                    string.Equals(column.Trim(), "Date", StringComparison.OrdinalIgnoreCase));
                scoreColumn = Array.FindIndex(columns, column =>
                    string.Equals(column.Trim(), "CurveRegimeScore", StringComparison.OrdinalIgnoreCase));
                if (dateColumn < 0 || scoreColumn < 0)
                    throw new FormatException("Contango export has no Date or CurveRegimeScore column.");
                continue;
            }

            if (columns.Length <= Math.Max(dateColumn, scoreColumn) ||
                !DateTime.TryParseExact(columns[dateColumn].Trim(), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date))
                throw new FormatException($"Invalid contango context row {lineNumber}.");

            if (!double.TryParse(columns[scoreColumn].Trim(), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double score))
                throw new FormatException($"Invalid CurveRegimeScore in contango row {lineNumber}.");

            _contangoNewScoreByDate[date.Date] = score;
        }
    }

    private sealed record ZzPoint(DateTime Date, double EnsemblePercent);

    private sealed record ZzInferenceResult(
        IReadOnlyList<ZzPoint> Points,
        int ModelCount,
        string Warning);

    /// <summary>
    /// Self-contained read-only inference for the selected GPU-ZZ JBIN package.
    /// The implementation mirrors the Daily Breeze calculation but deliberately
    /// contains no Rules1/Rules2, position sizing or contango decisions.
    /// </summary>
    private sealed class ZzInferenceEngine : UserStrategyBase
    {
        private static readonly string[] FeatureNames =
        [
            "model_cnn_fear_greed", "risk_measure", "model_panic_euphoria", "myRSI_rep",
            "trendScore", "aroonUp", "aroonDown", "dIMinus", "dIPlus",
            "correlationAngle_rep", "correlationTrend", "hurst", "cmf", "decibel",
            "jocker", "marketBreadth"
        ];

        private readonly Dictionary<string, FeatureSet> _featureCache =
            new(StringComparer.Ordinal);

        public override void Initialize(BarHistory bars) { }
        public override void Execute(BarHistory bars, int idx) { }

        public static ZzInferenceResult Calculate(
            BarHistory spy,
            string packagePath,
            int calculationMethod,
            CancellationToken cancellationToken)
        {
            return new ZzInferenceEngine().CalculatePackage(
                spy,
                packagePath,
                calculationMethod,
                cancellationToken);
        }

        private ZzInferenceResult CalculatePackage(
            BarHistory bars,
            string packagePath,
            int calculationMethod,
            CancellationToken cancellationToken)
        {
            if (!Directory.Exists(packagePath))
                throw new DirectoryNotFoundException($"ZZ{calculationMethod} package was not found: {packagePath}");

            string[] modelFiles = Directory.GetFiles(packagePath, "*.jbin");
            Array.Sort(modelFiles, StringComparer.OrdinalIgnoreCase);
            if (modelFiles.Length == 0)
                throw new InvalidOperationException($"No JBIN models were found in {packagePath}.");

            var models = new List<ModelForecast>(modelFiles.Length);
            var failures = new List<string>();
            string defaults = Path.Combine(
                Path.GetDirectoryName(packagePath) ?? packagePath,
                "system_param.ini");

            foreach (string modelFile in modelFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    ModelParameters? parameters = LoadParameters(
                        Path.ChangeExtension(modelFile, ".ini"),
                        defaults);
                    if (parameters is null || parameters.CalculationMethod != calculationMethod)
                        continue;

                    FeatureSet features = GetFeatures(bars, parameters);
                    double[] values = RunModel(
                        modelFile,
                        bars.Count,
                        features,
                        parameters,
                        cancellationToken);
                    models.Add(new ModelForecast(features.StartIndex, values));
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    failures.Add($"{Path.GetFileName(modelFile)}: {exception.Message}");
                }
            }

            if (models.Count == 0)
            {
                throw new InvalidOperationException(
                    $"The ZZ{calculationMethod} package contains no usable " +
                    $"CalculationMethod={calculationMethod} models." +
                    (failures.Count == 0 ? string.Empty : $" First error: {failures[0]}"));
            }

            var points = new List<ZzPoint>(bars.Count);
            for (int bar = 0; bar < bars.Count; bar++)
            {
                double sum = 0.0;
                foreach (ModelForecast model in models)
                    sum += model.Values[bar];
                points.Add(new ZzPoint(
                    bars.DateTimes[bar].Date,
                    100.0 * sum / models.Count));
            }

            string warning = failures.Count == 0
                ? string.Empty
                : $"skipped models: {failures.Count}; first error: {failures[0]}";
            return new ZzInferenceResult(points, models.Count, warning);
        }

        private FeatureSet GetFeatures(BarHistory bars, ModelParameters parameters)
        {
            string key = string.Join('|',
                parameters.InputGradations,
                parameters.ValidationWithoutGradation,
                parameters.X4,
                parameters.X4Smooth,
                parameters.X6,
                parameters.X6Down,
                parameters.X7,
                parameters.X7Plus,
                parameters.X8,
                parameters.X9,
                parameters.X10,
                parameters.X11,
                parameters.X12,
                parameters.X13,
                parameters.X13HiLoPeriod,
                parameters.X13Mode,
                parameters.X14,
                parameters.X14MaPeriod);
            if (_featureCache.TryGetValue(key, out FeatureSet? cached))
                return cached;

            var map = new Dictionary<string, TimeSeries>(StringComparer.OrdinalIgnoreCase);
            var starts = new List<int>();

            BarHistory fear = GetHistory(bars, "MODEL_CNN_FEAR_GREED");
            BarHistory risk = GetHistory(bars, "RISK_MEASURE");
            BarHistory panic = GetHistory(bars, "MODEL_PANIC_EUPHORIA_DAY");
            map["model_cnn_fear_greed"] = (SMA.Series(fear.Close, 1) - 50) / 50;
            map["risk_measure"] = (SMA.Series(risk.Close, 1) - 50) / 50;
            map["model_panic_euphoria"] = SMA.Series(panic.Close, 1) - 0.5;

            var myRsi = new MyRSI_rep(bars.Close, parameters.X4, parameters.X4Smooth);
            starts.Add(myRsi.FirstValidIndex);
            map["myRSI_rep"] = myRsi;

            var trend = new TrendScore(bars);
            starts.Add(trend.FirstValidIndex);
            map["trendScore"] = trend * 0.1;

            var aroonUp = new AroonUp(bars.Close, parameters.X6);
            starts.Add(aroonUp.FirstValidIndex);
            map["aroonUp"] = (-50 + aroonUp) / 50;

            var aroonDown = new AroonDown(bars.Close, parameters.X6Down);
            starts.Add(aroonDown.FirstValidIndex);
            map["aroonDown"] = (-50 + aroonDown) / 50;

            map["dIMinus"] = Agc((-30 + new DIMinus(bars, parameters.X7)) / 30);
            map["dIPlus"] = Agc((-25 + new DIPlus(bars, parameters.X7Plus)) / 30);

            var angle = new CorrelationAngle_rep(bars.Close, parameters.X8);
            starts.Add(angle.FirstValidIndex);
            map["correlationAngle_rep"] = angle / 180;

            var correlation = new CorrelationTrend(bars.Close, parameters.X9);
            starts.Add(correlation.FirstValidIndex);
            map["correlationTrend"] = Agc(correlation, correlation.FirstValidIndex);

            var hurst = new EhlersInverseFisherTransform_gpt(
                new Hurst(bars.Close, parameters.X10), 3, 1);
            map["hurst"] = 7 * (hurst - 0.6);

            var cmf = new EhlersInverseFisherTransform_gpt(
                new CMF(bars, parameters.X11), 3, 10);
            starts.Add(cmf.FirstValidIndex);
            map["cmf"] = cmf - 0.1;

            var decibel = new EhlersInverseFisherTransform_gpt(
                new Decibel(bars.Close, parameters.X12), 8, 0.1);
            starts.Add(decibel.FirstValidIndex);
            map["decibel"] = decibel + 0.55;

            map["jocker"] = BuildJocker(bars, parameters);
            map["marketBreadth"] = BuildMarketBreadth(bars, parameters);

            if (parameters.InputGradations > 0)
            {
                foreach (string name in FeatureNames)
                {
                    map[name] = Quantize(
                        bars,
                        map[name],
                        parameters.InputGradations,
                        parameters.ValidationWithoutGradation);
                }
            }

            ValidateLatestFeatures(bars, map);
            cached = new FeatureSet(map, Math.Max(175, starts.DefaultIfEmpty(175).Max()));
            _featureCache[key] = cached;
            return cached;
        }

        private static void ValidateLatestFeatures(
            BarHistory bars,
            IReadOnlyDictionary<string, TimeSeries> map)
        {
            if (bars.Count == 0)
                throw new InvalidOperationException("SPY history is empty.");

            int latest = bars.Count - 1;
            foreach (string name in FeatureNames)
            {
                if (!map.TryGetValue(name, out TimeSeries? series) ||
                    latest >= series.Count ||
                    !double.IsFinite(series[latest]))
                {
                    throw new InvalidOperationException(
                        $"ZZ input {name} is unavailable on SPY {bars.DateTimes[latest]:yyyy-MM-dd}.");
                }
            }
        }

        private TimeSeries BuildJocker(BarHistory bars, ModelParameters parameters)
        {
            BarHistory highs = GetHistory(bars, "$NASDAQ_NEWHI");
            BarHistory lows = GetHistory(bars, "$NASDAQ_NEWLO");
            var raw = new TimeSeries(bars.DateTimes, 0.0);

            for (int bar = 0; bar < bars.Count; bar++)
            {
                double sumHigh = 0.0;
                double sumLow = 0.0;
                for (int offset = 0;
                     offset < parameters.X13HiLoPeriod && offset <= bar;
                     offset++)
                {
                    sumHigh += highs.Close[bar - offset];
                    sumLow += lows.Close[bar - offset];
                }

                double sum = sumHigh + sumLow;
                raw[bar] = sum <= 0.0
                    ? 0.0
                    : parameters.X13Mode == 0
                        ? (sumHigh - sumLow) / sum
                        : Math.Clamp(
                            4.0 * (Math.Sqrt(Math.Max(0.0, sumHigh * sumLow)) / sum - 0.25),
                            -1.0,
                            1.0);
            }

            return EMA.Series(raw, parameters.X13);
        }

        private TimeSeries BuildMarketBreadth(BarHistory bars, ModelParameters parameters)
        {
            string[] symbols = ["SPY", "XLV", "XLU", "XLE", "XLP"];
            var inputs = new List<(TimeSeries Close, TimeSeries Vwma)>();
            foreach (string symbol in symbols)
            {
                try
                {
                    BarHistory history = symbol == "SPY" ? bars : GetHistory(bars, symbol);
                    if (history.Count > 0)
                    {
                        inputs.Add((
                            history.Close,
                            new VWMA(history.Close, parameters.X14MaPeriod, history)));
                    }
                }
                catch
                {
                    // Daily Breeze also tolerates a missing auxiliary ETF.
                }
            }

            var raw = new TimeSeries(bars.DateTimes, 50.0);
            for (int bar = 0; bar < bars.Count; bar++)
            {
                int up = 0;
                int valid = 0;
                foreach ((TimeSeries close, TimeSeries vwma) in inputs)
                {
                    if (bar < close.Count && bar < vwma.Count &&
                        double.IsFinite(close[bar]) && double.IsFinite(vwma[bar]))
                    {
                        valid++;
                        if (close[bar] > vwma[bar])
                            up++;
                    }
                }

                if (valid > 0)
                    raw[bar] = 100.0 * up / valid;
            }

            return 0.01 * (EMA.Series(raw, parameters.X14) - 50.0);
        }

        private static TimeSeries Agc(TimeSeries source) => Agc(source, 0);

        private static TimeSeries Agc(TimeSeries source, int startIndex)
        {
            var result = new TimeSeries(source.DateTimes, true);
            double peak = 0.0000001;
            for (int bar = Math.Max(0, startIndex); bar < source.Count; bar++)
            {
                if (double.IsNaN(source[bar]))
                {
                    result[bar] = 0.0;
                    continue;
                }

                peak *= 0.991;
                peak = Math.Max(peak, Math.Abs(source[bar]));
                result[bar] = source[bar] / peak;
            }
            return result;
        }

        private static TimeSeries Quantize(
            BarHistory bars,
            TimeSeries source,
            int levels,
            int validationRaw)
        {
            var result = new TimeSeries(bars.DateTimes, double.NaN);
            int half = levels / 2;
            for (int bar = 0; bar < source.Count; bar++)
            {
                double value = source[bar];
                if (!double.IsFinite(value))
                {
                    result[bar] = double.IsNaN(value) ? double.NaN : Math.Sign(value);
                    continue;
                }

                DateTime date = bars.DateTimes[bar];
                bool training =
                    date >= new DateTime(2020, 2, 27) && date <= new DateTime(2022, 10, 18) ||
                    date >= new DateTime(2026, 2, 1) && date <= new DateTime(2026, 7, 21);
                if (validationRaw == 1 && !training)
                {
                    result[bar] = value;
                    continue;
                }

                value = Math.Clamp(value, -1.0, 1.0);
                if (levels == 1)
                {
                    result[bar] = 0.0;
                    continue;
                }

                int bin = Math.Min(levels - 1, (int)Math.Floor((value + 1.0) * levels / 2.0));
                result[bar] = (levels & 1) == 0
                    ? (bin < half ? bin - half : bin - half + 1) / (double)half
                    : (bin - half) / (double)half;
            }
            return result;
        }

        private static double[] RunModel(
            string path,
            int count,
            FeatureSet features,
            ModelParameters parameters,
            CancellationToken cancellationToken)
        {
            JbinModel model = JbinModel.Load(path);
            if (model.InputSize != FeatureNames.Length)
                throw new InvalidDataException(
                    $"{Path.GetFileName(path)} expects {model.InputSize} inputs instead of {FeatureNames.Length}.");
            if (parameters.NetworkType is >= 1 and <= 4 &&
                model.Architecture != parameters.NetworkType)
            {
                throw new InvalidDataException(
                    $"{Path.GetFileName(path)} architecture differs from its INI passport.");
            }

            var result = new double[count];
            var input = new float[FeatureNames.Length];
            for (int bar = features.StartIndex; bar < count; bar++)
            {
                if ((bar & 63) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                for (int feature = 0; feature < input.Length; feature++)
                {
                    double value = features.Map[FeatureNames[feature]][bar];
                    input[feature] = double.IsFinite(value) ? (float)value : 0.0f;
                }
                result[bar] = model.Forward(input) >= parameters.Level ? 1.0 : 0.0;
            }
            return result;
        }

        private static ModelParameters? LoadParameters(string path, string defaultsPath)
        {
            if (!File.Exists(path))
                return null;

            var ini = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IEnumerable<string> Sources()
            {
                if (File.Exists(defaultsPath))
                    yield return defaultsPath;
                yield return path;
            }

            foreach (string source in Sources())
            {
                foreach (string raw in File.ReadLines(source))
                {
                    string line = raw.Trim();
                    int equals = line.IndexOf('=');
                    if (equals > 0 && !line.StartsWith('['))
                        ini[line[..equals].Trim()] = line[(equals + 1)..].Trim();
                }
            }

            string Get(string key, string fallback) =>
                ini.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
                    ? value
                    : fallback;
            int Int(string key, int fallback) =>
                int.TryParse(Get(key, string.Empty), NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int value)
                    ? value
                    : fallback;
            double Double(string key, double fallback) =>
                double.TryParse(Get(key, string.Empty), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double value)
                    ? value
                    : fallback;

            int x6 = Int("Param_X6", 40);
            int x7 = Int("Param_X7", 7);
            int x13Mode = Int("Param_X13/2", 0);
            if (x13Mode is < 0 or > 1)
                throw new InvalidDataException(
                    $"{Path.GetFileName(path)} uses unsupported X13/2={x13Mode}.");

            return new ModelParameters(
                Int("network_type", 1),
                Double("level_class", 0.5),
                Int("CalculationMethod", 1),
                Int("InputGradations", 0),
                Int("ValidationWithoutGradation", 0),
                Int("Param_X4", 14),
                Int("Param_X4/1", 8),
                x6,
                Int("Param_X6/1", x6),
                x7 > 0 ? x7 : 7,
                Math.Max(1, Int("Param_X7/1", 14)),
                Int("Param_X8", 28),
                Int("Param_X9", 35),
                Int("Param_X10", 120),
                Int("Param_X11", 80),
                Int("Param_X12", 96),
                Int("Param_X13", 3),
                Int("Param_X13/1", 3),
                x13Mode,
                Int("Param_X14", 3),
                Int("Param_X14/1", 64));
        }

        private sealed record FeatureSet(
            Dictionary<string, TimeSeries> Map,
            int StartIndex);

        private sealed record ModelForecast(int StartIndex, double[] Values);

        private sealed record ModelParameters(
            int NetworkType,
            double Level,
            int CalculationMethod,
            int InputGradations,
            int ValidationWithoutGradation,
            int X4,
            int X4Smooth,
            int X6,
            int X6Down,
            int X7,
            int X7Plus,
            int X8,
            int X9,
            int X10,
            int X11,
            int X12,
            int X13,
            int X13HiLoPeriod,
            int X13Mode,
            int X14,
            int X14MaPeriod);

        private sealed class JbinModel
        {
            private readonly int _hidden;
            private readonly int _exit;
            private readonly int _mode;
            private readonly float _threshold;
            private readonly float[] _input;
            private readonly float[] _recurrent;
            private readonly float[] _bias;
            private readonly float[] _second;
            private readonly float[] _secondBias;
            private readonly float[] _output;
            private readonly float[] _previous;
            private readonly float _outputBias;
            private float _previousOutput;

            private JbinModel(
                int architecture,
                int inputs,
                int hidden,
                int exit,
                int mode,
                float threshold,
                float initial,
                float[] input,
                float[] recurrent,
                float[] bias,
                float[] second,
                float[] secondBias,
                float[] output,
                float outputBias)
            {
                Architecture = architecture;
                InputSize = inputs;
                _hidden = hidden;
                _exit = exit;
                _mode = mode;
                _threshold = threshold;
                _input = input;
                _recurrent = recurrent;
                _bias = bias;
                _second = second;
                _secondBias = secondBias;
                _output = output;
                _outputBias = outputBias;
                _previous = Enumerable.Repeat(initial, hidden).ToArray();
                _previousOutput = initial;
            }

            public int Architecture { get; }
            public int InputSize { get; }

            public static JbinModel Load(string path)
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var reader = new BinaryReader(stream, Encoding.UTF8);
                string signature = reader.ReadString();
                if (signature == "NEURAL_SERIES_JBIN")
                    return LoadUnified(reader);

                int architecture = signature switch
                {
                    "CLASSIC_MLP" => 1,
                    "JORDAN_DETACHED_MLP" => 2,
                    "ELMAN_DETACHED_MLP" => 3,
                    "JORDAN_ELMAN_DETACHED_MLP" => 4,
                    _ => throw new InvalidDataException($"Unknown JBIN signature: {signature}")
                };

                int version = reader.ReadInt32();
                if (architecture == 3 ? version != 2 : version != 1)
                    throw new InvalidDataException($"Unsupported JBIN version {version}.");

                int inputs = reader.ReadInt32();
                if (architecture == 2)
                    reader.ReadInt32();
                int hidden = reader.ReadInt32();
                int outputs = reader.ReadInt32();
                int exit = reader.ReadInt32();
                if (inputs < 1 || hidden < 1 || outputs != 1 || exit is < 0 or > 2)
                    throw new InvalidDataException("Invalid JBIN dimensions.");

                int mode = architecture == 1 ? 0 : reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadSingle();
                reader.ReadInt32();
                reader.ReadInt64();
                float threshold = architecture == 1 ? 0.5f : reader.ReadSingle();
                float initial = architecture == 1 ? 0.5f : reader.ReadSingle();

                float[] input;
                float[] recurrent;
                float[] bias;
                float[] output;
                float outputBias;
                if (architecture == 1)
                {
                    reader.ReadDouble();
                    input = ReadArray(reader, hidden * inputs);
                    recurrent = [];
                    bias = ReadArray(reader, hidden);
                    output = ReadArray(reader, hidden);
                    outputBias = reader.ReadSingle();
                }
                else if (architecture == 2)
                {
                    int columns = inputs + 2;
                    float[] raw = ReadFixed(reader, hidden * columns);
                    input = new float[hidden * inputs];
                    int recurrentColumns = mode == 3 ? 2 : 1;
                    recurrent = new float[hidden * recurrentColumns];
                    for (int h = 0; h < hidden; h++)
                    {
                        Array.Copy(raw, h * columns, input, h * inputs, inputs);
                        if (mode == 1)
                            recurrent[h * recurrentColumns] = raw[h * columns + inputs];
                        else if (mode == 2)
                            recurrent[h * recurrentColumns] = raw[h * columns + inputs + 1];
                        else
                        {
                            recurrent[h * 2] = raw[h * columns + inputs];
                            recurrent[h * 2 + 1] = raw[h * columns + inputs + 1];
                        }
                    }
                    bias = ReadFixed(reader, hidden);
                    output = ReadFixed(reader, hidden);
                    outputBias = reader.ReadSingle();
                }
                else
                {
                    reader.ReadDouble();
                    input = ReadArray(reader, hidden * inputs);
                    int recurrentColumns = architecture == 3
                        ? hidden * (mode == 3 ? 2 : 1)
                        : hidden + (mode == 3 ? 2 : 1);
                    recurrent = ReadArray(reader, hidden * recurrentColumns);
                    bias = ReadArray(reader, hidden);
                    output = ReadArray(reader, hidden);
                    outputBias = reader.ReadSingle();
                }

                return new JbinModel(
                    architecture,
                    inputs,
                    hidden,
                    exit,
                    mode,
                    threshold,
                    initial,
                    input,
                    recurrent,
                    bias,
                    [],
                    [],
                    output,
                    outputBias);
            }

            private static JbinModel LoadUnified(BinaryReader reader)
            {
                if (reader.ReadInt32() != 1)
                    throw new InvalidDataException("Unsupported unified JBIN version.");

                int length = reader.ReadInt32();
                byte[] payload = reader.ReadBytes(length);
                ulong checksum = reader.ReadUInt64();
                if (checksum != Fnv(payload))
                    throw new InvalidDataException("JBIN checksum mismatch.");

                using var body = new BinaryReader(
                    new MemoryStream(payload, false),
                    Encoding.UTF8);
                int architecture = body.ReadInt32();
                int mode = body.ReadInt32();
                int inputs = body.ReadInt32();
                int hidden = body.ReadInt32();
                int outputs = body.ReadInt32();
                int exit = body.ReadInt32();
                if (outputs != 1)
                    throw new InvalidDataException("Unified JBIN must have one output.");

                body.ReadInt32();
                body.ReadSingle();
                body.ReadInt32();
                body.ReadInt64();
                float threshold = body.ReadSingle();
                float initial = body.ReadSingle();
                body.ReadDouble();

                int tensorCount = body.ReadInt32();
                var tensors = new Dictionary<string, float[]>(StringComparer.Ordinal);
                for (int tensor = 0; tensor < tensorCount; tensor++)
                {
                    string name = body.ReadString();
                    if (body.ReadByte() != 1)
                        throw new InvalidDataException("Unsupported JBIN tensor type.");
                    int rank = body.ReadInt32();
                    int count = 1;
                    for (int dimension = 0; dimension < rank; dimension++)
                        count = checked(count * body.ReadInt32());
                    tensors[name] = ReadFixed(body, count);
                }

                float[] Required(string name, int expected)
                {
                    return tensors.TryGetValue(name, out float[]? value) && value.Length == expected
                        ? value
                        : throw new InvalidDataException($"JBIN tensor {name} is missing.");
                }

                int recurrentColumns = architecture switch
                {
                    1 => 0,
                    2 => mode == 3 ? 2 : 1,
                    3 => hidden * (mode == 3 ? 2 : 1),
                    4 => hidden + (mode == 3 ? 2 : 1),
                    _ => throw new InvalidDataException($"Unsupported JBIN architecture {architecture}.")
                };

                return new JbinModel(
                    architecture,
                    inputs,
                    hidden,
                    exit,
                    mode,
                    threshold,
                    initial,
                    Required("hidden.weight", hidden * inputs),
                    architecture == 1
                        ? []
                        : Required("recurrent.weight", hidden * recurrentColumns),
                    Required("hidden.bias", hidden),
                    exit == 2 ? Required("hidden2.weight", 2 * hidden) : [],
                    exit == 2 ? Required("hidden2.bias", 2) : [],
                    Required("output.weight", exit == 2 ? 2 : hidden),
                    Required("output.bias", 1)[0]);
            }

            public float Forward(float[] values)
            {
                var current = new float[_hidden];
                int recurrentColumns = _hidden == 0 ? 0 : _recurrent.Length / _hidden;
                for (int hiddenIndex = 0; hiddenIndex < _hidden; hiddenIndex++)
                {
                    float sum = _bias[hiddenIndex];
                    for (int inputIndex = 0; inputIndex < InputSize; inputIndex++)
                    {
                        sum += _input[hiddenIndex * InputSize + inputIndex] * values[inputIndex];
                    }

                    int recurrentOffset = hiddenIndex * recurrentColumns;
                    if (Architecture == 2)
                    {
                        float hard = _previousOutput >= _threshold ? 1.0f : 0.0f;
                        sum += _recurrent[recurrentOffset] *
                               (_mode == 2 ? hard : _previousOutput);
                        if (_mode == 3)
                            sum += _recurrent[recurrentOffset + 1] * hard;
                    }
                    else if (Architecture == 3)
                    {
                        for (int previousIndex = 0; previousIndex < _hidden; previousIndex++)
                        {
                            float hard = _previous[previousIndex] >= _threshold ? 1.0f : 0.0f;
                            sum += _recurrent[recurrentOffset + previousIndex] *
                                   (_mode == 2 ? hard : _previous[previousIndex]);
                            if (_mode == 3)
                            {
                                sum += _recurrent[recurrentOffset + _hidden + previousIndex] * hard;
                            }
                        }
                    }
                    else if (Architecture == 4)
                    {
                        for (int previousIndex = 0; previousIndex < _hidden; previousIndex++)
                        {
                            sum += _recurrent[recurrentOffset + previousIndex] *
                                   _previous[previousIndex];
                        }
                        float hard = _previousOutput >= _threshold ? 1.0f : 0.0f;
                        sum += _recurrent[recurrentOffset + _hidden] *
                               (_mode == 2 ? hard : _previousOutput);
                        if (_mode == 3)
                            sum += _recurrent[recurrentOffset + _hidden + 1] * hard;
                    }

                    current[hiddenIndex] = Sigmoid(sum);
                }

                float raw = _outputBias;
                if (_exit == 2)
                {
                    for (int secondIndex = 0; secondIndex < 2; secondIndex++)
                    {
                        float sum = _secondBias[secondIndex];
                        for (int hiddenIndex = 0; hiddenIndex < _hidden; hiddenIndex++)
                        {
                            sum += _second[secondIndex * _hidden + hiddenIndex] *
                                   current[hiddenIndex];
                        }
                        raw += _output[secondIndex] * Sigmoid(sum);
                    }
                }
                else
                {
                    for (int hiddenIndex = 0; hiddenIndex < _hidden; hiddenIndex++)
                        raw += _output[hiddenIndex] * current[hiddenIndex];
                }

                float prediction = _exit is 1 or 2 ? Sigmoid(raw) : raw;
                Array.Copy(current, _previous, _hidden);
                _previousOutput = prediction;
                return prediction;
            }

            private static ulong Fnv(ReadOnlySpan<byte> data)
            {
                ulong hash = 14695981039346656037UL;
                foreach (byte value in data)
                    hash = unchecked((hash ^ value) * 1099511628211UL);
                return hash;
            }

            private static float[] ReadArray(BinaryReader reader, int expected)
            {
                int count = reader.ReadInt32();
                if (count != expected)
                    throw new InvalidDataException("Invalid JBIN tensor size.");
                return ReadFixed(reader, count);
            }

            private static float[] ReadFixed(BinaryReader reader, int count)
            {
                var values = new float[count];
                for (int index = 0; index < count; index++)
                {
                    values[index] = reader.ReadSingle();
                    if (!float.IsFinite(values[index]))
                        throw new InvalidDataException("JBIN contains a non-finite weight.");
                }
                return values;
            }

            private static float Sigmoid(float value)
            {
                return value >= 0.0f
                    ? 1.0f / (1.0f + MathF.Exp(-value))
                    : MathF.Exp(value) / (1.0f + MathF.Exp(value));
            }
        }
    }
}
