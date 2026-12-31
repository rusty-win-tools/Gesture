using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace RustyPreview;

internal sealed class PracticePad
{
    private readonly Canvas canvas = new() { Background = new SolidColorBrush(Color.FromArgb(20, 100, 130, 180)) };
    private readonly TextBlock hint = new()
    {
        Text = "Draw one stroke\nHold the left mouse button",
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center, FontSize = 16, IsHitTestVisible = false
    };
    private readonly Polyline trail = PathLine(3);
    private readonly Ellipse first = Marker(true), last = Marker(false);
    private uint? pointer;
    internal FrameworkElement View { get; }
    internal event Action? Cleared;
    internal event Action? Completed;
    internal float[][] Points => trail.Points.Select(p => new[] { (float)p.X, (float)p.Y }).ToArray();

    internal PracticePad()
    {
        AutomationProperties.SetName(canvas, "Practice pad. Hold left mouse button and draw at least 24 pixels across.");
        View = new Grid { Height = 270, CornerRadius = new(10), Children = { canvas, hint } };
        canvas.Children.Add(trail);
        canvas.Children.Add(first);
        canvas.Children.Add(last);
        Clear();
        canvas.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(canvas);
            if (pointer != null || !point.Properties.IsLeftButtonPressed || !canvas.CapturePointer(e.Pointer)) return;
            pointer = e.Pointer.PointerId;
            trail.Points.Clear();
            hint.Visibility = Visibility.Collapsed;
            Cleared?.Invoke();
            Add(point.Position);
            e.Handled = true;
        };
        canvas.PointerMoved += (_, e) =>
        {
            if (pointer == e.Pointer.PointerId) Add(e.GetCurrentPoint(canvas).Position);
        };
        canvas.PointerReleased += (_, e) =>
        {
            if (pointer != e.Pointer.PointerId) return;
            Add(e.GetCurrentPoint(canvas).Position);
            pointer = null;
            canvas.ReleasePointerCapture(e.Pointer);
            Completed?.Invoke();
        };
        canvas.PointerCanceled += (_, e) => { if (pointer == e.Pointer.PointerId) Clear(); };
        canvas.PointerCaptureLost += (_, e) => { if (pointer == e.Pointer.PointerId) Clear(); };
    }

    internal void Clear()
    {
        pointer = null;
        canvas.ReleasePointerCaptures();
        trail.Points.Clear();
        first.Visibility = last.Visibility = Visibility.Collapsed;
        hint.Visibility = Visibility.Visible;
        Cleared?.Invoke();
    }

    private void Add(Point point)
    {
        if (trail.Points.Count > 2048 || canvas.ActualWidth < 16 || canvas.ActualHeight < 16) return;
        var p = new Point(Math.Clamp(point.X, 8, canvas.ActualWidth - 8), Math.Clamp(point.Y, 8, canvas.ActualHeight - 8));
        if (trail.Points.Count > 0)
        {
            var previous = trail.Points[^1];
            if (Math.Abs(previous.X - p.X) < 1 && Math.Abs(previous.Y - p.Y) < 1) return;
        }
        else Position(first, p);
        trail.Points.Add(p);
        Position(last, p);
    }

    private static Polyline PathLine(double width) => new()
    {
        Points = new(), Stroke = new SolidColorBrush(Color.FromArgb(255, 60, 150, 226)),
        StrokeThickness = width, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false
    };

    private static Ellipse Marker(bool ring) => new()
    {
        Width = ring ? 13 : 10, Height = ring ? 13 : 10,
        Stroke = new SolidColorBrush(Color.FromArgb(255, 60, 150, 226)), StrokeThickness = ring ? 2.5 : 0,
        Fill = ring ? null : new SolidColorBrush(Color.FromArgb(255, 236, 138, 40)), IsHitTestVisible = false
    };

    private static void Position(Ellipse marker, Point p)
    {
        marker.Visibility = Visibility.Visible;
        Canvas.SetLeft(marker, p.X - marker.Width / 2);
        Canvas.SetTop(marker, p.Y - marker.Height / 2);
    }

    internal static Canvas Thumbnail(float[][] shape, double side)
    {
        var line = PathLine(2);
        foreach (var point in shape)
            line.Points.Add(new(side / 2 + point[0] * (side - 16), side / 2 + point[1] * (side - 16)));
        var from = Marker(true);
        var to = Marker(false);
        Position(from, line.Points[0]);
        Position(to, line.Points[^1]);
        return new Canvas { Width = side, Height = side, Children = { line, from, to } };
    }
}
