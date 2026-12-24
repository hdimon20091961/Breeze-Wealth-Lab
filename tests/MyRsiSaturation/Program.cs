using System.Globalization;
using BreezeVL;

static void Check(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}

static PriceSeries LoadPrices(string path)
{
    PricePoint[] points = File.ReadLines(path)
        .Skip(1)
        .Where(line => !string.IsNullOrWhiteSpace(line))
        .Select(line =>
        {
            string[] cells = line.Split(',');
            return new PricePoint(
                DateTime.ParseExact(cells[0], "yyyy-MM-dd", CultureInfo.InvariantCulture),
                double.Parse(cells[1], CultureInfo.InvariantCulture),
                double.Parse(cells[2], CultureInfo.InvariantCulture),
                double.Parse(cells[3], CultureInfo.InvariantCulture),
                double.Parse(cells[4], CultureInfo.InvariantCulture),
                double.Parse(cells[5], CultureInfo.InvariantCulture));
        })
        .ToArray();
    return new PriceSeries("SPY", points);
}

var syntheticPoints = Enumerable.Range(0, 400)
    .Select(index =>
    {
        double close = 300.0 - 0.35 * index + 2.0 * Math.Sin(index * 0.07);
        DateTime date = new DateTime(2020, 1, 1).AddDays(index);
        return new PricePoint(date, close, close + 1, close - 1, close, 1_000_000);
    })
    .ToArray();
var synthetic = new PriceSeries("Synthetic", syntheticPoints);
TechnicalIndicatorSeries syntheticIndicators = TechnicalIndicatorCalculator.Calculate(synthetic);

foreach (int period in new[]
         {
             TechnicalIndicatorCalculator.MyRsiPeriod,
             TechnicalIndicatorCalculator.FastMyRsiPeriod
         })
{
    Func<TechnicalIndicatorPoint, double> selector = period == TechnicalIndicatorCalculator.MyRsiPeriod
        ? point => point.MyRsiRep
        : point => point.MyRsiRep10;
    int saturatedIndex = Enumerable.Range(1, syntheticIndicators.Points.Count - 1)
        .First(index => TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(
            selector(syntheticIndicators.Points[index])));
    double current = selector(syntheticIndicators.Points[saturatedIndex]);
    double previous = selector(syntheticIndicators.Points[saturatedIndex - 1]);
    Check(TechnicalIndicatorCalculator.IsFirstDisplayedLowerSaturation(current, previous) ==
          !TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(previous),
        $"MyRSI {period},8 first-entry classification is inconsistent.");
    int continuedIndex = Enumerable.Range(saturatedIndex + 1,
            syntheticIndicators.Points.Count - saturatedIndex - 1)
        .First(index =>
            TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(
                selector(syntheticIndicators.Points[index])) &&
            TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(
                selector(syntheticIndicators.Points[index - 1])));
    Check(!TechnicalIndicatorCalculator.IsFirstDisplayedLowerSaturation(
            selector(syntheticIndicators.Points[continuedIndex]),
            selector(syntheticIndicators.Points[continuedIndex - 1])),
        $"MyRSI {period},8 continuation was incorrectly classified as a first entry.");

    MyRsiExitThreshold threshold = TechnicalIndicatorCalculator.FindNextSessionExitThreshold(
        synthetic, syntheticIndicators.Points[saturatedIndex].Date, period)
        ?? throw new InvalidOperationException($"MyRSI {period},8 threshold is unavailable.");
    Check(!TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(threshold.MyRsi),
        $"MyRSI {period},8 does not leave displayed -1 at the threshold price.");
    Check(threshold.Close == 0.01 ||
          TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(threshold.PreviousCentMyRsi),
        $"MyRSI {period},8 threshold is not the first valid cent.");
}

string realPath = args.ElementAtOrDefault(0) ?? @"D:\fear_greed_close\Breeze\SPY.csv";
if (File.Exists(realPath))
{
    PriceSeries real = LoadPrices(realPath);
    TechnicalIndicatorSeries indicators = TechnicalIndicatorCalculator.Calculate(real);
    DateTime selectedDate = new(2026, 11, 20);
    int index = indicators.Points.ToList().FindIndex(point => point.Date.Date == selectedDate);
    Check(index > 0, "SPY 2026-11-20 is missing.");
    TechnicalIndicatorPoint current = indicators.Points[index];
    TechnicalIndicatorPoint previous = indicators.Points[index - 1];
    Check(TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(current.MyRsiRep),
        "MyRSI 14,8 must be displayed at -1 on 2026-11-20.");
    MyRsiExitThreshold threshold = TechnicalIndicatorCalculator.FindNextSessionExitThreshold(
        real, selectedDate, TechnicalIndicatorCalculator.MyRsiPeriod)
        ?? throw new InvalidOperationException("Real 2026-11-20 exit threshold is unavailable.");
    Check(!TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(threshold.MyRsi) &&
          TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(threshold.PreviousCentMyRsi),
        "Real threshold must change the displayed MyRSI at exactly one cent.");
    Console.WriteLine(
        $"2026-11-20: MyRSI 14,8={current.MyRsiRep:F6}; previous={previous.MyRsiRep:F6}; " +
        $"first={TechnicalIndicatorCalculator.IsFirstDisplayedLowerSaturation(current.MyRsiRep, previous.MyRsiRep)}; " +
        $"next-session exit Close={threshold.Close:F2}; value={threshold.MyRsi:F6}; " +
        $"previous cent={threshold.PreviousCentMyRsi:F6}.");
    Console.WriteLine(
        $"2026-11-20: MyRSI 10,8={current.MyRsiRep10:F6}; " +
        $"saturated={TechnicalIndicatorCalculator.IsDisplayedAtLowerSaturation(current.MyRsiRep10)}.");
}

Console.WriteLine("MyRSI lower-saturation event and cent-precise exit-threshold checks passed.");
Environment.Exit(0);
