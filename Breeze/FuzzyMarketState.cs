using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
namespace BreezeVL;

internal enum MarketZone
{
    Buy,
    PrepareBuy,
    Neutral,
    Caution,
    PrepareSell,
    ReduceRisk
}

internal sealed record FuzzyMarketStatePoint(
    DateTime Date,
    MarketZone DominantZone,
    double Buy,
    double PrepareBuy,
    double Neutral,
    double Caution,
    double PrepareSell,
    double ReduceRisk,
    double Confidence,
    double Score,
    double SpyClose,
    double Drawdown,
    double Sp50,
    double Sp100,
    double Sp200,
    double Nasdaq100,
    double Ema20,
    double Ema50,
    double Ema100,
    double Ema200,
    double MyRsiRep,
    double BullishEmaOrder,
    double BreadthTurnUp,
    double DeepFallContext,
    double MyRsiReleaseFromLow,
    double EarlyBuyComplex,
    double StrongReduceRiskComplex,
    double LargeRedDay,
    string Rationale)
{
    public double Degree(MarketZone zone) => zone switch
    {
        MarketZone.Buy => Buy,
        MarketZone.PrepareBuy => PrepareBuy,
        MarketZone.Neutral => Neutral,
        MarketZone.Caution => Caution,
        MarketZone.PrepareSell => PrepareSell,
        MarketZone.ReduceRisk => ReduceRisk,
        _ => 0.0
    };
}

internal sealed record FuzzyMarketStateSeries(IReadOnlyList<FuzzyMarketStatePoint> Points);

internal static class FuzzyMarketStateCalculator
{
    private static readonly int PricePeakWindow = Catalog.Int("Fuzzy", "PricePeakWindow");
    private static readonly int BreadthPeakWindow = Catalog.Int("Fuzzy", "BreadthPeakWindow");
    private static readonly int ShortMomentumWindow = Catalog.Int("Fuzzy", "ShortMomentumWindow");
    private static readonly int MediumMomentumWindow = Catalog.Int("Fuzzy", "MediumMomentumWindow");

    private static readonly System.Text.Json.JsonElement Parameters = Catalog.Section("Fuzzy");
    private static double FuzzyParameter(string name, int index) => Parameters.GetProperty(name)[index].GetDouble();

    public static FuzzyMarketStateSeries Calculate(
        PriceSeries price,
        BreadthSeries sp50,
        BreadthSeries sp100,
        BreadthSeries sp200,
        BreadthSeries nasdaq100,
        TechnicalIndicatorSeries technicalIndicators)
    {
        var priceByDate = price.Points.ToDictionary(point => point.Date);
        var sp50ByDate = sp50.Points.ToDictionary(point => point.Date);
        var sp100ByDate = sp100.Points.ToDictionary(point => point.Date);
        var sp200ByDate = sp200.Points.ToDictionary(point => point.Date);
        var nasdaqByDate = nasdaq100.Points.ToDictionary(point => point.Date);
        var technicalByDate = technicalIndicators.Points.ToDictionary(point => point.Date);

        List<DateTime> dates = priceByDate.Keys
            .Where(date => sp50ByDate.ContainsKey(date) && sp100ByDate.ContainsKey(date) &&
                           sp200ByDate.ContainsKey(date) && nasdaqByDate.ContainsKey(date) &&
                           technicalByDate.ContainsKey(date))
            .OrderBy(date => date)
            .ToList();

        var points = new List<FuzzyMarketStatePoint>(dates.Count);
        for (int index = 0; index < dates.Count; index++)
        {
            DateTime date = dates[index];
            PricePoint spy = priceByDate[date];
            double b50 = sp50ByDate[date].Close;
            double b100 = sp100ByDate[date].Close;
            double b200 = sp200ByDate[date].Close;
            double nd100 = nasdaqByDate[date].Close;
            TechnicalIndicatorPoint technical = technicalByDate[date];

            int priceStart = Math.Max(0, index - PricePeakWindow + 1);
            double rollingPeak = dates
                .Skip(priceStart)
                .Take(index - priceStart + 1)
                .Max(item => priceByDate[item].Close);
            double drawdown = rollingPeak > 0 ? Math.Max(0.0, 1.0 - spy.Close / rollingPeak) : 0.0;
            int recentDeclineStart = Math.Max(0, index - Catalog.Int("Fuzzy", "RecentDeclineLookback"));
            double recentLow = dates
                .Skip(recentDeclineStart)
                .Take(index - recentDeclineStart + 1)
                .Min(item => priceByDate[item].Close);
            double recentDrawdown = rollingPeak > 0 ? Math.Max(drawdown, 1.0 - recentLow / rollingPeak) : drawdown;

            double priceReturn5 = Change(priceByDate, dates, index, ShortMomentumWindow, point => point.Close);
            double priceReturn10 = Change(priceByDate, dates, index, MediumMomentumWindow, point => point.Close);
            double priceReturn1 = Change(priceByDate, dates, index, 1, point => point.Close);
            double b50Delta5 = Difference(sp50ByDate, dates, index, ShortMomentumWindow, point => point.Close);
            double b100Delta5 = Difference(sp100ByDate, dates, index, ShortMomentumWindow, point => point.Close);
            double b200Delta5 = Difference(sp200ByDate, dates, index, ShortMomentumWindow, point => point.Close);
            double ndDelta5 = Difference(nasdaqByDate, dates, index, ShortMomentumWindow, point => point.Close);
            double breadthDelta5 = FuzzyParameter("breadthDelta5", 0) * b50Delta5 + FuzzyParameter("breadthDelta5", 1) * b100Delta5 + FuzzyParameter("breadthDelta5", 2) * b200Delta5 + FuzzyParameter("breadthDelta5", 3) * ndDelta5;

            double extreme50 = FallingShoulder(b50, FuzzyParameter("extreme50", 0), FuzzyParameter("extreme50", 1));
            double extreme100 = FallingShoulder(b100, FuzzyParameter("extreme100", 0), FuzzyParameter("extreme100", 1));
            double extreme200 = FallingShoulder(b200, FuzzyParameter("extreme200", 0), FuzzyParameter("extreme200", 1));
            double extremeNasdaq = FallingShoulder(nd100, FuzzyParameter("extremeNasdaq", 0), FuzzyParameter("extremeNasdaq", 1));
            double broadLow = FuzzyParameter("broadLow", 0) * extreme50 + FuzzyParameter("broadLow", 1) * extreme100 +
                              FuzzyParameter("broadLow", 2) * extreme200 + FuzzyParameter("broadLow", 3) * extremeNasdaq;

            double fastWeak = FallingShoulder(b50, FuzzyParameter("fastWeak", 0), FuzzyParameter("fastWeak", 1));
            double mediumWeak = FallingShoulder(b100, FuzzyParameter("mediumWeak", 0), FuzzyParameter("mediumWeak", 1));
            double slowWeak = FallingShoulder(b200, FuzzyParameter("slowWeak", 0), FuzzyParameter("slowWeak", 1));
            double slowStrong = RisingShoulder(b200, FuzzyParameter("slowStrong", 0), FuzzyParameter("slowStrong", 1));
            double deepDrawdown = RisingShoulder(drawdown, FuzzyParameter("deepDrawdown", 0), FuzzyParameter("deepDrawdown", 1));
            double breadthFalling = RisingShoulder(-breadthDelta5, FuzzyParameter("breadthFalling", 0), FuzzyParameter("breadthFalling", 1));
            double breadthRecovering = RisingShoulder(breadthDelta5, FuzzyParameter("breadthRecovering", 0), FuzzyParameter("breadthRecovering", 1));
            double priceRecovering = RisingShoulder(priceReturn5, 0.0, FuzzyParameter("priceRecovering", 0));
            double priceRollingOver = RisingShoulder(-priceReturn5, 0.0, FuzzyParameter("priceRollingOver", 0));
            double priceDeclining = RisingShoulder(-priceReturn10, FuzzyParameter("priceDeclining", 0), FuzzyParameter("priceDeclining", 1));
            double stabilization = 1.0 - Math.Max(breadthFalling, priceDeclining);

            // Technical context added after the author's second walkthrough.  All
            // boundaries are deliberately soft: the chart is a state map, not an
            // order generator.
            double myRsiLow = FallingShoulder(technical.MyRsiRep, FuzzyParameter("myRsiLow", 0), FuzzyParameter("myRsiLow", 1));
            double myRsiHigh = RisingShoulder(technical.MyRsiRep, FuzzyParameter("myRsiHigh", 0), FuzzyParameter("myRsiHigh", 1));
            double previousMyRsi = index == 0
                ? technical.MyRsiRep
                : technicalByDate[dates[index - 1]].MyRsiRep;
            double previousFastMyRsi = index == 0
                ? technical.MyRsiRep10
                : technicalByDate[dates[index - 1]].MyRsiRep10;
            double priorLow = FallingShoulder(previousMyRsi, FuzzyParameter("priorLow", 0), FuzzyParameter("priorLow", 1));
            double priorHigh = RisingShoulder(previousMyRsi, FuzzyParameter("priorHigh", 0), FuzzyParameter("priorHigh", 1));
            double releaseFromLow = And(
                priorLow,
                RisingShoulder(technical.MyRsiRep - previousMyRsi, FuzzyParameter("releaseFromLow", 0), FuzzyParameter("releaseFromLow", 1)));
            double releaseFromHigh = And(
                priorHigh,
                RisingShoulder(previousMyRsi - technical.MyRsiRep, FuzzyParameter("releaseFromHigh", 0), FuzzyParameter("releaseFromHigh", 1)));
            double previousReleaseFromLow = 0.0;
            double previousReleaseFromHigh = 0.0;
            if (index >= 2)
            {
                double twoBarsAgoMyRsi = technicalByDate[dates[index - 2]].MyRsiRep;
                previousReleaseFromLow = And(
                    FallingShoulder(twoBarsAgoMyRsi, FuzzyParameter("priorLow", 0), FuzzyParameter("priorLow", 1)),
                    RisingShoulder(previousMyRsi - twoBarsAgoMyRsi, FuzzyParameter("releaseFromLow", 0), FuzzyParameter("releaseFromLow", 1)));
                previousReleaseFromHigh = And(
                    RisingShoulder(twoBarsAgoMyRsi, FuzzyParameter("priorHigh", 0), FuzzyParameter("priorHigh", 1)),
                    RisingShoulder(twoBarsAgoMyRsi - previousMyRsi, FuzzyParameter("releaseFromHigh", 0), FuzzyParameter("releaseFromHigh", 1)));
            }
            double recentReleaseFromLow = Math.Max(releaseFromLow, FuzzyParameter("recentReleaseFromLow", 0) * previousReleaseFromLow);
            double recentReleaseFromHigh = Math.Max(releaseFromHigh, FuzzyParameter("recentReleaseFromHigh", 0) * previousReleaseFromHigh);
            double fastMyRsiLow = FallingShoulder(technical.MyRsiRep10, FuzzyParameter("fastMyRsiLow", 0), FuzzyParameter("fastMyRsiLow", 1));
            double previousFastHigh = RisingShoulder(previousFastMyRsi, FuzzyParameter("previousFastHigh", 0), FuzzyParameter("previousFastHigh", 1));
            double fastReleaseFromHigh = And(
                previousFastHigh,
                RisingShoulder(previousFastMyRsi - technical.MyRsiRep10, FuzzyParameter("fastReleaseFromHigh", 0), FuzzyParameter("fastReleaseFromHigh", 1)));
            double bothReleaseFromHigh = And(releaseFromHigh, fastReleaseFromHigh);

            double bullishEmaOrder = EmaOrderMembership(
                spy.Close, technical.Ema20, technical.Ema50, technical.Ema100, technical.Ema200);
            double belowEma20 = FallingShoulder(
                RelativeDistance(spy.Close, technical.Ema20), FuzzyParameter("belowEma20", 0), FuzzyParameter("belowEma20", 1));
            double belowEma50 = FallingShoulder(
                RelativeDistance(spy.Close, technical.Ema50), FuzzyParameter("belowEma50", 0), FuzzyParameter("belowEma50", 1));
            double belowEma100 = FallingShoulder(
                RelativeDistance(spy.Close, technical.Ema100), FuzzyParameter("belowEma100", 0), FuzzyParameter("belowEma100", 1));
            double belowEma200 = FallingShoulder(
                RelativeDistance(spy.Close, technical.Ema200), FuzzyParameter("belowEma200", 0), FuzzyParameter("belowEma200", 1));
            double emaDamage = Clamp(
                FuzzyParameter("emaDamage", 0) * belowEma20 + FuzzyParameter("emaDamage", 1) * belowEma50 +
                FuzzyParameter("emaDamage", 2) * belowEma100 + FuzzyParameter("emaDamage", 3) * belowEma200);
            double recentDeepFall = RisingShoulder(recentDrawdown, FuzzyParameter("recentDeepFall", 0), FuzzyParameter("recentDeepFall", 1));
            double deepFallContext = Clamp(
                FuzzyParameter("deepFallContext", 0) * recentDeepFall + FuzzyParameter("deepFallContext", 1) * priceDeclining + FuzzyParameter("deepFallContext", 2) * emaDamage);

            double breadthTurnToday = BreadthTurnMembership(
                sp50ByDate[date], sp100ByDate[date], sp200ByDate[date], nasdaqByDate[date]);
            double breadthTurnPrevious = index == 0 ? 0.0 : BreadthTurnMembership(
                sp50ByDate[dates[index - 1]], sp100ByDate[dates[index - 1]],
                sp200ByDate[dates[index - 1]], nasdaqByDate[dates[index - 1]]);
            double breadthTurnUp = Math.Max(breadthTurnToday, FuzzyParameter("breadthTurnUp", 0) * breadthTurnPrevious);

            double previousClose = index == 0 ? spy.Close : priceByDate[dates[index - 1]].Close;
            double trueRange = Math.Max(
                spy.High - spy.Low,
                Math.Max(Math.Abs(spy.High - previousClose), Math.Abs(spy.Low - previousClose)));
            int volatilityStart = Math.Max(0, index - Catalog.Int("Fuzzy", "VolatilityLookback"));
            var priorTrueRanges = new List<double>();
            for (int prior = volatilityStart; prior < index; prior++)
            {
                PricePoint priorPrice = priceByDate[dates[prior]];
                double priorClose = prior == 0 ? priorPrice.Close : priceByDate[dates[prior - 1]].Close;
                priorTrueRanges.Add(Math.Max(
                    priorPrice.High - priorPrice.Low,
                    Math.Max(Math.Abs(priorPrice.High - priorClose), Math.Abs(priorPrice.Low - priorClose))));
            }
            double normalTrueRange = priorTrueRanges.Count == 0 ? trueRange : Median(priorTrueRanges);
            double rangeRatio = normalTrueRange <= 0 ? 0.0 : trueRange / normalTrueRange;
            double redDay = FallingShoulder(spy.Close - spy.Open, FuzzyParameter("redDay", 0) * spy.Close, 0.0);
            double largeRedDay = And(redDay, RisingShoulder(rangeRatio, FuzzyParameter("largeRedDay", 0), FuzzyParameter("largeRedDay", 1)));

            double bottomPressure = And(deepDrawdown, broadLow);
            double bottomConfirmation = Clamp(
                FuzzyParameter("bottomConfirmation", 0) * breadthRecovering +
                FuzzyParameter("bottomConfirmation", 1) * priceRecovering +
                FuzzyParameter("bottomConfirmation", 2) * stabilization);
            double dailyPriceTurn = RisingShoulder(priceReturn1, FuzzyParameter("dailyPriceTurn", 0), FuzzyParameter("dailyPriceTurn", 1));
            double reversalConfirmation = Clamp(
                FuzzyParameter("reversalConfirmation", 0) * breadthTurnToday + FuzzyParameter("reversalConfirmation", 1) * dailyPriceTurn + FuzzyParameter("reversalConfirmation", 2) * breadthRecovering);

            // The author's sequence is explicit: a deep decline is the context;
            // the principal Buy event is the release upward from -1.  A synchronized
            // breadth/price reversal may anticipate it while MyRSI is still pinned,
            // but saturation by itself can never create Buy.
            double releaseEvent = And(deepFallContext, recentReleaseFromLow);
            double breadthLeadEvent = And(
                deepFallContext,
                And(And(myRsiLow, fastMyRsiLow), And(breadthTurnToday, dailyPriceTurn)));
            double releaseBuy = Math.Max(
                SmoothRamp(releaseEvent, FuzzyParameter("releaseBuy", 0), FuzzyParameter("releaseBuy", 1)),
                And(deepFallContext,
                    Clamp(FuzzyParameter("releaseBuy", 2) * recentReleaseFromLow + FuzzyParameter("releaseBuy", 3) * Math.Max(reversalConfirmation, breadthTurnUp))));
            double breadthLeadBuy = SmoothRamp(breadthLeadEvent, FuzzyParameter("breadthLeadBuy", 0), FuzzyParameter("breadthLeadBuy", 1));
            double buy = Math.Max(releaseBuy, breadthLeadBuy);
            double prepareBuy = And(
                deepFallContext,
                And(myRsiLow, reversalConfirmation));
            prepareBuy *= 1.0 - FuzzyParameter("prepareBuySuppression", 0) * buy;

            int breadthStart = Math.Max(0, index - BreadthPeakWindow + 1);
            double gap50 = PeakGap(sp50ByDate, dates, breadthStart, index, b50);
            double gap100 = PeakGap(sp100ByDate, dates, breadthStart, index, b100);
            double gap200 = PeakGap(sp200ByDate, dates, breadthStart, index, b200);
            double gapNasdaq = PeakGap(nasdaqByDate, dates, breadthStart, index, nd100);
            double averagePeakGap = FuzzyParameter("averagePeakGap", 0) * gap50 + FuzzyParameter("averagePeakGap", 1) * gap100 + FuzzyParameter("averagePeakGap", 2) * gap200 + FuzzyParameter("averagePeakGap", 3) * gapNasdaq;
            double breadthBelowPriorHigh = RisingShoulder(averagePeakGap, FuzzyParameter("breadthBelowPriorHigh", 0), FuzzyParameter("breadthBelowPriorHigh", 1));
            double nearPriceHigh = FallingShoulder(drawdown, FuzzyParameter("nearPriceHigh", 0), FuzzyParameter("nearPriceHigh", 1));
            double thinning = And(nearPriceHigh, breadthBelowPriorHigh);
            double multiHorizonWeakening = Clamp(
                FuzzyParameter("multiHorizonWeakening", 0) * fastWeak + FuzzyParameter("multiHorizonWeakening", 1) * mediumWeak + FuzzyParameter("multiHorizonWeakening", 2) * slowWeak + FuzzyParameter("multiHorizonWeakening", 3) * breadthFalling);
            double technicalRollOver = And(
                recentReleaseFromHigh,
                Clamp(FuzzyParameter("technicalRollOver", 0) * belowEma20 + FuzzyParameter("technicalRollOver", 1) * breadthFalling + FuzzyParameter("technicalRollOver", 2) * (1.0 - bullishEmaOrder)));
            double strongReduceRiskComplex = And(
                bothReleaseFromHigh,
                And(belowEma20, largeRedDay));
            double prepareSell = Math.Max(
                And(thinning, Math.Max(FuzzyParameter("prepareSell", 0), FuzzyParameter("prepareSell", 1) * breadthFalling + FuzzyParameter("prepareSell", 2) * multiHorizonWeakening)),
                technicalRollOver);
            double reduceRisk = Math.Max(
                strongReduceRiskComplex,
                Math.Max(
                    And(thinning, Math.Max(priceRollingOver, And(breadthFalling, multiHorizonWeakening))),
                    And(emaDamage, Clamp(FuzzyParameter("reduceRisk", 0) * breadthFalling + FuzzyParameter("reduceRisk", 1) * priceDeclining + FuzzyParameter("reduceRisk", 2) * recentReleaseFromHigh))));

            double horizonDisagreement = RisingShoulder(
                Math.Max(Math.Abs(b50 - b200), Math.Abs(b100 - nd100)),
                FuzzyParameter("horizonDisagreement", 0),
                FuzzyParameter("horizonDisagreement", 1));
            double fastWeakSlowStrong = And(fastWeak, slowStrong);
            double unresolvedWeakness = And(
                Clamp(FuzzyParameter("unresolvedWeakness", 0) * fastWeak + FuzzyParameter("unresolvedWeakness", 1) * mediumWeak + FuzzyParameter("unresolvedWeakness", 2) * breadthFalling),
                1.0 - Math.Max(bottomPressure, thinning));
            double caution = Math.Max(
                FuzzyParameter("caution", 0) * horizonDisagreement,
                Math.Max(FuzzyParameter("caution", 1) * fastWeakSlowStrong,
                    Math.Max(FuzzyParameter("caution", 2) * unresolvedWeakness,
                        And(myRsiHigh, Math.Max(FuzzyParameter("caution", 3) * (1.0 - bullishEmaOrder), FuzzyParameter("caution", 4) * belowEma20)))));

            // A stretched, correctly ordered bull trend suppresses automatic sell
            // interpretation of +1.  It still leaves a visible caution component.
            double bullHoldProtection = And(myRsiHigh, bullishEmaOrder);
            prepareSell *= 1.0 - FuzzyParameter("prepareSellProtection", 0) * bullHoldProtection;
            reduceRisk *= 1.0 - FuzzyParameter("reduceRiskProtection", 0) * bullHoldProtection;

            // Keep the display neutral unless a state is meaningfully activated. This
            // prevents small everyday oscillations from painting the whole history.
            double combinedBuy = Gate(buy, FuzzyParameter("combinedBuy", 0));
            double strongBuy = SmoothRamp(combinedBuy, FuzzyParameter("strongBuy", 0), FuzzyParameter("strongBuy", 1));
            double ordinaryBuy = Math.Max(
                Gate(prepareBuy, FuzzyParameter("ordinaryBuy", 0)),
                combinedBuy * (1.0 - FuzzyParameter("ordinaryBuy", 1) * strongBuy));
            buy = strongBuy;
            prepareBuy = Clamp(ordinaryBuy);
            prepareSell = Gate(prepareSell, FuzzyParameter("prepareSellActivation", 0));
            reduceRisk = Gate(reduceRisk, FuzzyParameter("reduceRiskActivation", 0));
            caution = Gate(caution, FuzzyParameter("cautionActivation", 0));
            double strongestNonNeutral = new[] { buy, prepareBuy, caution, prepareSell, reduceRisk }.Max();
            double neutral = Clamp(1.0 - SmoothRamp(strongestNonNeutral, FuzzyParameter("neutral", 0), FuzzyParameter("neutral", 1)));

            var degrees = new Dictionary<MarketZone, double>
            {
                [MarketZone.Buy] = buy,
                [MarketZone.PrepareBuy] = prepareBuy,
                [MarketZone.Neutral] = neutral,
                [MarketZone.Caution] = caution,
                [MarketZone.PrepareSell] = prepareSell,
                [MarketZone.ReduceRisk] = reduceRisk
            };
            MarketZone dominant = degrees.MaxBy(item => item.Value).Key;
            double[] ranked = degrees.Values.OrderByDescending(value => value).ToArray();
            double confidence = Clamp(ranked[0] * (FuzzyParameter("confidence", 0) + FuzzyParameter("confidence", 1) * (ranked[0] - ranked[1])));
            double score = ClampSigned(
                buy + FuzzyParameter("score", 0) * prepareBuy - FuzzyParameter("score", 1) * prepareSell - reduceRisk);
            string rationale = BuildRationale(
                dominant, drawdown, b50, b100, b200, nd100,
                breadthDelta5, averagePeakGap, bottomConfirmation,
                technical.MyRsiRep, bullishEmaOrder, breadthTurnUp, emaDamage,
                deepFallContext, recentReleaseFromLow);

            points.Add(new FuzzyMarketStatePoint(
                date,
                dominant,
                buy,
                prepareBuy,
                neutral,
                caution,
                prepareSell,
                reduceRisk,
                confidence,
                score,
                spy.Close,
                drawdown,
                b50,
                b100,
                b200,
                nd100,
                technical.Ema20,
                technical.Ema50,
                technical.Ema100,
                technical.Ema200,
                technical.MyRsiRep,
                bullishEmaOrder,
                breadthTurnUp,
                deepFallContext,
                recentReleaseFromLow,
                breadthLeadEvent,
                strongReduceRiskComplex,
                largeRedDay,
                rationale));
        }

        return new FuzzyMarketStateSeries(points);
    }

    private static string BuildRationale(
        MarketZone zone,
        double drawdown,
        double b50,
        double b100,
        double b200,
        double nasdaq,
        double breadthDelta,
        double peakGap,
        double bottomConfirmation,
        double myRsi,
        double bullishEmaOrder,
        double breadthTurnUp,
        double emaDamage,
        double deepFallContext,
        double releaseFromLow) => zone switch
    {
        MarketZone.Buy =>
            $"Deep-fall context {deepFallContext:P0}; MyRSI release from -1 {releaseFromLow:P0}; breadth turn {breadthTurnUp:P0}.",
        MarketZone.PrepareBuy =>
            $"Deep-fall context {deepFallContext:P0}; MyRSI remains {myRsi:+0.00;-0.00;0.00}; breadth reversal is incomplete.",
        MarketZone.Caution =>
            $"MyRSI {myRsi:+0.00;-0.00;0.00}; EMA bull order {bullishEmaOrder:P0}; mixed breadth {b50:F0}/{b100:F0}/{b200:F0}/{nasdaq:F0}.",
        MarketZone.PrepareSell =>
            $"MyRSI roll-over with EMA/breadth weakening; breadth trails 63-day highs by about {peakGap:F0} points.",
        MarketZone.ReduceRisk =>
            $"EMA damage {emaDamage:P0} joins price/breadth deterioration; breadth peak gap about {peakGap:F0} points.",
        _ =>
            $"No fuzzy condition dominates; MyRSI {myRsi:+0.00;-0.00;0.00}, EMA bull order {bullishEmaOrder:P0}, breadth {b50:F0}/{b100:F0}/{b200:F0}/{nasdaq:F0}."
    };

    private static double EmaOrderMembership(
        double price, double ema20, double ema50, double ema100, double ema200)
    {
        double scale = Math.Max(Math.Abs(price), 0.000001);
        double price20 = SmoothRamp((price - ema20) / scale, FuzzyParameter("priceEma20", 0), FuzzyParameter("priceEma20", 1));
        double order20_50 = SmoothRamp((ema20 - ema50) / scale, FuzzyParameter("order20_50", 0), FuzzyParameter("order20_50", 1));
        double order50_100 = SmoothRamp((ema50 - ema100) / scale, FuzzyParameter("order50_100", 0), FuzzyParameter("order50_100", 1));
        double order100_200 = SmoothRamp((ema100 - ema200) / scale, FuzzyParameter("order100_200", 0), FuzzyParameter("order100_200", 1));
        return Clamp(FuzzyParameter("emaOrderWeights", 0) * price20 + FuzzyParameter("emaOrderWeights", 1) * order20_50 + FuzzyParameter("emaOrderWeights", 2) * order50_100 + FuzzyParameter("emaOrderWeights", 3) * order100_200);
    }

    private static double BreadthTurnMembership(
        BreadthPoint sp50, BreadthPoint sp100, BreadthPoint sp200, BreadthPoint nasdaq)
    {
        static double Up(BreadthPoint point) => SmoothRamp(point.Close - point.Open, FuzzyParameter("breadthTurnThresholds", 0), FuzzyParameter("breadthTurnThresholds", 1));
        return Clamp(FuzzyParameter("breadthTurnWeights", 0) * Up(sp50) + FuzzyParameter("breadthTurnWeights", 1) * Up(sp100) + FuzzyParameter("breadthTurnWeights", 2) * Up(sp200) + FuzzyParameter("breadthTurnWeights", 3) * Up(nasdaq));
    }

    private static double RelativeDistance(double value, double reference) =>
        (value - reference) / Math.Max(Math.Abs(reference), 0.000001);

    private static double Change<T>(
        IReadOnlyDictionary<DateTime, T> values,
        IReadOnlyList<DateTime> dates,
        int index,
        int lookback,
        Func<T, double> selector)
    {
        int previous = Math.Max(0, index - lookback);
        double start = selector(values[dates[previous]]);
        double end = selector(values[dates[index]]);
        return Math.Abs(start) < 0.000001 ? 0.0 : end / start - 1.0;
    }

    private static double Difference<T>(
        IReadOnlyDictionary<DateTime, T> values,
        IReadOnlyList<DateTime> dates,
        int index,
        int lookback,
        Func<T, double> selector)
    {
        int previous = Math.Max(0, index - lookback);
        return selector(values[dates[index]]) - selector(values[dates[previous]]);
    }

    private static double PeakGap(
        IReadOnlyDictionary<DateTime, BreadthPoint> values,
        IReadOnlyList<DateTime> dates,
        int start,
        int end,
        double current)
    {
        double peak = dates.Skip(start).Take(end - start + 1).Max(date => values[date].Close);
        return Math.Max(0.0, peak - current);
    }

    private static double FallingShoulder(double value, double fullBelow, double zeroAbove) =>
        1.0 - SmoothRamp(value, fullBelow, zeroAbove);

    private static double RisingShoulder(double value, double zeroBelow, double fullAbove) =>
        SmoothRamp(value, zeroBelow, fullAbove);

    private static double SmoothRamp(double value, double start, double end)
    {
        if (end <= start)
            return value >= end ? 1.0 : 0.0;
        double t = Clamp((value - start) / (end - start));
        return t * t * (3.0 - 2.0 * t);
    }

    private static double Gate(double value, double activationStart) =>
        value <= activationStart ? 0.0 : SmoothRamp(value, activationStart, 1.0);

    private static double And(double left, double right) => Math.Min(left, right);

    private static double Clamp(double value) => Math.Clamp(value, 0.0, 1.0);

    private static double ClampSigned(double value) => Math.Clamp(value, -1.0, 1.0);

    private static double Median(List<double> values)
    {
        values.Sort();
        int middle = values.Count / 2;
        return values.Count % 2 == 0
            ? (values[middle - 1] + values[middle]) / 2.0
            : values[middle];
    }
}
