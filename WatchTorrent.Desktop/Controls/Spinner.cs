using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace WatchTorrent.Desktop.Controls;

/// <summary>Indeterminate progress ring (WinUI ActivityIndicator look): a rotating arc that grows and shrinks.</summary>
public sealed class Spinner : Control
{
    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<Spinner, IBrush?>(nameof(Foreground), Brushes.White);

    public static readonly StyledProperty<double> ThicknessProperty =
        AvaloniaProperty.Register<Spinner, double>(nameof(Thickness), 4);

    private bool _running;
    private TimeSpan? _start;
    private TimeSpan _now;

    static Spinner()
    {
        AffectsRender<Spinner>(ForegroundProperty, ThicknessProperty);
    }

    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double Thickness { get => GetValue(ThicknessProperty); set => SetValue(ThicknessProperty, value); }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _running = true;
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _running = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible && _running) RequestFrame();
    }

    private void RequestFrame()
    {
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(time =>
        {
            if (!_running) return;
            _start ??= time;
            _now = time - _start.Value;
            InvalidateVisual();
            if (IsEffectivelyVisible) RequestFrame();
        });
    }

    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0 || Foreground == null) return;

        var t = _now.TotalSeconds;
        var thickness = Thickness;
        var radius = (size - thickness) / 2;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);

        // Sweep oscillates between a short and a long arc while the whole ring turns.
        var phase = (1 - Math.Cos(t * Math.PI * 2 / 1.6)) / 2;
        var sweep = 20 + 250 * phase;
        var start = (t * 300 + phase * 140) % 360;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var a0 = start * Math.PI / 180;
            var a1 = (start + sweep) * Math.PI / 180;
            ctx.BeginFigure(new Point(center.X + radius * Math.Cos(a0), center.Y + radius * Math.Sin(a0)), false);
            ctx.ArcTo(
                new Point(center.X + radius * Math.Cos(a1), center.Y + radius * Math.Sin(a1)),
                new Size(radius, radius),
                0,
                sweep > 180,
                SweepDirection.Clockwise);
            ctx.EndFigure(false);
        }

        context.DrawGeometry(null, new Pen(Foreground, thickness, lineCap: PenLineCap.Round), geometry);
    }
}
