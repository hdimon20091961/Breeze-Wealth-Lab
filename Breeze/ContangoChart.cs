using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace BreezeVL;

internal sealed class ContangoChart : Border
{
    private const int MaximumDisplayedDays = 180;
    private const double HoverHitWidth = 12.0;
    private static readonly Brush TextBrush = new SolidColorBrush(Color.FromRgb(37, 48, 61));
    private static readonly Brush MutedBrush = new SolidColorBrush(Color.FromRgb(95, 97, 100));
    private static readonly Brush BlueBrush = new SolidColorBrush(Color.FromRgb(35, 164, 235));
    private static readonly Brush GridBrush = new SolidColorBrush(Color.FromRgb(220, 224, 226));
    private static readonly Brush YellowBrush = new SolidColorBrush(Color.FromArgb(82, 255, 244, 105));
    private readonly Canvas _canvas = new();
    private readonly DispatcherTimer _hoverTimer;
    private readonly Popup _hoverPopup;
    private readonly Border _hoverPopupCard;
    private readonly TextBlock _hoverPopupText;
    private IReadOnlyList<VixTermPoint> _hoverPoints = Array.Empty<VixTermPoint>();
    private IReadOnlyList<Point> _hoverCoordinates = Array.Empty<Point>();
    private Ellipse? _hoverHalo;
    private int _hoverIndex = -1;
    private VixTermSnapshot? _snapshot;
    private string _message = "Open the Contango tab to load VIX futures data";

    public ContangoChart()
    {
        _hoverPopupText = new TextBlock
        {
            FontSize = 12,
            Foreground = TextBrush,
            LineHeight = 18,
            TextWrapping = TextWrapping.Wrap
        };
        _hoverPopupCard = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(248, 255, 253, 245)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(183, 175, 154)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(9, 6, 9, 6),
            MaxWidth = 340,
            Child = _hoverPopupText,
            IsHitTestVisible = false
        };
        _hoverPopup = new Popup
        {
            AllowsTransparency = true,
            StaysOpen = true,
            Placement = PlacementMode.Relative,
            PlacementTarget = _canvas,
            PopupAnimation = PopupAnimation.None,
            Child = _hoverPopupCard,
            IsHitTestVisible = false
        };
        _hoverTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(400)
        };
        _hoverTimer.Tick += (_, _) => OpenHoverPopup();

        Background = Brushes.White;
        BorderBrush = new SolidColorBrush(Color.FromRgb(205, 195, 171));
        BorderThickness = new Thickness(1);
        Margin = new Thickness(4);
        Padding = new Thickness(2);
        Child = _canvas;
        SizeChanged += (_, _) => RenderChart();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Dispatcher.BeginInvoke(new Action(RenderChart));
            else
                ResetHoverData();
        };
        Unloaded += (_, _) => ResetHoverData();
    }

    public void SetMessage(string message)
    {
        _snapshot = null;
        _message = message;
        if (IsVisible)
            RenderChart();
    }

    public void SetSnapshot(VixTermSnapshot snapshot)
    {
        _snapshot = snapshot;
        if (IsVisible)
            RenderChart();
    }

    public void Refresh() => RenderChart();

    private void RenderChart()
    {
        ResetHoverData();
        _canvas.Children.Clear();
        if (ActualWidth < 160 || ActualHeight < 140)
            return;

        if (_snapshot is null)
        {
            AddText("VIX futures term structure", 14, 10, 13, TextBrush, FontWeights.SemiBold);
            AddText(_message, 14, 40, 13, MutedBrush, FontWeights.Normal);
            return;
        }

        IReadOnlyList<VixTermPoint> points = _snapshot.Points
            .Where(point => point.DaysToExpiration <= MaximumDisplayedDays)
            .ToList();
        if (points.Count == 0)
        {
            AddText("VIX futures term structure", 14, 10, 13, TextBrush, FontWeights.SemiBold);
            AddText("No contracts with 180 days or less to expiration", 14, 40, 13, MutedBrush, FontWeights.Normal);
            return;
        }
        string dateSuffix = _snapshot.RequestedDate == _snapshot.TradeDate
            ? _snapshot.TradeDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : $"{_snapshot.TradeDate:yyyy-MM-dd} (nearest to {_snapshot.RequestedDate:yyyy-MM-dd})";
        AddText($"VIX futures term structure   {dateSuffix}", 14, 7, 13, TextBrush, FontWeights.SemiBold);

        const double left = 52;
        const double right = 18;
        const double top = 38;
        const double bottom = 58;
        double width = Math.Max(1, ActualWidth - left - right);
        double height = Math.Max(1, ActualHeight - top - bottom);
        int maxDays = Math.Min(
            MaximumDisplayedDays,
            Math.Max(60, (int)Math.Ceiling(points[^1].DaysToExpiration / 30.0) * 30));
        double rawMin = points.Min(point => point.Price);
        double rawMax = points.Max(point => point.Price);
        if (_snapshot.SpotVix is > 0)
        {
            rawMin = Math.Min(rawMin, _snapshot.SpotVix.Value);
            rawMax = Math.Max(rawMax, _snapshot.SpotVix.Value);
        }
        double padding = Math.Max(0.5, (rawMax - rawMin) * 0.12);
        double minPrice = Math.Max(0, rawMin - padding);
        double maxPrice = rawMax + padding;
        if (maxPrice <= minPrice)
            maxPrice = minPrice + 1;

        double X(double days) => left + width * days / maxDays;
        double Y(double price) => top + height * (maxPrice - price) / (maxPrice - minPrice);

        for (int startDay = 0, band = 0; startDay < maxDays; startDay += 30, band++)
        {
            if (band % 2 != 0)
                continue;
            var zone = new Rectangle
            {
                Fill = YellowBrush,
                Width = X(Math.Min(maxDays, startDay + 30)) - X(startDay),
                Height = height
            };
            Canvas.SetLeft(zone, X(startDay));
            Canvas.SetTop(zone, top);
            _canvas.Children.Add(zone);
        }

        for (int step = 0; step <= 5; step++)
        {
            double price = minPrice + (maxPrice - minPrice) * step / 5.0;
            double y = Y(price);
            AddLine(left, y, left + width, y, GridBrush, 1);
            AddText(price.ToString("0.0", CultureInfo.InvariantCulture), 4, y - 8, 10, MutedBrush, FontWeights.Normal);
        }
        for (int day = 0; day <= maxDays; day += 30)
        {
            double x = X(day);
            AddLine(x, top, x, top + height, GridBrush, 1);
            AddText(day.ToString(CultureInfo.InvariantCulture), x - 8, top + height + 5, 10, MutedBrush, FontWeights.Normal);
        }

        if (_snapshot.SpotVix is > 0)
        {
            double spotY = Y(_snapshot.SpotVix.Value);
            var spotLine = new Line
            {
                X1 = left,
                X2 = left + width,
                Y1 = spotY,
                Y2 = spotY,
                Stroke = new SolidColorBrush(Color.FromRgb(24, 145, 50)),
                StrokeThickness = 1.8,
                StrokeDashArray = new DoubleCollection { 7, 4 },
                IsHitTestVisible = false
            };
            _canvas.Children.Add(spotLine);
            AddText($"VIX {_snapshot.SpotVix.Value:0.00}", left + width - 72, spotY - 21, 11,
                new SolidColorBrush(Color.FromRgb(18, 116, 40)), FontWeights.SemiBold);
        }

        var curve = new Polyline { Stroke = BlueBrush, StrokeThickness = 2.4, IsHitTestVisible = false };
        foreach (VixTermPoint point in points)
            curve.Points.Add(new Point(X(point.DaysToExpiration), Y(point.Price)));
        _canvas.Children.Add(curve);

        foreach (VixTermPoint point in points)
        {
            double x = X(point.DaysToExpiration);
            double y = Y(point.Price);
            var marker = new Ellipse { Width = 8, Height = 8, Fill = BlueBrush, IsHitTestVisible = false };
            Canvas.SetLeft(marker, x - 4);
            Canvas.SetTop(marker, y - 4);
            _canvas.Children.Add(marker);
            AddText(point.Price.ToString("0.000", CultureInfo.InvariantCulture), x - 19, y - 22, 10, TextBrush, FontWeights.Normal);
        }

        _hoverPoints = points;
        _hoverCoordinates = points
            .Select(point => new Point(X(point.DaysToExpiration), Y(point.Price)))
            .ToList();
        var hoverTarget = new Polyline
        {
            Stroke = Brushes.Transparent,
            StrokeThickness = HoverHitWidth,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = true
        };
        foreach (Point coordinate in _hoverCoordinates)
            hoverTarget.Points.Add(coordinate);
        AutomationProperties.SetName(hoverTarget, "VIX term curve hover target");
        hoverTarget.MouseMove += HoverTargetMouseMove;
        hoverTarget.MouseLeave += (_, _) => DismissHover();
        _canvas.Children.Add(hoverTarget);

        DrawMetrics(points, left, top + height + 27, width);
    }

    private void HoverTargetMouseMove(object sender, MouseEventArgs eventArgs)
    {
        if (_hoverCoordinates.Count == 0)
            return;

        Point pointer = eventArgs.GetPosition(_canvas);
        int nextIndex = SelectHoverPoint(_hoverCoordinates, pointer.X);
        if (nextIndex == _hoverIndex)
            return;

        _hoverIndex = nextIndex;
        ShowHoverHalo(nextIndex);
        _hoverPopup.IsOpen = false;
        _hoverTimer.Stop();
        _hoverTimer.Start();
    }

    private static int SelectHoverPoint(IReadOnlyList<Point> coordinates, double pointerX)
    {
        if (coordinates.Count == 0)
            return -1;

        int index = 0;
        while (index + 1 < coordinates.Count &&
               pointerX >= (coordinates[index].X + coordinates[index + 1].X) / 2.0)
        {
            index++;
        }
        return index;
    }

    private void ShowHoverHalo(int index)
    {
        if (index < 0 || index >= _hoverCoordinates.Count)
            return;

        if (_hoverHalo is null)
        {
            _hoverHalo = new Ellipse
            {
                Width = 15,
                Height = 15,
                Fill = Brushes.White,
                Stroke = BlueBrush,
                StrokeThickness = 2,
                IsHitTestVisible = false
            };
            _canvas.Children.Add(_hoverHalo);
        }

        Point coordinate = _hoverCoordinates[index];
        Canvas.SetLeft(_hoverHalo, coordinate.X - _hoverHalo.Width / 2.0);
        Canvas.SetTop(_hoverHalo, coordinate.Y - _hoverHalo.Height / 2.0);
    }

    private void OpenHoverPopup()
    {
        _hoverTimer.Stop();
        if (_hoverIndex < 0 || _hoverIndex >= _hoverPoints.Count ||
            _hoverIndex >= _hoverCoordinates.Count || _snapshot is null || !IsVisible)
        {
            return;
        }

        _hoverPopupText.Text = BuildHoverText(_hoverIndex);
        _hoverPopupCard.Measure(new Size(340, Math.Max(80, _canvas.ActualHeight)));
        Size popupSize = _hoverPopupCard.DesiredSize;
        Point anchor = _hoverCoordinates[_hoverIndex];
        const double gap = 14;
        const double edge = 4;
        double x = anchor.X + gap;
        if (x + popupSize.Width > _canvas.ActualWidth - edge)
            x = anchor.X - popupSize.Width - gap;
        double y = anchor.Y + gap;
        if (y + popupSize.Height > _canvas.ActualHeight - edge)
            y = anchor.Y - popupSize.Height - gap;
        _hoverPopup.HorizontalOffset = Math.Max(edge, Math.Min(x, _canvas.ActualWidth - popupSize.Width - edge));
        _hoverPopup.VerticalOffset = Math.Max(edge, Math.Min(y, _canvas.ActualHeight - popupSize.Height - edge));
        _hoverPopup.IsOpen = true;
    }

    private string BuildHoverText(int index)
    {
        VixTermPoint point = _hoverPoints[index];
        DateTime calculatedExpiration = _snapshot!.TradeDate.AddDays(point.DaysToExpiration);
        var lines = new List<string>
        {
            $"M{index + 1} · {_snapshot.TradeDate:yyyy-MM-dd}",
            $"Цена: {point.Price.ToString("0.000", CultureInfo.InvariantCulture)}",
            $"До экспирации: {point.DaysToExpiration} дн.",
            $"Расчётная дата экспирации: {calculatedExpiration:yyyy-MM-dd}"
        };
        if (index > 0)
            lines.Add(BuildTransitionText(index - 1, index));
        if (index + 1 < _hoverPoints.Count)
            lines.Add(BuildTransitionText(index, index + 1));
        return string.Join(Environment.NewLine, lines);
    }

    private string BuildTransitionText(int leftIndex, int rightIndex)
    {
        double difference = _hoverPoints[rightIndex].Price - _hoverPoints[leftIndex].Price;
        double percent = _hoverPoints[leftIndex].Price == 0
            ? 0
            : difference / _hoverPoints[leftIndex].Price;
        string state = percent > 0.0000001
            ? "контанго"
            : percent < -0.0000001
                ? "бэквордация"
                : "без изменения";
        return $"M{leftIndex + 1}→M{rightIndex + 1}: " +
               $"{percent.ToString("+0.00%;-0.00%;0.00%", CultureInfo.InvariantCulture)} " +
               $"({difference.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture)}) · {state}";
    }

    private void DismissHover()
    {
        _hoverTimer.Stop();
        _hoverPopup.IsOpen = false;
        _hoverIndex = -1;
        if (_hoverHalo is not null)
        {
            _canvas.Children.Remove(_hoverHalo);
            _hoverHalo = null;
        }
    }

    private void ResetHoverData()
    {
        DismissHover();
        _hoverPoints = Array.Empty<VixTermPoint>();
        _hoverCoordinates = Array.Empty<Point>();
    }

    private void DrawMetrics(IReadOnlyList<VixTermPoint> points, double left, double top, double width)
    {
        int adjacentCount = Math.Min(7, Math.Max(0, points.Count - 1));
        AddText("Contango:", left, top, 10, TextBrush, FontWeights.SemiBold);
        double metricsLeft = left + 62;
        double cellWidth = Math.Max(1, (width - 62) / Math.Max(1, adjacentCount));
        for (int index = 0; index < adjacentCount; index++)
        {
            double difference = points[index + 1].Price - points[index].Price;
            double percent = points[index].Price == 0 ? 0 : difference / points[index].Price;
            double x = metricsLeft + index * cellWidth;
            AddText($"{index + 1}→{index + 2}  {percent:+0.00%;-0.00%;0.00%}", x, top, 10,
                percent >= 0 ? new SolidColorBrush(Color.FromRgb(36, 126, 70)) : new SolidColorBrush(Color.FromRgb(190, 55, 55)),
                FontWeights.SemiBold);
        }
    }

    private void AddLine(double x1, double y1, double x2, double y2, Brush brush, double thickness)
    {
        _canvas.Children.Add(new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Stroke = brush, StrokeThickness = thickness });
    }

    private void AddText(string text, double x, double y, double size, Brush brush, FontWeight weight)
    {
        var block = new TextBlock { Text = text, FontSize = size, Foreground = brush, FontWeight = weight };
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y);
        _canvas.Children.Add(block);
    }
}
