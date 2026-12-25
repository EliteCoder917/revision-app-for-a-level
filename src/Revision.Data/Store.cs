using Revision.Core.Analytics;
using Revision.Core.Content;
using Revision.Core.Scoring;
namespace Revision.Data;

/// <summary>All local persistence. Personal rows are always scoped by profile.</summary>
public sealed partial class Store(Database db) : IDisposable
{
    public Database Db { get; } = db;
    public void Dispose() => Db.Dispose();
    static DateTime Now => DateTime.UtcNow;

    // ---------- profiles and courses ----------
    public Profile CreateProfile(string name, string colour = "#5B5BD6")
    { name = name.Trim(); if (name == "") throw new ArgumentException("Enter a name."); var p = new Profile(Guid.NewGuid().ToString("n"), name, colour, Now, null, null); Db.Exec("INSERT INTO profiles(id,name,colour,created) VALUES($1,$2,$3,$4)", p.Id, p.Name, p.Colour, p.Created); return p; }
    public List<Profile> Profiles() => Db.Query("SELECT id,name,colour,created,cloud_user,email FROM profiles ORDER BY created", r => new Profile(r.GetString(0), r.GetString(1), r.GetString(2), r.When(3), r.Str(4), r.Str(5)));
    public Profile? ProfileForCloud(string user) => Profiles().FirstOrDefault(p => p.CloudUser == user);
    public void RenameProfile(string id, string name) => Db.Exec("UPDATE profiles SET name=$2 WHERE id=$1", id, name.Trim());
    public void LinkCloud(string id, string? user, string? email) => Db.Exec("UPDATE profiles SET cloud_user=$2,email=$3 WHERE id=$1", id, user, email);
    public void DeleteProfile(string id) => Db.Tx(() => { Db.Exec("DELETE FROM profiles WHERE id=$1", id); Db.Exec("DELETE FROM settings WHERE scope=$1", id); });
    public bool HasWork(string profile) => Db.Scalar<long>("SELECT COUNT(*) FROM sessions WHERE profile_id=$1", profile) + Db.Scalar<long>("SELECT COUNT(*) FROM courses WHERE profile_id=$1", profile) > 0;

    public void SaveCourse(StudentCourse c) => Db.Tx(() =>
    {
        c.Updated = Now; Db.Exec("INSERT INTO courses(id,profile_id,course_key,info,target,exam_date,archived,updated) VALUES($1,$2,$3,$4,$5,$6,$7,$8) ON CONFLICT(id) DO UPDATE SET course_key=$3,info=$4,target=$5,exam_date=$6,archived=$7,updated=$8", c.Id, c.ProfileId, c.Key, Json.To(c.Info), c.Target, c.ExamDate, c.Archived, c.Updated); Queue(c.ProfileId, "course", c.Id);
    });
    public List<StudentCourse> Courses(string profile, bool archived = false) => Db.Query("SELECT id,info,target,exam_date,archived,updated FROM courses WHERE profile_id=$1 AND (archived=0 OR $2=1) ORDER BY rowid", r => new StudentCourse { Id = r.GetString(0), ProfileId = profile, Info = Json.From<CourseInfo>(r.GetString(1)), Target = r.Str(2), ExamDate = r.IsDBNull(3) ? null : r.When(3), Archived = r.GetInt32(4) == 1, Updated = r.When(5) }, profile, archived);

    // ---------- settings ----------
    public string? Setting(string scope, string name) => Db.Scalar<string>("SELECT value FROM settings WHERE scope=$1 AND name=$2", scope, name);
    public void SetSetting(string scope, string name, string? v) { if (v == null) Db.Exec("DELETE FROM settings WHERE scope=$1 AND name=$2", scope, name); else Db.Exec("INSERT INTO settings VALUES($1,$2,$3) ON CONFLICT(scope,name) DO UPDATE SET value=$3", scope, name, v); }

    // ---------- resource packs ----------
    public ImportSummary Import(Pack p, string sha)
    {
        // Diagrams are most of a pack. Saving them in small batches first means nobody waits for a big pack to finish. If it stops halfway, the pack simply installs again.
        var batch = new List<(string, byte[])>(); long size = 0; bool big = p.Assets.Sum(a => (long)a.Value.Length) > 2_000_000;
        void Flush() { if (batch.Count == 0) return; Db.Tx(() => { foreach (var (n, d) in batch) Db.Exec("INSERT INTO assets VALUES($1,$2,$3) ON CONFLICT(pack_id,name) DO UPDATE SET data=$3", p.Id, n, d); }); batch.Clear(); size = 0; if (big) Thread.Sleep(8); }
        foreach (var (n, d) in p.Assets) { batch.Add((n, d)); if ((size += d.Length) > 1_000_000) Flush(); } Flush(); return ImportContent(p, sha);
    }
    ImportSummary ImportContent(Pack p, string sha) => Db.Tx(() =>
    {
        int add = 0, upd = 0, same = 0; var now = Now; var ck = p.Course.Id;
        Db.Exec("INSERT INTO packs VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9) ON CONFLICT(id) DO UPDATE SET version=$2,title=$3,course_key=$4,info=$5,licence=$6,local_only=$7,installed=$8,sha=$9", p.Id, p.Version, p.Title, ck, Json.To(p.Course), p.Licence, p.LocalOnly, now, sha);
        int sort = 0; foreach (var t in p.Topics) Db.Exec("INSERT INTO topics VALUES($1,$2,$3,$4) ON CONFLICT(course_key,id) DO UPDATE SET json=$3", ck, t.Id, Json.To(t), sort++);
        var before = Db.Query("SELECT id,version,json FROM questions WHERE pack_id=$1 AND current=1", r => (id: r.GetString(0), v: r.GetInt32(1), json: r.GetString(2)), p.Id).ToDictionary(x => x.id);
        foreach (var q in p.Questions)
        {
            if (before.Remove(q.Id, out var old))
            {
                q.Version = old.v; if (Json.To(q) == old.json) { same++; continue; }
                q.Version = old.v + 1; upd++; Db.Exec("UPDATE questions SET current=0 WHERE id=$1", q.Id);
            }
            else { q.Version = (int)(Db.Scalar<long?>("SELECT MAX(version) FROM questions WHERE id=$1", q.Id) ?? 0) + 1; add++; }
            Db.Exec("INSERT INTO questions(id,version,qkey,pack_id,course_key,marks,json,added,current,reviewed) VALUES($1,$2,$3,$4,$5,$6,$7,$8,1,$9)", q.Id, q.Version, q.Key, p.Id, ck, q.Marks, Json.To(q), now, q.Reviewed);
        }
        foreach (var id in before.Keys) Db.Exec("UPDATE questions SET current=0 WHERE id=$1", id);
        Db.Exec("DELETE FROM papers WHERE pack_id=$1", p.Id); foreach (var x in p.Papers) Db.Exec("INSERT OR REPLACE INTO papers VALUES($1,$2,$3,$4)", x.Id, p.Id, ck, Json.To(x));
        foreach (var b in p.Boundaries) SaveBoundary(b); return new ImportSummary(p.Title, add, upd, same, before.Count, p.Papers.Count, p.Boundaries.Count);
    });
    /// <summary>Removes a pack's content from browsing. Attempts and old question versions are kept.</summary>
    public void RemovePack(string id) => Db.Tx(() => { Db.Exec("UPDATE questions SET current=0 WHERE pack_id=$1", id); Db.Exec("DELETE FROM papers WHERE pack_id=$1", id); Db.Exec("DELETE FROM packs WHERE id=$1", id); });
    public List<InstalledPack> Packs() => Db.Query("SELECT id,version,title,info,licence,local_only,installed FROM packs ORDER BY title", r => new InstalledPack(r.GetString(0), r.GetString(1), r.GetString(2), Json.From<CourseInfo>(r.GetString(3)), r.GetString(4), r.GetInt32(5) == 1, r.When(6)));
    public string? PackSha(string id) => Db.Scalar<string>("SELECT sha FROM packs WHERE id=$1", id);
    public List<CourseInfo> AvailableCourses() => Packs().GroupBy(p => p.Course.Id).Select(g => g.First().Course).OrderBy(c => c.Subject).ThenBy(c => c.Board).ToList();
    public List<Topic> Topics(string course) => Db.Query("SELECT json FROM topics WHERE course_key=$1 ORDER BY sort", r => Json.From<Topic>(r.GetString(0)), course);
    public List<Paper> Papers(string course) => Db.Query("SELECT json FROM papers WHERE course_key=$1", r => Json.From<Paper>(r.GetString(0)), course).OrderByDescending(p => p.Year).ThenBy(p => p.Code).ToList();
    public Paper? Paper(string id) => Db.Query("SELECT json FROM papers WHERE id=$1", r => Json.From<Paper>(r.GetString(0)), id).FirstOrDefault();
    public List<QuestionRow> Questions(string course) => Db.Query("SELECT json,pack_id,course_key,added FROM questions WHERE course_key=$1 AND current=1 ORDER BY rowid", r => new QuestionRow(Json.From<Question>(r.GetString(0)), r.GetString(1), r.GetString(2), r.When(3)), course);
    public QuestionRow? Question(string id, int? version = null) => Db.Query("SELECT json,pack_id,course_key,added FROM questions WHERE id=$1 AND ($2 IS NULL OR version=$2) ORDER BY version DESC LIMIT 1", r => new QuestionRow(Json.From<Question>(r.GetString(0)), r.GetString(1), r.GetString(2), r.When(3)), id, version).FirstOrDefault();
    public byte[]? Asset(string pack, string name) => Db.Scalar<byte[]>("SELECT data FROM assets WHERE pack_id=$1 AND name=$2", pack, name);

    // ---------- grade boundaries ----------
    public void SaveBoundary(BoundarySet b) => Db.Tx(() =>
    {
        var e = b.Validate(); if (e.Count > 0) throw new ArgumentException(string.Join(" ", e)); if (b.Id == "") b.Id = Guid.NewGuid().ToString("n");
        var cur = Db.Query("SELECT version,json FROM boundaries WHERE id=$1 ORDER BY version DESC LIMIT 1", r => (r.GetInt32(0), r.GetString(1)), b.Id).FirstOrDefault(); b.Version = cur.Item1; if (cur.Item2 != null && Json.To(b) == cur.Item2) return;
        b.Version = cur.Item1 + 1; Db.Exec("INSERT INTO boundaries VALUES($1,$2,$3)", b.Id, b.Version, Json.To(b));
    });
    public List<BoundarySet> Boundaries() => Db.Query("SELECT json FROM boundaries b WHERE version=(SELECT MAX(version) FROM boundaries WHERE id=b.id)", r => Json.From<BoundarySet>(r.GetString(0)));
    public BoundarySet? Boundary(string id, int version) => Db.Query("SELECT json FROM boundaries WHERE id=$1 AND version=$2", r => Json.From<BoundarySet>(r.GetString(0)), id, version).FirstOrDefault();

    // ---------- sessions, drafts and flags ----------
    public void SaveSession(Session s) => Db.Tx(() => { Db.Exec("INSERT INTO sessions VALUES($1,$2,$3,$4,$5,$6,$7) ON CONFLICT(id) DO UPDATE SET json=$4,state=$5,updated=$7", s.Id, s.ProfileId, s.CourseKey, Json.To(s), s.State, s.Started, Now); Queue(s.ProfileId, "session", s.Id); });
    public Session? Session(string id) => Db.Query("SELECT json FROM sessions WHERE id=$1", r => Json.From<Session>(r.GetString(0)), id).FirstOrDefault();
    public List<Session> Sessions(string profile) => Db.Query("SELECT json FROM sessions WHERE profile_id=$1 ORDER BY updated DESC", r => Json.From<Session>(r.GetString(0)), profile);
    public void SaveDraft(string session, string part, StudentResponse r) => Db.Tx(() =>
    {
        if (Db.Scalar<long>("SELECT COUNT(*) FROM submissions s, json_each(s.answers) j WHERE s.session_id=$1 AND j.key=$2", session, part) > 0) return; // submitted work is locked
        Db.Exec("INSERT INTO drafts VALUES($1,$2,$3,$4) ON CONFLICT(session_id,part_id) DO UPDATE SET json=$3,updated=$4", session, part, Json.To(r), Now); var p = Db.Scalar<string>("SELECT profile_id FROM sessions WHERE id=$1", session); if (p != null) Queue(p, "draft", session + "|" + part);
    });
    public Dictionary<string, StudentResponse> Drafts(string session) => Db.Query("SELECT part_id,json FROM drafts WHERE session_id=$1", r => (r.GetString(0), Json.From<StudentResponse>(r.GetString(1))), session).ToDictionary(x => x.Item1, x => x.Item2);
    public void SaveItem(string session, ItemState i) => Db.Exec("INSERT INTO item_state VALUES($1,$2,$3,$4,$5,$6) ON CONFLICT(session_id,question_id) DO UPDATE SET flagged=$3,skipped=$4,seconds=$5,hints=$6", session, i.QuestionId, i.Flagged, i.Skipped, i.Seconds, i.Hints);
    public Dictionary<string, ItemState> Items(string session) => Db.Query("SELECT question_id,flagged,skipped,seconds,hints FROM item_state WHERE session_id=$1", r => new ItemState { QuestionId = r.GetString(0), Flagged = r.GetInt32(1) == 1, Skipped = r.GetInt32(2) == 1, Seconds = r.GetDouble(3), Hints = r.GetInt32(4) }, session).ToDictionary(i => i.QuestionId);
    /// <summary>Question keys with unfinished drafts, and those skipped, for coverage.</summary>
    public (HashSet<string> started, HashSet<string> skipped) Progress(string profile)
    {
        var st = Db.Query("SELECT DISTINCT q.qkey FROM drafts d JOIN sessions s ON s.id=d.session_id, json_each(s.json,'$.questionIds') j JOIN questions q ON q.id=j.value WHERE s.profile_id=$1 AND d.json<>'{}' AND EXISTS(SELECT 1 FROM json_tree(q.json) t WHERE t.key='id' AND t.value=d.part_id)", r => r.GetString(0), profile).ToHashSet();
        var sk = Db.Query("SELECT DISTINCT q.qkey FROM item_state i JOIN sessions s ON s.id=i.session_id JOIN questions q ON q.id=i.question_id WHERE s.profile_id=$1 AND i.skipped=1", r => r.GetString(0), profile).ToHashSet(); return (st, sk);
    }
    public void SetBookmark(string profile, string key, bool on) => Db.Tx(() => { Db.Exec("INSERT INTO bookmarks VALUES($1,$2,$3,$4) ON CONFLICT(profile_id,qkey) DO UPDATE SET deleted=$3,updated=$4", profile, key, !on, Now); Queue(profile, "bookmark", key); });
    public HashSet<string> Bookmarks(string profile) => Db.Query("SELECT qkey FROM bookmarks WHERE profile_id=$1 AND deleted=0", r => r.GetString(0), profile).ToHashSet();
    public void Report(string profile, string question, string text) => Db.Exec("INSERT INTO reports VALUES($1,$2,$3,$4,$5)", Guid.NewGuid().ToString("n"), profile, question, text, Now);
    public List<(string question, string text, DateTime at)> Reports() => Db.Query("SELECT question_id,text,created FROM reports ORDER BY created DESC", r => (r.GetString(0), r.GetString(1), r.When(2)));
    public string AddAttachment(string profile, string mime, byte[] data) { var id = Guid.NewGuid().ToString("n"); Db.Exec("INSERT INTO attachments VALUES($1,$2,$3,$4,$5)", id, profile, mime, data, Now); return id; }
    public byte[]? Attachment(string id) => Db.Scalar<byte[]>("SELECT data FROM attachments WHERE id=$1", id);
    public void ReplaceAttachment(string id, byte[] data) => Db.Exec("UPDATE attachments SET data=$2 WHERE id=$1", id, data);

    // ---------- submissions and results ----------
    /// <summary>Saves the answer snapshot, rule marks and any queued work in one transaction. Repeating the call changes nothing.</summary>
    public (Submission sub, bool created) Submit(Session s, Question q, IReadOnlyDictionary<string, StudentResponse> answers, double seconds, bool assisted, string submissionId, Func<Submission, (List<PartMark> done, List<string> needAi)> mark) => Db.Tx(() =>
    {
        if (SubmissionFor(s.Id, q.Id) is { } old) return (old, false);
        var leaves = q.Leaves().ToList();
        var sub = new Submission(submissionId, s.Id, s.ProfileId, q.Id, q.Version, new SubmissionMeta { Key = q.Key, PaperId = s.PaperId, Topics = q.Topics, Source = q.Provenance, Difficulty = q.Difficulty, Timed = s.Mode == SessionMode.TimedMock, CourseKey = s.CourseKey, Number = q.Number, Parts = leaves.ToDictionary(p => p.Id, p => new PartMeta { Max = p.Marks, Type = p.Response!.Type, Label = p.Label }) },
            leaves.ToDictionary(p => p.Id, p => answers.TryGetValue(p.Id, out var a) ? Json.From<StudentResponse>(Json.To(a)) : new StudentResponse()), seconds, assisted, Now);
        Db.Exec("INSERT INTO submissions VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)", sub.Id, sub.SessionId, sub.ProfileId, sub.QuestionId, sub.QuestionVersion, Json.To(sub.Meta), Json.To(sub.Answers), sub.Seconds, sub.Assisted, sub.Submitted);
        var (done, ai) = mark(sub); foreach (var m in done) AddResult(sub, m, null, null);
        if (ai.Count > 0) Db.Exec("INSERT INTO jobs VALUES($1,$2,$3,'queued',0,NULL,NULL)", sub.Id, sub.Id, Json.To(ai)); // one job per submission, so retries can't duplicate
        Queue(s.ProfileId, "submission", sub.Id); return (sub, true);
    });

    string AddResult(Submission s, PartMark m, string? supersedes, string? reason)
    {
        var id = Guid.NewGuid().ToString("n"); Db.Exec("UPDATE results SET active=0 WHERE session_id=$1 AND part_id=$2 AND active=1", s.SessionId, m.PartId);
        Db.Exec("INSERT INTO results VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,1,$12,$13,$14)", id, s.Id, s.SessionId, s.ProfileId, s.QuestionId, m.PartId, m.Awarded, m.Max, m.Source, m.NeedsReview, Json.To(m), supersedes, reason, Now); Queue(s.ProfileId, "result", id); return id;
    }

    /// <summary>Applies a marking reply once. Replies for finished jobs, or for parts already marked another way, are ignored.</summary>
    public int ApplyJob(string jobId, IEnumerable<PartMark> marks) => Db.Tx(() =>
    {
        var j = GetJob(jobId); if (j == null || j.State == "done") return 0; var s = Submission(j.SubmissionId)!; int n = 0;
        foreach (var m in marks.Where(m => j.Parts.Contains(m.PartId))) { if (ActiveResult(s.SessionId, m.PartId) != null) continue; AddResult(s, m, null, null); n++; }
        Db.Exec("UPDATE jobs SET state='done',error=NULL WHERE id=$1", jobId); return n;
    });
    /// <summary>Replaces a mark while keeping the old one in the history.</summary>
    public void Correct(string session, string part, PartMark m, string reason) => Db.Tx(() =>
    {
        if (m.Awarded < 0 || m.Awarded > m.Max) throw new ArgumentException($"Enter a mark from 0 to {m.Max}."); var cur = ActiveResult(session, part);
        var sub = cur != null ? Submission(cur.SubmissionId)! : Db.Query("SELECT s.id FROM submissions s, json_each(s.answers) k WHERE s.session_id=$1 AND k.key=$2", r => Submission(r.GetString(0))!, session, part).First();
        m.PartId = part; AddResult(sub, m, cur?.Id, reason);
        if (GetJob(sub.Id) is { State: not "done" } j && j.Parts.All(p => ActiveResult(session, p) != null)) Db.Exec("UPDATE jobs SET state='done' WHERE id=$1", sub.Id);
    });

    const string SubCols = "id,session_id,profile_id,question_id,question_version,meta,answers,seconds,assisted,submitted";
    static Submission MapSub(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4), Json.From<SubmissionMeta>(r.GetString(5)), Json.From<Dictionary<string, StudentResponse>>(r.GetString(6)), r.GetDouble(7), r.GetInt32(8) == 1, r.When(9));
    public Submission? Submission(string id) => Db.Query($"SELECT {SubCols} FROM submissions WHERE id=$1", MapSub, id).FirstOrDefault();
    public Submission? SubmissionFor(string session, string question) => Db.Query($"SELECT {SubCols} FROM submissions WHERE session_id=$1 AND question_id=$2", MapSub, session, question).FirstOrDefault();
    public List<Submission> Submissions(string session) => Db.Query($"SELECT {SubCols} FROM submissions WHERE session_id=$1 ORDER BY submitted", MapSub, session);
    public List<Submission> SubmissionsByProfile(string profile) => Db.Query($"SELECT {SubCols} FROM submissions WHERE profile_id=$1 ORDER BY submitted DESC", MapSub, profile);
    const string ResCols = "id,submission_id,session_id,question_id,part_id,json,active,supersedes,reason,created";
    static StoredResult MapRes(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), Json.From<PartMark>(r.GetString(5)), r.GetInt32(6) == 1, r.Str(7), r.Str(8), r.When(9));
    public StoredResult? ActiveResult(string session, string part) => Db.Query($"SELECT {ResCols} FROM results WHERE session_id=$1 AND part_id=$2 AND active=1", MapRes, session, part).FirstOrDefault();
    public List<StoredResult> Results(string session, bool history = false) => Db.Query($"SELECT {ResCols} FROM results WHERE session_id=$1 AND (active=1 OR $2=1) ORDER BY created", MapRes, session, history);

    // ---------- marking queue ----------
    static Job MapJob(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.GetString(0), r.GetString(1), Json.From<List<string>>(r.GetString(2)), r.GetString(3), r.GetInt32(4), r.IsDBNull(5) ? null : r.When(5), r.Str(6));
    public Job? GetJob(string id) => Db.Query("SELECT id,submission_id,parts,state,tries,next_try,error FROM jobs WHERE id=$1", MapJob, id).FirstOrDefault();
    public List<Job> OpenJobs(string? profile = null) => Db.Query("SELECT j.id,j.submission_id,j.parts,j.state,j.tries,j.next_try,j.error FROM jobs j JOIN submissions s ON s.id=j.submission_id WHERE j.state<>'done' AND ($1 IS NULL OR s.profile_id=$1) ORDER BY s.submitted", MapJob, profile);
    public void SetJob(string id, string state, string? error = null, DateTime? next = null, bool tried = false) => Db.Exec("UPDATE jobs SET state=$2,error=$3,next_try=$4,tries=tries+$5 WHERE id=$1 AND state<>'done'", id, state, error, next, tried ? 1 : 0);
    /// <summary>Takes a queued job. Only one caller can win, so an answer is never sent twice.</summary>
    public bool ClaimJob(string id) => Db.Exec("UPDATE jobs SET state='marking' WHERE id=$1 AND state='queued'", id) == 1;
    /// <summary>Jobs left mid-flight by a crash go back in the queue.</summary>
    public void RecoverJobs() => Db.Exec("UPDATE jobs SET state='queued',next_try=NULL WHERE state='marking'");

    public List<ScoredPart> ScoredParts(Session s)
    {
        var subs = Submissions(s.Id).ToDictionary(x => x.QuestionId); var res = Results(s.Id).ToDictionary(r => r.PartId); var drafts = Drafts(s.Id); var jobs = subs.Values.Select(x => GetJob(x.Id)).Where(j => j != null).ToDictionary(j => j!.SubmissionId, j => j!);
        var qs = s.QuestionIds.Select(id => Question(id, subs.TryGetValue(id, out var x) ? x.QuestionVersion : null)?.Q).Where(q => q != null).Select(q => q!).ToList();
        var ex = PaperScorer.ExcludedOptional(qs.Select(q => (q.Id, q.OptionalGroup, subs.ContainsKey(q.Id) && subs[q.Id].Answers.Values.Any(a => !a.IsBlank) || q.Leaves().Any(p => drafts.TryGetValue(p.Id, out var d) && !d.IsBlank))), s.OptionalGroups);
        return qs.SelectMany(q => q.Leaves().Select(p =>
        {
            PartState st; int? a = null;
            if (subs.TryGetValue(q.Id, out var sub)) { if (res.TryGetValue(p.Id, out var r)) { st = r.Mark.NeedsReview ? PartState.NeedsReview : PartState.Marked; a = r.Mark.NeedsReview ? null : r.Mark.Awarded; } else st = jobs.TryGetValue(sub.Id, out var j) ? j.State switch { "marking" => PartState.Marking, "review" => PartState.NeedsReview, _ => PartState.Queued } : PartState.NeedsReview; }
            else st = drafts.TryGetValue(p.Id, out var d) && !d.IsBlank ? PartState.Draft : PartState.Unanswered;
            return new ScoredPart(q.Id, p.Id, p.Marks, st, a, ex.Contains(q.Id));
        })).ToList();
    }

    public List<PartAttempt> Attempts(string profile, string? course = null)
    {
        var res = Db.Query($"SELECT {ResCols} FROM results WHERE profile_id=$1 AND active=1", MapRes, profile).GroupBy(r => r.SubmissionId).ToDictionary(g => g.Key, g => g.ToDictionary(r => r.PartId));
        return SubmissionsByProfile(profile).Where(s => course == null || s.Meta.CourseKey == course).SelectMany(s => s.Meta.Parts.Select(p =>
        {
            var r = res.GetValueOrDefault(s.Id)?.GetValueOrDefault(p.Key); bool ok = r is { Mark.NeedsReview: false };
            return new PartAttempt(s.SessionId, s.Meta.Key, s.QuestionId, p.Key, s.Meta.PaperId, s.Meta.Topics, p.Value.Max, ok ? r!.Mark.Awarded : null, s.Submitted, s.Seconds / Math.Max(1, s.Meta.Parts.Count), s.Assisted, s.Meta.Timed, s.Meta.Source, p.Value.Type, s.Meta.Difficulty, r?.Mark.Causes ?? [], r?.Mark.Source);
        })).ToList();
    }
}
