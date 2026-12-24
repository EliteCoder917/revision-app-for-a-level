using Revision.Core.Content;
using Revision.Core.Scoring;
namespace Revision.Core.Analytics;

/// <summary>One settled or pending part from one submission.</summary>
public sealed record PartAttempt(string SessionId, string QuestionKey, string QuestionId, string PartId, string? PaperId, IReadOnlyList<string> Topics, int Max, int? Awarded,
    DateTime SubmittedUtc, double Seconds, bool Assisted, bool Timed, Provenance Source, ResponseType Type, int Difficulty, IReadOnlyList<LossCause> Causes, MarkSource? MarkSource);

/// <summary>All parts of one question from one sitting. Null marks means at least one part is unresolved.</summary>
public sealed record QuestionAttempt(string SessionId, string Key, string QuestionId, string? PaperId, IReadOnlyList<string> Topics, int Max, int? Awarded, DateTime At, double Seconds,
    bool Assisted, bool Timed, Provenance Source, int Difficulty, IReadOnlyList<LossCause> Causes, IReadOnlyList<PartAttempt> Parts)
{ public bool Settled => Awarded != null; public bool Full => Awarded == Max; public bool Lost => Awarded is { } a && a < Max; }

public enum AttemptChoice { First, Latest, Best }
public sealed class AnalyticsFilter
{
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public string? Topic { get; set; }
    public string? PaperId { get; set; }
    public Provenance? Source { get; set; }
    public bool? Timed { get; set; }
    /// <summary>Assisted work is left out of attainment unless this is set.</summary>
    public bool IncludeAssisted { get; set; }
    public AttemptChoice Choice { get; set; } = AttemptChoice.Latest;
}
public sealed record Ratio(int Num, int Den) { public double? Percent => Den == 0 ? null : 100.0 * Num / Den; public string Text => Den == 0 ? "No data yet" : $"{Percent:0.#}% ({Num}/{Den})"; }
public sealed record CoverageRow(string Id, string Name, int Completed, int Started, int Skipped, int Unseen, int Total) { public Ratio Ratio => new(Completed, Total); }
public sealed record TopicStat(string Id, string Name, Ratio Coverage, Ratio Attainment, int Attempts, string Mastery, string MasteryReason);
public sealed record TrendPoint(DateTime Day, double Percent, int Max, int Questions);

public static class AnalyticsEngine
{
    public static List<QuestionAttempt> Group(IEnumerable<PartAttempt> parts) => parts.GroupBy(p => (p.SessionId, p.QuestionKey)).Select(g =>
    {
        var l = g.ToList(); var f = l[0];
        return new QuestionAttempt(f.SessionId, f.QuestionKey, f.QuestionId, f.PaperId, l.SelectMany(x => x.Topics).Distinct().ToList(), l.Sum(x => x.Max), l.Any(x => x.Awarded == null) ? null : l.Sum(x => x.Awarded!.Value),
            l.Max(x => x.SubmittedUtc), l.Sum(x => x.Seconds), l.Any(x => x.Assisted), f.Timed, f.Source, f.Difficulty, l.SelectMany(x => x.Causes).Distinct().ToList(), l);
    }).OrderBy(q => q.At).ToList();

    public static IEnumerable<QuestionAttempt> Filter(IEnumerable<QuestionAttempt> a, AnalyticsFilter f) => a.Where(q =>
        (f.From == null || q.At >= f.From) && (f.To == null || q.At < f.To) && (f.Topic == null || q.Topics.Contains(f.Topic)) && (f.PaperId == null || q.PaperId == f.PaperId)
        && (f.Source == null || q.Source == f.Source) && (f.Timed == null || q.Timed == f.Timed) && (f.IncludeAssisted || !q.Assisted));

    /// <summary>One attempt per unique question, so repeats and duplicate packs never double-count.</summary>
    public static List<QuestionAttempt> Select(IEnumerable<QuestionAttempt> a, AttemptChoice c) => a.Where(q => q.Settled).GroupBy(q => q.Key).Select(g => c switch
    {
        AttemptChoice.First => g.MinBy(q => q.At)!, AttemptChoice.Latest => g.MaxBy(q => q.At)!, _ => g.OrderByDescending(q => (double)q.Awarded! / Math.Max(1, q.Max)).ThenBy(q => q.At).First()
    }).ToList();

    public static Ratio Attainment(IEnumerable<QuestionAttempt> a, AttemptChoice c) { var s = Select(a, c); return new(s.Sum(q => q.Awarded!.Value), s.Sum(q => q.Max)); }

    /// <param name="keys">Unique question keys available.</param>
    public static CoverageRow Coverage(string id, string name, IEnumerable<string> keys, IReadOnlyCollection<QuestionAttempt> all, ISet<string> started, ISet<string> skipped)
    {
        var k = keys.ToHashSet(); var done = all.Select(q => q.Key).Where(k.Contains).ToHashSet(); int st = k.Count(x => !done.Contains(x) && started.Contains(x)), sk = k.Count(x => !done.Contains(x) && !started.Contains(x) && skipped.Contains(x));
        return new(id, name, done.Count, st, sk, k.Count - done.Count - st - sk, k.Count);
    }

    public static (int zero, int partial, int full) Distribution(IEnumerable<QuestionAttempt> a) { var l = a.Where(q => q.Settled).ToList(); return (l.Count(q => q.Awarded == 0), l.Count(q => q.Awarded > 0 && q.Awarded < q.Max), l.Count(q => q.Full)); }
    public static int Recovered(IReadOnlyCollection<QuestionAttempt> a) { var f = Select(a, AttemptChoice.First).ToDictionary(q => q.Key); return Select(a, AttemptChoice.Latest).Sum(q => Math.Max(0, q.Awarded!.Value - f[q.Key].Awarded!.Value)); }

    public static HashSet<string> EverLost(IEnumerable<QuestionAttempt> a) => a.Where(q => q.Lost).Select(q => q.Key).ToHashSet();
    public static HashSet<string> StillNeedsWork(IEnumerable<QuestionAttempt> a) => Select(a, AttemptChoice.Latest).Where(q => q.Lost).Select(q => q.Key).ToHashSet();
    public static HashSet<string> RecoveredKeys(IReadOnlyCollection<QuestionAttempt> a) { var l = EverLost(a); l.ExceptWith(StillNeedsWork(a)); return l; }

    public static List<TrendPoint> Trend(IEnumerable<QuestionAttempt> a) => a.Where(q => q.Settled).GroupBy(q => q.At.ToLocalTime().Date).OrderBy(g => g.Key).Select(g => new TrendPoint(g.Key, 100.0 * g.Sum(q => q.Awarded!.Value) / Math.Max(1, g.Sum(q => q.Max)), g.Sum(q => q.Max), g.Count())).ToList();
    public static double? SecondsPerMark(IEnumerable<QuestionAttempt> a) { var l = a.Where(q => q.Settled && q.Seconds > 0).ToList(); return l.Count < 3 ? null : l.Sum(q => q.Seconds) / l.Sum(q => q.Max); }
    public static int Streak(IEnumerable<QuestionAttempt> a, DateTime today) { var d = a.Select(q => q.At.ToLocalTime().Date).ToHashSet(); var t = d.Contains(today.Date) ? today.Date : today.Date.AddDays(-1); int n = 0; while (d.Contains(t)) { n++; t = t.AddDays(-1); } return n; }
    /// <summary>Marks on repeats made at least a week after the previous attempt.</summary>
    public static Ratio Retention(IEnumerable<QuestionAttempt> a) { int n = 0, d = 0; foreach (var g in a.Where(q => q.Settled).GroupBy(q => q.Key)) { var l = g.OrderBy(q => q.At).ToList(); for (int i = 1; i < l.Count; i++) if ((l[i].At - l[i - 1].At).TotalDays >= 7) { n += l[i].Awarded!.Value; d += l[i].Max; } } return new(n, d); }
    public static List<(LossCause cause, int marks, List<string> keys)> Mistakes(IEnumerable<QuestionAttempt> a) => a.SelectMany(q => q.Parts.Where(p => p.Awarded is { } w && w < p.Max).SelectMany(p => (p.Causes.Count > 0 ? p.Causes : [LossCause.Other]).Take(1).Select(c => (c, lost: p.Max - p.Awarded!.Value, q.Key))))
        .GroupBy(x => x.c).Select(g => (g.Key, g.Sum(x => x.lost), g.Select(x => x.Key).Distinct().ToList())).OrderByDescending(x => x.Item2).ToList();

    /// <summary>Mastery needs repeated, unassisted success on different days, not just completion.</summary>
    public static (string level, string why) Mastery(IReadOnlyCollection<QuestionAttempt> topicAttempts)
    {
        var a = topicAttempts.Where(q => q.Settled && !q.Assisted).ToList(); if (a.Count == 0) return ("Not started", "No marked work yet.");
        var latest = Select(a, AttemptChoice.Latest); int max = latest.Sum(q => q.Max); double pct = 100.0 * latest.Sum(q => q.Awarded!.Value) / Math.Max(1, max); int days = a.Select(q => q.At.Date).Distinct().Count(); double span = (a.Max(q => q.At) - a.Min(q => q.At)).TotalDays;
        if (a.Count < 3 || max < 8) return ("Not enough data", $"Only {a.Count} marked question{(a.Count == 1 ? "" : "s")} so far.");
        if (pct >= 85 && days >= 3 && span >= 7) return ("Mastered", $"{pct:0}% on your latest attempts, across {days} days.");
        if (pct >= 85) return ("Secure so far", $"{pct:0}%, but it needs repeating on more days before it counts as mastered.");
        return pct >= 60 ? ("Developing", $"{pct:0}% on your latest attempts.") : ("Needs work", $"{pct:0}% on your latest attempts.");
    }
}

public sealed record Recommendation(string Kind, string Title, string Why, List<string> QuestionKeys, int Marks, double Score) { public string Size => $"{QuestionKeys.Count} question{(QuestionKeys.Count == 1 ? "" : "s")}, {Marks} mark{(Marks == 1 ? "" : "s")}"; }
public sealed record PoolQuestion(string Key, IReadOnlyList<string> Topics, int Marks, int Difficulty);

public static class Recommender
{
    static readonly int[] Gaps = [1, 3, 7, 16, 35];
    /// <summary>Next review date, spaced further apart after each full-mark attempt and reset by a loss.</summary>
    public static DateTime Due(IEnumerable<QuestionAttempt> sameQuestion) { int run = 0; DateTime last = default; foreach (var q in sameQuestion.Where(q => q.Settled).OrderBy(q => q.At)) { run = q.Full ? run + 1 : 0; last = q.At; } return last.AddDays(Gaps[Math.Min(run, Gaps.Length - 1)]); }

    public static List<Recommendation> Build(IReadOnlyCollection<PoolQuestion> pool, IReadOnlyList<Topic> topics, IReadOnlyCollection<QuestionAttempt> history, DateTime now, int minutes = 30, DateTime? exam = null, double targetPercent = 75)
    {
        var r = new List<Recommendation>(); var by = pool.GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.First()); int budget = Math.Max(4, minutes); // about a mark a minute
        List<string> Fit(IEnumerable<string> k) { int m = 0; var l = new List<string>(); foreach (var x in k.Distinct()) if (by.TryGetValue(x, out var q)) { if (l.Count > 0 && m + q.Marks > budget) continue; l.Add(x); m += q.Marks; if (m >= budget) break; } return l; }
        void Add(string kind, string title, string why, IEnumerable<string> keys, double score) { var l = Fit(keys); if (l.Count > 0) r.Add(new(kind, title, why, l, l.Sum(k => by[k].Marks), score)); }
        double? days = exam is { } e ? (e - now).TotalDays : null; bool soon = days is >= 0 and < 21;
        var due = history.Where(q => by.ContainsKey(q.Key)).GroupBy(q => q.Key).Where(g => g.Any(q => q.Settled)).Select(g => (g.Key, due: Due(g))).Where(x => x.due <= now).OrderBy(x => x.due).ToList();
        if (due.Count > 0) Add("Review", "Questions due for review", $"{due.Count} question{(due.Count == 1 ? " is" : "s are")} due, spaced so you revisit work just before you'd forget it.", due.Select(d => d.Key), 60 + Math.Min(20, due.Count));
        var need = AnalyticsEngine.StillNeedsWork(history);
        foreach (var t in topics.Where(t => t.Level == "topic"))
        {
            var ids = Under(topics, t.Id); var qs = by.Values.Where(q => q.Topics.Any(ids.Contains)).ToList(); if (qs.Count == 0) continue;
            var h = history.Where(q => q.Topics.Any(ids.Contains) && q.Settled && !q.Assisted).ToList(); var unseen = qs.Where(q => h.All(a => a.Key != q.Key)).OrderBy(q => q.Difficulty).Select(q => q.Key).ToList();
            if (h.Count == 0) { Add("New", $"Start {t.Name}", soon ? $"Your exam is in {days:0} days and you haven't tried this topic." : "You haven't tried any questions on this topic yet.", unseen, soon ? 58 : 35); continue; }
            var att = AnalyticsEngine.Attainment(h, AttemptChoice.Latest); double gap = targetPercent - (att.Percent ?? 0);
            if (gap > 0) Add("Weak topic", t.Name, $"You're on {att.Text} here, below your {targetPercent:0}% target.", qs.Where(q => need.Contains(q.Key)).Select(q => q.Key).Concat(unseen), 50 + gap / 2 + (soon ? 10 : 0));
        }
        var cause = AnalyticsEngine.Mistakes(history.Where(q => q.At > now.AddDays(-30))).FirstOrDefault(m => m.keys.Count >= 3 && m.cause != LossCause.Other);
        if (cause.keys != null) Add("Recurring error", $"Fix {CauseName(cause.cause).ToLowerInvariant()} slips", $"You lost {cause.marks} marks this way across {cause.keys.Count} questions in the last month.", cause.keys, 55);
        return r.OrderByDescending(x => x.Score).ThenBy(x => x.Title, StringComparer.Ordinal).ToList();
    }
    public static HashSet<string> Under(IReadOnlyList<Topic> all, string id) { var s = new HashSet<string> { id }; bool more = true; while (more) { more = false; foreach (var t in all) if (t.Parent != null && s.Contains(t.Parent) && s.Add(t.Id)) more = true; } return s; }
    public static string CauseName(LossCause c) => c switch { LossCause.Unanswered => "Left blank", LossCause.Terminology => "Missing key terms", LossCause.Units => "Units and powers of ten", LossCause.Method => "Method", LossCause.Arithmetic => "Arithmetic", LossCause.Reasoning => "Reasoning", LossCause.Precision => "Rounding and precision", _ => "Other" };
}
