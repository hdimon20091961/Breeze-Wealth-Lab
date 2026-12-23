using Catalog = BreezeHoldPosition.Strategies.EventCatalogParameters;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using System.Globalization;
using System.Windows.Threading;

namespace BreezeVL;

public partial class BreezeWindow
{
    private IReadOnlyDictionary<DateTime, Sp500Recovery.Day> _sp500RecoveryDays = new Dictionary<DateTime, Sp500Recovery.Day>();

    private double _recoveryThreshold = Sp500Recovery.Three;
    private bool _recoverySliderReady;
    private PriceSeries? _recoveryPrice;
    private IReadOnlyDictionary<string, PriceSeries> _recoveryAlternatives = new Dictionary<string, PriceSeries>();
    private (string Title, string[] Header, string[][] Rows)[] BounceTables = [];

    private sealed record RecoveryResult(IReadOnlyDictionary<DateTime, Sp500Recovery.Day> Days,
        (string Title, string[] Header, string[][] Rows)[] Tables);

    private Dictionary<double, RecoveryResult> _recoveryCache = [];
    private CancellationTokenSource? _recoveryCacheCancellation;
    private bool _recoveryTabActive;
    private DispatcherTimer? _recoveryLayoutTimer;

    private void StopRecoveryCache()
    {
        _recoveryCacheCancellation?.Cancel();
        _recoveryCacheCancellation = null;
        _recoveryCache.Clear();
        Sp500RecoveryThreshold.IsEnabled = false;
    }

    private void SetSp500RecoverySource(PriceSeries? price, IReadOnlyDictionary<string, PriceSeries>? alternatives = null)
    {
        StopRecoveryCache();
        _recoveryPrice = price;
        _recoveryAlternatives = alternatives ?? new Dictionary<string, PriceSeries>();
        // Phase Map needs only the current SPY signal; comparisons run on tab activation.
        _sp500RecoveryDays = Sp500Recovery.Build(price, _recoveryThreshold);
        BounceTables = [];
        Sp500RecoveryStatistics.Children.Clear();
        Sp500RecoveryChart.SetSp500Recovery(price, _sp500RecoveryDays, _recoveryThreshold);
        DateTime date = _cursorDate ?? price?.Points.LastOrDefault()?.Date ?? DateTime.Today;
        UpdateSp500RecoveryPanel(date);
        UpdateExpirationWarning(date);

        _recoveryTabActive = ReferenceEquals(SelectedAnalysisTab, Sp500RecoveryTab);
        if (_recoveryTabActive)
            StartRecoveryCache();
    }

    private void UpdateRecoveryActivation(object? selectedTab)
    {
        bool active = ReferenceEquals(selectedTab, Sp500RecoveryTab);
        if (active == _recoveryTabActive) return;
        _recoveryTabActive = active;
        if (active) StartRecoveryCache();
        else
        {
            StopRecoveryCache();
            if (_recoveryLayoutTimer?.IsEnabled == true)
            {
                _recoveryLayoutTimer.Stop();
                SavePersistentLayout();
            }
        }
    }

    private async void StartRecoveryCache()
    {
        StopRecoveryCache();
        BounceTables = [];
        Sp500RecoveryStatistics.Children.Clear();
        if (_recoveryPrice is not { Points.Count: > 0 } price)
        {
            Sp500RecoveryStatistics.Children.Add(new TextBlock { Text = "Ожидание данных SPY.", TextWrapping = TextWrapping.Wrap });
            return;
        }

        Sp500RecoveryStatistics.Children.Add(new TextBlock { Text = "Расчёт девяти порогов S&P 500 Recovery…", TextWrapping = TextWrapping.Wrap });
        var alternatives = _recoveryAlternatives;
        var cancellation = new CancellationTokenSource();
        _recoveryCacheCancellation = cancellation;
        try
        {
            Dictionary<double, RecoveryResult> cache = await Task.Run(() =>
            {
                var result = new Dictionary<double, RecoveryResult>();
                for (int step = 0; step <= Math.Round((Sp500Recovery.MaximumThreshold - Sp500Recovery.MinimumThreshold) / Sp500Recovery.ThresholdStep); step++)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    double threshold = Sp500Recovery.MinimumThreshold + step * Sp500Recovery.ThresholdStep;
                    List<Sp500Recovery.Trade> trades = [];
                    List<Sp500Recovery.FloorOutcome> outcomes = [];
                    var days = Sp500Recovery.Build(price, threshold, trades: trades, outcomes: outcomes);
                    var tables = BuildSp500RecoveryTables(price, alternatives, threshold, trades, outcomes);
                    result.Add(threshold, new RecoveryResult(days, tables));
                }
                return result;
            }, cancellation.Token);
            if (!ReferenceEquals(_recoveryCacheCancellation, cancellation) || !_recoveryTabActive) return;
            _recoveryCache = cache;
            ApplyRecoveryResult();
            Sp500RecoveryThreshold.IsEnabled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (ReferenceEquals(_recoveryCacheCancellation, cancellation))
            {
                Sp500RecoveryStatistics.Children.Clear();
                Sp500RecoveryStatistics.Children.Add(new TextBlock { Text = $"Ошибка расчёта S&P 500 Recovery: {ex.Message}", TextWrapping = TextWrapping.Wrap });
            }
        }
        finally
        {
            if (ReferenceEquals(_recoveryCacheCancellation, cancellation)) _recoveryCacheCancellation = null;
            cancellation.Dispose();
        }
    }

    private void ApplyRecoveryResult()
    {
        if (!_recoveryCache.TryGetValue(_recoveryThreshold, out var result)) return;
        _sp500RecoveryDays = result.Days;
        RefreshOperationalMarketSetup();
        BounceTables = result.Tables;
        Sp500RecoveryChart.SetSp500Recovery(_recoveryPrice, result.Days, _recoveryThreshold);
        Sp500RecoveryExplanation.Text = Sp500Recovery.Explanation(_recoveryThreshold);
        InitializeSp500RecoveryStatistics();
        DateTime date = _cursorDate ?? _recoveryPrice?.Points.LastOrDefault()?.Date ?? DateTime.Today;
        UpdateSp500RecoveryPanel(date);
        UpdateExpirationWarning(date);
        if (_recoveryTabActive) CursorValuesText.Text = FormatSp500RecoveryCursor(date);
    }

    private static double NormalizeRecoveryThreshold(double value) =>
        double.IsFinite(value) ? Math.Clamp(Sp500Recovery.MinimumThreshold + Math.Round((value - Sp500Recovery.MinimumThreshold) / Sp500Recovery.ThresholdStep, MidpointRounding.AwayFromZero) * Sp500Recovery.ThresholdStep, Sp500Recovery.MinimumThreshold, Sp500Recovery.MaximumThreshold) : Sp500Recovery.Three;

    private void InitializeRecoverySlider()
    {
        _recoveryThreshold = NormalizeRecoveryThreshold(_layoutState.Sp500RecoverySliderThreshold);
        Sp500RecoveryThreshold.Minimum = Sp500Recovery.MinimumThreshold;
        Sp500RecoveryThreshold.Maximum = Sp500Recovery.MaximumThreshold;
        Sp500RecoveryThreshold.TickFrequency = Sp500Recovery.ThresholdStep;
        Sp500RecoveryThreshold.SmallChange = Sp500Recovery.ThresholdStep;
        Sp500RecoveryThreshold.LargeChange = Sp500Recovery.ThresholdStep;
        Sp500RecoveryThreshold.Value = _recoveryThreshold;
        UpdateRecoveryThresholdText();
        Sp500RecoveryThreshold.IsEnabled = false;
        _recoveryLayoutTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _recoveryLayoutTimer.Tick += (_, _) => { _recoveryLayoutTimer.Stop(); SavePersistentLayout(); };
        _recoverySliderReady = true;
    }

    private void UpdateRecoveryThresholdText() =>
        Sp500RecoveryThresholdValue.Text = _recoveryThreshold.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU")) + "%";

    private void RecoveryThresholdValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_recoverySliderReady) return;
        double value = NormalizeRecoveryThreshold(e.NewValue);
        if (value == _recoveryThreshold) return;
        _recoveryThreshold = value;
        _layoutState.Sp500RecoverySliderThreshold = value;
        UpdateRecoveryThresholdText();
        ApplyRecoveryResult();
        _recoveryLayoutTimer?.Stop();
        _recoveryLayoutTimer?.Start();
    }

    private void UpdateSp500RecoveryPanel(DateTime date)
    {
        if (!_sp500RecoveryDays.TryGetValue(date.Date, out var day))
        {
            Sp500RecoveryStatus.Text = "";
            Sp500RecoveryStatusCard.Visibility = Visibility.Collapsed;
            Sp500RecoveryEvents.Text = "";
            Sp500RecoveryEventsCard.Visibility = Visibility.Collapsed;
            return;
        }
        Sp500RecoveryStatusCard.Visibility = day.Signal || day.Holding ? Visibility.Visible : Visibility.Collapsed;
        Sp500RecoveryStatus.Text = day.Signal || day.Holding ? $"{day.Date:yyyy-MM-dd}\n{day.Status}\nТекущие окна расчёта:\n3 дня Close: {day.Gain3:F2}%\n4 дня Close: {day.Gain4:F2}%\n5 дней Close: {day.Gain5:F2}%\nMyRSI: {day.Rsi:F3}" +
            (day.FloorDate.HasValue ? $"\nИсходное дно: {day.FloorDate:yyyy-MM-dd}" : "") : "";
        Sp500RecoveryEvents.Text = day.Event;
        Sp500RecoveryEventsCard.Visibility = string.IsNullOrWhiteSpace(day.Event) ? Visibility.Collapsed : Visibility.Visible;
    }

    private string FormatSp500RecoveryCursor(DateTime date) =>
        _sp500RecoveryDays.TryGetValue(date.Date, out var day)
            ? $"{date:yyyy-MM-dd} · Close(3) {day.Gain3:F2}% · Close(4) {day.Gain4:F2}% · Close(5) {day.Gain5:F2}% · MyRSI {day.Rsi:F3} · {day.Status}"
            : $"{date:yyyy-MM-dd} · Нет данных SPY";

    private string? BuildSp500RecoveryWarning(DateTime date) =>
        _sp500RecoveryDays.TryGetValue(date.Date, out var day) && !string.IsNullOrWhiteSpace(day.Event)
            ? $"СОБЫТИЕ S&P 500 Recovery. {day.Event}" : null;

    private static (string Title, string[] Header, string[][] Rows)[] BuildSp500RecoveryTables(
        PriceSeries price, IReadOnlyDictionary<string, PriceSeries> alternatives, double threshold,
        List<Sp500Recovery.Trade> trades, List<Sp500Recovery.FloorOutcome> outcomes)
    {
        if (price.Points is not { Count: > 0 } prices) return [];
        DateTime end = prices[^1].Date.Date;
        DateTime start = prices[0].Date.Date;
        int[] comparisonYears = Catalog.Ints("Recovery", "ComparisonYears");
        var twelve = trades.Where(t => t.Entry >= end.AddYears(-comparisonYears[0])).ToArray();
        var ten = trades.Where(t => t.Entry >= end.AddYears(-comparisonYears[1])).ToArray();
        string Average(IEnumerable<Sp500Recovery.Trade> data)
        {
            var a = data.ToArray();
            return a.Length == 0 ? "—" : a.Average(t => t.Return).ToString("+0.00;-0.00;0.00", CultureInfo.GetCultureInfo("ru-RU")) + "%";
        }
        string Wins(IEnumerable<Sp500Recovery.Trade> data)
        {
            var a = data.ToArray();
            return $"{a.Count(t => t.Return > 0)}/{a.Length}";
        }
        string[] Summary(string label, IEnumerable<Sp500Recovery.Trade> data) => [label, Wins(data), Average(data)];
        string[] Stage(string label, string threshold, IEnumerable<Sp500Recovery.Trade> data) =>
            [label, threshold, Wins(data), Average(data)];
        string three = "Close > " + Sp500Recovery.Percent(threshold);
        var stage3 = trades.Where(t => t.FirstSignal == 3).ToArray();
        List<string[]> comparison = [["SPY", Wins(twelve), Average(twelve), "0,00 п.п."]];
        foreach (string symbol in Catalog.Section("Recovery").GetProperty("AlternativeSymbols").EnumerateArray().Select(x => x.GetString()!))
        {
            if (!alternatives.TryGetValue(symbol, out var instrument))
            {
                comparison.Add([symbol, "нет данных", "—", "—"]);
                continue;
            }
            List<Sp500Recovery.Trade> alt = [];
            Sp500Recovery.Build(price, threshold, instrument, alt);
            var baseline = twelve.ToDictionary(t => t.Entry);
            var common = alt.Where(t => baseline.ContainsKey(t.Entry)).ToArray();
            if (common.Length == 0) { comparison.Add([symbol, "0/0", "—", "—"]); continue; }
            double delta = common.Average(t => t.Return - baseline[t.Entry].Return);
            comparison.Add([symbol, Wins(common), Average(common), delta.ToString("+0.00;-0.00;0.00", CultureInfo.GetCultureInfo("ru-RU")) + " п.п."]);
        }
        string[] FloorRow(string label, IEnumerable<Sp500Recovery.FloorOutcome> data)
        {
            var a = data.ToArray();
            return [label, $"{a.Count(x => x.Survived)}/{a.Length}"];
        }
        return
        [
            ($"Результаты SPY · {start:yyyy}–{end:yyyy}", ["Период", "Прибыльных\nсделок", "Средний\nприрост"],
            [
                Summary("Вся доступная история", trades),
                Summary($"{comparisonYears[0]} лет", twelve), Summary($"{comparisonYears[1]} лет", ten)
            ]),
            ("Развитие сигналов · вся доступная история", ["Сигнал / подтверждение", "Порог\nроста", "Прибыльных\nсделок", "Средний\nприрост"],
            [
                Stage("3 дня без подтверждения", three, stage3.Where(t => !t.Confirm4 && !t.Confirm5)),
                Stage("3 дня + подтверждение на 4-й день", three + $"\nClose > {Sp500Recovery.Percent(Sp500Recovery.Four)}", stage3.Where(t => t.Confirm4)),
                Stage("3 дня + подтверждение только на 5-й день", three + $"\nClose > {Sp500Recovery.Percent(Sp500Recovery.Five)}", stage3.Where(t => !t.Confirm4 && t.Confirm5)),
                Stage("Первый сигнал на 4-й день", $"Close > {Sp500Recovery.Percent(Sp500Recovery.Four)}", trades.Where(t => t.FirstSignal == 4)),
                Stage("Первый сигнал на 5-й день", $"Close > {Sp500Recovery.Percent(Sp500Recovery.Five)}", trades.Where(t => t.FirstSignal == 5))
            ]),
            ($"Исходный минимум не пробит по Close за {Sp500Recovery.FloorOutcomeSessions} сессий после сигнала", ["Сигнал", "Не пробит / всего"],
            [
                FloorRow("Все сигналы", outcomes),
                FloorRow("Трёхдневные", outcomes.Where(x => x.Days == 3)),
                FloorRow("Четырёхдневные", outcomes.Where(x => x.Days == 4)),
                FloorRow("Пятидневные", outcomes.Where(x => x.Days == 5)),
                FloorRow("Последние 12 лет", outcomes.Where(x => x.Signal >= end.AddYears(-12)))
            ]),
            ("Сравнение ETF · 12 лет", ["Инструмент", "Прибыльных\nсделок", "Средний\nприрост", "Δ к SPY"], comparison.ToArray())
        ];
    }

    private void InitializeSp500RecoveryStatistics()
    {
        Sp500RecoveryStatistics.Children.Clear();
        RenderResearchTables(Sp500RecoveryStatistics, BounceTables);
        Sp500RecoveryStatistics.Children.Add(new TextBlock
        {
            Text = "Расчёт Breeze по доступным дневным данным, без издержек. ETF сравниваются на совпадающих датах входа; Δ рассчитана на общей выборке каждого ETF и SPY. Критерий непробития дна считается по сигналам с завершённым 25-сессионным горизонтом. Данные события редки, поэтому выборка небольшая.",
            FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0)
        });
    }

    private static void RenderResearchTables(StackPanel panel, IEnumerable<(string Title, string[] Header, string[][] Rows)> tables)
    {
        foreach (var table in tables)
        {
            panel.Children.Add(new TextBlock
            {
                Text = table.Title, FontWeight = FontWeights.SemiBold, FontSize = 12.5,
                Margin = new Thickness(0, 7, 0, 4), TextWrapping = TextWrapping.Wrap
            });
            var grid = new Grid();
            double[] widths = table.Header.Length == 2 ? [1.6, 1.0] : table.Header.Length == 3 ? [1.5, 1.1, 1.1] :
                table.Header[1].StartsWith("Порог", StringComparison.Ordinal) ? [1.65, 1.4, 1.05, 0.95] : [1.2, 1.1, 1.05, 1.1];
            foreach (double width in widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            var rows = new[] { table.Header }.Concat(table.Rows).ToArray();
            for (int row = 0; row < rows.Length; row++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (int col = 0; col < rows[row].Length; col++)
                {
                    var cell = new Border
                    {
                        BorderBrush = new SolidColorBrush(Color.FromRgb(199, 211, 223)),
                        BorderThickness = new Thickness(0.5),
                        Background = row == 0 ? new SolidColorBrush(Color.FromRgb(232, 240, 246)) :
                            row % 2 == 0 ? new SolidColorBrush(Color.FromRgb(246, 249, 252)) : Brushes.White,
                        Padding = new Thickness(4, 4, 4, 4),
                        Child = new TextBlock
                        {
                            Text = rows[row][col], FontSize = 11.5,
                            FontWeight = row == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                            TextWrapping = TextWrapping.Wrap
                        }
                    };
                    Grid.SetRow(cell, row); Grid.SetColumn(cell, col);
                    grid.Children.Add(cell);
                }
            }
            panel.Children.Add(grid);
        }
    }

    private void CopySp500RecoveryReport(object sender, RoutedEventArgs e) =>
        Clipboard.SetText(Sp500RecoveryStatus.Text + "\n\n" + Sp500RecoveryEvents.Text + "\n\n" + Sp500Recovery.Explanation(_recoveryThreshold) + "\n\n" + string.Join("\n\n", BounceTables.Select(table => table.Title + "\n" +
            string.Join("\n", new[] { table.Header }.Concat(table.Rows).Select(row => string.Join(" | ", row))))));
}
