using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
namespace BreezeVL;

internal static class Sp500Recovery
{
    internal const string Name = "S&P 500 Recovery";
    internal static readonly double Three = Catalog.Number("Recovery", "Three");
    internal static readonly double Four = Catalog.Number("Recovery", "Four");
    internal static readonly double Five = Catalog.Number("Recovery", "Five");
    internal static readonly double Trail = Catalog.Number("Recovery", "Trail");
    internal static readonly double Target = Catalog.Number("Recovery", "Target");
    internal static readonly double MinimumThreshold = Catalog.Number("Recovery", "MinimumThreshold");
    internal static readonly double MaximumThreshold = Catalog.Number("Recovery", "MaximumThreshold");
    internal static readonly double ThresholdStep = Catalog.Number("Recovery", "ThresholdStep");
    private static readonly int FloorLookback = Catalog.Int("Recovery", "FloorLookback");
    private static readonly int RsiWarmup = Catalog.Int("Recovery", "RsiWarmup");
    private static readonly int RsiPrecision = Catalog.Int("Recovery", "RsiPrecision");
    private static readonly int RegularHold = Catalog.Int("Recovery", "RegularHold");
    private static readonly int ConfirmedHold = Catalog.Int("Recovery", "ConfirmedHold");
    internal static readonly int FloorOutcomeSessions = Catalog.Int("Recovery", "FloorOutcomeSessions");
    internal static readonly double RsiFloor = Catalog.Number("Recovery", "RsiFloor");
    internal sealed record Day(DateTime Date, double Gain3, double Gain4, double Gain5, double Rsi,
        bool Entry, bool Signal, bool Holding, int Stage, int Held, int Activation, DateTime? FloorDate,
        double EntryPrice, double FloorPrice, double Stop, double TakeProfit, string Status, string Event);
    internal static string Explanation(double three) =>
        "ИДЕЯ\nОтскок после выраженного снижения S&P 500. Модель выявляет признаки устойчивого восстановления и помогает отличить его от временного отскока (Dead Cat Bounce), после которого снижение возобновляется.\n" +
        "Трёхдневный сигнал. Три дня роста подряд от минимума цены закрытия относительно восьми торговых сессий, предшествовавших самому дню минимума. Рост от закрытия в день минимума до закрытия третьей сессии должен превысить " + Percent(three) + ".\n" +
         $"Четырёхдневный сигнал. Три растущих дня из четырёх, рост до цены закрытия более {Percent(Four)}, MyRSI на исходном дне = {RsiFloor}.\n" +
        $"Пятидневный сигнал. Четыре растущих дня из пяти, рост до цены закрытия более {Percent(Five)}, MyRSI на исходном дне = {RsiFloor}.\nВо всех трёх сигналах ни одна промежуточная цена закрытия, включая день сигнала, не может быть ниже цены закрытия исходного минимума. После сигнала отдельно исследуется сохранность этого минимума в следующие {FloorOutcomeSessions} сессий; это статистический критерий, а не условие покупки или дополнительный стоп.\n\n" +
        "СОПРОВОЖДЕНИЕ\nПокупка SPY на следующий торговый день по цене открытия рынка. Подтверждения определяются от одного и того же дна. Удержание позиции отсчитывается от первоначальной покупки. " +
        $"При подтверждении четырёхдневного сигнала удержание позиции производится {ConfirmedHold} торговых сессий. В остальных случаях — {RegularHold}. " +
        "По истечении соответствующего срока удержания позиции проверяем уровень люстры. Если уровень люстры меньше или равен цене входа либо цена закрытия меньше или равна уровню люстры, закрываем позицию на следующем открытии рынка. " +
        $"Иначе активируем люстру {Percent(Trail)} от максимального High с момента покупки и устанавливаем Take Profit {Percent(Target)} от цены входа.";

    internal static string SignalName(int days) => days switch
    {
        3 => "Трёхдневный сигнал",
        4 => "Четырёхдневный сигнал",
        5 => "Пятидневный сигнал",
        _ => "Сигнал"
    };

    // Independent SPX study, 5,031 daily sessions. Threshold rows are cumulative.
    private static readonly (double Threshold, int Total, int Down, int WithoutCrisis, int DownWithoutCrisis)[] FourthDayStudy =
        Catalog.Section("Recovery").GetProperty("FourthDayStudy").EnumerateArray()
            .Select(row => (row[0].GetDouble(), row[1].GetInt32(), row[2].GetInt32(), row[3].GetInt32(), row[4].GetInt32())).ToArray();

    private static string FourthDayComment(double gain, double dailyReturn, bool floorBroken)
    {
        var row = FourthDayStudy.LastOrDefault(x => x.Threshold <= gain);
        string result = $"Четвёртая сессия после трёхдневного сигнала завершилась снижением на {Percent(-dailyReturn)}. ";
        if (row.Total > 0)
        {
            result += $"В отдельном исследовании SPX за 20 лет (минимум за 10 сессий; порог {Percent(row.Threshold)}) " +
                      $"снижение на 4-й день наблюдалось в {row.Down} из {row.Total} случаев; без 2008–2009 годов — " +
                      $"{row.DownWithoutCrisis} из {row.WithoutCrisis} ({Percent(100.0 * row.DownWithoutCrisis / row.WithoutCrisis)}). " +
                      "Выборка небольшая, поэтому эти наблюдения не дают надёжной прогнозной вероятности. ";
        }
        result += floorBroken
            ? "Цена закрытия ниже исходного минимума. "
            : "Исходный минимум по цене закрытия сохранён. Такая коррекция возможна в процессе восстановления. ";
        return result + "Правила сопровождения позиции сохраняются.";
    }

    internal static string Percent(double value) => value.ToString("F2", System.Globalization.CultureInfo.GetCultureInfo("ru-RU")) + "%";

    internal sealed record Trade(DateTime Entry, DateTime Exit, DateTime Floor, int FirstSignal, bool Confirm4, bool Confirm5, double Return);
    internal sealed record FloorOutcome(DateTime Signal, int Days, bool Survived);

    internal static IReadOnlyDictionary<DateTime, Day> Build(PriceSeries? series, double? threeThreshold = null,
        PriceSeries? tradeSeries = null, List<Trade>? trades = null, List<FloorOutcome>? outcomes = null)
    {
        double three = threeThreshold ?? Three;
        if (series is null) return new Dictionary<DateTime, Day>();
        var p = series.Points.OrderBy(x => x.Date).ToArray();
        int n = p.Length;
        var tradeByDate = tradeSeries?.Points.ToDictionary(x => x.Date.Date);
        PricePoint? TradePrice(int i) => tradeByDate is null ? p[i] : tradeByDate.GetValueOrDefault(p[i].Date.Date);
        var close = p.Select(x => x.Close).ToArray();
        var rsi = Rsi(close);
        var accepted = new HashSet<int>();
        var signals = Enumerable.Repeat(-1, n).ToArray();
        var four = new bool[n];
        var five = new bool[n];
        var output = new Dictionary<DateTime, Day>();
        double Gain(int i, int days, bool high)
        {
            int floor = i - days;
            if (floor < 0 || close[floor] <= 0) return double.NaN;
            double end = close[i];
            if (high)
                end = p.Skip(floor + 1).Take(days).Max(x => x.High);
            return 100 * (end / close[floor] - 1);
        }
        bool Bounce(int i, int days, double threshold, bool useRsi, bool high)
        {
            int floor = i - days;
            if (floor < (useRsi ? RsiWarmup : FloorLookback) || !(Gain(i, days, high) > threshold)) return false;
            if (useRsi ? Math.Round(rsi[floor], RsiPrecision) != RsiFloor : close.Skip(floor - FloorLookback).Take(FloorLookback).Any(x => x < close[floor])) return false;
            int rising = 0;
            for (int j = floor + 1; j <= i; j++)
            {
                if (close[j] < close[floor]) return false;
                if (close[j] > close[j - 1]) rising++;
            }
            return rising >= (useRsi ? days - 1 : days);
        }
        for (int i = 3; i < n; i++)
        {
            four[i] = Bounce(i, 4, Four, true, false);
            five[i] = Bounce(i, 5, Five, true, false);
            int floor = Bounce(i, 3, three, false, false) && !accepted.Contains(i - 3) ? i - 3 :
                four[i] && !accepted.Contains(i - 4) ? i - 4 :
                five[i] && !accepted.Contains(i - 5) ? i - 5 : -1;
            if (floor >= 0 && accepted.Add(floor))
            {
                signals[i] = floor;
                if (i + FloorOutcomeSessions < n)
                    outcomes?.Add(new FloorOutcome(p[i].Date.Date, i - floor, close.Skip(i + 1).Take(FloorOutcomeSessions).All(x => x >= close[floor])));
            }
        }
        int origin = -1, entry = -1, pending = -1;
        double entryPrice = double.NaN, highest = double.NaN, nextStop = double.NaN;
        bool marketExit = false;
        for (int i = 0; i < n; i++)
        {
            var events = new List<string>();
            string status = "Нет позиции.";
            bool bought = false, signal = false;
            if (pending >= 0)
            {
                if (TradePrice(i) is { } purchase && purchase.Open > 0)
                {
                    origin = pending; entry = i;
                    entryPrice = highest = purchase.Open;
                    bought = true;
                }
                pending = -1;
            }
            PricePoint? execution = TradePrice(i);
            if (entry >= 0 && !bought && execution is not null)
            {
                double target = entryPrice * (1 + Target / 100);
                string reason = "";
                double fill = double.NaN;
                if (marketExit) { reason = "адаптивный выход"; fill = execution.Open; }
                else if (double.IsFinite(nextStop))
                {
                    if (execution.Open <= nextStop) { reason = "люстра"; fill = execution.Open; }
                    else if (execution.Open >= target) { reason = "Take Profit"; fill = execution.Open; }
                    else if (execution.Low <= nextStop) { reason = "люстра"; fill = nextStop; }
                    else if (execution.High >= target) { reason = "Take Profit"; fill = target; }
                }
                if (double.IsFinite(fill))
                {
                    trades?.Add(new Trade(p[entry].Date.Date, p[i].Date.Date, p[origin].Date.Date, entry - 1 - origin,
                        origin + 4 < i && four[origin + 4], origin + 5 < i && five[origin + 5], 100 * (fill / entryPrice - 1)));
                    events.Add($"Закрытие позиции ({reason}). Результат {Percent(100 * (fill / entryPrice - 1))}.");
                    status = events[^1];
                    entry = origin = -1; marketExit = false; nextStop = double.NaN;
                }
            }
            int stage = 0, held = 0, activation = 0;
            double stop = double.NaN, tp = double.NaN, floorPrice = double.NaN;
            DateTime? floorDate = null;
            bool holding = entry >= 0;
            if (holding && execution is not null)
            {
                int age = i - origin;
                bool c4 = age >= 4 && four[origin + 4];
                bool c5 = age >= 5 && five[origin + 5];
                stage = c4 ? 4 : c5 ? 5 : 3;
                activation = c4 ? ConfirmedHold : RegularHold;
                held = i - entry + 1;
                floorDate = p[origin].Date; floorPrice = close[origin];
                status = "Позиция открыта. ";
                if (age == 4 || age == 5)
                {
                    bool confirmed = age == 4 ? c4 : c5;
                    if (confirmed)
                        events.Add($"{SignalName(age)} подтверждён. Рост до цены закрытия составил {Percent(Gain(i, age, false))}, превысив порог срабатывания {Percent(age == 4 ? Four : Five)}. MyRSI в день минимума −1. Удержание {activation} сессий от покупки.");
                    if (confirmed)
                        status += $"{SignalName(age)} подтверждён. ";
                    else
                    {
                        double threshold = age == 4 ? Four : Five;
                        double gain = Gain(i, age, false);
                        int rising = Enumerable.Range(origin + 1, age).Count(j => close[j] > close[j - 1]);
                        status += $"{SignalName(age)} не подтверждён. Рост до цены закрытия составил {Percent(gain)}; требовалось более {Percent(threshold)}.";
                        if (!(gain > threshold)) status += " Порог роста не достигнут.";
                        if (rising < age - 1) status += $" Растущих дней {rising}, требовалось не менее {age - 1}.";
                        if (Math.Round(rsi[origin], RsiPrecision) != RsiFloor) status += $" MyRSI в день минимума {rsi[origin]:F3}, требовалось −1.";
                        if (close.Skip(origin + 1).Take(age).Any(x => x < close[origin]))
                            status += " Цена закрытия опустилась ниже исходного минимума.";
                        status += $" Продолжаем удержание по модели {stage}-дневного сигнала. ";
                    }
                    if (age == 4 && entry - 1 - origin == 3 && close[i] < close[i - 1])
                        events.Add(FourthDayComment(Gain(i - 1, 3, false), 100.0 * (close[i] / close[i - 1] - 1), close[i] < close[origin]));
                }
                highest = Math.Max(highest, execution.High);
                double calculated = highest * (1 - Trail / 100);
                status += $"{SignalName(stage)}. День удержания {held} из {activation}.";
                if (held == activation && (calculated <= entryPrice || execution.Close <= calculated))
                {
                    marketExit = true;
                    events.Add($"После {activation} сессий — закрытие на следующем открытии. Условие продолжения удержания по люстре не выполнено.");
                }
                else if (held >= activation)
                {
                    nextStop = stop = calculated; tp = entryPrice * (1 + Target / 100);
                    if (held == activation)
                        events.Add($"После {activation} сессий — переход на люстру {stop:F2} и Take Profit {tp:F2} со следующей сессии.");
                    status += $" Люстра {stop:F2}; Take Profit {tp:F2} со следующей сессии.";
                }
            }
            else if (signals[i] >= 0)
            {
                pending = signals[i];
                signal = true;
                int age = i - pending;
                stage = age; floorDate = p[pending].Date; floorPrice = close[pending];
                events.Add(age == 3
                    ? $"Три дня роста подряд от минимума закрытия ({floorDate:dd.MM.yyyy}) относительно восьми торговых сессий, предшествовавших дню минимума. Рост до цены закрытия составил {Percent(Gain(i, age, false))}, превысив порог срабатывания {Percent(three)}."
                    : $"{SignalName(age)}. Рост до цены закрытия составил {Percent(Gain(i, age, false))}, превысив порог срабатывания {Percent(age == 4 ? Four : Five)}. MyRSI в день минимума ({floorDate:dd.MM.yyyy}) −1.");
                status = events[^1];
            }
            output[p[i].Date.Date] = new Day(p[i].Date.Date, Gain(i, 3, false), Gain(i, 4, false), Gain(i, 5, false),
                rsi[i], bought, signal, holding, stage, held, activation, floorDate, holding ? entryPrice : double.NaN,
                floorPrice, stop, tp, status, string.Join("\n", events));
        }
        return output;
    }

    private static double[] Rsi(double[] close)
    {
        var filtered = new double[close.Length];
        var result = new double[close.Length];
        if (close.Length < 2) return result;
        filtered[0] = close[0]; filtered[1] = close[1];
        double a = Math.Exp(-Math.Sqrt(2) * Math.PI / Catalog.Int("MyRsi", "MyRsiSmoothPeriod"));
        double a1 = -2 * a * Math.Cos(Math.Sqrt(2) * Math.PI / Catalog.Int("MyRsi", "MyRsiSmoothPeriod")), a2 = a * a, b0 = (1 + a1 + a2) / 2;
        for (int i = 2; i < close.Length; i++)
            filtered[i] = b0 * (close[i] + close[i - 1]) - a1 * filtered[i - 1] - a2 * filtered[i - 2];
        double peak = 0.0000001, decay = Math.Pow(0.5, 1.0 / Catalog.Int("MyRsi", "AgcHalfLife"));
        int period = Catalog.Int("MyRsi", "FastMyRsiPeriod");
        for (int i = period; i < close.Length; i++)
        {
            double up = 0, down = 0;
            for (int j = 0; j < period; j++)
            {
                double diff = filtered[i - j] - filtered[i - j - 1];
                if (diff > 0) up += diff; else down -= diff;
            }
            double raw = up + down == 0 ? 0 : (up - down) / (up + down);
            peak = Math.Max(peak * decay, Math.Abs(raw));
            result[i] = Math.Clamp(raw / peak, -1, 1);
        }
        return result;
    }
}
