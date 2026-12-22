using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace BreezeVL;

internal sealed class ZweigChart : Border
{
    private readonly Canvas _canvas = new();
    private readonly DispatcherTimer _hintTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly TextBlock _hintText = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 350, Margin = new Thickness(8) };
    private readonly Popup _hintPopup = new() { IsHitTestVisible = false, StaysOpen = true, Placement = PlacementMode.Relative };
    private FrameworkElement? _hintOwner;
    private PriceSeries? _priceSeries;
    private ZweigSeries? _series;
    private HoldConfidenceSeries? _holdConfidence;
    private string _scoreModelName = "Rules1";
    public void SetScoreModelName(string name) { _scoreModelName = name; if (IsVisible) RenderSeries(); }
    private bool _showCandles;
    private bool _showHoldConfidence = true;
    private DateTime? _viewportStart;
    private DateTime? _viewportEnd;
    private IReadOnlyList<(PricePoint Price, ZweigPoint Zweig)> _rendered = [];
    private IReadOnlyList<HoldConfidencePoint?> _renderedHoldConfidence = [];
    private DateTime? _cursorDate;
    private Line? _cursorLine;
    private bool _cursorPinned;
    private double _left;
    private double _top;
    private double _width;
    private double _fullPlotHeight;
    private double _paneRatio = 0.68;
    private double _paneAvailableHeight;
    private double _dividerCenterY;
    private double _dividerOffset;
    private bool _paneResizeActive;
    private double _horizontalSlots = 1.0;

    public event Action<DateTime>? CursorDateChanged;

    public ZweigChart()
    {
        Background = Brushes.White;
        BorderBrush = new SolidColorBrush(Color.FromRgb(190, 210, 198));
        BorderThickness = new Thickness(1);
        Margin = new Thickness(4);
        Child = _canvas;
        _hintPopup.PlacementTarget = _canvas;
        _hintPopup.Child = new Border { Background = Brushes.White, BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1), Child = _hintText, IsHitTestVisible = false };
        _hintTimer.Tick += (_, _) =>
        {
            _hintTimer.Stop();
            if (_hintOwner?.IsMouseOver != true) return;
            _hintPopup.Child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Size size = _hintPopup.Child.DesiredSize;
            _hintPopup.HorizontalOffset = Math.Clamp(Canvas.GetLeft(_hintOwner) + 16, 0, Math.Max(0, ActualWidth - size.Width));
            _hintPopup.VerticalOffset = Math.Clamp(_top + 8, 0, Math.Max(0, ActualHeight - size.Height));
            _hintPopup.IsOpen = true;
        };
        Unloaded += (_, _) => CloseHint();
        SizeChanged += (_, _) => RenderSeries();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Dispatcher.BeginInvoke(new Action(RenderSeries));
            else CloseHint();
        };
        MouseMove += ChartMouseMove;
    }

    public void SetData(PriceSeries? priceSeries, ZweigSeries? series)
    {
        _priceSeries = priceSeries;
        _series = series;
        if (IsVisible) RenderSeries();
    }

    public void SetShowCandles(bool showCandles) { _showCandles = showCandles; if (IsVisible) RenderSeries(); }
    public void SetHoldConfidence(HoldConfidenceSeries? series) { _holdConfidence = series; if (IsVisible) RenderSeries(); }
    public void SetShowHoldConfidence(bool show) { _showHoldConfidence = show; if (IsVisible) RenderSeries(); }
    public void SetViewport(DateTime start, DateTime end)
    {
        if (_viewportStart == start && _viewportEnd == end)
            return;
        _viewportStart = start;
        _viewportEnd = end;
        if (IsVisible) RenderSeries();
    }
    public void SetCursorDate(DateTime? date) { _cursorDate = date; if (IsVisible) DrawCursor(); }
    public void SetCursorPinned(bool pinned) { if (_cursorPinned == pinned) return; _cursorPinned = pinned; if (IsVisible) DrawCursor(); }
    public void Refresh() => RenderSeries();
    public void SetPaneRatio(double ratio) { if (!double.IsFinite(ratio)) return; _paneRatio = Math.Clamp(ratio, 0.20, 0.85); if (IsVisible) RenderSeries(); }
    public double GetPaneRatio() => _paneRatio;
    public bool TryBeginPaneResize(Point point)
    {
        _paneResizeActive = Math.Abs(point.Y - _dividerCenterY) <= 8.0;
        return _paneResizeActive;
    }
    public void ResizePane(Point point)
    {
        if (!_paneResizeActive || _paneAvailableHeight <= 1.0) return;
        _paneRatio = Math.Clamp((point.Y - _top - _dividerOffset) / _paneAvailableHeight, 0.20, 0.85);
        RenderSeries();
    }
    public void EndPaneResize() => _paneResizeActive = false;

    public void SetMessage(string title, string message)
    {
        CloseHint();
        _rendered = [];
        _canvas.Children.Clear();
        AddText(title, 12, 9, 15, Color.FromRgb(32, 82, 49), FontWeights.SemiBold);
        AddText(message, 12, 38, 13, Color.FromRgb(90, 105, 96), FontWeights.Normal);
    }

    private void RenderSeries()
    {
        CloseHint();
        if (_priceSeries is null || _series is null || ActualWidth < 100 || ActualHeight < 180)
            return;

        var priceByDate = _priceSeries.Points.ToDictionary(point => point.Date);
        _rendered = _series.Points
            .Where(point => priceByDate.ContainsKey(point.Date))
            .Where(point => !_viewportStart.HasValue || point.Date >= _viewportStart.Value)
            .Where(point => !_viewportEnd.HasValue || point.Date <= _viewportEnd.Value)
            .Select(point => (Price: priceByDate[point.Date], Zweig: point))
            .ToList();
        if (_rendered.Count < 2)
            return;

        var holdByDate = _holdConfidence?.Points.ToDictionary(point => point.Date) ?? [];
        _renderedHoldConfidence = _rendered
            .Select(item => holdByDate.TryGetValue(item.Price.Date, out HoldConfidencePoint? hold) ? hold : null)
            .ToList();

        _canvas.Children.Clear();
        _cursorLine = null;
        _left = 58;
        _top = 42;
        const double right = 20;
        const double bottom = 10;
        double paneGap = _showHoldConfidence ? 35 : 11;
        _width = Math.Max(1, ActualWidth - _left - right);
        double availableHeight = Math.Max(1, ActualHeight - _top - bottom - paneGap);
        _paneAvailableHeight = availableHeight;
        double priceHeight = Math.Max(90, availableHeight * _paneRatio);
        double zbtHeight = Math.Max(90, availableHeight - priceHeight);
        double zbtTop = _top + priceHeight + paneGap;
        _dividerOffset = paneGap - 5.5;
        _dividerCenterY = zbtTop - 5.5;
        _fullPlotHeight = zbtTop + zbtHeight - _top;
        double slots = Math.Max(1, _rendered.Count - 1);
        _horizontalSlots = slots;
        double slotWidth = _width / slots;
        double X(int index) => _left + _width * index / slots;

        double priceMin = _rendered.Min(item => item.Price.Low);
        double priceMax = _rendered.Max(item => item.Price.High);
        double priceRange = Math.Max(0.01, priceMax - priceMin);
        priceMin -= priceRange * 0.04;
        priceMax += priceRange * 0.04;
        double PriceY(double value) => _top + priceHeight * (1.0 - (value - priceMin) / (priceMax - priceMin));
        double[] visibleZbt = _rendered
            .Select(item => item.Zweig.Zbt)
            .Where(double.IsFinite)
            .ToArray();
        double zbtMin = visibleZbt.Length == 0 ? 0.0 : visibleZbt.Min();
        double zbtMax = visibleZbt.Length == 0 ? 100.0 : visibleZbt.Max();
        double startLevel = _series.TriggerLevel - _series.MinimumMove;
        zbtMin = Math.Min(zbtMin, startLevel);
        zbtMax = Math.Max(zbtMax, _series.TriggerLevel);
        double zbtRange = Math.Max(0.01, zbtMax - zbtMin);
        zbtMin -= zbtRange * 0.05;
        zbtMax += zbtRange * 0.05;
        double ZbtY(double value) => zbtTop + zbtHeight * (1.0 - (value - zbtMin) / (zbtMax - zbtMin));

        string mode = _series.Mode == ZweigMode.Strong ? "Strong" : "Working";
        AddText($"Zweig Breadth Thrust — {mode} {_series.TriggerLevel}/{_series.TransitionDays}/{_series.MinimumMove}",
            10, 7, 15, Color.FromRgb(32, 82, 49), FontWeights.SemiBold);
        AddText("density 30: 0–50 bars   15: 51–65   5: 66–85",
            Math.Max(390, ActualWidth - 340), 10, 10, Color.FromRgb(35, 122, 65), FontWeights.Normal);

        Brush gridBrush = new SolidColorBrush(Color.FromRgb(225, 231, 226));
        Brush axisBrush = new SolidColorBrush(Color.FromRgb(82, 92, 85));
        for (int tick = 0; tick < 5; tick++)
        {
            double ratio = tick / 4.0;
            double value = priceMax - (priceMax - priceMin) * ratio;
            double y = _top + priceHeight * ratio;
            _canvas.Children.Add(new Line { X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y, Stroke = gridBrush, StrokeThickness = 0.75 });
            string label = value.ToString("N0", CultureInfo.InvariantCulture);
            AddText(label, 7, y - 7, 9, Color.FromRgb(82, 92, 85), FontWeights.Normal);
            AddText(label, _left + _width + 5, y - 7, 9, Color.FromRgb(82, 92, 85), FontWeights.Normal);
        }

        int bandStart = 0;
        while (bandStart < _rendered.Count)
        {
            int bandEnd = bandStart;
            int density = _rendered[bandStart].Zweig.Density;
            while (bandEnd + 1 < _rendered.Count && _rendered[bandEnd + 1].Zweig.Density == density)
                bandEnd++;

            if (density > 0)
            {
                var band = new Rectangle
                {
                    Width = Math.Max(1.0, X(bandEnd) - X(bandStart) + slotWidth + 0.8),
                    Height = priceHeight,
                    Fill = new SolidColorBrush(Color.FromArgb((byte)density, 0, 128, 0)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(band, X(bandStart) - slotWidth / 2);
                Canvas.SetTop(band, _top);
                _canvas.Children.Add(band);
            }

            bandStart = bandEnd + 1;
        }

        for (int index = 0; index < _rendered.Count; index++)
        {
            ZweigPoint point = _rendered[index].Zweig;
            if (point.ClassicSignal)
            {
                double x = X(index);
                _canvas.Children.Add(new Line
                {
                    X1 = x, X2 = x, Y1 = _top, Y2 = _top + priceHeight,
                    Stroke = Brushes.Red, StrokeThickness = 2.0, IsHitTestVisible = false
                });
                var hit = new Rectangle { Width = 12, Height = priceHeight, Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = Cursors.Help };
                Canvas.SetLeft(hit, x - 6); Canvas.SetTop(hit, _top);
                Panel.SetZIndex(hit, 900);
                hit.MouseEnter += (_, _) =>
                {
                    CloseHint();
                    _hintOwner = hit;
                    _hintText.Text = $"{point.Date:yyyy-MM-dd} · Классический сигнал Zweig\nEMA(10) доли растущих акций NYSE: {point.Zbt:F2}%. Пересечение 61,5 снизу вверх после значения ниже 40 за предыдущие 10 сессий.\nРежим {mode}: {(point.Signal ? "сигнал также подтверждён" : "нового сигнала в этот день нет")}.";
                    _hintTimer.Start();
                };
                hit.MouseLeave += (_, _) => CloseHint();
                _canvas.Children.Add(hit);
            }
        }

        if (_showCandles)
        {
            double bodyWidth = ChartDrawingMetrics.CandleBodyWidth(slotWidth);
            Brush risingBrush = new SolidColorBrush(Color.FromRgb(42, 145, 70));
            Brush fallingBrush = new SolidColorBrush(Color.FromRgb(185, 47, 47));
            for (int index = 0; index < _rendered.Count; index++)
            {
                PricePoint price = _rendered[index].Price;
                double x = X(index);
                bool rising = price.Close >= price.Open;
                Brush brush = rising ? risingBrush : fallingBrush;
                _canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = PriceY(price.High), Y2 = PriceY(price.Low), Stroke = brush, StrokeThickness = 0.8 });
                double openY = PriceY(price.Open);
                double closeY = PriceY(price.Close);
                var body = new Rectangle
                {
                    Width = bodyWidth, Height = Math.Max(1.0, Math.Abs(closeY - openY)),
                    Fill = rising ? Brushes.White : fallingBrush, Stroke = brush, StrokeThickness = 1.0
                };
                Canvas.SetLeft(body, x - bodyWidth / 2);
                Canvas.SetTop(body, Math.Min(openY, closeY));
                _canvas.Children.Add(body);
            }
        }
        else
        {
            var priceLine = new Polyline { Stroke = new SolidColorBrush(Color.FromRgb(38, 47, 42)), StrokeThickness = 1.5, IsHitTestVisible = false };
            for (int index = 0; index < _rendered.Count; index++)
                priceLine.Points.Add(new Point(X(index), PriceY(_rendered[index].Price.Close)));
            _canvas.Children.Add(priceLine);
        }

        if (_showHoldConfidence)
        {
            for (int index = 0; index < _renderedHoldConfidence.Count; index++)
            {
                HoldConfidencePoint? hold = _renderedHoldConfidence[index];
                var ribbon = new Rectangle
                {
                    Width = Math.Max(1.0, slotWidth + 0.8),
                    Height = 14,
                    Fill = new SolidColorBrush(hold is null
                        ? Color.FromRgb(190, 190, 190)
                        : FuzzyStateChart.ColorForHoldConfidence(hold.Value)),
                    Opacity = hold is null ? 0.45 : 0.96,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(ribbon, X(index) - slotWidth / 2);
                Canvas.SetTop(ribbon, _top + priceHeight + 5);
                _canvas.Children.Add(ribbon);
            }
            AddText(_scoreModelName, 5, _top + priceHeight + 3, 9,
                Color.FromRgb(90, 92, 85), FontWeights.SemiBold);
        }

        var divider = new Rectangle
        {
            Width = _width, Height = 5,
            Fill = new SolidColorBrush(Color.FromRgb(215, 207, 187)),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(divider, _left);
        Canvas.SetTop(divider, _dividerCenterY - 2.5);
        Panel.SetZIndex(divider, 900);
        _canvas.Children.Add(divider);

        var zbtBackground = new Rectangle
        {
            Width = _width, Height = zbtHeight, Fill = Brushes.White,
            Stroke = new SolidColorBrush(Color.FromRgb(205, 213, 207)), StrokeThickness = 0.8,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(zbtBackground, _left);
        Canvas.SetTop(zbtBackground, zbtTop);
        _canvas.Children.Add(zbtBackground);

        for (int tick = 0; tick <= 5; tick++)
        {
            double level = zbtMin + (zbtMax - zbtMin) * tick / 5.0;
            double y = ZbtY(level);
            _canvas.Children.Add(new Line
            {
                X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y,
                Stroke = gridBrush, StrokeThickness = 0.65
            });
            if (Math.Abs(level - _series.TriggerLevel) > 0.05)
            {
                string label = level.ToString("F1", CultureInfo.InvariantCulture);
                AddText(label, 7, y - 7, 9, Color.FromRgb(82, 92, 85), FontWeights.Normal);
                AddText(label, _left + _width + 5, y - 7, 9, Color.FromRgb(82, 92, 85), FontWeights.Normal);
            }
        }
        if (_series.TriggerLevel >= zbtMin && _series.TriggerLevel <= zbtMax)
        {
            double triggerY = ZbtY(_series.TriggerLevel);
            _canvas.Children.Add(new Line
            {
                X1 = _left, X2 = _left + _width, Y1 = triggerY, Y2 = triggerY,
                Stroke = Brushes.Red, StrokeThickness = 1.2
            });
        }
        double startY = ZbtY(startLevel);
        _canvas.Children.Add(new Line
        {
            X1 = _left, X2 = _left + _width, Y1 = startY, Y2 = startY,
            Stroke = Brushes.DarkGreen, StrokeThickness = 1.2,
            StrokeDashArray = new DoubleCollection { 5, 3 }, IsHitTestVisible = false
        });
        AddText($"Исходный уровень {startLevel:0} (рост на {_series.MinimumMove} пунктов до {_series.TriggerLevel})",
            _left + 5, startY - 15, 10, Colors.DarkGreen, FontWeights.Normal);
        AddText($"Breadth Trigger Level {_series.TriggerLevel}", _left + 5, zbtTop + 3, 10, Colors.Red, FontWeights.Normal);
        AddText("ZBT NYSE", _left + 155, zbtTop + 3, 10, Colors.Black, FontWeights.SemiBold);
        var zbtLine = new Polyline { Stroke = Brushes.Black, StrokeThickness = 1.65, IsHitTestVisible = false };
        for (int index = 0; index < _rendered.Count; index++)
        {
            if (double.IsFinite(_rendered[index].Zweig.Zbt))
                zbtLine.Points.Add(new Point(X(index), ZbtY(_rendered[index].Zweig.Zbt)));
        }
        _canvas.Children.Add(zbtLine);

        DrawCursor();
    }

    private void CloseHint()
    {
        _hintTimer.Stop();
        _hintPopup.IsOpen = false;
        _hintOwner = null;
    }

    private void ChartMouseMove(object sender, MouseEventArgs e)
    {
        if (_cursorPinned || _rendered.Count == 0 || _width <= 0)
            return;
        double x = Math.Clamp(e.GetPosition(_canvas).X, _left, _left + _width);
        int index = Math.Clamp((int)Math.Round((x - _left) / _width * _horizontalSlots),
            0, _rendered.Count - 1);
        _cursorDate = _rendered[index].Zweig.Date;
        DrawCursor();
        CursorDateChanged?.Invoke(_cursorDate.Value);
    }

    private void DrawCursor()
    {
        if (_cursorLine is not null)
            _canvas.Children.Remove(_cursorLine);
        if (!_cursorDate.HasValue || _rendered.Count == 0 || _width <= 0)
            return;
        int index = FindNearestIndex(_rendered, _cursorDate.Value);
        double x = _left + _width * index / _horizontalSlots;
        _cursorLine = new Line
        {
            X1 = x, X2 = x, Y1 = _top, Y2 = _top + _fullPlotHeight,
            Stroke = ChartCursorStyle.Stroke(_cursorPinned, new SolidColorBrush(Color.FromRgb(50, 63, 54))),
            StrokeThickness = ChartCursorStyle.Thickness(_cursorPinned, 1.1),
            Opacity = ChartCursorStyle.Opacity(_cursorPinned, 0.85), IsHitTestVisible = false
        };
        Panel.SetZIndex(_cursorLine, 1000);
        _canvas.Children.Add(_cursorLine);
    }

    private static int FindNearestIndex(
        IReadOnlyList<(PricePoint Price, ZweigPoint Zweig)> points,
        DateTime date)
    {
        int low = 0;
        int high = points.Count - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            DateTime candidate = points[middle].Zweig.Date;
            if (candidate == date) return middle;
            if (candidate < date) low = middle + 1; else high = middle - 1;
        }
        if (low <= 0) return 0;
        if (low >= points.Count) return points.Count - 1;
        return Math.Abs((points[low - 1].Zweig.Date - date).Ticks) <=
               Math.Abs((points[low].Zweig.Date - date).Ticks) ? low - 1 : low;
    }

    private void AddText(string text, double x, double y, double size, Color color, FontWeight weight)
    {
        var block = new TextBlock
        {
            Text = text, FontSize = size, Foreground = new SolidColorBrush(color),
            FontWeight = weight, IsHitTestVisible = false
        };
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y);
        _canvas.Children.Add(block);
    }
}
