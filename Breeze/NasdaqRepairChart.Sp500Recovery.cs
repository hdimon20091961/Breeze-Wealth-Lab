using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Input;

namespace BreezeVL;

internal sealed partial class NasdaqRepairChart
{
    private IReadOnlyDictionary<DateTime, Sp500Recovery.Day>? _bounceDays;
    private IReadOnlyDictionary<DateTime, PricePoint> _bouncePrices = new Dictionary<DateTime, PricePoint>();
    private string? _bounceHint;
    private double _recoveryThreeThreshold = Sp500Recovery.Three;

    public void SetSp500Recovery(PriceSeries? spy, IReadOnlyDictionary<DateTime, Sp500Recovery.Day> days, double threeThreshold)
    {
        if (!ReferenceEquals(_spy, spy))
        {
            _spy = spy;
            _bouncePrices = spy?.Points.ToDictionary(x => x.Date.Date) ?? [];
        }
        _bounceDays = days;
        _recoveryThreeThreshold = threeThreshold;
        _showEma = false;
        _mode = NasdaqRepairViewMode.Sp500Recovery;
        if (IsVisible) RenderSeries();
    }

    private void RenderSp500Recovery()
    {
        if (_bounceDays is null || ActualWidth < 120 || ActualHeight < 260) return;
        var days = _bounceDays.Values.Where(d => d.Date >= (_viewportStart ?? DateTime.MinValue) &&
            d.Date <= (_viewportEnd ?? DateTime.MaxValue)).ToArray();
        if (days.Length < 2) { SetMessage(Sp500Recovery.Name, "Нет данных SPY в диапазоне"); return; }
        _renderedDates = days.Select(d => d.Date).ToArray();
        _canvas.Children.Clear(); _cursorLine = null;
        _left = 62; _top = 38; _width = Math.Max(1, ActualWidth - 124); _plotBottom = ActualHeight - 25;
        _paneContentHeight = _plotBottom - _top - 20;
        double ph = Math.Clamp(_paneContentHeight * _priceShare, 60, _paneContentHeight - 100);
        double gh = Math.Clamp(_paneContentHeight * _issuesShare, 50, _paneContentHeight - ph - 50);
        double rh = _paneContentHeight - ph - gh, gt = _top + ph + 10, rt = gt + gh + 10;
        _firstDividerY = gt - 5; _secondDividerY = rt - 5; _slots = days.Length - 1;
        double slot = _width / _slots;
        double X(int i) => _left + i * slot;
        AddText("S&P 500 Recovery · SPY", 10, 7, 15, Color.FromRgb(32, 82, 49), FontWeights.SemiBold);
        AddText("│ Сигнал", 250, 7, 13, Colors.Red, FontWeights.Normal);
        AddText("● Люстра", 340, 7, 13, Colors.DarkRed, FontWeights.Normal);
        var holdingChip = new Rectangle { Width = 19, Height = 14, Fill = new SolidColorBrush(Color.FromArgb(42, 0, 128, 0)), Stroke = Brushes.DarkGreen, StrokeThickness = .6, IsHitTestVisible = false };
        Canvas.SetLeft(holdingChip, 437); Canvas.SetTop(holdingChip, 9); _canvas.Children.Add(holdingChip);
        AddText("Удержание", 462, 7, 13, Colors.DarkGreen, FontWeights.Normal);
        DrawPaneBackground(_top, ph); DrawPaneBackground(gt, gh); DrawPaneBackground(rt, rh);
        DrawPriceGrid(_top, ph);
        for (int i = 0; i < days.Length; i++)
        {
            if (days[i].Holding || days[i].Signal)
            {
                double left = Math.Max(_left, X(i) - (days[i].Signal ? 0 : slot / 2)), right = Math.Min(_left + _width, X(i) + slot / 2);
                var band = new Rectangle { Width = right - left, Height = ph, Fill = new SolidColorBrush(Color.FromArgb(42, 0, 128, 0)), IsHitTestVisible = false };
                Canvas.SetLeft(band, left); Canvas.SetTop(band, _top); _canvas.Children.Add(band);
            }
            if (days[i].Signal)
                _canvas.Children.Add(new Line { X1 = X(i), X2 = X(i), Y1 = _top, Y2 = _top + ph,
                    Stroke = new SolidColorBrush(Color.FromArgb(128, 255, 0, 0)), StrokeThickness = 5, IsHitTestVisible = false });
        }
        DrawPriceSeries("SPY", true, _bouncePrices, _spyEma, X, _top, ph, Color.FromRgb(38, 47, 42), true, false, SpyEmaColors);
        var prices = days.Where(d => _bouncePrices.ContainsKey(d.Date)).Select(d => _bouncePrices[d.Date]).ToArray();
        if (prices.Length > 0)
        {
            double lo = prices.Min(p => p.Low), hi = prices.Max(p => p.High), pad = Math.Max(0.01, hi - lo) * .04;
            lo -= pad; hi += pad;
            double Y(double v) => _top + ph * (1 - (v - lo) / Math.Max(.01, hi - lo));
            for (int i = 0; i < days.Length; i++)
            {
                var day = days[i];
                if (double.IsFinite(day.Stop) && day.Stop >= lo && day.Stop <= hi)
                {
                    var dot = new Ellipse { Width = 5, Height = 5, Fill = Brushes.DarkRed, IsHitTestVisible = false };
                    Canvas.SetLeft(dot, X(i) - 2.5); Canvas.SetTop(dot, Y(day.Stop) - 2.5); _canvas.Children.Add(dot);
                    Hint(X(i), Y(day.Stop) - 6, 12, $"{day.Date:yyyy-MM-dd} · Люстра {day.Stop:F2}.\n{day.Status}");
                }
                if (double.IsFinite(day.TakeProfit) && day.TakeProfit >= lo && day.TakeProfit <= hi)
                {
                    var dot = new Ellipse { Width = 3, Height = 3, Fill = Brushes.Green, IsHitTestVisible = false };
                    Canvas.SetLeft(dot, X(i) - 1.5); Canvas.SetTop(dot, Y(day.TakeProfit) - 1.5); _canvas.Children.Add(dot);
                }
                if (day.Signal) Hint(X(i), _top, ph, $"{day.Date:yyyy-MM-dd} · {day.Event}");
            }
        }
        var values = days.SelectMany(d => new[] { d.Gain3, d.Gain4, d.Gain5 }).Where(double.IsFinite).ToArray();
        double min = Math.Min(0, values.DefaultIfEmpty(0).Min()), max = Math.Max(Math.Max(7, Math.Max(_recoveryThreeThreshold, Math.Max(Sp500Recovery.Four, Sp500Recovery.Five)) + .1), values.DefaultIfEmpty(7).Max());
        GridLines(gt, gh, min, max);
        GridLines(rt, rh, -1, 1);
        Curve(d => d.Gain3, gt, gh, min, max, Colors.Purple);
        Curve(d => d.Gain4, gt, gh, min, max, Colors.Blue);
        Curve(d => d.Gain5, gt, gh, min, max, Colors.DarkOrange);
        Level(_recoveryThreeThreshold, gt, gh, min, max, Colors.Purple);
        Level(Sp500Recovery.Four, gt, gh, min, max, Colors.Blue);
        Level(Sp500Recovery.Five, gt, gh, min, max, Colors.DarkOrange);
        Curve(d => d.Rsi, rt, rh, -1, 1, Colors.Red);
        Level(Sp500Recovery.RsiFloor, rt, rh, -1, 1, Colors.DarkBlue);
        AddText($"3 дня Close {Sp500Recovery.Percent(_recoveryThreeThreshold)}", _left + 5, gt + 3, 10, Colors.Purple, FontWeights.Normal);
        AddText($"4 дня Close {Sp500Recovery.Percent(Sp500Recovery.Four)}", _left + 145, gt + 3, 10, Colors.Blue, FontWeights.Normal);
        AddText($"5 дней Close {Sp500Recovery.Percent(Sp500Recovery.Five)}", _left + 275, gt + 3, 10, Colors.DarkOrange, FontWeights.Normal);
        AddText("MyRSI 10,8 + AGC(77)", _left + 5, rt + 3, 10, Colors.Red, FontWeights.Normal);
        DrawPaneDivider(_firstDividerY); DrawPaneDivider(_secondDividerY); DrawDateLabels(X); DrawCursor();

        double Map(double value, double top, double height, double low, double high) => top + height * (high - value) / (high - low);
        void GridLines(double top, double height, double low, double high)
        {
            for (int j = 0; j < 5; j++)
            {
                double val = high - (high - low) * j / 4, y = Map(val, top, height, low, high);
                _canvas.Children.Add(new Line { X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y, Stroke = Brushes.LightGray, StrokeThickness = .6, IsHitTestVisible = false });
                AddText(val.ToString("F1"), 22, y - 7, 9, Colors.DimGray, FontWeights.Normal);
                AddText(val.ToString("F1"), _left + _width + 5, y - 7, 9, Colors.DimGray, FontWeights.Normal);
            }
        }
        void Level(double value, double top, double height, double low, double high, Color color)
        {
            double y = Map(value, top, height, low, high);
            _canvas.Children.Add(new Line { X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(color), StrokeDashArray = [3, 2], StrokeThickness = .8, IsHitTestVisible = false });
        }
        void Curve(Func<Sp500Recovery.Day,double> get, double top, double height, double low, double high, Color color)
        {
            Polyline? line = null;
            for (int i = 0; i < days.Length; i++)
            {
                double v = get(days[i]);
                if (!double.IsFinite(v)) { line = null; continue; }
                if (line is null) { line = new Polyline { Stroke = new SolidColorBrush(color), StrokeThickness = 1.5, IsHitTestVisible = false }; _canvas.Children.Add(line); }
                line.Points.Add(new Point(X(i), Map(v, top, height, low, high)));
            }
        }
        void Hint(double x, double y, double height, string message)
        {
            var hit = new Rectangle { Width = 12, Height = height, Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = Cursors.Help };
            Canvas.SetLeft(hit, x - 6); Canvas.SetTop(hit, y);
            Panel.SetZIndex(hit, 900);
            hit.MouseEnter += (_, _) => { CloseEventHint(); _eventHintOwner = hit; _bounceHint = message; _eventHintTimer.Start(); };
            hit.MouseLeave += (_, _) => CloseEventHint();
            _canvas.Children.Add(hit);
        }
    }
}
