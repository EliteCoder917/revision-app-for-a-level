using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Revision.Core.Maths;
namespace Revision.App.Controls;

/// <summary>Editable answer area. Maths is typeset at the caret as the student types.</summary>
public sealed class MathEditor : FrameworkElement
{
    public const string ClipFormat = "Revise.Maths";
    public MathEditorModel Model { get; } = new();
    /// <summary>The editor that last had focus, used by the on-screen keyboard and calculator.</summary>
    public static MathEditor? Active { get; private set; }
    public event Action? Edited;
    public double FontSize { get; set; } = 18;
    public int MinLines { get; set; } = 1;
    public string Placeholder { get; set; } = "";
    public string AccessibleName { get; set; } = "Answer";
    readonly DispatcherTimer _blink = new() { Interval = TimeSpan.FromMilliseconds(530) }; bool _on = true; List<(Box b, double y)> _lines = []; const double Pad = 10; double _goalX = -1;

    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(nameof(Ink), typeof(Brush), typeof(MathEditor), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush Ink { get => (Brush)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    Brush B(string k) => TryFindResource(k) as Brush ?? Brushes.Gray;

    public MathEditor()
    {
        Focusable = true; Cursor = Cursors.IBeam; ClipToBounds = true; SetResourceReference(InkProperty, "Ink"); InputMethod.SetIsInputMethodEnabled(this, true); KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
        Model.Changed += () => { InvalidateMeasure(); InvalidateVisual(); Edited?.Invoke(); }; Model.CaretMoved += () => { _on = true; InvalidateVisual(); if (IsKeyboardFocused) Dispatcher.BeginInvoke(ShowCaret, DispatcherPriority.Background); };
        _blink.Tick += (_, _) => { _on = !_on; InvalidateVisual(); }; IsEnabledChanged += (_, _) => { Model.ReadOnly = !IsEnabled; InvalidateVisual(); }; Unloaded += (_, _) => { _blink.Stop(); if (Active == this) Active = null; };
    }
    public string Json { get => Model.ToJson(); set { Model.Load(MathSerializer.FromJson(value, true)); InvalidateMeasure(); InvalidateVisual(); } }
    /// <summary>Finishes a pending token such as "pi" so the saved answer matches what is meant.</summary>
    public void Commit() => Model.FinishToken();

    protected override Size MeasureOverride(Size s)
    {
        double w = double.IsInfinity(s.Width) ? 600 : s.Width; var l = new MathLayout(Ink, B("Faint"), VisualTreeHelper.GetDpi(this).PixelsPerDip); _lines = []; double y = Pad;
        foreach (var x in Model.Doc.Lines) { var b = l.Row(x.Row, FontSize, Math.Max(80, w - 2 * Pad - 4)); y += b.Asc; _lines.Add((b, y)); y += b.Desc + FontSize * 0.42; }
        return new Size(w, Math.Max(y + Pad - FontSize * 0.42, MinLines * FontSize * 1.42 + 2 * Pad));
    }
    protected override Size ArrangeOverride(Size s) => s;

    protected override void OnRender(DrawingContext dc)
    {
        bool f = IsKeyboardFocused; dc.DrawRoundedRectangle(IsEnabled ? B("Field") : B("Panel"), new Pen(f ? B("Accent") : B("Line"), f ? 2 : 1), new Rect(1, 1, Math.Max(0, ActualWidth - 2), Math.Max(0, ActualHeight - 2)), 6, 6);
        if (Model.Selection is { } s) foreach (var r in SelectionRects(s)) dc.DrawRectangle(B("Select"), null, r);
        foreach (var (b, y) in _lines) b.Render(dc, new Point(Pad, y));
        if (Placeholder != "" && Model.Doc.Lines.Count == 1 && Model.Doc.Lines[0].Row.IsEmpty) dc.DrawText(new FormattedText(Placeholder, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, MathLayout.Prose, 14, B("Faint"), VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(40, ActualWidth - 2 * Pad - 8) }, new Point(Pad + 4, Pad + 1));
        if (f && _on && IsEnabled && CaretRect() is { } c) { dc.DrawRectangle(B("Accent"), null, c); }
    }
    Rect? CaretRect() { foreach (var (b, y) in _lines) if (MathLayout.Find(b, Model.Row, new Point(Pad, y)) is { } h) { var c = h.box.Carets[Math.Min(Model.Index, h.box.Carets.Count - 1)]; return new Rect(h.at.X + c.x - 0.75, h.at.Y + c.y - c.a - 1, 1.75, c.a + c.d + 2); } return null; }
    /// <summary>Caret and expression bounds, used by layout tests.</summary>
    public (Rect? caret, List<Rect> lines) Bounds() => (CaretRect(), _lines.Select(l => new Rect(Pad, l.y - l.b.Asc, l.b.W, l.b.H)).ToList());
    IEnumerable<Rect> SelectionRects((MathRow a, int i, MathRow b, int j) s)
    {
        IEnumerable<Rect> One(MathRow r, int i, int j) { foreach (var (b, y) in _lines) if (MathLayout.Find(b, r, new Point(Pad, y)) is { } h) foreach (var g in Enumerable.Range(i, j - i + 1).Select(k => h.box.Carets[Math.Min(k, h.box.Carets.Count - 1)]).GroupBy(c => c.y)) { double x0 = g.Min(c => c.x), x1 = g.Max(c => c.x), a = g.Max(c => c.a), d = g.Max(c => c.d); yield return new Rect(h.at.X + x0, h.at.Y + g.Key - a - 2, Math.Max(3, x1 - x0), a + d + 4); } }
        if (s.a == s.b) return One(s.a, s.i, s.j); int l1 = Model.Doc.Lines.FindIndex(l => l.Row == s.a), l2 = Model.Doc.Lines.FindIndex(l => l.Row == s.b);
        return Enumerable.Range(l1, l2 - l1 + 1).SelectMany(l => { var r = Model.Doc.Lines[l].Row; return One(r, l == l1 ? s.i : 0, l == l2 ? s.j : r.Items.Count); });
    }
    void ShowCaret() { if (CaretRect() is { } c) BringIntoView(new Rect(c.X, c.Y - 8, 2, c.Height + 16)); }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnGotKeyboardFocus(e); Active = this; _on = true; _blink.Start(); InvalidateVisual(); }
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { base.OnLostKeyboardFocus(e); Commit(); _blink.Stop(); InvalidateVisual(); }
    protected override void OnTextInput(TextCompositionEventArgs e) { if (!IsEnabled || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return; Model.Type(e.Text); _goalX = -1; e.Handled = true; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        bool c = (Keyboard.Modifiers & ModifierKeys.Control) != 0, s = (Keyboard.Modifiers & ModifierKeys.Shift) != 0, h = true;
        switch (e.Key)
        {
            case Key.Left: h = Model.Left(s) || true; break; case Key.Right: h = Model.Right(s) || true; break; case Key.Up: h = Model.Vertical(-1, s); break; case Key.Down: h = Model.Vertical(1, s); break;
            case Key.Home: Model.Home(s); break; case Key.End: Model.End(s); break; case Key.Back: Model.Backspace(); break; case Key.Delete: Model.Delete(); break; case Key.Enter when !c: Model.NewLine(); break; case Key.Tab when !c: h = Model.Tab(s); break;
            case Key.A when c: Model.SelectAll(); break; case Key.C when c: Copy(); break; case Key.X when c: Copy(); if (Model.HasSelection) Model.Backspace(); break; case Key.V when c: h = Paste(); break; case Key.Z when c && !s: Model.Undo(); break; case Key.Y when c: case Key.Z when c && s: Model.Redo(); break; case Key.M when c: Model.ToggleInlineMaths(); break;
            case Key.Space when c || s: h = false; break; default: h = false; break;
        }
        e.Handled = h; base.OnKeyDown(e);
    }
    void Copy() { if (Model.CopySelection() is not { } d) return; var o = new DataObject(); o.SetData(ClipFormat, MathSerializer.ToJson(d)); o.SetData(DataFormats.UnicodeText, MathSerializer.ToLinear(d)); try { Clipboard.SetDataObject(o, true); } catch (System.Runtime.InteropServices.COMException) { } }
    bool Paste() { try { if (Clipboard.GetData(ClipFormat) is string j) Model.Paste(MathSerializer.FromJson(j)); else if (Clipboard.ContainsText()) Model.PasteText(Clipboard.GetText()); else return false; } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or System.IO.InvalidDataException or System.Text.Json.JsonException) { return false; } return true; }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); if (e.ClickCount == 3) { Model.Home(); Model.End(true); } else { To(e.GetPosition(this), (Keyboard.Modifiers & ModifierKeys.Shift) != 0); CaptureMouse(); } e.Handled = true; }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) To(e.GetPosition(this), true); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    void To(Point p, bool extend) { if (_lines.Count == 0) return; var l = _lines.OrderBy(x => p.Y < x.y - x.b.Asc ? x.y - x.b.Asc - p.Y : p.Y > x.y + x.b.Desc ? p.Y - x.y - x.b.Desc : 0).First(); var (r, i) = MathLayout.Hit(l.b, new Point(p.X - Pad, p.Y - l.y)); Model.MoveTo(r, i, extend); }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);
    sealed class Peer(MathEditor m) : FrameworkElementAutomationPeer(m), IValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit; protected override string GetClassNameCore() => "MathEditor"; protected override string GetNameCore() => m.AccessibleName; protected override bool IsControlElementCore() => true; protected override bool IsContentElementCore() => true;
        protected override string GetHelpTextCore() => "Type maths with ^ for powers, / for fractions and _ for subscripts. Press the right arrow to leave a slot.";
        public override object? GetPattern(PatternInterface p) => p == PatternInterface.Value ? this : base.GetPattern(p);
        public string Value => m.Model.ToLinear(); public bool IsReadOnly => !m.IsEnabled; public void SetValue(string v) { if (IsReadOnly) throw new ElementNotEnabledException(); m.Model.SelectAll(); m.Model.PasteText(v); }
    }
}
