using System.Globalization;
namespace Revision.Core.Maths;

public sealed class CalcException(string m) : Exception(m);
public enum AngleMode { Degrees, Radians }

/// <summary>Evaluates numerical expressions on request with a hand-written parser. Input is never executed as code.</summary>
public sealed class Calculator(AngleMode mode = AngleMode.Degrees, IReadOnlyDictionary<string, double>? vars = null)
{
    string _s = ""; int _i; int _depth;
    public static double Eval(string s, AngleMode m = AngleMode.Degrees, IReadOnlyDictionary<string, double>? v = null) => new Calculator(m, v).Evaluate(s);
    public static double Eval(MathRow r, AngleMode m = AngleMode.Degrees) => Eval(MathSerializer.ToLinear(r), m);

    public double Evaluate(string s)
    {
        _s = s.Replace(" ", "").Replace("−", "-").Replace("×", "*").Replace("·", "*").Replace("÷", "/").Replace("√", "sqrt"); _i = 0; _depth = 0;
        if (_s.Length == 0) throw new CalcException("Enter a calculation first.");
        if (_s.Length > 2000) throw new CalcException("That calculation is too long.");
        if (_s.Contains('=') || _s.IndexOfAny(['<', '>', '≤', '≥', '≠']) >= 0) throw new CalcException("The calculator works out numbers. It can't solve equations.");
        var v = Sum();
        if (_i < _s.Length) throw new CalcException(_s[_i] == ')' ? "There is an extra closing bracket." : $"I didn't understand '{_s[_i]}'.");
        if (double.IsNaN(v)) throw new CalcException("That has no real answer.");
        if (double.IsInfinity(v)) throw new CalcException("The answer is too large to show.");
        return v;
    }
    /// <summary>Displays up to 10 significant figures, hiding floating-point noise.</summary>
    public static string Format(double v)
    {
        if (v == 0) return "0"; var a = Math.Abs(v);
        if (a is >= 1e10 or < 1e-4) { var p = v.ToString("0.#########E+0", CultureInfo.InvariantCulture).Split('E'); return $"{p[0]}*10^({int.Parse(p[1], CultureInfo.InvariantCulture)})"; }
        return double.Parse(v.ToString("G10", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture).ToString("0.##############", CultureInfo.InvariantCulture);
    }

    char C => _i < _s.Length ? _s[_i] : '\0';
    bool Take(char c) { if (C != c) return false; _i++; return true; }
    void Need(char c) { if (!Take(c)) throw new CalcException(c == ')' ? "A closing bracket is missing." : $"Expected '{c}'."); }

    double Sum() { if (++_depth > 100) throw new CalcException("Too many nested brackets."); var v = Product(); while (true) { if (Take('+')) v += Product(); else if (Take('-')) v -= Product(); else { _depth--; return v; } } }
    double Product()
    {
        var v = Unary();
        while (true)
        {
            if (Take('*')) v *= Unary();
            else if (Take('/')) { var d = Unary(); if (d == 0) throw new CalcException("You can't divide by zero."); v /= d; }
            else if (C == '(' || char.IsLetter(C)) v *= Power(); // implied multiplication, for example 2π
            else return v;
        }
    }
    double Unary() => Take('-') ? -Unary() : Take('+') ? Unary() : Power();
    double Power()
    {
        var b = Postfix(Atom());
        if (!Take('^')) return b;
        var e = Unary(); var v = Math.Pow(b, e); if (double.IsNaN(v)) throw new CalcException("That power has no real answer."); if (b == 0 && e < 0) throw new CalcException("You can't divide by zero."); return Postfix(v);
    }
    double Postfix(double v)
    {
        while (true)
        {
            if (Take('!')) v = Fact(v); else if (Take('%')) v /= 100; else if (Take('°')) v *= mode == AngleMode.Radians ? Math.PI / 180 : 1; else return v;
        }
    }
    static double Fact(double n)
    { if (n < 0 || n != Math.Floor(n)) throw new CalcException("Factorials need a whole number of 0 or more."); if (n > 170) throw new CalcException("The answer is too large to show."); double r = 1; for (int i = 2; i <= n; i++) r *= i; return r; }
    public static double Choose(double n, double k)
    { if (n < 0 || k < 0 || n != Math.Floor(n) || k != Math.Floor(k)) throw new CalcException("Combinations need whole numbers."); if (k > n) return 0; if (n > 1e6) throw new CalcException("The answer is too large to show."); double r = 1; k = Math.Min(k, n - k); for (int i = 1; i <= k; i++) r = r * (n - k + i) / i; return Math.Round(r); }

    double Atom()
    {
        if (Take('(')) { var v = Sum(); Need(')'); return v; }
        if (char.IsDigit(C) || C == '.')
        {
            int s = _i; while (char.IsDigit(C)) _i++; if (Take('.')) while (char.IsDigit(C)) _i++;
            if (!double.TryParse(_s[s.._i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) throw new CalcException("That number isn't complete.");
            return v;
        }
        if (Take('π')) return Math.PI;
        if (char.IsLetter(C))
        {
            int s = _i; while (char.IsLetter(C)) _i++; var w = _s[s.._i];
            if (vars != null && vars.TryGetValue(w, out var x)) return x;
            if (Fn(w) is { } r) return r;
            if (w == "pi") return Math.PI; if (w == "e") return Math.E; if (w == "Ans" ) throw new CalcException("There is no previous answer yet.");
            _i = s + 1; var one = w[..1]; // letters written side by side multiply
            if (vars != null && vars.TryGetValue(one, out x)) return x; if (one == "e") return Math.E; if (one == "π") return Math.PI;
            throw new CalcException($"The calculator needs numbers, but found '{one}'.");
        }
        throw new CalcException(_i >= _s.Length || C == ')' ? "The calculation isn't finished." : $"I didn't understand '{C}'.");
    }

    double? Fn(string w)
    {
        double Arg() { if (C == '(') { _i++; var v = Sum(); Need(')'); return v; } return Power(); }
        double Rad(double a) => mode == AngleMode.Degrees ? a * Math.PI / 180 : a;
        double Out(double a) => mode == AngleMode.Degrees ? a * 180 / Math.PI : a;
        double Trig(Func<double, double> f)
        {
            double p = 1; bool has = Take('^'); if (has) p = C == '(' ? Paren() : Atom();
            var a = Arg();
            if (has && p == -1) return Inv(w, a);
            var r = f(Rad(a)); if (Math.Abs(r) < 1e-15) r = 0; if (Math.Abs(r) > 1e15) throw new CalcException("That trig value is undefined."); return Math.Pow(r, p);
        }
        double Paren() { Need('('); var v = Sum(); Need(')'); return v; }
        double Inv(string n, double a) { if (n is "sin" or "cos" && Math.Abs(a) > 1) throw new CalcException("Inverse sin and cos need a value from −1 to 1."); return Out(n switch { "sin" => Math.Asin(a), "cos" => Math.Acos(a), _ => Math.Atan(a) }); }
        double Log(double a, double b) { if (a <= 0 || b <= 0 || b == 1) throw new CalcException("Logs need a positive number."); return b == 10 ? Math.Log10(a) : b == Math.E ? Math.Log(a) : Math.Log(a) / Math.Log(b); }
        switch (w)
        {
            case "sin": return Trig(Math.Sin);
            case "cos": return Trig(Math.Cos);
            case "tan": return Trig(a => Math.Abs(Math.Cos(a)) < 1e-14 ? double.MaxValue : Math.Tan(a));
            case "arcsin": case "arccos": case "arctan": return Inv(w[3..], Arg());
            case "sinh": return Math.Sinh(Arg()); case "cosh": return Math.Cosh(Arg()); case "tanh": return Math.Tanh(Arg());
            case "sec": return 1 / Trig(Math.Cos); case "cosec": case "csc": return 1 / Trig(Math.Sin); case "cot": return 1 / Trig(Math.Tan);
            case "ln": return Log(Arg(), Math.E);
            case "exp": return Math.Exp(Arg());
            case "log": double b = 10; if (Take('_')) b = C == '(' ? Paren() : Atom(); return Log(Arg(), b);
            case "sqrt": var q = Arg(); return q < 0 ? throw new CalcException("Square roots of negatives aren't real.") : Math.Sqrt(q);
            case "abs": return Math.Abs(Arg());
            case "root": { Need('('); var n = Sum(); Need(','); var a = Sum(); Need(')'); if (a < 0 && n % 2 == 1) return -Math.Pow(-a, 1 / n); return Math.Pow(a, 1 / n); }
            case "binom": { Need('('); var n = Sum(); Need(','); var k = Sum(); Need(')'); return Choose(n, k); }
            case "int": case "diff": case "diffn": case "sum": case "prod": case "lim": throw new CalcException("The calculator doesn't do calculus. Work it out in your answer.");
        }
        return null;
    }
}
