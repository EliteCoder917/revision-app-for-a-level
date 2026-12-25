using System.IO;
using System.Net.Http;
using System.Windows;
using Revision.Core.Ai;
using Revision.Core.Content;
using Revision.Data;
using Revision.Services;
using Velopack;
namespace Revision.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        VelopackApp.Build().Run(); // handles install, update and uninstall hooks before any window opens
        using var one = new Mutex(true, "Revise-" + PackFile.Hash(System.Text.Encoding.UTF8.GetBytes(AppPaths.Data.ToLowerInvariant()))[..16], out bool first); if (!first) { MessageBox.Show("Revise is already open.", "Revise"); return; }
        var app = new App(); app.Run();
    }
}

public sealed class App : Application
{
    public static Services Svc { get; private set; } = null!;
    /// <summary>Set by UI tests, which open their own window and data folder.</summary>
    public static bool HostedByTests { get; set; }
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e); if (HostedByTests) return; AddTheme();
        DispatcherUnhandledException += (_, x) => { Log(x.Exception); MessageBox.Show("Something went wrong, but your saved work is safe.\n\n" + x.Exception.Message, Svc?.Config.AppName ?? "Revise"); x.Handled = true; };
        try { Svc = new Services(AppConfig.Load(AppContext.BaseDirectory), AppPaths.Data); } catch (Exception x) { Log(x); MessageBox.Show("The app couldn't open your saved work.\n\n" + x.Message, "Revise"); Shutdown(1); return; }
        Theme.Apply(Svc.Store.Setting("app", "theme") ?? "system"); Svc.Start(); MainWindow = new MainWindow(new ViewModels.ShellVM(Svc)); MainWindow.Show();
    }
    public void AddTheme() { Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Revise;component/Themes/Light.xaml", UriKind.Relative) }); Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Revise;component/Themes/Controls.xaml", UriKind.Relative) }); Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/Revise;component/Views/Templates.xaml", UriKind.Relative) }); }
    protected override void OnExit(ExitEventArgs e) { Svc?.Dispose(); base.OnExit(e); }
    /// <summary>Error types and stack traces only; never answers, emails, codes or tokens.</summary>
    public static void Log(Exception x) { try { Directory.CreateDirectory(AppPaths.Data); File.AppendAllText(Path.Combine(AppPaths.Data, "errors.log"), $"{DateTime.UtcNow:u} {x.GetType().Name}\n{x.StackTrace}\n"); } catch (IOException) { } }
}

public static class Theme
{
    public static bool IsDark { get; private set; }
    public static void Apply(string mode)
    {
        bool dark = mode == "dark" || mode == "system" && Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0; IsDark = dark; var a = Application.Current; if (SystemParameters.HighContrast) mode = "system";
#pragma warning disable WPF0001
        a.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        var d = a.Resources.MergedDictionaries; var old = d.First(x => x.Source?.OriginalString is "/Revise;component/Themes/Light.xaml" or "/Revise;component/Themes/Dark.xaml"); d[d.IndexOf(old)] = new ResourceDictionary { Source = new Uri($"/Revise;component/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative) };
        foreach (var t in new[] { "Themes/Controls", "Views/Templates" }) if (d.FirstOrDefault(x => x.Source?.OriginalString == $"/Revise;component/{t}.xaml") is { } own && d.IndexOf(own) != d.Count - 1) { d.Remove(own); d.Add(own); } // keep app styles above the system theme
    }
}

/// <summary>Everything the view models share.</summary>
public sealed class Services : IDisposable
{
    public AppConfig Config { get; } public string DataDir { get; } public Store Store { get; } public MarkingService Marking { get; } public CloudClient Cloud { get; } public Updater Updates { get; } public HttpClient Http { get; } = new() { Timeout = Timeout.InfiniteTimeSpan }; readonly GatewayProvider _gate; readonly ICredentialStore _creds;
    public Profile? Profile { get; set; }
    public Services(AppConfig c, string dir, ICredentialStore? creds = null, HttpClient? http = null)
    { Config = c; DataDir = dir; if (http != null) Http = http; Store = new Store(new Database(Path.Combine(dir, "revise.db"))); _creds = creds ?? new WindowsCredentials("Revise"); Cloud = new CloudClient(Http, c, _creds); _gate = new GatewayProvider(Http, c, Cloud.Token); Marking = new MarkingService(Store, Provider); Updates = new Updater(c); }
    public void Start() { Install([Path.Combine(AppContext.BaseDirectory, "packs")]); Marking.Start(); Task.Run(() => { try { if (Install(Library()).Any(l => l.Contains("added"))) PacksChanged?.Invoke(); } catch (ObjectDisposedException) { } }); }
    /// <summary>Raised when packs from a watched folder finish installing in the background.</summary>
    public event Action? PacksChanged;
    List<string> Library() { var d = new List<string>(Config.LibraryFolders); if (Store.Setting("app", "library") is { Length: > 0 } l) d.AddRange(l.Split('|')); return d; }

    /// <summary>The provider chosen in Settings: off, Gemini with the user's own key, a model on this PC, or the group's server.</summary>
    public IAiProvider? Provider() => (Store.Setting("app", "ai-mode") ?? "off") switch
    {
        "local" => new OpenAiCompatibleProvider(Http, Uri.TryCreate(Store.Setting("app", "ai-url") ?? "http://localhost:11434/v1", UriKind.Absolute, out var u) ? u : null, Store.Setting("app", "ai-model") ?? "", timeout: TimeSpan.FromSeconds(int.TryParse(Store.Setting("app", "ai-timeout"), out var s) ? Math.Clamp(s, 10, 900) : 180)),
        "gemini" => new GeminiProvider(Http, GeminiKey, Store.Setting("app", "gemini-model") is { Length: > 0 } g ? g : GeminiProvider.DefaultModel),
        "group" when Cloud.Current != null => Group(), _ => null
    };
    /// <summary>Spending credit is this person's own choice, remembered on this PC.</summary>
    public bool SpendCredit { get => Profile is { } p && Store.Setting(p.Id, "use-credit") == "1"; set { if (Profile is { } p) Store.SetSetting(p.Id, "use-credit", value ? "1" : "0"); } }
    GatewayProvider Group() { _gate.SpendCredit = SpendCredit; return _gate; }
    /// <summary>Kept in Windows Credential Manager, never in the database, backups, sync or logs.</summary>
    public string? GeminiKey { get => _creds.Read("gemini-key"); set { if (string.IsNullOrWhiteSpace(value)) _creds.Delete("gemini-key"); else _creds.Write("gemini-key", value.Trim()); } }

    /// <summary>Checks the sample packs and every watched folder.</summary>
    public List<string> InstallBundled() => Install([Path.Combine(AppContext.BaseDirectory, "packs"), .. Library()]);
    List<string> Install(List<string> dirs)
    {
        var log = new List<string>(); foreach (var f in dirs.Where(Directory.Exists).SelectMany(d => Directory.GetFiles(d, "*.revpack")).Order()) try { if (Install(f) is { } r) log.Add($"{r.Title}: {r.Added} added, {r.Updated} updated"); } catch (Exception e) when (e is PackException or IOException) { log.Add($"{Path.GetFileName(f)}: {e.Message}"); }
        return log;
    }
    /// <summary>Installs a pack if it's new or changed. Returns null when it's already up to date.</summary>
    public ImportSummary? Install(string file)
    { var sha = PackFile.Hash(File.ReadAllBytes(file)); if (Store.Setting("pack-files", Path.GetFileName(file)) == sha && Store.Packs().Any(p => Store.PackSha(p.Id) == sha)) return null; var p = PackFile.Read(file); if (Store.PackSha(p.Id) == sha) return null; var r = Store.Import(p, sha); Store.SetSetting("pack-files", Path.GetFileName(file), sha); return r; }
    public void Dispose() { Marking.DisposeAsync().AsTask().Wait(2000); Store.Dispose(); }
}
