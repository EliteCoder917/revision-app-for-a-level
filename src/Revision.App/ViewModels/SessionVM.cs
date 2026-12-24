using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Revision.Core.Content;
using Revision.Core.Scoring;
using Revision.Data;
namespace Revision.App.ViewModels;

public sealed partial class QuestionTab(string id, string number, int marks) : ObservableObject
{ public string Id { get; } = id; public string Number { get; } = number; public int Marks { get; } = marks; [ObservableProperty] public partial bool Current { get; set; } [ObservableProperty] public partial string Status { get; set; } = ""; [ObservableProperty] public partial bool Flagged { get; set; } [ObservableProperty] public partial string Tone { get; set; } = "Faint"; }

/// <summary>One question inside a session. Edits autosave as drafts; submitting locks the snapshot.</summary>
public sealed class QuestionVM
{
    readonly SessionVM _o; readonly Dictionary<string, StudentResponse> _r; readonly DispatcherTimer _save; readonly HashSet<string> _dirty = []; Submission? _sub; readonly string _pack;
    public Question Question { get; } public ItemState Item { get; } public string SubmissionId { get; } = Guid.NewGuid().ToString("n"); public event Action<bool>? Refreshed;
    public QuestionVM(SessionVM o, QuestionRow q, ItemState item)
    {
        _o = o; Question = q.Q; _pack = q.PackId; Item = item; _sub = o.St.SubmissionFor(o.Session.Id, q.Q.Id); _r = _sub != null ? _sub.Answers : o.St.Drafts(o.Session.Id).Where(d => q.Q.Leaves().Any(p => p.Id == d.Key)).ToDictionary(d => d.Key, d => d.Value);
        _save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) }; _save.Tick += (_, _) => Save();
    }
    public bool Submitted => _sub != null; public bool Locked => Submitted || _o.Session.State == SessionState.Finished; public bool FeedbackVisible => _o.Session.FeedbackVisible; public bool HintsAllowed => !_o.Session.IsMock; public bool AiOn => _o.S.Provider() is { Configured: true };
    public bool SplitStimulus { get; set; } public byte[]? Asset(string n) => _o.St.Asset(_pack, n);
    public StudentResponse Response(string part) => _r.TryGetValue(part, out var r) ? r : _r[part] = new StudentResponse(); public IReadOnlyDictionary<string, StudentResponse> Responses => _r;
    public void Update(string part, Action<StudentResponse> a) { if (Locked) return; a(Response(part)); _dirty.Add(part); if (Item.Skipped) { Item.Skipped = false; _o.SaveItem(this); } _save.Stop(); _save.Start(); _o.Saved = "Saving…"; }
    public void Save() { _save.Stop(); foreach (var p in _dirty) _o.St.SaveDraft(_o.Session.Id, p, _r[p]); if (_dirty.Count > 0) { _dirty.Clear(); _o.Saved = "Saved"; _o.UpdateTabs(); } }
    public void Reload(bool rebuild) { _sub ??= _o.St.SubmissionFor(_o.Session.Id, Question.Id); Refreshed?.Invoke(rebuild); }
    public (PartState State, PartMark? Result, string? Error) State(string part) { var s = _o.Scored.FirstOrDefault(x => x.PartId == part); return (s?.State ?? PartState.Unanswered, _o.St.ActiveResult(_o.Session.Id, part)?.Mark, _sub == null ? null : _o.St.GetJob(_sub.Id)?.Error); }
    public void UseHint() { Item.Hints++; _o.SaveItem(this); } public void SelfMark(Part p, List<CriterionMark> c, int? level, LossCause cause) => _o.S.Marking.SelfMark(_o.Session.Id, p, c, level, null, [cause]);
    public string AddPhoto(byte[] b) => _o.St.AddAttachment(_o.Pid, "image/jpeg", b); public byte[]? Photo(string id) => _o.St.Attachment(id);
}

public sealed partial class SessionVM : PageVM
{
    public Session Session { get; } public ObservableCollection<QuestionTab> Tabs { get; } = []; public List<ScoredPart> Scored { get; private set; } = []; readonly DispatcherTimer _clock; DateTime _last = DateTime.UtcNow, _input = DateTime.UtcNow; readonly Paper? _paper;
    [ObservableProperty] public partial QuestionVM? Current { get; set; }
    [ObservableProperty] public partial string Saved { get; set; } = "";
    [ObservableProperty] public partial string Clock { get; set; } = "";
    [ObservableProperty] public partial string Total { get; set; } = "";
    [ObservableProperty] public partial bool ToolsOpen { get; set; }
    [ObservableProperty] public partial bool ListOpen { get; set; } = true;
    [ObservableProperty] public partial bool Bookmarked { get; set; }
    [ObservableProperty] public partial string QuestionTitle { get; set; } = "";
    [ObservableProperty] public partial string SourceNote { get; set; } = "";
    [ObservableProperty] public partial string? Dialog { get; set; }
    [ObservableProperty] public partial string DialogText { get; set; } = "";
    [ObservableProperty] public partial string ReportText { get; set; } = "";
    public bool Submitted => Current?.Submitted == true; public bool Finished => Session.State == SessionState.Finished; public bool CanSubmit => !Submitted && !Finished; public bool CanRetry => Submitted && Session.FeedbackVisible; public bool Active => !Finished; public bool CalculatorAllowed => Current?.Question.Calculator ?? _paper?.CalculatorAllowed ?? true; public string? Rules => _paper?.Rules; public string ModeText => Session.Mode switch { SessionMode.TimedMock => "Timed mock", SessionMode.UntimedMock => "Untimed mock", SessionMode.Guided => "Guided practice", SessionMode.Retry => "Try again", _ => "Practice" };
    public SessionVM(ShellVM s, Session x) : base(s) { Session = x; Title = x.Title; _paper = x.PaperId == null ? null : St.Paper(x.PaperId); ToolsOpen = St.Setting(Pid, "tools") == "1"; _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; _clock.Tick += (_, _) => Tick(); }

    public override void Load()
    {
        S.Marking.SessionChanged -= Changed; S.Marking.SessionChanged += Changed; if (Tabs.Count == 0) foreach (var id in Session.QuestionIds) if (St.Question(id) is { } q) Tabs.Add(new QuestionTab(id, q.Q.Number, q.Q.Marks)); Show(Math.Clamp(Session.Index, 0, Math.Max(0, Tabs.Count - 1))); _last = _input = DateTime.UtcNow; if (!Finished) _clock.Start(); Tick();
    }
    public override void Leave() { _clock.Stop(); S.Marking.SessionChanged -= Changed; Current?.Save(); if (Current != null) SaveItem(Current); if (!Finished) St.SaveSession(Session); }
    void Changed(string id) { if (id == Session.Id) ShellVM.Ui(() => { UpdateTabs(); Current?.Reload(false); }); }
    public void SaveItem(QuestionVM q) => St.SaveItem(Session.Id, q.Item);
    public void Touch() => _input = DateTime.UtcNow;
    void Tick()
    {
        var now = DateTime.UtcNow; double d = Math.Min(5, (now - _last).TotalSeconds); _last = now; if (!Finished && (now - _input).TotalSeconds < 90 && Current is { Submitted: false }) { Current.Item.Seconds += d; Session.ActiveSeconds += d; } // study time pauses when idle; the exam clock below doesn't
        if (Finished) { Clock = ""; return; } if (Session.Deadline is { } end) { var left = end - now; if (left <= TimeSpan.Zero) { _clock.Stop(); Current?.Save(); Conclude(); Message = "Time's up. Your latest answers were submitted."; return; } Clock = $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00} left"; } else { var t = TimeSpan.FromSeconds(Session.ActiveSeconds); Clock = $"{(int)t.TotalMinutes}:{t.Seconds:00}"; }
        if (now.Second % 15 == 0 && Current != null) SaveItem(Current);
    }
    public void Show(int i)
    {
        if (Tabs.Count == 0) { Message = "These questions aren't installed on this PC. Add the resource pack to open them."; return; } Current?.Save(); if (Current != null) SaveItem(Current); Session.Index = i; if (!Finished) St.SaveSession(Session); var id = Tabs[i].Id; var sub = St.SubmissionFor(Session.Id, id); var row = St.Question(id, sub?.QuestionVersion) ?? St.Question(id)!; var it = St.Items(Session.Id).GetValueOrDefault(id) ?? new ItemState { QuestionId = id }; UpdateTabs();
        Current = new QuestionVM(this, row, it) { SplitStimulus = row.Q.Stimulus.Count > 0 && row.Q.Leaves().Count() > 1 }; for (int k = 0; k < Tabs.Count; k++) Tabs[k].Current = k == i; QuestionTitle = $"Question {row.Q.Number}" + (row.Q.Title is { } t ? $": {t}" : ""); Bookmarked = St.Bookmarks(Pid).Contains(row.Q.Key); Touch();
        SourceNote = row.Q.Provenance switch { Provenance.Generated => "AI-generated question. " + row.Q.Source, Provenance.PastPaper => row.Q.Reviewed ? row.Q.Source ?? "" : (row.Q.Source ?? "Past paper") + ". Imported automatically and not yet checked by a person, so compare it with the original if something looks wrong.", Provenance.Example => "Example material for trying out the app.", _ => row.Q.Source ?? "Original practice question" }; Refresh();
    }
    void Refresh() { foreach (var n in new[] { nameof(Submitted), nameof(CanSubmit), nameof(CanRetry), nameof(Finished), nameof(Active), nameof(CalculatorAllowed) }) OnPropertyChanged(n); NextCommand.NotifyCanExecuteChanged(); PreviousCommand.NotifyCanExecuteChanged(); }
    public void UpdateTabs()
    {
        Scored = St.ScoredParts(Session); var items = St.Items(Session.Id); bool see = Session.FeedbackVisible;
        foreach (var t in Tabs) { var p = Scored.Where(x => x.QuestionId == t.Id).ToList(); t.Flagged = items.GetValueOrDefault(t.Id)?.Flagged == true; bool sub = p.Any(x => x.State is PartState.Marked or PartState.Queued or PartState.Marking or PartState.NeedsReview); (t.Status, t.Tone) = p.Count > 0 && p[0].Excluded && !sub ? ("Not needed", "Faint") : !sub ? items.GetValueOrDefault(t.Id)?.Skipped == true ? ("Skipped", "Warn") : p.Any(x => x.State == PartState.Draft) ? ("Started", "Accent") : ("", "Faint") : !see ? ("Saved", "Accent") : p.Any(x => x.State == PartState.Marking) ? ("Marking", "Accent") : p.Any(x => x.State == PartState.Queued) ? (S.Provider() is { Configured: true } ? "Queued" : "To mark", "Warn") : p.Any(x => x.State == PartState.NeedsReview) ? ("Review", "Warn") : ($"{p.Sum(x => x.Awarded)}/{p.Sum(x => x.Max)}", p.Sum(x => x.Awarded) == p.Sum(x => x.Max) ? "Good" : p.Sum(x => x.Awarded) == 0 ? "Bad" : "Warn"); }
        var (tot, _) = S.Marking.Outcome(Session); int done = Tabs.Count(t => t.Status is not ("" or "Started" or "Skipped" or "Not needed")); Total = see ? $"{tot.Mark} marks so far. {done} of {Tabs.Count} submitted" : $"{done} of {Tabs.Count} submitted";
    }

    [RelayCommand(CanExecute = nameof(HasNext))] void Next() => Show(Session.Index + 1); bool HasNext() => Session.Index + 1 < Tabs.Count;
    [RelayCommand(CanExecute = nameof(HasPrevious))] void Previous() => Show(Session.Index - 1); bool HasPrevious() => Session.Index > 0;
    [RelayCommand] void Pick(QuestionTab t) => Show(Tabs.IndexOf(t));
    /// <summary>Raised so the view can finish half-typed maths before anything is saved.</summary>
    public event Action? Committing;
    [RelayCommand] void Submit() { if (Current is not { } q || !CanSubmit) return; Committing?.Invoke(); q.Save(); if (Session.IsMock && St.Setting(Pid, "mock-lock-told") == null) { St.SetSetting(Pid, "mock-lock-told", "1"); Dialog = "Lock"; DialogText = "In a mock, submitted answers are locked and marks stay hidden until you finish the paper. Submit this question?"; return; } SendNow(); }
    void SendNow() { var q = Current!; S.Marking.Submit(Session, q.Question, q.Responses, q.Item.Seconds, q.Item.Hints > 0, q.SubmissionId); SaveItem(q); UpdateTabs(); q.Reload(true); Saved = "Saved"; Refresh(); }
    [RelayCommand] void SubmitNext() { Submit(); if (Dialog == null && HasNext()) Next(); }
    [RelayCommand] void Skip() { if (Current is not { } q) return; q.Item.Skipped = true; SaveItem(q); UpdateTabs(); if (HasNext()) Next(); }
    [RelayCommand] void Flag() { if (Current is not { } q) return; q.Item.Flagged = !q.Item.Flagged; SaveItem(q); UpdateTabs(); }
    [RelayCommand] void Bookmark() { if (Current is not { } q) return; Bookmarked = !Bookmarked; St.SetBookmark(Pid, q.Question.Key, Bookmarked); }
    [RelayCommand] void Tools() { ToolsOpen = !ToolsOpen; St.SetSetting(Pid, "tools", ToolsOpen ? "1" : "0"); }
    [RelayCommand] void List() => ListOpen = !ListOpen;
    [RelayCommand] void Report() { ReportText = ""; DialogText = "What's wrong with this question?"; Dialog = "Report"; }
    [RelayCommand] void Retry() { if (Current is { } q) Start(Shell, [q.Question.Id], $"Try again: question {q.Question.Number}", SessionMode.Retry, retryOf: Session.Id); }
    [RelayCommand] void Finish()
    {
        if (Finished) { Shell.Go(new ResultsVM(Shell, Session)); return; } Committing?.Invoke(); Current?.Save(); UpdateTabs(); var p = Scored.Where(x => !x.Excluded).ToList(); int blank = p.Where(x => x.State == PartState.Unanswered).Select(x => x.QuestionId).Distinct().Count(), draft = p.Where(x => x.State == PartState.Draft).Select(x => x.QuestionId).Distinct().Count(), wait = p.Count(x => x.State is PartState.Queued or PartState.Marking or PartState.NeedsReview);
        DialogText = "Finish and see your results?" + (draft > 0 ? $"\n\n{Q(draft)} started but not submitted. Your answers will be submitted now." : "") + (blank > 0 ? $"\n\n{Q(blank)} unanswered. Blank parts will score 0." : "") + (wait > 0 ? $"\n\n{wait} part{(wait == 1 ? " is" : "s are")} still waiting for a mark. They won't count as 0." : ""); Dialog = "Finish"; static string Q(int n) => n == 1 ? "1 question is" : $"{n} questions are";
    }
    [RelayCommand] void Confirm() { var d = Dialog; Dialog = null; if (d == "Lock") SendNow(); else if (d == "Report") { if (ReportText.Trim() != "") { St.Report(Pid, Current!.Question.Id, ReportText.Trim()); Message = "Thanks. The report is saved on this PC."; } } else if (d == "Finish") Conclude(); }
    [RelayCommand] void Cancel() => Dialog = null;
    void Conclude() { _clock.Stop(); if (Current != null) SaveItem(Current); S.Marking.Finish(Session, true); Shell.Page = null; Shell.Open("Home"); Shell.Go(new ResultsVM(Shell, Session)); }
    [RelayCommand] void Exit() => Shell.Back();

    public static void Start(ShellVM sh, List<string> ids, string title, SessionMode mode = SessionMode.Topic, Paper? paper = null, string? retryOf = null)
    {
        var st = sh.S.Store; ids = ids.Where(i => st.Question(i) != null).ToList(); if (ids.Count == 0) return; var x = new Session { ProfileId = sh.S.Profile!.Id, CourseKey = sh.Course!.Key, PaperId = paper?.Id, Title = title, Mode = mode, QuestionIds = ids, OptionalGroups = paper?.OptionalGroups, RetryOf = retryOf, Deadline = mode == SessionMode.TimedMock ? DateTime.UtcNow.AddMinutes(paper?.Minutes is > 0 and var m ? m : 60) : null }; st.SaveSession(x); sh.Go(new SessionVM(sh, x));
    }
}

public sealed record ResultRow(string Number, string Marks, string State, string Tone, int Index);
public sealed record WeakTopic(string Name, string Text, List<string> Ids);
public sealed partial class ResultsVM(ShellVM s, Session x) : PageVM(s)
{
    [ObservableProperty] public partial string Score { get; set; } = "";
    [ObservableProperty] public partial string Percent { get; set; } = "";
    [ObservableProperty] public partial string? Grade { get; set; }
    [ObservableProperty] public partial string GradeLabel { get; set; } = "";
    [ObservableProperty] public partial string GradeWhy { get; set; } = "";
    [ObservableProperty] public partial string? Next { get; set; }
    [ObservableProperty] public partial string? Pending { get; set; }
    public ObservableCollection<ResultRow> Rows { get; } = []; public ObservableCollection<WeakTopic> Weak { get; } = [];
    public override void Load()
    {
        S.Marking.SessionChanged -= On; S.Marking.SessionChanged += On; Title = x.Title; var (t, g) = S.Marking.Outcome(x); Score = $"{t.Mark} out of {t.Max}"; Percent = t.Final ? t.PercentText : "Provisional"; Pending = t.Final ? null : $"{t.Pending} part{(t.Pending == 1 ? "" : "s")} still need{(t.Pending == 1 ? "s" : "")} a mark. Your final score will be between {t.Low} and {t.High}.";
        Grade = t.Final ? g?.Grade : null; GradeLabel = g == null ? "" : t.Final ? g.Label : "Grade"; GradeWhy = g == null ? "" : t.Final ? g.Explanation : "Your grade appears once everything is marked."; Next = t.Final && g?.NextGrade is { } n && g.MarksToNext is { } d ? $"{Math.Ceiling(d):0} more mark{(Math.Ceiling(d) == 1 ? "" : "s")} for {(n.StartsWith('A') ? "an" : "a")} {n}." : null;
        Rows.Clear(); Weak.Clear(); var sc = St.ScoredParts(x); var qs = x.QuestionIds.Select(i => St.Question(i, St.SubmissionFor(x.Id, i)?.QuestionVersion)?.Q).ToList(); for (int i = 0; i < qs.Count; i++) if (qs[i] is { } q) { var p = sc.Where(z => z.QuestionId == q.Id).ToList(); bool ex = p.Count > 0 && p[0].Excluded, ok = p.All(z => z.State == PartState.Marked); int a = p.Sum(z => z.Awarded ?? 0), m = p.Sum(z => z.Max); Rows.Add(new("Question " + q.Number, ex ? "–" : ok ? $"{a}/{m}" : $"?/{m}", ex ? "Not needed" : ok ? a == m ? "Full marks" : $"{m - a} lost" : "Needs marking", ex ? "Faint" : !ok ? "Warn" : a == m ? "Good" : a == 0 ? "Bad" : "Warn", i)); }
        var names = St.Topics(x.CourseKey); foreach (var w in qs.Where(q => q != null).SelectMany(q => q!.Topics.Select(tp => (tp, q))).GroupBy(z => z.tp).Select(gp => (gp.Key, lost: gp.Sum(z => sc.Where(p => p.QuestionId == z.q.Id && p.State == PartState.Marked).Sum(p => p.Max - p.Awarded!.Value)), max: gp.Sum(z => z.q.Marks))).Where(z => z.lost > 0).OrderByDescending(z => (double)z.lost / z.max).Take(4)) Weak.Add(new(CourseData.NameOf(names, w.Key), $"{w.lost} of {w.max} marks lost", [w.Key]));
    }
    void On(string id) { if (id == x.Id) ShellVM.Ui(Load); } public override void Leave() => S.Marking.SessionChanged -= On;
    [RelayCommand] void Open(ResultRow r) { x.Index = r.Index; Shell.Go(new SessionVM(Shell, x)); }
    [RelayCommand] void Practise(WeakTopic w) => Shell.Go(new TopicVM(Shell, w.Ids[0], w.Name));
    [RelayCommand] void Review() { x.Index = 0; Shell.Go(new SessionVM(Shell, x)); }
}
