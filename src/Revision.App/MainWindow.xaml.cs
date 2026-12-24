using System.Windows;
using System.Windows.Input;
using Revision.App.ViewModels;
namespace Revision.App;

public partial class MainWindow : Window
{
    readonly ShellVM _s;
    public MainWindow(ShellVM s)
    {
        InitializeComponent(); DataContext = _s = s; Loaded += async (_, _) => { FitScreen(); Layout(); await s.Startup(); }; SizeChanged += (_, _) => Layout(); s.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(ShellVM.NavOpen) or nameof(ShellVM.SignedIn) or nameof(ShellVM.Focused)) Layout(); };
        Closing += (_, _) => (_s.Page as PageVM)?.Leave(); PreviewKeyDown += Keys;
    }
    void FitScreen() { var a = SystemParameters.WorkArea; if (Width > a.Width) Width = a.Width; if (Height > a.Height) Height = a.Height; if (Left < a.Left) Left = a.Left; if (Top < a.Top) Top = a.Top; }
    /// <summary>The menu folds away on narrow windows and while answering questions.</summary>
    void Layout() { bool nav = _s.SignedIn && _s.NavOpen && !_s.Focused && ActualWidth >= 900 || _s.SignedIn && _s.NavOpen && _narrow && !_s.Focused; Side.Visibility = nav ? Visibility.Visible : Visibility.Collapsed; TopBar.Visibility = _s.SignedIn && !_s.Focused ? Visibility.Visible : Visibility.Collapsed; }
    bool _narrow;
    void Keys(object o, KeyEventArgs e)
    {
        bool c = Keyboard.Modifiers == ModifierKeys.Control, a = Keyboard.Modifiers == ModifierKeys.Alt; var k = e.Key == Key.System ? e.SystemKey : e.Key; if (_s.Page is SessionVM q) { q.Touch(); var cmd = c && k == Key.Enter ? q.SubmitCommand : a && k == Key.Right ? q.NextCommand : a && k == Key.Left ? q.PreviousCommand : c && k == Key.D ? q.BookmarkCommand : c && k == Key.K ? q.ToolsCommand : (System.Windows.Input.ICommand?)null; if (cmd != null && q.Dialog == null) { if (cmd.CanExecute(null)) cmd.Execute(null); e.Handled = true; } return; }
        if (c && k == Key.B) { if (ActualWidth < 900 && !_narrow) { _narrow = true; _s.NavOpen = true; } else { _narrow = false; _s.NavOpen = !_s.NavOpen; } Layout(); e.Handled = true; } else if (a && k == Key.Left && _s.SignedIn) { _s.Back(); e.Handled = true; }
    }
    protected override void OnPreviewMouseMove(MouseEventArgs e) { if (_s.Page is SessionVM q) q.Touch(); base.OnPreviewMouseMove(e); }
}
