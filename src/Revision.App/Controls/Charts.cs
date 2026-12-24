using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
namespace Revision.App.Controls;

public sealed record ChartPoint(string Label, double Value, string Detail, object? Tag = null);

/// <summary>Simple line chart of percentages. Points show their detail on hover and can be clicked.</summary>
public sealed class LineChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points), typeof(IReadOnlyList<ChartPoint>), typeof(LineChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<ChartPoint>? Points { get => (IReadOnlyList<ChartPoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(LineChart)); public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    int _hot = -1; const double L = 38, B = 24, T = 12, R = 14;
    Brush Q(string k) => TryFindResource(k) as Brush ?? Brushes.Gray;
    protected override Size MeasureOverride(Size s) => new(double.IsInfinity(s.Width) ? 500 : s.Width, double.IsInfinity(s.Height) ? 220 : s.Height);
    Point At(int i) => new(L + (Points!.Count == 1 ? 0.5 : (double)i / (Points.Count - 1)) * (ActualWidth - L - R), T + (1 - Points[i].Value / 100) * (ActualHeight - T - B));
    FormattedText Tx(string s, string k, double z = 11.5) => new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), z, Q(k), VisualTreeHelper.GetDpi(this).PixelsPerDip);
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); foreach (var v in new[] { 0, 25, 50, 75, 100 }) { double y = T + (1 - v / 100.0) * (ActualHeight - T - B); dc.DrawLine(new Pen(Q("Line"), 1), new(L, y), new(ActualWidth - R, y)); var t = Tx(v + "%", "Muted"); dc.DrawText(t, new(L - 6 - t.Width, y - t.Height / 2)); }
        if (Points is not { Count: > 0 } p) return; var pen = new Pen(Q("Accent"), 2.5) { LineJoin = PenLineJoin.Round }; for (int i = 1; i < p.Count; i++) dc.DrawLine(pen, At(i - 1), At(i)); int step = Math.Max(1, p.Count / 6);
        for (int i = 0; i < p.Count; i++) { dc.DrawEllipse(i == _hot ? Q("Accent") : Q("Page"), pen, At(i), 4.5, 4.5); if (i % step == 0) { var t = Tx(p[i].Label, "Muted"); dc.DrawText(t, new(Math.Clamp(At(i).X - t.Width / 2, 0, Math.Max(0, ActualWidth - t.Width)), ActualHeight - B + 6)); } }
        if (_hot >= 0 && _hot < p.Count) { var t = Tx(p[_hot].Detail, "Ink", 12.5); double x = Math.Clamp(At(_hot).X - t.Width / 2 - 8, 0, Math.Max(0, ActualWidth - t.Width - 16)), y = Math.Max(0, At(_hot).Y - 36); dc.DrawRoundedRectangle(Q("Panel"), new Pen(Q("Line"), 1), new Rect(x, y, t.Width + 16, 24), 5, 5); dc.DrawText(t, new(x + 8, y + 4)); }
    }
    protected override void OnMouseMove(MouseEventArgs e) { int h = -1; if (Points != null) for (int i = 0; i < Points.Count; i++) if ((At(i) - e.GetPosition(this)).Length < 16) h = i; if (h != _hot) { _hot = h; Cursor = h >= 0 && Command != null ? Cursors.Hand : null; InvalidateVisual(); } }
    protected override void OnMouseLeave(MouseEventArgs e) { _hot = -1; InvalidateVisual(); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (_hot >= 0) Command?.Execute(Points![_hot].Tag); }
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    sealed class Peer(LineChart c) : FrameworkElementAutomationPeer(c) { protected override string GetNameCore() => "Chart. " + string.Join("; ", (c.Points ?? []).Select(p => p.Detail)); protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image; }
}

/// <summary>Stacked proportion bar, such as zero, partial and full marks.</summary>
public sealed class SplitBar : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(IReadOnlyList<double>), typeof(SplitBar), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public IReadOnlyList<double>? Values { get => (IReadOnlyList<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public string Keys { get; set; } = "Accent,Line";
    protected override Size MeasureOverride(Size s) => new(double.IsInfinity(s.Width) ? 200 : s.Width, double.IsInfinity(s.Height) ? 8 : s.Height);
    protected override void OnRender(DrawingContext dc) { dc.PushClip(new RectangleGeometry(new Rect(RenderSize), ActualHeight / 2, ActualHeight / 2)); dc.DrawRectangle(TryFindResource("Line") as Brush, null, new Rect(RenderSize)); double sum = Values?.Sum() ?? 0, x = 0; if (sum > 0) { var k = Keys.Split(','); for (int i = 0; i < Values!.Count; i++) { double w = ActualWidth * Values[i] / sum; dc.DrawRectangle(TryFindResource(k[i % k.Length]) as Brush, null, new Rect(x, 0, w, ActualHeight)); x += w; } } dc.Pop(); }
}
