using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Revision.Core.Content;
using Revision.Data;
namespace Revision.Services;

public enum AuthError { None, Invalid, NotVerified, BadCode, WeakPassword, RateLimited, Offline, NotConfigured, Other }
public sealed class AuthException(AuthError e, string m) : Exception(m) { public AuthError Error { get; } = e; }
public sealed class AuthSession { public string AccessToken { get; set; } = ""; public string RefreshToken { get; set; } = ""; public DateTime Expires { get; set; } public string UserId { get; set; } = ""; public string Email { get; set; } = ""; }
public sealed record UsageInfo(int Used, int Limit, int Credits, int CreditPence, DateTimeOffset? Reset, bool AiEnabled, bool TopUps, List<UsageLine> Lines, string Status = "active", string Role = "member");
public sealed record GroupMember(string UserId, string Email, string Role, string Status, int CreditPence = 0) { public string Access => Status switch { "pending" => "waiting for approval", "active" => "gets free AI requests", _ => Status }; public string Credit => CreditPence > 0 ? $"£{CreditPence / 100.0:0.00} credit" : ""; }
public sealed record GroupInfo(int Budget, bool AiEnabled, string Provider, List<GroupMember> Members);
public sealed record OnlinePack(string Id, string Version, string Title, string Path, string Sha, long Bytes, string Licence);
public sealed record UsageLine(DateTime At, string Operation, string Model, string Status, int Units, double Pence);

/// <summary>Supabase Auth, sync and usage over HTTPS. Tokens and passwords are never written to logs.</summary>
public sealed partial class CloudClient(HttpClient http, AppConfig cfg, ICredentialStore creds)
{
    const string Slot = "supabase"; AuthSession? _s; string? _recovery; readonly SemaphoreSlim _refresh = new(1); bool _remember;
    public bool Configured => cfg.CloudConfigured;
    public AuthSession? Current => _s;
    public event Action? SignedOut;
    string Base => cfg.SupabaseUrl.TrimEnd('/');

    public static string? CheckEmail(string e) => EmailRx().IsMatch(e.Trim()) ? null : "Enter a full email address, like name@example.com.";
    public static string? CheckPassword(string p) => p.Length < 10 ? "Use at least 10 characters." : p.All(char.IsLetter) || p.All(char.IsDigit) ? "Mix letters with numbers or symbols." : null;
    public static string Mask(string e) { int a = e.IndexOf('@'); return a <= 0 ? "your email" : e[0] + new string('•', Math.Max(2, Math.Min(6, a - 1))) + e[a..]; }
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]{2,}$")] private static partial Regex EmailRx();

    async Task<JsonNode?> Send(HttpMethod m, string path, object? body, string? token, CancellationToken ct, params (string, string)[] headers)
    {
        if (!Configured) throw new AuthException(AuthError.NotConfigured, "Accounts haven't been set up for this copy of the app. You can keep working offline.");
        using var r = new HttpRequestMessage(m, Base + path); r.Headers.Add("apikey", cfg.SupabaseAnonKey); if (token != null) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token); foreach (var (k, v) in headers) r.Headers.TryAddWithoutValidation(k, v); if (body != null) r.Content = JsonContent.Create(body, body.GetType(), options: Json.Options);
        HttpResponseMessage x; try { x = await http.SendAsync(r, ct); } catch (Exception e) when (e is HttpRequestException || e is TaskCanceledException && !ct.IsCancellationRequested) { throw new AuthException(AuthError.Offline, "You're offline. Your work is saved on this PC."); }
        using (x)
        {
            var t = await x.Content.ReadAsStringAsync(ct); JsonNode? j = null; try { if (t != "") j = JsonNode.Parse(t); } catch (System.Text.Json.JsonException) { }
            if (x.IsSuccessStatusCode) return j; var code = j is JsonObject ? (string?)j["error_code"] ?? (j["code"] as JsonValue)?.ToString() ?? "" : "";
            throw x.StatusCode == HttpStatusCode.TooManyRequests ? new AuthException(AuthError.RateLimited, "Too many tries. Wait a minute, then try again.") : code switch
            {
                "invalid_credentials" => new AuthException(AuthError.Invalid, "That email and password don't match."), "email_not_confirmed" => new AuthException(AuthError.NotVerified, "Verify your email first."),
                "otp_expired" or "otp_disabled" => new AuthException(AuthError.BadCode, "That code is wrong, has expired or was already used. Ask for a new one."), "weak_password" => new AuthException(AuthError.WeakPassword, "Choose a stronger password."), "same_password" => new AuthException(AuthError.WeakPassword, "Choose a password you haven't used before."),
                "user_already_exists" or "email_exists" => new AuthException(AuthError.Other, "If that address is new, check your email for a code. If you already have an account, log in."),
                _ => new AuthException(x.StatusCode == HttpStatusCode.Unauthorized ? AuthError.Invalid : AuthError.Other, x.StatusCode == HttpStatusCode.Unauthorized ? "Log in again to continue." : "The account service couldn't do that. Try again shortly.")
            };
        }
    }
    AuthSession Take(JsonNode? j) { if (j?["access_token"] == null) throw new AuthException(AuthError.Other, "The account service sent an unexpected reply."); return new AuthSession { AccessToken = (string)j["access_token"]!, RefreshToken = (string)j["refresh_token"]!, Expires = DateTime.UtcNow.AddSeconds((int?)j["expires_in"] ?? 3600), UserId = (string)j["user"]!["id"]!, Email = (string?)j["user"]!["email"] ?? "" }; }
    void Keep(AuthSession s) { _s = s; if (_remember) creds.Write(Slot, Json.To(s)); }

    /// <summary>Returns a session when the project doesn't ask new accounts to verify their email, or null when a code is on its way.</summary>
    public async Task<AuthSession?> SignUp(string email, string password, bool remember = false, CancellationToken ct = default)
    { var j = await Send(HttpMethod.Post, "/auth/v1/signup", new { email = email.Trim(), password }, null, ct); if (j?["access_token"] == null) return null; var s = Take(j); _remember = remember; if (!remember) creds.Delete(Slot); Keep(s); return s; }
    /// <summary>The server checks the code; only its reply signs the student in.</summary>
    public async Task<AuthSession> VerifyEmail(string email, string code, bool remember, CancellationToken ct = default) { var s = Take(await Send(HttpMethod.Post, "/auth/v1/verify", new { type = "signup", email = email.Trim(), token = code.Trim() }, null, ct)); _remember = remember; Keep(s); return s; }
    public Task Resend(string email, CancellationToken ct = default) => Send(HttpMethod.Post, "/auth/v1/resend", new { type = "signup", email = email.Trim() }, null, ct);
    public async Task<AuthSession> LogIn(string email, string password, bool remember, CancellationToken ct = default) { var s = Take(await Send(HttpMethod.Post, "/auth/v1/token?grant_type=password", new { email = email.Trim(), password }, null, ct)); _remember = remember; if (!remember) creds.Delete(Slot); Keep(s); return s; }
    /// <summary>Always reports the same outcome, so nobody can test which addresses have accounts.</summary>
    public async Task ForgotPassword(string email, CancellationToken ct = default) { try { await Send(HttpMethod.Post, "/auth/v1/recover", new { email = email.Trim() }, null, ct); } catch (AuthException e) when (e.Error is not (AuthError.Offline or AuthError.NotConfigured or AuthError.RateLimited)) { } }
    public async Task VerifyRecovery(string email, string code, CancellationToken ct = default) => _recovery = Take(await Send(HttpMethod.Post, "/auth/v1/verify", new { type = "recovery", email = email.Trim(), token = code.Trim() }, null, ct)).AccessToken;
    public bool CanReset => _recovery != null;
    public async Task ResetPassword(string password, CancellationToken ct = default)
    {
        if (_recovery == null) throw new AuthException(AuthError.BadCode, "Enter the code from your email first."); await Send(HttpMethod.Put, "/auth/v1/user", new { password }, _recovery, ct);
        try { await Send(HttpMethod.Post, "/auth/v1/logout?scope=global", null, _recovery, ct); } catch (AuthException) { } _recovery = null; _s = null; creds.Delete(Slot);
    }
    public void CancelRecovery() => _recovery = null;

    public async Task<AuthSession?> Restore(CancellationToken ct = default)
    { if (!Configured || creds.Read(Slot) is not { } j) return null; try { _s = Json.From<AuthSession>(j); } catch { creds.Delete(Slot); return null; } _remember = true; try { await Token(ct); } catch (AuthException e) when (e.Error == AuthError.Offline) { } return _s; }
    public async Task<string?> Token(CancellationToken ct = default)
    {
        if (_s == null) return null; if (_s.Expires > DateTime.UtcNow.AddMinutes(1)) return _s.AccessToken; await _refresh.WaitAsync(ct);
        try { if (_s == null) return null; if (_s.Expires > DateTime.UtcNow.AddMinutes(1)) return _s.AccessToken; Keep(Take(await Send(HttpMethod.Post, "/auth/v1/token?grant_type=refresh_token", new { refresh_token = _s.RefreshToken }, null, ct))); return _s!.AccessToken; }
        catch (AuthException e) when (e.Error is AuthError.Invalid or AuthError.Other) { Forget(); throw new AuthException(AuthError.Invalid, "Your login has expired. Log in again. Your work is saved on this PC."); }
        finally { _refresh.Release(); }
    }
    void Forget() { _s = null; creds.Delete(Slot); SignedOut?.Invoke(); }
    public async Task SignOut(CancellationToken ct = default) { var t = _s?.AccessToken; _s = null; creds.Delete(Slot); if (t != null) try { await Send(HttpMethod.Post, "/auth/v1/logout?scope=local", null, t, ct); } catch (AuthException) { } SignedOut?.Invoke(); }

    // ---------- sync ----------
    /// <summary>Downloads first, then uploads, so an empty PC can never overwrite saved cloud work.</summary>
    public async Task<(int down, int up)> Sync(Store st, string profile, CancellationToken ct = default)
    {
        var t = await Token(ct) ?? throw new AuthException(AuthError.Invalid, "Log in to sync."); if (st.Profiles().First(p => p.Id == profile).CloudUser != _s!.UserId) throw new AuthException(AuthError.Other, "This profile belongs to a different account.");
        long cur = long.Parse(st.Setting(profile, "sync-cursor") ?? "0"); int down = 0, up = 0;
        while (true)
        {
            var a = (await Send(HttpMethod.Get, $"/rest/v1/sync_records?select=seq,kind,entity,payload,updated_at,deleted&seq=gt.{cur}&order=seq&limit=500", null, t, ct))!.AsArray(); if (a.Count == 0) break;
            var items = a.Select(r => new SyncItem((long)r!["seq"]!, (string)r["kind"]!, (string)r["entity"]!, r["payload"]?.ToJsonString(), Database.Time((string)r["updated_at"]!), (bool)r["deleted"]!)).ToList();
            down += st.Merge(profile, items); cur = items.Max(i => i.Seq); st.SetSetting(profile, "sync-cursor", cur.ToString()); if (a.Count < 500) break;
        }
        while (st.Outgoing(profile) is { Count: > 0 } o)
        {
            await Send(HttpMethod.Post, "/rest/v1/rpc/push_records", new JsonObject { ["records"] = new JsonArray(o.Where(i => i.Json != null).Select(i => (JsonNode)new JsonObject { ["kind"] = i.Kind, ["entity"] = i.Entity, ["payload"] = JsonNode.Parse(i.Json!), ["updated_at"] = Database.Time(i.Updated), ["deleted"] = i.Deleted }).ToArray()) }, t, ct); st.Acknowledge(o); up += o.Count;
        }
        return (down, up);
    }

    public async Task<UsageInfo> Usage(CancellationToken ct = default)
    {
        var t = await Token(ct) ?? throw new AuthException(AuthError.Invalid, "Log in to see your AI requests."); var j = (await Send(HttpMethod.Post, "/rest/v1/rpc/my_usage", new { }, t, ct))!;
        return new((int)j["used"]!, (int)j["limit"]!, 0, (int)Math.Floor((double)j["credit_micropence"]! / 1_000_000), j["next_reset"] is { } r ? DateTimeOffset.Parse((string)r!) : null, (bool)j["ai_enabled"]!, (bool)j["topups_enabled"]!, j["lines"]!.AsArray().Select(l => new UsageLine(Database.Time((string)l!["at"]!), (string)l["operation"]!, (string?)l["model"] ?? "", (string)l["status"]!, (int)l["units"]!, (double)l["cost_micropence"]! / 1_000_000)).ToList(), (string?)j["status"] ?? "pending", (string?)j["role"] ?? "member");
    }

    // ---------- group owner controls (checked again on the server) ----------
    async Task<JsonNode?> Rpc(string name, object args, CancellationToken ct) => await Send(HttpMethod.Post, "/rest/v1/rpc/" + name, args, await Token(ct) ?? throw new AuthException(AuthError.Invalid, "Log in first."), ct);
    public async Task<GroupInfo> Group(CancellationToken ct = default) { var j = (await Rpc("admin_group", new { }, ct))!; var s = j["settings"]!; return new((int)s["daily_budget"]!, (bool)s["ai_enabled"]!, (string)s["ai_provider"]!, j["members"]!.AsArray().Select(m => new GroupMember((string)m!["user_id"]!, (string?)m["email"] ?? "", (string)m["role"]!, (string)m["status"]!, (int)Math.Floor(((double?)m["credit_micropence"] ?? 0) / 1_000_000))).ToList()); }
    public Task SetMember(string user, string status, CancellationToken ct = default) => Rpc("admin_set_member", new { p_user = user, p_status = status }, ct);
    public Task SetBudget(int budget, CancellationToken ct = default) => Rpc("admin_set_budget", new { p_budget = budget }, ct);
    /// <summary>Records money received from one person. Only that person can spend it.</summary>
    public Task AddCredit(string user, int pence, string reference, CancellationToken ct = default) => Rpc("admin_add_credit", new { p_user = user, p_pence = pence, p_reference = reference }, ct);
    public Task SetAi(bool on, CancellationToken ct = default) => Rpc("admin_set_ai", new { p_enabled = on }, ct);

    // ---------- packs the owner has permission to share ----------
    public async Task<List<OnlinePack>> OnlinePacks(CancellationToken ct = default) => (await Send(HttpMethod.Get, "/rest/v1/resource_packs?select=id,version,title,path,sha256,bytes,licence&order=title", null, await Token(ct) ?? throw new AuthException(AuthError.Invalid, "Log in to see online packs."), ct))!.AsArray().Select(p => new OnlinePack((string)p!["id"]!, (string)p["version"]!, (string)p["title"]!, (string)p["path"]!, (string)p["sha256"]!, (long)p["bytes"]!, (string)p["licence"]!)).ToList();
    /// <summary>Downloads to a temporary file, resuming if interrupted, and checks the hash before it can be installed.</summary>
    public async Task<string> Download(OnlinePack p, string folder, Action<int>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder); var part = Path.Combine(folder, p.Sha + ".part"); var t = await Token(ct); long have = File.Exists(part) ? new FileInfo(part).Length : 0; if (have >= p.Bytes) { File.Delete(part); have = 0; }
        using var r = new HttpRequestMessage(HttpMethod.Get, $"{Base}/storage/v1/object/authenticated/packs/{Uri.EscapeDataString(p.Path)}"); r.Headers.Add("apikey", cfg.SupabaseAnonKey); r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t); if (have > 0) r.Headers.Range = new RangeHeaderValue(have, null);
        try
        {
            using var x = await http.SendAsync(r, HttpCompletionOption.ResponseHeadersRead, ct); if (!x.IsSuccessStatusCode) throw new AuthException(AuthError.Other, "That pack isn't available to your account."); bool more = x.StatusCode == HttpStatusCode.PartialContent;
            await using (var f = new FileStream(part, more ? FileMode.Append : FileMode.Create)) { await using var s = await x.Content.ReadAsStreamAsync(ct); var b = new byte[81920]; long n = more ? have : 0; int k; while ((k = await s.ReadAsync(b, ct)) > 0) { await f.WriteAsync(b.AsMemory(0, k), ct); n += k; if (n > p.Bytes) throw new AuthException(AuthError.Other, "The download was larger than expected, so it was stopped."); progress?.Invoke((int)(100 * n / Math.Max(1, p.Bytes))); } }
        }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new AuthException(AuthError.Offline, "The download stopped. Try again to carry on from where it got to."); }
        if (PackFile.Hash(await File.ReadAllBytesAsync(part, ct)) != p.Sha) { File.Delete(part); throw new AuthException(AuthError.Other, "The download was damaged, so it wasn't installed. Try again."); }
        var done = Path.Combine(folder, p.Id + ".revpack"); File.Move(part, done, true); return done;
    }
}
