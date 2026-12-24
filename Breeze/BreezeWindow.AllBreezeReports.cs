using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace BreezeVL;

public partial class BreezeWindow
{
    private const string TitanicResearchDescription =
        "ИДЕЯ\n" +
        "Titanic отмечает ухудшение внутренней широты Nasdaq вблизи годового максимума QQQ. Сигнал описывает рыночное состояние, а не самостоятельный приказ на покупку или продажу.\n\n" +
        "УСЛОВИЯ И ПРОВЕРКА\n" +
        "Текущая реализация требует, чтобы QQQ был в пределах 3% от максимального Close за 252 сессии хотя бы в одной из последних 7 сессий, а число новых минимумов Nasdaq превышало число новых максимумов. Дополнительный фильтр широты отключён. В карточке показаны оба условия и исходные значения на выбранную дату.\n\n" +
        "ПРОДОЛЖИТЕЛЬНОСТЬ\n" +
        "Сигнал сохраняется, пока выполняются условия. Persistent отмечается после 7 последовательных сессий; это метка длительности, а не отдельный сигнал.\n\n" +
        "ВЛИЯНИЕ НА ОЦЕНКУ\n" +
        "Rules 1 использует Titanic как штраф риска: 0,65 до Persistent и 1,00 после него внутри оценки удержания. В карточке ниже показаны текущие компоненты Rules 1 и Rules 2; это не отдельные фиксированные баллы к скорингу.";

    private const string ZweigResearchDescription =
        "ИДЕЯ\n" +
        "Zweig Breadth Thrust отслеживает быстрый переход от преобладания снижающихся акций к преобладанию растущих. Сигнал фиксируется один раз за выход показателя выше порога 60.\n\n" +
        "УСЛОВИЯ И ПРОВЕРКА\n" +
        "Показатель — EMA(10) доли растущих акций NYSE. Strong требует роста минимум на 21 пункт за 11 сессий; Working — минимум на 15 пунктов за 13 сессий. Карточка показывает выбранный режим, значение показателя, дату сигнала и факт пересечения условий на дату курсора.\n\n" +
        "ПЛОТНОСТЬ\n" +
        "После сигнала плотность равна 30 в дни 0–50, 15 в дни 51–65, 5 в дни 66–85 и 0 далее. Снижение ниже 60 разрешает новый сигнал; отсчёт начинается заново только при следующем выполнении условий. Классический сигнал (рост выше 61,5 после значения ниже 40 за предшествующие 10 сессий) показывается отдельно.\n\n" +
        "ВЛИЯНИЕ НА ОЦЕНКУ\n" +
        "Плотность Zweig участвует в оценке удержания как компонент поддержки. В карточке ниже приведено фактическое значение компонента выбранной модели на дату курсора; оно не является отдельной торговой командой.";

    private void UpdateTitanicPanel(DateTime date)
    {
        if (TitanicStatusText is null || TitanicResearchText is null)
            return;

        int persistentDays = _titanicSeries?.PersistentDays ?? _layoutState.TitanicPersistentDays;
        TitanicResearchText.Text = TitanicResearchDescription.Replace("после 7 последовательных сессий", $"после {persistentDays} последовательных сессий", StringComparison.Ordinal);
        if (_titanicSeries is { } titanic)
            TitanicResearchText.Text += "\n\n" + SummarizeHistoricalEvents(_qqqPriceSeries,
                titanic.Points.Where(p => p.Signal && p.RunLength == 1).Select(p => p.Date), date, "QQQ", false, "первый день Titanic");
        TitanicPoint? point = FindPoint(_titanicSeries, date);
        if (point is null)
        {
            TitanicStatusText.Text = $"{date:yyyy-MM-dd}\nДля выбранной даты нет рассчитанных данных Titanic.";
            return;
        }

        double offHigh = double.IsFinite(point.AnnualHigh) && point.AnnualHigh > 0.0
            ? 100.0 * (point.QqqClose / point.AnnualHigh - 1.0)
            : double.NaN;
        string highLowRatio = double.IsFinite(point.NasdaqHighLowRatio)
            ? point.NasdaqHighLowRatio.ToString("P1")
            : "нет данных";
        string state = point.Signal
            ? $"сигнал действует · день {point.RunLength}" + (point.Persistent ? " · Persistent" : string.Empty)
            : "активного сигнала нет";
        string rules1 = FindPoint(_rules1Confidence, date) is { } rules1Point
            ? $"{rules1Point.Value:F1}/100 · штраф Titanic {rules1Point.TitanicPenalty:P0}"
            : "нет данных";
        string rules2 = FindPoint(_rules2Confidence, date) is { } rules2Point
            ? $"{rules2Point.Value:F1}/100 · компонент Titanic {rules2Point.TitanicPenalty:P0}"
            : "нет данных";

        TitanicStatusText.Text =
            $"{date:yyyy-MM-dd}\n" +
            $"Состояние: {state}.\n" +
            $"QQQ Close: {point.QqqClose:F2}; максимум Close за {_titanicSeries?.AnnualHighLookback ?? TitanicSyndromeCalculator.AnnualHighLookback} сессий: {point.AnnualHigh:F2} ({offHigh:F2}%).\n" +
            $"Недавно у максимума: {(point.RecentlyAtHigh ? "да" : "нет")}; новых максимумов: {point.NasdaqNewHighs:F0}; новых минимумов: {point.NasdaqNewLows:F0}; NH/(NH+NL): {highLowRatio}.\n" +
            $"Проверки: минимумы выше максимумов — {(point.LowsExceedHighs ? "да" : "нет")}; фильтр широты — {(point.BreadthFilterPassed ? "пройден" : "не пройден")} (в текущей конфигурации выключен).\n" +
            $"Компонент Rules 1: {rules1}.\nКомпонент Rules 2: {rules2}.\n" +
            $"Источник: QQQ и статистика новых максимумов/минимумов Nasdaq; синхронизация по сессиям SPY.";
    }

    private void UpdateZweigPanel(DateTime date)
    {
        if (ZweigStatusText is null || ZweigResearchText is null)
            return;

        ZweigResearchText.Text = ZweigResearchDescription;
        if (_zweigSeries is { } zweig)
        {
            ZweigResearchText.Text += "\n\n" + SummarizeHistoricalEvents(_sp500PriceSeries,
                zweig.Points.Where(p => p.Signal).Select(p => p.Date), date, "SPY", true, zweig.Mode.ToString());
            ZweigResearchText.Text += "\n\n" + SummarizeHistoricalEvents(_sp500PriceSeries,
                zweig.Points.Where(p => p.ClassicSignal).Select(p => p.Date), date, "SPY", true, "Classic");
        }
        ZweigPoint? point = FindPoint(_zweigSeries, date);
        if (point is null || _zweigSeries is null)
        {
            ZweigStatusText.Text = $"{date:yyyy-MM-dd}\nДля выбранной даты нет рассчитанных данных Zweig.";
            return;
        }

        string mode = _zweigSeries.Mode == ZweigMode.Strong ? "Strong" : "Working";
        string age = point.BarsSinceSignal.HasValue
            ? $"день {point.BarsSinceSignal.Value + 1} от сигнала"
            : "сигнала ещё не было";
        string rules1 = FindPoint(_rules1Confidence, date) is { } rules1Point
            ? $"{rules1Point.Value:F1}/100 · компонент Zweig {rules1Point.ZweigComponent:P0}"
            : "нет данных";
        string rules2 = FindPoint(_rules2Confidence, date) is { } rules2Point
            ? $"{rules2Point.Value:F1}/100 · компонент Zweig {rules2Point.ZweigComponent:P0}"
            : "нет данных";

        ZweigStatusText.Text =
            $"{date:yyyy-MM-dd}\nРежим: {mode} (порог {_zweigSeries.TriggerLevel}; окно {_zweigSeries.TransitionDays} сессий; минимальный рост {_zweigSeries.MinimumMove} пунктов).\n" +
            $"Zweig EMA(10): {point.Zbt:F2}; плотность: {point.Density}; {age}.\n" +
            $"Новый сигнал сегодня: {(point.Signal ? "да" : "нет")}; классический сигнал сегодня: {(point.ClassicSignal ? "да" : "нет")}.\n" +
            $"Дата последнего сигнала: {(point.SignalDate.HasValue ? point.SignalDate.Value.ToString("yyyy-MM-dd") : "нет")}.\n" +
            $"Компонент Rules 1: {rules1}.\nКомпонент Rules 2: {rules2}.\nИсточник: растущие и снижающиеся акции NYSE; даты синхронизированы с SPY.";
    }

    private void CopyTitanicReportClick(object sender, RoutedEventArgs e) =>
        CopyReport(TitanicStatusText?.Text, TitanicResearchText?.Text, "Titanic");

    private void CopyZweigReportClick(object sender, RoutedEventArgs e) =>
        CopyReport(ZweigStatusText?.Text, ZweigResearchText?.Text, "Zweig");

    private static string SummarizeHistoricalEvents(PriceSeries? price, IEnumerable<DateTime> eventDates,
        DateTime asOf, string symbol, bool rising, string mode)
    {
        if (price is null || price.Points.Count == 0)
            return $"ПРОВЕРКА {symbol} · {mode}\nИстория цены отсутствует.";

        var points = price.Points;
        var indices = points.Select((point, index) => (point.Date.Date, index)).ToDictionary(p => p.Date, p => p.index);
        var entries = eventDates.Distinct().Where(date => indices.ContainsKey(date.Date))
            .Select(date => indices[date.Date] + 1).ToArray();
        var result = new StringBuilder($"ПРОВЕРКА {symbol} · {mode}\n{points[0].Date:yyyy-MM-dd} — {asOf:yyyy-MM-dd}. От открытия следующей торговой сессии до открытия через N сессий. Все завершённые эпизоды, включая пересекающиеся; без издержек. Доля {(rising ? "роста" : "снижения")}, число эпизодов, медианная доходность:\n");
        foreach (int horizon in new[] { 8, 16, 32, 48, 64, 96 })
        {
            var returns = entries.Where(entry => entry + horizon < points.Count && points[entry + horizon].Date.Date <= asOf.Date && points[entry].Open > 0)
                .Select(entry => 100 * (points[entry + horizon].Open / points[entry].Open - 1))
                .Where(double.IsFinite).OrderBy(value => value).ToArray();
            if (returns.Length == 0)
            {
                result.AppendLine($"{horizon} сессий — нет завершённых эпизодов");
                continue;
            }
            int matches = returns.Count(value => rising ? value > 0 : value < 0);
            double median = (returns[(returns.Length - 1) / 2] + returns[returns.Length / 2]) / 2;
            result.AppendLine($"{horizon} сессий — {100.0 * matches / returns.Length:F1}% ({matches}/{returns.Length}), медиана {median:+0.00;-0.00;0.00}%");
        }
        return result.Append("Историческая частота, рассчитанная на загруженных данных.").ToString();
    }

    private void CopyReport(string? status, string? explanation, string name)
    {
        try
        {
            Clipboard.SetText(new StringBuilder(status ?? string.Empty)
                .AppendLine().AppendLine().Append(explanation ?? string.Empty).ToString());
            SetStatus($"Отчёт {name} скопирован в буфер обмена.");
        }
        catch (ExternalException)
        {
            SetStatus($"Не удалось скопировать отчёт {name}.", BreadthProgressLevel.Error);
        }
    }
}
