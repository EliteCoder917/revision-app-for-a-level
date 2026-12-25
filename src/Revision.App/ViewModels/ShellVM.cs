using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Revision.Data;
using Revision.Services;
namespace Revision.App.ViewModels;

public abstract partial class PageVM(ShellVM shell) : ObservableObject
{
    public ShellVM Shell { get; } = shell; public Services S => Shell.S; public Store St => Shell.S.Store; public string Pid => S.Profile!.Id;
    [ObservableProperty] public partial string Title { get; set; } = "";
    [ObservableProperty] public partial string? Message { get; set; }
    public virtual void Load() { }
    /// <summary>Called before leaving; saves anything pending.</summary>
    public virtual void Leave() { }
}
public sealed partial class NavItem(string name, Func<PageVM> make, bool course) : ObservableObject { public string Name { get; } = name; public Func<PageVM> Make { get; } = make; public bool NeedsCourse { get; } = course; [ObservableProperty] public partial string Label { get; set; } = name; [ObservableProperty] public partial bool Selected { get; set; } }

public sealed partial class ShellVM : ObservableObject
{
    public Services S { get; } public string AppName => S.Config.AppName; readonly DispatcherTimer _sync; bool _syncing; int _failures;
    [ObservableProperty] public partial object? Page { get; set; }
    [ObservableProperty] public partial bool SignedIn { get; set; }
    [ObservableProperty] public partial bool NavOpen { get; set; } = true;
    [ObservableProperty] public partial bool Focused { get; set; }
    [ObservableProperty] public partial string ProfileName { get; set; } = "";
    [ObservableProperty] public partial string SyncText { get; set; } = "";
    [ObservableProperty] public partial StudentCourse? Course { get; set; }
    [ObservableProperty] public partial string? UpdateText { get; set; }
    [ObservableProperty] public partial string UpdateNotes { get; set; } = "";
    [ObservableProperty] public partial bool UpdateReady { get; set; }
    [ObservableProperty] public partial bool UpdateBusy { get; set; }
    [ObservableProperty] public partial int UpdateProgress { get; set; }
    public ObservableCollection<StudentCourse> Courses { get; } = []; public ObservableCollection<NavItem> Nav { get; } readonly Stack<PageVM> _back = new(); CancellationTokenSource? _dl;

    public ShellVM(Services s)
    {
        S = s; Nav = [new("Home", () => new DashboardVM(this), false), new("Topics", () => new TopicsVM(this), true), new("Past papers", () => new PapersVM(this), true), new("Original papers", () => new OriginalsVM(this), true), new("Custom practice", () => new PracticeVM(this), true), new("Generate questions", () => new GenerateVM(this), true), new("Mistakes", () => new ListPageVM(this, ListKind.Mistakes), true), new("Bookmarks", () => new ListPageVM(this, ListKind.Bookmarks), true), new("Analytics", () => new AnalyticsVM(this), true), new("History", () => new HistoryVM(this), true), new("Subjects", () => new CoursesVM(this), false), new("Resources", () => new ResourcesVM(this), false), new("Account", () => new AccountVM(this), false), new("Settings", () => new SettingsVM(this), false)];
        s.PacksChanged += () => Ui(() => { if (S.Profile == null) return; RefreshCourses(); if (Page is DashboardVM or TopicsVM or PapersVM or CoursesVM or ResourcesVM) ((PageVM)Page).Load(); }); s.Cloud.SignedOut += () => Ui(() => SyncText = S.Profile?.CloudUser != null ? "Logged out. Saved on this PC." : ""); _sync = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(20) }; _sync.Tick += async (_, _) => await SyncNow(false); Page = new WelcomeVM(this);
    }
    public static void Ui(Action a) { var d = Application.Current?.Dispatcher; if (d == null || d.CheckAccess()) a(); else d.BeginInvoke(a); }

    public async Task Startup()
    {
        try { if (await S.Cloud.Restore() is { } a && S.Store.ProfileForCloud(a.UserId) is { } p) SignIn(p); } catch (AuthException e) { if (Page is WelcomeVM w) w.Message = e.Message; }
        if (S.Profile == null && S.Store.Setting("app", "last-profile") is { } last && S.Store.Profiles().FirstOrDefault(p => p.Id == last && p.CloudUser == null) is { } q && S.Store.Profiles().Count == 1) SignIn(q);
        _ = CheckUpdates(true);
    }
    public void SignIn(Profile p)
    {
        S.Profile = p; ProfileName = p.Name; S.Store.SetSetting("app", "last-profile", p.Id); SignedIn = true; SyncText = p.CloudUser == null ? "Saved on this PC" : "Syncing…"; ShowAdmin(false); _ = CheckRole(); RefreshCourses(); if (Courses.Count == 0) Go(new CoursesVM(this) { FirstRun = true }); else Open("Home"); _sync.Start(); _ = SyncNow(true);
    }
    public void RefreshCourses() { var keep = Course?.Id ?? S.Store.Setting(S.Profile!.Id, "course"); Courses.Clear(); foreach (var c in S.Store.Courses(S.Profile!.Id)) Courses.Add(c); Course = Courses.FirstOrDefault(c => c.Id == keep) ?? Courses.FirstOrDefault(); }
    partial void OnCourseChanged(StudentCourse? value) { if (value == null || S.Profile == null) return; S.Store.SetSetting(S.Profile.Id, "course", value.Id); if (Page is PageVM p and not (WelcomeVM or SessionVM or CoursesVM)) p.Load(); }
    /// <summary>The Admin page is only listed for the owner, and the server checks again on every request.</summary>
    public void ShowAdmin(bool on, int waiting = 0)
    {
        var n = Nav.FirstOrDefault(x => x.Name == "Admin"); if (!on) { if (n != null) Nav.Remove(n); return; }
        if (n == null) Nav.Insert(Nav.IndexOf(Nav.First(x => x.Name == "Account")), n = new("Admin", () => new AdminVM(this), false)); n.Label = waiting > 0 ? $"Admin ({waiting} waiting)" : "Admin";
    }
    async Task CheckRole() { var p = S.Profile; if (p?.CloudUser == null || S.Cloud.Current?.UserId != p.CloudUser) return; try { var u = await S.Cloud.Usage(); if (S.Profile?.Id == p.Id) ShowAdmin(u.Role == "owner", u.Waiting); } catch (AuthException) { } }
    public void SwitchProfile() { ShowAdmin(false); (Page as PageVM)?.Leave(); _sync.Stop(); S.Profile = null; SignedIn = false; Course = null; Courses.Clear(); _back.Clear(); Focused = false; Page = new WelcomeVM(this); }

    public void Open(string name) { var n = Nav.First(x => x.Name == name); if (n.NeedsCourse && Course == null) { Open("Subjects"); return; } _back.Clear(); foreach (var x in Nav) x.Selected = x == n; Show(n.Make()); }
    [RelayCommand] void Navigate(NavItem n) => Open(n.Name);
    public void Go(PageVM p) { if (Page is PageVM old and not WelcomeVM) _back.Push(old); Show(p); }
    [RelayCommand] public void Back() { if (_back.Count > 0) Show(_back.Pop()); else Open("Home"); }
    void Show(PageVM p) { (Page as PageVM)?.Leave(); Focused = p is SessionVM; p.Load(); Page = p; OnPropertyChanged(nameof(CanGoBack)); }
    public bool CanGoBack => _back.Count > 0;
    [RelayCommand] void ToggleNav() => NavOpen = !NavOpen;

    [RelayCommand] async Task Sync() { await SyncNow(true); await CheckRole(); }
    public async Task SyncNow(bool force)
    {
        if (_syncing || S.Profile is not { CloudUser: { } u } p || S.Cloud.Current?.UserId != u) return; if (!force && S.Store.PendingSync(p.Id) == 0 && DateTime.UtcNow.Second > 20) return; if (!force && _failures > 0 && Random.Shared.Next(1 << Math.Min(_failures, 5)) != 0) return; _syncing = true;
        try { var (down, _) = await Task.Run(() => S.Cloud.Sync(S.Store, p.Id)); _failures = 0; if (S.Profile?.Id != p.Id) return; SyncText = "All changes synced"; if (down > 0) { RefreshCourses(); if (Page is DashboardVM d) d.Load(); } }
        catch (AuthException e) { _failures++; int n = S.Store.PendingSync(p.Id); SyncText = e.Error == AuthError.Offline ? $"Offline. {n} change{(n == 1 ? "" : "s")} waiting" : e.Message; } finally { _syncing = false; }
    }

    public async Task<string> CheckUpdates(bool quiet)
    {
        if (!S.Updates.Installed) return "Automatic updates work in the installed version. The portable version needs a new download."; try { if (!await S.Updates.Check()) return "You have the latest version."; if (quiet && S.Store.Setting("app", "skip-update") == S.Updates.NewVersion) return ""; UpdateText = $"Version {S.Updates.NewVersion} is available"; UpdateNotes = S.Updates.Notes; return UpdateText; }
        catch (Exception e) { App.Log(e); return "Couldn't check for updates. Try again when you're online."; }
    }
    [RelayCommand] async Task GetUpdate()
    {
        if (UpdateReady) { if (Page is SessionVM { Session.IsMock: true, Session.State: SessionState.Active }) { UpdateText = "Finish your mock first. The update will wait."; return; } (Page as PageVM)?.Leave(); S.Store.Db.Backup("before-update"); S.Updates.ApplyAndRestart(); return; }
        UpdateBusy = true; _dl = new(); try { await S.Updates.Download(p => Ui(() => UpdateProgress = p), _dl.Token); UpdateReady = true; UpdateText = $"Version {S.Updates.NewVersion} is ready"; } catch (OperationCanceledException) { UpdateText = "Download stopped. You can start it again."; } catch (Exception e) { App.Log(e); UpdateText = "The download failed. Your current version still works, and you can try again."; } finally { UpdateBusy = false; }
    }
    [RelayCommand] void LaterUpdate() { _dl?.Cancel(); S.Store.SetSetting("app", "skip-update", S.Updates.NewVersion); UpdateText = null; }
}
