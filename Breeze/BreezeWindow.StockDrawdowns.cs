using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace BreezeVL;

public partial class BreezeWindow
{
    private readonly TabItem _vxnReversalTab = new()
    {
        Header = new TextBlock { Text = "VXN Reversal", Width = 112, TextAlignment = TextAlignment.Center }
    };

    private Sp500StockDrawdowns.Source? _stockDrawdownSource;
    private IReadOnlyDictionary<DateTime, Sp500StockDrawdowns.Counts>? _stockDefaultCounts;
    private IReadOnlyDictionary<DateTime, Sp500StockDrawdowns.Day>? _stockDrawdownDays;
    private Sp500StockDrawdowns.Settings _stockSettings = Sp500StockDrawdowns.Settings.Default;
    private int _stockDrawdownGeneration;
    private bool _changingStockPreset;
    private string _stockDrawdownsBaseExplanation = string.Empty;
    private (string Title, string[] Header, string[][] Rows)[] _stockStatisticsTables = [];
    private static readonly (string Name, Sp500StockDrawdowns.Settings Settings)[] StockPresets = Sp500StockDrawdowns.Presets;
    private record StockEvent(string Name, int Depth, int Threshold, DateTime SignalDate, double Breadth,
        DateTime? EntryDate, string Kind);
    private record StockPresetResult(
        Dictionary<Sp500StockDrawdowns.Settings, Dictionary<DateTime, Sp500StockDrawdowns.Day>> Days,
        Dictionary<DateTime, List<StockEvent>> Signals,
        Dictionary<DateTime, List<StockEvent>> Entries);
    private Task<StockPresetResult>? _stockPresetTask;
    private StockPresetResult? _stockPresetResult;

    private object? SelectedAnalysisTab => ReferenceEquals(BreadthTabs.SelectedItem, AllBreezeTab)
        ? AllBreezeTabs.SelectedItem : BreadthTabs.SelectedItem;

    private void MoveNasdaqPage(bool showVxn)
    {
        TabItem destination = showVxn ? _vxnReversalTab : NasdaqRepairTab;
        TabItem source = showVxn ? NasdaqRepairTab : _vxnReversalTab;
        if (source.Content is UIElement page && destination.Content is null)
        {
            source.Content = null;
            destination.Content = page;
        }
        bool restoring = _restoringTradingOptions;
        _restoringTradingOptions = true;
        try
        {
            NasdaqRepairMode.SelectedIndex = showVxn ? 1 : 0;
            NasdaqRepairShowSpy.IsChecked = showVxn ? _layoutState.VxnReversalShowSpy : _layoutState.NasdaqRepairShowSpy;
            NasdaqRepairShowQqq.IsChecked = showVxn ? _layoutState.VxnReversalShowQqq : _layoutState.NasdaqRepairShowQqq;
            NasdaqRepairShowEma.IsChecked = showVxn ? _layoutState.VxnReversalShowEma : _layoutState.NasdaqRepairShowEma;
            _layoutState.NasdaqRepairMode = showVxn ? "VxnReversal" : "Repair";
        }
        finally { _restoringTradingOptions = restoring; }
        SavePersistentLayout();
    }

    private void InitializeStockDrawdownsControls()
    {
        StockDrawdownsPeak.ItemsSource = Catalog.Ints("StockDrawdowns", "PeakChoices");
        StockDrawdownsDepth.ItemsSource = Catalog.Ints("StockDrawdowns", "DepthChoices");
        StockDrawdownsEntry.ItemsSource = Catalog.Ints("StockDrawdowns", "EntryChoices");
        StockDrawdownsPreset.ItemsSource = StockPresets.Select(preset => preset.Name).ToArray();
        StockDrawdownsTop.ItemsSource = Catalog.Ints("StockDrawdowns", "TopChoices");
        StockDrawdownsLow.ItemsSource = Catalog.Ints("StockDrawdowns", "LowChoices");
        StockDrawdownsPeak.SelectedItem = _stockSettings.PeakSessions;
        StockDrawdownsDepth.SelectedItem = _stockSettings.DrawdownDepth;
        StockDrawdownsEntry.SelectedItem = _stockSettings.EntryLevel;
        StockDrawdownsTop.SelectedItem = _stockSettings.TopLevel;
        StockDrawdownsLow.SelectedItem = _stockSettings.LowLevel;
        StockDrawdownsConfirm.IsChecked = _stockSettings.Confirm;
        StockDrawdownsUseTop.IsChecked = _stockSettings.UseTop;
        StockDrawdownsUseLow.IsChecked = _stockSettings.UseLow;
        StockDrawdownsPreset.SelectedIndex = 0;
        StockDrawdownsChart.SetStockDrawdowns(null, null, _stockSettings);
        StockDrawdownsExplanation.Text = _stockDrawdownsBaseExplanation =
            "ИДЕЯ\nМассовая просадка компонентов S&P 500 может предшествовать восстановлению индекса. " +
            "Индикатор показывает долю акций, закрывшихся на заданный процент или больше ниже своего скользящего максимума закрытия.\n\n" +
            "ТОРГОВАЯ МОДЕЛЬ\nОсновной сигнал — пересечение порога доли снизу вверх. При включённом подтверждении " +
            "на следующей сессии должна вырасти доля акций в пределах 5% от своих максимумов. TOP даёт отдельный сигнал при пересечении снизу вверх. " +
            "Сигнал запускает отсчёт заново и доводит позицию до трёх частей. Выходы по одной части через 16, 32 и 48 сессий; " +
            "пересечение LOW сверху вниз закрывает все части. Расчёт сигналов на закрытии, исполнение на следующем открытии.\n\n" +
            "ЗЕЛЁНЫЕ ЗОНЫ\n3 лота — первые 16 сессий (33%); 2 лота — 17–32 (16,5%); 1 лот — 33–48 (8,25%). Красная линия — вход или докупка. При повторном сигнале отсчёт начинается заново.\n\n" +
            "ИССЛЕДОВАНИЯ\nВ таблице Sentiment Trader показан рост S&P 500 в течение четырёх месяцев. 74% — нижняя граница общего диапазона статьи. У авторов пороги две трети и 39,92%; в Breeze используются 66% и 40%. Исследование Wealth-Lab с выходом через 64 сессии использует отдельную конфигурацию. Текущая проверка SPY включает пересекающиеся эпизоды, без издержек, от следующего открытия до открытия через N сессий.\n\n" +
            "RULES 1 И RULES 2\nТекущий вклад — 0 баллов на каждой ступени. График показывает самостоятельную стратегию.";
        UpdateStockDrawdownsStatistics(null);
    }

    private void SetStockDrawdownsSource(BreadthCalculationResult? result)
    {
        _stockDrawdownSource = result?.StockDrawdownSource;
        _stockDefaultCounts = result?.StockDrawdowns;
        _stockPresetResult = null;
        _stockPresetTask = null;
        StockDrawdownsEvents.Text = "";
        StockDrawdownsEventsCard.Visibility = Visibility.Collapsed;
        if (result is null)
        {
            _stockDrawdownGeneration++;
            _stockDrawdownDays = null;
            StockDrawdownsChart.SetStockDrawdowns(null, null, _stockSettings);
            StockDrawdownsStatus.Text = "Ожидание расчёта";
            StockDrawdownsStatusCard.Visibility = Visibility.Visible;
        }
        else
        {
            if (_stockDrawdownSource is { } source && _stockDefaultCounts is { } counts && _sp500PriceSeries is { } spy)
                _stockPresetTask = Task.Run(() => CalculateStockPresets(source, counts, spy.Points.Select(point => point.Date).ToArray()));
            _ = RefreshStockDrawdownsAsync();
        }
    }

    private void StockDrawdownsPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringTradingOptions || _changingStockPreset || StockDrawdownsPreset.SelectedIndex < 0) return;
        var settings = StockPresets[StockDrawdownsPreset.SelectedIndex].Settings;
        _changingStockPreset = true;
        try
        {
            StockDrawdownsPeak.SelectedItem = settings.PeakSessions;
            StockDrawdownsDepth.SelectedItem = settings.DrawdownDepth;
            StockDrawdownsEntry.SelectedItem = settings.EntryLevel;
            StockDrawdownsConfirm.IsChecked = settings.Confirm;
            StockDrawdownsUseTop.IsChecked = settings.UseTop;
            StockDrawdownsTop.SelectedItem = settings.TopLevel;
            StockDrawdownsUseLow.IsChecked = settings.UseLow;
            StockDrawdownsLow.SelectedItem = settings.LowLevel;
        }
        finally { _changingStockPreset = false; }
        _ = RefreshStockDrawdownsAsync();
    }

    private void StockDrawdownsSettingsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_restoringTradingOptions && !_changingStockPreset) _ = RefreshStockDrawdownsAsync();
    }

    private void StockDrawdownsToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!_restoringTradingOptions && !_changingStockPreset) _ = RefreshStockDrawdownsAsync();
    }

    private void StockDrawdownsEmaChanged(object sender, RoutedEventArgs e)
    {
        StockDrawdownsChart?.SetShowEma(StockDrawdownsShowEma?.IsChecked == true);
        if (!_restoringTradingOptions && StockDrawdownsShowEma is not null)
        {
            _layoutState.StockDrawdownsShowEma = StockDrawdownsShowEma.IsChecked == true;
            SavePersistentLayout();
        }
    }

    private async Task RefreshStockDrawdownsAsync()
    {
        if (StockDrawdownsChart is null || StockDrawdownsPeak.SelectedItem is not int peak ||
            StockDrawdownsDepth.SelectedItem is not int depth || StockDrawdownsEntry.SelectedItem is not int entry ||
            StockDrawdownsTop.SelectedItem is not int top || StockDrawdownsLow.SelectedItem is not int low)
            return;

        var settings = new Sp500StockDrawdowns.Settings(peak, depth, entry, StockDrawdownsConfirm.IsChecked == true,
            StockDrawdownsUseTop.IsChecked == true, top, StockDrawdownsUseLow.IsChecked == true, low);
        StockDrawdownsTop.IsEnabled = settings.UseTop;
        StockDrawdownsLow.IsEnabled = settings.UseLow;
        _stockSettings = settings;
        StockDrawdownsExplanation.Text = _stockDrawdownsBaseExplanation;
        UpdateStockDrawdownsStatistics(null);
        _changingStockPreset = true;
        StockDrawdownsPreset.SelectedIndex = Array.FindIndex(StockPresets, preset => preset.Settings == settings);
        _changingStockPreset = false;
        if (!_restoringTradingOptions)
            SavePersistentLayout();
        int generation = ++_stockDrawdownGeneration;
        var source = _stockDrawdownSource;
        var spy = _sp500PriceSeries;
        var defaultCounts = _stockDefaultCounts;
        if (source is null || spy is null || defaultCounts is null)
        {
            _stockDrawdownDays = null;
            StockDrawdownsChart.SetStockDrawdowns(spy, null, settings);
            StockDrawdownsStatus.Text = "Выберите S&P 500 от WealthData и выполните пересчёт.";
            StockDrawdownsStatusCard.Visibility = Visibility.Visible;
            return;
        }

        StockDrawdownsStatus.Text = "Пересчёт широты S&P 500…";
        StockDrawdownsStatusCard.Visibility = Visibility.Visible;
        _stockDrawdownDays = null;
        StockDrawdownsChart.SetStockDrawdowns(spy, null, settings);
        StockDrawdownsChart.SetMessage(Sp500StockDrawdowns.Name, "Пересчёт широты S&P 500…");
        try
        {
            Sp500StockDrawdowns.Settings defaults = Sp500StockDrawdowns.Settings.Default;
            var presets = _stockPresetTask is { } task ? await task : null;
            if (generation != _stockDrawdownGeneration) return;
            _stockPresetResult = presets;
            RefreshOperationalMarketSetup();
            var days = presets is not null && presets.Days.TryGetValue(settings, out var presetDays)
                ? presetDays : await Task.Run(() =>
            {
                var counts = peak == defaults.PeakSessions && depth == defaults.DrawdownDepth
                    ? defaultCounts : Sp500StockDrawdowns.Recount(source, settings);
                return Sp500StockDrawdowns.BuildDays(spy.Points.Select(point => point.Date), counts, settings);
            });
            if (generation != _stockDrawdownGeneration) return;
            _stockDrawdownDays = days;
            StockDrawdownsChart.SetStockDrawdowns(spy, days, settings);
            DateTime date = _cursorDate ?? spy.Points[^1].Date;
            UpdateExpirationWarning(date);
            if (ReferenceEquals(SelectedAnalysisTab, StockDrawdownsTab))
                ApplyCursorValues(date);
            else
                UpdateStockDrawdownsPanel(date);
        }
        catch (Exception ex)
        {
            if (generation != _stockDrawdownGeneration) return;
            StockDrawdownsChart.SetMessage(Sp500StockDrawdowns.Name, "Расчёт широты не выполнен");
            StockDrawdownsStatus.Text = $"Расчёт широты не выполнен. {ex.Message}";
            StockDrawdownsEvents.Text = $"Ошибка расчёта событий: {ex.Message}";
            StockDrawdownsStatusCard.Visibility = Visibility.Visible;
            StockDrawdownsEventsCard.Visibility = Visibility.Visible;
        }
    }

    private static StockPresetResult CalculateStockPresets(Sp500StockDrawdowns.Source source,
        IReadOnlyDictionary<DateTime, Sp500StockDrawdowns.Counts> defaultCounts, DateTime[] sessions)
    {
        var result = new StockPresetResult(new(), new(), new());
        foreach (var preset in StockPresets)
        {
            var counts = preset.Settings == Sp500StockDrawdowns.Settings.Default
                ? defaultCounts : Sp500StockDrawdowns.Recount(source, preset.Settings);
            var days = Sp500StockDrawdowns.BuildDays(sessions, counts, preset.Settings);
            result.Days.Add(preset.Settings, days);
            for (int i = 0; i < sessions.Length; i++)
            {
                var day = days[sessions[i].Date];
                if (day.Signal != "Основной сигнал" && day.Signal != "TOP") continue;
                bool buys = day.TargetLots > day.Lots;
                DateTime? entry = buys && i + 1 < sessions.Length ? sessions[i + 1].Date : null;
                string kind = buys ? (day.Lots == 0 ? "Открытие позиции" : "Докупка") : "Перезапуск цикла";
                int threshold = day.Signal == "TOP" ? preset.Settings.TopLevel : preset.Settings.EntryLevel;
                double breadth = day.Signal == "Основной сигнал" && preset.Settings.Confirm && i > 0
                    ? days[sessions[i - 1].Date].Breadth : day.Breadth;
                var item = new StockEvent(preset.Name, preset.Settings.DrawdownDepth, threshold, day.Date, breadth, entry, kind);
                AddStockEvent(result.Signals, day.Date, item);
                if (entry.HasValue) AddStockEvent(result.Entries, entry.Value, item);
            }
        }
        return result;
    }

    private static void AddStockEvent(Dictionary<DateTime, List<StockEvent>> index, DateTime date, StockEvent item)
    {
        if (!index.TryGetValue(date, out var events))
            index[date] = events = new();
        events.Add(item);
    }

    private static string StockEventSummary(StockEvent item) =>
        $"Режим {item.Name}. Доля акций S&P 500 в просадке {item.Depth}% и более от своего максимума закрытия достигла {item.Breadth:F2}% и превысила порог {item.Threshold}%.";

    private string? BuildStockDrawdownsWarning(DateTime date)
    {
        if (_stockPresetResult is null) return null;
        var events = new List<StockEvent>();
        if (_stockPresetResult.Signals.TryGetValue(date.Date, out var signals)) events.AddRange(signals);
        if (_stockPresetResult.Entries.TryGetValue(date.Date, out var entries)) events.AddRange(entries);
        return events.Count == 0 ? null : string.Join(Environment.NewLine + "• ", events.Select(item =>
            $"СОБЫТИЕ S&P 500 STOCK DRAWDOWNS. {StockEventSummary(item)}"));
    }

    private void UpdateStockDrawdownsEvents(DateTime date)
    {
        if (_stockPresetResult is null)
        {
            StockDrawdownsEvents.Text = "";
            StockDrawdownsEventsCard.Visibility = Visibility.Collapsed;
            return;
        }
        var events = new List<string>();
        if (_stockPresetResult.Signals.TryGetValue(date.Date, out var signals))
            events.AddRange(signals.Select(item => $"{StockEventSummary(item)}\nДата сигнала: {item.SignalDate:yyyy-MM-dd}. {item.Kind}: {(item.EntryDate.HasValue ? item.EntryDate.Value.ToString("yyyy-MM-dd") : item.Kind == "Перезапуск цикла" ? "на закрытии" : "следующее открытие")}."));
        if (_stockPresetResult.Entries.TryGetValue(date.Date, out var entries))
            events.AddRange(entries.Select(item => $"{StockEventSummary(item)}\nДата сигнала: {item.SignalDate:yyyy-MM-dd}. {item.Kind}: {date:yyyy-MM-dd}."));
        StockDrawdownsEvents.Text = string.Join("\n\n", events);
        StockDrawdownsEventsCard.Visibility = events.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateStockDrawdownsPanel(DateTime date)
    {
        UpdateStockDrawdownsEvents(date);
        if (_stockDrawdownDays is null) return;
        if (!_stockDrawdownDays.TryGetValue(date.Date, out var day) || !double.IsFinite(day.Breadth))
        {
            StockDrawdownsStatus.Text = $"{date:yyyy-MM-dd}\nДоля акций неизвестна. Нет данных WealthData на эту дату.";
            StockDrawdownsStatusCard.Visibility = Visibility.Visible;
            return;
        }

        UpdateStockDrawdownsStatistics(date);

        bool showStatus = day.Lots > 0 || day.TargetLots > 0 || !string.IsNullOrEmpty(day.Signal) || !string.IsNullOrEmpty(day.PositionEvent);
        StockDrawdownsStatusCard.Visibility = showStatus ? Visibility.Visible : Visibility.Collapsed;
        if (!showStatus)
        {
            StockDrawdownsStatus.Text = "";
            return;
        }

        string position = day.Lots == 0 ? "Нет позиции" : $"{day.Lots} из 3 · день {day.Age}";
        StockDrawdownsStatus.Text =
            $"{date:yyyy-MM-dd}\nДоля акций в просадке: {day.Breadth:F2}%\n" +
            $"Осн. порог: {_stockSettings.EntryLevel}% · TOP: {FormatDrawdownThreshold(_stockSettings.UseTop, _stockSettings.TopLevel)}" +
            $" · LOW: {FormatDrawdownThreshold(_stockSettings.UseLow, _stockSettings.LowLevel)}\n" +
            $"Позиция: {position}\n" +
            $"Исполнение сегодня: {(day.PositionEvent.Length == 0 ? "нет" : day.PositionEvent)}\n" +
            $"Сигнал на закрытии: {(day.Signal.Length == 0 ? "нет" : day.Signal)}\n" +
            $"Цель на следующее открытие: {day.TargetLots} из 3\n" +
            "Вклад в Rules 1 и Rules 2: 0 баллов\nИсточник: WealthData, S&P 500.";
    }

    private void UpdateStockDrawdownsStatistics(DateTime? asOf)
    {
        var tables = new List<(string Title, string[] Header, string[][] Rows)>
        {
            ("Sentiment Trader · 4 месяца", ["Режим", "Доля роста", "Медианный прирост"],
                Catalog.Section("StockDrawdowns").GetProperty("ResearchSentiment").EnumerateArray().Select(row => row.EnumerateArray().Select(v => v.GetString()!).ToArray()).ToArray()),
            ("Wealth-Lab · отдельная проверка", ["Настройки", "Прибыльных сделок"],
                Catalog.Section("StockDrawdowns").GetProperty("ResearchWealthLab").EnumerateArray().Select(row => row.EnumerateArray().Select(v => v.GetString()!).ToArray()).ToArray())
        };
        if (asOf.HasValue && _sp500PriceSeries is { } price && _stockDrawdownDays is not null && price.Points.Count > 0)
        {
            string mode = StockPresets.FirstOrDefault(preset => preset.Settings == _stockSettings).Name ?? "Пользовательские параметры";
            var points = price.Points;
            var indices = points.Select((point, index) => (point.Date.Date, index)).ToDictionary(p => p.Date, p => p.index);
            var entries = _stockDrawdownDays.Values.Where(point => point.Signal == "Основной сигнал" || point.Signal == "TOP")
                .Where(point => indices.ContainsKey(point.Date.Date)).Select(point => indices[point.Date.Date] + 1).Distinct().ToArray();
            var rows = new List<string[]>();
            foreach (int horizon in Catalog.Ints("StockDrawdowns", "StatisticsHorizons"))
            {
                var returns = entries.Where(entry => entry + horizon < points.Count &&
                    points[entry + horizon].Date.Date <= asOf.Value.Date && points[entry].Open > 0)
                    .Select(entry => 100 * (points[entry + horizon].Open / points[entry].Open - 1))
                    .Where(double.IsFinite).OrderBy(value => value).ToArray();
                if (returns.Length == 0)
                {
                    rows.Add([horizon.ToString(), "—", "—", "—"]);
                    continue;
                }
                int wins = returns.Count(value => value > 0);
                double median = (returns[(returns.Length - 1) / 2] + returns[returns.Length / 2]) / 2;
                rows.Add([horizon.ToString(), $"{wins}/{returns.Length}", $"{100.0 * wins / returns.Length:F1}%", $"{median:+0.00;-0.00;0.00}%"]);
            }
            tables.Add(($"Проверка SPY · {mode}\n{points[0].Date:yyyy-MM-dd} — {asOf:yyyy-MM-dd} · фиксированный горизонт",
                ["Сессий", "Прибыльных сделок", "Доля роста", "Медианный прирост"], rows.ToArray()));
        }
        _stockStatisticsTables = tables.ToArray();
        StockDrawdownsStatistics.Children.Clear();
        RenderResearchTables(StockDrawdownsStatistics, _stockStatisticsTables);
    }

    private string FormatStockDrawdownsCursor(DateTime date)
    {
        string ohlc = FormatNasdaqRepairOhlc("SPY", _sp500PriceSeries, date);
        string factor = _stockDrawdownDays is not null && _stockDrawdownDays.TryGetValue(date.Date, out var day) &&
                        double.IsFinite(day.Breadth)
            ? $"Доля в просадке {day.Breadth:F2}% · позиция {day.Lots}/3"
            : "Доля в просадке неизвестна";
        return $"{date:yyyy-MM-dd}   {ohlc}   ·   {factor}";
    }

    private static string FormatDrawdownThreshold(bool enabled, int value) => enabled ? $"{value}%" : "выкл.";

    private void CopyStockDrawdownsReport(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(StockDrawdownsStatus.Text + Environment.NewLine + Environment.NewLine +
                              StockDrawdownsEvents.Text + Environment.NewLine + Environment.NewLine +
                              StockDrawdownsExplanation.Text + "\n\n" + string.Join("\n\n", _stockStatisticsTables.Select(table => table.Title + "\n" +
                                  string.Join("\n", new[] { table.Header }.Concat(table.Rows).Select(row => string.Join(" | ", row))))));
        }
        catch (ExternalException)
        {
            SetStatus("Не удалось скопировать отчёт S&P 500 Stock Drawdowns.");
        }
    }

    private void StockDrawdownsSplitterCompleted(object sender, DragCompletedEventArgs e)
    {
        _layoutState.StockDrawdownsAnalysisRatio = Ratio(
            StockDrawdownsAnalysisColumn.ActualWidth, StockDrawdownsChartColumn.ActualWidth,
            _layoutState.StockDrawdownsAnalysisRatio);
        SavePersistentLayout();
    }
}
