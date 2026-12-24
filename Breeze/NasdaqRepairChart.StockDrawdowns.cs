using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Shapes;

namespace BreezeVL;

internal sealed partial class NasdaqRepairChart
{
    private IReadOnlyDictionary<DateTime, Sp500StockDrawdowns.Day>? _drawdownDays;
    private Sp500StockDrawdowns.Settings _drawdownSettings = Sp500StockDrawdowns.Settings.Default;
    private IReadOnlyDictionary<DateTime, PricePoint> _drawdownPrices = new Dictionary<DateTime, PricePoint>();
    private static readonly Color DrawdownPurple = Color.FromRgb(113, 24, 126);
    private static readonly Color DrawdownTop = Color.FromRgb(30, 42, 142);
    private static readonly Color DrawdownLow = Color.FromRgb(195, 42, 47);

    private static byte StockDrawdownsAlpha(int lots) => lots switch { 3 => 84, 2 => 42, 1 => 21, _ => 0 };

    private void DrawStockDrawdownsLegend()
    {
        double x = 10;
        double y = 24;
        if (ActualWidth >= 660) { x = 260; y = 5; }
        else if (_showEma) x = 165;
        double chipWidth = Math.Min(92, Math.Max(56, (ActualWidth - x - 12) / 4));
        for (int lots = 3; lots >= 1; lots--)
        {
            var chip = new Rectangle
            {
                Width = chipWidth - 3, Height = 15,
                Fill = new SolidColorBrush(Color.FromArgb(StockDrawdownsAlpha(lots), 0, 128, 0)),
                Stroke = new SolidColorBrush(Color.FromRgb(122, 161, 133)), StrokeThickness = 0.6,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(chip, x);
            Canvas.SetTop(chip, y);
            _canvas.Children.Add(chip);
            int stage = 3 - lots;
            int from = stage == 0 ? 1 : Sp500StockDrawdowns.ExitAges[stage - 1] + 1;
            string label = $"{lots} {(lots == 1 ? "лот" : "лота")} · {from}–{Sp500StockDrawdowns.ExitAges[stage]}";
            AddText(label, x + 3, y + 1, 9, Color.FromRgb(32, 82, 49), FontWeights.Normal);
            x += chipWidth;
        }
        AddText("│ Вход", x + 3, y + 1, 9, Colors.Red, FontWeights.Normal);
    }

    public void SetStockDrawdowns(PriceSeries? spy,
        IReadOnlyDictionary<DateTime, Sp500StockDrawdowns.Day>? days, Sp500StockDrawdowns.Settings settings)
    {
        if (!ReferenceEquals(_spy, spy))
        {
            _spy = spy;
            _spyEma = BuildEmaSeries(spy);
            _drawdownPrices = spy?.Points.ToDictionary(point => point.Date.Date) ?? [];
        }
        _drawdownDays = days;
        _drawdownSettings = settings;
        _mode = NasdaqRepairViewMode.StockDrawdowns;
        if (IsVisible) RenderSeries();
    }

    private void RenderStockDrawdowns()
    {
        if (_drawdownDays is null || _drawdownDays.Count == 0)
        {
            SetMessage(Sp500StockDrawdowns.Name, "Ожидание истории компонентов S&P 500 от WealthData");
            return;
        }
        if (ActualWidth < 120 || ActualHeight < 260) return;
        var days = _drawdownDays.Values
            .Where(day => day.Date >= (_viewportStart ?? DateTime.MinValue) &&
                          day.Date <= (_viewportEnd ?? DateTime.MaxValue))
            .ToArray();
        if (days.Length < 2)
        {
            SetMessage(Sp500StockDrawdowns.Name, "В выбранном диапазоне нет истории широты");
            return;
        }
        _renderedDates = days.Select(day => day.Date).ToArray();
        _canvas.Children.Clear();
        _cursorLine = null;
        _left = 62;
        _top = 38;
        const double gap = 10;
        _width = Math.Max(1, ActualWidth - _left - 62);
        _plotBottom = ActualHeight - 25;
        _paneContentHeight = _plotBottom - _top - gap;
        double priceHeight = Math.Clamp(_paneContentHeight * _priceShare, 60, _paneContentHeight - 60);
        double breadthHeight = _paneContentHeight - priceHeight;
        double breadthTop = _top + priceHeight + gap;
        _firstDividerY = breadthTop - gap / 2;
        _secondDividerY = double.NaN;
        _slots = days.Length - 1;
        double slotWidth = _width / _slots;
        double X(int index) => _left + slotWidth * index;
        double Y(double value) => breadthTop + breadthHeight * (1.0 - value / 100.0);

        AddText(Sp500StockDrawdowns.Name, 10, 7, 15, Color.FromRgb(32, 82, 49), FontWeights.SemiBold);
        if (_showEma) DrawEmaLegend();
        DrawStockDrawdownsLegend();
        DrawPaneBackground(_top, priceHeight);
        DrawPaneBackground(breadthTop, breadthHeight);
        DrawPriceGrid(_top, priceHeight);
        for (int i = 0; i < days.Length; i++)
        {
            var day = days[i];
            double left = Math.Max(_left, X(i) - slotWidth / 2);
            double right = Math.Min(_left + _width, X(i) + slotWidth / 2);
            byte alpha = StockDrawdownsAlpha(day.Lots);
            if (alpha > 0)
            {
                var band = new Rectangle { Width = right - left, Height = priceHeight,
                    Fill = new SolidColorBrush(Color.FromArgb(alpha, 0, 128, 0)), IsHitTestVisible = false };
                Canvas.SetLeft(band, left);
                Canvas.SetTop(band, _top);
                _canvas.Children.Add(band);
            }
            if (day.PositionEvent.StartsWith("Вход", StringComparison.Ordinal) ||
                day.PositionEvent.StartsWith("Докупка", StringComparison.Ordinal))
            {
                _canvas.Children.Add(new Line { X1 = X(i), X2 = X(i), Y1 = _top, Y2 = _top + priceHeight,
                    Stroke = new SolidColorBrush(Color.FromArgb(128, 255, 0, 0)), StrokeThickness = 5,
                    IsHitTestVisible = false });
                var prior = _drawdownDays.Values.LastOrDefault(point => point.Date < day.Date);
                string message = $"{day.Date:yyyy-MM-dd} · {day.PositionEvent} · {day.Lots} из 3 лотов";
                if (prior is not null)
                {
                    int threshold = prior.Signal == "TOP" ? _drawdownSettings.TopLevel : _drawdownSettings.EntryLevel;
                    message += $"\nДата сигнала: {prior.Date:yyyy-MM-dd}. {prior.Signal}.\nДоля акций S&P 500 в просадке {_drawdownSettings.DrawdownDepth}% и более: {prior.Breadth:F2}%. Порог: {threshold}%.";
                }
                var hit = new Rectangle { Width = 12, Height = priceHeight, Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = Cursors.Help };
                Canvas.SetLeft(hit, X(i) - 6); Canvas.SetTop(hit, _top);
                Panel.SetZIndex(hit, 900);
                hit.MouseEnter += (_, _) => { CloseEventHint(); _eventHintOwner = hit; _bounceHint = message; _eventHintTimer.Start(); };
                hit.MouseLeave += (_, _) => CloseEventHint();
                _canvas.Children.Add(hit);
            }
        }
        DrawPriceSeries("SPY", true, _drawdownPrices, _spyEma, X, _top, priceHeight,
            Color.FromRgb(38, 47, 42), true, false, SpyEmaColors);

        foreach (int tick in new[] { 0, 25, 50, 75, 100 })
        {
            double y = Y(tick);
            _canvas.Children.Add(new Line { X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y,
                Stroke = Brushes.LightGray, StrokeThickness = 0.6, IsHitTestVisible = false });
            AddText(tick.ToString(), 30, y - 7, 9, Colors.DimGray, FontWeights.Normal);
            AddText(tick.ToString(), _left + _width + 5, y - 7, 9, Colors.DimGray, FontWeights.Normal);
        }
        if (_drawdownSettings.UseTop) Threshold(_drawdownSettings.TopLevel, "TOP", DrawdownTop);
        Threshold(_drawdownSettings.EntryLevel, "", DrawdownPurple);
        if (_drawdownSettings.UseLow) Threshold(_drawdownSettings.LowLevel, "LOW", DrawdownLow);
        Polyline? line = null;
        for (int i = 0; i < days.Length; i++)
        {
            if (!double.IsFinite(days[i].Breadth))
            {
                line = null;
                continue;
            }
            if (line is null)
            {
                line = new Polyline { Stroke = new SolidColorBrush(DrawdownPurple),
                    StrokeThickness = 1.7, IsHitTestVisible = false };
                _canvas.Children.Add(line);
            }
            line.Points.Add(new Point(X(i), Y(days[i].Breadth)));
        }
        AddText($"Доля акций на {_drawdownSettings.DrawdownDepth}% и более ниже максимума закрытия",
            _left + 5, breadthTop + 3, 10, DrawdownPurple, FontWeights.SemiBold);
        DrawPaneDivider(_firstDividerY);
        DrawDateLabels(X);
        DrawCursor();

        void Threshold(int percent, string label, Color color)
        {
            double y = Y(percent);
            _canvas.Children.Add(new Line { X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(color), StrokeDashArray = [3.0, 2.0],
                StrokeThickness = 1, IsHitTestVisible = false });
            AddText($"{label} {percent}%", _left + _width + 22, y - 7, 9, color, FontWeights.SemiBold);
        }
    }
}
