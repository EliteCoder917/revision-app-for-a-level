namespace Revision.Core.Scoring;

public enum BoundaryType { NotionalComponent, Subject, Custom, Example }
public sealed class Threshold { public string Grade { get; set; } = ""; public double Min { get; set; } }

public sealed class BoundarySet
{
    public string Id { get; set; } = "";
    public int Version { get; set; } = 1;
    public string Board { get; set; } = "";
    public string Qualification { get; set; } = "A level";
    public string Subject { get; set; } = "";
    public string Specification { get; set; } = "";
    public string Series { get; set; } = "";
    public int Year { get; set; }
    /// <summary>Paper or component code. Empty for whole-subject boundaries.</summary>
    public string Component { get; set; } = "";
    public string? Variant { get; set; }
    public double MaxMark { get; set; }
    public BoundaryType Type { get; set; }
    public string Source { get; set; } = "";
    public List<Threshold> Thresholds { get; set; } = [];

    public List<string> Validate()
    {
        var e = new List<string>();
        if (MaxMark <= 0) e.Add("the maximum mark must be above 0.");
        if (Thresholds.Count == 0) e.Add("there are no grade thresholds.");
        if (Type != BoundaryType.Custom && Source.Trim() == "") e.Add("the source is missing.");
        for (int i = 0; i < Thresholds.Count; i++)
        {
            var t = Thresholds[i];
            if (t.Min < 0 || t.Min > MaxMark) e.Add($"grade {t.Grade} is outside 0 to {MaxMark}.");
            if (i > 0 && t.Min >= Thresholds[i - 1].Min) e.Add($"grade {t.Grade} must be lower than grade {Thresholds[i - 1].Grade}.");
        }
        if (Thresholds.Select(t => t.Grade).Distinct().Count() != Thresholds.Count) e.Add("a grade is listed twice.");
        return e;
    }
}

public sealed record GradeOutcome(string? Grade, string Label, string Explanation, double Mark, double Max, string? NextGrade, double? MarksToNext, string? BoundaryId, int? BoundaryVersion)
{ public double Percent => Max == 0 ? 0 : Mark / Max * 100; }

public sealed record ComponentScore(string Code, double Mark, double Max, double Factor = 1);
public enum RoundingRule { None, NearestWhole, NearestWholePerComponent }

public static class GradeEngine
{
    /// <summary>Exact match only. Another year or series is never substituted.</summary>
    public static BoundarySet? Find(IEnumerable<BoundarySet> sets, string board, string spec, string? series, int year, string component, string? variant = null) =>
        sets.Where(b => b.Board == board && b.Specification == spec && b.Year == year && b.Component == component && string.Equals(b.Series, series ?? "", StringComparison.OrdinalIgnoreCase) && (b.Variant ?? "") == (variant ?? ""))
            .OrderByDescending(b => b.Version).FirstOrDefault();

    public static GradeOutcome Grade(double mark, double max, BoundarySet? b)
    {
        var pct = max == 0 ? 0 : mark / max * 100;
        if (b == null) return new(null, "No grade available", $"There are no published boundaries for this exact paper, so only your marks are shown ({pct:0.#}%).", mark, max, null, null, null, null);
        if (Math.Abs(b.MaxMark - max) > 1e-9) return new(null, "No grade available", $"These boundaries are out of {b.MaxMark:0.#}, but this work is out of {max:0.#}, so they can't be applied.", mark, max, null, null, b.Id, b.Version);
        string? grade = null, next = null; double? gap = null;
        foreach (var t in b.Thresholds) { if (mark + 1e-9 >= t.Min) { grade = t.Grade; break; } next = t.Grade; gap = t.Min - mark; }
        var label = b.Type switch { BoundaryType.NotionalComponent => "Estimated paper grade", BoundaryType.Subject => "Estimated overall grade", BoundaryType.Custom => "Grade on your custom scale", _ => "Example grade" };
        var why = b.Type switch
        {
            BoundaryType.NotionalComponent => "Based on the exam board's published guide for this paper. Official grades use your total across every paper.",
            BoundaryType.Subject => "Based on the published subject boundaries. This isn't an official result.",
            BoundaryType.Custom => "Based on thresholds you chose.", _ => "This is made-up example data for trying out the app."
        };
        return new(grade ?? "U", label, why, mark, max, next, gap, b.Id, b.Version);
    }

    /// <summary>Weights component marks and applies the qualification's rounding rule before grading.</summary>
    public static GradeOutcome Combine(IReadOnlyList<ComponentScore> parts, BoundarySet? b, RoundingRule rule = RoundingRule.None)
    {
        double R(double v) => Math.Round(v, 0, MidpointRounding.AwayFromZero);
        double mark = parts.Sum(p => rule == RoundingRule.NearestWholePerComponent ? R(p.Mark * p.Factor) : p.Mark * p.Factor), max = parts.Sum(p => p.Max * p.Factor);
        return Grade(rule == RoundingRule.NearestWhole ? R(mark) : mark, max, b);
    }

    // ---- CSV: Board,Qualification,Subject,Specification,Series,Year,Component,Variant,MaxMark,Type,Source,Grades...  e.g. "A*=81;A=70"
    public const string CsvHeader = "Board,Qualification,Subject,Specification,Series,Year,Component,Variant,MaxMark,Type,Source,Thresholds";
    public static string ToCsv(IEnumerable<BoundarySet> s) => CsvHeader + "\n" + string.Join("\n", s.Select(b => string.Join(",", new[] { b.Board, b.Qualification, b.Subject, b.Specification, b.Series, b.Year.ToString(), b.Component, b.Variant ?? "", b.MaxMark.ToString("0.##"), b.Type.ToString(), b.Source, string.Join(";", b.Thresholds.Select(t => $"{t.Grade}={t.Min:0.##}")) }.Select(Q))));
    static string Q(string v) => v.IndexOfAny([',', '"', '\n']) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    public static List<BoundarySet> FromCsv(string text)
    {
        var list = new List<BoundarySet>(); var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || !lines[0].TrimStart('\uFEFF').StartsWith("Board,")) throw new FormatException("The first row must be: " + CsvHeader);
        for (int n = 1; n < lines.Length; n++)
        {
            var c = Split(lines[n]); if (c.Count < 12) throw new FormatException($"Row {n + 1} needs 12 columns.");
            try
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                var b = new BoundarySet { Board = c[0], Qualification = c[1], Subject = c[2], Specification = c[3], Series = c[4], Year = int.Parse(c[5], inv), Component = c[6], Variant = c[7] == "" ? null : c[7], MaxMark = double.Parse(c[8], inv), Type = Enum.Parse<BoundaryType>(c[9], true), Source = c[10], Thresholds = c[11].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(t => { var p = t.Split('='); return new Threshold { Grade = p[0].Trim(), Min = double.Parse(p[1], inv) }; }).ToList() };
                b.Id = $"{b.Board}-{b.Specification}-{b.Component}-{b.Series}-{b.Year}-{b.Variant}".ToLowerInvariant().Replace(' ', '-').TrimEnd('-');
                var e = b.Validate(); if (e.Count > 0) throw new FormatException(string.Join(" ", e)); list.Add(b);
            }
            catch (Exception x) when (x is FormatException or ArgumentException or IndexOutOfRangeException) { throw new FormatException($"Row {n + 1}: {x.Message}"); }
        }
        return list;
    }
    public static List<string> Split(string l)
    {
        var r = new List<string>(); var sb = new System.Text.StringBuilder(); bool q = false;
        for (int i = 0; i < l.Length; i++) { char ch = l[i]; if (q) { if (ch == '"') { if (i + 1 < l.Length && l[i + 1] == '"') { sb.Append('"'); i++; } else q = false; } else sb.Append(ch); } else if (ch == '"') q = true; else if (ch == ',') { r.Add(sb.ToString()); sb.Clear(); } else sb.Append(ch); }
        r.Add(sb.ToString()); return r;
    }
}
