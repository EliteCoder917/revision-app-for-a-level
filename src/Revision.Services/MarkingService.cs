using Revision.Core.Ai;
using Revision.Core.Content;
using Revision.Core.Scoring;
using Revision.Data;
namespace Revision.Services;

/// <summary>Submits questions, runs local rules at once and works through queued judgement marking in the background.</summary>
public sealed class MarkingService : IAsyncDisposable
{
    readonly Store _s; readonly Func<IAiProvider?> _ai; readonly CancellationTokenSource _stop = new(); readonly SemaphoreSlim _wake = new(0); Task? _loop; readonly int _maxTries;
    public event Action<string>? SessionChanged;
    public int ProviderCalls { get; private set; }
    public MarkingService(Store s, Func<IAiProvider?> ai, int maxTries = 8) { _s = s; _ai = ai; _maxTries = maxTries; }
    public void Start() { _s.RecoverJobs(); _loop ??= Task.Run(Loop); Wake(); }
    public void Wake() => _wake.Release();

    /// <param name="submissionId">Chosen before the first attempt, so a double click or restart can't create a second submission.</param>
    public Submission Submit(Session s, Question q, IReadOnlyDictionary<string, StudentResponse> answers, double seconds, bool assisted, string submissionId)
    {
        if (s.State == SessionState.Finished && _s.SubmissionFor(s.Id, q.Id) == null) throw new InvalidOperationException("This paper is already finished.");
        var (sub, made) = _s.Submit(s, q, answers, seconds, assisted, submissionId, u =>
        {
            var done = new List<PartMark>(); var ask = new List<string>();
            foreach (var p in q.Leaves()) { var m = RuleMarker.Mark(p, u.Answers[p.Id]); if (m == null) ask.Add(p.Id); else { m.SchemeVersion = q.Version; done.Add(m); } }
            return (done, ask);
        });
        if (made) { SessionChanged?.Invoke(s.Id); Wake(); } return sub;
    }

    async Task Loop()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await RunOnce(_stop.Token); await _wake.WaitAsync(TimeSpan.FromSeconds(15), _stop.Token); while (_wake.CurrentCount > 0) _wake.Wait(0); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine("Marking loop: " + e.GetType().Name); try { await Task.Delay(5000, _stop.Token); } catch (OperationCanceledException) { return; } }
        }
    }
    /// <summary>Processes every job that is due once.</summary>
    public async Task RunOnce(CancellationToken ct = default)
    {
        var due = _s.OpenJobs().Where(j => j.State == "queued" && (j.NextTry == null || j.NextTry <= DateTime.UtcNow)).ToList(); if (due.Count == 0) return; var ai = _ai(); if (ai is not { Configured: true }) return; // stays queued; the student can self-mark
        due = due.Where(j => _s.ClaimJob(j.Id)).ToList();
        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, async (j, t) => await Process(j, ai, t));
    }

    async Task Process(Job j, IAiProvider ai, CancellationToken ct)
    {
        var sub = _s.Submission(j.SubmissionId); if (sub == null) return; var q = _s.Question(sub.QuestionId, sub.QuestionVersion)?.Q; if (q == null) { _s.SetJob(j.Id, "review", "The question is no longer installed."); return; }
        var parts = q.Leaves().Where(p => j.Parts.Contains(p.Id) && _s.ActiveResult(sub.SessionId, p.Id) == null).ToList(); if (parts.Count == 0) { _s.ApplyJob(j.Id, []); return; }
        if (parts.Any(p => sub.Answers[p.Id] is var a && (a.Attachments is { Count: > 0 } || !string.IsNullOrEmpty(a.Ink)))) { _s.SetJob(j.Id, "review", "Drawings and photos need marking by you, using the scheme."); SessionChanged?.Invoke(sub.SessionId); return; }
        var pictures = Pictures(q, parts); if (pictures.Count > 0 && !ai.SupportsImages) { _s.SetJob(j.Id, "review", "This question is a picture, which this AI can't read. Mark it yourself with the scheme below."); SessionChanged?.Invoke(sub.SessionId); return; }
        SessionChanged?.Invoke(sub.SessionId); var res = _s.Results(sub.SessionId).ToDictionary(r => r.PartId);
        var earlier = q.Leaves().TakeWhile(p => p.Id != parts[0].Id).Select(p => new EarlierWork(p.Label, MarkingPrompt.Render(sub.Answers[p.Id]), res.TryGetValue(p.Id, out var r) && !r.Mark.NeedsReview ? r.Mark.Awarded : null)).ToList();
        try { ProviderCalls++; var reply = await ai.MarkAsync(new MarkingRequest(j.Id, q, parts, sub.Answers, earlier, pictures.Count > 0 ? pictures : null), ct); foreach (var m in reply.Marks) m.SchemeVersion = q.Version; _s.ApplyJob(j.Id, reply.Marks); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { _s.SetJob(j.Id, "queued"); throw; }
        catch (AiException e) when (e.Transient && j.Tries + 1 < _maxTries) { _s.SetJob(j.Id, "queued", e.Message, DateTime.UtcNow + (e.RetryAfter ?? TimeSpan.FromSeconds(Math.Min(900, 5 * Math.Pow(2, j.Tries)))), true); }
        catch (AiException e) when (e.Failure is AiFailure.NotConfigured or AiFailure.Disabled or AiFailure.OutOfAllowance or AiFailure.Unauthorised) { _s.SetJob(j.Id, "queued", e.Message, DateTime.UtcNow.AddMinutes(10)); }
        catch (AiException e) { _s.SetJob(j.Id, "review", e.Message, null, true); }
        SessionChanged?.Invoke(sub.SessionId);
    }

    /// <summary>The printed question and any printed scheme for the parts being marked. Never anything the student made.</summary>
    List<byte[]> Pictures(Question q, List<Part> parts)
    {
        var names = (q.AsPrinted ? q.Stimulus.Select(b => b.Asset) : []).Concat(parts.SelectMany(p => p.Scheme?.Printed ?? []).Select(b => b.Asset)).OfType<string>().Distinct().ToList(); if (names.Count == 0) return [];
        var pack = _s.Question(q.Id, q.Version)?.PackId; return pack == null ? [] : names.Select(n => _s.Asset(pack, n)).OfType<byte[]>().Take(6).ToList();
    }

    public void SelfMark(string session, Part p, IEnumerable<CriterionMark> ticks, int? levelMark, string? note, IEnumerable<LossCause>? causes = null)
    {
        var c = ticks.ToList(); int R(string? r) => c.Where(x => p.Scheme!.Criteria.First(d => d.Id == x.Id).Route == r).Sum(x => x.Awarded);
        int total = levelMark ?? Math.Min(p.Marks, R(null) + p.Scheme!.Criteria.Where(x => x.Route != null).Select(x => x.Route).Distinct().Select(R).DefaultIfEmpty(0).Max());
        _s.Correct(session, p.Id, new PartMark { PartId = p.Id, Awarded = total, Max = p.Marks, Source = MarkSource.Self, Criteria = c, Feedback = note, Causes = total < p.Marks ? causes?.ToList() is { Count: > 0 } l ? l : [LossCause.Other] : null }, "Marked by you against the scheme"); SessionChanged?.Invoke(session);
    }

    /// <summary>Freezes the latest drafts and submits each outstanding question separately.</summary>
    public void SubmitOutstanding(Session s, bool includeBlank)
    {
        var drafts = _s.Drafts(s.Id); var items = _s.Items(s.Id); var excluded = _s.ScoredParts(s).Where(p => p.Excluded).Select(p => p.QuestionId).ToHashSet();
        foreach (var id in s.QuestionIds.Where(i => !excluded.Contains(i)))
        {
            if (_s.SubmissionFor(s.Id, id) != null || _s.Question(id)?.Q is not { } q) continue; var a = q.Leaves().Where(p => drafts.ContainsKey(p.Id)).ToDictionary(p => p.Id, p => drafts[p.Id]);
            if (!includeBlank && a.Values.All(x => x.IsBlank)) continue; var it = items.GetValueOrDefault(id); Submit(s, q, a, it?.Seconds ?? 0, (it?.Hints ?? 0) > 0, Guid.NewGuid().ToString("n"));
        }
    }
    /// <summary>Ends the sitting. Marks and grades are worked out locally; nothing is sent for marking again.</summary>
    public void Finish(Session s, bool countBlanksAsZero) { SubmitOutstanding(s, countBlanksAsZero); s.State = SessionState.Finished; s.Finished = DateTime.UtcNow; _s.SaveSession(s); SessionChanged?.Invoke(s.Id); }

    public (PaperTotal total, GradeOutcome? grade) Outcome(Session s)
    {
        var paper = s.PaperId == null ? null : _s.Paper(s.PaperId); var t = PaperScorer.Total(_s.ScoredParts(s), paper?.MaxMark); if (paper == null) return (t, null);
        BoundarySet? b = s.BoundaryId != null ? _s.Boundary(s.BoundaryId, s.BoundaryVersion!.Value) : null;
        if (b == null && Course(s) is { } c) { b = GradeEngine.Find(_s.Boundaries(), c.Board, c.Specification, paper.Series, paper.Year, paper.Code, paper.Variant); if (b != null && s.State == SessionState.Finished) { s.BoundaryId = b.Id; s.BoundaryVersion = b.Version; _s.SaveSession(s); } }
        return (t, GradeEngine.Grade(t.Mark, t.Max, b));
    }
    CourseInfo? Course(Session s) => _s.AvailableCourses().FirstOrDefault(c => c.Id == s.CourseKey) ?? _s.Courses(s.ProfileId, true).FirstOrDefault(c => c.Key == s.CourseKey)?.Info;
    public async ValueTask DisposeAsync() { _stop.Cancel(); if (_loop != null) try { await _loop; } catch (OperationCanceledException) { } }
}
