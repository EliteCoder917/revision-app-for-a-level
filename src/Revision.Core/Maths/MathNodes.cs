namespace Revision.Core.Maths;

/// <summary>A horizontal run of maths. Every editable slot in an expression is a row.</summary>
public sealed class MathRow
{
    public List<MathNode> Items { get; } = [];
    public MathNode? Owner { get; internal set; }
    /// <summary>True when the slot was opened by typing "(", so the matching ")" closes it.</summary>
    public bool OpenedByParen { get; set; }
    public bool IsEmpty => Items.Count == 0;
    public MathRow() { }
    public MathRow(params MathNode[] nodes) { foreach (var n in nodes) Add(n); }
    public MathRow Add(MathNode n) { n.Parent = this; Items.Add(n); return this; }
    public void Insert(int i, MathNode n) { n.Parent = this; Items.Insert(i, n); }
    public void RemoveAt(int i) { Items[i].Parent = null; Items.RemoveAt(i); }
    public static MathRow Text(string s) { var r = new MathRow(); foreach (var c in s) r.Add(new Sym(c.ToString())); return r; }
}

public abstract class MathNode
{
    public MathRow? Parent { get; internal set; }
    /// <summary>Editable slots in Tab order.</summary>
    public abstract IReadOnlyList<MathRow> Slots { get; }
    public abstract string Tag { get; }
    protected MathRow Own(MathRow? r) { r ??= new MathRow(); r.Owner = this; return r; }
}

/// <summary>A single symbol, digit, letter, operator or named function such as sin.</summary>
public sealed class Sym(string text, bool prose = false) : MathNode
{
    public string Text { get; } = text;
    /// <summary>Prose characters are drawn upright and never reinterpreted as maths.</summary>
    public bool Prose { get; } = prose;
    public override IReadOnlyList<MathRow> Slots => [];
    public override string Tag => "s";
    public bool IsFunction => !Prose && Text.Length > 1 && char.IsLetter(Text[0]);
}

public sealed class Fraction : MathNode
{
    public MathRow Num { get; }
    public MathRow Den { get; }
    public Fraction(MathRow? num = null, MathRow? den = null) { Num = Own(num); Den = Own(den); }
    public override IReadOnlyList<MathRow> Slots => [Num, Den];
    public override string Tag => "frac";
}

/// <summary>Superscript and/or subscript attached to the preceding node.</summary>
public sealed class Script : MathNode
{
    public MathRow? Sup { get; private set; }
    public MathRow? Sub { get; private set; }
    public Script(MathRow? sup, MathRow? sub) { if (sup != null) Sup = Own(sup); if (sub != null) Sub = Own(sub); }
    public MathRow EnsureSup() => Sup ??= Own(null);
    public MathRow EnsureSub() => Sub ??= Own(null);
    public void DropSup() => Sup = null;
    public void DropSub() => Sub = null;
    public override IReadOnlyList<MathRow> Slots => Sup != null && Sub != null ? [Sub, Sup] : Sup != null ? [Sup] : Sub != null ? [Sub] : [];
    public override string Tag => "script";
}

public sealed class Root : MathNode
{
    public MathRow? Index { get; }
    public MathRow Body { get; }
    public Root(MathRow? body = null, MathRow? index = null) { Body = Own(body); if (index != null) Index = Own(index); }
    public override IReadOnlyList<MathRow> Slots => Index != null ? [Index, Body] : [Body];
    public override string Tag => "root";
}

/// <summary>Stretchy delimiters: |x|, bracketed groups, and binomials when <see cref="Fence.Kind"/> is "binom".</summary>
public sealed class Fence : MathNode
{
    public string Kind { get; }
    public MathRow Body { get; }
    public MathRow? Second { get; }
    public Fence(string kind, MathRow? body = null, MathRow? second = null)
    { Kind = kind; Body = Own(body); if (kind == "binom") Second = Own(second); }
    public override IReadOnlyList<MathRow> Slots => Second != null ? [Body, Second] : [Body];
    public override string Tag => "fence";
}

/// <summary>A column vector of three or more numbers. Two are written as a binomial, which looks the same.</summary>
public sealed class Column : MathNode
{
    public IReadOnlyList<MathRow> Rows { get; }
    public Column(IEnumerable<MathRow> rows) => Rows = rows.Select(r => Own(r)).ToList();
    public override IReadOnlyList<MathRow> Slots => Rows;
    public override string Tag => "col";
}

/// <summary>Integral, sum, product or limit with bounds and an operand.</summary>
public sealed class BigOp : MathNode
{
    public string Kind { get; } // int, sum, prod, lim
    public MathRow? Lower { get; }
    public MathRow? Upper { get; }
    public MathRow Body { get; }
    public MathRow? Var { get; }
    public BigOp(string kind, MathRow? lower = null, MathRow? upper = null, MathRow? body = null, MathRow? var = null)
    {
        Kind = kind; Body = Own(body);
        if (lower != null) Lower = Own(lower);
        if (upper != null) Upper = Own(upper);
        if (kind == "int") Var = Own(var);
    }
    public override IReadOnlyList<MathRow> Slots
    {
        get { var l = new List<MathRow>(); if (Lower != null) l.Add(Lower); if (Upper != null) l.Add(Upper); l.Add(Body); if (Var != null) l.Add(Var); return l; }
    }
    public override string Tag => "big";
}

/// <summary>d/dx or dⁿy/dxⁿ. The order slot is present only for higher derivatives.</summary>
public sealed class Derivative : MathNode
{
    public MathRow? Order { get; }
    public MathRow Var { get; }
    public MathRow Body { get; }
    public Derivative(MathRow? order = null, MathRow? var = null, MathRow? body = null)
    { if (order != null) Order = Own(order); Var = Own(var); Body = Own(body); }
    public override IReadOnlyList<MathRow> Slots => Order != null ? [Order, Var, Body] : [Var, Body];
    public override string Tag => "deriv";
}

public sealed class Accent : MathNode
{
    public string Kind { get; } // vec, hat, bar, dot, bold
    public MathRow Body { get; }
    public Accent(string kind, MathRow? body = null) { Kind = kind; Body = Own(body); }
    public override IReadOnlyList<MathRow> Slots => [Body];
    public override string Tag => "accent";
}

/// <summary>Maths embedded in a line of ordinary writing.</summary>
public sealed class InlineMath : MathNode
{
    public MathRow Body { get; }
    public InlineMath(MathRow? body = null) => Body = Own(body);
    public override IReadOnlyList<MathRow> Slots => [Body];
    public override string Tag => "inline";
}

public sealed class AnswerLine
{
    public bool IsMaths { get; set; }
    public MathRow Row { get; }
    public AnswerLine(bool maths, MathRow? row = null) { IsMaths = maths; Row = row ?? new MathRow(); }
}

/// <summary>A full answer: lines of prose, maths, or prose with inline maths.</summary>
public sealed class AnswerDocument
{
    public List<AnswerLine> Lines { get; } = [];
    public static AnswerDocument Empty(bool maths) { var d = new AnswerDocument(); d.Lines.Add(new AnswerLine(maths)); return d; }
    public bool IsBlank => Lines.All(l => l.Row.Items.All(i => i is Sym s && string.IsNullOrWhiteSpace(s.Text)));
}
