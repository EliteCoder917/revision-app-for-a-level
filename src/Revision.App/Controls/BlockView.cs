using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Revision.Core.Content;
using Block = Revision.Core.Content.Block;
namespace Revision.App.Controls;

/// <summary>Draws question content as native, selectable text, typeset maths, grids and individual figures.</summary>
public static class BlockView
{
    public static StackPanel Build(IEnumerable<Block> blocks, Func<string, byte[]?> asset, double size = 16) { var p = new StackPanel(); foreach (var b in blocks) { var e = One(b, asset, size); if (p.Children.Count > 0) e.Margin = new Thickness(0, 9, 0, 0); p.Children.Add(e); } return p; }

    static FrameworkElement One(Block b, Func<string, byte[]?> asset, double size) => b.Type switch
    {
        BlockType.Maths => new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = new MathView { Linear = b.Text ?? "", Size = size * 1.2, Margin = new Thickness(18, 4, 4, 4), HorizontalAlignment = HorizontalAlignment.Left } },
        BlockType.Code => Code(b.Text ?? "", size),
        BlockType.Table => Table(b, asset, size), BlockType.Figure => Figure(b, asset), BlockType.Heading => Rich(b.Text ?? "", size + 2, true), BlockType.Instruction => Rich(b.Text ?? "", size - 1, false, true), _ => Rich(b.Text ?? "", size)
    };

    /// <summary>Program code keeps its line breaks and indents, and can be selected and copied.</summary>
    static Border Code(string text, double size)
    {
        var t = new TextBox { Text = text, IsReadOnly = true, FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"), FontSize = size - 1.5, TextWrapping = TextWrapping.NoWrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, IsTabStop = false, FocusVisualStyle = null }.Named("Program code"); t.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "Ink"); t.PreviewMouseWheel += Bubble;
        return new Border { Child = t, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 260 }.Res(Border.BorderBrushProperty, "Line").Res(Border.BackgroundProperty, "Panel");
    }

    /// <summary>Read-only rich text, so wording and inline maths can be selected and wrap normally.</summary>
    public static RichTextBox Rich(string text, double size = 16, bool bold = false, bool italic = false)
    {
        var d = new FlowDocument { PagePadding = new Thickness(0), FontSize = size, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"), TextAlignment = TextAlignment.Left }; d.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        foreach (var para in text.Split('\n'))
        {
            var p = new Paragraph { Margin = new Thickness(0, d.Blocks.Count > 0 ? 6 : 0, 0, 0), LineHeight = size * 1.5, LineStackingStrategy = LineStackingStrategy.MaxHeight };
            foreach (var (st, t) in InlineText.Parse(para)) p.Inlines.Add(st switch { RunStyle.Maths => new InlineUIContainer(new MathView { Linear = t, Size = size * 1.08 }) { BaselineAlignment = BaselineAlignment.Baseline }, RunStyle.Bold => new Bold(new Run(t)), RunStyle.Italic => new Italic(new Run(t)), _ => new Run(t) });
            if (bold) p.FontWeight = FontWeights.SemiBold; if (italic) p.FontStyle = FontStyles.Italic; d.Blocks.Add(p);
        }
        var r = new RichTextBox(d) { IsReadOnly = true, IsReadOnlyCaretVisible = false, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0), IsTabStop = false, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsDocumentEnabled = true, FocusVisualStyle = null, MinHeight = 0 };
        r.SetResourceReference(FrameworkElement.StyleProperty, "PlainRich"); r.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.SelectionBrushProperty, "Accent"); r.PreviewMouseWheel += Bubble; return r.Named(InlineText.Plain(text));
    }
    static void Bubble(object s, MouseWheelEventArgs e) { if (e.Handled) return; e.Handled = true; ((UIElement)((FrameworkElement)s).Parent)?.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent }); }

    static FrameworkElement Table(Block b, Func<string, byte[]?> asset, double size)
    {
        var g = new Grid { HorizontalAlignment = HorizontalAlignment.Left }; int cols = b.Rows?.Max(r => r.Count) ?? 0; for (int c = 0; c < cols; c++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 70, MaxWidth = 360 });
        for (int r = 0; r < (b.Rows?.Count ?? 0); r++) { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); for (int c = 0; c < b.Rows![r].Count; c++) { var t = CellText(b.Rows[r][c], size - 1, b.HeaderRow && r == 0); var x = new Border { Child = t, Padding = new Thickness(10, 6, 10, 6), BorderThickness = new Thickness(c == 0 ? 1 : 0, r == 0 ? 1 : 0, 1, 1) }.Res(Border.BorderBrushProperty, "Line").Res(Border.BackgroundProperty, b.HeaderRow && r == 0 ? "Panel" : "Page"); Grid.SetRow(x, r); Grid.SetColumn(x, c); g.Children.Add(x); } }
        var w = new ScrollViewer { Content = g, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled }.Named(b.Alt ?? b.Caption ?? "Table"); return b.Caption == null ? w : Ui.Col(4, w, Ui.Text(b.Caption, 13, "Muted"));
    }
    /// <summary>A wrapping cell sized to its content; plain text stays selectable.</summary>
    public static FrameworkElement CellText(string s, double size, bool bold = false)
    {
        if (s.Contains('$')) { var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal }.Res(TextBlock.ForegroundProperty, "Ink"); foreach (var (st, x) in InlineText.Parse(s)) t.Inlines.Add(st == RunStyle.Maths ? new InlineUIContainer(new MathView { Linear = x, Size = size * 1.08 }) { BaselineAlignment = BaselineAlignment.Baseline } : new Run(x)); return t; }
        var b = new TextBox { Text = InlineText.Plain(s), IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, TextWrapping = TextWrapping.Wrap, FontSize = size, Padding = new Thickness(0), IsTabStop = false, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, MinHeight = 0 }.Res(Control.ForegroundProperty, "Ink"); b.SetResourceReference(FrameworkElement.StyleProperty, "PlainBox"); return b;
    }

    public static BitmapSource? Bitmap(byte[]? d) { if (d == null) return null; try { var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = new MemoryStream(d); b.EndInit(); b.Freeze(); return b; } catch (Exception e) when (e is NotSupportedException or IOException or FileFormatException) { return null; } }
    static FrameworkElement Figure(Block b, Func<string, byte[]?> asset)
    {
        var src = Bitmap(asset(b.Asset ?? "")); if (src == null) return Ui.Card(Ui.Text("This figure is missing. Use Report issue so it can be fixed.", 14, "Bad"));
        double w = src.PixelWidth / 2.0; var img = new Image { Source = src, Stretch = Stretch.Uniform, MaxWidth = Math.Min(620, w) }; RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var hold = new Border { Child = img, Background = Brushes.White, Padding = new Thickness(8), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) }.Res(Border.BorderBrushProperty, "Line"); var btn = new Button { Content = hold, HorizontalAlignment = HorizontalAlignment.Left, ToolTip = "Zoom in", Cursor = Cursors.Hand }.Named("Zoom figure: " + (b.Alt ?? b.Caption ?? "diagram")); btn.SetResourceReference(FrameworkElement.StyleProperty, "Bare"); btn.Click += (_, _) => new ZoomWindow(src, b.Caption ?? b.Alt ?? "Figure") { Owner = Window.GetWindow(btn) }.ShowDialog();
        return b.Caption == null ? btn : Ui.Col(4, btn, Ui.Text(b.Caption, 13, "Muted"));
    }
}

/// <summary>Full-size figure with mouse wheel and keyboard zoom.</summary>
public sealed class ZoomWindow : Window
{
    double _z = 1; readonly ScaleTransform _s = new(1, 1);
    public ZoomWindow(BitmapSource src, string title)
    {
        Title = title; Width = Math.Min(SystemParameters.WorkArea.Width * 0.85, 1200); Height = Math.Min(SystemParameters.WorkArea.Height * 0.85, 820); WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false; Background = Brushes.White;
        var img = new Image { Source = src, Stretch = Stretch.None, LayoutTransform = _s, Margin = new Thickness(20) }; RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality); var sv = new ScrollViewer { Content = img, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, PanningMode = PanningMode.Both };
        var bar = Ui.Row(8, Ui.Button("−", () => Z(1 / 1.25), tip: "Zoom out (Ctrl −)").Named("Zoom out"), Ui.Button("+", () => Z(1.25), tip: "Zoom in (Ctrl +)").Named("Zoom in"), Ui.Button("Actual size", () => { _z = 1; Z(1); }), Ui.Button("Close", Close)); bar.Margin = new Thickness(12); bar.HorizontalAlignment = HorizontalAlignment.Center;
        var d = new DockPanel(); DockPanel.SetDock(bar, Dock.Bottom); d.Children.Add(bar); d.Children.Add(sv); Content = d; sv.PreviewMouseWheel += (_, e) => { Z(e.Delta > 0 ? 1.12 : 1 / 1.12); e.Handled = true; }; KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); else if (e.Key is Key.OemPlus or Key.Add) Z(1.25); else if (e.Key is Key.OemMinus or Key.Subtract) Z(1 / 1.25); };
    }
    void Z(double f) { _z = Math.Clamp(_z * f, 0.2, 8); _s.ScaleX = _s.ScaleY = _z; }
}
