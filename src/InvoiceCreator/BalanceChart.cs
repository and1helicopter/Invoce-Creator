using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace InvoiceCreator;

public record BalancePoint(DateOnly Day, decimal Balance);

/// <summary>График остатка по дням: &lt;local:BalanceChart Points="…" Stroke="…" Fill="…"/&gt;. Под мышью показывает день и сумму.</summary>
public class BalanceChart : FrameworkElement
{
    const double Top = 26, Side = 7;
    static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    static DependencyProperty Register<T>(string name) =>
        DependencyProperty.Register(name, typeof(T), typeof(BalanceChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PointsProperty = Register<IReadOnlyList<BalancePoint>>(nameof(Points)), StrokeProperty = Register<Brush>(nameof(Stroke)),
        FillProperty = Register<Brush>(nameof(Fill)), LineProperty = Register<Brush>(nameof(Line)), MutedProperty = Register<Brush>(nameof(Muted)),
        TextProperty = Register<Brush>(nameof(Text)), BackProperty = Register<Brush>(nameof(Back));

    public IReadOnlyList<BalancePoint>? Points { get => (IReadOnlyList<BalancePoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public Brush Line { get => (Brush)GetValue(LineProperty); set => SetValue(LineProperty, value); }
    public Brush Muted { get => (Brush)GetValue(MutedProperty); set => SetValue(MutedProperty, value); }
    public Brush Text { get => (Brush)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public Brush Back { get => (Brush)GetValue(BackProperty); set => SetValue(BackProperty, value); }

    int? hover;

    /// <summary>Круглая верхняя граница шкалы: 8 591 → 10 000.</summary>
    public static decimal Ceiling(decimal value)
    {
        if (value <= 0) return 1;
        var power = (decimal)Math.Pow(10, Math.Floor(Math.Log10((double)value)));
        return new[] { 1m, 1.5m, 2, 3, 4, 5, 6, 8, 10 }.First(s => s * power >= value) * power;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (Points is not { Count: > 1 } points) return;
        hover = (int)Math.Clamp(Math.Round((e.GetPosition(this).X - Side) / (ActualWidth - 2 * Side) * (points.Count - 1)), 0, points.Count - 1);
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        hover = null;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext g)
    {
        var (width, height) = (ActualWidth, ActualHeight);
        g.DrawRectangle(Brushes.Transparent, null, new(0, 0, width, height));
        if (Points is not { Count: > 1 } points || width < 60 || height < 60) return;
        var bottom = height - 1;
        var max = Ceiling(points.Max(p => p.Balance));
        var min = points.Min(p => p.Balance) is < 0 and var low ? -Ceiling(-low) : 0;
        double X(int i) => Side + i * (width - 2 * Side) / (points.Count - 1);
        double Y(decimal v) => bottom - (double)((v - min) / (max - min)) * (bottom - Top - 8);

        StreamGeometry Shape(bool closed)
        {
            var shape = new StreamGeometry();
            using (var c = shape.Open())
            {
                c.BeginFigure(closed ? new(X(0), Y(0)) : new(X(0), Y(points[0].Balance)), closed, closed);
                for (var i = 0; i < points.Count; i++) c.LineTo(new(X(i), Y(points[i].Balance)), true, true);
                if (closed) c.LineTo(new(X(points.Count - 1), Y(0)), true, true);
            }
            return shape;
        }

        g.DrawGeometry(Fill, null, Shape(closed: true));
        var grid = new Pen(Line, 1);
        g.DrawLine(grid, new(0, Top), new(width, Top));
        g.DrawLine(grid, new(0, Y(0)), new(width, Y(0)));
        g.DrawGeometry(null, new Pen(Stroke, 2.5) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Shape(closed: false));

        FormattedText Label(string text, Brush brush, double size = 12) =>
            new(text, L.Culture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        g.DrawText(Label(max.ToString("N0", Ru), Muted), new(2, Top + 3));

        var chosen = hover is { } h && h < points.Count ? h : points.Count - 1;
        var (x, y) = (X(chosen), Y(points[chosen].Balance));
        g.DrawLine(new Pen(Muted, 1) { DashStyle = new([3, 3], 0) }, new(x, Top), new(x, bottom));
        g.DrawEllipse(Stroke, new Pen(Back, 2.5), new(x, y), 6, 6);

        // Крайние даты уступают место дате под мышью.
        FormattedText Day(int i, Brush brush) => Label(points[i].Day.ToString("d MMM", L.Culture), brush);
        var day = Day(chosen, Text);
        var left = Math.Clamp(x - day.Width / 2, 0, width - day.Width);
        g.DrawText(day, new(left, 4));
        if (Day(0, Muted) is var first && first.Width + 12 < left) g.DrawText(first, new(0, 4));
        if (Day(points.Count - 1, Muted) is var last && chosen != points.Count - 1 && width - last.Width - 12 > left + day.Width) g.DrawText(last, new(width - last.Width, 4));

        if (hover == null) return;
        var sum = Label(points[chosen].Balance.ToString("N2", Ru), Text, 13);
        var box = new Rect(Math.Clamp(x + 12 + sum.Width + 16 > width ? x - 28 - sum.Width : x + 12, 0, width), Math.Clamp(y - 30, Top + 4, bottom - 28), sum.Width + 16, 25);
        g.DrawRoundedRectangle(Back, grid, box, 8, 8);
        g.DrawText(sum, new(box.X + 8, box.Y + 3));
    }
}
