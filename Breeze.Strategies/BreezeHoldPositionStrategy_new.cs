// Breeze event research 0.10.0-alpha.13 (FACTOR_TEST grouped BASE / MAX / MIN). Paste THIS WHOLE FILE into WL8.
// Standalone: no reference to Breeze.dll, no Phase/Hold scores as model inputs.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
#if !EVENT_MODEL_TEST
using WealthLab.Backtest;
using WealthLab.Core;
#endif

namespace BreezeHoldPosition.Strategies;

#if !EVENT_MODEL_TEST
public sealed class BreezeHoldPositionStrategy_new : UserStrategyBase
{
    public const string DefaultDataDirectory = @"D:\fear_greed_close\Breeze";
    public const string CurvePath = @"D:\fear_greed_close\vix_term_structure.csv";
    public override string StrategyName => "Breeze Hold Position_new";
    public override string Description => "0.10.0-alpha.13: frozen Soft, Standard and Hard score profiles plus an in-strategy factor significance report. Zero-weight features remain present and calculated.";
    private const double BiasPct = 50.0;
    private const int FullContracts = 10;
    private const double DiagnosticCapital = 3000.0;
    private TimeSeries _target = null!;
    private TimeSeries _contracts = null!;
    private TimeSeries _actual = null!;
    private TimeSeries _optimizedRibbon = null!;
    private IReadOnlyList<BreezeEventModelNew.Row> _model = null!;
    private int[] _sourceIndexByBar = Array.Empty<int>();
    private double[] _activeWeights = Array.Empty<double>();
    private int _mode;
    private int _factorTest;
    private int _engine;
    private int _level;

    public BreezeHoldPositionStrategy_new()
    {
        StartIndex = 0;
        AddParameter("Profile (0=Soft, 1=Standard, 2=Strong)", ParameterType.Int32, 1, 0, 2, 1);
        AddParameter("Factor test (0=Off, 1=Strong)", ParameterType.Int32, 0, 0, 1, 1);
        AddParameter("Engine (fixed Level)", ParameterType.Int32, 1, 1, 1, 1);
        AddParameter("Level percent (30..60)", ParameterType.Int32, 50, 30, 60, 10);
    }

    public override void Initialize(BarHistory bars)
    {
        if (!bars.Symbol.Equals("SPY", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Breeze Hold Position_new: use SPY, Daily. SVXY has a separate strategy.");
        for (int i = 1; i < bars.Count; i++)
            if (bars.DateTimes[i].Date <= bars.DateTimes[i - 1].Date)
                throw new InvalidOperationException("Daily bars with unique increasing dates are required.");
        _mode = Parameters[0].AsInt;
        _factorTest = Parameters[1].AsInt;
        _engine = Parameters[2].AsInt;
        _level = Parameters[3].AsInt;
        _model = BreezeEventModelNew.LoadCached(DefaultDataDirectory, CurvePath);
        _activeWeights = BreezeEventModelNew.PresetWeights(_mode);
        var baseline = BreezeEventModelNew.Score(_model, BreezeEventModelNew.Features.Select(f => f.Weight).ToArray(), BiasPct, 1);
        var dates = _model.Select((r, i) => (r.Date, i)).ToDictionary(x => x.Date, x => x.i);
        _sourceIndexByBar = Enumerable.Repeat(-1, bars.Count).ToArray();
        _target = new TimeSeries(bars.DateTimes, false);
        _contracts = new TimeSeries(bars.DateTimes, false);
        _actual = new TimeSeries(bars.DateTimes, false);
        var frozen = new TimeSeries(bars.DateTimes, false);
        var old = new TimeSeries(bars.DateTimes, false);
        var availability = new TimeSeries(bars.DateTimes, false);
        int valid = 0, missing = 0, previousSourceIndex = -1;
        for (int i = 0; i < bars.Count; i++)
        {
            double fixedValue = double.NaN, oldValue = double.NaN;
            if (dates.TryGetValue(bars.DateTimes[i].Date, out int j))
            {
                var r = _model[j];
                if (previousSourceIndex >= 0 && j != previousSourceIndex + 1)
                    throw new InvalidOperationException("Daily SPY required: chart skips source trading dates (weekly/monthly bars are unsupported).");
                previousSourceIndex = j;
                // Prevent trading a different scale/adjustment of the source series.
                if (Math.Abs(bars.Close[i] / r.Close - 1) > 0.001)
                    throw new InvalidOperationException($"SPY price differs from source on {r.Date:yyyy-MM-dd}. Use the same daily price adjustment/export.");
                _sourceIndexByBar[i] = j; fixedValue = baseline[j]; oldValue = r.OldHold;
            }
            if (_sourceIndexByBar[i] >= 0 && _model[_sourceIndexByBar[i]].Ready) valid++; else missing++;
            _target.Add(double.NaN); frozen.Add(fixedValue); old.Add(oldValue);
            _contracts.Add(double.NaN);
            _actual.Add(double.NaN);
            availability.Add(_sourceIndexByBar[i] >= 0 && _model[_sourceIndexByBar[i]].Ready ? 1 : 0);
        }
        if (valid == 0) throw new InvalidOperationException("No usable dates: check daily SPY range, source files and warm-up (252 bars).");
        const string pane = "Breeze_new position percent";
        PlotTimeSeries(_target, "Target position %", pane, WLColor.Blue, PlotStyle.Line);
        PlotTimeSeries(frozen, "Event baseline % (frozen)", pane, WLColor.Gray, PlotStyle.Line);
        SetPaneMinMax(pane, 0, 100); SetPaneDrawingOptions(pane, 36);
        DrawHorzLine(0, WLColor.Gray, 1, LineStyle.Dotted, pane, false);
        DrawHorzLine(100, WLColor.Gray, 1, LineStyle.Dotted, pane, false);
        if (_engine == 1)
            DrawHorzLine(_level, WLColor.Orange, 1, LineStyle.Dashed, pane, false);
        PlotTimeSeries(_contracts, "Trading target contracts", "Breeze_new contracts", WLColor.Orange, PlotStyle.Line);
        PlotTimeSeries(_actual, "Actual contracts before next-open orders", "Breeze_new contracts", WLColor.Blue, PlotStyle.Line);
        SetPaneMinMax("Breeze_new contracts", 0, FullContracts);
        SetPaneDrawingOptions("Breeze_new contracts", 20);
        Ribbon(old, "Old Hold (frozen)");
        Ribbon(frozen, "Event baseline (frozen)");
        _optimizedRibbon = new TimeSeries(bars.DateTimes, false);
        for (int i = 0; i < bars.Count; i++) _optimizedRibbon.Add(double.NaN);
        PlotTimeSeries(_optimizedRibbon, "Event optimized", "Event optimized", WLColor.Gray, PlotStyle.Histogram);
        SetPaneMinMax("Event optimized", 0, 1); SetPaneDrawingOptions("Event optimized", 18);
        PlotTimeSeries(availability, "Inputs usable 0/1", "Breeze_new availability", WLColor.Gray, PlotStyle.Line);
        SetPaneMinMax("Breeze_new availability", 0, 1); SetPaneDrawingOptions("Breeze_new availability", 10);
        WriteToDebugLog($"Breeze_new 0.10.0-alpha.13: {valid} usable bars; {missing} warm-up/missing bars (no orders). " +
            $"Profile={BreezeEventModelNew.PresetName(_mode)}; Engine={_engine}; Level={_level}%; scoring runs bar-by-bar in Execute. " +
            "Soft/Standard/Hard are frozen from the five supplied selective runs. All 75 event features remain calculated; zero profile weights contribute zero. " +
            "Orders: one share/contract each; next open. 100% means 10 contracts, not 100% equity. " +
            "Baseline is fixed. Old Hold is display-only and optional.");
        if (_factorTest == 1) WriteFactorSignificance(bars);
    }

    public override void Execute(BarHistory bars, int idx)
    {
        _actual[idx] = OpenQuantity;
        int sourceIndex = _sourceIndexByBar[idx];
        if (sourceIndex < 0 || !_model[sourceIndex].Ready) return;
        double percent = BreezeEventModelNew.ScoreRow(_model[sourceIndex], _activeWeights, BiasPct);
        int target = BreezeEventModelNew.TradingContracts(percent, _engine, _level, FullContracts);
        _target[idx] = percent;
        _contracts[idx] = target;
        _optimizedRibbon[idx] = 1;
        SetSeriesBarColor(_optimizedRibbon, idx, HoldColor(percent));
        double actual = OpenQuantity;
        if (actual < 0 || Math.Abs(actual - Math.Round(actual)) > 0.000001)
            throw new InvalidOperationException("This strategy requires integer long quantities.");
        int current = (int)Math.Round(actual);
        while (current < target)
        {
            var order = PlaceTrade(bars, TransactionType.Buy, OrderType.Market, 0, $"Breeze_new E{_engine} {_target[idx]:F1}% -> {target}/{FullContracts}");
            order.Quantity = 1;
            current++;
        }
        // Bind every exit to a DIFFERENT open position. Unbound sell loops can
        // otherwise select the same position repeatedly before next-open fills.
        foreach (var position in OpenPositions.ToArray())
        {
            if (current <= target) break;
            if (Math.Abs(position.Quantity - 1) > 0.000001)
                throw new InvalidOperationException("Expected separate one-contract positions; rerun backtest with this strategy only.");
            ClosePosition(position, OrderType.Market, 0, $"Breeze_new E{_engine} {_target[idx]:F1}% -> {target}/{FullContracts}");
            current--;
        }
    }

    private sealed record Diagnostic(double ProfitPct, double MaxDrawdownPct, double Recovery, double Sharpe, int Entries);

    private Diagnostic EvaluateDiagnostic(BarHistory bars, double[] weights)
    {
        double cash = DiagnosticCapital, peak = DiagnosticCapital, maxDrawdownMoney = 0;
        int quantity = 0, desiredAtNextOpen = 0, entries = 0;
        var equities = new List<double>(bars.Count);
        for (int i = 0; i < bars.Count; i++)
        {
            int delta = desiredAtNextOpen - quantity;
            if (delta > 0) entries += delta;
            cash -= delta * bars.Open[i];
            quantity = desiredAtNextOpen;
            double equity = cash + quantity * bars.Close[i];
            equities.Add(equity);
            peak = Math.Max(peak, equity);
            maxDrawdownMoney = Math.Max(maxDrawdownMoney, peak - equity);

            int sourceIndex = _sourceIndexByBar[i];
            if (sourceIndex >= 0 && _model[sourceIndex].Ready)
            {
                double percent = BreezeEventModelNew.ScoreRow(_model[sourceIndex], weights, BiasPct);
                desiredAtNextOpen = BreezeEventModelNew.TradingContracts(percent, _engine, _level, FullContracts);
            }
            else desiredAtNextOpen = quantity;
        }
        double finalEquity = equities.Count == 0 ? DiagnosticCapital : equities[^1];
        double profit = finalEquity - DiagnosticCapital;
        double profitPct = 100 * profit / DiagnosticCapital;
        double maxDrawdownPct = peak > 0 ? -100 * maxDrawdownMoney / peak : double.NaN;
        double recovery = maxDrawdownMoney > 0 ? profit / maxDrawdownMoney : double.NaN;
        var returns = new List<double>();
        for (int i = 1; i < equities.Count; i++)
            if (equities[i - 1] > 0) returns.Add(equities[i] / equities[i - 1] - 1);
        double sharpe = double.NaN;
        if (returns.Count > 1)
        {
            double mean = returns.Average();
            double variance = returns.Sum(x => (x - mean) * (x - mean)) / (returns.Count - 1);
            if (variance > 0) sharpe = Math.Sqrt(252) * mean / Math.Sqrt(variance);
        }
        return new Diagnostic(profitPct, maxDrawdownPct, recovery, sharpe, entries);
    }

    private void WriteFactorSignificance(BarHistory bars)
    {
        // One-factor-at-a-time stress test on the frozen Strong profile.
        // Per-factor order: BASE, numeric MAX, numeric MIN.
        // Extremes retain the original alpha.13 test range: 0 and 2 * Strong weight.
        // An endpoint equal to the base weight is not calculated twice.
        double[] strong = BreezeEventModelNew.PresetWeights(2);
        Diagnostic basis = EvaluateDiagnostic(bars, strong);
        WriteToDebugLog("FACTOR_TEST | Strong profile | one-factor stress | execution: next open | capital: 3000 | no costs/slippage");
        const string header =
            "ID   | Factor                     | Test | Weight |  Profit%   dProfit |   MaxDD%    dMaxDD | Recovery    dRec |  Sharpe   dSharpe | Entries";
        string rule = new string('-', header.Length);
        WriteToDebugLog(header);
        WriteToDebugLog(rule);
        WriteDiagnostic("BASE", "Strong", "BASE", double.NaN, basis, basis);
        WriteToDebugLog(rule);

        for (int i = 0; i < BreezeEventModelNew.Features.Length; i++)
        {
            double original = strong[i];
            // Preserve existing behavior: test only factors active in Strong.
            if (original == 0) continue;
            var feature = BreezeEventModelNew.Features[i];
            double maximum = Math.Max(0.0, 2.0 * original);
            double minimum = Math.Min(0.0, 2.0 * original);

            // The default Strong row comes first; all deltas are zero.
            WriteDiagnostic(feature.Id, feature.Name, "BASE", original, basis, basis);

            // Plus direction first, even for an originally negative weight.
            if (maximum != original)
            {
                double[] changed = (double[])strong.Clone();
                changed[i] = maximum;
                Diagnostic test = EvaluateDiagnostic(bars, changed);
                WriteDiagnostic(feature.Id, feature.Name, "MAX", maximum, test, basis);
            }

            // Minus direction second. Never duplicate an endpoint equal to BASE.
            if (minimum != original && minimum != maximum)
            {
                double[] changed = (double[])strong.Clone();
                changed[i] = minimum;
                Diagnostic test = EvaluateDiagnostic(bars, changed);
                WriteDiagnostic(feature.Id, feature.Name, "MIN", minimum, test, basis);
            }
            WriteToDebugLog(rule);
        }
        WriteToDebugLog("FACTOR_TEST END | MAX/MIN are numeric extremes (0 and 2*Strong weight). d = difference from Strong BASE; positive dMaxDD = shallower drawdown.");
    }

    private void WriteDiagnostic(string id, string name, string testType, double weight, Diagnostic x, Diagnostic basis)
    {
        // Fixed-width columns: suitable for the Wealth-Lab Debug Log in a monospaced font.
        // Every factor shows its actual baseline weight before the MAX/MIN tests.
        string W(double value) => double.IsNaN(value) ? "base" : value.ToString("0.##", CultureInfo.InvariantCulture);
        string F(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);
        bool isGlobalBase = id == "BASE";
        string D(double value) => isGlobalBase ? "--" : value.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture);
        WriteToDebugLog(
            $"{id,-4} | {name,-26} | {testType,-4} | {W(weight),6} | " +
            $"{F(x.ProfitPct),8} {D(x.ProfitPct - basis.ProfitPct),9} | " +
            $"{F(x.MaxDrawdownPct),8} {D(x.MaxDrawdownPct - basis.MaxDrawdownPct),9} | " +
            $"{F(x.Recovery),8} {D(x.Recovery - basis.Recovery),7} | " +
            $"{F(x.Sharpe),7} {D(x.Sharpe - basis.Sharpe),9} | " +
            $"{x.Entries,7}");
    }

    private void Ribbon(TimeSeries percent, string pane)
    {
        var ribbon = new TimeSeries(percent.DateTimes, false);
        for (int i = 0; i < percent.Count; i++) ribbon.Add(double.IsFinite(percent[i]) ? 1 : double.NaN);
        PlotTimeSeries(ribbon, pane, pane, WLColor.Gray, PlotStyle.Histogram);
        for (int i = 0; i < percent.Count; i++)
        {
            if (!double.IsFinite(percent[i])) continue;
            SetSeriesBarColor(ribbon, i, HoldColor(percent[i]));
        }
        SetPaneMinMax(pane, 0, 1); SetPaneDrawingOptions(pane, 18);
    }

    private static WLColor HoldColor(double percent)
    {
        double x = Math.Clamp(percent, 0, 100), t = x <= 50 ? x / 50 : (x - 50) / 50;
        byte Mix(int a, int b) => (byte)Math.Round(a + (b - a) * t);
        return x <= 50
            ? WLColor.FromRgb(Mix(196,242), Mix(55,201), Mix(55,76))
            : WLColor.FromRgb(Mix(242,24), Mix(201,128), Mix(76,64));
    }
}
#endif

// All model code lives in this file to keep the WL C# strategy self-contained.
public static class BreezeEventModelNew
{
    public sealed record Feature(string Id, string Name, double Weight, bool Search, string Rule);
    public static readonly Feature[] Features =
    {
        new("T01","EMA order",10,false,"1 if E20>E50>E100>E200; price above E20 recorded separately"),
        new("T02","EMA rising",10,false,"Fraction of four one-bar EMA slopes >0"),
        new("T03","Stable growth",0,false,"Order + rising slopes + C>E20 + all breadth>=50 + ATRP1<=2, observed streak/5 capped at 1"),
        new("T04","Fast EMA falling",0,false,"E20 falling with E50/100/200 rising OR E20/50 falling with E100/200 rising"),
        new("T05","EMA fan",0,false,"Positive EMA adjacent gaps + positive C-E20, divided by C and 10%, clipped to 1"),
        new("T06","Compressed fan",0,false,"Bull order and (E20-E200)/C<=2%"),
        new("T07","Below all EMA",-10,false,"C below all four EMA"),
        new("T08","Drawdown depth",0,false,"Drawdown from trailing 252-close peak /20%, clipped to 1"),
        new("T09","Down waves",0,false,"Down-leg starts with >=1% drop in last 20 bars /3; new leg after >=1% rebound"),
        new("T10","Loaded-history drawdown",0,false,"Drawdown from loaded-history close peak /20%; NOT asserted true all-time high"),
        new("E01","EMA breaks down",-5,false,"Fraction of four close-vs-own-day-EMA downward crosses"),
        new("E02","EMA wick support",0,false,"Fraction of EMA with L<EMA and C>=EMA"),
        new("E03","Double EMA break",0,false,"C yesterday>=E20/E50 yesterday, today below both"),
        new("E04","EMA50 grace",0,false,"EMA20 break episode age<=4, no close below EMA50; resets on C>=EMA20"),
        new("E05","EMA reclaim",5,false,"Fraction of four upward close/EMA crosses"),
        new("E06","EMA pair crosses",0,false,"(up crosses-down crosses)/4 for 20/50,50/100,100/200,50/200"),
        new("E07","Failed EMA100 rebound",0,true,"Down cross E100 after C between E100 and E50 and prior C<E100 within 20 bars"),
        new("R01","RSI lower saturation",0,false,"Fraction of RSI 14/8 and 10/8 <=-0.999; NOT automatic buy"),
        new("R02","RSI upper saturation",5,false,"Fraction >=0.999; NOT automatic sell"),
        new("R03","RSI lower release",10,false,"Fraction crossing up from <=-0.999 to >-0.999"),
        new("R04","RSI upper release",0,false,"Fraction crossing down from >=0.999 to <0.999"),
        new("R05","RSI zero crosses",0,false,"(up zero crosses-down zero crosses)/2"),
        new("R06","Fast RSI leads",0,false,"Fast RSI>0 and slow RSI<=0; observed zero-cross lag recorded"),
        new("R07","RSI joint saturation",0,false,"+1 both upper, -1 both lower, 0 otherwise"),
        new("R08","Both RSI leave upper",0,false,"Both yesterday>=0.999 and both today<0.999"),
        new("B01","Breadth level",10,false,"Mean of four breadth closes /100; individual values also retained"),
        new("B02","Breadth washout",0,false,"Mean clipped low memberships: B50 3..8, B100 7..12, B200 10..20"),
        new("B03","B200 extreme",0,false,"clip((15-B200)/10,0,1)"),
        new("B04","Breadth rising",10,false,"Fraction of four breadth closes greater than previous close"),
        new("B05","Breadth green candles",0,false,"Fraction of authentic breadth Close>Open"),
        new("B06","Late breadth confirmation",0,false,"Yesterday RSI lower release or green recovery after falling bar; today >=2 breadth rising and C>=yesterday C"),
        new("B07","Top thinning",0,false,"New 20-bar close high; fraction of breadth lower than on previous 20-bar price peak"),
        new("B08","Bullish breadth divergence",0,false,"C tests/breaks prior close low (0.5% tolerance); prior low 3..20 bars ago and intervening rebound>=1%; fraction breadth higher"),
        new("B09","Breadth saucer",0,false,"Fraction: decline t-10 to t-5, nonnegative t-5 to t slope, no new low for last 3 bars"),
        new("B10","Fast weak slow strong",0,false,"B50<50, B200>=50, B200 rising"),
        new("B11","Broad breadth impulse",0,false,"Mean clipped positive daily breadth changes /10pp"),
        new("B12","Nasdaq breadth leads",0,false,"BN rises while fewer than 2 SP breadths rise; current observation only"),
        new("B13","High B200 plateau",0,false,"B200>=60; last 10-bar range<=5pp and price rises over 10 bars"),
        new("B14","Weaker participation analogue",0,false,"Current drawdown>=3%; compare to nearest-depth completed 20-bar drawdown episode in past 252 bars (within 2pp); positive mean breadth deterioration/20pp"),
        new("P01","Candle body",0,false,"Signed (C-O)/O in % divided by 2, clipped -1..1"),
        new("P02","Green lower wick",0,false,"C>O, L<previous L, lower wick>=40% of H-L"),
        new("P03","ATR shock",-5,false,"clip(ATRP1 / median(previous 20 ATRP1) -1,0,1); unsigned volatility, not candle body"),
        new("P04","Full upward gap",0,false,"L>max High of preceding 5 bars"),
        new("P05","Multi-bar impulse",0,false,"2- or 3-bar same-color run; signed total C/first O move /3%, clipped -1..1"),
        new("P06","Low-breadth doji",0,true,"Body<=20% range, lower wick>=40%, B50<20 and rising; flat bar =>0 (no pattern)"),
        new("V01","Front contango",10,false,"tanh(100*(F2/F1-1)/5); actual contracts, not 30/60 interpolation"),
        new("V02","Whole VIX curve",0,false,"(rising pairs-falling pairs)/pair count for actual contracts through 180 DTE"),
        new("V03","Mixed curve",0,false,"Front spread<0 and average of pairs after the first>=-0.5%"),
        new("V04","Backwardation starts",0,false,"Yesterday front>=0 and today<0, excluding front-expiry roll"),
        new("V05","Contango returns",0,false,"Yesterday front<=0 and today>0, excluding front-expiry roll"),
        new("V06","Spot above futures",0,false,"clip((VIX/F1-1)/0.2,-1,1)"),
        new("V07","Front expiry near",0,false,"Front DTE<=3; context only"),
        new("V08","VIX stress easing",0,false,"Yesterday VIX>=30 and today VIX falls; raw VIX retained"),
        new("Z01","Zweig starts",0,false,"Fraction of Working, Strong and Classic triggers today"),
        new("Z02","Zweig density",5,false,"Working density /30; also keep Strong density and both ages"),
        new("Z03","Zweig modes overlap",0,false,"Working and Strong densities both>0"),
        new("Z04","Damage during Zweig",0,false,"Working density>0, >=2 breadth falling, EMA close break and broken bull order"),
        new("I01","Titanic starts",-5,false,"Titanic today true and yesterday false"),
        new("I02","Titanic persistent",0,false,"Observed Titanic run>=7 (boundary choice explicitly 7)"),
        new("I03","Titanic recently ended",0,false,"No signal today, last ended signal within 20 bars"),
        new("C01","Strong RSI and trend",0,false,"At least one upper RSI (or upper release) + bull order + all slopes rising + C>=E20"),
        new("C02","Recovery before RSI",0,true,"Drawdown>=5%, green price, >=2 breadth rising, both RSI lower"),
        new("C03","Confirmed RSI release",0,true,"At least one RSI lower release or yesterday release; green price and >=2 breadth rising"),
        new("C04","EMA100 bounce no saturation",0,false,"Recent EMA20/50 break; closes hold E100 within 5 bars, touched within 1%, price and slow RSI rising, no lower saturation"),
        new("C05","Shallow pickup",10,false,"Green after 1..3 falling E20 bars and prior close below E20; held E50 throughout episode; bull order before episode; first green only"),
        new("C06","Deep pickup",10,false,"Up cross E20 green, past 10 bars include close below E50, all close>=E100 and low approached E100 within 1%"),
        new("C07","Repeated pickup",0,true,"New C05/C06 and preceding pickup 8..10 bars ago"),
        new("C08","Double RSI red break",-10,false,"Yesterday bull order and price above E20, both RSI upper; today both release + E20 down cross + red body >2x median prior 20 bodies"),
        new("C09","Fall despite contango",0,false,"C<E20, positive front spread, VIX rising"),
        new("C10","Recovery before contango",0,true,"C02/C03 in prior 10 bars, price up, VIX down, front<0 but improving (no roll)"),
        new("C11","Gap recovery complex",0,true,"Full gap, at least one EMA reclaim, >=3 breadth rising and contango return"),
        new("C12","Breadth bottom in stress",0,true,"B08>0, drawdown>=5%, both RSI lower and front<0; green trigger kept separately"),
        new("U01","Repeated RSI release",0,true,"Current slow RSI lower release, previous release 5..15 bars ago with renewed saturation between; green body>=past median; signed B200 difference retained"),
        new("U02","Healthy to double break",0,true,"Yesterday bull order above all EMA, front>0 and Working density=30; today double EMA20/50 break and backwardation start"),
        new("U03","SPX monthly expiration",0,false,"Adjusted standard third-Friday SPX expiration; research-only calendar context with zero score weight"),
        new("B15","Nasdaq Repair delayed window",7.5,false,"First70 or Confirmed75 starts/restarts a 96-session lifecycle; value 0 on days 1..48, 1 on days 49..64, 2/3 on days 65..96"),
        new("B16","VXN volatility reversal window",10,false,"^VXN 8-session close range rank crosses 98% downward, then 25% downward within 1..3 sessions; QQQ drawdown from its 100-session closing high sets multiplier 1 below 1% or from 5%, otherwise 0.5; lifecycle value is multiplier on D01-09, 0.8 times multiplier on D10-11, then 0; a confirmed lifecycle survives later missing VXN")
    };
    private static readonly Dictionary<string,double> ResearchWeights = new(StringComparer.Ordinal)
    {
        ["T01"]=0, ["T02"]=0, ["R03"]=15, ["B04"]=0,
        ["V01"]=5, ["C05"]=5, ["C06"]=0, ["C08"]=-5,
        ["E01"]=-10, ["B01"]=15, ["P03"]=-10, ["Z02"]=5,
        ["T04"]=0, ["E04"]=0, ["R08"]=0, ["B02"]=20,
        ["B06"]=0, ["V04"]=-10, ["V05"]=0,
        ["R04"]=0, ["B08"]=10, ["V06"]=0, ["V08"]=10,
        ["I01"]=-5, ["I02"]=0, ["C04"]=0,
        ["T03"]=10, ["T05"]=5, ["T06"]=5, ["T08"]=5, ["T09"]=-10,
        ["E02"]=10, ["E03"]=-5, ["E05"]=5, ["E06"]=10,
        ["R01"]=10, ["R05"]=5,
        ["B03"]=5, ["B07"]=-10, ["B09"]=5,
        ["P02"]=10, ["P05"]=5,
        ["T07"]=-10, ["T10"]=0, ["R02"]=5, ["R06"]=0, ["R07"]=0,
        ["B05"]=0, ["B10"]=0, ["B11"]=0, ["B13"]=0, ["P01"]=0, ["V02"]=0,
        ["B12"]=0, ["B14"]=0, ["P04"]=0, ["V03"]=-5, ["V07"]=-5,
        ["Z01"]=0, ["Z03"]=10, ["Z04"]=0, ["I03"]=0, ["C01"]=10, ["C09"]=0,
        ["E07"]=0, ["P06"]=0, ["C02"]=0, ["C03"]=0, ["C07"]=0,
        ["C10"]=0, ["C11"]=0, ["C12"]=0, ["U01"]=0, ["U02"]=0, ["U03"]=0,
        ["B15"]=7.5, ["B16"]=10
    };
    private const string RuleFileName = "BreezeRules.json";
    private static readonly Lazy<double[][]> PresetWeightsFromRules = new(LoadPresetWeights);
    public static string PresetName(int mode) => mode switch { 0 => "Soft", 1 => "Standard", 2 => "Hard", _ => throw new ArgumentOutOfRangeException(nameof(mode)) };
    public static double[] PresetWeights(int mode)
    {
        if (mode is < 0 or > 2) throw new ArgumentOutOfRangeException(nameof(mode));
        return (double[])PresetWeightsFromRules.Value[mode].Clone();
    }
    private static double[][] LoadPresetWeights()
    {
        Assembly assembly = typeof(BreezeEventModelNew).Assembly;
        string assemblyDirectory = Path.GetDirectoryName(assembly.Location) ?? AppContext.BaseDirectory;
        string externalPath = Path.Combine(assemblyDirectory, RuleFileName);
        Stream stream;
        string source;
        if (File.Exists(externalPath))
        {
            stream = File.OpenRead(externalPath);
            source = externalPath;
        }
        else
        {
            string? resourceName = assembly.GetManifestResourceNames()
                .FirstOrDefault(name => name.EndsWith(RuleFileName, StringComparison.OrdinalIgnoreCase));
            if (resourceName is null)
                throw new FileNotFoundException($"{RuleFileName} was not found beside the strategy assembly and no embedded fallback exists.", externalPath);
            stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Embedded resource {resourceName} cannot be opened.");
            source = $"embedded:{resourceName}";
        }
        using (stream)
        using (JsonDocument document = JsonDocument.Parse(stream))
        {
            JsonElement[] rules = document.RootElement.GetProperty("rules").EnumerateArray().ToArray();
            if (rules.Length != Features.Length)
                throw new InvalidDataException($"{source}: expected {Features.Length} rules, got {rules.Length}.");
            double[][] result =
            [
                new double[Features.Length],
                new double[Features.Length],
                new double[Features.Length]
            ];
            for (int i = 0; i < rules.Length; i++)
            {
                JsonElement rule = rules[i];
                int number = rule.GetProperty("number").GetInt32();
                string id = rule.GetProperty("id").GetString() ?? string.Empty;
                if (!string.Equals(id, Features[i].Id, StringComparison.Ordinal))
                    throw new InvalidDataException($"{source}: rule order differs from the compiled detector at position {i + 1}.");
                JsonElement weights = rule.GetProperty("breeze").GetProperty("weights");
                result[0][i] = weights.GetProperty("soft").GetDouble();
                result[1][i] = weights.GetProperty("standard").GetDouble();
                result[2][i] = weights.GetProperty("hard").GetDouble();
                if (!result.All(profile => double.IsFinite(profile[i])))
                    throw new InvalidDataException($"{source}: {id} contains a non-finite Breeze weight.");
            }
            return result;
        }
    }
    public static double ResearchWeight(string id)
    {
        if (ResearchWeights.TryGetValue(id, out double value)) return value;
        return Features.First(f=>f.Id==id).Weight;
    }
    public static double NasdaqRepairDelayedValue(bool active, int barsSinceSignal)
    {
        if (!active || barsSinceSignal < EventCatalogParameters.Int("NasdaqRepair", "ScoreStartAge") ||
            barsSinceSignal >= EventCatalogParameters.Int("NasdaqRepair", "ScoreEndAge")) return 0;
        return barsSinceSignal < EventCatalogParameters.Int("NasdaqRepair", "ScoreFadeAge")
            ? 1.0 : EventCatalogParameters.Number("NasdaqRepair", "ScoreFadeMultiplier");
    }

    public static void ApplyNasdaqRepair(Row row, bool active, int barsSinceSignal)
    {
        row.Values["B15"] = NasdaqRepairDelayedValue(active, barsSinceSignal);
    }

    public static void ApplyVxnReversal(Row row, double lifecycleValue)
    {
        row.Values["B16"] = Math.Clamp(lifecycleValue, 0.0, 1.0);
    }
    public static bool IsSearch(string id) => ResearchWeight(id) != 0;
    public static readonly int[] SearchIndexes = Enumerable.Range(0,Features.Length).Where(i=>IsSearch(Features[i].Id)).ToArray();
    private static readonly HashSet<int> SearchIndexSet = SearchIndexes.ToHashSet();
    public static (double Min,double Max,double Step) ResearchRange(string id)
    {
        double current = ResearchWeight(id);
        if (current == 0) throw new ArgumentOutOfRangeException(nameof(id), id, "Zero-weight features are present but excluded from alpha.12 optimization");
        return current > 0
            ? (Math.Max(0,current-5),current+5,5)
            : (current-5,Math.Min(0,current+5),5);
    }

    public sealed class Row
    {
        public DateTime Date;
        public double Open, High, Low, Close;
        public double[] E = new double[4], R = new double[2], B = new double[4], BO = new double[4];
        public double Atr, Body, Front, Curve, FarCurve, Spot, F1, Dte, Zw, Zs, ZwAge, ZsAge, ZwSignal, ZsSignal, Classic, Titanic, TitanicRun;
        public double OldHold = double.NaN;
        public bool Complete, Ready;
        public double FixedContribution;
        public Dictionary<string, double> Values = new(StringComparer.Ordinal);
        public Dictionary<string, double> Details = new(StringComparer.Ordinal);
        public double Get(string id) => Values.TryGetValue(id, out double x) ? x : double.NaN;
    }
    private static readonly object Gate = new();
    private static string _cacheKey = "";
    private static List<Row>? _cache;
    private static readonly string[] RequiredFiles = { "SPY.csv", "sp500_sma50.csv", "sp500_sma100.csv", "sp500_sma200.csv", "nasdaq100_sma100.csv", "zweig_breadth_thrust.csv", "titanic_sentiment.csv" };
    public static IReadOnlyList<Row> LoadCached(string directory, string curvePath)
    {
        lock (Gate)
        {
            var files = RequiredFiles.Select(f => Path.Combine(directory, f)).Append(curvePath).ToList();
            string old = Path.Combine(directory, "hold_confidence.csv");
            if (File.Exists(old)) files.Add(old);
            string key = string.Join(";", files.Select(p => { var f = new FileInfo(p); return f.FullName + "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks; }));
            if (_cache != null && _cacheKey == key) return _cache;
            var rows = Load(directory, curvePath); Build(rows);
            _cacheKey = key; _cache = rows;
            return rows;
        }
    }

    // Header-based CSV with quoted fields and explicit missing values. No ordinal-column assumptions.
    public static List<Dictionary<string, string>> ReadCsv(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Required source export not found", path);
        var result = new List<Dictionary<string, string>>();
        string[]? header = null;
        foreach (string line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var fields = new List<string>(); var b = new StringBuilder(); bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { b.Append('"'); i++; } else quoted = !quoted; }
                else if (c == ',' && !quoted) { fields.Add(b.ToString().Trim()); b.Clear(); }
                else b.Append(c);
            }
            if (quoted) throw new FormatException("Unclosed CSV quote: " + path);
            fields.Add(b.ToString().Trim());
            if (header == null) { header = fields.Select(x => x.Trim('\uFEFF')).ToArray(); continue; }
            if (fields.Count != header.Length) throw new FormatException("CSV column count mismatch: " + path);
            result.Add(header.Select((h, i) => (h, i)).ToDictionary(x => x.h, x => fields[x.i], StringComparer.Ordinal));
        }
        if (result.Count == 0) throw new InvalidDataException("No source rows: " + path);
        return result;
    }
    private static DateTime Date(Dictionary<string,string> r) => DateTime.ParseExact(r["Date"], "yyyy-MM-dd", CultureInfo.InvariantCulture).Date;
    private static double Num(Dictionary<string,string>? r, string key)
    {
        if (r == null || !r.TryGetValue(key, out string? s) || string.IsNullOrWhiteSpace(s)) return double.NaN;
        if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double x) || !double.IsFinite(x))
            throw new FormatException("Invalid number in " + key + ": " + s);
        return x;
    }
    private static Dictionary<DateTime, Dictionary<string,string>> Dated(string path) => ReadCsv(path).ToDictionary(Date);
    public static List<Row> Load(string directory, string curvePath)
    {
        var spy = Dated(Path.Combine(directory, "SPY.csv"));
        string[] names = { "sp500_sma50.csv", "sp500_sma100.csv", "sp500_sma200.csv", "nasdaq100_sma100.csv" };
        var breadth = names.Select(f => Dated(Path.Combine(directory,f))).ToArray();
        var z = ReadCsv(Path.Combine(directory,"zweig_breadth_thrust.csv")).ToDictionary(r => (Date(r), r["Mode"]));
        var ti = Dated(Path.Combine(directory,"titanic_sentiment.csv"));
        var curves = Dated(curvePath);
        string oldPath = Path.Combine(directory,"hold_confidence.csv");
        var old = File.Exists(oldPath)
            ? ReadCsv(oldPath).Where(row => !(string.IsNullOrEmpty(row["Date"]) &&
                row.TryGetValue("DataState", out string? state) && state == "Unavailable" &&
                row.TryGetValue("ScoreKnown", out string? known) && known == "0")).ToDictionary(Date)
            : new Dictionary<DateTime, Dictionary<string, string>>();
        var rows = new List<Row>();
        foreach (var entry in spy.OrderBy(x => x.Key))
        {
            DateTime date = entry.Key; var data = entry.Value;
            var r = new Row { Date = date, Open = Num(data,"Open"), High = Num(data,"High"), Low = Num(data,"Low"), Close = Num(data,"Close") };
            if (!new[]{r.Open,r.High,r.Low,r.Close}.All(x => double.IsFinite(x) && x>0) || r.Low>Math.Min(r.Open,r.Close) || r.High<Math.Max(r.Open,r.Close))
                throw new InvalidDataException("Invalid SPY OHLC " + date.ToString("yyyy-MM-dd"));
            for (int j = 0; j < 4; j++)
            {
                breadth[j].TryGetValue(date, out var br); r.B[j] = Num(br,"Close"); r.BO[j] = Num(br,"Open");
                if (new[]{r.B[j],r.BO[j]}.Any(x => double.IsFinite(x) && (x<0 || x>100))) throw new InvalidDataException("Breadth outside 0..100");
            }
            z.TryGetValue((date,"Working"), out var zw); z.TryGetValue((date,"Strong"), out var zs);
            r.Zw = Num(zw,"ZweigDensity"); r.Zs = Num(zs,"ZweigDensity");
            r.ZwAge = Num(zw,"BarsSinceSignal"); r.ZsAge = Num(zs,"BarsSinceSignal");
            r.ZwSignal = Num(zw,"Signal"); r.ZsSignal = Num(zs,"Signal"); r.Classic = Num(zw,"ClassicSignal");
            ti.TryGetValue(date,out var t); r.Titanic=Num(t,"Signal"); r.TitanicRun=Num(t,"RunLength");
            old.TryGetValue(date,out var oh); r.OldHold=Num(oh,"HoldConfidencePct");
            curves.TryGetValue(date, out var v); r.Spot=Num(v,"M0_VIX");
            var contracts = new List<(double Dte,double Price)>();
            for (int k = 1; k <= 12; k++)
            {
                double days = Num(v,$"M{k}_Days"), price=Num(v,$"M{k}_Price");
                if (double.IsFinite(days) && double.IsFinite(price) && days>0 && days<=180 && price>0) contracts.Add((days,price));
            }
            contracts.Sort((a,b)=>a.Dte.CompareTo(b.Dte));
            r.Front=r.Curve=r.FarCurve=r.F1=r.Dte=double.NaN;
            if (contracts.Count>=2)
            {
                r.F1=contracts[0].Price; r.Dte=contracts[0].Dte; r.Front=100*(contracts[1].Price/r.F1-1);
                var spreads=Enumerable.Range(1,contracts.Count-1).Select(k=>100*(contracts[k].Price/contracts[k-1].Price-1)).ToArray();
                r.Curve=spreads.Select(x=>(double)Math.Sign(x)).Average();
                if(spreads.Length>1) r.FarCurve=spreads.Skip(1).Average();
            }
            r.Complete=r.B.Concat(r.BO).Concat(new[]{r.Front,r.Curve,r.FarCurve,r.Spot,r.F1,r.Dte,r.Zw,r.Zs,r.ZwSignal,r.ZsSignal,r.Classic,r.Titanic,r.TitanicRun}).All(double.IsFinite);
            rows.Add(r);
        }
        return rows;
    }

    private static double Clip(double x) => Math.Clamp(x,0,1);
    private static double Flag(bool x) => x ? 1 : 0;
    private static bool Up(double p,double pl,double c,double cl) => p<=pl && c>cl;
    private static bool Down(double p,double pl,double c,double cl) => p>=pl && c<cl;
    private static double Median(IEnumerable<double> values) { var a=values.OrderBy(x=>x).ToArray(); return a.Length%2==0 ? (a[a.Length/2-1]+a[a.Length/2])/2 : a[a.Length/2]; }
    private static double[] Ema(double[] c,int n) { var a=new double[c.Length]; if(c.Length==0)return a; a[0]=c[0]; double k=2.0/(n+1); for(int i=1;i<c.Length;i++)a[i]=k*c[i]+(1-k)*a[i-1]; return a; }
    public static double[] MyRsi(double[] c,int period)
    {
        var s=new double[c.Length]; var r=Enumerable.Repeat(double.NaN,c.Length).ToArray();
        if(c.Length==0)return r; s[0]=c[0]; if(c.Length>1)s[1]=c[1];
        int smoothing=EventCatalogParameters.Int("MyRsi", "MyRsiSmoothPeriod");
        double a=Math.Exp(-Math.Sqrt(2)*Math.PI/smoothing), a1=-2*a*Math.Cos(Math.Sqrt(2)*Math.PI/smoothing), a2=a*a,b=(1+a1+a2)/2;
        for(int i=2;i<c.Length;i++)s[i]=b*(c[i]+c[i-1])-a1*s[i-1]-a2*s[i-2];
        double peak=1e-7, decay=Math.Pow(0.5,1.0/EventCatalogParameters.Int("MyRsi", "AgcHalfLife"));
        for(int i=Math.Max(smoothing,period);i<c.Length;i++)
        {
            double up=0,down=0;
            for(int j=0;j<period;j++){double delta=s[i-j]-s[i-j-1]; if(delta>0)up+=delta; else down-=delta;}
            double raw=up+down==0 ? 0 : (up-down)/(up+down); peak=Math.Max(peak*decay,Math.Abs(raw)); r[i]=Math.Clamp(raw/peak,-1,1);
        }
        return r;
    }

    public static void Build(List<Row> rows)
    {
        double P(string id, string name) => EventCatalogParameters.Number(id, name);
        int I(string id, string name) => EventCatalogParameters.Int(id, name);
        int lookback = I("Rules1Core", "CompleteHistory"), warmup = I("Rules1Core", "Warmup");
        int[] emaPeriods = EventCatalogParameters.Ints("Rules1Core", "EmaPeriods");
        double[] closes=rows.Select(r=>r.Close).ToArray();
        var tradingDays=rows.Select(r=>r.Date.Date).ToHashSet();
        var spxMonthlyExpirations=AdjustedSpxMonthlyExpirations(rows,tradingDays);
        var emas=emaPeriods.Select(n=>Ema(closes,n)).ToArray();
        var slow=MyRsi(closes,I("MyRsi", "MyRsiPeriod")); var fast=MyRsi(closes,I("MyRsi", "FastMyRsiPeriod"));
        int stable=0, break20=-1, lastPickup=-1, lastRelease=-1, titanicEnd=-1, lastFastZero=-1, lastSlowZero=-1;
        double allPeak=0, legPeak=0, legTrough=0; int legDirection=0; var downLegs=new Queue<int>();
        var completedCorrections=new List<(int End,double Depth,double[] Breadth)>();
        int correctionLow=-1; double correctionDepth=0;
        for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i]; r.Values.Clear(); r.Details.Clear(); r.Ready=false;
            for(int k=0;k<4;k++)r.E[k]=emas[k][i]; r.R[0]=slow[i]; r.R[1]=fast[i];
            r.Body=100*(r.Close/r.Open-1); double pc=i==0?r.Close:rows[i-1].Close;
            r.Atr=100*Math.Max(r.High-r.Low,Math.Max(Math.Abs(r.High-pc),Math.Abs(r.Low-pc)))/r.Close;
            allPeak=Math.Max(allPeak,r.Close);
            if(i<lookback || !r.Complete || !rows.Skip(i-lookback).Take(lookback).All(x=>x.Complete))
            {
                stable=0; break20=lastPickup=lastRelease=titanicEnd=lastFastZero=lastSlowZero=-1;
                legDirection=0; downLegs.Clear(); correctionLow=-1; correctionDepth=0; completedCorrections.Clear();
                foreach(var f in Features)r.Values[f.Id]=double.NaN;
                continue;
            }
            var p=rows[i-1]; var past=rows.Skip(i-lookback).Take(lookback).ToArray();
            var prev5=past.TakeLast(I("Rules1Core","ShortWindow")).ToArray(); var prev10=past.TakeLast(I("Rules1Core","MediumWindow")).ToArray();
            bool order=r.E[0]>r.E[1]&&r.E[1]>r.E[2]&&r.E[2]>r.E[3];
            var slopes=Enumerable.Range(0,4).Select(k=>r.E[k]-p.E[k]).ToArray();
            var down=Enumerable.Range(0,4).Select(k=>Down(p.Close,p.E[k],r.Close,r.E[k])).ToArray();
            var up=Enumerable.Range(0,4).Select(k=>Up(p.Close,p.E[k],r.Close,r.E[k])).ToArray();
            double[] bd=Enumerable.Range(0,4).Select(k=>r.B[k]-p.B[k]).ToArray();
            int rising=bd.Count(x=>x>0), falling=bd.Count(x=>x<0);
            bool green=r.Close>r.Open, red=r.Close<r.Open;
            int peakWindow=I("T08", "PeakWindow");
            double peak252=rows.Skip(Math.Max(0,i-peakWindow+1)).Take(Math.Min(peakWindow,i+1)).Max(x=>x.Close), dd=100*(1-r.Close/peak252);
            double bodyMedian=Median(past.Select(x=>Math.Abs(x.Body))), atrMedian=Median(past.Select(x=>x.Atr));
            double range=r.High-r.Low, wick=Math.Min(r.Open,r.Close)-r.Low;
            bool roll=r.Date.AddDays(r.Dte).Date!=p.Date.AddDays(p.Dte).Date;
            void Set(string id,double value)=>r.Values[id]=value;
            void Yes(string id,bool value)=>Set(id,Flag(value));
            Set("T01",Flag(order)); Set("T02",slopes.Count(x=>x>0)/4.0);
            stable=order&&slopes.All(x=>x>0)&&r.Close>r.E[0]&&r.B.All(x=>x>=P("T03", "BreadthMinimum"))&&r.Atr<=P("T03", "AtrpMaximum") ? stable+1:0;
            Set("T03",Clip(stable/P("T03", "ConfirmationSessions"))); Yes("T04",slopes[0]<0&&slopes.Skip(1).All(x=>x>0)||slopes[0]<0&&slopes[1]<0&&slopes[2]>0&&slopes[3]>0);
            Set("T05",Clip((Math.Max(0,r.Close-r.E[0])+Enumerable.Range(0,3).Sum(k=>Math.Max(0,r.E[k]-r.E[k+1])))/r.Close/P("T05", "DistanceScale")));
            Yes("T06",order&&(r.E[0]-r.E[3])/r.Close<=P("T06", "ConvergenceMaximum")); Yes("T07",r.E.All(e=>r.Close<e)); Set("T08",Clip(dd/P("T08", "DrawdownScale")));
            if(legDirection==0){legPeak=legTrough=r.Close;legDirection=1;}
            if(legDirection==1){legPeak=Math.Max(legPeak,r.Close);if(r.Close<=legPeak*P("T09", "DownFactor")){downLegs.Enqueue(i);legDirection=-1;legTrough=r.Close;}}
            else{legTrough=Math.Min(legTrough,r.Close);if(r.Close>=legTrough*P("T09", "UpFactor")){legDirection=1;legPeak=r.Close;}}
            while(downLegs.Count>0&&downLegs.Peek()<i-I("T09", "Lookback")+1)downLegs.Dequeue();
            Set("T09",Clip(downLegs.Count/P("T09", "LegScale"))); Set("T10",Clip((1-r.Close/allPeak)/P("T10", "DrawdownScale")));
            Set("E01",down.Count(x=>x)/4.0); Set("E02",r.E.Count(e=>r.Low<e&&r.Close>=e)/4.0); Yes("E03",down[0]&&down[1]);
            if(down[0])break20=i; if(r.Close<r.E[1]||r.Close>=r.E[0])break20=-1;
            Yes("E04",break20>=0&&i-break20<=I("E04", "GraceSessions")); Set("E05",up.Count(x=>x)/4.0);
            int[] a={0,1,2,1}, b={1,2,3,3}; double pairCross=0;
            for(int k=0;k<4;k++){if(Up(p.E[a[k]],p.E[b[k]],r.E[a[k]],r.E[b[k]]))pairCross++;if(Down(p.E[a[k]],p.E[b[k]],r.E[a[k]],r.E[b[k]]))pairCross--;}
            Set("E06",pairCross/4); Yes("E07",down[2]&&p.Close>p.E[2]&&p.Close<p.E[1]&&past.Take(I("E07", "Lookback")).Any(x=>x.Close<x.E[2]));
            bool[] lower=r.R.Select(x=>x<=-P("MyRsi", "Saturation")).ToArray(), upper=r.R.Select(x=>x>=P("MyRsi", "Saturation")).ToArray();
            bool[] release=Enumerable.Range(0,2).Select(k=>Up(p.R[k],-P("MyRsi", "Saturation"),r.R[k],-P("MyRsi", "Saturation"))).ToArray();
            bool[] leave=Enumerable.Range(0,2).Select(k=>Down(p.R[k],P("MyRsi", "Saturation"),r.R[k],P("MyRsi", "Saturation"))).ToArray();
            Set("R01",lower.Count(x=>x)/2.0); Set("R02",upper.Count(x=>x)/2.0); Set("R03",release.Count(x=>x)/2.0); Set("R04",leave.Count(x=>x)/2.0);
            Set("R05",Enumerable.Range(0,2).Sum(k=>Flag(Up(p.R[k],0,r.R[k],0))-Flag(Down(p.R[k],0,r.R[k],0)))/2);
            if(Up(p.R[1],0,r.R[1],0))lastFastZero=i; if(Up(p.R[0],0,r.R[0],0))lastSlowZero=i;
            Yes("R06",r.R[1]>0&&r.R[0]<=0); Set("R07",upper.All(x=>x)?1:lower.All(x=>x)?-1:0); Yes("R08",leave.All(x=>x));
            Set("B01",r.B.Average()/100); Set("B02",(Clip((P("B02", "Sma50Upper")-r.B[0])/P("B02", "Sma50Range"))+Clip((P("B02", "Sma100Upper")-r.B[1])/P("B02", "Sma100Range"))+Clip((P("B02", "Sma200Upper")-r.B[2])/P("B02", "Sma200Range")))/3); Set("B03",Clip((P("B03", "Upper")-r.B[2])/P("B03", "Range")));
            Set("B04",rising/4.0); Set("B05",Enumerable.Range(0,4).Count(k=>r.B[k]>r.BO[k])/4.0);
            Yes("B06",(p.Get("R03")>0||p.Close>p.Open&&rows[i-2].Close<rows[i-2].Open)&&rising>=I("B06", "RisingBreadths")&&r.Close>=p.Close);
            var peakPast=past.OrderByDescending(x=>x.Close).First(); Set("B07",r.Close>peakPast.Close?Enumerable.Range(0,4).Count(k=>r.B[k]<peakPast.B[k])/4.0:0);
            int lowIndex=Enumerable.Range(i-lookback,lookback-I("B08", "SearchExclusion")).OrderBy(k=>rows[k].Close).First(); var low=rows[lowIndex];
            bool retest=r.Close<=low.Close*P("B08", "RetestFactor") && rows.Skip(lowIndex+1).Take(i-lowIndex-1).Any(x=>x.Close>=low.Close*P("B08", "ReboundFactor"));
            Set("B08",retest?Enumerable.Range(0,4).Count(k=>r.B[k]>low.B[k])/4.0:0);
            Set("B09",Enumerable.Range(0,4).Count(k=>rows[i-I("B09","TrendFirst")].B[k]<rows[i-I("B09","TrendSecond")].B[k]&&r.B[k]>=rows[i-I("B09","TrendFirst")].B[k]&&rows.Skip(i-I("B09","Confirmation")+1).Take(I("B09","Confirmation")).All(x=>x.B[k]>=rows.Skip(i-I("B09","TrendSecond")).Take(I("B09","ReferenceWindow")).Min(y=>y.B[k])))/4.0);
            Yes("B10",r.B[0]<P("B10", "FastWeak")&&r.B[2]>=P("B10", "SlowStrong")&&bd[2]>0); Set("B11",bd.Select(x=>Clip(x/P("B11", "ImpulseScale"))).Average()); Yes("B12",bd[3]>0&&bd.Take(3).Count(x=>x>0)<I("B12", "RisingBreadthsMaximum"));
            int plateauLookback=I("B13","Lookback"); var recent10=rows.Skip(i-plateauLookback+1).Take(plateauLookback).ToArray(); Yes("B13",r.B[2]>=P("B13", "MinimumBreadth")&&recent10.Max(x=>x.B[2])-recent10.Min(x=>x.B[2])<=P("B13", "BreadthRange")&&r.Close>rows[i-plateauLookback].Close);
            double localDd=100*(1-r.Close/rows.Skip(i-I("B14","LocalLookback")+1).Take(I("B14","LocalLookback")).Max(x=>x.Close));
            var analogues=completedCorrections.Where(x=>x.End>=i-I("B14", "AnalogueWindow")&&Math.Abs(x.Depth-localDd)<=P("B14", "DepthTolerance")).OrderBy(x=>Math.Abs(x.Depth-localDd)).ThenByDescending(x=>x.End).ToArray();
            Set("B14",localDd>=P("B14", "MinimumDrawdown")&&analogues.Length>0?Clip((analogues[0].Breadth.Average()-r.B.Average())/P("B14", "BreadthScale")):0);
            Set("B15",0); // Injected by the Nasdaq Repair lifecycle adapter when that history is available.
            Set("B16",0); // Injected by the VXN lifecycle adapter when that event history is available.
            if(localDd>=P("B14", "MinimumDrawdown")&&(correctionLow<0||localDd>correctionDepth)){correctionLow=i;correctionDepth=localDd;}
            if(correctionLow>=0&&r.Close>rows[correctionLow].Close*P("B14", "CorrectionRecoveryFactor")){completedCorrections.Add((i,correctionDepth,(double[])rows[correctionLow].B.Clone()));correctionLow=-1;correctionDepth=0;}
            Set("P01",Math.Clamp(r.Body/P("P01", "BodyScale"),-1,1)); Yes("P02",green&&r.Low<p.Low&&range>0&&wick/range>=P("P02", "WickFraction")); Set("P03",atrMedian>0?Clip(r.Atr/atrMedian-1):0);
            Yes("P04",r.Low>prev5.Max(x=>x.High));
            int run=1;while(run<I("P05", "MaximumRun")&&Math.Sign(rows[i-run].Body)==Math.Sign(r.Body)&&r.Body!=0)run++;
            Set("P05",run>=I("P05", "MinimumRun")?Math.Clamp(100*(r.Close/rows[i-run+1].Open-1)/P("P05", "ReturnScale"),-1,1):0);
            Yes("P06",range>0&&Math.Abs(r.Close-r.Open)/range<=P("P06", "BodyFraction")&&wick/range>=P("P06", "WickFraction")&&r.B[0]<P("P06", "BreadthMaximum")&&bd[0]>0);
            Set("V01",Math.Tanh(r.Front/P("V01", "SpreadScale"))); Set("V02",r.Curve); Yes("V03",r.Front<0&&r.FarCurve>=P("V03", "FarSpreadMinimum"));
            Yes("V04",!roll&&p.Front>=0&&r.Front<0); Yes("V05",!roll&&p.Front<=0&&r.Front>0);
            Set("V06",Math.Clamp((r.Spot/r.F1-1)/P("V06", "SpotScale"),-1,1)); Yes("V07",r.Dte<=I("V07", "NearExpiryDays")); Yes("V08",p.Spot>=P("V08", "HighVix")&&r.Spot<p.Spot);
            Set("Z01",(r.ZwSignal+r.ZsSignal+r.Classic)/3); Set("Z02",r.Zw/P("Z02", "DensityScale")); Yes("Z03",r.Zw>0&&r.Zs>0); Yes("Z04",r.Zw>0&&falling>=I("Z04", "FallingBreadths")&&down.Any(x=>x)&&!order);
            Yes("I01",r.Titanic==1&&p.Titanic==0); Yes("I02",r.Titanic==1&&r.TitanicRun>=I("I02", "PersistentSessions")); if(p.Titanic==1&&r.Titanic==0)titanicEnd=i;
            Yes("I03",r.Titanic==0&&titanicEnd>=0&&i-titanicEnd<=I("I03", "EndAge"));
            Yes("C01",(upper.Any(x=>x)||leave.Any(x=>x))&&order&&slopes.All(x=>x>0)&&r.Close>=r.E[0]);
            Yes("C02",dd>=P("C02", "DrawdownMinimum")&&green&&rising>=I("C02", "RisingBreadths")&&lower.All(x=>x)); Yes("C03",(release.Any(x=>x)||p.Get("R03")>0)&&green&&rising>=I("C03", "RisingBreadths"));
            Yes("C04",prev5.Any(x=>x.Get("E01")>0&&x.Close<x.E[0])&&prev5.Append(r).All(x=>x.Close>=x.E[2])&&prev5.Append(r).Any(x=>x.Low<=x.E[2]*P("C04", "Ema100TouchFactor"))&&r.Close>p.Close&&r.R[0]>p.R[0]&&r.R[0]>-P("MyRsi", "Saturation"));
            int falling20=0;for(int k=i-1;k>=i-I("C05", "MaximumPriorDecline")&&rows[k].E[0]<rows[k-1].E[0];k--)falling20++;
            int episodeStart=i-falling20;
            bool shallow=falling20>=I("C05", "MinimumDecline")&&falling20<=I("C05", "MaximumDecline")&&green&&p.Close<=p.Open&&p.Close<p.E[0]&&rows.Skip(episodeStart).Take(falling20+1).All(x=>x.Close>=x.E[1])&&rows[episodeStart-1].Get("T01")==1;
            Yes("C05",shallow); Yes("C06",up[0]&&green&&prev10.Any(x=>x.Close<x.E[1])&&prev10.Append(r).All(x=>x.Close>=x.E[2])&&prev10.Append(r).Any(x=>x.Low<=x.E[2]*P("C06", "Ema100TouchFactor")));
            bool pickup=r.Get("C05")>0||r.Get("C06")>0; Yes("C07",pickup&&lastPickup>=0&&i-lastPickup>=I("C07", "MinimumGap")&&i-lastPickup<=I("C07", "MaximumGap")); if(pickup)lastPickup=i;
            Yes("C08",p.Get("T01")==1&&p.Close>p.E[0]&&leave.All(x=>x)&&down[0]&&red&&Math.Abs(r.Body)>P("C08", "BodyMultiplier")*bodyMedian);
            Yes("C09",r.Close<r.E[0]&&r.Front>0&&r.Spot>p.Spot);
            Yes("C10",prev10.Any(x=>x.Get("C02")>0||x.Get("C03")>0)&&r.Close>p.Close&&r.Spot<p.Spot&&r.Front<0&&r.Front>p.Front&&!roll);
            Yes("C11",r.Get("P04")>0&&up.Any(x=>x)&&rising>=I("C11", "RisingBreadths")&&r.Get("V05")>0); Yes("C12",r.Get("B08")>0&&dd>=P("C12", "DrawdownMinimum")&&lower.All(x=>x)&&r.Front<0);
            bool repeat=release[0]&&lastRelease>=0&&i-lastRelease>=I("U01", "MinimumGap")&&i-lastRelease<=I("U01", "MaximumGap")&&rows.Skip(lastRelease+1).Take(i-lastRelease-1).Any(x=>x.R[0]<=-P("MyRsi", "Saturation"));
            Yes("U01",repeat&&green&&r.Body>=bodyMedian);
            r.Details["U01.B200_delta_pp"]=repeat?r.B[2]-rows[lastRelease].B[2]:double.NaN; if(release[0])lastRelease=i;
            Yes("U02",p.Get("T01")==1&&p.E.All(e=>p.Close>e)&&p.Front>0&&p.Zw==P("U02", "PriorZweigDensity")&&r.Get("E03")>0&&r.Get("V04")>0);
            Yes("U03",spxMonthlyExpirations.Contains(r.Date.Date));
            r.Details["ATRP1"]=r.Atr; r.Details["Drawdown252Pct"]=dd; r.Details["FrontSpreadPct"]=r.Front; r.Details["FrontRoll"]=Flag(roll);
            r.Details["EMA20GraceAge"]=break20<0?double.NaN:i-break20;
            r.Details["EMA20GraceCompleted"]=Flag(break20>=0&&i-break20>=3);
            r.Details["StableDays"]=stable; r.Details["FastZeroAge"]=lastFastZero<0?double.NaN:i-lastFastZero; r.Details["SlowZeroAge"]=lastSlowZero<0?double.NaN:i-lastSlowZero;
            for(int k=0;k<4;k++){r.Details[$"Breadth{k}.close"]=r.B[k];r.Details[$"Breadth{k}.change_pp"]=bd[k];r.Details[$"EMA{emaPeriods[k]}.slope"]=slopes[k];}
            foreach(var f in Features)
                if(!r.Values.TryGetValue(f.Id,out double value)||!double.IsFinite(value)||value < -1.000001||value>1.000001)throw new InvalidOperationException("Invalid feature "+f.Id+" "+r.Date);
            r.FixedContribution=0;
            for(int k=0;k<Features.Length;k++)if(!SearchIndexSet.Contains(k))r.FixedContribution+=ResearchWeight(Features[k].Id)*r.Get(Features[k].Id);
            // Compute history states during warm-up, but do not trade them.
            r.Ready=i>=warmup;
        }
    }

    private static HashSet<DateTime> AdjustedSpxMonthlyExpirations(List<Row> rows,HashSet<DateTime> tradingDays)
    {
        var result=new HashSet<DateTime>();
        if(rows.Count==0)return result;
        DateTime cursor=new(rows[0].Date.Year,rows[0].Date.Month,1), end=new(rows[^1].Date.Year,rows[^1].Date.Month,1);
        while(cursor<=end)
        {
            DateTime first=new(cursor.Year,cursor.Month,1);
            int offset=((int)DayOfWeek.Friday-(int)first.DayOfWeek+7)%7;
            DateTime expiry=first.AddDays(offset+14);
            for(int attempts=0;attempts<10;attempts++)
            {
                bool knownLoadedDay=tradingDays.Contains(expiry.Date);
                bool futureRegularDay=expiry.Date>rows[^1].Date.Date&&IsRegularUsTradingDay(expiry.Date);
                if(knownLoadedDay||futureRegularDay)break;
                expiry=expiry.AddDays(-1);
            }
            if(tradingDays.Contains(expiry.Date))result.Add(expiry.Date);
            cursor=cursor.AddMonths(1);
        }
        return result;
    }
    private static bool IsRegularUsTradingDay(DateTime date)
    {
        date=date.Date;if(date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)return false;
        DateTime Observed(DateTime h)=>h.DayOfWeek==DayOfWeek.Saturday?h.AddDays(-1):h.DayOfWeek==DayOfWeek.Sunday?h.AddDays(1):h;
        DateTime Nth(int month,DayOfWeek day,int n){DateTime first=new(date.Year,month,1);return first.AddDays(((int)day-(int)first.DayOfWeek+7)%7+7*(n-1));}
        DateTime Last(int month,DayOfWeek day){DateTime last=new(date.Year,month,DateTime.DaysInMonth(date.Year,month));return last.AddDays(-(((int)last.DayOfWeek-(int)day+7)%7));}
        var holidays=new HashSet<DateTime>{Observed(new(date.Year,1,1)),Nth(1,DayOfWeek.Monday,3),Nth(2,DayOfWeek.Monday,3),EasterSunday(date.Year).AddDays(-2),Last(5,DayOfWeek.Monday),Observed(new(date.Year,7,4)),Nth(9,DayOfWeek.Monday,1),Nth(11,DayOfWeek.Thursday,4),Observed(new(date.Year,12,25))};
        if(date.Year>=2022)holidays.Add(Observed(new(date.Year,6,19)));return !holidays.Contains(date);
    }
    private static DateTime EasterSunday(int year)
    {
        int a=year%19,b=year/100,c=year%100,d=b/4,e=b%4,f=(b+8)/25,g=(b-f+1)/3,h=(19*a+b-d-g+15)%30,i=c/4,k=c%4,l=(32+2*e+2*i-h-k)%7,m=(a+11*h+22*l)/451;
        int month=(h+l-7*m+114)/31,day=(h+l-7*m+114)%31+1;return new(year,month,day);
    }
    public static double[] Score(IReadOnlyList<Row> rows,double[] weights,double bias,double alpha)
    {
        if(weights.Length!=Features.Length||weights.Any(x=>!double.IsFinite(x))||!double.IsFinite(bias)||!double.IsFinite(alpha)||alpha<=0||alpha>1)throw new ArgumentException("Invalid score settings");
        double previous=double.NaN; var result=new double[rows.Count];
        for(int i=0;i<rows.Count;i++)
        {
            var r=rows[i]; if(!r.Ready){result[i]=double.NaN;previous=double.NaN;continue;}
            double value=ScoreRow(r,weights,bias);
            if(double.IsFinite(previous))value=alpha*value+(1-alpha)*previous;
            result[i]=value; previous=value;
        }
        return result;
    }
    public static double ScoreRow(Row row,double[] weights,double bias)
    {
        if(!row.Ready || weights.Length!=Features.Length || weights.Any(x=>!double.IsFinite(x)) || !double.IsFinite(bias))
            return double.NaN;
        double value=bias;
        for(int k=0;k<Features.Length;k++)value+=weights[k]*row.Get(Features[k].Id);
        return Math.Clamp(value,0,100);
    }
    public static double ScoreRowFast(Row row,double[] searchWeights,double bias)
    {
        double value=bias+row.FixedContribution;
        for(int p=0;p<SearchIndexes.Length;p++)value+=searchWeights[p]*row.Get(Features[SearchIndexes[p]].Id);
        return Math.Clamp(value,0,100);
    }
    public static int Contracts(double percent,int maximum)
    {
        if(!double.IsFinite(percent)||maximum<1)throw new ArgumentException("Invalid target/size");
        return (int)Math.Round(Math.Clamp(percent,0,100)*maximum/100,MidpointRounding.AwayFromZero);
    }
    public static int TradingContracts(double percent,int engine,int level,int maximum=10)
    {
        if(engine is not (0 or 1) || level<0 || level>100)throw new ArgumentException("Invalid engine/level");
        return engine==0 ? Contracts(percent,maximum) : percent>=level ? maximum : 0;
    }
}

// Shared by the Wealth-Lab strategy, Breeze and linked calculation tests.
internal static class EventCatalogParameters
{
    private static readonly Lazy<JsonElement> Root = new(() => Load("BreezeEventCatalog.json"));
    private static readonly Lazy<JsonElement> Rules1 = new(() => Load("BreezeRules.json"));
    private static readonly Lazy<JsonElement> Rules2 = new(() => Load("BreezeRules2.json"));
    internal static JsonElement Scoring(string model) => Rules(model).GetProperty("scoring");
    internal static JsonElement Rules(string model) => model == "Rules2" ? Rules2.Value : Rules1.Value;
    internal static void ValidateOperationalWeights(string model)
    {
        foreach (var entry in Entries.EnumerateArray().Where(e => e.TryGetProperty("operational", out var flag) && flag.GetBoolean()))
        {
            string id = entry.GetProperty("id").GetString()!;
            var weights = Rules(model).GetProperty("operational_events").GetProperty(id).GetProperty("weights");
            foreach (string profile in new[] { "soft", "standard", "hard" })
            {
                double value = weights.GetProperty(profile).GetDouble();
                if (!double.IsFinite(value) || (value != 0 && (model != "Rules1" || id != "B17")))
                    throw new InvalidDataException($"{model}: no accepted nonzero scoring formula for operational event {id}.");
            }
        }
    }
    internal static JsonElement Calculations => Root.Value.GetProperty("calculations");
    internal static JsonElement Entries => Root.Value.GetProperty("entries");
    internal static JsonElement Notifications => Root.Value.GetProperty("notifications");
    internal static JsonElement Section(string name) => Root.Value.GetProperty("calculations").GetProperty(name);
    internal static JsonElement Entry(string id) => Root.Value.GetProperty("entries").EnumerateArray()
        .Single(entry => entry.GetProperty("id").GetString() == id);
    internal static int Int(string section, string name) => Section(section).GetProperty(name).GetInt32();
    internal static double Number(string section, string name)
    {
        double value = Section(section).GetProperty(name).GetDouble();
        if (!double.IsFinite(value)) throw new InvalidDataException($"Invalid parameter {section}.{name}");
        return value;
    }
    internal static bool Bool(string section, string name) => Section(section).GetProperty(name).GetBoolean();
    internal static int[] Ints(string section, string name) => Section(section).GetProperty(name).EnumerateArray().Select(x => x.GetInt32()).ToArray();

    private static JsonElement Load(string fileName)
    {
        Assembly assembly = typeof(EventCatalogParameters).Assembly;
        string path = Path.Combine(Path.GetDirectoryName(assembly.Location) ?? AppContext.BaseDirectory, fileName);
        using Stream stream = File.Exists(path) ? File.OpenRead(path) :
            assembly.GetManifestResourceStream(assembly.GetManifestResourceNames().SingleOrDefault(n => n.EndsWith(fileName, StringComparison.Ordinal))
                ?? throw new FileNotFoundException(fileName, path)) ?? throw new InvalidDataException(fileName);
        using JsonDocument document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }
}
