using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using Revision.Core.Maths;
namespace Revision.App.Controls;

/// <summary>Shows a typeset, scalable expression inside question text.</summary>
public sealed class MathView : FrameworkElement
{
    public static readonly DependencyProperty LinearProperty = DependencyProperty.Register(nameof(Linear), typeof(string), typeof(MathView), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double), typeof(MathView), new FrameworkPropertyMetadata(17.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(nameof(Ink), typeof(Brush), typeof(MathView), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public string Linear { get => (string)GetValue(LinearProperty); set => SetValue(LinearProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    /// <summary>When set, a full saved answer is shown instead of a single expression.</summary>
    public string? DocumentJson { get => _json; set { _json = value; InvalidateMeasure(); InvalidateVisual(); } }
    string? _json; List<(Box b, double y)> _lines = [];
    public MathView() => SetResourceReference(InkProperty, "Ink");
    protected override Size MeasureOverride(Size s)
    {
        var l = new MathLayout(Ink, Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip); _lines = []; double y = 0, w = 0; var rows = _json != null ? MathSerializer.FromJson(_json).Lines.Select(x => x.Row) : [LinearParser.Parse(Linear)];
        foreach (var r in rows) { var b = l.Row(r, Size, double.IsInfinity(s.Width) ? double.PositiveInfinity : Math.Max(60, s.Width)); y += b.Asc + 1; _lines.Add((b, y)); y += b.Desc + (_json != null ? Size * 0.4 : 1); w = Math.Max(w, b.W); }
        TextBlock.SetBaselineOffset(this, _lines.Count > 0 ? _lines[0].y : y); return new Size(Math.Ceiling(w), Math.Ceiling(y));
    }
    protected override void OnRender(DrawingContext dc) { foreach (var (b, y) in _lines) b.Render(dc, new Point(0, y)); }
    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    sealed class Peer(MathView v) : FrameworkElementAutomationPeer(v) { protected override string GetNameCore() => v._json != null ? MathSerializer.ToLinear(MathSerializer.FromJson(v._json)) : v.Linear; protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text; protected override bool IsControlElementCore() => true; }
}
