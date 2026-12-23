using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
using WealthLab.Core;

namespace BreezeVL;

internal enum NasdaqRepairStage
{
    None,
    Preliminary,
    Confirmed
}

internal sealed record NasdaqRepairPoint(
    DateTime Date,
    double UpIssues,
    double UpVolume,
    bool PreliminarySignal,
    bool ConfirmedSignal,
    NasdaqRepairStage ActiveStage,
    int BarsSinceSignal,
    DateTime? SignalDate,
    int SetupNumber,
    bool IsResetup,
    int? PreviousSetupAge);

internal sealed record NasdaqRepairSeries(
    double IssuesLow,
    double VolumeLow,
    double PreliminaryLevel,
    double ConfirmedLevel,
    int MaximumWait,
    int ConfirmationGap,
    int ActiveBars,
    IReadOnlyList<NasdaqRepairPoint> Points);

internal static class NasdaqRepairCalculator
{
    internal static readonly double DefaultIssuesLow = Catalog.Number("NasdaqRepair", "DefaultIssuesLow");
    internal static readonly double DefaultVolumeLow = Catalog.Number("NasdaqRepair", "DefaultVolumeLow");
    internal static readonly double DefaultPreliminaryLevel = Catalog.Number("NasdaqRepair", "DefaultPreliminaryLevel");
    internal static readonly double DefaultConfirmedLevel = Catalog.Number("NasdaqRepair", "DefaultConfirmedLevel");
    internal static readonly int DefaultMaximumWait = Catalog.Int("NasdaqRepair", "DefaultMaximumWait");
    internal static readonly int DefaultConfirmationGap = Catalog.Int("NasdaqRepair", "DefaultConfirmationGap");
    internal static readonly int DefaultActiveBars = Catalog.Int("NasdaqRepair", "DefaultActiveBars");

    public static NasdaqRepairSeries Calculate(
        BarHistory advancing,
        BarHistory declining,
        IReadOnlyList<DateTime> masterDates)
    {
        var advancingByDate = new Dictionary<DateTime, (double Issues, double Volume)>();
        for (int index = 0; index < advancing.Count; index++)
        {
            advancingByDate[advancing.DateTimes[index].Date] =
                (advancing.Close[index], advancing.Volume[index]);
        }

        var decliningByDate = new Dictionary<DateTime, (double Issues, double Volume)>();
        for (int index = 0; index < declining.Count; index++)
        {
            decliningByDate[declining.DateTimes[index].Date] =
                (declining.Close[index], declining.Volume[index]);
        }

        DateTime[] dates = masterDates.Select(date => date.Date).Distinct().OrderBy(date => date).ToArray();
        var issues = Enumerable.Repeat(double.NaN, dates.Length).ToArray();
        var volume = Enumerable.Repeat(double.NaN, dates.Length).ToArray();
        for (int index = 0; index < dates.Length; index++)
        {
            if (!advancingByDate.TryGetValue(dates[index], out var adv) ||
                !decliningByDate.TryGetValue(dates[index], out var dec))
                continue;
            issues[index] = Percent(adv.Issues, dec.Issues);
            volume[index] = Percent(adv.Volume, dec.Volume);
        }

        bool[] issues70 = FindFastReversals(issues, DefaultIssuesLow, DefaultPreliminaryLevel, DefaultMaximumWait);
        bool[] volume70 = FindFastReversals(volume, DefaultVolumeLow, DefaultPreliminaryLevel, DefaultMaximumWait);
        bool[] issues75 = FindFastReversals(issues, DefaultIssuesLow, DefaultConfirmedLevel, DefaultMaximumWait);
        bool[] volume75 = FindFastReversals(volume, DefaultVolumeLow, DefaultConfirmedLevel, DefaultMaximumWait);
        bool[] preliminary = ConfirmSignals(issues70, volume70, DefaultConfirmationGap);
        bool[] confirmed = ConfirmSignals(issues75, volume75, DefaultConfirmationGap);

        var rawPoints = new List<NasdaqRepairPoint>(dates.Length);
        for (int index = 0; index < dates.Length; index++)
        {
            rawPoints.Add(new NasdaqRepairPoint(
                dates[index], issues[index], volume[index], preliminary[index], confirmed[index],
                NasdaqRepairStage.None, -1, null, 0, false, null));
        }

        var rawSeries = new NasdaqRepairSeries(
            DefaultIssuesLow, DefaultVolumeLow, DefaultPreliminaryLevel, DefaultConfirmedLevel,
            DefaultMaximumWait, DefaultConfirmationGap, DefaultActiveBars, rawPoints);
        return ApplyLifecycle(rawSeries, useFirst70: true);
    }

    public static NasdaqRepairSeries ApplyLifecycle(NasdaqRepairSeries source, bool useFirst70)
    {
        var points = new List<NasdaqRepairPoint>(source.Points.Count);
        NasdaqRepairStage activeStage = NasdaqRepairStage.None;
        int barsSinceSignal = -1;
        DateTime? signalDate = null;
        int setupNumber = 0;
        foreach (NasdaqRepairPoint rawPoint in source.Points)
        {
            bool preliminarySignal = rawPoint.PreliminarySignal;
            bool confirmedSignal = rawPoint.ConfirmedSignal;
            bool signalToday = confirmedSignal || useFirst70 && preliminarySignal;
            bool isResetup = false;
            int? previousSetupAge = null;
            if (signalToday)
            {
                isResetup = activeStage != NasdaqRepairStage.None;
                previousSetupAge = isResetup ? barsSinceSignal + 1 : null;
                setupNumber = isResetup ? setupNumber + 1 : 1;
                activeStage = confirmedSignal
                    ? NasdaqRepairStage.Confirmed
                    : NasdaqRepairStage.Preliminary;
                barsSinceSignal = 0;
                signalDate = rawPoint.Date;
            }
            else if (activeStage != NasdaqRepairStage.None)
            {
                barsSinceSignal++;
                if (barsSinceSignal >= source.ActiveBars)
                {
                    activeStage = NasdaqRepairStage.None;
                    barsSinceSignal = -1;
                    signalDate = null;
                    setupNumber = 0;
                }
            }

            points.Add(new NasdaqRepairPoint(
                rawPoint.Date, rawPoint.UpIssues, rawPoint.UpVolume, preliminarySignal, confirmedSignal,
                activeStage, barsSinceSignal, signalDate, setupNumber, isResetup, previousSetupAge));
        }

        return source with { Points = points };
    }

    private static bool[] FindFastReversals(
        IReadOnlyList<double> ratio,
        double lowThreshold,
        double highThreshold,
        int maximumWait)
    {
        var signals = new bool[ratio.Count];
        for (int index = 1; index < ratio.Count; index++)
        {
            if (!double.IsFinite(ratio[index]) || ratio[index] < highThreshold ||
                double.IsFinite(ratio[index - 1]) && ratio[index - 1] >= highThreshold)
                continue;
            int first = Math.Max(0, index - maximumWait);
            for (int candidate = index - 1; candidate >= first; candidate--)
            {
                if (double.IsFinite(ratio[candidate]) && ratio[candidate] < lowThreshold)
                {
                    signals[index] = true;
                    break;
                }
            }
        }
        return signals;
    }

    private static bool[] ConfirmSignals(IReadOnlyList<bool> first, IReadOnlyList<bool> second, int maximumGap)
    {
        var result = new bool[first.Count];
        for (int index = 0; index < first.Count; index++)
        {
            if (!first[index] && !second[index])
                continue;
            int start = Math.Max(0, index - maximumGap);
            bool firstRecent = false;
            bool secondRecent = false;
            for (int candidate = start; candidate <= index; candidate++)
            {
                firstRecent |= first[candidate];
                secondRecent |= second[candidate];
            }
            result[index] = firstRecent && secondRecent;
        }
        return result;
    }

    private static double Percent(double advancing, double declining)
    {
        double total = advancing + declining;
        return double.IsFinite(advancing) && double.IsFinite(declining) && total > 0.0
            ? 100.0 * advancing / total
            : double.NaN;
    }
}
