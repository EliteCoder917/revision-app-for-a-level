using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Revision.App.Controls;
using Revision.App.ViewModels;
using Revision.Core.Maths;
namespace Revision.UiTests;

public class JourneyUiTests
{
    static void SignUp(MainWindow_ m) { Host.Click(Host.Id<Button>(m.W, "offline")); Host.Id<TextBox>(m.W, "name").Text = "Sam"; Host.Click(Host.Id<Button>(m.W, "create")); }
    sealed record MainWindow_(System.Windows.Window W);
    static void Add(System.Windows.Window w, ShellVM vm, string subject, string id) { var c = (CoursesVM)vm.Page!; c.Subject = subject; c.Pick = c.Options.First(o => o.Id == id); Host.Click(Host.Id<Button>(w, "add-subject")); }

    [Fact] // the core journey in section 1 of the brief
    public void Student_journey_from_first_launch_to_weak_topic() => Host.Run(() =>
    {
        var dir = Host.TempDir(); var (s, w, vm) = Host.Open(dir); Host.Shot(w, "01-welcome"); SignUp(new(w)); Host.Shot(w, "02-subjects-empty"); Add(w, vm, "Physics", "edexcel-9ph0"); Add(w, vm, "Maths", "edexcel-9ma0"); Add(w, vm, "Biology", "aqa-7402"); Host.Shot(w, "03-subjects"); Host.Click(Host.Id<Button>(w, "done")); Host.Shot(w, "04-home");
        vm.Course = vm.Courses.First(c => c.Key == "edexcel-9ph0"); vm.Open("Past papers"); Host.Pump(); Host.Shot(w, "05-papers"); var pv = (PapersVM)vm.Page!; pv.OpenCommand.Execute(pv.Groups[0].Papers[0]); Host.Pump(); Host.Shot(w, "06-paper"); Host.Click(Host.Id<Button>(w, "guided")); var se = (SessionVM)vm.Page!; Host.Shot(w, "07-question-choice");
        Host.Click(Host.Id<RadioButton>(w, "option-sp-1a-A")); Host.Click(Host.Id<RadioButton>(w, "option-sp-1a-B")); Assert.Equal(["B"], se.Current!.Response("sp-1a").Choices); Host.Click(Host.Id<Button>(w, "submit")); Assert.Contains("1 out of 1", Host.Texts(w)); Host.Shot(w, "08-marked"); Host.Click(Host.Id<Button>(w, "next"));
        var boxes = Host.All<CheckBox>(w).Where(b => b.IsVisible && b.DataContext is string).ToList(); Assert.Equal(5, boxes.Count); Host.Click(boxes[0]); Host.Click(boxes[2]); Assert.False(boxes[1].IsEnabled); Host.Shot(w, "09-multi"); Host.Click(Host.Id<Button>(w, "submit")); Assert.Contains("2 out of 2", Host.Texts(w)); Host.Click(Host.Id<Button>(w, "next"));
        // typeset maths appears in the answer box itself
        var ed = Host.All<MathEditor>(w).First(e => e.AccessibleName.Contains("(i)")); ed.Focus(); Host.Type(ed, "a=(v^2"); Host.Key(ed, Key.Right); Host.Type(ed, "-u^2"); Host.Key(ed, Key.Right); Host.Type(ed, ")/(2s)"); Assert.Equal("a=((v^(2)−u^(2))/(2s))", ed.Model.ToLinear()); Host.Key(ed, Key.Enter); Host.Type(ed, "a=2.76"); Host.Shot(w, "10-stimulus-and-maths"); Assert.Equal(2, ed.Model.Doc.Lines.Count);
        vm.Back(); Host.Pump(); Host.Close(s, w); // close mid-question, then resume
        (s, w, vm) = Host.Open(dir, 1366 / 1.5, 768 / 1.5); Host.Pump(200); var p = s.Store.Profiles()[0]; if (!vm.SignedIn) vm.SignIn(p); Host.Pump(); vm.Course = vm.Courses.First(c => c.Key == "edexcel-9ph0"); var home = (DashboardVM)vm.Page!; Assert.Single(home.Resume); Host.Shot(w, "11-home-150-percent", 1.5); home.OpenCommand.Execute(home.Resume[0]); Host.Pump(); se = (SessionVM)vm.Page!; ed = Host.All<MathEditor>(w).First(e => e.AccessibleName.Contains("(i)")); Assert.Equal("a=((v^(2)−u^(2))/(2s))\na=2.76", ed.Model.ToLinear()); Host.Shot(w, "12-resumed-150-percent", 1.5);
        Host.Click(Host.Id<Button>(w, "submit")); Assert.True(se.Submitted); se.Show(4); Host.Pump(); Host.Shot(w, "13-drawing-small", 1.5); w.Width = 1240; w.Height = 800; Host.Pump(); Host.Shot(w, "14-drawing"); se.Show(5); Host.Pump(); Host.Shot(w, "15-table"); se.Show(3); se.ToolsOpen = true; Host.Pump(); Host.Shot(w, "16-tools"); se.Show(7); Host.Pump(); var lng = Host.All<MathEditor>(w).First(e => e.AccessibleName.StartsWith("Answer")); lng.Focus(); Host.Type(lng, "The footsteps drive the bridge at its natural frequency, so it resonates."); Host.Click(Host.Id<Button>(w, "submit")); Host.Shot(w, "17-self-mark");
        se.FinishCommand.Execute(null); Host.Pump(); Assert.Equal("Finish", se.Dialog); Host.Shot(w, "18-finish"); Host.Click(Host.Id<Button>(w, "confirm")); var r = (ResultsVM)vm.Page!; Host.Shot(w, "19-results"); Assert.NotNull(r.Pending); Assert.NotEmpty(r.Weak); Host.Click(Host.Id<Button>(w, "weak")); Assert.IsType<TopicVM>(vm.Page); Assert.NotEmpty(((TopicVM)vm.Page!).Items); Host.Shot(w, "20-topic-questions"); Host.Close(s, w);
    });

    [Fact] // brief, case 3
    public void Calculus_typing_editing_and_reload_in_the_real_control() => Host.Run(() =>
    {
        var e = new MathEditor { MinLines = 3, Width = 620 }; var w = new System.Windows.Window { Content = e, Left = -4000, Width = 700, Height = 300, ShowInTaskbar = false, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual }; w.Show(); w.Left = -4000; e.Focus();
        Host.Type(e, "x^3"); var (c1, _) = e.Bounds(); Host.Key(e, Key.Right); var (c2, _) = e.Bounds(); Assert.True(c1!.Value.Bottom < c2!.Value.Bottom, "the exponent caret sits above the baseline caret"); Host.Type(e, "+2"); foreach (var k in new[] { Key.Left, Key.Left, Key.Left, Key.Back }) Host.Key(e, k); Host.Type(e, "12"); Assert.Equal("x^(12)+2", e.Model.ToLinear()); Host.Key(e, Key.End); Host.Key(e, Key.Right); Host.Type(e, "+2"); 
        Host.Key(e, Key.Enter); Host.Type(e, "y=1/(1+1/x"); Host.Key(e, Key.Right); Host.Type(e, ")+x^-2"); Host.Key(e, Key.Right); Host.Key(e, Key.Enter); e.Model.Insert("int"); Host.Type(e, "0"); Host.Key(e, Key.Tab); Host.Type(e, "pi"); Host.Key(e, Key.Tab); Host.Type(e, "x^2"); Host.Key(e, Key.Right); Host.Key(e, Key.Tab); Host.Type(e, "x"); Host.Key(e, Key.Tab); Host.Type(e, "+"); e.Model.Insert("diffn"); Host.Type(e, "2"); Host.Key(e, Key.Tab); Host.Type(e, "x"); Host.Key(e, Key.Tab); Host.Type(e, "sqrt(x^2"); Host.Key(e, Key.Right); Host.Type(e, "+1)"); Host.Key(e, Key.Right);
        var j = e.Json; Host.Shot(w, "30-calculus", 2); Assert.Contains("int(0,π,x^(2),x)+diffn(2,x,sqrt(x^(2)+1))", e.Model.ToLinear()); Assert.Contains("\\int_{0}^{\\pi}", MathSerializer.ToLatex(e.Model.Doc)); e.Model.Undo(); Assert.NotEqual(j, e.Json); e.Model.Redo(); Assert.Equal(j, e.Json); var f = new MathEditor { Json = j }; Assert.Equal(e.Model.ToLinear(), f.Model.ToLinear()); w.Close();
    });

    [Fact]
    public void Every_page_opens_in_light_and_dark_and_on_a_small_screen() => Host.Run(() =>
    {
        var (s, w, vm) = Host.Open(Host.TempDir()); SignUp(new(w)); Add(w, vm, "Maths", "edexcel-9ma0"); vm.Open("Past papers"); var pv = (PapersVM)vm.Page!; pv.OpenCommand.Execute(pv.Groups[0].Papers[0]); Host.Pump(); Host.Click(Host.Id<Button>(w, "timed")); var se = (SessionVM)vm.Page!; for (int i = 0; i < 5; i++) { se.Show(i); Host.Pump(); foreach (var e in Host.All<MathEditor>(w).Where(x => x.AccessibleName.StartsWith("Answer")).ToList()) Host.Type(e, "x^2"); Host.Click(Host.Id<Button>(w, "submit")); if (se.Dialog == "Lock") Host.Click(Host.Id<Button>(w, "confirm")); Assert.True(se.Submitted); Assert.DoesNotContain("out of", Host.Texts(w)); if (i == 1) Host.Shot(w, "40-mock-hidden"); }
        se.FinishCommand.Execute(null); Host.Pump(); Host.Click(Host.Id<Button>(w, "confirm")); foreach (var x in s.Store.OpenJobs()) { var u = s.Store.Submission(x.SubmissionId)!; var q = s.Store.Question(u.QuestionId)!.Q; foreach (var p in q.Leaves().Where(p => x.Parts.Contains(p.Id))) s.Marking.SelfMark(u.SessionId, p, p.Scheme!.Criteria.Take(1).Select(c => new Core.Scoring.CriterionMark { Id = c.Id, Awarded = 1 }), null, null, [Core.Scoring.LossCause.Method]); } Host.Pump(); Host.Shot(w, "41-results-final");
        foreach (var th in new[] { "light", "dark" }) { App.Theme.Apply(th); foreach (var n in vm.Nav) { vm.Open(n.Name); Host.Pump(20); Assert.NotNull(vm.Page); Host.Shot(w, $"50-{th}-{n.Name.Replace(' ', '-').ToLowerInvariant()}"); } }
        vm.Open("Past papers"); pv = (PapersVM)vm.Page!; pv.OpenCommand.Execute(pv.Groups[0].Papers[0]); Host.Pump(); Host.Click(Host.Id<Button>(w, "guided")); ((SessionVM)vm.Page!).Show(1); Host.Shot(w, "51-dark-question"); App.Theme.Apply("light"); vm.Open("Analytics"); Host.Pump(); foreach (var t in Host.All<TabControl>(w).First().Items.Cast<TabItem>().ToList()) { t.IsSelected = true; Host.Pump(); Host.Shot(w, "52-analytics-" + t.Header.ToString()!.ToLowerInvariant()); } Host.Close(s, w);
    });

    [Fact]
    public void Gemini_key_is_saved_in_the_credential_store_only() => Host.Run(() =>
    {
        var dir = Host.TempDir(); var (s, w, vm) = Host.Open(dir); SignUp(new(w)); Add(w, vm, "Maths", "edexcel-9ma0"); vm.Open("Settings"); Host.Pump(); var set = (SettingsVM)vm.Page!; set.Mode = set.Modes.First(m => m.Value == "gemini"); Host.Pump(); const string key = "made-up-key-for-this-test";
        Assert.False(s.Provider()!.Configured); Host.All<PasswordBox>(w).First(b => b.IsVisible).Password = key; Host.Pump(); set.SaveAiCommand.Execute(null); Host.Pump(); Host.Shot(w, "52-settings-gemini"); Assert.True(s.Provider()!.Configured); Assert.True(set.HasKey); Assert.Equal(key, s.GeminiKey);
        s.Store.Db.BackupTo(System.IO.Path.Combine(dir, "copy.db")); foreach (var f in System.IO.Directory.GetFiles(dir)) { using var r = new System.IO.StreamReader(new System.IO.FileStream(f, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.ReadWrite), System.Text.Encoding.Latin1); Assert.DoesNotContain(key, r.ReadToEnd()); }
        set.RemoveKeyCommand.Execute(null); Assert.Null(s.GeminiKey); Assert.False(s.Provider()!.Configured);
    });

    sealed class Accounts : System.Net.Http.HttpMessageHandler
    {
        public readonly List<(string path, string password)> Sent = [];
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage r, CancellationToken ct)
        {
            var p = r.RequestUri!.AbsolutePath; var b = r.Content == null ? "" : await r.Content.ReadAsStringAsync(ct); if (p.StartsWith("/auth") && b.Contains("\"password\"")) Sent.Add((p, (string)System.Text.Json.Nodes.JsonNode.Parse(b)!["password"]!));
            var body = p is "/auth/v1/signup" or "/auth/v1/token" or "/auth/v1/verify" ? """{"access_token":"a","refresh_token":"r","expires_in":3600,"user":{"id":"u1","email":"sam@example.com"}}""" : p.Contains("sync_records") ? "[]" : "{}"; return new(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(body) };
        }
    }
    /// <summary>A made-up project with one owner and two other accounts. It keeps track of who is approved.</summary>
    sealed class Project(string role) : System.Net.Http.HttpMessageHandler
    {
        public readonly Dictionary<string, string> Status = new() { ["u1"] = "active", ["u2"] = "active", ["u3"] = "pending" }; public readonly List<string> Calls = []; bool _ai = true, _ask = true;
        protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage r, CancellationToken ct)
        {
            var p = r.RequestUri!.AbsolutePath; var b = r.Content == null ? "" : await r.Content.ReadAsStringAsync(ct); var j = b == "" ? null : System.Text.Json.Nodes.JsonNode.Parse(b); Calls.Add(p.Split('/')[^1]);
            if (p.Contains("admin_") && role != "owner") return new(System.Net.HttpStatusCode.Forbidden) { Content = new System.Net.Http.StringContent("{}") };
            if (p.EndsWith("admin_set_member")) Status[(string)j!["p_user"]!] = (string)j["p_status"]!; if (p.EndsWith("admin_set_ai")) _ai = (bool)j!["p_enabled"]!; if (p.EndsWith("admin_set_approval")) _ask = (bool)j!["p_needed"]!; string B(bool x) => x ? "true" : "false";
            string M(string id, string mail, string ro) => $"{{\"user_id\":\"{id}\",\"email\":\"{mail}\",\"role\":\"{ro}\",\"status\":\"{Status[id]}\",\"joined_at\":\"2026-12-24T10:00:00Z\",\"used_today\":3}}";
            var body = p.StartsWith("/auth") ? """{"access_token":"a","refresh_token":"r","expires_in":3600,"user":{"id":"u1","email":"owner@example.com"}}""" : p.Contains("sync_records") ? "[]"
                : p.EndsWith("my_usage") ? $"{{\"used\":0,\"limit\":{(Status["u1"] == "active" ? 150 : 0)},\"credit_micropence\":0,\"next_reset\":null,\"ai_enabled\":{B(_ai && Status["u1"] == "active")},\"topups_enabled\":false,\"lines\":[],\"status\":\"{Status["u1"]}\",\"role\":\"{role}\",\"waiting\":{(role == "owner" ? Status.Values.Count(x => x == "pending") : 0)}}}"
                : p.EndsWith("admin_group") ? $"{{\"settings\":{{\"ai_enabled\":{B(_ai)},\"approval_needed\":{B(_ask)},\"daily_free_requests\":450}},\"used_today\":9,\"members\":[{M("u1", "owner@example.com", "owner")},{M("u2", "alex@example.com", "member")},{M("u3", "someone.with.a.really.long.address@example-college.ac.uk", "member")}]}}" : "null";
            return new(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(body) };
        }
    }
    static (Revision.App.Services s, Revision.App.MainWindow w, ShellVM vm) LoggedIn(Project web)
    {
        var (s, w, vm) = Host.Open(Host.TempDir(), c: new Services.AppConfig { SupabaseUrl = "https://x.supabase.co", SupabaseAnonKey = new string('k', 30) }, http: new System.Net.Http.HttpClient(web)); void Press(string text) { Host.Click(Host.All<Button>(w).First(b => b.IsVisible && b.Content as string == text)); Host.Pump(60); }
        Press("Log in"); ((WelcomeVM)vm.Page!).Email = "owner@example.com"; Host.All<PasswordBox>(w).First(b => b.IsVisible).Password = "long-enough-1"; Press("Log in"); Host.Pump(150); Assert.IsNotType<WelcomeVM>(vm.Page); return (s, w, vm);
    }
    [Fact]
    public void The_owner_approves_people_for_free_AI_marking_in_the_app() => Host.Run(() =>
    {
        var web = new Project("owner"); var (s, w, vm) = LoggedIn(web); void Press(string name) { Host.Click(Host.All<Button>(w).First(b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetName(b) == name)); Host.Pump(150); }
        Assert.Equal("Admin (1 waiting)", vm.Nav.Single(n => n.Name == "Admin").Label); Host.Click(Host.Id<Button>(w, "nav-Admin")); Host.Pump(150); var t = Host.Texts(w); Assert.Contains("1 person is waiting for approval. 3 accounts in total. 9 of 450", t); Assert.Contains("alex@example.com", t); Host.Shot(w, "56-admin");
        Press("Approve someone.with.a.really.long.address@example-college.ac.uk"); Assert.Equal("active", web.Status["u3"]); Assert.Equal("Admin", vm.Nav.Single(n => n.Name == "Admin").Label); Assert.Contains("now has free AI marking", Host.Texts(w)); Press("Stop free AI for alex@example.com"); Assert.Equal("removed", web.Status["u2"]); Assert.Equal("active", web.Status["u1"]);
        Assert.DoesNotContain(Host.All<Button>(w), b => b.IsVisible && System.Windows.Automation.AutomationProperties.GetName(b).EndsWith("for owner@example.com")); var box = Host.All<CheckBox>(w).First(c => c.IsVisible && c.Content as string == "New accounts wait for my approval"); Assert.True(box.IsChecked); Host.Click(box); Host.Pump(150); Assert.Contains("admin_set_approval", web.Calls); Assert.False(((AdminVM)vm.Page!).ApprovalOn); Host.Shot(w, "57-admin-after");
        vm.SwitchProfile(); Assert.DoesNotContain(vm.Nav, n => n.Name == "Admin"); Host.Close(s, w);
    });
    [Fact]
    public void Nobody_else_sees_the_admin_page_and_waiting_accounts_are_told() => Host.Run(() =>
    {
        var web = new Project("member"); web.Status["u1"] = "pending"; var (s, w, vm) = LoggedIn(web); Assert.DoesNotContain(vm.Nav, n => n.Name == "Admin"); vm.Open("Account"); Host.Pump(150); Assert.DoesNotContain(vm.Nav, n => n.Name == "Admin"); Assert.Contains("Waiting for approval", Host.Texts(w)); Host.Shot(w, "58-account-waiting");
        vm.Go(new AdminVM(vm)); Host.Pump(150); Assert.Empty(((AdminVM)vm.Page!).People); Assert.False(((AdminVM)vm.Page!).Ready); Host.Close(s, w); // even opened directly, the server gives nothing away
    });
    [Fact] // types into the boxes on screen, exactly as a person does
    public void Passwords_typed_on_screen_reach_the_account_service() => Host.Run(() =>
    {
        var web = new Accounts(); var (s, w, vm) = Host.Open(Host.TempDir(), c: new Services.AppConfig { SupabaseUrl = "https://x.supabase.co", SupabaseAnonKey = new string('k', 30) }, http: new System.Net.Http.HttpClient(web)); WelcomeVM V() => (WelcomeVM)vm.Page!;
        void Press(string text) { Host.Click(Host.All<Button>(w).First(b => b.IsVisible && b.Content as string == text)); Host.Pump(60); } List<PasswordBox> Boxes() => Host.All<PasswordBox>(w).Where(b => b.IsVisible).ToList();
        Press("Create account"); V().Email = "sam@example.com"; Assert.Equal(2, Boxes().Count); Boxes()[0].Password = "short-1"; Boxes()[1].Password = "short-1"; Press("Create account"); Assert.Contains("at least 10", V().Message); Assert.Empty(web.Sent);
        Boxes()[0].Password = "long-enough-1"; Press("Create account"); Assert.Contains("don't match", V().Message); Boxes()[1].Password = "long-enough-1"; Host.Shot(w, "54-create-account"); Press("Create account"); Assert.Equal(("/auth/v1/signup", "long-enough-1"), web.Sent.Single()); Assert.IsNotType<WelcomeVM>(vm.Page); Assert.Equal("u1", s.Profile!.CloudUser);
        vm.SwitchProfile(); Host.Pump(); Press("Log in"); V().Email = "sam@example.com"; Assert.Single(Boxes()); Press("Show"); Host.All<TextBox>(w).Last(t => t.IsVisible && System.Windows.Automation.AutomationProperties.GetName(t) == "Password").Text = "typed-while-shown-2"; Host.Pump(); Press("Log in"); Assert.Equal(("/auth/v1/token", "typed-while-shown-2"), web.Sent.Last());
        vm.SwitchProfile(); Host.Pump(); Press("Log in"); Press("Forgot password"); V().Email = "sam@example.com"; Press("Send code"); V().Code = "123456"; Press("Check code"); Assert.Equal(2, Boxes().Count); Boxes()[0].Password = "brand-new-pass-3"; Boxes()[1].Password = "brand-new-pass-3"; Press("Change password"); Assert.Equal(("/auth/v1/user", "brand-new-pass-3"), web.Sent.Last());
    });
}
