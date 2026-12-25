using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Revision.Core.Maths;

/// <summary>Lossless JSON storage for expressions, plus linear text and LaTeX export.</summary>
public static class MathSerializer
{
    public const int Version = 1;

    public static string ToJson(AnswerDocument d) => new JsonObject
    {
        ["v"] = Version,
        ["lines"] = new JsonArray(d.Lines.Select(l => (JsonNode)new JsonObject { ["m"] = l.IsMaths, ["r"] = Row(l.Row) }).ToArray())
    }.ToJsonString();

    public static AnswerDocument FromJson(string? json, bool defaultMaths = false)
    {
        if (string.IsNullOrWhiteSpace(json)) return AnswerDocument.Empty(defaultMaths);
        var o = JsonNode.Parse(json)!.AsObject();
        if ((int?)o["v"] is not (>= 1 and <= Version)) throw new InvalidDataException("This answer was saved by a newer version of the app.");
        var d = new AnswerDocument();
        foreach (var l in o["lines"]!.AsArray()) d.Lines.Add(new AnswerLine((bool)l!["m"]!, ReadRow(l["r"])));
        if (d.Lines.Count == 0) d.Lines.Add(new AnswerLine(defaultMaths));
        return d;
    }

    static JsonArray Row(MathRow r)
    {
        var a = new JsonArray();
        if (r.OpenedByParen) a.Add("(");
        foreach (var n in r.Items) a.Add(Node(n));
        return a;
    }
    static JsonNode? Opt(MathRow? r) => r == null ? null : Row(r);

    static JsonNode Node(MathNode n) => n switch
    {
        Sym s => new JsonObject { [s.Prose ? "t" : "s"] = s.Text },
        Fraction f => new JsonObject { ["k"] = "frac", ["a"] = Row(f.Num), ["b"] = Row(f.Den) },
        Script s => new JsonObject { ["k"] = "script", ["a"] = Opt(s.Sup), ["b"] = Opt(s.Sub) },
        Root r => new JsonObject { ["k"] = "root", ["a"] = Row(r.Body), ["b"] = Opt(r.Index) },
        Fence f => new JsonObject { ["k"] = "fence", ["x"] = f.Kind, ["a"] = Row(f.Body), ["b"] = Opt(f.Second) },
        Column c => new JsonObject { ["k"] = "col", ["r"] = new JsonArray(c.Rows.Select(r => (JsonNode)Row(r)).ToArray()) },
        BigOp b => new JsonObject { ["k"] = "big", ["x"] = b.Kind, ["a"] = Opt(b.Lower), ["b"] = Opt(b.Upper), ["c"] = Row(b.Body), ["d"] = Opt(b.Var) },
        Derivative d => new JsonObject { ["k"] = "deriv", ["a"] = Opt(d.Order), ["b"] = Row(d.Var), ["c"] = Row(d.Body) },
        Accent a => new JsonObject { ["k"] = "accent", ["x"] = a.Kind, ["a"] = Row(a.Body) },
        InlineMath m => new JsonObject { ["k"] = "inline", ["a"] = Row(m.Body) },
        _ => throw new NotSupportedException(n.GetType().Name)
    };

    static MathRow ReadRow(JsonNode? j)
    {
        var r = new MathRow();
        foreach (var e in j!.AsArray())
            if (e is JsonValue) r.OpenedByParen = true; else r.Add(ReadNode(e!.AsObject()));
        return r;
    }
    static MathRow? OptRow(JsonNode? j) => j == null ? null : ReadRow(j);

    static MathNode ReadNode(JsonObject o)
    {
        if (o["s"] is { } s) return new Sym((string)s!);
        if (o["t"] is { } t) return new Sym((string)t!, true);
        var x = (string?)o["x"] ?? "";
        return (string?)o["k"] switch
        {
            "frac" => new Fraction(ReadRow(o["a"]), ReadRow(o["b"])),
            "script" => new Script(OptRow(o["a"]), OptRow(o["b"])),
            "root" => new Root(ReadRow(o["a"]), OptRow(o["b"])),
            "fence" => new Fence(x, ReadRow(o["a"]), OptRow(o["b"])),
            "col" => new Column(o["r"]!.AsArray().Select(ReadRow)),
            "big" => new BigOp(x, OptRow(o["a"]), OptRow(o["b"]), ReadRow(o["c"]), OptRow(o["d"])),
            "deriv" => new Derivative(OptRow(o["a"]), ReadRow(o["b"]), ReadRow(o["c"])),
            "accent" => new Accent(x, ReadRow(o["a"])),
            "inline" => new InlineMath(ReadRow(o["a"])),
            var k => throw new InvalidDataException($"Unknown maths element '{k}'.")
        };
    }

    // ---------- linear text (readable by screen readers, editable, and parseable by LinearParser) ----------
    public static string ToLinear(AnswerDocument d) => string.Join("\n", d.Lines.Select(l => ToLinear(l.Row)));

    public static string ToLinear(MathRow r)
    {
        var sb = new StringBuilder(); MathNode? before = null;
        foreach (var n in r.Items)
        {
            var s = Linear(n);
            // keep function names and letters apart so "x" next to "sin" stays readable and reparses
            if (sb.Length > 0 && s.Length > 0 && (NeedsSpace(sb[^1], s, n) || before is Sym { IsFunction: true } && char.IsLetter(s[0]))) sb.Append(' ');
            sb.Append(s); before = n;
        }
        return sb.ToString();
    }
    static bool NeedsSpace(char prev, string s, MathNode n) =>
        char.IsLetter(prev) && char.IsLetter(s[0]) && (n is Sym { IsFunction: true } or Root or BigOp or Derivative or Accent or Fence or Column);

    static string Linear(MathNode n) => n switch
    {
        Sym s => s.Prose ? s.Text : s.IsFunction ? s.Text : s.Text,
        Fraction f => $"(({ToLinear(f.Num)})/({ToLinear(f.Den)}))",
        Script s => (s.Sub != null ? $"_({ToLinear(s.Sub)})" : "") + (s.Sup != null ? $"^({ToLinear(s.Sup)})" : ""),
        Root r => r.Index == null ? $"sqrt({ToLinear(r.Body)})" : $"root({ToLinear(r.Index)},{ToLinear(r.Body)})",
        Fence f => f.Kind == "binom" ? $"binom({ToLinear(f.Body)},{ToLinear(f.Second!)})" : $"{f.Kind}({ToLinear(f.Body)})",
        Column c => $"col({string.Join(",", c.Rows.Select(ToLinear))})",
        BigOp b => b.Kind + "(" + string.Join(",", b.Slots.Select(ToLinear)) + ")" + (b.Kind == "int" && b.Lower == null ? "" : ""),
        Derivative d => d.Order == null ? $"diff({ToLinear(d.Var)},{ToLinear(d.Body)})" : $"diffn({ToLinear(d.Order)},{ToLinear(d.Var)},{ToLinear(d.Body)})",
        Accent a => $"{a.Kind}({ToLinear(a.Body)})",
        InlineMath m => $"⟦{ToLinear(m.Body)}⟧",
        _ => ""
    };

    // ---------- LaTeX ----------
    static readonly Dictionary<string, string> Tex = new()
    {
        ["×"] = "\\times ", ["÷"] = "\\div ", ["−"] = "-", ["≤"] = "\\le ", ["≥"] = "\\ge ", ["≠"] = "\\ne ", ["±"] = "\\pm ", ["∞"] = "\\infty ",
        ["π"] = "\\pi ", ["θ"] = "\\theta ", ["α"] = "\\alpha ", ["β"] = "\\beta ", ["γ"] = "\\gamma ", ["δ"] = "\\delta ", ["Δ"] = "\\Delta ", ["λ"] = "\\lambda ",
        ["μ"] = "\\mu ", ["ρ"] = "\\rho ", ["σ"] = "\\sigma ", ["Σ"] = "\\Sigma ", ["φ"] = "\\phi ", ["Φ"] = "\\Phi ", ["ω"] = "\\omega ", ["Ω"] = "\\Omega ", ["ε"] = "\\varepsilon ",
        ["η"] = "\\eta ", ["τ"] = "\\tau ", ["ψ"] = "\\psi ", ["→"] = "\\to ", ["≈"] = "\\approx ", ["∝"] = "\\propto ", ["·"] = "\\cdot ", ["°"] = "^{\\circ}", ["∴"] = "\\therefore ",
        ["%"] = "\\%", ["{"] = "\\{", ["}"] = "\\}", ["⇒"] = "\\Rightarrow ", ["∈"] = "\\in "
    };
    static readonly HashSet<string> TexFn = ["sin", "cos", "tan", "sec", "csc", "cot", "ln", "log", "exp", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh"];

    public static string ToLatex(AnswerDocument d) => string.Join("\n", d.Lines.Select(l => l.IsMaths ? "$" + ToLatex(l.Row) + "$" : ToLatex(l.Row)));
    public static string ToLatex(MathRow r) => string.Concat(r.Items.Select(Latex)).Trim();
    static string Latex(MathNode n) => n switch
    {
        Sym { Prose: true } s => s.Text,
        Sym s => TexFn.Contains(s.Text) ? "\\" + s.Text + " " : Tex.TryGetValue(s.Text, out var t) ? t : s.IsFunction ? $"\\mathrm{{{s.Text}}}" : s.Text,
        Fraction f => $"\\frac{{{ToLatex(f.Num)}}}{{{ToLatex(f.Den)}}}",
        Script s => (s.Sub != null ? $"_{{{ToLatex(s.Sub)}}}" : "") + (s.Sup != null ? $"^{{{ToLatex(s.Sup)}}}" : ""),
        Root r => r.Index == null ? $"\\sqrt{{{ToLatex(r.Body)}}}" : $"\\sqrt[{ToLatex(r.Index)}]{{{ToLatex(r.Body)}}}",
        Column c => $"\\begin{{pmatrix}}{string.Join("\\\\", c.Rows.Select(ToLatex))}\\end{{pmatrix}}",
        Fence f => f.Kind == "binom" ? $"\\binom{{{ToLatex(f.Body)}}}{{{ToLatex(f.Second!)}}}" : $"\\left|{ToLatex(f.Body)}\\right|",
        BigOp b => $"\\{b.Kind}" + (b.Lower != null ? $"_{{{ToLatex(b.Lower)}}}" : "") + (b.Upper != null ? $"^{{{ToLatex(b.Upper)}}}" : "") + $" {ToLatex(b.Body)}" + (b.Var != null ? $"\\,d{ToLatex(b.Var)}" : ""),
        Derivative d => d.Order == null ? $"\\frac{{d}}{{d{ToLatex(d.Var)}}}{{{ToLatex(d.Body)}}}" : $"\\frac{{d^{{{ToLatex(d.Order)}}}}}{{d{ToLatex(d.Var)}^{{{ToLatex(d.Order)}}}}}{{{ToLatex(d.Body)}}}",
        Accent a => (a.Kind switch { "bar" => "\\overline", "bold" => "\\mathbf", _ => "\\" + a.Kind }) + $"{{{ToLatex(a.Body)}}}",
        InlineMath m => "$" + ToLatex(m.Body) + "$",
        _ => ""
    };
}
