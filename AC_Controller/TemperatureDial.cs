using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace AC_Controller;

public sealed class TemperatureDial : FrameworkElement
{
    private const double DesignWidth = 260;
    private const double DesignHeight = 180;
    private const double Radius = 94;
    private const double StartAngle = 150;
    private const double SweepAngle = 240;
    private const int Minimum = 16;
    private const int Maximum = 30;
    private static readonly Point Center = new(130, 105);
    private static readonly FontFamily Family = new("Segoe UI Variable Display, Segoe UI");
    private static readonly Geometry Track = MakeArc(1);
    private int? _celsius;
    private bool _powered;
    private int? _mode;
    private int? _preview;

    public event Action<int>? TemperatureRequested;

    public TemperatureDial()
    {
        Focusable = false;
        IsEnabledChanged += (_, _) =>
        {
            if (!IsEnabled && IsMouseCaptured) ReleaseMouseCapture();
            InvalidateVisual();
        };
        AutomationProperties.SetName(this, "Temperatura indisponível. Sem conexão.");
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
    }

    public void SetReading(int? celsius, bool powered, int? mode = null)
    {
        VerifyAccess();
        if (_celsius == celsius && _powered == powered && _mode == mode) return;
        _mode = mode;
        _celsius = celsius;
        _powered = powered;
        var name = celsius is null ? "Temperatura indisponível. Sem conexão."
            : powered ? $"Temperatura definida em {celsius.Value} graus Celsius."
            : "Temperatura indisponível. Aparelho desligado.";
        if (AutomationProperties.GetName(this) != name)
        {
            AutomationProperties.SetName(this, name);
            UIElementAutomationPeer.FromElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        InvalidateVisual();
    }

    internal static double GetProgress(int celsius) =>
        (Math.Clamp(celsius, Minimum, Maximum) - Minimum) / (double)(Maximum - Minimum);

    // Pointer coordinates are mapped back to the same design space used to draw the arc.
    internal static int? TemperatureAt(Point point, Size size, bool dragging)
    {
        var scale = Math.Min(size.Width / DesignWidth, size.Height / DesignHeight);
        if (scale <= 0) return null;
        var x = (point.X - size.Width / 2) / scale + DesignWidth / 2 - Center.X;
        var y = (point.Y - size.Height / 2) / scale + DesignHeight / 2 - Center.Y;
        var distance = Math.Sqrt(x * x + y * y);
        // Allow some drift while dragging, but cancel a release far away from the scale.
        if (Math.Abs(distance - Radius) > (dragging ? 50 : 22)) return null;

        var angle = (Math.Atan2(y, x) * 180 / Math.PI - StartAngle + 360) % 360;
        if (angle > SweepAngle)
        {
            var tolerance = dragging ? 20 : 10;
            if (angle <= SweepAngle + tolerance) return Maximum;
            if (angle >= 360 - tolerance) return Minimum;
            return null;
        }
        return Minimum + (int)Math.Round(angle / SweepAngle * (Maximum - Minimum));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!_powered || !_celsius.HasValue || TemperatureAt(e.GetPosition(this), RenderSize, false) is not int value)
            return;
        if (!CaptureMouse()) return;
        _preview = value;
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var value = TemperatureAt(e.GetPosition(this), RenderSize, IsMouseCaptured);
        Cursor = value.HasValue && _powered ? Cursors.Hand : null;
        if (!IsMouseCaptured || value == _preview) return;
        _preview = value;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        var value = TemperatureAt(e.GetPosition(this), RenderSize, true);
        ReleaseMouseCapture();
        e.Handled = true;
        if (IsEnabled && _powered && value.HasValue && value != _celsius)
            TemperatureRequested?.Invoke(value.Value);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _preview = null;
        InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new DialPeer(this);

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(DesignWidth, availableSize.Width), Math.Min(DesignHeight, availableSize.Height));

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var scale = Math.Min(RenderSize.Width / DesignWidth, RenderSize.Height / DesignHeight);
        if (scale <= 0) return;
        var left = (RenderSize.Width - DesignWidth * scale) / 2;
        var top = (RenderSize.Height - DesignHeight * scale) / 2;
        drawing.PushTransform(new MatrixTransform(scale, 0, 0, scale, left, top));

        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, DesignWidth, DesignHeight));
        var highContrast = SystemParameters.HighContrast;
        Brush ColorFor(string key, Brush fallback) =>
            highContrast ? fallback : TryFindResource(key) as Brush ?? fallback;
        var ink = ColorFor("Ink", SystemColors.WindowTextBrush);
        var secondary = ColorFor("SecondaryInk", ink);
        var track = ColorFor("Track", SystemColors.GrayTextBrush);
        var tick = ColorFor("Tick", ink);
        var accent = ColorFor("Accent", SystemColors.HighlightBrush);
        var tip = _mode switch { 1 => ColorFor("Cool", accent), 4 => ColorFor("Warm", accent), _ => accent };
        var reading = _preview ?? _celsius;
        var active = _powered && _celsius.HasValue;
        drawing.DrawGeometry(null, MakeArcPen(track), Track);
        var tickPen = new Pen(tick, 1.3);
        for (var value = Minimum; value <= Maximum; value++)
        {
            var progress = GetProgress(value);
            var tickLength = (value - Minimum) % 2 == 0 ? 5 : 3;
            drawing.DrawLine(tickPen, OnCircle(progress, Radius - 12),
                OnCircle(progress, Radius - 12 - tickLength));
        }
        if (active)
        {
            var progress = GetProgress(reading!.Value);
            var fill = accent;
            if (accent != tip && accent is SolidColorBrush start && tip is SolidColorBrush end)
                fill = new LinearGradientBrush(start.Color, end.Color, 0);
            if (progress > 0) drawing.DrawGeometry(null, MakeArcPen(fill), MakeArc(progress));
            var knob = OnCircle(progress, Radius);
            drawing.DrawEllipse(tip, null, knob, IsMouseCaptured ? 10 : 8, IsMouseCaptured ? 10 : 8);
            drawing.DrawEllipse(ColorFor("Surface", SystemColors.WindowBrush), null, knob, 4, 4);
        }

        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        DrawValue(drawing, active ? reading : null, ink, dpi);
        var status = _preview.HasValue ? "Solte para ajustar" : active ? "Temperatura alvo"
            : _celsius.HasValue ? "Aparelho desligado" : "Sem conexão";
        DrawCentered(drawing, Format(status, 13, FontWeights.Medium, secondary, dpi), Center.X, 125);
        DrawCentered(drawing, Format("16°", 12, FontWeights.SemiBold, secondary, dpi), OnCircle(0, Radius).X, 162);
        DrawCentered(drawing, Format("30°", 12, FontWeights.SemiBold, secondary, dpi), OnCircle(1, Radius).X, 162);
        drawing.Pop();
    }

    private static void DrawValue(DrawingContext drawing, int? value, Brush ink, double dpi)
    {
        var number = Format(value?.ToString(CultureInfo.CurrentCulture) ?? "—", 57, FontWeights.SemiBold, ink, dpi);
        if (value is null)
        {
            DrawCentered(drawing, number, Center.X, 63);
            return;
        }

        var unit = Format("°C", 21, FontWeights.Medium, ink, dpi);
        const double unitGap = 2;
        var width = number.Width + unitGap + unit.Width;
        var scale = Math.Min(1, 143 / width);
        var left = Center.X - width * scale / 2;
        var top = 98 - number.Height * scale / 2;
        drawing.PushTransform(new MatrixTransform(scale, 0, 0, scale, left, top));
        drawing.DrawText(number, new Point(0, 0));
        drawing.DrawText(unit, new Point(number.Width + unitGap, 12));
        drawing.Pop();
    }

    private static void DrawCentered(DrawingContext drawing, FormattedText text, double x, double top) =>
        drawing.DrawText(text, new Point(x - text.Width / 2, top));

    private static FormattedText Format(string text, double size, FontWeight weight, Brush brush, double dpi) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(Family, FontStyles.Normal, weight, FontStretches.Normal), size, brush, dpi);

    private static Point OnCircle(double progress, double radius)
    {
        var angle = (StartAngle + SweepAngle * progress) * Math.PI / 180;
        return new Point(Center.X + radius * Math.Cos(angle), Center.Y + radius * Math.Sin(angle));
    }

    private static StreamGeometry MakeArc(double progress)
    {
        var arc = new StreamGeometry();
        using (var context = arc.Open())
        {
            context.BeginFigure(OnCircle(0, Radius), false, false);
            context.ArcTo(OnCircle(progress, Radius), new Size(Radius, Radius), 0,
                SweepAngle * progress > 180, SweepDirection.Clockwise, true, true);
        }
        arc.Freeze();
        return arc;
    }

    private static Pen MakeArcPen(Brush brush) => new(brush, 10)
    {
        StartLineCap = PenLineCap.Round,
        EndLineCap = PenLineCap.Round
    };

    private sealed class DialPeer(TemperatureDial dial) : FrameworkElementAutomationPeer(dial)
    {
        protected override string GetClassNameCore() => nameof(TemperatureDial);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
    }
}
