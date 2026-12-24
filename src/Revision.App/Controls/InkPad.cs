using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Revision.App.Controls;

/// <summary>Drawing surface for sketches and graphs, optionally over a printed grid.</summary>
public sealed class InkPad : UserControl
{
    readonly InkCanvas _c = new() { Width = 620, Height = 380, Background = Brushes.White, UseCustomCursor = false }; readonly Stack<StrokeCollection> _undo = new(), _redo = new(); StrokeCollection _last; bool _busy; readonly ScaleTransform _z = new(1, 1);
    public event Action? Edited;
    public InkPad(BitmapSource? back)
    {
        if (back != null) { _c.Width = Math.Min(900, back.PixelWidth / 2.0); _c.Height = _c.Width * back.PixelHeight / back.PixelWidth; _c.Background = new ImageBrush(back) { Stretch = Stretch.Uniform }; }
        _c.DefaultDrawingAttributes = new DrawingAttributes { Color = Color.FromRgb(20, 40, 90), Width = 2.2, Height = 2.2, FitToCurve = true }; _c.LayoutTransform = _z; _last = _c.Strokes.Clone(); Hook();
        var pen = new RadioButton { Content = "Pen", IsChecked = true }; var line = new RadioButton { Content = "Straight line" }; var rub = new RadioButton { Content = "Eraser" }; foreach (var r in new[] { pen, line, rub }) r.SetResourceReference(StyleProperty, "Segment"); pen.Checked += (_, _) => Mode(InkCanvasEditingMode.Ink, false); line.Checked += (_, _) => Mode(InkCanvasEditingMode.None, true); rub.Checked += (_, _) => Mode(InkCanvasEditingMode.EraseByStroke, false);
        var bar = new WrapPanel { Margin = new Thickness(0, 0, 0, 6) }; foreach (var b in new UIElement[] { pen, line, rub, Ui.Button("Undo", Undo), Ui.Button("Redo", Redo), Ui.Button("−", () => Zoom(1 / 1.25)).Named("Zoom out"), Ui.Button("+", () => Zoom(1.25)).Named("Zoom in"), Ui.Button("Clear", () => { if (_c.Strokes.Count > 0) _c.Strokes.Clear(); }) }) { ((FrameworkElement)b).Margin = new Thickness(0, 0, 6, 4); bar.Children.Add(b); }
        var sv = new ScrollViewer { Content = new Border { Child = _c, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left }.Res(Border.BorderBrushProperty, "Line"), HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 520 }; Content = Ui.Col(0, bar, sv); _c.Named("Drawing area");
        Point? start = null; Stroke? ghost = null; _c.PreviewMouseLeftButtonDown += (_, e) => { if (line.IsChecked != true || !IsEnabled) return; start = e.GetPosition(_c); _c.CaptureMouse(); };
        _c.PreviewMouseMove += (_, e) => { if (start is not { } s) return; _busy = true; if (ghost != null) _c.Strokes.Remove(ghost); var p = e.GetPosition(_c); ghost = new Stroke(new StylusPointCollection([new Point(s.X, s.Y), p]), new DrawingAttributes { Color = _c.DefaultDrawingAttributes.Color, Width = 2.2, Height = 2.2 }); _c.Strokes.Add(ghost); _busy = false; };
        _c.PreviewMouseLeftButtonUp += (_, _) => { if (start == null) return; start = null; _c.ReleaseMouseCapture(); if (ghost != null) { ghost = null; Changed(null, null!); } };
        PreviewKeyDown += (_, e) => { if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { Undo(); e.Handled = true; } else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { Redo(); e.Handled = true; } };
    }
    void Mode(InkCanvasEditingMode m, bool line) { _c.EditingMode = m; _c.Cursor = line ? Cursors.Cross : null; }
    void Hook() => _c.Strokes.StrokesChanged += Changed;
    void Changed(object? s, StrokeCollectionChangedEventArgs e) { if (_busy) return; _undo.Push(_last); _redo.Clear(); _last = _c.Strokes.Clone(); Edited?.Invoke(); }
    void Swap(Stack<StrokeCollection> a, Stack<StrokeCollection> b) { if (a.Count == 0 || !IsEnabled) return; b.Push(_last); _last = a.Pop(); _busy = true; _c.Strokes = _last.Clone(); Hook(); _busy = false; Edited?.Invoke(); }
    void Undo() => Swap(_undo, _redo); void Redo() => Swap(_redo, _undo);
    void Zoom(double f) => _z.ScaleX = _z.ScaleY = Math.Clamp(_z.ScaleX * f, 0.5, 4);
    public string? Data
    {
        get { if (_c.Strokes.Count == 0) return null; using var m = new MemoryStream(); _c.Strokes.Save(m); return Convert.ToBase64String(m.ToArray()); }
        set { _busy = true; if (!string.IsNullOrEmpty(value)) { using var m = new MemoryStream(Convert.FromBase64String(value)); _c.Strokes = new StrokeCollection(m); Hook(); } _last = _c.Strokes.Clone(); _busy = false; }
    }
}
