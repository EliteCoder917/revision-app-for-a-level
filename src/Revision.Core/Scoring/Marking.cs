using System.Globalization;
using System.Text.RegularExpressions;
using Revision.Core.Content;
using Revision.Core.Maths;
namespace Revision.Core.Scoring;

public enum MarkSource { Rules, Ai, Self, Manual, Unanswered }
public enum LossCause { Unanswered, Terminology, Units, Method, Arithmetic, Reasoning, Precision, Other }

public sealed class CriterionMark
{
    public string Id { get; set; } = "";
    public int Awarded { get; set; }
    public string? Evidence { get; set; }
    public string? Missed { get; set; }
}
public sealed class PartMark
{
    public string PartId { get; set; } = "";
    public int Awarded { get; set; }
    public int Max { get; set; }
    public MarkSource Source { get; set; }
    /// <summary>Needs a person to confirm. The mark is not counted until then.</summary>
    public bool NeedsReview { get; set; }
    public string? ReviewReason { get; set; }
    public List<CriterionMark> Criteria { get; set; } = [];
    public string? Feedback { get; set; }
    public string? Explanation { get; set; }
    public List<string>? Uncertainties { get; set; }
    public List<LossCause>? Causes { get; set; }
    public string? Model { get; set; }
    public int SchemeVersion { get; set; } = 1;
}

/// <summary>Deterministic marking. Returns null when the answer needs judgement.</summary>
public static partial class RuleMarker
{
    public static PartMark? Mark(Part p, StudentResponse r)
    {
        if (p.Scheme is not { } s || p.Response is not { } spec) return null;
        PartMark M(int a, string fb, LossCause? c = null) => new() { PartId = p.Id, Awarded = a, Max = p.Marks, Source = MarkSource.Rules, Feedback = fb, Causes = c is { } x && a < p.Marks ? [x] : null, Criteria = s.Criteria.Count == 1 ? [new CriterionMark { Id = s.Criteria[0].Id, Awarded = Math.Min(a, s.Criteria[0].Marks) }] : [] };
        if (r.IsBlank) return new PartMark { PartId = p.Id, Max = p.Marks, Source = MarkSource.Unanswered, Feedback = "No answer was entered.", Causes = [LossCause.Unanswered] };
        switch (spec.Type)
        {
            case ResponseType.Single:
                var right = s.Choices![0]; return r.Choices is [var one] && one == right ? M(p.Marks, "Correct.") : M(0, $"The correct answer is {right}.", LossCause.Reasoning);
            case ResponseType.Multi:
                var got = r.Choices!.Distinct().ToList(); if (got.Count > s.Choices!.Count) return M(0, $"Choose exactly {s.Choices.Count}.", LossCause.Reasoning);
                int hit = got.Count(s.Choices.Contains), award = hit == s.Choices.Count ? p.Marks : (int)Math.Floor((double)p.Marks * hit / s.Choices.Count);
                return M(award, award == p.Marks ? "Correct." : $"The correct answers are {string.Join(" and ", s.Choices)}.", LossCause.Reasoning);
            case ResponseType.Numeric when s.Value != null: return Numeric(p, s, r);
            case ResponseType.Maths when s.Expression != null:
                var line = MathSerializer.FromJson(r.Document).Lines.Select(l => MathSerializer.ToLinear(l.Row)).LastOrDefault(l => l.Trim() != "") ?? "";
                var rhs = line.Contains('=') ? line[(line.LastIndexOf('=') + 1)..] : line; var same = Equivalent(rhs, s.Expression);
                if (same == true) return M(p.Marks, "Correct."); // a wrong or unreadable final line may still earn method marks
                return p.Marks == 1 && same == false ? M(0, "That isn't equivalent to the expected answer.", LossCause.Method) : null;
            case ResponseType.Short when s.AcceptText is { Count: > 0 }:
                var t = Norm(r.LinearText); if (s.AcceptText.Any(a => Norm(a) == t)) return M(p.Marks, "Correct."); return null;
            case ResponseType.Table when s.Grid != null:
                int cells = 0, ok = 0;
                for (int i = 0; i < s.Grid.Count; i++) for (int j = 0; j < s.Grid[i].Count; j++) if (s.Grid[i][j] is { } want) { cells++; if (CellMatches(want, r.Grid?.ElementAtOrDefault(i)?.ElementAtOrDefault(j))) ok++; }
                return cells == 0 ? null : M((int)Math.Floor((double)p.Marks * ok / cells), ok == cells ? "Correct." : $"{ok} of {cells} cells are correct.", LossCause.Reasoning);
        }
        return null;
    }

    static bool CellMatches(string want, string? got) => got != null && (Norm(want) == Norm(got) || TryNumber(want, out var a) && TryNumber(got, out var b) && Math.Abs(a - b) <= Math.Abs(a) * 0.01 + 1e-12);
    public static string Norm(string s) => Ws().Replace(s.ToLowerInvariant().Replace('−', '-').Replace('’', '\''), " ").Trim().TrimEnd('.');
    [GeneratedRegex(@"\s+")] private static partial Regex Ws();

    public static bool TryNumber(string s, out double v)
    { try { v = Calculator.Eval(s); return true; } catch (CalcException) { v = 0; return false; } }

    static PartMark? Numeric(Part p, Scheme s, StudentResponse r)
    {
        var lines = MathSerializer.FromJson(r.Document).Lines.Select(l => MathSerializer.ToLinear(l.Row).Trim()).Where(l => l != "").ToList();
        var last = lines.LastOrDefault() ?? ""; if (last.Contains('=')) last = last[(last.LastIndexOf('=') + 1)..];
        if (!TryNumber(last, out var v)) return null;
        bool showedWorking = lines.Count > 1; var unit = r.Unit ?? ""; double factor = 1; bool unitOk = true;
        if (!string.IsNullOrEmpty(s.Unit) && p.Response!.UnitChoices is { Count: > 0 }) unitOk = unit == s.Unit || s.UnitFactors != null && s.UnitFactors.TryGetValue(unit, out factor);
        if (!unitOk) factor = 1;
        double want = s.Value!.Value, tol = Math.Max(s.Tolerance ?? 0, (s.RelTolerance ?? (s.Tolerance == null ? 0.005 : 0)) * Math.Abs(want)) + 1e-12 * Math.Max(1, Math.Abs(want));
        bool right = Math.Abs(v * factor - want) <= tol;
        PartMark M(int a, string fb, LossCause? c, List<CriterionMark>? cr = null) => new() { PartId = p.Id, Awarded = a, Max = p.Marks, Source = MarkSource.Rules, Feedback = fb, Causes = c is { } x ? [x] : null, Criteria = cr ?? [] };
        if (right && unitOk && (s.SigFigs == null || SigFigs(last) == s.SigFigs)) return p.Marks == 1 || showedWorking || s.Criteria.All(c => c.Kind != "M") ? M(p.Marks, "Correct.", null, s.Criteria.Select(c => new CriterionMark { Id = c.Id, Awarded = c.Marks }).ToList()) : null;
        if (right && !unitOk && p.Marks == 1) return M(0, $"The value is right but the unit should be {s.Unit}.", LossCause.Units);
        if (right && s.SigFigs is { } sf && SigFigs(last) != sf && p.Marks == 1) return M(0, $"Give your answer to {sf} significant figures.", LossCause.Precision);
        if (!right && p.Marks == 1) return M(0, Math.Abs(want) > 0 && IsPowerOfTen(v * factor / want) ? "Check the power of ten or the unit prefix." : "That isn't the expected value.", IsPowerOfTen(v * factor / want) ? LossCause.Units : LossCause.Arithmetic);
        return null; // method marks need judgement; a final number alone never earns them automatically
    }
    static bool IsPowerOfTen(double x) { if (x <= 0 || double.IsInfinity(x) || double.IsNaN(x)) return false; var l = Math.Log10(x); return Math.Abs(l) > 0.5 && Math.Abs(l - Math.Round(l)) < 0.004; }

    public static int SigFigs(string s)
    {
        s = s.Replace("−", "-").TrimStart('-', '+', ' '); var m = Regex.Match(s, @"^[\d.]+"); if (!m.Success) return 0; var d = m.Value; bool dot = d.Contains('.');
        d = d.Replace(".", "").TrimStart('0'); return dot ? d.Length : d.TrimEnd('0').Length is var n && n == 0 ? 1 : n;
    }

    /// <summary>Compares two expressions at several points. Null means they couldn't be evaluated.</summary>
    public static bool? Equivalent(string a, string b)
    {
        a = StripConstant(a); b = StripConstant(b);
        var letters = Regex.Matches(Regex.Replace(a + " " + b, "arcsin|arccos|arctan|sqrt|root|sin|cos|tan|cosec|sec|cot|ln|log|exp|abs|binom", " "), @"[A-Za-zα-ωΑ-Ω]").Select(m => m.Value).Where(x => x is not ("e" or "π")).Distinct().ToList();
        int good = 0; var rnd = new Random(7);
        for (int k = 0; k < 24 && good < 6; k++)
        {
            var v = letters.ToDictionary(l => l, _ => 0.3 + rnd.NextDouble() * 2.7);
            double x, y; try { x = Calculator.Eval(a, AngleMode.Radians, v); y = Calculator.Eval(b, AngleMode.Radians, v); } catch (CalcException) { continue; }
            if (Math.Abs(x - y) > 1e-7 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)))) return false; good++;
        }
        return good >= 3 ? true : null;
    }
    /// <summary>Writes "+ C" and "+ c" the same way so integration constants compare equal.</summary>
    static string StripConstant(string s) => Regex.Replace(s.Replace(" ", ""), @"\+[Cck]$", "+K");
}

public enum PartState { Unanswered, Draft, Queued, Marking, Marked, NeedsReview }
public sealed record ScoredPart(string QuestionId, string PartId, int Max, PartState State, int? Awarded, bool Excluded = false);
public sealed record PaperTotal(int Mark, int Max, int Pending, int Low, int High, bool Final)
{
    public double Percent => Max == 0 ? 0 : 100.0 * Mark / Max;
    public string PercentText => Percent.ToString("0.0", CultureInfo.GetCultureInfo("en-GB")) + "%";
}

public static class PaperScorer
{
    /// <summary>Adds up settled marks locally. Unsettled work widens the range and never counts as zero.</summary>
    public static PaperTotal Total(IEnumerable<ScoredPart> parts, int? paperMax = null)
    {
        var p = parts.Where(x => !x.Excluded).ToList(); int mark = p.Where(x => x.State == PartState.Marked).Sum(x => x.Awarded ?? 0);
        var open = p.Where(x => x.State != PartState.Marked).ToList();
        return new(mark, paperMax ?? p.Sum(x => x.Max), open.Count, mark, mark + open.Sum(x => x.Max), open.Count == 0);
    }

    /// <summary>In a "choose N" section, answered questions count first; the rest of the group is excluded, never zeroed.</summary>
    public static HashSet<string> ExcludedOptional(IEnumerable<(string id, string? group, bool answered)> qs, IReadOnlyDictionary<string, int>? need)
    {
        var ex = new HashSet<string>();
        foreach (var g in qs.Where(q => q.group != null).GroupBy(q => q.group!)) { int n = need?.GetValueOrDefault(g.Key, 1) ?? 1; foreach (var q in g.OrderByDescending(q => q.answered).Skip(n)) ex.Add(q.id); }
        return ex;
    }
}
