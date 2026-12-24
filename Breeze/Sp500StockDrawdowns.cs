using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
using WealthLab.Core;
using WealthLab.Data;

namespace BreezeVL;

internal static class Sp500StockDrawdowns
{
    public const string Name = "S&P 500 Stock Drawdowns";
    public const string SnapshotFileName = "rules1_sp500_stock_drawdowns.csv";
    internal sealed record Settings(int PeakSessions, int DrawdownDepth,
        int EntryLevel, bool Confirm, bool UseTop, int TopLevel,
        bool UseLow, int LowLevel)
    {
        internal static Settings Default => Presets[0].Settings;
    }

    internal static readonly (string Name, Settings Settings)[] Presets = Catalog.Section("StockDrawdowns").GetProperty("Presets").EnumerateArray()
        .Select(p => (p.GetProperty("Name").GetString()!, new Settings(p.GetProperty("PeakSessions").GetInt32(),
            p.GetProperty("DrawdownDepth").GetInt32(), p.GetProperty("EntryLevel").GetInt32(), p.GetProperty("Confirm").GetBoolean(),
            p.GetProperty("UseTop").GetBoolean(), p.GetProperty("TopLevel").GetInt32(), p.GetProperty("UseLow").GetBoolean(),
            p.GetProperty("LowLevel").GetInt32()))).ToArray();
    internal static readonly int[] ExitAges = Catalog.Ints("StockDrawdowns", "ExitAges");
    private static readonly double ConfirmationNearHigh = Catalog.Number("StockDrawdowns", "ConfirmationNearHigh");

    internal sealed record Source(IReadOnlyList<BarHistory> Histories,
        IReadOnlyDictionary<string, DateRange[]> Membership, DateTime Start, DateTime End);

    internal readonly record struct Counts(int Eligible, int NearHigh, int InDrawdown);
    internal sealed record Day(DateTime Date, double Breadth, int Lots, int TargetLots,
        int Age, string PositionEvent, string Signal);

    internal static void Count(BarHistory history, DateRange[]? membership,
        DateTime start, DateTime end, Dictionary<DateTime, Counts> result,
        int? peakSessionsOverride = null, int? drawdownDepthOverride = null)
    {
        int peakSessions = peakSessionsOverride ?? Settings.Default.PeakSessions;
        int drawdownDepth = drawdownDepthOverride ?? Settings.Default.DrawdownDepth;
        var maxima = new int[history.Count];
        int head = 0, tail = 0, firstValid = 0;
        for (int i = 0; i < history.Count; i++)
        {
            double close = history.Close[i];
            if (!double.IsFinite(close) || close <= 0)
            {
                head = tail = 0;
                firstValid = i + 1;
                continue;
            }
            while (head < tail && maxima[head] <= i - peakSessions)
                head++;
            while (head < tail && history.Close[maxima[tail - 1]] <= close)
                tail--;
            maxima[tail++] = i;
            DateTime date = history.DateTimes[i].Date;
            if (i - firstValid + 1 < peakSessions || date < start || date > end ||
                (membership is { Length: > 0 } &&
                 !membership.Any(range => range.StartDate.Date <= date && date <= range.EndDate.Date)))
                continue;
            double peak = history.Close[maxima[head]];
            double drawdown = 100.0 * (peak - close) / peak;
            result.TryGetValue(date, out Counts counts);
            result[date] = new Counts(counts.Eligible + 1,
                counts.NearHigh + (drawdown <= ConfirmationNearHigh + 1e-9 ? 1 : 0),
                counts.InDrawdown + (drawdown >= drawdownDepth - 1e-9 ? 1 : 0));
        }
    }

    internal static Dictionary<DateTime, Counts> Recount(Source source, Settings settings)
    {
        var counts = new Dictionary<DateTime, Counts>();
        foreach (BarHistory bars in source.Histories)
        {
            DateRange[]? membership = source.Membership.TryGetValue(bars.Symbol, out var dated)
                ? dated : bars.ExecutableRanges?.ToArray();
            Count(bars, membership, source.Start, source.End, counts, settings.PeakSessions, settings.DrawdownDepth);
        }
        return counts;
    }

    internal static Dictionary<DateTime, int> BuildStages(IEnumerable<DateTime> sessions,
        IReadOnlyDictionary<DateTime, Counts> observations) =>
        BuildDays(sessions, observations, Settings.Default).Values
            .Where(day => double.IsFinite(day.Breadth))
            .ToDictionary(day => day.Date, day => day.TargetLots);

    internal static Dictionary<DateTime, Day> BuildDays(IEnumerable<DateTime> sessions,
        IReadOnlyDictionary<DateTime, Counts> observations, Settings settings)
    {
        var days = new Dictionary<DateTime, Day>();
        Counts previous = default;
        bool previousEntryCross = false;
        int index = 0, cycleStart = -ExitAges[^1] - 1, lots = 0, age = -1;
        string positionEvent = "";
        foreach (DateTime session in sessions)
        {
            DateTime date = session.Date;
            observations.TryGetValue(date, out Counts current);
            bool validPair = previous.Eligible > 0 && current.Eligible > 0;
            bool entryCross = validPair && CrossedUp(previous, current, settings.EntryLevel);
            bool confirmed = validPair && previousEntryCross &&
                current.NearHigh * previous.Eligible > previous.NearHigh * current.Eligible;
            bool top = settings.UseTop && validPair && CrossedUp(previous, current, settings.TopLevel);
            bool low = settings.UseLow && validPair &&
                100 * previous.InDrawdown >= settings.LowLevel * previous.Eligible &&
                100 * current.InDrawdown < settings.LowLevel * current.Eligible;
            string signal = "";
            if (low && lots > 0)
            {
                cycleStart = index - ExitAges[^1] - 1;
                signal = "LOW";
            }
            else if ((settings.Confirm ? confirmed : entryCross) || top)
            {
                cycleStart = index;
                signal = (settings.Confirm ? confirmed : entryCross) ? "Основной сигнал" : "TOP";
            }
            int nextAge = index - cycleStart;
            int nextLots = ExitAges.Count(exit => nextAge < exit);
            double breadth = current.Eligible > 0 ? 100.0 * current.InDrawdown / current.Eligible : double.NaN;
            days.Add(date, new Day(date, breadth, lots, nextLots, age, positionEvent, signal));
            positionEvent = nextLots > lots ? (lots == 0 ? $"Вход ({signal})" : $"Докупка ({signal})")
                : nextLots < lots ? (signal == "LOW" ? "Выход LOW" : "Плановый выход")
                : "";
            lots = nextLots;
            age = lots > 0 ? nextAge + 1 : -1;
            previous = current;
            previousEntryCross = entryCross;
            index++;
        }
        return days;
    }

    private static bool CrossedUp(Counts previous, Counts current, int level) =>
        100 * previous.InDrawdown <= level * previous.Eligible &&
        100 * current.InDrawdown > level * current.Eligible;

    internal static double DefaultPoints(int lots, int profile = 1) =>
        lots > 0 ? Catalog.Rules("Rules1").GetProperty("operational_events").GetProperty("B17").GetProperty("weights")
            .GetProperty(profile == 0 ? "soft" : profile == 2 ? "hard" : "standard").GetDouble() : 0;
}
