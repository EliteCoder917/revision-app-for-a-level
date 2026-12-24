using Revision.Core.Content;
namespace Revision.Data;

public sealed partial class Store
{
    /// <summary>Marks a record as needing upload. Several edits to one record collapse into one entry.</summary>
    void Queue(string profile, string kind, string entity) => Db.Exec("INSERT INTO sync_queue(profile_id,kind,entity) VALUES($1,$2,$3) ON CONFLICT(profile_id,kind,entity) DO UPDATE SET seq=(SELECT MAX(seq)+1 FROM sync_queue)", profile, kind, entity);
    public int PendingSync(string profile) => (int)Db.Scalar<long>("SELECT COUNT(*) FROM sync_queue WHERE profile_id=$1", profile);
    public void QueueEverything(string profile) => Db.Tx(() =>
    {
        foreach (var (k, sql) in new[] { ("course", "SELECT id FROM courses WHERE profile_id=$1"), ("session", "SELECT id FROM sessions WHERE profile_id=$1"), ("draft", "SELECT session_id||'|'||part_id FROM drafts d JOIN sessions s ON s.id=d.session_id WHERE s.profile_id=$1"), ("submission", "SELECT id FROM submissions WHERE profile_id=$1"), ("result", "SELECT id FROM results WHERE profile_id=$1"), ("bookmark", "SELECT qkey FROM bookmarks WHERE profile_id=$1") })
            foreach (var id in Db.Query(sql, r => r.GetString(0), profile)) Queue(profile, k, id);
    });

    sealed class ResultDto { public string Id { get; set; } = ""; public string SubmissionId { get; set; } = ""; public string SessionId { get; set; } = ""; public string QuestionId { get; set; } = ""; public Core.Scoring.PartMark Mark { get; set; } = new(); public string? Supersedes { get; set; } public string? Reason { get; set; } public DateTime Created { get; set; } }

    /// <summary>Next records to upload, parents before children.</summary>
    public List<SyncItem> Outgoing(string profile, int limit = 200)
    {
        string[] order = ["course", "session", "draft", "submission", "result", "bookmark"];
        return Db.Query("SELECT seq,kind,entity FROM sync_queue WHERE profile_id=$1 ORDER BY seq LIMIT $2", r => (seq: r.GetInt64(0), kind: r.GetString(1), id: r.GetString(2)), profile, Math.Max(5000, limit)).OrderBy(x => Array.IndexOf(order, x.kind)).ThenBy(x => x.seq).Take(limit).Select(x =>
        {
            string? j = null; DateTime at = Now; bool del = false;
            switch (x.kind)
            {
                case "course": if (Courses(profile, true).FirstOrDefault(c => c.Id == x.id) is { } c) { j = Json.To(c); at = c.Updated; } break;
                case "session": if (Db.Query("SELECT json,updated FROM sessions WHERE id=$1", r => (r.GetString(0), r.When(1)), x.id) is [var s]) { j = s.Item1; at = s.Item2; } break;
                case "draft": var k = x.id.Split('|', 2); if (Db.Query("SELECT json,updated FROM drafts WHERE session_id=$1 AND part_id=$2", r => (r.GetString(0), r.When(1)), k[0], k[1]) is [var d]) { j = d.Item1; at = d.Item2; } break;
                case "submission": if (Submission(x.id) is { } u) { j = Json.To(u); at = u.Submitted; } break;
                case "result": if (Db.Query($"SELECT {ResCols} FROM results WHERE id=$1", MapRes, x.id) is [var q]) { j = Json.To(new ResultDto { Id = q.Id, SubmissionId = q.SubmissionId, SessionId = q.SessionId, QuestionId = q.QuestionId, Mark = q.Mark, Supersedes = q.Supersedes, Reason = q.Reason, Created = q.Created }); at = q.Created; } break;
                case "bookmark": if (Db.Query("SELECT deleted,updated FROM bookmarks WHERE profile_id=$1 AND qkey=$2", r => (r.GetInt32(0) == 1, r.When(1)), profile, x.id) is [var b]) { del = b.Item1; at = b.Item2; j = "{}"; } break;
            }
            return new SyncItem(x.seq, x.kind, x.id, j, at, del || j == null);
        }).ToList();
    }
    /// <summary>Only clears an entry if it hasn't changed since it was read.</summary>
    public void Acknowledge(IEnumerable<SyncItem> items) => Db.Tx(() => { foreach (var i in items) Db.Exec("DELETE FROM sync_queue WHERE seq=$1", i.Seq); });

    /// <summary>Merges records from another device. Attempts are append-only; editable records keep the newest edit.</summary>
    public int Merge(string profile, IEnumerable<SyncItem> incoming) => Db.Tx(() =>
    {
        int n = 0; var touched = new HashSet<(string, string)>();
        foreach (var i in incoming)
        {
            if (i.Json == null) continue;
            switch (i.Kind)
            {
                case "course": var c = Json.From<StudentCourse>(i.Json); n += Db.Exec("INSERT INTO courses(id,profile_id,course_key,info,target,exam_date,archived,updated) VALUES($1,$2,$3,$4,$5,$6,$7,$8) ON CONFLICT(id) DO UPDATE SET course_key=$3,info=$4,target=$5,exam_date=$6,archived=$7,updated=$8 WHERE excluded.updated>courses.updated", c.Id, profile, c.Key, Json.To(c.Info), c.Target, c.ExamDate, c.Archived, i.Updated); break;
                case "session":
                    var s = Json.From<Session>(i.Json); s.ProfileId = profile; // a finished paper never becomes unfinished again
                    n += Db.Exec("INSERT INTO sessions VALUES($1,$2,$3,$4,$5,$6,$7) ON CONFLICT(id) DO UPDATE SET json=$4,state=$5,updated=$7 WHERE excluded.updated>sessions.updated AND NOT(sessions.state='Finished' AND excluded.state<>'Finished')", s.Id, profile, s.CourseKey, Json.To(s), s.State, s.Started, i.Updated); break;
                case "draft": var k = i.Entity.Split('|', 2); if (Db.Scalar<long>("SELECT COUNT(*) FROM sessions WHERE id=$1 AND profile_id=$2", k[0], profile) == 0) break; n += Db.Exec("INSERT INTO drafts VALUES($1,$2,$3,$4) ON CONFLICT(session_id,part_id) DO UPDATE SET json=$3,updated=$4 WHERE excluded.updated>drafts.updated", k[0], k[1], i.Json, i.Updated); break;
                case "submission": var u = Json.From<Submission>(i.Json); if (Session(u.SessionId)?.ProfileId != profile) break; n += Db.Exec("INSERT OR IGNORE INTO submissions VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)", u.Id, u.SessionId, profile, u.QuestionId, u.QuestionVersion, Json.To(u.Meta), Json.To(u.Answers), u.Seconds, u.Assisted, u.Submitted); break;
                case "result":
                    var r = Json.From<ResultDto>(i.Json); if (Submission(r.SubmissionId) == null) break;
                    int a = Db.Exec("INSERT OR IGNORE INTO results VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,0,$12,$13,$14)", r.Id, r.SubmissionId, r.SessionId, profile, r.QuestionId, r.Mark.PartId, r.Mark.Awarded, r.Mark.Max, r.Mark.Source, r.Mark.NeedsReview, Json.To(r.Mark), r.Supersedes, r.Reason, r.Created); if (a > 0) { n++; touched.Add((r.SessionId, r.Mark.PartId)); } break;
                case "bookmark": n += Db.Exec("INSERT INTO bookmarks VALUES($1,$2,$3,$4) ON CONFLICT(profile_id,qkey) DO UPDATE SET deleted=$3,updated=$4 WHERE excluded.updated>bookmarks.updated", profile, i.Entity, i.Deleted, i.Updated); break;
            }
        }
        foreach (var (se, pa) in touched)
        { // same winner on every device: the newest result, with the ID breaking ties
            Db.Exec("UPDATE results SET active=0 WHERE session_id=$1 AND part_id=$2", se, pa); Db.Exec("UPDATE results SET active=1 WHERE id=(SELECT id FROM results WHERE session_id=$1 AND part_id=$2 ORDER BY created DESC,id DESC LIMIT 1)", se, pa);
        }
        return n;
    });

    /// <summary>Copies a guest profile's work into an account profile once. The guest profile is left unchanged.</summary>
    public int ImportGuest(string guest, string account) => Db.Tx(() =>
    {
        if (Setting(account, "imported:" + guest) != null) return 0; int n = 0; var map = new Dictionary<string, string>(); string N(string id) => map.TryGetValue(id, out var v) ? v : map[id] = Guid.NewGuid().ToString("n");
        var have = Courses(account, true).Select(c => c.Key).ToHashSet(); foreach (var c in Courses(guest, true).Where(c => !have.Contains(c.Key))) { c.Id = N(c.Id); c.ProfileId = account; SaveCourse(c); n++; }
        foreach (var s in Sessions(guest))
        {
            var drafts = Drafts(s.Id); var subs = Submissions(s.Id); var res = Results(s.Id, true); var items = Items(s.Id); s.Id = N(s.Id); s.ProfileId = account; SaveSession(s); n++; foreach (var i in items.Values) SaveItem(s.Id, i);
            foreach (var (p, d) in drafts) Db.Exec("INSERT INTO drafts VALUES($1,$2,$3,$4)", s.Id, p, Json.To(d), Now);
            foreach (var u in subs) { Db.Exec("INSERT INTO submissions VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10)", N(u.Id), s.Id, account, u.QuestionId, u.QuestionVersion, Json.To(u.Meta), Json.To(u.Answers), u.Seconds, u.Assisted, u.Submitted); if (GetJob(u.Id) is { State: not "done" } j) Db.Exec("INSERT INTO jobs VALUES($1,$1,$2,'queued',0,NULL,NULL)", N(u.Id), Json.To(j.Parts)); }
            foreach (var r in res) Db.Exec("INSERT INTO results VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15)", N(r.Id), N(r.SubmissionId), s.Id, account, r.QuestionId, r.PartId, r.Mark.Awarded, r.Mark.Max, r.Mark.Source, r.Mark.NeedsReview, Json.To(r.Mark), r.Active, r.Supersedes == null ? null : N(r.Supersedes), r.Reason, r.Created);
        }
        foreach (var b in Bookmarks(guest)) SetBookmark(account, b, true); SetSetting(account, "imported:" + guest, Database.Time(Now)); QueueEverything(account); return n;
    });
}
