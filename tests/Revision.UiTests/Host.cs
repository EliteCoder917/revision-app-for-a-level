using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Revision.App;
using AppSvc = Revision.App.Services;
using Revision.App.Controls;
using Revision.App.ViewModels;
using Revision.Services;
[assembly: CollectionBehavior(DisableTestParallelization = true)]
namespace Revision.UiTests;

/// <summary>Runs the real window on its own UI thread, off screen, and drives real controls.</summary>
static class Host
{
    static Dispatcher? _d; public static readonly string Shots = Path.Combine(Root(), "artifacts", "screens"); static string Root() { var d = AppContext.BaseDirectory; while (!File.Exists(Path.Combine(d, "Revision.slnx"))) d = Path.GetDirectoryName(d)!; return d; }
    static Dispatcher D { get { if (_d != null) return _d; var ready = new ManualResetEventSlim(); var t = new Thread(() => { Revision.App.App.HostedByTests = true; var a = new Revision.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown }; a.AddTheme(); Theme.Apply("light"); _d = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }); t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start(); ready.Wait(); return _d!; } }
    public static void Run(Action a) { Exception? x = null; D.Invoke(() => { try { a(); } catch (Exception e) { x = e; } }); if (x != null) throw new Xunit.Sdk.XunitException(x.ToString()); }
    public static string TempDir() { var d = Path.Combine(Path.GetTempPath(), "revise-ui", Guid.NewGuid().ToString("n")); Directory.CreateDirectory(d); return d; }
    public static (AppSvc s, MainWindow w, ShellVM vm) Open(string dir, double width = 1240, double height = 800, AppConfig? c = null, System.Net.Http.HttpClient? http = null)
    { var s = new AppSvc(c ?? new AppConfig(), dir, new MemoryCredentials(), http); s.InstallBundled(); s.Marking.Start(); var vm = new ShellVM(s); var w = new MainWindow(vm) { Width = width, Height = height, WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = 0, ShowInTaskbar = false, ShowActivated = true }; w.Show(); w.Left = -4000; w.Width = width; w.Height = height; Pump(); return (s, w, vm); }
    public static void Close(AppSvc s, MainWindow w) { w.Close(); Pump(); s.Dispose(); }
    public static void Pump(int ms = 0) { var until = DateTime.UtcNow.AddMilliseconds(ms); do { var f = new DispatcherFrame(); Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => f.Continue = false); Dispatcher.PushFrame(f); if (ms > 0) Thread.Sleep(5); } while (DateTime.UtcNow < until); }
    public static void Shot(FrameworkElement w, string name, double scale = 1) { Pump(30); Directory.CreateDirectory(Shots); var c = (FrameworkElement)(w is Window x ? x.Content : w); var b = new RenderTargetBitmap((int)(c.ActualWidth * scale), (int)(c.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); var v = new DrawingVisual(); using (var dc = v.RenderOpen()) { dc.DrawRectangle((Brush)Application.Current.FindResource("Page"), null, new Rect(0, 0, c.ActualWidth, c.ActualHeight)); dc.DrawRectangle(new VisualBrush(c) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, c.ActualWidth, c.ActualHeight) }, null, new Rect(0, 0, c.ActualWidth, c.ActualHeight)); } b.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(Path.Combine(Shots, name + ".png")); e.Save(f); }

    public static IEnumerable<T> All<T>(DependencyObject r) where T : DependencyObject { int n = r is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(r) : 0; for (int i = 0; i < n; i++) { var c = VisualTreeHelper.GetChild(r, i); if (c is T t) yield return t; foreach (var x in All<T>(c)) yield return x; } }
    public static T Id<T>(DependencyObject r, string id) where T : FrameworkElement => All<T>(r).First(e => AutomationProperties.GetAutomationId(e) == id && e.IsVisible);
    public static string Texts(DependencyObject r) => string.Join("\n", All<TextBlock>(r).Where(t => t.IsVisible).Select(t => new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text));
    public static void Click(ButtonBase b) { Assert.True(b.IsEnabled, $"{b.Content} is disabled"); if (b is ToggleButton t) { t.IsChecked = b is RadioButton || t.IsChecked != true; if (b is not RadioButton) b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); else if (b.Command != null) b.Command.Execute(b.CommandParameter); } else { b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); if (b.Command?.CanExecute(b.CommandParameter) == true) b.Command.Execute(b.CommandParameter); } Pump(); }
    public static ButtonBase Btn(DependencyObject r, string text) => All<ButtonBase>(r).First(b => b.IsVisible && (b.Content as string == text || All<TextBlock>(b).Any(t => t.Text == text)));
    /// <summary>Sends characters through WPF's text input route, exactly as the keyboard does.</summary>
    public static void Type(UIElement e, string s) { foreach (var ch in s) e.RaiseEvent(new TextCompositionEventArgs(InputManager.Current.PrimaryKeyboardDevice, new TextComposition(InputManager.Current, e, ch.ToString())) { RoutedEvent = UIElement.TextInputEvent }); Pump(); }
    public static void Key(UIElement e, Key k) { e.RaiseEvent(new KeyEventArgs(InputManager.Current.PrimaryKeyboardDevice, PresentationSource.FromVisual(e)!, 0, k) { RoutedEvent = UIElement.KeyDownEvent }); Pump(); }
}
