using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Revision.Core.Analytics;
using Revision.Core.Content;
using Revision.Core.Scoring;
using Revision.Data;
namespace Revision.App.ViewModels;

/// <summary>The current course's questions joined with the student's history.</summary>
public sealed class CourseData
{
    public List<QuestionRow> Rows { get; } public List<Topic> Topics { get; } public List<Paper> Papers { get; } public List<QuestionAttempt> All { get; } public HashSet<string> Started { get; } public HashSet<string> Skipped { get; } public HashSet<string> Marks { get; } public HashSet<string> Lost { get; } public HashSet<string> Work { get; } public HashSet<string> Back { get; } public Dictionary<string, QuestionAttempt> Latest { get; } public Dictionary<string, List<QuestionAttempt>> ByKey { get; } readonly Dictionary<string, Paper> _paperOf;
    public CourseData(Store st, string pid, string course)
    { Rows = st.Questions(course).GroupBy(q => q.Q.Key).Select(g => g.First()).ToList(); Topics = st.Topics(course); Papers = st.Papers(course); All = AnalyticsEngine.Group(st.Attempts(pid, course)); (Started, Skipped) = st.Progress(pid); Marks = st.Bookmarks(pid); Lost = AnalyticsEngine.EverLost(All); Work = AnalyticsEngine.StillNeedsWork(All); Back = AnalyticsEngine.RecoveredKeys(All); ByKey = All.GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.OrderBy(a => a.At).ToList()); Latest = ByKey.ToDictionary(k => k.Key, k => k.Value[^1]); _paperOf = Papers.SelectMany(p => p.Questions.Select(q => (q, p))).GroupBy(x => x.q).ToDictionary(g => g.Key, g => g.First().p); }
    public Paper? PaperOf(Question q) => _paperOf.GetValueOrDefault(q.Id); public string TopicName(string id) => NameOf(Topics, id);
    /// <summary>Subtopics are shown with their topic, so short names make sense on their own.</summary>
    public static string NameOf(IReadOnlyList<Topic> all, string id) { var t = all.FirstOrDefault(x => x.Id == id); if (t == null) return id; var p = all.FirstOrDefault(x => x.Id == t.Parent); return p == null ? t.Name : $"{p.Name}: {char.ToLowerInvariant(t.Name[0])}{t.Name[1..]}"; }
    public string Status(string key) => Latest.TryGetValue(key, out var a) ? a.Awarded is { } w ? $"{w}/{a.Max}" : "Awaiting marks" : Started.Contains(key) ? "Started" : Skipped.Contains(key) ? "Skipped" : "New"; public string Tone(string key) => Latest.TryGetValue(key, out var a) ? a.Awarded is { } w ? w == a.Max ? "Good" : w == 0 ? "Bad" : "Warn" : "Accent" : Started.Contains(key) ? "Accent" : "Faint";
    public QuestionItem Item(QuestionRow r) { var q = r.Q; var p = PaperOf(q); var text = q.Title ?? InlineText.Plain(PackFile.AllBlocks(q).FirstOrDefault(b => b.Text is { Length: > 12 })?.Text ?? "Question"); return new(q.Id, q.Key, p != null ? $"{p.Title}, Q{q.Number}" : q.Title != null ? q.Title : $"Question {q.Number}", text.Length > 150 ? text[..150].TrimEnd() + "…" : text, q.Marks, string.Join(", ", q.Topics.Take(2).Select(TopicName)), Status(q.Key), Tone(q.Key), Marks.Contains(q.Key), q.Provenance == Provenance.Generated ? "AI generated" : q.Provenance == Provenance.PastPaper && !q.Reviewed ? "Unchecked import" : ""); }
}
public sealed record QuestionItem(string Id, string Key, string Where, string Text, int Marks, string Topics, string Status, string Tone, bool Bookmarked, string Badge);
public sealed record Choice(string Name, string? Value) { public override string ToString() => Name; }

/// <summary>Search, filters and start options shared by every question list.</summary>
public partial class ListVM : PageVM
{
    protected CourseData D = null!; protected Func<CourseData, IEnumerable<QuestionRow>> Source; readonly System.Windows.Threading.DispatcherTimer _wait = new() { Interval = TimeSpan.FromMilliseconds(160) };
    public ObservableCollection<QuestionItem> Items { get; } = []; List<QuestionRow> _hits = [];
    [ObservableProperty] public partial string Search { get; set; } = "";
    [ObservableProperty] public partial Choice? Status { get; set; }
    [ObservableProperty] public partial Choice? Type { get; set; }
    [ObservableProperty] public partial Choice? Difficulty { get; set; }
    [ObservableProperty] public partial Choice? Origin { get; set; }
    [ObservableProperty] public partial Choice? Paper { get; set; }
    [ObservableProperty] public partial Choice? Size { get; set; }
    [ObservableProperty] public partial Choice? When { get; set; }
    [ObservableProperty] public partial Choice? Order { get; set; }
    [ObservableProperty] public partial Choice? Limit { get; set; }
    [ObservableProperty] public partial string Count { get; set; } = "";
    [ObservableProperty] public partial string? Empty { get; set; }
    [ObservableProperty] public partial string? Intro { get; set; }
    public List<Choice> Statuses { get; } = [new("Any status", null), new("Unseen", "unseen"), new("Unfinished", "unfinished"), new("Skipped", "skipped"), new("Awaiting marks", "wait"), new("Zero marks", "zero"), new("Partial marks", "partial"), new("Full marks", "full"), new("Ever lost marks", "lost"), new("Still needs work", "work"), new("Recovered", "back"), new("Bookmarked", "mark")];
    public List<Choice> Types { get; } = [new("Any type", null), new("Multiple choice", "Single"), new("Choose several", "Multi"), new("Number", "Numeric"), new("Short answer", "Short"), new("Working", "Working"), new("Long answer", "Extended"), new("Maths expression", "Maths"), new("Drawing", "Drawing"), new("Table", "Table")];
    public List<Choice> Difficulties { get; } = [new("Any difficulty", null), new("Easier (1 to 2)", "1"), new("Medium (3)", "3"), new("Harder (4 to 5)", "4")]; public List<Choice> Origins { get; } = [new("Any source", null), new("Past papers", "PastPaper"), new("Original practice", "Original"), new("AI generated", "Generated")];
    public List<Choice> Sizes { get; } = [new("Any marks", null), new("1 to 3 marks", "1-3"), new("4 to 7 marks", "4-7"), new("8 or more marks", "8-999")]; public List<Choice> Whens { get; } = [new("Any date", null), new("Tried in last 7 days", "7"), new("Tried in last 30 days", "30"), new("Not tried for 30 days", "-30")]; public List<Choice> Orders { get; } = [new("In order", null), new("Random order", "r"), new("Easiest first", "d")]; public List<Choice> Limits { get; } = [new("All of them", null), new("Up to 5 questions", "5"), new("Up to 10 questions", "10"), new("Up to 20 questions", "20")];
    [ObservableProperty] public partial List<Choice> PaperChoices { get; set; } = [];
    public ListVM(ShellVM s, string title, Func<CourseData, IEnumerable<QuestionRow>> source, string? intro = null, string empty = "No questions match. Try fewer filters.") : base(s) { Title = title; Source = source; Intro = intro; _empty = empty; Clear(); _wait.Tick += (_, _) => { _wait.Stop(); Apply(); }; PropertyChanged += (_, e) => { if (D != null && e.PropertyName is nameof(Search) or nameof(Status) or nameof(Type) or nameof(Difficulty) or nameof(Origin) or nameof(Paper) or nameof(Size) or nameof(When)) { _wait.Stop(); _wait.Start(); } }; }
    readonly string _empty;
    [RelayCommand] public void Clear() { Search = ""; Status = Statuses[0]; Type = Types[0]; Difficulty = Difficulties[0]; Origin = Origins[0]; Size = Sizes[0]; When = Whens[0]; Order = Orders[0]; Limit = Limits[0]; Paper = PaperChoices.FirstOrDefault(); }
    public override void Load() { if (Shell.Course == null) return; D = new CourseData(St, Pid, Shell.Course.Key); var keep = Paper?.Value; PaperChoices = [new("Any paper", null), .. D.Papers.Select(p => new Choice(p.Title, p.Id))]; Paper = PaperChoices.FirstOrDefault(c => c.Value == keep) ?? PaperChoices[0]; Apply(); }
    protected virtual IEnumerable<QuestionRow> Base() => Source(D);
    protected void Apply()
    {
        var now = DateTime.UtcNow; bool Has(QuestionRow r) { var q = r.Q; var k = q.Key; D.Latest.TryGetValue(k, out var a);
            if (Status?.Value is { } s && !(s switch { "unseen" => a == null && !D.Started.Contains(k), "unfinished" => a == null && D.Started.Contains(k), "skipped" => a == null && D.Skipped.Contains(k), "wait" => a is { Awarded: null }, "zero" => a?.Awarded == 0, "partial" => a?.Awarded > 0 && a.Awarded < a.Max, "full" => a?.Full == true && a.Settled, "lost" => D.Lost.Contains(k), "work" => D.Work.Contains(k), "back" => D.Back.Contains(k), _ => D.Marks.Contains(k) })) return false;
            if (Type?.Value is { } t && q.Leaves().All(p => p.Response!.Type.ToString() != t)) return false; if (Difficulty?.Value is { } d && !(d switch { "1" => q.Difficulty <= 2, "3" => q.Difficulty == 3, _ => q.Difficulty >= 4 })) return false; if (Origin?.Value is { } o && q.Provenance.ToString() != o) return false; if (Paper?.Value is { } p && D.PaperOf(q)?.Id != p) return false;
            if (Size?.Value is { } z) { var x = z.Split('-').Select(int.Parse).ToArray(); if (q.Marks < x[0] || q.Marks > x[1]) return false; } if (When?.Value is { } w) { int n = int.Parse(w); if (n > 0 ? a == null || a.At < now.AddDays(-n) : a == null || a.At > now.AddDays(n)) return false; }
            if (Search.Trim() is { Length: > 0 } f) { var hay = string.Join(" ", PackFile.AllBlocks(q).Select(b => b.Text)) + " " + q.Title + " " + string.Join(" ", q.Topics.Select(D.TopicName)) + " " + D.PaperOf(q)?.Title; if (!f.Split(' ').All(x => hay.Contains(x, StringComparison.OrdinalIgnoreCase))) return false; } return true; }
        _hits = Base().Where(Has).ToList(); Items.Clear(); foreach (var r in _hits) Items.Add(D.Item(r)); Count = $"{_hits.Count} question{(_hits.Count == 1 ? "" : "s")}, {_hits.Sum(r => r.Q.Marks)} marks"; Empty = _hits.Count == 0 ? _empty : null; StartCommand.NotifyCanExecuteChanged();
    }
    [RelayCommand(CanExecute = nameof(Any))] void Start() { IEnumerable<QuestionRow> l = _hits; if (Order?.Value == "r") l = l.OrderBy(_ => Random.Shared.Next()); else if (Order?.Value == "d") l = l.OrderBy(r => r.Q.Difficulty); if (Limit?.Value is { } n) l = l.Take(int.Parse(n)); SessionVM.Start(Shell, l.Select(r => r.Q.Id).ToList(), Title); } bool Any() => _hits.Count > 0;
    [RelayCommand] void Open(QuestionItem i) => SessionVM.Start(Shell, [i.Id], i.Where);
    [RelayCommand] void Previous(QuestionItem i) => Shell.Go(new CompareVM(Shell, i.Key, i.Where));
}
public enum ListKind { Mistakes, Bookmarks }
public sealed class ListPageVM(ShellVM s, ListKind k) : ListVM(s, k == ListKind.Mistakes ? "Mistakes" : "Bookmarks", d => d.Rows.Where(r => (k == ListKind.Mistakes ? d.Lost : d.Marks).Contains(r.Q.Key)), k == ListKind.Mistakes ? "Every question where you've ever lost marks. Use the status filter to see what still needs work." : null, k == ListKind.Mistakes ? "No lost marks yet. Questions appear here once they've been marked." : "Nothing bookmarked yet. Use Bookmark on any question.");
public sealed class TopicVM(ShellVM s, string id, string name) : ListVM(s, name, d => { var u = Recommender.Under(d.Topics, id); return d.Rows.Where(r => r.Q.Topics.Any(u.Contains)); }, empty: "No installed questions cover this yet. Add a resource pack, or write your own with Generate questions.");
public sealed class KeysVM(ShellVM s, string title, HashSet<string> keys, string? intro = null) : ListVM(s, title, d => d.Rows.Where(r => keys.Contains(r.Q.Key)), intro);

public sealed partial class TopicPick(Topic t, int n, string cov) : ObservableObject { public Topic T { get; } = t; public string Name { get; } = t.Name; public int N { get; } = n; public string Cov { get; } = cov; [ObservableProperty] public partial bool On { get; set; } }
public sealed partial class PracticeVM(ShellVM s) : ListVM(s, "Custom practice", d => d.Rows, "Pick any mix of topics and filters.")
{
    [ObservableProperty] public partial List<TopicPick> Picks { get; set; } = [];
    public override void Load() { base.Load(); if (Picks.Count > 0) return; Picks = D.Topics.Where(t => t.Level == "topic").Select(t => { var u = Recommender.Under(D.Topics, t.Id); int n = D.Rows.Count(r => r.Q.Topics.Any(u.Contains)); return new TopicPick(t, n, $"{n}"); }).ToList(); foreach (var p in Picks) p.PropertyChanged += (_, _) => Apply(); }
    protected override IEnumerable<QuestionRow> Base() { var on = Picks.Where(p => p.On).SelectMany(p => Recommender.Under(D.Topics, p.T.Id)).ToHashSet(); return on.Count == 0 ? D.Rows : D.Rows.Where(r => r.Q.Topics.Any(on.Contains)); }
}

public sealed record TopicNode(string Id, string Name, string Coverage, string Attainment, string Mastery, string Why, double Done, double Left, List<TopicNode> Children, bool HasQuestions) { public IReadOnlyList<double> Bar => [Done, Left]; }
public sealed partial class TopicsVM(ShellVM s) : PageVM(s)
{
    [ObservableProperty] public partial List<TopicNode> Nodes { get; set; } = [];
    public override void Load() { Title = "Topics"; var d = new CourseData(St, Pid, Shell.Course!.Key); Nodes = Under(null); Message = Nodes.Count == 0 ? "There are no topics for this subject yet. Add a resource pack from Resources." : null;
        List<TopicNode> Under(string? parent) => d.Topics.Where(t => t.Parent == parent).Select(t => { var u = Recommender.Under(d.Topics, t.Id); var k = d.Rows.Where(r => r.Q.Topics.Any(u.Contains)).Select(r => r.Q.Key).ToHashSet(); var h = d.All.Where(a => k.Contains(a.Key)).ToList(); var c = AnalyticsEngine.Coverage(t.Id, t.Name, k, h, d.Started, d.Skipped); var (m, w) = AnalyticsEngine.Mastery(h); return new TopicNode(t.Id, t.Name, c.Total == 0 ? "No questions yet" : $"{c.Completed} of {c.Total} done", AnalyticsEngine.Attainment(h.Where(a => !a.Assisted), AttemptChoice.Latest) is { Den: > 0 } r ? $"{r.Percent:0}%" : "", c.Total == 0 ? "" : m, w, c.Completed, c.Total - c.Completed, Under(t.Id), c.Total > 0); }).ToList(); }
    [RelayCommand] void Open(TopicNode n) => Shell.Go(new TopicVM(Shell, n.Id, n.Name));
}

public sealed record PaperRow(Paper P, string Title, string Info, string Progress, string? Grade, double Done, double Left, bool Complete) { public IReadOnlyList<double> Bar => [Done, Left]; }
public sealed record PaperGroup(string Name, List<PaperRow> Papers);
public sealed partial class PapersVM(ShellVM s) : PageVM(s)
{
    [ObservableProperty] public partial List<PaperGroup> Groups { get; set; } = [];
    [ObservableProperty] public partial string Search { get; set; } = "";
    partial void OnSearchChanged(string value) => Load();
    public override void Load()
    {
        Title = "Past papers"; var d = new CourseData(St, Pid, Shell.Course!.Key); var ss = St.Sessions(Pid); var f = Search.Trim(); Groups = d.Papers.Where(p => f == "" || f.Split(' ').All(x => $"{p.Title} {p.Code} {p.Series} {p.Year}".Contains(x, StringComparison.OrdinalIgnoreCase))).GroupBy(p => p.Provenance == Provenance.PastPaper ? p.Year.ToString() : "Practice papers").Select(g => new PaperGroup(g.Key, g.Select(p =>
        { var keys = p.Questions.Select(q => d.Rows.FirstOrDefault(r => r.Q.Id == q)?.Q.Key).Where(k => k != null).ToList(); int done = keys.Count(k => d.Latest.ContainsKey(k!)); var best = ss.Where(x => x.PaperId == p.Id && x.State == SessionState.Finished).Select(x => S.Marking.Outcome(x)).Where(o => o.total.Final).OrderByDescending(o => o.total.Mark).FirstOrDefault(); return new PaperRow(p, p.Title, $"{p.MaxMark} marks, {p.Minutes} minutes, {(p.CalculatorAllowed ? "calculator" : "no calculator")}", $"{done} of {keys.Count} questions done", best.total == null ? null : $"Best {best.total.Mark}/{best.total.Max}{(best.grade?.Grade is { } gr ? $", grade {gr}" : "")}", done, keys.Count - done, keys.Count == p.Questions.Count); }).ToList())).ToList(); Message = Groups.Count == 0 ? f == "" ? "No papers are installed for this subject yet. Add a resource pack from Resources." : "No papers match your search." : null;
    }
    [RelayCommand] void Open(PaperRow r) => Shell.Go(new PaperVM(Shell, r));
}
public sealed partial class PaperVM(ShellVM s, PaperRow r) : ListVM(s, r.Title, d => r.P.Questions.Select(q => d.Rows.FirstOrDefault(x => x.Q.Id == q)).Where(x => x != null)!, null)
{
    public string Info => r.Info; public string? Rules => r.P.Rules; public string? Link => r.P.SourceUrl; [ObservableProperty] public partial string? ResumeText { get; set; } Session? _open;
    public override void Load() { base.Load(); _open = St.Sessions(Pid).FirstOrDefault(x => x.PaperId == r.P.Id && x.State == SessionState.Active); ResumeText = _open == null ? null : $"Resume {(_open.IsMock ? "mock" : "practice")} from question {_open.Index + 1}"; }
    [RelayCommand] void Begin(string mode) => SessionVM.Start(Shell, r.P.Questions, r.Title, Enum.Parse<SessionMode>(mode), r.P); [RelayCommand] void Resume() { if (_open != null) Shell.Go(new SessionVM(Shell, _open)); }
    [RelayCommand] void Source() { if (Uri.TryCreate(Link, UriKind.Absolute, out var u) && u.Scheme == "https") System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.ToString()) { UseShellExecute = true }); }
}
