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
    private readonly Canvas canvas = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly Canvas drawing = new() { IsHitTestVisible = false };
    private readonly StackPanel hint = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        Spacing = 6, Margin = new(14), IsHitTestVisible = false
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
        var title = MainWindow.Heading("Draw one stroke");
        var instruction = MainWindow.Caption("Hold the left mouse button and drag at least 24 pixels.");
        title.TextAlignment = instruction.TextAlignment = TextAlignment.Center;
        title.TextWrapping = instruction.TextWrapping = TextWrapping.Wrap;
        hint.Children.Add(title);
        hint.Children.Add(instruction);
        var frame = RustyUi.Inset(new Grid { Children = { canvas, hint } });
        frame.Padding = new(0);
        frame.Height = 270;
        View = frame;
        canvas.Children.Add(drawing);
        drawing.Children.Add(trail);
        drawing.Children.Add(first);
        drawing.Children.Add(last);
        StyleStroke(canvas, trail, first, last);
        canvas.SizeChanged += (_, e) =>
        {
            drawing.Width = e.NewSize.Width;
            drawing.Height = e.NewSize.Height;
            canvas.Clip = new RectangleGeometry { Rect = new(0, 0, e.NewSize.Width, e.NewSize.Height) };
            FitStroke();
        };
        Clear();
        canvas.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(canvas);
            if (pointer != null || !point.Properties.IsLeftButtonPressed || !canvas.CapturePointer(e.Pointer)) return;
            pointer = e.Pointer.PointerId;
            trail.Points.Clear();
            drawing.RenderTransform = null;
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
            FitStroke();
            Completed?.Invoke();
        };
        canvas.PointerCanceled += (_, e) => { if (pointer == e.Pointer.PointerId) Clear(); };
        canvas.PointerCaptureLost += (_, e) => { if (pointer == e.Pointer.PointerId) Clear(); };
    }

    private void FitStroke()
    {
        if (pointer != null || trail.Points.Count == 0) return;
        // Fit a completed drawing after a resize without changing the points sent for recognition.
        double scale = Math.Min(1, Math.Min(canvas.ActualWidth / (trail.Points.Max(p => p.X) + 8),
            canvas.ActualHeight / (trail.Points.Max(p => p.Y) + 8)));
        drawing.RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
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
        Points = new(), StrokeThickness = width, StrokeLineJoin = PenLineJoin.Round, IsHitTestVisible = false
    };

    private static Ellipse Marker(bool ring) => new()
    {
        Width = ring ? 13 : 10, Height = ring ? 13 : 10,
        StrokeThickness = ring ? 2.5 : 0, IsHitTestVisible = false
    };

    private static void StyleStroke(Canvas owner, Polyline line, Ellipse ring, Ellipse dot)
    {
        var ink = new SolidColorBrush();
        var end = new SolidColorBrush();
        line.Stroke = ring.Stroke = ink;
        dot.Fill = end;
        void Paint(ElementTheme theme)
        {
            bool light = theme == ElementTheme.Light;
            ink.Color = light ? Color.FromArgb(255, 23, 103, 186) : Color.FromArgb(255, 113, 191, 255);
            end.Color = light ? Color.FromArgb(255, 160, 85, 9) : Color.FromArgb(255, 255, 183, 110);
        }
        owner.ActualThemeChanged += (sender, _) => Paint(sender.ActualTheme);
        Paint(owner.ActualTheme);
    }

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
        var thumbnail = new Canvas { Width = side, Height = side, Children = { line, from, to } };
        StyleStroke(thumbnail, line, from, to);
        return thumbnail;
    }
}
