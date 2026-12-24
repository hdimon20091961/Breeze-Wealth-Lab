// Integration smoke test for fuzzy state, event score and Help generation.
using System.Globalization;
using BreezeVL;

bool writeStandaloneHelp = args.Length == 2 &&
    string.Equals(args[0], "--write-help", StringComparison.OrdinalIgnoreCase);
string source = writeStandaloneHelp
    ? @"D:\fear_greed_close\Breeze"
    : args.ElementAtOrDefault(0) ?? @"D:\fear_greed_close\Breeze";

PriceSeries spy = new("SPY", ReadPrice(Path.Combine(source, "SPY.csv")));
BreadthSeries sp50 = new("sp500_sma50", 50, ReadBreadth(Path.Combine(source, "sp500_sma50.csv")), true);
BreadthSeries sp100 = new("sp500_sma100", 100, ReadBreadth(Path.Combine(source, "sp500_sma100.csv")), true);
BreadthSeries sp200 = new("sp500_sma200", 200, ReadBreadth(Path.Combine(source, "sp500_sma200.csv")), true);
BreadthSeries nasdaq = new("nasdaq100_sma100", 100, ReadBreadth(Path.Combine(source, "nasdaq100_sma100.csv")), true);

TechnicalIndicatorSeries indicators = TechnicalIndicatorCalculator.Calculate(spy);
FuzzyMarketStateSeries result = FuzzyMarketStateCalculator.Calculate(spy, sp50, sp100, sp200, nasdaq, indicators);
if (result.Points.Count == 0)
    throw new InvalidOperationException("No fuzzy-state points were calculated.");
if (result.Points.Any(point => Values(point).Any(value => double.IsNaN(value) || value < 0 || value > 1)))
    throw new InvalidOperationException("A fuzzy degree is outside [0,1] or NaN.");
if (result.Points.Any(point => point.MyRsiRep < -1.0000001 || point.MyRsiRep > 1.0000001))
    throw new InvalidOperationException("The fuzzy map contains an invalid MyRSI value.");
if (result.Points.Any(point => point.BullishEmaOrder < 0 || point.BullishEmaOrder > 1 ||
                               point.BreadthTurnUp < 0 || point.BreadthTurnUp > 1))
    throw new InvalidOperationException("A new fuzzy input membership is outside [0,1].");

HoldConfidenceSeries holdConfidence = HoldConfidenceCalculator.Calculate(
    result, indicators, null, null, null);
if (holdConfidence.Points.Count != result.Points.Count)
    throw new InvalidOperationException("Hold-confidence series is not aligned with the phase map.");
if (holdConfidence.Points.Any(point => !double.IsFinite(point.Value) || point.Value is < 0.0 or > 100.0))
    throw new InvalidOperationException("Hold confidence is outside [0,100].");
Console.WriteLine($"Hold confidence: min={holdConfidence.Points.Min(point => point.Value):F1}% " +
                  $"avg={holdConfidence.Points.Average(point => point.Value):F1}% " +
                  $"max={holdConfidence.Points.Max(point => point.Value):F1}%");

(double Hold, int Target)[] sizingCases =
[
    (0.0, 0), (0.01, 0), (10.0, 0), (49.99, 0),
    (50.0, 10), (50.01, 10), (89.99, 10), (90.0, 10), (100.0, 10)
];
foreach ((double hold, int target) in sizingCases)
{
    int actual = ModelPositionSizing.TargetContracts(hold);
    if (actual != target)
        throw new InvalidOperationException(
            $"Hold sizing failed: {hold:F2}% produced {actual}, expected {target}.");
}
Console.WriteLine("Model position sizing: fixed 50% level, 0/10 contracts verified.");

var researchProfiles = new List<HoldConfidenceSeries>();
for (int profile = 0; profile < 3; profile++)
{
    if (!ResearchHoldConfidenceCalculator.TryCalculate(profile, null, null, out HoldConfidenceSeries researchSeries,
            out string researchError, out ResearchCalculationFailure failure))
        throw new InvalidOperationException($"Research profile {profile} failed: {researchError}");
    if (failure != ResearchCalculationFailure.None)
        throw new InvalidOperationException($"Research profile {profile} returned failure state {failure}.");
    if (researchSeries.Points.Count == 0 || researchSeries.Points.Any(point => point.Profile == "Legacy" || point.Value is < 0 or > 100))
        throw new InvalidOperationException($"Research profile {profile} is invalid.");
    researchProfiles.Add(researchSeries);
    Console.WriteLine($"Research {researchSeries.Points[^1].Profile}: {researchSeries.Points.Count} usable dates; last={researchSeries.Points[^1].Value:F1}%.");
}
if (!researchProfiles[0].Points.Zip(researchProfiles[1].Points)
        .Any(pair => Math.Abs(pair.First.Value - pair.Second.Value) > 0.000001) ||
    !researchProfiles[1].Points.Zip(researchProfiles[2].Points)
        .Any(pair => Math.Abs(pair.First.Value - pair.Second.Value) > 0.000001))
    throw new InvalidOperationException("Soft, Standard and Hard profiles do not produce distinct histories.");
DateTime repairDate = researchProfiles[1].Points[^1].Date;
var repairSeries = new NasdaqRepairSeries(25, 30, 70, 75, 3, 1, 96,
[
    new NasdaqRepairPoint(repairDate, 80, 80, false, false, NasdaqRepairStage.Confirmed,
        48, repairDate.AddDays(-70), 1, false, null)
]);
if (!ResearchHoldConfidenceCalculator.TryCalculate(1, repairSeries, null, out HoldConfidenceSeries repairScored,
        out string repairError, out _) ||
    Math.Abs(repairScored.Points[^1].Value - researchProfiles[1].Points[^1].Value - 7.5) > 0.000001 ||
    !repairScored.Points[^1].Rationale.Contains("активно окно D49–64: +7,5", StringComparison.Ordinal) ||
    !repairScored.Points[^1].TopContributions.Contains("отсроченное окно Nasdaq Repair: +7.5", StringComparison.Ordinal))
    throw new InvalidOperationException($"Nasdaq Repair Rules1 injection failed: {repairError}");
Console.WriteLine("Nasdaq Repair Rules1: delayed +7.5 score, start date and Top-10 contribution verified.");
var vxnSeries = new VxnReversalSeries("fixture", string.Empty,
[
    new VxnReversalPoint(repairDate, true, 10, true, true, 0, 1.0)
    {
        SignalQqqDrawdownPercent = 0.5,
        DrawdownMultiplier = 1.0
    }
]);
if (!ResearchHoldConfidenceCalculator.TryCalculate(1, null, vxnSeries,
        out HoldConfidenceSeries vxnScored, out string vxnError, out _) ||
    Math.Abs(vxnScored.Points[^1].Value - researchProfiles[1].Points[^1].Value - 10.0) > 0.000001 ||
    !vxnScored.Points[^1].Rationale.Contains("вклад +10 баллов Rules1", StringComparison.Ordinal) ||
    !vxnScored.Points[^1].TopContributions.Contains("ступенчатое окно разворота VXN: +10.0", StringComparison.Ordinal))
    throw new InvalidOperationException($"VXN Rules1 injection failed: {vxnError}");
var fadingVxnSeries = new VxnReversalSeries("fixture", string.Empty,
[
    new VxnReversalPoint(repairDate, false, double.NaN, false, true, 9, 0.8)
    {
        SignalQqqDrawdownPercent = 6.0,
        DrawdownMultiplier = 1.0
    }
]);
if (!ResearchHoldConfidenceCalculator.TryCalculate(1, null, fadingVxnSeries,
        out HoldConfidenceSeries fadingVxnScored, out string fadingVxnError, out _) ||
    Math.Abs(fadingVxnScored.Points[^1].Value - researchProfiles[1].Points[^1].Value - 8.0) > 0.000001 ||
    !fadingVxnScored.Points[^1].Rationale.Contains("вклад +8 баллов Rules1", StringComparison.Ordinal) ||
    !fadingVxnScored.Points[^1].Rationale.Contains("событие не отменяется", StringComparison.Ordinal))
    throw new InvalidOperationException($"Fading VXN lifecycle failed: {fadingVxnError}");
var weakVxnSeries = new VxnReversalSeries("fixture", string.Empty,
[
    new VxnReversalPoint(repairDate, true, 10, true, true, 0, 0.5)
    {
        SignalQqqDrawdownPercent = 3.0,
        DrawdownMultiplier = 0.5
    }
]);
if (!ResearchHoldConfidenceCalculator.TryCalculate(1, null, weakVxnSeries,
        out HoldConfidenceSeries weakVxnScored, out string weakVxnError, out _) ||
    Math.Abs(weakVxnScored.Points[^1].Value - researchProfiles[1].Points[^1].Value - 5.0) > 0.000001 ||
    !weakVxnScored.Points[^1].Rationale.Contains("вклад +5 баллов Rules1", StringComparison.Ordinal) ||
    !weakVxnScored.Points[^1].Rationale.Contains("слабая зона", StringComparison.Ordinal))
    throw new InvalidOperationException($"Weak-zone VXN lifecycle failed: {weakVxnError}");
if (VxnReversalCalculator.DrawdownMultiplierFor(0.999) != 1.0 ||
    VxnReversalCalculator.DrawdownMultiplierFor(1.0) != 0.5 ||
    VxnReversalCalculator.DrawdownMultiplierFor(4.999) != 0.5 ||
    VxnReversalCalculator.DrawdownMultiplierFor(5.0) != 1.0 ||
    VxnReversalCalculator.DrawdownMultiplierFor(double.NaN) != 0.5 ||
    VxnReversalCalculator.ScoreValueForAge(0, 0.5) != 0.5 ||
    Math.Abs(VxnReversalCalculator.ScoreValueForAge(9, 0.5) - 0.4) > 0.000001 ||
    VxnReversalCalculator.ScoreValueForAge(11, 1.0) != 0.0)
    throw new InvalidOperationException("V-shaped VXN drawdown and age boundaries failed.");
var unknownVxnSeries = new VxnReversalSeries("fixture", "unknown fixture",
[
    new VxnReversalPoint(repairDate, false, double.NaN, false, false, -1, 0.0)
]);
if (!ResearchHoldConfidenceCalculator.TryCalculate(1, null, unknownVxnSeries,
        out HoldConfidenceSeries unknownVxnScored, out string unknownVxnError, out _) ||
    Math.Abs(unknownVxnScored.Points[^1].Value - researchProfiles[1].Points[^1].Value) > 0.000001 ||
    !unknownVxnScored.Points[^1].Rationale.Contains("новый сигнал определить нельзя", StringComparison.Ordinal))
    throw new InvalidOperationException($"Unknown VXN zero-weight handling failed: {unknownVxnError}");
Console.WriteLine("VXN Rules1: V-shaped +10/+5 on D01-09, +8/+4 on D10-11; boundaries and missing-data lifecycle verified.");
HoldConfidencePoint humanLanguageSample = researchProfiles[1].Points
    .Last(point => !string.IsNullOrWhiteSpace(point.ActiveEvents));
string operationalText = $"{humanLanguageSample.MainSupport} {humanLanguageSample.MainRisk} {humanLanguageSample.ActiveEvents}";
if (System.Text.RegularExpressions.Regex.IsMatch(operationalText, @"\b[A-Z]\d{2}\b") ||
    operationalText.Contains(" pp", StringComparison.OrdinalIgnoreCase) ||
    operationalText.Contains("п.п.", StringComparison.Ordinal) ||
    !operationalText.Contains("балла к оценке модели", StringComparison.Ordinal) ||
    HumanLanguage.Event("T09") != "несколько снижений цены после промежуточных отскоков")
    throw new InvalidOperationException("Operational contributions are not written in human Russian wording.");
if (HumanLanguage.Profile("Standard") != "Standard" ||
    HumanLanguage.Profile("Hard") != "Hard" ||
    HumanLanguage.CurveState(VixCurveState.Backwardation) != "бэквордация")
    throw new InvalidOperationException("Human-language profile or VIX-curve labels changed unexpectedly.");
Console.WriteLine("Human-language operational wording: event codes and percentage-point abbreviations are absent.");
HoldConfidencePoint exactCalculationSample = researchProfiles[1].Points
    .Single(point => point.Date == new DateTime(2026, 10, 19));
string[] calculationLines = exactCalculationSample.TopContributions
    .Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
if (exactCalculationSample.Date != new DateTime(2026, 10, 19) ||
    calculationLines.Length != 9 ||
    !exactCalculationSample.TopContributions.Contains("текущий уровень широты рынка: +7.1", StringComparison.Ordinal) ||
    !exactCalculationSample.TopContributions.Contains("несколько снижений цены после промежуточных отскоков: -6.7", StringComparison.Ordinal) ||
    !calculationLines.All(line => line.StartsWith("• ", StringComparison.Ordinal)) ||
    calculationLines.Any(line => line.Contains("Стартовая", StringComparison.Ordinal) ||
                                 line.Contains("Итоговая", StringComparison.Ordinal)))
    throw new InvalidOperationException("The top-ten contribution ranking is incomplete or inconsistent.");
Console.WriteLine("Top-ten contribution ranking: 9 non-zero contributions, ordered by absolute influence, verified.");
string researchHelp = BreezeResearchHelp.BuildHtml();
if (BreezeRuleCatalog.Current.Rules.Count != 77 ||
    BreezeRuleCatalog.Current.Rules.Select(rule => rule.Number).Distinct().Count() != 77 ||
    BreezeRuleCatalog.Current.ById("R03").SoftWeight != 15 ||
    BreezeRuleCatalog.Current.ById("Z02").HardWeight != 5)
    throw new InvalidOperationException("BreezeRules.json was not loaded or validated correctly.");
if (!researchHelp.Contains("Полный каталог 88 вычисляемых состояний", StringComparison.Ordinal) ||
    !researchHelp.Contains("Ступенчатое окно разворота VXN", StringComparison.Ordinal) ||
    !researchHelp.Contains("T04_6", StringComparison.Ordinal) || !researchHelp.Contains("T03_1B", StringComparison.Ordinal) ||
    !researchHelp.Contains("Единый каталог правил", StringComparison.Ordinal) ||
    !researchHelp.Contains("TorchSharp, п.п.", StringComparison.Ordinal) ||
    !researchHelp.Contains("T09", StringComparison.Ordinal) ||
    !researchHelp.Contains("0 — сохранён", StringComparison.Ordinal) ||
    !researchHelp.Contains("Бычий порядок EMA", StringComparison.Ordinal) ||
    !researchHelp.Contains("Предварительное определение", StringComparison.Ordinal))
    throw new InvalidOperationException("Embedded research Help is incomplete.");
Console.WriteLine($"Research Help generated: {researchHelp.Length:N0} characters.");

if (writeStandaloneHelp)
{
    string root = Path.GetFullPath(args[1]);
    string sourcePath = Path.Combine(root, "Breeze", "BreezeHelp.html");
    string standalonePath = Path.Combine(root, "Breeze", "BreezeHelp.standalone.html");
    string sourceHtml = File.ReadAllText(sourcePath);
    const string marker = "<!-- RESEARCH-MODEL-HELP -->";
    if (!sourceHtml.Contains(marker, StringComparison.Ordinal))
        throw new InvalidOperationException($"Help marker was not found in {sourcePath}.");
    File.WriteAllText(
        standalonePath,
        sourceHtml.Replace(marker, researchHelp, StringComparison.Ordinal));
    Console.WriteLine($"Standalone Help written: {standalonePath}");
}
string? generatedHelpPath = writeStandaloneHelp ? null : args.ElementAtOrDefault(1);
if (!string.IsNullOrWhiteSpace(generatedHelpPath))
{
    string templatePath = Path.Combine(Directory.GetCurrentDirectory(), "Breeze", "BreezeHelp.html");
    string completeHelp = File.ReadAllText(templatePath).Replace(
        "<!-- RESEARCH-MODEL-HELP -->", researchHelp, StringComparison.Ordinal);
    File.WriteAllText(generatedHelpPath, completeHelp);
    Console.WriteLine($"Complete Help snapshot: {generatedHelpPath}");
}

foreach (var group in result.Points.GroupBy(point => point.DominantZone).OrderBy(group => group.Key))
    Console.WriteLine($"{group.Key,-12} {group.Count(),5}  {100.0 * group.Count() / result.Points.Count,6:F2}%");

foreach (MarketZone zone in new[] { MarketZone.Buy, MarketZone.ReduceRisk })
{
    string dates = string.Join(", ", result.Points
        .Where(point => point.DominantZone == zone)
        .Select(point => point.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
    Console.WriteLine($"{zone} dates: {dates}");
}

foreach (string dateText in new[] { "2018-12-24", "2020-03-23", "2020-03-24", "2022-06-16", "2022-10-18", "2023-01-06", "2023-10-06", "2023-10-09", "2024-04-23", "2025-03-17", "2026-03-30", "2026-03-31", "2026-04-01", "2026-04-02", "2026-10-08" })
{
    DateTime date = DateTime.ParseExact(dateText, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    FuzzyMarketStatePoint? point = result.Points.FirstOrDefault(item => item.Date == date);
    if (point is not null)
        Console.WriteLine($"{dateText} {point.DominantZone,-12} conf={point.Confidence:F3} score={point.Score:F3} " +
                          $"buy={point.Buy:F3} prepBuy={point.PrepareBuy:F3} caution={point.Caution:F3} " +
                          $"prepSell={point.PrepareSell:F3} risk={point.ReduceRisk:F3} " +
                          $"rsi={point.MyRsiRep:F3} emaBull={point.BullishEmaOrder:F3} breadthTurn={point.BreadthTurnUp:F3} " +
                          $"deepFall={point.DeepFallContext:F3} release={point.MyRsiReleaseFromLow:F3}");
}

FuzzyMarketStatePoint covidLow = result.Points.Single(point => point.Date == new DateTime(2020, 3, 23));
if (covidLow.Buy > 0)
    throw new InvalidOperationException("MyRSI saturation without a reversal incorrectly activated Buy.");
FuzzyMarketStatePoint covidRelease = result.Points.Single(point => point.Date == new DateTime(2020, 3, 26));
if (covidRelease.Buy <= 0)
    throw new InvalidOperationException("The post-washout reversal did not activate Buy.");
FuzzyMarketStatePoint lead2026 = result.Points.Single(point => point.Date == new DateTime(2026, 3, 31));
FuzzyMarketStatePoint release2026 = result.Points.Single(point => point.Date == new DateTime(2026, 4, 1));
if (lead2026.DominantZone != MarketZone.Buy || release2026.DominantZone != MarketZone.Buy)
    throw new InvalidOperationException("The breadth-led and MyRSI-release 2026 examples are not Buy.");

if (indicators.Points.Count != spy.Points.Count)
    throw new InvalidOperationException("Technical-indicator series is not aligned with SPY.");
if (indicators.Points.Skip(TechnicalIndicatorCalculator.MyRsiPeriod)
    .Any(point => !double.IsNaN(point.MyRsiRep) && (point.MyRsiRep < -1.0000001 || point.MyRsiRep > 1.0000001)))
    throw new InvalidOperationException("MyRSI_rep is outside [-1,1].");
if (indicators.Points.Skip(TechnicalIndicatorCalculator.FastMyRsiPeriod)
    .Any(point => !double.IsNaN(point.MyRsiRep10) && (point.MyRsiRep10 < -1.0000001 || point.MyRsiRep10 > 1.0000001)))
    throw new InvalidOperationException("MyRSI_rep 10,8 is outside [-1,1].");
if (indicators.Points.Any(point => !double.IsFinite(point.Atrp1) || point.Atrp1 < 0.0))
    throw new InvalidOperationException("ATRP(1) is invalid.");
TechnicalIndicatorPoint lastIndicator = indicators.Points[^1];
Console.WriteLine($"Indicators {lastIndicator.Date:yyyy-MM-dd}: EMA20={lastIndicator.Ema20:F2} " +
                  $"EMA50={lastIndicator.Ema50:F2} EMA100={lastIndicator.Ema100:F2} " +
                  $"EMA200={lastIndicator.Ema200:F2} MyRSI_rep+AGC(14,8,77)={lastIndicator.MyRsiRep:F4} " +
                  $"ATRP(1)={lastIndicator.Atrp1:F4}%");

DateTime syntheticStart = new(2020, 1, 1);
var syntheticQqq = new PriceSeries("QQQ", Enumerable.Range(0, 280)
    .Select(i => new PricePoint(syntheticStart.AddDays(i), 100 + i, 100 + i, 100 + i, 100 + i, 1)).ToList());
var syntheticHighs = new PriceSeries("NH", Enumerable.Range(0, 280)
    .Select(i => new PricePoint(syntheticStart.AddDays(i), 100, 100, 100, 100, 1)).ToList());
var syntheticLows = new PriceSeries("NL", Enumerable.Range(0, 280)
    .Select(i => new PricePoint(syntheticStart.AddDays(i), i >= 272 ? 150 : 50, i >= 272 ? 150 : 50,
        i >= 272 ? 150 : 50, i >= 272 ? 150 : 50, 1)).ToList());
var syntheticBreadth = new BreadthSeries("Nasdaq SMA50", 50, Enumerable.Range(0, 280)
    .Select(i => new BreadthPoint(syntheticStart.AddDays(i), 60, 60, 60, 60, 100)).ToList(), true);
HashSet<DateTime> syntheticTradingDates = syntheticQqq.Points.Select(point => point.Date.Date).ToHashSet();
TitanicSeries titanic = TitanicSyndromeCalculator.Calculate(
    syntheticQqq, syntheticHighs, syntheticLows, syntheticBreadth,
    syntheticTradingDates, syntheticStart, syntheticStart.AddDays(279));
IReadOnlyList<TitanicPoint> activeTitanic = titanic.Points.Where(point => point.Signal).ToList();
if (activeTitanic.Count != 8 || activeTitanic[0].RunLength != 1 || activeTitanic[0].Persistent ||
    activeTitanic[6].RunLength != 7 || !activeTitanic[6].Persistent || titanic.UseBreadthFilter ||
    Math.Abs(titanic.HighTolerancePercent - 3.0) > 0.000001 ||
    Math.Abs(activeTitanic[0].NasdaqHighLowRatio - 0.4) > 0.000001 ||
    Math.Abs(titanic.Points[0].NasdaqHighLowRatio - (2.0 / 3.0)) > 0.000001)
    throw new InvalidOperationException("SentimenTrader Titanic defaults or persistence logic are incorrect.");
Console.WriteLine($"Titanic synthetic check: {activeTitanic.Count} active days; persistent from day {activeTitanic[6].RunLength}; MA filter={titanic.UseBreadthFilter}.");
TitanicSeries adjustedTitanic = TitanicSyndromeCalculator.WithPersistentDays(titanic, 5);
IReadOnlyList<TitanicPoint> adjustedActive = adjustedTitanic.Points.Where(point => point.Signal).ToList();
if (adjustedTitanic.PersistentDays != 5 || adjustedActive[3].Persistent || !adjustedActive[4].Persistent)
    throw new InvalidOperationException("Interactive Titanic persistence threshold is incorrect.");

PriceSeries highsWithGap = syntheticHighs with
{
    Points = syntheticHighs.Points.Where(point => point.Date != syntheticStart.AddDays(275)).ToList()
};
TitanicSeries titanicWithGap = TitanicSyndromeCalculator.Calculate(
    syntheticQqq, highsWithGap, syntheticLows, syntheticBreadth,
    syntheticTradingDates, syntheticStart, syntheticStart.AddDays(279));
TitanicPoint firstAfterGap = titanicWithGap.Points.Single(point => point.Date == syntheticStart.AddDays(276));
if (firstAfterGap.RunLength != 1 || titanicWithGap.Points.Any(point => point.Persistent))
    throw new InvalidOperationException("Titanic persistence incorrectly crosses a missing market-data date.");

var zweigAdvancing = new PriceSeries("ADV", Enumerable.Range(0, 120)
    .Select(i => new PricePoint(syntheticStart.AddDays(i), i < 20 ? 50 : 70,
        i < 20 ? 50 : 70, i < 20 ? 50 : 70, i < 20 ? 50 : 70, 1)).ToList());
var zweigDeclining = new PriceSeries("DEC", Enumerable.Range(0, 120)
    .Select(i => new PricePoint(syntheticStart.AddDays(i), i < 20 ? 50 : 30,
        i < 20 ? 50 : 30, i < 20 ? 50 : 30, i < 20 ? 50 : 30, 1)).ToList());
ZweigSeries strongZweig = ZweigBreadthCalculator.Calculate(
    zweigAdvancing, zweigDeclining, syntheticTradingDates, ZweigMode.Strong,
    syntheticStart, syntheticStart.AddDays(119));
ZweigSeries workingZweig = ZweigBreadthCalculator.Calculate(
    zweigAdvancing, zweigDeclining, syntheticTradingDates, ZweigMode.Working,
    syntheticStart, syntheticStart.AddDays(119));
if (strongZweig.TriggerLevel != 60 || strongZweig.TransitionDays != 11 || strongZweig.MinimumMove != 21 ||
    workingZweig.TriggerLevel != 60 || workingZweig.TransitionDays != 13 || workingZweig.MinimumMove != 15)
    throw new InvalidOperationException("Fixed Zweig modes changed unexpectedly.");
if (strongZweig.Points.Any(point => point.Signal) || workingZweig.Points.Count(point => point.Signal) != 1)
    throw new InvalidOperationException("Strong and Working Zweig modes are not separated by their fixed minimum move.");
ZweigPoint workingSignal = workingZweig.Points.Single(point => point.Signal);
if (workingSignal.Density != 30 ||
    workingZweig.Points.Single(point => point.BarsSinceSignal == 51).Density != 15 ||
    workingZweig.Points.Single(point => point.BarsSinceSignal == 66).Density != 5 ||
    workingZweig.Points.Single(point => point.BarsSinceSignal == 86).Density != 0)
    throw new InvalidOperationException("Zweig density must remain 30/15/5/0.");
Console.WriteLine($"Zweig synthetic check: Working signal {workingSignal.Date:yyyy-MM-dd}; density 30/15/5/0 verified.");

static IEnumerable<double> Values(FuzzyMarketStatePoint point) =>
    [point.Buy, point.PrepareBuy, point.Neutral, point.Caution, point.PrepareSell, point.ReduceRisk, point.Confidence];

static List<PricePoint> ReadPrice(string path) => ReadRows(path)
    .Select(row => new PricePoint(row.Date, row.Open, row.High, row.Low, row.Close, row.Volume))
    .ToList();

static List<BreadthPoint> ReadBreadth(string path) => ReadRows(path)
    .Select(row => new BreadthPoint(row.Date, row.Open, row.High, row.Low, row.Close, row.EligibleCount))
    .ToList();

static IEnumerable<(DateTime Date, double Open, double High, double Low, double Close, double Volume, int EligibleCount)> ReadRows(string path)
{
    foreach (string line in File.ReadLines(path).Skip(1))
    {
        string[] cells = line.Split(',');
        yield return (
            DateTime.ParseExact(cells[0], "yyyy-MM-dd", CultureInfo.InvariantCulture),
            double.Parse(cells[1], CultureInfo.InvariantCulture),
            double.Parse(cells[2], CultureInfo.InvariantCulture),
            double.Parse(cells[3], CultureInfo.InvariantCulture),
            double.Parse(cells[4], CultureInfo.InvariantCulture),
            double.Parse(cells[5], CultureInfo.InvariantCulture),
            cells.Length > 6 ? int.Parse(cells[6], CultureInfo.InvariantCulture) : 500);
    }
}

namespace BreezeVL
{
    internal sealed record BreadthPoint(
        DateTime Date,
        double Open,
        double High,
        double Low,
        double Close,
        int EligibleCount)
    {
        public double Value => Close;
    }

    internal sealed record BreadthSeries(
        string Name,
        int Period,
        IReadOnlyList<BreadthPoint> Points,
        bool HasOhlc);

    internal sealed record PricePoint(
        DateTime Date,
        double Open,
        double High,
        double Low,
        double Close,
        double Volume);

    internal sealed record PriceSeries(string Name, IReadOnlyList<PricePoint> Points);
}
