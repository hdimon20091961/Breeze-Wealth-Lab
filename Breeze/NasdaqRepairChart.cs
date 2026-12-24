using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace BreezeVL;

internal enum NasdaqRepairViewMode
{
    Repair,
    VxnReversal,
    StockDrawdowns,
    Sp500Recovery
}

internal sealed partial class NasdaqRepairChart : Border
{
    private readonly Canvas _canvas = new();
    private PriceSeries? _spy;
    private PriceSeries? _qqq;
    private IReadOnlyDictionary<DateTime, EmaValues> _spyEma = new Dictionary<DateTime, EmaValues>();
    private IReadOnlyDictionary<DateTime, EmaValues> _qqqEma = new Dictionary<DateTime, EmaValues>();
    private NasdaqRepairSeries? _series;
    private VxnReversalSeries? _vxnSeries;
    private NasdaqRepairViewMode _mode;
    private bool _showSpy = true;
    private bool _showQqq;
    private bool _showEma;
    private bool _useFirst70 = true;
    private bool _showCandles;
    private DateTime? _viewportStart;
    private DateTime? _viewportEnd;
    private DateTime? _cursorDate;
    private bool _cursorPinned;
    private IReadOnlyList<NasdaqRepairPoint> _rendered = [];
    private IReadOnlyList<DateTime> _renderedDates = [];
    private IReadOnlyList<VxnReversalPoint> _renderedVxn = [];
    private double _left;
    private double _width;
    private double _top;
    private double _plotBottom;
    private double _paneContentHeight;
    private double _firstDividerY;
    private double _secondDividerY;
    private double _slots = 1.0;
    private Line? _cursorLine;
    private double _priceShare = 0.58;
    private double _issuesShare = 0.21;
    private int _activeDivider;
    private readonly DispatcherTimer _eventHintTimer;
    private readonly Popup _eventHintPopup;
    private readonly TextBlock _eventHintText;
    private FrameworkElement? _eventHintOwner;
    private NasdaqRepairPoint? _eventHintPoint;

    public event Action<DateTime>? CursorDateChanged;

    public NasdaqRepairChart()
    {
        Background = Brushes.White;
        BorderBrush = new SolidColorBrush(Color.FromRgb(190, 210, 198));
        BorderThickness = new Thickness(1);
        Margin = new Thickness(4);
        Child = _canvas;
        _eventHintText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(37, 48, 61))
        };
        _eventHintPopup = new Popup
        {
            Placement = PlacementMode.Relative,
            PlacementTarget = _canvas,
            AllowsTransparency = true,
            StaysOpen = true,
            PopupAnimation = PopupAnimation.None,
            IsHitTestVisible = false,
            Child = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(248, 249, 246)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(148, 153, 145)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(9, 7, 9, 7),
                Child = _eventHintText
            }
        };
        _eventHintTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(TradingEnsembleChart.HoverHintUnitMilliseconds)
        };
        _eventHintTimer.Tick += (_, _) => ShowEventHint();
        SizeChanged += (_, _) => RenderSeries();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) Dispatcher.BeginInvoke(new Action(RenderSeries));
            else CloseEventHint();
        };
        Unloaded += (_, _) => CloseEventHint();
        MouseMove += ChartMouseMove;
    }

    public void SetData(
        PriceSeries? spy,
        PriceSeries? qqq,
        NasdaqRepairSeries? series,
        VxnReversalSeries? vxnSeries = null)
    {
        _spy = spy;
        _qqq = qqq;
        _spyEma = BuildEmaSeries(spy);
        _qqqEma = BuildEmaSeries(qqq);
        _series = series;
        _vxnSeries = vxnSeries;
        if (IsVisible) RenderSeries();
    }

    public void SetMode(NasdaqRepairViewMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        CloseEventHint();
        if (IsVisible) RenderSeries();
    }

    public void SetPriceVisibility(bool showSpy, bool showQqq)
    {
        _showSpy = showSpy;
        _showQqq = showQqq;
        if (IsVisible) RenderSeries();
    }

    public void SetRepairSeries(NasdaqRepairSeries? series)
    {
        _series = series;
        if (IsVisible) RenderSeries();
    }

    public void SetShowCandles(bool show) { _showCandles = show; if (IsVisible) RenderSeries(); }
    public void SetShowEma(bool show) { _showEma = show; if (IsVisible) RenderSeries(); }
    public void SetUseFirst70(bool use) { _useFirst70 = use; if (IsVisible) RenderSeries(); }
    public void SetViewport(DateTime start, DateTime end) { _viewportStart = start; _viewportEnd = end; if (IsVisible) RenderSeries(); }
    public void SetCursorDate(DateTime? date) { _cursorDate = date; if (IsVisible) DrawCursor(); }
    public void SetCursorPinned(bool pinned) { _cursorPinned = pinned; if (IsVisible) DrawCursor(); }
    public void Refresh() => RenderSeries();
    public void SetPaneShares(double price, double issues)
    {
        if (!double.IsFinite(price) || !double.IsFinite(issues)) return;
        _priceShare = Math.Clamp(price, 0.30, 0.78);
        _issuesShare = Math.Clamp(issues, 0.10, 0.45);
        if (_priceShare + _issuesShare > 0.90) _issuesShare = 0.90 - _priceShare;
        if (IsVisible) RenderSeries();
    }
    public (double Price, double Issues) GetPaneShares() => (_priceShare, _issuesShare);

    public bool TryBeginPaneResize(Point point)
    {
        if (_paneContentHeight <= 0) return false;
        if (_mode != NasdaqRepairViewMode.Repair && _mode != NasdaqRepairViewMode.Sp500Recovery)
        {
            _activeDivider = Math.Abs(point.Y - _firstDividerY) <= 8 ? 1 : 0;
            return _activeDivider != 0;
        }
        _activeDivider = Math.Abs(point.Y - _firstDividerY) <= 8 ? 1 :
            Math.Abs(point.Y - _secondDividerY) <= 8 ? 2 : 0;
        return _activeDivider != 0;
    }

    public void ResizePane(Point point)
    {
        if (_activeDivider == 0 || _paneContentHeight <= 0) return;
        double ratio = Math.Clamp((point.Y - _top - (_activeDivider == 2 ? 15.0 : 5.0)) /
                                  _paneContentHeight, 0.10, 0.90);
        if (_mode != NasdaqRepairViewMode.Repair && _mode != NasdaqRepairViewMode.Sp500Recovery)
        {
            _priceShare = Math.Clamp(ratio, 0.30, 0.85);
            RenderSeries();
            return;
        }
        if (_activeDivider == 1)
            _priceShare = Math.Clamp(ratio, 0.30, Math.Min(0.78, 0.88 - _issuesShare));
        else
            _issuesShare = Math.Clamp(ratio - _priceShare, 0.10, 0.90 - _priceShare);
        RenderSeries();
    }
    public void EndPaneResize() => _activeDivider = 0;

    public void SetMessage(string title, string message)
    {
        _rendered = [];
        _renderedDates = [];
        _cursorLine = null;
        _paneContentHeight = 0;
        _canvas.Children.Clear();
        AddText(title, 12, 9, 15, Color.FromRgb(32, 82, 49), FontWeights.SemiBold);
        AddText(message, 12, 38, 13, Color.FromRgb(90, 105, 96), FontWeights.Normal);
    }

    private void RenderSeries()
    {
        CloseEventHint();
        if (_mode == NasdaqRepairViewMode.Sp500Recovery) { RenderSp500Recovery(); return; }
        if (_mode == NasdaqRepairViewMode.StockDrawdowns)
        {
            RenderStockDrawdowns();
            return;
        }
        if (_series is null || ActualWidth < 120 || ActualHeight < 260) return;
        _rendered = _series.Points
            .Where(point => !_viewportStart.HasValue || point.Date >= _viewportStart.Value)
            .Where(point => !_viewportEnd.HasValue || point.Date <= _viewportEnd.Value)
            .ToList();
        _renderedDates = _rendered.Select(point => point.Date).ToArray();
        if (_rendered.Count < 2) return;

        if (_mode == NasdaqRepairViewMode.VxnReversal)
        {
            RenderVxnSeries();
            return;
        }

        _canvas.Children.Clear();
        _cursorLine = null;
        _left = 62;
        _top = 38;
        const double right = 62;
        const double bottom = 25;
        const double gap = 10;
        _width = Math.Max(1, ActualWidth - _left - right);
        _plotBottom = ActualHeight - bottom;
        double totalHeight = Math.Max(180, _plotBottom - _top - 2 * gap);
        _paneContentHeight = totalHeight;
        double priceHeight = totalHeight * _priceShare;
        double issuesHeight = totalHeight * _issuesShare;
        double volumeHeight = Math.Max(50, totalHeight - priceHeight - issuesHeight);
        double issuesTop = _top + priceHeight + gap;
        double volumeTop = issuesTop + issuesHeight + gap;
        _firstDividerY = _top + priceHeight + gap / 2.0;
        _secondDividerY = issuesTop + issuesHeight + gap / 2.0;
        _plotBottom = volumeTop + volumeHeight;
        _slots = Math.Max(1, _rendered.Count - 1);
        double slotWidth = _width / _slots;
        double X(int index) => _left + _width * index / _slots;

        AddText("Nasdaq Breadth Repair", 10, 7, 15, Color.FromRgb(32, 82, 49), FontWeights.SemiBold);
        AddText("Issues <25% / Volume <30% → 70% first signal, 75% confirmed · density 16/32/48/64/96",
            210, 9, 10, Color.FromRgb(85, 91, 86), FontWeights.Normal);
        if (_showEma)
            DrawEmaLegend();

        DrawPaneBackground(_top, priceHeight);
        DrawPaneBackground(issuesTop, issuesHeight);
        DrawPaneBackground(volumeTop, volumeHeight);
        DrawPriceGrid(_top, priceHeight);
        DrawActiveZones(X, slotWidth, priceHeight);
        DrawEventLines(X, priceHeight);

        var spyByDate = _spy?.Points.ToDictionary(point => point.Date) ?? [];
        var qqqByDate = _qqq?.Points.ToDictionary(point => point.Date) ?? [];
        DrawPriceSeries("SPY", _showSpy, spyByDate, _spyEma, X, _top, priceHeight,
            Color.FromRgb(38, 47, 42), true, _showQqq, SpyEmaColors);
        DrawPriceSeries("QQQ", _showQqq, qqqByDate, _qqqEma, X, _top, priceHeight,
            Color.FromRgb(30, 91, 180), false, _showSpy, QqqEmaColors);

        DrawRatioPane("Nasdaq Up Issues, %", p => p.UpIssues, issuesTop, issuesHeight,
            Colors.Blue, _series.IssuesLow, _series.PreliminaryLevel, _series.ConfirmedLevel, X);
        DrawRatioPane("Nasdaq Up Volume, %", p => p.UpVolume, volumeTop, volumeHeight,
            Color.FromRgb(143, 0, 170), _series.VolumeLow, _series.PreliminaryLevel, _series.ConfirmedLevel, X);
        DrawPaneDivider(_firstDividerY);
        DrawPaneDivider(_secondDividerY);
        DrawDateLabels(X);
        DrawCursor();
    }

    private void RenderVxnSeries()
    {
        if (_vxnSeries is null)
        {
            SetMessage("VXN Reversal", "VXN history is not available");
            return;
        }

        var vxnByDate = _vxnSeries.Points.ToDictionary(point => point.Date.Date);
        _renderedVxn = _rendered
            .Select(point => vxnByDate.TryGetValue(point.Date.Date, out VxnReversalPoint? vxn)
                ? vxn
                : new VxnReversalPoint(point.Date.Date, false, double.NaN, false, false, -1, 0.0))
            .ToArray();

        _canvas.Children.Clear();
        _cursorLine = null;
        _left = 62;
        _top = 38;
        const double right = 62;
        const double bottom = 25;
        const double gap = 10;
        _width = Math.Max(1, ActualWidth - _left - right);
        _plotBottom = ActualHeight - bottom;
        double totalHeight = Math.Max(180, _plotBottom - _top - gap);
        _paneContentHeight = totalHeight;
        double priceHeight = totalHeight * Math.Clamp(_priceShare, 0.30, 0.85);
        double vxnHeight = Math.Max(60, totalHeight - priceHeight);
        double vxnTop = _top + priceHeight + gap;
        _firstDividerY = _top + priceHeight + gap / 2.0;
        _secondDividerY = double.NaN;
        _plotBottom = vxnTop + vxnHeight;
        _slots = Math.Max(1, _rendered.Count - 1);
        double slotWidth = _width / _slots;
        double X(int index) => _left + _width * index / _slots;

        AddText("VXN Reversal", 10, 7, 15, Color.FromRgb(32, 82, 49), FontWeights.SemiBold);
        AddText("VXN rank(8) · 98→25 ≤3 days · QQQ DD", 125, 9, 10,
            Color.FromRgb(85, 91, 86), FontWeights.Normal);
        DrawVxnLegendChip("<1%  +10→+8", 350, 104, 1.0, 0.8);
        DrawVxnLegendChip("1–<5%  +5→+4", 460, 116, 0.5, 0.4);
        DrawVxnLegendChip("≥5%  +10→+8", 582, 104, 1.0, 0.8);
        if (_showEma)
            DrawEmaLegend();

        DrawPaneBackground(_top, priceHeight);
        DrawPaneBackground(vxnTop, vxnHeight);
        DrawPriceGrid(_top, priceHeight);
        DrawVxnActiveZones(X, slotWidth, priceHeight);

        var spyByDate = _spy?.Points.ToDictionary(point => point.Date) ?? [];
        var qqqByDate = _qqq?.Points.ToDictionary(point => point.Date) ?? [];
        DrawPriceSeries("SPY", _showSpy, spyByDate, _spyEma, X, _top, priceHeight,
            Color.FromRgb(38, 47, 42), true, _showQqq, SpyEmaColors);
        DrawPriceSeries("QQQ", _showQqq, qqqByDate, _qqqEma, X, _top, priceHeight,
            Color.FromRgb(30, 91, 180), false, _showSpy, QqqEmaColors);

        DrawVxnPane(vxnTop, vxnHeight, X);
        DrawPaneDivider(_firstDividerY);
        DrawDateLabels(X);
        DrawCursor();
    }

    private void DrawVxnActiveZones(Func<int, double> x, double slotWidth, double height)
    {
        for (int start = 0; start < _renderedVxn.Count;)
        {
            double density = _renderedVxn[start].ScoreValue;
            int end = start;
            while (end + 1 < _renderedVxn.Count &&
                   Math.Abs(_renderedVxn[end + 1].ScoreValue - density) < 0.000001)
                end++;
            if (density > 0.0)
            {
                var band = new Rectangle
                {
                    Width = Math.Max(1, x(end) - x(start) + slotWidth),
                    Height = height,
                    // Одна зелёная палитра, четыре плотности:
                    // 10 баллов — насыщенная сильная зона, 8 — её поздняя фаза,
                    // 5 — ослабленная средняя зона, 4 — её поздняя фаза.
                    Fill = new SolidColorBrush(Color.FromArgb(VxnDensityAlpha(density), 0, 145, 45)),
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(band, x(start) - slotWidth / 2.0);
                Canvas.SetTop(band, _top);
                _canvas.Children.Add(band);
            }
            start = end + 1;
        }
    }

    private void DrawVxnPane(double top, double height, Func<int, double> x)
    {
        double Y(double value) => top + height * (1.0 - value / 100.0);
        foreach (double level in new[] { 0.0, 25.0, 50.0, 75.0, 100.0 })
        {
            double y = Y(level);
            _canvas.Children.Add(new Line
            {
                X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(Color.FromRgb(227, 231, 228)),
                StrokeThickness = 0.7,
                IsHitTestVisible = false
            });
            AddText(level.ToString("F0"), 30, y - 7, 9, Color.FromRgb(82, 92, 85), FontWeights.Normal);
            AddText(level.ToString("F0"), _left + _width + 5, y - 7, 9, Color.FromRgb(82, 92, 85), FontWeights.Normal);
        }

        DrawThreshold(VxnReversalCalculator.ArmAtOrAbove, Colors.Red, [2.0, 2.0]);
        DrawThreshold(VxnReversalCalculator.BuyBelow, Color.FromRgb(0, 135, 35), [5.0, 3.0]);

        Polyline? line = null;
        for (int index = 0; index < _renderedVxn.Count; index++)
        {
            VxnReversalPoint point = _renderedVxn[index];
            if (!point.IsKnown || !double.IsFinite(point.RangeRank))
            {
                line = null;
                continue;
            }
            if (line is null)
            {
                line = new Polyline
                {
                    Stroke = Brushes.Blue,
                    StrokeThickness = 1.7,
                    IsHitTestVisible = false
                };
                _canvas.Children.Add(line);
            }
            line.Points.Add(new Point(x(index), Y(point.RangeRank)));
        }
        AddText("VXN Range Rank(8)", _left + 5, top + 3, 10, Colors.Blue, FontWeights.SemiBold);

        void DrawThreshold(double value, Color color, DoubleCollection dash)
        {
            double y = Y(value);
            _canvas.Children.Add(new Line
            {
                X1 = _left,
                X2 = _left + _width,
                Y1 = y,
                Y2 = y,
                Stroke = new SolidColorBrush(color),
                StrokeThickness = 1.2,
                StrokeDashArray = dash,
                IsHitTestVisible = false
            });
            AddText(value.ToString("F0"), _left + _width + 28, y - 7, 9, color, FontWeights.SemiBold);
        }
    }

    private void DrawVxnLegendChip(
        string text,
        double left,
        double width,
        double mainDensity,
        double fadeDensity)
    {
        const double top = 5.0;
        const double height = 17.0;
        double split = Math.Round(width * VxnReversalCalculator.FullWeightSessions /
                                  (double)VxnReversalCalculator.ActiveSessions);
        var main = new Rectangle
        {
            Width = split,
            Height = height,
            Fill = new SolidColorBrush(Color.FromArgb(VxnDensityAlpha(mainDensity), 0, 145, 45)),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(main, left);
        Canvas.SetTop(main, top);
        _canvas.Children.Add(main);

        var fade = new Rectangle
        {
            Width = width - split,
            Height = height,
            Fill = new SolidColorBrush(Color.FromArgb(VxnDensityAlpha(fadeDensity), 0, 145, 45)),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(fade, left + split);
        Canvas.SetTop(fade, top);
        _canvas.Children.Add(fade);

        var border = new Rectangle
        {
            Width = width,
            Height = height,
            Stroke = new SolidColorBrush(Color.FromRgb(122, 161, 133)),
            StrokeThickness = 0.7,
            Fill = Brushes.Transparent,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(border, left);
        Canvas.SetTop(border, top);
        _canvas.Children.Add(border);
        AddText(text, left + 5, top + 1, 10, Color.FromRgb(38, 76, 49), FontWeights.SemiBold);
    }

    private static byte VxnDensityAlpha(double density) => density switch
    {
        >= 0.999 => 80,
        >= 0.799 => 56,
        >= 0.499 => 32,
        _ => 16
    };

    private void DrawActiveZones(Func<int, double> x, double slotWidth, double height)
    {
        for (int start = 0; start < _rendered.Count;)
        {
            NasdaqRepairStage stage = _rendered[start].ActiveStage;
            byte alpha = ActiveZoneAlpha(_rendered[start]);
            int end = start;
            while (end + 1 < _rendered.Count &&
                   _rendered[end + 1].ActiveStage == stage &&
                   ActiveZoneAlpha(_rendered[end + 1]) == alpha)
                end++;
            if (stage != NasdaqRepairStage.None)
            {
                var band = new Rectangle
                {
                    Width = Math.Max(1, x(end) - x(start) + slotWidth), Height = height,
                    Fill = new SolidColorBrush(Color.FromArgb(alpha, 0, 145, 45)), IsHitTestVisible = false
                };
                Canvas.SetLeft(band, x(start) - slotWidth / 2);
                Canvas.SetTop(band, _top);
                _canvas.Children.Add(band);
            }
            start = end + 1;
        }
    }

    private static byte ActiveZoneAlpha(NasdaqRepairPoint point)
    {
        if (point.ActiveStage == NasdaqRepairStage.None || point.BarsSinceSignal < 0)
            return 0;
        byte confirmedAlpha = point.BarsSinceSignal switch
        {
            < 16 => 72,
            < 32 => 60,
            < 48 => 48,
            < 64 => 36,
            _ => 24
        };
        return point.ActiveStage == NasdaqRepairStage.Confirmed
            ? confirmedAlpha
            : (byte)Math.Max(16, confirmedAlpha - 18);
    }

    private void DrawEventLines(Func<int, double> x, double height)
    {
        for (int index = 0; index < _rendered.Count; index++)
        {
            if (!_rendered[index].ConfirmedSignal &&
                !(_useFirst70 && _rendered[index].PreliminarySignal))
                continue;
            NasdaqRepairPoint point = _rendered[index];
            double eventX = x(index);
            _canvas.Children.Add(new Line
            {
                X1 = eventX, X2 = eventX, Y1 = _top, Y2 = _top + height,
                Stroke = point.ConfirmedSignal ? Brushes.DarkRed : Brushes.Red,
                StrokeThickness = point.ConfirmedSignal ? 2.6 : 1.5,
                IsHitTestVisible = false
            });
            var hitArea = new Rectangle
            {
                Width = 12,
                Height = height,
                Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),
                Cursor = Cursors.Help,
                Tag = point
            };
            Canvas.SetLeft(hitArea, eventX - hitArea.Width / 2.0);
            Canvas.SetTop(hitArea, _top);
            Panel.SetZIndex(hitArea, 900);
            hitArea.MouseEnter += EventLineMouseEnter;
            hitArea.MouseLeave += EventLineMouseLeave;
            _canvas.Children.Add(hitArea);
        }
    }

    private void EventLineMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.Tag is not NasdaqRepairPoint point)
            return;
        CloseEventHint();
        _eventHintOwner = owner;
        _eventHintPoint = point;
        _eventHintTimer.Start();
    }

    private void EventLineMouseLeave(object sender, MouseEventArgs e) => CloseEventHint();

    private void ShowEventHint()
    {
        _eventHintTimer.Stop();
        if (_eventHintOwner is not null && _bounceHint is not null && _eventHintOwner.IsMouseOver)
        {
            _eventHintText.Text = _bounceHint;
            _eventHintPopup.HorizontalOffset = Math.Clamp(Canvas.GetLeft(_eventHintOwner) + 16, 4, Math.Max(4, ActualWidth - 385));
            _eventHintPopup.VerticalOffset = Math.Clamp(Canvas.GetTop(_eventHintOwner) + 8, 4, Math.Max(4, ActualHeight - 110));
            _eventHintPopup.IsOpen = true;
            return;
        }
        if (_eventHintOwner is null || _eventHintPoint is null || !_eventHintOwner.IsMouseOver)
            return;

        NasdaqRepairPoint point = _eventHintPoint;
        bool confirmed = point.ConfirmedSignal;
        string setup = confirmed ? "Confirmed" : "First";
        string explanation = confirmed
            ? "Confirmed 75 подтверждает восстановление и начинает или перезапускает 96-сессионный отсчёт."
            : "First 70 начинает или перезапускает 96-сессионный отсчёт.";
        _eventHintText.Text =
            $"Рыночный Setup №{point.SetupNumber} · «{setup}» · {point.Date:yyyy-MM-dd}\n{explanation}";

        double ownerLeft = Canvas.GetLeft(_eventHintOwner);
        double desiredLeft = double.IsFinite(ownerLeft) ? ownerLeft + 16 : 12;
        _eventHintPopup.HorizontalOffset = Math.Clamp(desiredLeft, 4, Math.Max(4, ActualWidth - 385));
        _eventHintPopup.VerticalOffset = Math.Clamp(_top + 8, 4, Math.Max(4, ActualHeight - 90));
        _eventHintPopup.IsOpen = true;
    }

    private void CloseEventHint()
    {
        _eventHintTimer?.Stop();
        if (_eventHintPopup is not null)
            _eventHintPopup.IsOpen = false;
        _eventHintOwner = null;
        _eventHintPoint = null;
        _bounceHint = null;
    }

    private void DrawPriceSeries(
        string label, bool enabled, IReadOnlyDictionary<DateTime, PricePoint> byDate,
        IReadOnlyDictionary<DateTime, EmaValues> emaByDate,
        Func<int, double> x, double top, double height, Color color, bool rightScale, bool forceLine,
        IReadOnlyList<Color> emaColors)
    {
        if (!enabled) return;
        var values = new List<(int Index, PricePoint Price)>();
        for (int index = 0; index < _renderedDates.Count; index++)
        {
            if (byDate.TryGetValue(_renderedDates[index], out PricePoint? price))
                values.Add((index, price));
        }
        if (values.Count < 2) return;
        double min = values.Min(item => item.Price.Low);
        double max = values.Max(item => item.Price.High);
        if (_showEma)
        {
            foreach (var item in values)
            {
                if (!emaByDate.TryGetValue(item.Price.Date, out EmaValues? ema))
                    continue;
                min = Math.Min(min, ema.Minimum);
                max = Math.Max(max, ema.Maximum);
            }
        }
        double padding = Math.Max(0.01, max - min) * 0.04;
        min -= padding; max += padding;
        double Y(double value) => top + height * (1.0 - (value - min) / Math.Max(0.01, max - min));
        for (int tick = 0; tick < 5; tick++)
        {
            double value = max - (max - min) * tick / 4.0;
            AddText(value.ToString("F0", CultureInfo.InvariantCulture),
                rightScale ? _left + _width + 5 : 6, top + height * tick / 4.0 - 7,
                9, color, FontWeights.Normal);
        }
        AddText(label, rightScale ? _left + _width - 34 : _left + 5, top + 4, 10, color, FontWeights.SemiBold);
        if (_showCandles && !forceLine)
        {
            double bodyWidth = ChartDrawingMetrics.CandleBodyWidth(_width / _slots);
            Brush rising = new SolidColorBrush(Color.FromRgb(42, 145, 70));
            Brush falling = new SolidColorBrush(Color.FromRgb(185, 47, 47));
            foreach (var item in values)
            {
                double px = x(item.Index);
                bool up = item.Price.Close >= item.Price.Open;
                Brush brush = up ? rising : falling;
                _canvas.Children.Add(new Line { X1 = px, X2 = px, Y1 = Y(item.Price.High), Y2 = Y(item.Price.Low), Stroke = brush, StrokeThickness = 0.8 });
                double openY = Y(item.Price.Open); double closeY = Y(item.Price.Close);
                var body = new Rectangle { Width = bodyWidth, Height = Math.Max(1, Math.Abs(closeY - openY)), Fill = up ? Brushes.White : falling, Stroke = brush, StrokeThickness = 1 };
                Canvas.SetLeft(body, px - bodyWidth / 2); Canvas.SetTop(body, Math.Min(openY, closeY)); _canvas.Children.Add(body);
            }
        }
        else
        {
            var line = new Polyline { Stroke = new SolidColorBrush(color), StrokeThickness = 1.6, IsHitTestVisible = false };
            foreach (var item in values) line.Points.Add(new Point(x(item.Index), Y(item.Price.Close)));
            _canvas.Children.Add(line);
        }
        if (_showEma)
        {
            DrawEmaLine(0, ema => ema.Ema20, 1.25);
            DrawEmaLine(1, ema => ema.Ema50, 1.25);
            DrawEmaLine(2, ema => ema.Ema100, 1.35);
            DrawEmaLine(3, ema => ema.Ema200, 1.55);
        }

        void DrawEmaLine(int colorIndex, Func<EmaValues, double> selector, double thickness)
        {
            var line = new Polyline
            {
                Stroke = new SolidColorBrush(emaColors[colorIndex]),
                StrokeThickness = thickness,
                Opacity = 0.92,
                IsHitTestVisible = false
            };
            foreach (var item in values)
            {
                if (emaByDate.TryGetValue(item.Price.Date, out EmaValues? ema))
                    line.Points.Add(new Point(x(item.Index), Y(selector(ema))));
            }
            _canvas.Children.Add(line);
        }
    }

    private void DrawRatioPane(
        string label, Func<NasdaqRepairPoint, double> selector, double top, double height,
        Color color, double low, double preliminary, double confirmed, Func<int, double> x)
    {
        double Y(double value) => top + height * (1.0 - value / 100.0);
        foreach (double level in new[] { 0.0, 25.0, 50.0, 75.0, 100.0 })
        {
            double y = Y(level);
            _canvas.Children.Add(new Line { X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(Color.FromRgb(227, 231, 228)), StrokeThickness = 0.7 });
            AddText(level.ToString("F0"), _left + _width + 5, y - 7, 9, Color.FromRgb(82, 92, 85), FontWeights.Normal);
        }
        DrawThreshold(low, Colors.Red, 1.0, true);
        DrawThreshold(preliminary, Color.FromRgb(70, 150, 70), 1.0, true);
        DrawThreshold(confirmed, Color.FromRgb(0, 110, 45), 1.4, false);
        var line = new Polyline { Stroke = new SolidColorBrush(color), StrokeThickness = 1.55, IsHitTestVisible = false };
        for (int index = 0; index < _rendered.Count; index++)
        {
            double value = selector(_rendered[index]);
            if (double.IsFinite(value)) line.Points.Add(new Point(x(index), Y(value)));
        }
        _canvas.Children.Add(line);
        AddText(label, _left + 5, top + 3, 10, color, FontWeights.SemiBold);

        void DrawThreshold(double value, Color thresholdColor, double thickness, bool dashed)
        {
            var threshold = new Line { X1 = _left, X2 = _left + _width, Y1 = Y(value), Y2 = Y(value), Stroke = new SolidColorBrush(thresholdColor), StrokeThickness = thickness };
            if (dashed) threshold.StrokeDashArray = new DoubleCollection { 4, 3 };
            _canvas.Children.Add(threshold);
        }
    }

    private void DrawPaneBackground(double top, double height)
    {
        var rectangle = new Rectangle { Width = _width, Height = height, Fill = Brushes.White, Stroke = new SolidColorBrush(Color.FromRgb(205, 213, 207)), StrokeThickness = 0.8, IsHitTestVisible = false };
        Canvas.SetLeft(rectangle, _left); Canvas.SetTop(rectangle, top); _canvas.Children.Add(rectangle);
    }

    private void DrawPriceGrid(double top, double height)
    {
        for (int part = 1; part <= 3; part++)
        {
            double y = top + height * part / 4.0;
            _canvas.Children.Add(new Line
            {
                X1 = _left, X2 = _left + _width, Y1 = y, Y2 = y,
                Stroke = new SolidColorBrush(Color.FromRgb(224, 226, 220)),
                StrokeThickness = 0.8,
                IsHitTestVisible = false
            });
        }
    }

    private void DrawEmaLegend()
    {
        double x = 10;
        if (_showSpy || _mode == NasdaqRepairViewMode.StockDrawdowns)
            x = DrawFamily("SPY", SpyEmaColors, x);
        if (_showQqq && _mode != NasdaqRepairViewMode.StockDrawdowns)
            DrawFamily("QQQ", QqqEmaColors, x);

        double DrawFamily(string symbol, IReadOnlyList<Color> colors, double left)
        {
            AddText($"{symbol} EMA", left, 24, 9, Color.FromRgb(65, 72, 68), FontWeights.SemiBold);
            left += 48;
            string[] periods = ["20", "50", "100", "200"];
            for (int index = 0; index < periods.Length; index++)
            {
                AddText(periods[index], left, 24, 9, colors[index], FontWeights.SemiBold);
                left += periods[index].Length == 2 ? 19 : 25;
            }
            return left + 15;
        }
    }

    private void DrawPaneDivider(double centerY)
    {
        var divider = new Rectangle
        {
            Width = _width,
            Height = 5,
            Fill = new SolidColorBrush(Color.FromRgb(215, 207, 187)),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(divider, _left);
        Canvas.SetTop(divider, centerY - 2.5);
        Panel.SetZIndex(divider, 900);
        _canvas.Children.Add(divider);
    }

    private static IReadOnlyDictionary<DateTime, EmaValues> BuildEmaSeries(PriceSeries? series)
    {
        if (series is null || series.Points.Count == 0)
            return new Dictionary<DateTime, EmaValues>();

        var result = new Dictionary<DateTime, EmaValues>(series.Points.Count);
        double ema20 = double.NaN;
        double ema50 = double.NaN;
        double ema100 = double.NaN;
        double ema200 = double.NaN;
        foreach (PricePoint point in series.Points.OrderBy(point => point.Date))
        {
            ema20 = NextEma(ema20, point.Close, 20);
            ema50 = NextEma(ema50, point.Close, 50);
            ema100 = NextEma(ema100, point.Close, 100);
            ema200 = NextEma(ema200, point.Close, 200);
            result[point.Date] = new EmaValues(ema20, ema50, ema100, ema200);
        }
        return result;
    }

    private static double NextEma(double previous, double value, int period)
    {
        if (!double.IsFinite(value))
            return previous;
        if (!double.IsFinite(previous))
            return value;
        double alpha = 2.0 / (period + 1.0);
        return previous + alpha * (value - previous);
    }

    private static readonly Color[] SpyEmaColors =
    [
        Color.FromRgb(210, 48, 48),
        Color.FromRgb(225, 126, 34),
        Color.FromRgb(0, 152, 170),
        Color.FromRgb(25, 91, 180)
    ];

    private static readonly Color[] QqqEmaColors =
    [
        Color.FromRgb(124, 58, 237),
        Color.FromRgb(190, 24, 93),
        Color.FromRgb(156, 118, 0),
        Color.FromRgb(85, 52, 20)
    ];

    private sealed record EmaValues(double Ema20, double Ema50, double Ema100, double Ema200)
    {
        public double Minimum => Math.Min(Math.Min(Ema20, Ema50), Math.Min(Ema100, Ema200));
        public double Maximum => Math.Max(Math.Max(Ema20, Ema50), Math.Max(Ema100, Ema200));
    }

    private void DrawDateLabels(Func<int, double> x)
    {
        int step = Math.Max(1, _renderedDates.Count / 6);
        for (int index = 0; index < _renderedDates.Count; index += step)
            AddText(_renderedDates[index].ToString("yyyy-MM-dd"), x(index) - 27, _plotBottom + 4, 9, Color.FromRgb(82, 92, 85), FontWeights.Normal);
    }

    private void ChartMouseMove(object sender, MouseEventArgs e)
    {
        if (_cursorPinned || _renderedDates.Count == 0 || _width <= 0) return;
        double px = Math.Clamp(e.GetPosition(_canvas).X, _left, _left + _width);
        int index = Math.Clamp((int)Math.Round((px - _left) / _width * _slots), 0, _renderedDates.Count - 1);
        _cursorDate = _renderedDates[index];
        DrawCursor();
        CursorDateChanged?.Invoke(_cursorDate.Value);
    }

    private void DrawCursor()
    {
        if (_cursorLine is not null) _canvas.Children.Remove(_cursorLine);
        if (!_cursorDate.HasValue || _renderedDates.Count == 0 || _width <= 0) return;
        int index = FindNearestIndex(_renderedDates, _cursorDate.Value);
        double px = _left + _width * index / _slots;
        _cursorLine = new Line
        {
            X1 = px, X2 = px, Y1 = _top, Y2 = _plotBottom,
            Stroke = ChartCursorStyle.Stroke(_cursorPinned, new SolidColorBrush(Color.FromRgb(50, 63, 54))),
            StrokeThickness = ChartCursorStyle.Thickness(_cursorPinned, 1.1),
            Opacity = ChartCursorStyle.Opacity(_cursorPinned, 0.85), IsHitTestVisible = false
        };
        Panel.SetZIndex(_cursorLine, 1000); _canvas.Children.Add(_cursorLine);
    }

    private static int FindNearestIndex(IReadOnlyList<DateTime> points, DateTime date)
    {
        int low = 0, high = points.Count - 1;
        while (low <= high)
        {
            int middle = low + (high - low) / 2;
            if (points[middle] == date) return middle;
            if (points[middle] < date) low = middle + 1; else high = middle - 1;
        }
        if (low <= 0) return 0;
        if (low >= points.Count) return points.Count - 1;
        return Math.Abs((points[low - 1] - date).Ticks) <= Math.Abs((points[low] - date).Ticks) ? low - 1 : low;
    }

    private void AddText(string text, double x, double y, double size, Color color, FontWeight weight)
    {
        var block = new TextBlock { Text = text, FontSize = size, Foreground = new SolidColorBrush(color), FontWeight = weight, IsHitTestVisible = false };
        Canvas.SetLeft(block, x); Canvas.SetTop(block, y); _canvas.Children.Add(block);
    }
}
