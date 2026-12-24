using Revision.Core.Ai;
using Revision.Core.Analytics;
using Revision.Core.Content;
using Revision.Core.Scoring;
using Revision.Data;
using Revision.Services;
namespace Revision.Tests;

public class JourneyTests
{
    [Fact] // brief, case 4
    public async Task Marks_arriving_out_of_order_total_11_of_15_with_no_extra_ai_calls()
    {
        using var s = Fx.NewStore(); var p = s.CreateProfile("A"); var qs = new[] { Fx.Written("q1", 2), Fx.Written("q2", 5), Fx.Written("q3", 8) }; s.Import(Fx.Pack("k", qs, paper: Fx.Paper(), b: Fx.Bounds(15, ("A", 11), ("B", 8))), "x");
        var gates = qs.ToDictionary(q => q.Id, _ => new TaskCompletionSource()); var give = new Dictionary<string, int> { ["q1"] = 2, ["q2"] = 3, ["q3"] = 6 };
        var ai = new FakeAi(async (r, _) => { await gates[r.Question.Id].Task; return new([Fx.Award(r.Parts[0].Id, give[r.Question.Id], r.Parts[0].Marks)], "fake", 1, 1); }); await using var m = new MarkingService(s, () => ai);
        var x = Fx.Session(s, p.Id, qs.Select(q => q.Id), paper: "paper1"); var runs = new List<Task>(); foreach (var q in qs) { m.Submit(x, q, Fx.Ans(q, "answer"), 10, false, "sub-" + q.Id); runs.Add(m.RunOnce()); }
        var mid = m.Outcome(x).total; Assert.False(mid.Final); Assert.Equal((0, 15, 3, 0, 15), (mid.Mark, mid.Max, mid.Pending, mid.Low, mid.High));
        gates["q3"].SetResult(); await runs[2]; Assert.Equal((6, 6, 13), (m.Outcome(x).total.Mark, m.Outcome(x).total.Low, m.Outcome(x).total.High)); gates["q1"].SetResult(); gates["q2"].SetResult(); await Task.WhenAll(runs);
        int calls = ai.Calls; Assert.Equal(3, calls); m.Finish(x, true); var (t, g) = m.Outcome(x); AnalyticsEngine.Group(s.Attempts(p.Id)); Assert.Equal((11, 15, true), (t.Mark, t.Max, t.Final)); Assert.Equal("73.3%", t.PercentText); Assert.Equal("A", g!.Grade); Assert.Equal(calls, ai.Calls);
        Assert.Equal(0, s.ApplyJob("sub-q2", [Fx.Award("q2-p", 5, 5)])); Assert.Equal(11, m.Outcome(x).total.Mark); // replay
        s.Correct(x.Id, "q2-p", Fx.Award("q2-p", 4, 5), "teacher check"); Assert.Equal(12, m.Outcome(x).total.Mark); var h = s.Results(x.Id, true).Where(r => r.PartId == "q2-p").ToList(); Assert.Equal(2, h.Count); Assert.Equal(h[0].Id, h[1].Supersedes); Assert.Single(h, r => r.Active);
    }

    [Fact] // brief, case 5
    public async Task Offline_restart_and_reconnect_lose_nothing_and_never_score_zero()
    {
        var dir = Fx.Dir(); string pid, sid; var q = Fx.Written("q1", 4);
        using (var s = Fx.NewStore(dir))
        {
            pid = s.CreateProfile("A").Id; s.Import(Fx.Pack("k", [q]), "x"); var x = Fx.Session(s, pid, ["q1"]); sid = x.Id; var off = new FakeAi((_, _) => throw new AiException(AiFailure.Offline, "offline")); await using var m = new MarkingService(s, () => off);
            m.Submit(x, q, Fx.Ans(q, "my answer"), 5, false, "one"); m.Submit(x, q, Fx.Ans(q, "double click"), 5, false, "two"); await m.RunOnce(); Assert.Single(s.Submissions(sid)); Assert.Equal(PartState.Queued, s.ScoredParts(x)[0].State); Assert.Equal((0, 4, false), (m.Outcome(x).total.Low, m.Outcome(x).total.High, m.Outcome(x).total.Final)); s.SetJob("one", "marking"); // simulate a crash mid-request
        }
        using (var s = Fx.NewStore(dir))
        {
            var ids = new List<string>(); var on = new FakeAi((r, _) => { lock (ids) ids.Add(r.RequestId); return Task.FromResult(new MarkingReply([Fx.Award("q1-p", 3, 4)], "fake", 1, 1)); }); await using var m = new MarkingService(s, () => on); m.Start(); for (int i = 0; i < 100 && s.OpenJobs().Count > 0; i++) await Task.Delay(20);
            var x = s.Session(sid)!; Assert.Equal((3, true), (m.Outcome(x).total.Mark, m.Outcome(x).total.Final)); Assert.Equal(["one"], ids); Assert.Equal("my answer", s.Submissions(sid)[0].Answers["q1-p"].LinearText); // the server charges by request ID, so one ID means one charge
        }
    }
    [Fact]
    public void Feedback_shows_at_once_in_practice_but_waits_until_a_mock_is_finished()
    { using var s = Fx.NewStore(); var p = s.CreateProfile("A"); s.Import(Fx.Pack("k", [Fx.Written("q1", 2)]), "x"); Assert.True(Fx.Session(s, p.Id, ["q1"]).FeedbackVisible); var m = Fx.Session(s, p.Id, ["q1"], SessionMode.TimedMock); Assert.False(m.FeedbackVisible); new MarkingService(s, () => null).Finish(m, true); Assert.True(m.FeedbackVisible); }

    [Fact] // brief, case 6
    public async Task Coverage_first_and_latest_attainment_and_duplicates()
    {
        using var s = Fx.NewStore(); var p = s.CreateProfile("A"); int[] max = [3, 3, 3, 3, 4, 4, 2, 2, 2, 2], got = [1, 3, 2, 2, 3, 3]; var qs = max.Select((m, i) => Fx.Written("q" + i, m)).ToList(); s.Import(Fx.Pack("k", qs), "x");
        await using var ms = new MarkingService(s, () => null); var x = Fx.Session(s, p.Id, qs.Select(q => q.Id)); for (int i = 0; i < 6; i++) { ms.Submit(x, qs[i], Fx.Ans(qs[i], "a"), 5, false, "s" + i); s.Correct(x.Id, qs[i].Id + "-p", Fx.Award(qs[i].Id + "-p", got[i], max[i]), "marked"); }
        CoverageRow Cov() => AnalyticsEngine.Coverage("c", "c", s.Questions("test-physics").Select(q => q.Q.Key), AnalyticsEngine.Group(s.Attempts(p.Id)), s.Progress(p.Id).started, s.Progress(p.Id).skipped); List<QuestionAttempt> A() => AnalyticsEngine.Group(s.Attempts(p.Id));
        Assert.Equal((6, 10), (Cov().Completed, Cov().Total)); Assert.Equal("70% (14/20)", AnalyticsEngine.Attainment(A(), AttemptChoice.First).Text);
        var r = Fx.Session(s, p.Id, ["q0"], SessionMode.Retry); ms.Submit(r, qs[0], Fx.Ans(qs[0], "better"), 5, false, "retry"); s.Correct(r.Id, "q0-p", Fx.Award("q0-p", 3, 3), "marked");
        Assert.Equal((6, 10), (Cov().Completed, Cov().Total)); Assert.Equal(70, AnalyticsEngine.Attainment(A(), AttemptChoice.First).Percent); Assert.Equal(80, AnalyticsEngine.Attainment(A(), AttemptChoice.Latest).Percent); Assert.Contains("q0", AnalyticsEngine.EverLost(A())); Assert.DoesNotContain("q0", AnalyticsEngine.StillNeedsWork(A())); Assert.Contains("q0", AnalyticsEngine.RecoveredKeys(A())); Assert.Equal(2, AnalyticsEngine.Recovered(A()));
        var dup = Fx.Written("other-id", 3); dup.CanonicalId = "q0"; s.Import(Fx.Pack("k2", [dup, Fx.Written("new", 2)]), "y"); Assert.Equal((6, 11), (Cov().Completed, Cov().Total));
    }

    [Fact] // brief, case 7
    public void Grade_edges_missing_tables_and_weighting()
    {
        var b = Fx.Bounds(80, ("A*", 60), ("A", 50), ("B", 40), ("E", 20)); foreach (var (m, g) in new[] { (60, "A*"), (59, "A"), (50, "A"), (49, "B"), (40, "B"), (39, "E"), (20, "E"), (19, "U"), (0, "U"), (80, "A*") }) Assert.Equal(g, GradeEngine.Grade(m, 80, b).Grade);
        Assert.Equal((1.0, "A*"), (GradeEngine.Grade(59, 80, b).MarksToNext, GradeEngine.Grade(59, 80, b).NextGrade)); Assert.Null(GradeEngine.Grade(50, 80, null).Grade); Assert.Null(GradeEngine.Grade(50, 75, b).Grade); Assert.Equal("B", GradeEngine.Grade(49.999, 80, b).Grade);
        Assert.NotNull(GradeEngine.Find([b], "Edexcel", "9PH0", "June", 2023, "01")); Assert.Null(GradeEngine.Find([b], "Edexcel", "9PH0", "June", 2024, "01")); Assert.Null(GradeEngine.Find([b], "Edexcel", "9PH0", "October", 2023, "01")); Assert.Null(GradeEngine.Find([b], "AQA", "9PH0", "June", 2023, "01"));
        var sub = Fx.Bounds(300, ("A", 200), ("B", 150)); Assert.Equal("A", GradeEngine.Combine([new("1", 80, 100, 1.5), new("2", 80, 150)], sub).Grade); Assert.Equal("B", GradeEngine.Combine([new("1", 79.6, 100, 1.5), new("2", 80, 150)], sub).Grade); Assert.Equal("A", GradeEngine.Combine([new("1", 79.7, 100, 1.5), new("2", 80, 150)], sub, RoundingRule.NearestWhole).Grade);
        Assert.Contains(Fx.Bounds(50, ("A", 40), ("B", 45)).Validate(), e => e.Contains("lower")); Assert.Contains(Fx.Bounds(50, ("A", 60)).Validate(), e => e.Contains("outside")); var csv = GradeEngine.ToCsv([b]); Assert.Equal(csv, GradeEngine.ToCsv(GradeEngine.FromCsv(csv))); Assert.Throws<FormatException>(() => GradeEngine.FromCsv(csv.Replace("A=50", "A=99")));
    }
    [Fact]
    public async Task Optional_questions_and_unresolved_work_never_become_zero()
    {
        using var s = Fx.NewStore(); var p = s.CreateProfile("A"); var qs = new[] { Fx.Written("q1", 4), Fx.Written("q2", 6), Fx.Written("q3", 6) }; qs[1].OptionalGroup = qs[2].OptionalGroup = "B"; var pk = Fx.Pack("k", qs); pk.Papers.Add(new Paper { Id = "pp", Title = "x", Code = "01", Year = 2023, Series = "June", MaxMark = 10, Questions = ["q1", "q2", "q3"], OptionalGroups = new() { ["B"] = 1 } }); s.Import(pk, "x");
        await using var m = new MarkingService(s, () => null); var x = Fx.Session(s, p.Id, ["q1", "q2", "q3"], SessionMode.UntimedMock, "pp"); x.OptionalGroups = new() { ["B"] = 1 }; s.SaveSession(x); m.Submit(x, qs[2], Fx.Ans(qs[2], "a"), 1, false, "z"); m.Finish(x, true); var (t, g) = m.Outcome(x);
        Assert.Equal((0, 10, 1, 6, false), (t.Mark, t.Max, t.Pending, t.High, t.Final)); Assert.Null(g!.Grade); s.Correct(x.Id, "q3-p", Fx.Award("q3-p", 5, 6), "self"); t = m.Outcome(x).total; Assert.Equal((5, 10, true), (t.Mark, t.Max, t.Final));
    }

    [Fact] // brief, case 1
    public void Profiles_and_boards_stay_separate_after_restart()
    {
        var dir = Fx.Dir(); string a, b; using (var s = Fx.NewStore(dir))
        {
            a = s.CreateProfile("Ann").Id; b = s.CreateProfile("Ben").Id; s.Import(Fx.Pack("k1", [Fx.Written("q1", 2)]), "x"); s.Import(Fx.Pack("k2", [Fx.Written("m1", 2)], "aqa-maths", "AQA"), "x"); s.SaveCourse(new StudentCourse { ProfileId = a, Info = new CourseInfo { Id = "test-physics", Board = "Edexcel" }, Target = "A" }); s.SaveCourse(new StudentCourse { ProfileId = a, Info = new CourseInfo { Id = "aqa-maths", Board = "AQA" }, Target = "B" });
            var x = Fx.Session(s, a, ["q1"]); s.SaveDraft(x.Id, "q1-p", StudentResponse.FromText("draft")); s.SetBookmark(a, "q1", true);
        }
        using (var s = Fx.NewStore(dir)) { Assert.Equal(["Edexcel", "AQA"], s.Courses(a).Select(c => c.Info.Board)); Assert.Empty(s.Courses(b)); Assert.Empty(s.Sessions(b)); Assert.Empty(s.Bookmarks(b)); Assert.Equal("draft", s.Drafts(s.Sessions(a)[0].Id)["q1-p"].LinearText); Assert.Contains("q1", s.Progress(a).started); s.DeleteProfile(a); Assert.Equal(0L, s.Db.Scalar<long>("SELECT COUNT(*) FROM drafts")); }
    }
    [Fact]
    public async Task Updated_pack_keeps_old_attempts_scores_and_wording()
    {
        using var s = Fx.NewStore(); var p = s.CreateProfile("A"); var q = Fx.Written("q1", 2); s.Import(Fx.Pack("k", [q, Fx.Written("gone", 1)]), "x"); await using var m = new MarkingService(s, () => null); var x = Fx.Session(s, p.Id, ["q1"]); m.Submit(x, q, Fx.Ans(q, "a"), 1, false, "s"); s.Correct(x.Id, "q1-p", Fx.Award("q1-p", 2, 2), "ok");
        var q2 = Fx.Written("q1", 3); q2.Parts[0].Blocks = [Block.T("Corrected wording")]; var sum = s.Import(Fx.Pack("k", [q2]), "y"); Assert.Equal((0, 1, 1), (sum.Added, sum.Updated, sum.Retired)); Assert.Equal(2, m.Outcome(x).total.Max); Assert.Equal(2, m.Outcome(x).total.Mark); Assert.StartsWith("Explain", s.Question("q1", 1)!.Q.Parts[0].Blocks[0].Text); Assert.Equal("Corrected wording", s.Question("q1")!.Q.Parts[0].Blocks[0].Text);
    }
    [Fact]
    public void Old_database_is_backed_up_then_migrated()
    {
        var f = Path.Combine(Fx.Dir(), "t.db"); using (var c = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=" + f + ";Pooling=False")) { c.Open(); var k = c.CreateCommand(); k.CommandText = Database.Migrations[0] + "PRAGMA user_version=1; INSERT INTO profiles(id,name,colour,created) VALUES('p','Old','#000','2024-01-01T00:00:00Z');"; k.ExecuteNonQuery(); }
        using var d = new Database(f); Assert.Equal(Database.Migrations.Length, d.SchemaVersion); Assert.True(File.Exists(d.LastBackup)); Assert.Equal("Old", new Store(d).Profiles()[0].Name);
    }
    [Fact]
    public void Pack_files_detect_damage()
    { var f = Path.Combine(Fx.Dir(), "a.revpack"); var p = Fx.Pack("k", [Fx.Written("q1", 2)]); p.Assets["a.png"] = [1, 2, 3]; PackFile.Write(p, f); Assert.Equal(3, PackFile.Read(f).Assets["a.png"].Length); using (var z = System.IO.Compression.ZipFile.Open(f, System.IO.Compression.ZipArchiveMode.Update)) { z.GetEntry("assets/a.png")!.Delete(); using var w = z.CreateEntry("assets/a.png").Open(); w.Write([9, 9, 9]); } Assert.Throws<PackException>(() => PackFile.Read(f)); File.WriteAllText(f, "nope"); Assert.Throws<PackException>(() => PackFile.Read(f)); }

    [Fact]
    public void Recommendations_explain_themselves_and_mastery_needs_time()
    {
        var now = new DateTime(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc); QuestionAttempt At(string k, int a, int m, int days, string t = "t1") => new("s" + days + k, k, k, null, [t], m, a, now.AddDays(-days), 60, false, false, Provenance.Original, 2, a < m ? [LossCause.Units] : [], [new PartAttempt("s", k, k, k + "-p", null, [t], m, a, now.AddDays(-days), 60, false, false, Provenance.Original, ResponseType.Extended, 2, a < m ? [LossCause.Units] : [], MarkSource.Self)]);
        var h = new[] { At("a", 1, 4, 2), At("b", 1, 4, 2), At("c", 0, 4, 2) }; var r = Recommender.Build([new("a", ["t1"], 4, 2), new("b", ["t1"], 4, 2), new("c", ["t1"], 4, 2), new("d", ["t2"], 4, 2)], [new Topic { Id = "t1", Name = "Mechanics" }, new Topic { Id = "t2", Name = "Waves" }], h, now);
        Assert.All(r, x => Assert.NotEmpty(x.Why)); Assert.Contains(r, x => x.Kind == "Weak topic"); Assert.Contains(r, x => x.Kind == "New" && x.QuestionKeys.Contains("d")); Assert.Contains(r, x => x.Kind == "Recurring error");
        Assert.Equal("Secure so far", AnalyticsEngine.Mastery([At("a", 4, 4, 0), At("b", 4, 4, 0), At("c", 4, 4, 0)]).level); Assert.Equal("Mastered", AnalyticsEngine.Mastery([At("a", 4, 4, 10), At("b", 4, 4, 5), At("c", 4, 4, 0)]).level); Assert.Equal("Not enough data", AnalyticsEngine.Mastery([At("a", 4, 4, 0)]).level);
    }
}
