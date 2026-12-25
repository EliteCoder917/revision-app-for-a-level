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
        vm.Open("Account"); Host.Pump(); var acc = (AccountVM)vm.Page!; acc.Members.Add(new("1", "owner@example.com", "owner", "active")); acc.Members.Add(new("2", "friend@example.com", "member", "active")); acc.Members.Add(new("3", "guest@example.com", "member", "pending")); acc.IsAdmin = true; acc.Payer = acc.Members[1]; acc.Paid = "20"; acc.PaidRef = "Bank transfer 25 Dec"; Host.Pump(); Host.Shot(w, "53-account-group"); bool Paying() => Host.All<Button>(w).Any(b => b.IsVisible && b.Content as string == "Add credit"); Assert.False(Paying()); acc.ShowCredit = true; Host.Pump(); Assert.True(Paying()); // nothing about paying shows until top-ups are switched on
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
