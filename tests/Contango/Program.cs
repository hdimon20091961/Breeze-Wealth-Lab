// Integration smoke test for the VIX term-structure data pipeline.
using BreezeVL;

string source = args.ElementAtOrDefault(0) ?? @"D:\fear_greed_close\VIX";
string? output = args.ElementAtOrDefault(1);
string spyCalendarPath = args.ElementAtOrDefault(2) ?? @"D:\fear_greed_close\Breeze\SPY.csv";
VixTermStructureStore store = VixTermStructureStore.BuildIndex(source, CancellationToken.None);
HashSet<DateTime> tradingDates = File.ReadLines(spyCalendarPath)
    .Skip(1)
    .Select(line => line.Split(',', 2)[0])
    .Where(value => DateTime.TryParse(value, out _))
    .Select(DateTime.Parse)
    .Select(date => date.Date)
    .ToHashSet();
store.SetTradingCalendar(tradingDates);

string spotSource = args.ElementAtOrDefault(3) ?? @"D:\fear_greed_close\vix_term_structure.csv";
if (File.Exists(spotSource))
{
    store.SetSpotVix(File.ReadLines(spotSource).Skip(1).Select(line => line.Split(','))
        .Where(parts => parts.Length >= 2 && DateTime.TryParse(parts[0], out _) &&
                        double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out _))
        .Select(parts => (DateTime.Parse(parts[0]).Date,
            double.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture))));
}

foreach (DateTime requested in new[]
         {
             new DateTime(2017, 11, 17),
             new DateTime(2020, 3, 23),
             new DateTime(2026, 10, 9)
         })
{
    VixTermSnapshot snapshot = store.GetExact(requested);
    if (snapshot.Points.Count < 2 || snapshot.Points.Any(point => point.Price <= 0))
        throw new InvalidDataException($"Invalid term structure for {requested:yyyy-MM-dd}");
    Console.WriteLine(
        $"{requested:yyyy-MM-dd} -> {snapshot.TradeDate:yyyy-MM-dd}: " +
        $"{snapshot.Points.Count} contracts, 30d={snapshot.Price30:0.0000}, " +
        $"60d={snapshot.Price60:0.0000}, contango={snapshot.Contango30To60:P2}");
}

if (store.GetExact(new DateTime(2017, 11, 17)).SpotVix is null)
    throw new InvalidDataException("Exact-date spot VIX lookup failed.");
foreach (DateTime invalid in new[] { new DateTime(2017, 11, 18), new DateTime(2026, 1, 19) })
{
    try
    {
        store.GetExact(invalid);
        throw new InvalidDataException($"Non-trading date {invalid:yyyy-MM-dd} was accepted.");
    }
    catch (InvalidOperationException)
    {
        // Expected: weekends and exchange holidays are not state dates.
    }
}

VixCurveStateSeries states = store.BuildStateSeries(CancellationToken.None);
if (states.Points.Count < 2500 || states.Points.Any(point => point.AdjacentPairCount < 1))
    throw new InvalidDataException("Contango state history is incomplete.");
if (states.Points.Any(point => !tradingDates.Contains(point.Date)) ||
    states.Points.Any(point => point.Date == new DateTime(2026, 1, 19)))
    throw new InvalidDataException("A non-SPY date entered the Contango state sequence.");
VixCurveStatePoint january20 = states.Points.Single(point => point.Date == new DateTime(2026, 1, 20));
if (january20.State != VixCurveState.StrongContango || january20.TransitionConfirmationApplied)
    throw new InvalidDataException("The 2026-01-19 holiday still changes the 2026-01-20 state.");
VixCurveStatePoint covid = states.Points.MinBy(point => Math.Abs((point.Date - new DateTime(2020, 3, 23)).Ticks))!;
if (covid.State != VixCurveState.StrongBackwardation || covid.CurveRegimeScore > -0.60)
    throw new InvalidDataException($"Expected broad backwardation near 2020-03-23, got {covid.State}.");
if (covid.AdjustmentExplanation.Contains("геометрия контанго восстановилась", StringComparison.Ordinal))
    throw new InvalidDataException("The recovered-contango explanation must not appear during backwardation.");
VixCurveStatePoint calm = states.Points.MinBy(point => Math.Abs((point.Date - new DateTime(2017, 11, 17)).Ticks))!;
if (calm.State != VixCurveState.StrongContango || calm.CurveRegimeScore < 0.60)
    throw new InvalidDataException($"Expected strong contango near 2017-11-17, got {calm.State}.");
int svxyCandidates = states.Points.Count(point => point.SvxyBuyCandidate);
if (svxyCandidates < 50)
    throw new InvalidDataException("Too few VIX-curve exits were marked as SVXY candidates.");
if (states.Points.Any(point =>
        point.CurveRegimeScore <= -0.18 && point.SvxyRecommendation != SvxyRecommendation.Neutral))
    throw new InvalidDataException("SVXY recommendation remained active after VIX curve returned to red.");
if (states.Points.Any(point => point.SvxyBarsSinceCandidate is < 0))
    throw new InvalidDataException("SVXY bars-since-candidate became negative.");
if (states.Points.Any(point =>
        point.SvxyRecommendation == SvxyRecommendation.Buy &&
        point.SvxyBarsSinceCandidate is not (>= 1 and <= 60)))
    throw new InvalidDataException("SVXY Buy/Hold state is outside the validated 1..60 bar window.");
if (states.Points.Any(point =>
        point.SvxyRecommendation == SvxyRecommendation.ExtendedHold &&
        point.SvxyBarsSinceCandidate is not > 60))
    throw new InvalidDataException("SVXY ExtendedHold state began before bar 61.");
if (states.Points.Any(point =>
        point.SvxyBuyCandidate != (point.SvxyRecommendation == SvxyRecommendation.StrongBuy)))
    throw new InvalidDataException("SVXY candidate day and StrongBuy ribbon state are not aligned.");
if (!states.Points.Any(point => point.SvxyRecommendation == SvxyRecommendation.ExtendedHold &&
        point.SvxyBarsSinceCandidate > 60))
    throw new InvalidDataException("No extended SVXY hold survived the corrected curve calculation.");
if (!states.Points.Any(point => point.LegacyState != point.State))
    throw new InvalidDataException("The New and Old curve histories never differ.");

VixTermPoint[] june24 =
[
    new(22, 14.3967), new(57, 15.2751), new(85, 16.0899),
    new(113, 18.4474), new(148, 17.4511), new(176, 17.4619)
];
VixTermPoint[] june25 =
[
    new(21, 14.0770), new(56, 14.9865), new(84, 15.8488),
    new(112, 18.2478), new(147, 17.4000), new(175, 17.3008)
];
VixCurveStatePoint corrected24 = VixCurveStateClassifier.Classify(new(2024, 6, 24), june24, 13.33);
VixCurveStatePoint corrected25 = VixCurveStateClassifier.Classify(new(2024, 6, 25), june25, 12.84);
if (corrected24.LegacyState != VixCurveState.StrongContango ||
    corrected25.LegacyState != VixCurveState.Contango ||
    corrected24.State != VixCurveState.StrongContango ||
    corrected25.State != VixCurveState.StrongContango)
    throw new InvalidDataException("The 24/25 June tolerance regression was not corrected.");
if (corrected25.IgnoredMinorInversions < 1)
    throw new InvalidDataException("The small far-tail inversion was not documented.");

VixCurveStatePoint spotStress = VixCurveStateClassifier.Classify(new(2024, 6, 24), june24, 19.0);
if (!spotStress.SpotStress || spotStress.State == VixCurveState.StrongContango ||
    !spotStress.AdjustmentExplanation.Contains("рыночный стресс", StringComparison.Ordinal))
    throw new InvalidDataException("Spot VIX above M1 did not cap and explain strong contango.");

VixTermPoint[] expiringFront =
[
    new(1, 24.7417), new(29, 22.6881), new(60, 22.6529),
    new(91, 22.8088), new(120, 22.6567), new(151, 22.6973)
];
VixCurveStatePoint substitutedFront = VixCurveStateClassifier.Classify(
    new(2026, 11, 17), expiringFront, 25.46);
if (!substitutedFront.ExpiringM1PriceSubstituted ||
    Math.Abs((substitutedFront.OriginalM1Price ?? double.NaN) - 24.7417) > 1e-12 ||
    Math.Abs((substitutedFront.M1Price ?? double.NaN) - 22.6881) > 1e-12 ||
    Math.Abs((substitutedFront.M2Price ?? double.NaN) - 22.6881) > 1e-12 ||
    Math.Abs(substitutedFront.M1ToM2Pct ?? double.NaN) > 1e-12 ||
    substitutedFront.AdjacentPairCount != expiringFront.Length - 1 ||
    !substitutedFront.AdjustmentExplanation.Contains("контракты и сроки не сдвигались", StringComparison.Ordinal))
    throw new InvalidDataException("Expiring M1 was not replaced by the M2 price without shifting contracts.");
VixCurveStatePoint twoDaysRemain = VixCurveStateClassifier.Classify(
    new(2026, 11, 16), expiringFront.Select((point, index) =>
        point with { DaysToExpiration = point.DaysToExpiration + 1 }).ToArray(), 25.46);
VixCurveStatePoint spotBelowM1 = VixCurveStateClassifier.Classify(
    new(2026, 11, 17), expiringFront, 24.0);
if (twoDaysRemain.ExpiringM1PriceSubstituted || spotBelowM1.ExpiringM1PriceSubstituted ||
    Math.Abs((twoDaysRemain.M1Price ?? double.NaN) - 24.7417) > 1e-12 ||
    Math.Abs((spotBelowM1.M1Price ?? double.NaN) - 24.7417) > 1e-12)
    throw new InvalidDataException("M1 price substitution escaped its DTE<=1 and spot>M1 conditions.");

VixTermPoint[] smallFrontInversion =
[
    new(20, 20.0000), new(50, 19.9600), new(80, 20.2000),
    new(110, 20.4000), new(140, 20.6000), new(170, 20.8000)
];
VixCurveStatePoint ordinaryFront = VixCurveStateClassifier.Classify(
    new(2026, 10, 30), smallFrontInversion, 19.4, new VixMarketStressContext(0.0, 1.0, 9.99));
VixCurveStatePoint shockedFront = VixCurveStateClassifier.Classify(
    new(2026, 10, 30), smallFrontInversion, 19.4, new VixMarketStressContext(0.0, 1.0, 10.0));
if (ordinaryFront.IgnoredMinorInversions != 1 || ordinaryFront.FallingAdjacentPairs != 1 ||
    shockedFront.IgnoredMinorInversions != 0 || !shockedFront.VixShockFrontInversion ||
    shockedFront.State != VixCurveState.Contango)
    throw new InvalidDataException("The >=10% VIX-high shock did not remove only the M1-M2 tolerance and cap New at Contango.");

var octoberShock = new Dictionary<DateTime, VixMarketStressContext>
{
    [new DateTime(2026, 10, 30)] = new(0.0, 1.0, 10.0)
};
VixCurveStatePoint october30 = store.BuildStateSeries(CancellationToken.None, octoberShock).Points
    .Single(point => point.Date == new DateTime(2026, 10, 30));
if (october30.State != VixCurveState.Contango || !october30.VixShockFrontInversion ||
    october30.TransitionConfirmationApplied)
    throw new InvalidDataException("The 2026-10-30 VIX shock still retained StrongContango for a confirmation day.");
Console.WriteLine($"Curve states: {states.Points.Count:N0}; 2017-11-17={calm.State}; 2020-03-23={covid.State}; SVXY candidates={svxyCandidates:N0}");

if (!string.IsNullOrWhiteSpace(output))
{
    Console.WriteLine(store.ExportWideCsv(output, CancellationToken.None));
    Console.WriteLine(store.ExportStateCsv(Path.ChangeExtension(output, ".states.csv"), CancellationToken.None));
    if (File.ReadLines(output).Skip(1).Select(line => line.Split(',', 2)[0])
        .Any(value => DateTime.TryParse(value, out DateTime date) && !tradingDates.Contains(date.Date)))
        throw new InvalidDataException("The wide VIX export contains non-SPY dates.");
}

Console.WriteLine($"OK: {store.TradingDateCount} SPY dates; excluded {store.ExcludedNonTradingDateCount} source files; " +
                  $"raw range {store.FirstDate:yyyy-MM-dd}..{store.LastDate:yyyy-MM-dd}");
