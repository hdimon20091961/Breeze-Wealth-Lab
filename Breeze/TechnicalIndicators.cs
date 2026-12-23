using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
namespace BreezeVL;

using System.Globalization;

internal sealed record TechnicalIndicatorPoint(
    DateTime Date,
    double Ema20,
    double Ema50,
    double Ema100,
    double Ema200,
    double MyRsiRep,
    double MyRsiRep10,
    double Atrp1);

internal sealed record TechnicalIndicatorSeries(
    int MyRsiPeriod,
    int MyRsiSmoothPeriod,
    int AgcHalfLife,
    IReadOnlyList<TechnicalIndicatorPoint> Points);

internal sealed record MyRsiExitThreshold(
    double Close,
    double MyRsi,
    double PreviousCentMyRsi);

internal static class TechnicalIndicatorCalculator
{
    public static readonly int MyRsiPeriod = Catalog.Int("MyRsi", "MyRsiPeriod");
    public static readonly int FastMyRsiPeriod = Catalog.Int("MyRsi", "FastMyRsiPeriod");
    public static readonly int MyRsiSmoothPeriod = Catalog.Int("MyRsi", "MyRsiSmoothPeriod");
    public static readonly int AgcHalfLife = Catalog.Int("MyRsi", "AgcHalfLife");

    internal static bool IsDisplayedAtLowerSaturation(double value) =>
        double.IsFinite(value) &&
        value.ToString("F3", CultureInfo.InvariantCulture) == "-1.000";

    internal static bool IsFirstDisplayedLowerSaturation(double value, double? previousValue) =>
        IsDisplayedAtLowerSaturation(value) &&
        (!previousValue.HasValue || !IsDisplayedAtLowerSaturation(previousValue.Value));

    internal static MyRsiExitThreshold? FindNextSessionExitThreshold(
        PriceSeries prices,
        DateTime selectedDate,
        int rsiPeriod)
    {
        int selectedIndex = -1;
        for (int index = 0; index < prices.Points.Count; index++)
        {
            if (prices.Points[index].Date.Date == selectedDate.Date)
            {
                selectedIndex = index;
                break;
            }
        }
        if (selectedIndex < Math.Max(MyRsiSmoothPeriod, rsiPeriod))
            return null;

        double[] source = prices.Points
            .Take(selectedIndex + 1)
            .Select(point => point.Close)
            .ToArray();
        double[] filtered = SuperSmootherRep(source, MyRsiSmoothPeriod);
        double decay = Math.Pow(0.5, 1.0 / AgcHalfLife);
        double peak = 0.0000001;
        int firstValid = Math.Max(MyRsiSmoothPeriod, rsiPeriod);
        for (int bar = firstValid; bar <= selectedIndex; bar++)
        {
            double rawValue = CalculateRawMyRsi(filtered, bar, rsiPeriod);
            peak = Math.Max(peak * decay, Math.Abs(rawValue));
        }

        double currentClose = source[^1];
        double Evaluate(double hypotheticalClose) => CalculateNextSessionMyRsi(
            source, filtered, selectedIndex, hypotheticalClose, rsiPeriod, peak, decay);
        bool Exits(double hypotheticalClose)
        {
            double value = Evaluate(hypotheticalClose);
            return double.IsFinite(value) && value > -1.0 &&
                   !IsDisplayedAtLowerSaturation(value);
        }

        long upperCents = Math.Max(1L, (long)Math.Ceiling(currentClose * 100.0));
        const long MaximumSearchCents = 100_000_000L;
        while (!Exits(upperCents / 100.0) && upperCents < MaximumSearchCents)
            upperCents = Math.Min(MaximumSearchCents, upperCents * 2L);
        if (!Exits(upperCents / 100.0))
            return null;

        long lowerCents = 1L;
        while (lowerCents < upperCents)
        {
            long middleCents = lowerCents + (upperCents - lowerCents) / 2L;
            if (Exits(middleCents / 100.0))
                upperCents = middleCents;
            else
                lowerCents = middleCents + 1L;
        }

        double close = lowerCents / 100.0;
        double value = Evaluate(close);
        double previousCentValue = lowerCents > 1L ? Evaluate((lowerCents - 1L) / 100.0) : double.NaN;
        return new MyRsiExitThreshold(close, value, previousCentValue);
    }

    public static TechnicalIndicatorSeries Calculate(PriceSeries prices)
    {
        if (prices.Points.Count == 0)
            return new(MyRsiPeriod, MyRsiSmoothPeriod, AgcHalfLife, []);

        double[] closes = prices.Points.Select(point => point.Close).ToArray();
        int[] periods = Catalog.Ints("Rules1Core", "EmaPeriods");
        double[] ema20 = Ema(closes, periods[0]);
        double[] ema50 = Ema(closes, periods[1]);
        double[] ema100 = Ema(closes, periods[2]);
        double[] ema200 = Ema(closes, periods[3]);
        double[] myRsi = MyRsiRepAgc(closes, MyRsiPeriod, MyRsiSmoothPeriod, AgcHalfLife);
        double[] myRsi10 = MyRsiRepAgc(closes, FastMyRsiPeriod, MyRsiSmoothPeriod, AgcHalfLife);
        double[] atrp1 = Atrp1(prices.Points);

        var points = new List<TechnicalIndicatorPoint>(prices.Points.Count);
        for (int index = 0; index < prices.Points.Count; index++)
        {
            points.Add(new TechnicalIndicatorPoint(
                prices.Points[index].Date,
                ema20[index], ema50[index], ema100[index], ema200[index],
                myRsi[index], myRsi10[index], atrp1[index]));
        }

        return new(MyRsiPeriod, MyRsiSmoothPeriod, AgcHalfLife, points);
    }

    private static double[] Atrp1(IReadOnlyList<PricePoint> prices)
    {
        var result = new double[prices.Count];
        for (int index = 0; index < prices.Count; index++)
        {
            PricePoint point = prices[index];
            double previousClose = index == 0 ? point.Close : prices[index - 1].Close;
            double trueRange = Math.Max(
                point.High - point.Low,
                Math.Max(Math.Abs(point.High - previousClose), Math.Abs(point.Low - previousClose)));
            result[index] = point.Close == 0.0 ? 0.0 : 100.0 * trueRange / point.Close;
        }
        return result;
    }

    private static double[] Ema(IReadOnlyList<double> source, int period)
    {
        var result = new double[source.Count];
        if (source.Count == 0)
            return result;

        double alpha = 2.0 / (period + 1.0);
        result[0] = source[0];
        for (int index = 1; index < source.Count; index++)
            result[index] = alpha * source[index] + (1.0 - alpha) * result[index - 1];
        return result;
    }

    // Exact stand-alone equivalent of MyRSI_AGC_gpt(Close, 14, 8, 77):
    // TorchSharp4GPU's MyRSI_rep followed by the user's half-life AGC normalization.
    private static double[] MyRsiRepAgc(
        IReadOnlyList<double> source,
        int rsiPeriod,
        int smoothPeriod,
        int agcHalfLife)
    {
        double[] filtered = SuperSmootherRep(source, smoothPeriod);
        var result = new double[source.Count];
        int firstValid = Math.Max(smoothPeriod, rsiPeriod);
        double decay = Math.Pow(0.5, 1.0 / agcHalfLife);
        double peak = 0.0000001;

        for (int bar = firstValid; bar < source.Count; bar++)
        {
            double rawValue = CalculateRawMyRsi(filtered, bar, rsiPeriod);
            peak *= decay;
            peak = Math.Max(peak, Math.Abs(rawValue));
            result[bar] = Math.Clamp(rawValue / peak, -1.0, 1.0);
        }

        return result;
    }

    private static double CalculateNextSessionMyRsi(
        IReadOnlyList<double> source,
        IReadOnlyList<double> filtered,
        int selectedIndex,
        double hypotheticalClose,
        int rsiPeriod,
        double currentPeak,
        double decay)
    {
        (double a1, double a2, double b0) = SuperSmootherCoefficients(MyRsiSmoothPeriod);
        double futureFiltered = b0 * hypotheticalClose + b0 * source[selectedIndex]
            - a1 * filtered[selectedIndex] - a2 * filtered[selectedIndex - 1];

        double up = 0.0;
        double down = 0.0;
        for (int offset = 0; offset < rsiPeriod; offset++)
        {
            double difference = offset == 0
                ? futureFiltered - filtered[selectedIndex]
                : filtered[selectedIndex - offset + 1] - filtered[selectedIndex - offset];
            if (difference > 0.0)
                up += difference;
            else if (difference < 0.0)
                down -= difference;
        }

        double total = up + down;
        double rawValue = total == 0.0 ? 0.0 : (up - down) / total;
        double futurePeak = Math.Max(currentPeak * decay, Math.Abs(rawValue));
        return Math.Clamp(rawValue / futurePeak, -1.0, 1.0);
    }

    private static double CalculateRawMyRsi(
        IReadOnlyList<double> filtered,
        int bar,
        int rsiPeriod)
    {
        double up = 0.0;
        double down = 0.0;
        for (int offset = 0; offset < rsiPeriod; offset++)
        {
            double difference = filtered[bar - offset] - filtered[bar - offset - 1];
            if (difference > 0.0)
                up += difference;
            else if (difference < 0.0)
                down -= difference;
        }

        double total = up + down;
        return total == 0.0 ? 0.0 : (up - down) / total;
    }

    private static double[] SuperSmootherRep(IReadOnlyList<double> source, int period)
    {
        var result = new double[source.Count];
        if (source.Count == 0)
            return result;

        result[0] = source[0];
        if (source.Count == 1)
            return result;
        result[1] = source[1];

        (double a1, double a2, double b0) = SuperSmootherCoefficients(period);

        for (int index = 2; index < source.Count; index++)
        {
            result[index] = b0 * source[index] + b0 * source[index - 1]
                - a1 * result[index - 1] - a2 * result[index - 2];
        }

        return result;
    }

    private static (double A1, double A2, double B0) SuperSmootherCoefficients(int period)
    {
        double a = Math.Exp(-Math.Sqrt(2.0) * Math.PI / period);
        double a1 = -2.0 * a * Math.Cos(Math.Sqrt(2.0) * Math.PI / period);
        double a2 = a * a;
        double b0 = (1.0 + a1 + a2) / 2.0;
        return (a1, a2, b0);
    }
}
