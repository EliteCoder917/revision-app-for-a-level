using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Revision.Core.Maths;
namespace Revision.App.Controls;

/// <summary>On-screen maths keyboard and scientific calculator. Symbols go to the last answer box used.</summary>
public sealed class MathsPanel : UserControl
{
    readonly MathEditor _calc = new() { FontSize = 18, AccessibleName = "Calculator entry", Placeholder = "Type a calculation" }; readonly TextBox _out; MathEditor? _target; double? _ans; AngleMode _mode = AngleMode.Degrees; readonly StackPanel _calcBox;
    public static readonly DependencyProperty CalculatorAllowedProperty = DependencyProperty.Register(nameof(CalculatorAllowed), typeof(bool), typeof(MathsPanel), new PropertyMetadata(true, (d, e) => ((MathsPanel)d).Allow((bool)e.NewValue)));
    public bool CalculatorAllowed { get => (bool)GetValue(CalculatorAllowedProperty); set => SetValue(CalculatorAllowedProperty, value); }
    readonly TextBlock _no = Ui.Text("This paper doesn't allow a calculator. You can still use the symbols above.", 13, "Muted");

    static readonly (string tab, (string show, string key, string tip)[] keys)[] Sets =
    [
        ("Basic", [("x²", "sq", "Squared"), ("xⁿ", "sup", "Power (^)"), ("xₙ", "sub", "Subscript (_)"), ("a/b", "frac", "Fraction (/)"), ("√", "sqrt", "Square root"), ("ⁿ√", "root", "nth root"), ("×10ⁿ", "x10", "Standard form"), ("|x|", "abs", "Absolute value"), ("+", "+", "Plus"), ("−", "−", "Minus"), ("×", "×", "Times"), ("÷", "÷", "Divide"), ("(", "(", "Open bracket"), (")", ")", "Close bracket"), ("=", "=", "Equals"), ("≠", "≠", "Not equal"), ("<", "<", "Less than"), (">", ">", "Greater than"), ("≤", "≤", "Less than or equal"), ("≥", "≥", "Greater than or equal"), ("≈", "≈", "Approximately"), ("±", "±", "Plus or minus"), ("∝", "∝", "Proportional to"), ("∞", "∞", "Infinity"), ("π", "π", "Pi"), ("e", "e", "Euler's number"), ("!", "!", "Factorial"), ("%", "%", "Percent"), ("°", "°", "Degrees"), ("→", "→", "Tends to"), ("∴", "∴", "Therefore"), ("⇒", "⇒", "Implies")]),
        ("Functions", [("sin", "sin", "Sine"), ("cos", "cos", "Cosine"), ("tan", "tan", "Tangent"), ("sin⁻¹", "arcsin", "Inverse sine"), ("cos⁻¹", "arccos", "Inverse cosine"), ("tan⁻¹", "arctan", "Inverse tangent"), ("sec", "sec", "Secant"), ("cosec", "cosec", "Cosecant"), ("cot", "cot", "Cotangent"), ("ln", "ln", "Natural log"), ("log", "log", "Log base 10"), ("logₐ", "logb", "Log with a base"), ("exp", "exp", "Exponential"), ("sinh", "sinh", "Hyperbolic sine"), ("cosh", "cosh", "Hyperbolic cosine"), ("tanh", "tanh", "Hyperbolic tangent"), ("nCr", "binom", "Combinations"), ("P( )", "P(", "Probability")]),
        ("Calculus", [("∫ᵇₐ", "int", "Integral with limits"), ("∫", "intind", "Integral without limits"), ("d/dx", "diff", "First derivative"), ("dⁿ/dxⁿ", "diffn", "Higher derivative"), ("Σ", "sum", "Sum"), ("∏", "prod", "Product"), ("lim", "lim", "Limit"), ("→a", "vec", "Vector arrow"), ("â", "hat", "Unit vector"), ("x̄", "bar", "Mean"), ("ẋ", "dot", "Rate of change"), ("δ", "δ", "Small change"), ("Δ", "Δ", "Change in")]),
        ("Greek", "αβγδεηθλμρστφψωΔΣΦΩ".Select(c => (c.ToString(), c.ToString(), LinearParser.Tokens.First(t => t.Value == c.ToString()).Key)).ToArray()),
        ("Units", new[] { ("m s⁻¹", "m s^(-1)"), ("m s⁻²", "m s^(-2)"), ("kg", "k g"), ("N", "N"), ("J", "J"), ("W", "W"), ("Pa", "P a"), ("V", "V"), ("A", "A"), ("Ω", "Ω"), ("C", "C"), ("Hz", "H z"), ("K", "K"), ("eV", "e V"), ("T", "T"), ("Wb", "W b"), ("F", "F"), ("mol", "m o l"), ("N m", "N m"), ("kg m⁻³", "k g m^(-3)"), ("rad s⁻¹", "r a d s^(-1)") }.Select(u => (u.Item1, u.Item2, "Unit")).ToArray())
    ];

    public MathsPanel()
    {
        var tabs = new TabControl { Padding = new Thickness(6) }; foreach (var (t, keys) in Sets) { var w = new WrapPanel(); foreach (var (show, key, tip) in keys) { var b = new Button { Content = show, ToolTip = tip, Focusable = false, MinWidth = 46 }.Named(tip); b.SetResourceReference(StyleProperty, "Key"); b.Click += (_, _) => Send(key); w.Children.Add(b); } tabs.Items.Add(new TabItem { Header = t, Content = w }); }
        _out = new TextBox { IsReadOnly = true, FontSize = 18, BorderThickness = new Thickness(0), Text = "", Background = System.Windows.Media.Brushes.Transparent }.Named("Calculator result").Res(ForegroundProperty, "Ink"); _out.SetResourceReference(StyleProperty, "PlainBox");
        var deg = new RadioButton { Content = "Degrees", IsChecked = true, GroupName = "a" + GetHashCode() }; var rad = new RadioButton { Content = "Radians", GroupName = "a" + GetHashCode() }; foreach (var r in new[] { deg, rad }) r.SetResourceReference(StyleProperty, "Segment"); deg.Checked += (_, _) => _mode = AngleMode.Degrees; rad.Checked += (_, _) => _mode = AngleMode.Radians;
        var pad = new System.Windows.Controls.Primitives.UniformGrid { Columns = 6 }; foreach (var k in new[] { "7", "8", "9", "÷", "(", ")", "4", "5", "6", "×", "sqrt", "sq", "1", "2", "3", "−", "sup", "frac", "0", ".", "x10", "+", "Ans", "⌫" }) { var b = new Button { Content = k switch { "sqrt" => "√", "sq" => "x²", "sup" => "xⁿ", "frac" => "a/b", "x10" => "×10ⁿ", _ => k }, Focusable = false }.Named(k); b.SetResourceReference(StyleProperty, "Key"); b.Click += (_, _) => Calc(k); pad.Children.Add(b); }
        _calcBox = Ui.Col(8, Ui.Row(0, deg, rad), _calc, _out, pad, Ui.Row(8, Ui.Button("Work out", Run, "Primary", "Enter"), Ui.Button("Copy to answer", Insert), Ui.Button("Clear", () => { _calc.Model.SelectAll(); _calc.Model.Backspace(); _out.Text = ""; })));
        _calc.PreviewKeyDown += (_, e) => { if (e.Key == Key.Enter) { Run(); e.Handled = true; } }; _no.Visibility = Visibility.Collapsed; var h1 = Ui.Text("Maths keyboard", 14, bold: true); var h2 = Ui.Text("Calculator", 14, bold: true); h2.Margin = new Thickness(0, 10, 0, 0); var line = Ui.Row(8, Ui.Button("Edit as text", EditText, tip: "Edit the answer in linear form, such as (x+1)/(x-2)"), Ui.Button("Maths / writing", () => { if (Target() is { } m) { if (m.Model.Line.IsMaths) m.Model.SetLineMode(false); else if (m.Model.InMaths) m.Model.ToggleInlineMaths(); else m.Model.SetLineMode(true); m.Focus(); } }, tip: "Switch this line between maths and writing"));
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Ui.Col(8, h1, tabs, line, h2, _no, _calcBox), Padding = new Thickness(14) };
    }
    void Allow(bool ok) { _calcBox.Visibility = ok ? Visibility.Visible : Visibility.Collapsed; _no.Visibility = ok ? Visibility.Collapsed : Visibility.Visible; }
    MathEditor? Target() { if (MathEditor.Active is { } a && a != _calc && a.IsEnabled) _target = a; return _target is { IsLoaded: true, IsEnabled: true } ? _target : null; }
    void Send(string k) { var m = _calc.IsKeyboardFocused ? _calc : Target(); if (m == null) { _out.Text = "Click in an answer box first."; return; } m.Model.Insert(k); if (!m.IsKeyboardFocused) m.Focus(); }
    void Calc(string k) { Target(); if (k == "⌫") _calc.Model.Backspace(); else if (k == "Ans") { if (_ans is { } a) _calc.Model.PasteText(Calculator.Format(a)); } else _calc.Model.Insert(k); }
    public void Run() { Target(); _calc.Commit(); try { _ans = Calculator.Eval(_calc.Model.ToLinear(), _mode); _out.Text = "= " + Calculator.Format(_ans.Value).Replace("*10^(", " × 10^").Replace(")", ""); } catch (CalcException e) { _out.Text = e.Message; } }
    void Insert() { if (_ans is { } a && Target() is { } m) { m.Model.PasteText(Calculator.Format(a)); m.Focus(); } }
    void EditText()
    {
        if (Target() is not { } m) return; var t = new TextBox { Text = MathSerializer.ToLinear(m.Model.Line.Row).Replace("⟦", "$").Replace("⟧", "$"), FontSize = 16, MinWidth = 460, FontFamily = new System.Windows.Media.FontFamily("Cascadia Mono, Consolas") }.Named("Expression as text"); var w = new Window { Title = "Edit as text", SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = Window.GetWindow(this), ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false }.Res(BackgroundProperty, "Page"); var ok = Ui.Button("Use this", () => w.DialogResult = true, "Primary"); ok.IsDefault = true; var c = Ui.Col(12, Ui.Text("Edit this line in linear form."), t, Ui.Row(8, ok, Ui.Button("Cancel", w.Close))); c.Margin = new Thickness(18); w.Content = c; w.Loaded += (_, _) => t.Focus();
        if (w.ShowDialog() == true) { m.Model.End(); m.Model.Home(); m.Model.End(true); while (m.Model.Row.Owner != null) m.Model.Right(); m.Model.MoveTo(m.Model.Line.Row, 0); m.Model.MoveTo(m.Model.Line.Row, m.Model.Line.Row.Items.Count, true); if (m.Model.HasSelection) m.Model.Backspace(); m.Model.PasteText(t.Text); m.Focus(); }
    }
}
