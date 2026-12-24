using Revision.Services;
using Velopack;
using Velopack.Sources;
namespace Revision.App;

/// <summary>Checks GitHub Releases, or a local feed for testing. Velopack verifies package hashes before applying.</summary>
public sealed class Updater(AppConfig c)
{
    UpdateManager? _m; UpdateInfo? _info; bool _ready;
    UpdateManager? M { get { if (_m == null) try { var feed = Environment.GetEnvironmentVariable("REVISE_UPDATE_FEED") is { Length: > 0 } e ? e : c.UpdateFeedPath; if (!string.IsNullOrEmpty(feed)) _m = new UpdateManager(feed); else if (c.UpdateRepository != "") _m = new UpdateManager(new GithubSource(c.UpdateRepository, null, false)); } catch (Exception x) when (x is InvalidOperationException or ArgumentException) { return null; } return _m; } }
    public bool Installed => M?.IsInstalled == true;
    public string Version => M?.CurrentVersion?.ToString() ?? typeof(Updater).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public string? NewVersion => _info?.TargetFullRelease.Version.ToString();
    public string Notes => _info?.TargetFullRelease.NotesMarkdown ?? "";
    public bool Ready => _ready;
    public async Task<bool> Check() { if (!Installed) return false; _info = await M!.CheckForUpdatesAsync(); return _info != null; }
    public async Task Download(Action<int> progress, CancellationToken ct) { if (_info == null) return; await M!.DownloadUpdatesAsync(_info, progress, ct); _ready = true; }
    public void ApplyAndRestart() { if (_info != null && _ready) M!.ApplyUpdatesAndRestart(_info); }
}
