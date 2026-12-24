using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
namespace Revision.App.Controls;

/// <summary>Copies a password box into its view model without keeping it in a dependency property.</summary>
public static class Secret
{
    public static readonly DependencyProperty NameProperty = DependencyProperty.RegisterAttached("Name", typeof(string), typeof(Secret), new PropertyMetadata(null, (d, e) => { if (d is PasswordBox p) p.PasswordChanged += (_, _) => Set(p, p.Password); else if (d is TextBox t) t.TextChanged += (_, _) => Set(t, t.Text); }));
    static void Set(FrameworkElement f, string v) { if (f.IsVisible && f.DataContext is { } vm) vm.GetType().GetProperty(GetName(f))?.SetValue(vm, v); }
    public static string GetName(DependencyObject d) => (string)d.GetValue(NameProperty); public static void SetName(DependencyObject d, string v) => d.SetValue(NameProperty, v);
}
/// <summary>Password entry with a show/hide button.</summary>
public sealed class PasswordField : DockPanel
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(nameof(Target), typeof(string), typeof(PasswordField), new PropertyMetadata("Password", (d, _) => ((PasswordField)d).Wire())); public string Target { get => (string)GetValue(TargetProperty); set => SetValue(TargetProperty, value); } public string Label { get; set; } = "Password"; readonly PasswordBox _p = new() { FontSize = 15, MinHeight = 34 }; readonly TextBox _t = new() { FontSize = 15, MinHeight = 34, Visibility = Visibility.Collapsed }; bool _wired;
    public PasswordField() { var b = new Button { Content = "Show", MinWidth = 62, Margin = new Thickness(6, 0, 0, 0) }; b.SetResourceReference(StyleProperty, "Quiet"); SetDock(b, Dock.Right); Children.Add(b); var g = new Grid(); g.Children.Add(_p); g.Children.Add(_t); Children.Add(g); b.Click += (_, _) => { bool show = _t.Visibility != Visibility.Visible; if (show) _t.Text = _p.Password; else _p.Password = _t.Text; _t.Visibility = show ? Visibility.Visible : Visibility.Collapsed; _p.Visibility = show ? Visibility.Collapsed : Visibility.Visible; b.Content = show ? "Hide" : "Show"; }; Loaded += (_, _) => { Wire(); _p.Named(Label); _t.Named(Label); b.Named("Show or hide " + Label.ToLowerInvariant()); }; }
    void Wire() { if (_wired) return; _wired = true; Loaded += (_, _) => { if (Secret.GetName(_p) == null) { Secret.SetName(_p, Target); Secret.SetName(_t, Target); } }; }
}
public sealed class Show : IValueConverter
{
    public object Convert(object? v, Type t, object? p, CultureInfo c) { bool on = v switch { null => false, bool b => b, string s => p is string q && q.Trim('!') != "" ? s == q.Trim('!') : s != "", int i => i > 0, Enum e when p is string q => q.Trim('!').Split(',').Contains(e.ToString()), System.Collections.ICollection x => x.Count > 0, _ => true }; if (p is string z && z.StartsWith('!')) on = !on; return on ? Visibility.Visible : Visibility.Collapsed; }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
public sealed class Tone : IValueConverter { public object? Convert(object? v, Type t, object? p, CultureInfo c) => Application.Current.TryFindResource(v as string ?? "Ink"); public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException(); }
public sealed class Not : IValueConverter { public object Convert(object? v, Type t, object? p, CultureInfo c) => v is not true; public object ConvertBack(object v, Type t, object p, CultureInfo c) => v is not true; }
/// <summary>Shows a saved answer read-only.</summary>
public sealed class AnswerView : ContentControl { public static readonly DependencyProperty JsonProperty = DependencyProperty.Register(nameof(Json), typeof(string), typeof(AnswerView), new PropertyMetadata(null, (d, e) => ((AnswerView)d).Content = e.NewValue is string { Length: > 0 } j ? new MathView { DocumentJson = j } : null)); public string? Json { get => (string?)GetValue(JsonProperty); set => SetValue(JsonProperty, value); } }
public sealed class Blocks : ContentControl { public static readonly DependencyProperty QuestionProperty = DependencyProperty.Register(nameof(Question), typeof(ViewModels.QuestionVM), typeof(Blocks), new PropertyMetadata(null, (d, e) => ((Blocks)d).Content = e.NewValue is ViewModels.QuestionVM { SplitStimulus: true } q ? BlockView.Build(q.Question.Stimulus, q.Asset) : null)); public ViewModels.QuestionVM? Question { get => (ViewModels.QuestionVM?)GetValue(QuestionProperty); set => SetValue(QuestionProperty, value); } }
