using Revision.Core.Content;
namespace Revision.Services;

/// <summary>Public client settings from appsettings.json. Never put a secret here: it ships with the app.</summary>
public sealed class AppConfig
{
    public string AppName { get; set; } = "Revise";
    public string SupabaseUrl { get; set; } = "";
    /// <summary>The publishable (anon) key. The service-role key must never be used here.</summary>
    public string SupabaseAnonKey { get; set; } = "";
    public string UpdateRepository { get; set; } = "";
    public string? UpdateFeedPath { get; set; }
    public List<string> LibraryFolders { get; set; } = [];
    /// <summary>A folder of original PDFs arranged as Subject\\Board\\Paper. Only set in a private build.</summary>
    public string? PapersFolder { get; set; }
    public bool CloudConfigured => Uri.TryCreate(SupabaseUrl, UriKind.Absolute, out _) && SupabaseAnonKey.Length > 20;
    public static AppConfig Load(string folder)
    {
        var c = new AppConfig(); foreach (var f in new[] { "appsettings.json", "appsettings.local.json" }) { var p = Path.Combine(folder, f); if (File.Exists(p)) c = Json.From<AppConfig>(File.ReadAllText(p)); }
        if (c.SupabaseAnonKey.Contains("service_role") || Role(c.SupabaseAnonKey) == "service_role" || c.SupabaseAnonKey.StartsWith("sb_secret_")) throw new InvalidOperationException("appsettings.json contains a secret Supabase key. Use the publishable (anon) key instead.");
        return c;
    }
    static string? Role(string jwt) { try { var p = jwt.Split('.'); if (p.Length != 3) return null; var b = p[1].Replace('-', '+').Replace('_', '/'); b = b.PadRight((b.Length + 3) / 4 * 4, '='); return System.Text.Json.Nodes.JsonNode.Parse(Convert.FromBase64String(b))?["role"]?.GetValue<string>(); } catch { return null; } }
}
public static class AppPaths { public static string Data => Environment.GetEnvironmentVariable("REVISE_DATA_DIR") is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReviseData"); public static string Database => Path.Combine(Data, "revise.db"); }
