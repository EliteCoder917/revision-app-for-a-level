namespace Revision.Core.Maths;

/// <summary>Turns linear text such as "(x+1)/(x-2)" into an expression tree. Never evaluates anything.</summary>
public static class LinearParser
{
    public static readonly Dictionary<string, string> Tokens = new(StringComparer.Ordinal)
    {
        ["pi"] = "π", ["theta"] = "θ", ["alpha"] = "α", ["beta"] = "β", ["gamma"] = "γ", ["delta"] = "δ", ["Delta"] = "Δ", ["lambda"] = "λ", ["mu"] = "μ",
        ["rho"] = "ρ", ["sigma"] = "σ", ["Sigma"] = "Σ", ["phi"] = "φ", ["Phi"] = "Φ", ["omega"] = "ω", ["Omega"] = "Ω", ["epsilon"] = "ε", ["eta"] = "η", ["tau"] = "τ",
        ["psi"] = "ψ", ["infinity"] = "∞"
    };
    public static readonly HashSet<string> Functions =
        ["sin", "cos", "tan", "sec", "csc", "cosec", "cot", "ln", "log", "exp", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh"];
    public static readonly string[] Templates = ["sqrt", "root", "abs", "binom", "col", "int", "sum", "prod", "lim", "diffn", "diff", "vec", "hat", "bar", "dot", "bold"];

    public static AnswerDocument ParseDocument(string text, bool maths)
    {
        var d = new AnswerDocument();
        foreach (var line in text.Replace("\r", "").Split('\n')) d.Lines.Add(new AnswerLine(maths, maths ? Parse(line) : ParseProse(line)));
        return d;
    }

    /// <summary>Prose with inline maths marked ⟦like this⟧ or $like this$.</summary>
    public static MathRow ParseProse(string s)
    {
        var r = new MathRow();
        for (int i = 0; i < s.Length; i++)
        {
            char close = s[i] == '⟦' ? '⟧' : s[i] == '$' ? '$' : '\0';
            int end = close == '\0' ? -1 : s.IndexOf(close, i + 1);
            if (end > i) { r.Add(new InlineMath(Parse(s[(i + 1)..end]))); i = end; }
            else r.Add(new Sym(s[i].ToString(), true));
        }
        return r;
    }

    public static MathRow Parse(string s) { int i = 0; return Row(s, ref i, false); }

    static MathRow Row(string s, ref int i, bool inArgs)
    {
        var r = new MathRow(); int depth = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (inArgs && depth == 0 && (c == ',' || c == ')')) break;
            if (c == ' ') { i++; continue; }
            if (c == '"' && s.IndexOf('"', i + 1) is > 0 and var q) { r.Add(new Sym(" ")); foreach (var u in s[(i + 1)..q]) r.Add(new Sym(u.ToString(), true)); i = q + 1; continue; } // upright text such as units
            if (c == '^' || c == '_')
            {
                i++; var slot = Operand(s, ref i);
                if (r.Items.Count > 0 && r.Items[^1] is Script sc && (c == '^' ? sc.Sup == null : sc.Sub == null)) Fill(c == '^' ? sc.EnsureSup() : sc.EnsureSub(), slot);
                else r.Add(new Script(c == '^' ? slot : null, c == '_' ? slot : null));
                continue;
            }
            if (c == '/')
            {
                i++; var num = MathEditing.TakeOperandBefore(r, r.Items.Count, out _); var den = Operand(s, ref i);
                r.Add(new Fraction(num, den)); continue;
            }
            if (c == '(')
            {
                // ((a)/(b)) is how fractions are written out, so unwrap that exact shape
                if (TryFraction(s, ref i, out var fr)) { r.Add(fr!); continue; }
                depth++;
            }
            if (c == ')') depth--;
            if (char.IsLetter(c))
            {
                int j = i; while (j < s.Length && char.IsLetter(s[j])) j++;
                if (!Word(s, ref i, j, r)) while (i < j) r.Add(new Sym(s[i++].ToString())); // an unknown word stays as separate letters
                continue;
            }
            r.Add(Symbol(s, ref i));
        }
        return r;
    }

    static bool Word(string s, ref int i, int j, MathRow r)
    {
        var w = s[i..j];
        if (j < s.Length && s[j] == '(' && Templates.Contains(w)) { int k = j + 1; var a = Args(s, ref k); if (Build(w, a) is { } n) { i = k; r.Add(n); return true; } }
        if (j < s.Length && s[j] == '(' && Templates.Where(t => w.Length > t.Length && w.EndsWith(t, StringComparison.Ordinal)).MaxBy(t => t.Length) is { } last) // a letter written straight before a structure, as in Asqrt(x)
        { while (i < j - last.Length) r.Add(new Sym(s[i++].ToString())); return Word(s, ref i, j, r); }
        if (Tokens.TryGetValue(w, out var g)) { r.Add(new Sym(g)); i = j; return true; }
        if (Functions.Contains(w)) { r.Add(new Sym(w)); i = j; return true; }
        return false;
    }

    static bool TryFraction(string s, ref int i, out Fraction? f)
    {
        f = null; if (i + 1 >= s.Length || s[i + 1] != '(') return false;
        int k = i + 2; var num = Row(s, ref k, true);
        if (k + 2 >= s.Length || s[k] != ')' || s[k + 1] != '/' || s[k + 2] != '(') return false;
        k += 3; var den = Row(s, ref k, true);
        if (k + 1 >= s.Length || s[k] != ')' || s[k + 1] != ')') return false;
        i = k + 2; f = new Fraction(num, den); return true;
    }

    static List<MathRow> Args(string s, ref int i)
    {
        var a = new List<MathRow>();
        while (true)
        {
            a.Add(Row(s, ref i, true));
            if (i < s.Length && s[i] == ',') { i++; continue; }
            if (i < s.Length && s[i] == ')') i++;
            return a;
        }
    }

    static MathNode? Build(string w, List<MathRow> a) => (w, a.Count) switch
    {
        ("sqrt", 1) => new Root(a[0]),
        ("root", 2) => new Root(a[1], a[0]),
        ("abs", 1) => new Fence("abs", a[0]),
        ("binom", 2) => new Fence("binom", a[0], a[1]),
        ("col", >= 2) => new Column(a),
        ("int", 4) => new BigOp("int", a[0], a[1], a[2], a[3]),
        ("int", 2) => new BigOp("int", null, null, a[0], a[1]),
        ("sum" or "prod", 3) => new BigOp(w, a[0], a[1], a[2]),
        ("lim", 2) => new BigOp("lim", a[0], null, a[1]),
        ("diff", 2) => new Derivative(null, a[0], a[1]),
        ("diffn", 3) => new Derivative(a[0], a[1], a[2]),
        ("vec" or "hat" or "bar" or "dot" or "bold", 1) => new Accent(w, a[0]),
        _ => null
    };

    static MathRow Operand(string s, ref int i)
    {
        while (i < s.Length && s[i] == ' ') i++;
        if (i < s.Length && s[i] == '(') { i++; var r = Row(s, ref i, true); while (i < s.Length && s[i] == ',') { i++; r.Add(new Sym(",")); foreach (var n in Row(s, ref i, true).Items.ToList()) r.Add(n); } if (i < s.Length) i++; return r; }
        var o = new MathRow();
        if (i < s.Length && s[i] is '-' or '−' or '+') o.Add(Symbol(s, ref i));
        if (i < s.Length && char.IsDigit(s[i])) { while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) o.Add(Symbol(s, ref i)); return o; }
        if (i < s.Length && char.IsLetter(s[i])) { int j = i; while (j < s.Length && char.IsLetter(s[j])) j++; if (Word(s, ref i, j, o)) return o; }
        if (i < s.Length) o.Add(Symbol(s, ref i));
        return o;
    }

    static Sym Symbol(string s, ref int i)
    {
        if (i + 1 < s.Length)
        {
            var two = s.Substring(i, 2);
            var m = two switch { "<=" => "≤", ">=" => "≥", "!=" => "≠", "->" => "→", _ => null };
            if (m != null) { i += 2; return new Sym(m); }
        }
        var c = s[i++];
        return new Sym(c switch { '*' => "×", '-' => "−", _ => c.ToString() });
    }

    static void Fill(MathRow target, MathRow from) { foreach (var n in from.Items.ToList()) target.Add(n); }
}
