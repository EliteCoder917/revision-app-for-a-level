using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
namespace Revision.App.Controls;

/// <summary>Small helpers for building controls whose shape depends on the question.</summary>
static class Ui
{
    public static T Res<T>(this T e, DependencyProperty p, string key) where T : FrameworkElement { e.SetResourceReference(p, key); return e; }
    public static T Named<T>(this T e, string name) where T : DependencyObject { AutomationProperties.SetName(e, name); return e; }
    public static TextBlock Text(string s, double size = 15, string ink = "Ink", bool bold = false) => new TextBlock { Text = s, FontSize = size, TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal }.Res(TextBlock.ForegroundProperty, ink);
    public static Button Button(string text, Action a, string style = "Quiet", string? tip = null) { var b = new Button { Content = text, ToolTip = tip }; b.SetResourceReference(FrameworkElement.StyleProperty, style); b.Click += (_, _) => a(); return b; }
    public static StackPanel Row(double gap, params UIElement[] c) => Stack(Orientation.Horizontal, gap, c);
    public static StackPanel Col(double gap, params UIElement[] c) => Stack(Orientation.Vertical, gap, c);
    static StackPanel Stack(Orientation o, double gap, UIElement[] c) { var p = new StackPanel { Orientation = o }; for (int i = 0; i < c.Length; i++) { if (i > 0 && c[i] is FrameworkElement f) f.Margin = o == Orientation.Horizontal ? new Thickness(f.Margin.Left + gap, f.Margin.Top, f.Margin.Right, f.Margin.Bottom) : new Thickness(f.Margin.Left, f.Margin.Top + gap, f.Margin.Right, f.Margin.Bottom); p.Children.Add(c[i]); } return p; }
    public static Border Card(UIElement c, string bg = "Panel", double pad = 14) => new Border { Child = c, Padding = new Thickness(pad), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) }.Res(Border.BackgroundProperty, bg).Res(Border.BorderBrushProperty, "Line");
}
