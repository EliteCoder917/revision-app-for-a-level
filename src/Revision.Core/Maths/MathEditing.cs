namespace Revision.Core.Maths;

public static class MathEditing
{
    static readonly HashSet<string> Breakers = ["+", "−", "×", "÷", "=", "<", ">", "≤", "≥", "≠", "±", "≈", "→", ",", "∴", "⇒", "∝", ";", ":"];

    /// <summary>Removes and returns the term to the left of <paramref name="index"/> for use as a numerator.</summary>
    public static MathRow TakeOperandBefore(MathRow row, int index, out int start)
    {
        int j = index, depth = 0;
        while (j > 0)
        {
            var n = row.Items[j - 1];
            if (n is Sym { Prose: true }) break;
            if (n is Sym s)
            {
                if (s.Text == ")") depth++;
                else if (s.Text == "(") { if (depth == 0) break; depth--; }
                else if (depth == 0 && Breakers.Contains(s.Text)) break;
            }
            else if (n is InlineMath) break;
            j--;
        }
        start = j;
        var taken = row.Items.GetRange(j, index - j);
        row.Items.RemoveRange(j, index - j);
        if (IsSingleGroup(taken)) taken = taken.GetRange(1, taken.Count - 2);
        var r = new MathRow(); foreach (var n in taken) r.Add(n); return r;
    }

    static bool IsSingleGroup(List<MathNode> t)
    {
        if (t.Count < 2 || t[0] is not Sym { Text: "(" } || t[^1] is not Sym { Text: ")" }) return false;
        int d = 0;
        for (int i = 0; i < t.Count; i++) { if (t[i] is Sym { Text: "(" }) d++; else if (t[i] is Sym { Text: ")" } && --d == 0 && i < t.Count - 1) return false; }
        return d == 0;
    }
}

/// <summary>Caret, selection, typing rules and undo for an answer. Has no dependency on the UI.</summary>
public sealed class MathEditorModel
{
    public AnswerDocument Doc { get; private set; }
    public MathRow Row { get; private set; }
    public int Index { get; private set; }
    MathRow _anchorRow; int _anchorIndex;
    readonly List<(string json, int[] caret)> _undo = [], _redo = [];
    public event Action? Changed;
    public event Action? CaretMoved;
    public bool ReadOnly { get; set; }

    public MathEditorModel(AnswerDocument? d = null, bool maths = true)
    { Doc = d ?? AnswerDocument.Empty(maths); Row = _anchorRow = Doc.Lines[^1].Row; Index = _anchorIndex = Row.Items.Count; }

    public string ToJson() => MathSerializer.ToJson(Doc);
    public string ToLinear() => MathSerializer.ToLinear(Doc);
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Load(AnswerDocument d) { Doc = d; Row = _anchorRow = d.Lines[^1].Row; Index = _anchorIndex = Row.Items.Count; _undo.Clear(); _redo.Clear(); CaretMoved?.Invoke(); }

    // ---------- where am I ----------
    MathRow Top(MathRow r) { while (r.Owner?.Parent is { } p) r = p; return r; }
    public int LineIndex => LineOf(Row);
    int LineOf(MathRow r) { var t = Top(r); return Math.Max(0, Doc.Lines.FindIndex(l => l.Row == t)); }
    public AnswerLine Line => Doc.Lines[LineIndex];
    /// <summary>True when typing here is interpreted as maths.</summary>
    public bool InMaths => Row.Owner != null || Line.IsMaths;

    int[] CaretPath()
    {
        var p = new List<int> { Index }; var r = Row;
        while (r.Owner is { } o) { p.Add(SlotIndex(o, r)); r = o.Parent!; p.Add(r.Items.IndexOf(o)); }
        p.Add(Doc.Lines.FindIndex(l => l.Row == r)); p.Reverse(); return [.. p];
    }
    static int SlotIndex(MathNode o, MathRow r) { for (int i = 0; i < o.Slots.Count; i++) if (o.Slots[i] == r) return i; return 0; }
    void GoPath(int[] p)
    {
        var r = Doc.Lines[Math.Clamp(p[0], 0, Doc.Lines.Count - 1)].Row; int k = 1;
        while (k + 2 < p.Length && p[k] < r.Items.Count && p[k + 1] < r.Items[p[k]].Slots.Count) { r = r.Items[p[k]].Slots[p[k + 1]]; k += 2; }
        Set(r, Math.Min(p[^1], r.Items.Count), false);
    }

    // ---------- selection ----------
    public bool HasSelection => _anchorRow != Row || _anchorIndex != Index;
    /// <summary>Selected range as (first row, start, last row, end). The rows differ only when several lines are selected.</summary>
    public (MathRow a, int i, MathRow b, int j)? Selection
    {
        get
        {
            if (!HasSelection) return null;
            int la = LineOf(_anchorRow), lb = LineOf(Row);
            if (la != lb)
            {
                var (ra, ia, _) = Lift(_anchorRow, _anchorIndex, null); var (rb, ib, _) = Lift(Row, Index, null);
                return la < lb ? (ra, ia, rb, ib) : (rb, ib, ra, ia);
            }
            if (_anchorRow == Row) return (Row, Math.Min(_anchorIndex, Index), Row, Math.Max(_anchorIndex, Index));
            var anc = Chain(_anchorRow).First(x => Chain(Row).Contains(x));
            var (_, i1, n1) = Lift(_anchorRow, _anchorIndex, anc); var (_, i2, n2) = Lift(Row, Index, anc);
            int lo = Math.Min(i1, i2), hi = Math.Max(n1 ? i1 + 1 : i1, n2 ? i2 + 1 : i2);
            return (anc, lo, anc, hi);
        }
    }
    static IEnumerable<MathRow> Chain(MathRow r) { while (true) { yield return r; if (r.Owner?.Parent is not { } p) yield break; r = p; } }
    static (MathRow, int, bool nested) Lift(MathRow r, int i, MathRow? stop)
    { bool n = false; while (r != stop && r.Owner is { } o) { i = o.Parent!.Items.IndexOf(o); r = o.Parent; n = true; } return (r, i, n); }

    void Set(MathRow r, int i, bool extend)
    { Row = r; Index = Math.Clamp(i, 0, r.Items.Count); if (!extend) { _anchorRow = Row; _anchorIndex = Index; } CaretMoved?.Invoke(); }
    public void MoveTo(MathRow r, int i, bool extend = false) { if (!extend) FinishToken(); if (Attached(r)) Set(r, i, extend); }
    bool Attached(MathRow r) => Doc.Lines.Any(l => l.Row == Top(r));
    public void SelectAll() { FinishToken(); _anchorRow = Doc.Lines[0].Row; _anchorIndex = 0; Row = Doc.Lines[^1].Row; Index = Row.Items.Count; CaretMoved?.Invoke(); }

    public AnswerDocument? CopySelection()
    {
        if (Selection is not { } s) return null;
        var d = new AnswerDocument(); int l1 = LineOf(s.a), l2 = LineOf(s.b);
        for (int l = l1; l <= l2; l++)
        {
            var src = l1 == l2 ? s.a : Doc.Lines[l].Row; int from = l == l1 ? s.i : 0, to = l == l2 ? s.j : src.Items.Count;
            var r = new MathRow(); foreach (var n in src.Items.GetRange(from, to - from)) { var p = n.Parent; r.Items.Add(n); }
            d.Lines.Add(new AnswerLine(src.Owner != null || Doc.Lines[l].IsMaths, r));
        }
        return MathSerializer.FromJson(MathSerializer.ToJson(d)); // deep copy
    }

    void RemoveSelection()
    {
        if (Selection is not { } s) return;
        if (s.a == s.b) { s.a.Items.RemoveRange(s.i, s.j - s.i); Set(s.a, s.i, false); return; }
        int l1 = LineOf(s.a), l2 = LineOf(s.b); var tail = s.b.Items.GetRange(s.j, s.b.Items.Count - s.j);
        s.a.Items.RemoveRange(s.i, s.a.Items.Count - s.i); foreach (var n in tail) s.a.Add(n);
        Doc.Lines.RemoveRange(l1 + 1, l2 - l1); Set(s.a, s.i, false);
    }

    // ---------- undo ----------
    void Edit(Action a)
    {
        if (ReadOnly) return;
        _undo.Add((ToJson(), CaretPath())); if (_undo.Count > 400) _undo.RemoveAt(0); _redo.Clear();
        var was = _undo[^1].json; a(); if (ToJson() == was) _undo.RemoveAt(_undo.Count - 1); // moving out of a slot is not an edit
        Changed?.Invoke();
    }
    public void Undo() => Swap(_undo, _redo);
    public void Redo() => Swap(_redo, _undo);
    void Swap(List<(string, int[])> from, List<(string, int[])> to)
    {
        if (from.Count == 0 || ReadOnly) return;
        to.Add((ToJson(), CaretPath())); var (j, c) = from[^1]; from.RemoveAt(from.Count - 1);
        Doc = MathSerializer.FromJson(j); GoPath(c); Changed?.Invoke();
    }

    // ---------- typing ----------
    public void Type(string text) { foreach (var c in text) TypeChar(c); }

    public void TypeChar(char c)
    {
        if (c == '\n' || c == '\r') { NewLine(); return; }
        if (char.IsControl(c)) return;
        Edit(() => { if (HasSelection && !(InMaths && c is '/' or '^')) RemoveSelection(); if (InMaths) MathsChar(c); else InsertNode(new Sym(c.ToString(), true)); });
    }

    void InsertNode(MathNode n) { Row.Insert(Index, n); Set(Row, Index + 1, false); }
    static bool Letter(MathNode n) => n is Sym { Prose: false, Text.Length: 1 } s && char.IsAsciiLetter(s.Text[0]);
    MathNode? Before => Index > 0 ? Row.Items[Index - 1] : null;

    string WordBefore() { int j = Index; while (j > 0 && Letter(Row.Items[j - 1])) j--; return string.Concat(Row.Items.GetRange(j, Index - j).Cast<Sym>().Select(s => s.Text)); }

    /// <summary>Converts a completed word (pi, theta, sin…) before the caret. Longer words are never altered.</summary>
    public bool FinishToken()
    {
        if (!InMaths || ReadOnly || HasSelection) return false;
        if (Index < Row.Items.Count && Letter(Row.Items[Index])) return false;
        var w = WordBefore();
        string? to = LinearParser.Tokens.TryGetValue(w, out var g) ? g : LinearParser.Functions.Contains(w) ? w : null;
        if (to == null) return false;
        Row.Items.RemoveRange(Index - w.Length, w.Length); Index -= w.Length; InsertNode(new Sym(to)); Changed?.Invoke(); return true;
    }

    void MathsChar(char c)
    {
        if (!char.IsAsciiLetter(c))
        {
            if (c == '(')
            {
                var w = WordBefore();
                if (LinearParser.Templates.Contains(w) && w is not ("diffn" or "root"))
                { Row.Items.RemoveRange(Index - w.Length, w.Length); Index -= w.Length; Set(Row, Index, false); PutTemplate(w); Row.OpenedByParen = true; return; }
            }
            FinishToken();
        }
        switch (c)
        {
            case ' ': if (Row.Owner == null) InsertNode(new Sym(" ")); return; // a space completes a token
            case '^':
            case '_':
                if (HasSelection) { WrapSelection(r => new Script(c == '^' ? new MathRow() : null, c == '_' ? new MathRow() : null), scriptAfter: true); return; }
                if (Before is Script sc && (c == '^' ? sc.Sup == null || sc.Sup.IsEmpty : sc.Sub == null || sc.Sub.IsEmpty)) { Set(c == '^' ? sc.EnsureSup() : sc.EnsureSub(), 0, false); return; }
                var n = new Script(c == '^' ? new MathRow() : null, c == '_' ? new MathRow() : null); InsertNode(n); Set(n.Slots[0], 0, false); return;
            case '/':
                if (HasSelection) { WrapSelection(r => new Fraction(r)); return; }
                var num = MathEditing.TakeOperandBefore(Row, Index, out int start); Set(Row, start, false);
                var f = new Fraction(num); InsertNode(f); Set(f.Num.IsEmpty ? f.Num : f.Den, 0, false); return;
            case '(' when Row.Owner is Fraction or Script && Row.IsEmpty && !Row.OpenedByParen: Row.OpenedByParen = true; CaretMoved?.Invoke(); return;
            case ')' when Row.OpenedByParen && Index == Row.Items.Count && Depth(Row) == 0: ExitRight(); return;
            case '=' when Before is Sym { Text: "<" or ">" or "!" } p:
                Row.Items.RemoveAt(Index - 1); Index--; InsertNode(new Sym(p.Text switch { "<" => "≤", ">" => "≥", _ => "≠" })); return;
            case '>' when Before is Sym { Text: "−" }: Row.Items.RemoveAt(Index - 1); Index--; InsertNode(new Sym("→")); return;
            case '*': InsertNode(new Sym("×")); return;
            case '-': InsertNode(new Sym("−")); return;
        }
        if (c == 'h' && Before is Sym { Text: "sin" or "cos" or "tan" } fn) { Row.Items.RemoveAt(Index - 1); Index--; InsertNode(new Sym(fn.Text + "h")); return; }
        InsertNode(new Sym(c.ToString()));
    }
    static int Depth(MathRow r) => r.Items.Count(x => x is Sym { Text: "(" }) - r.Items.Count(x => x is Sym { Text: ")" });

    void WrapSelection(Func<MathRow, MathNode> make, bool scriptAfter = false)
    {
        var s = Selection!.Value; if (s.a != s.b) { Set(Row, Index, false); return; }
        if (scriptAfter) { Set(s.a, s.j, false); var sn = make(new MathRow()); InsertNode(sn); Set(sn.Slots[0], 0, false); return; }
        var body = new MathRow(); foreach (var x in s.a.Items.GetRange(s.i, s.j - s.i)) body.Add(x);
        s.a.Items.RemoveRange(s.i, s.j - s.i); Set(s.a, s.i, false);
        var n = make(body); InsertNode(n); var next = n.Slots.FirstOrDefault(r => r.IsEmpty); if (next != null) Set(next, 0, false); else Set(n.Parent!, n.Parent!.Items.IndexOf(n) + 1, false);
    }

    /// <summary>Inserts a symbol or structured template from the on-screen keyboard.</summary>
    public void Insert(string name)
    {
        Edit(() =>
        {
            if (!InMaths) { RemoveSelection(); var m = new InlineMath(); InsertNode(m); Set(m.Body, 0, false); }
            else if (!HasSelection) FinishToken();
            PutTemplate(name);
        });
    }

    void PutTemplate(string name)
    {
        MathRow E() => new();
        Func<MathRow, MathNode>? make = name switch
        {
            "frac" => r => new Fraction(r), "sqrt" => r => new Root(r), "root" or "nroot" => r => new Root(r, E()), "abs" => r => new Fence("abs", r),
            "vec" or "hat" or "bar" or "dot" or "bold" => r => new Accent(name, r), "binom" => r => new Fence("binom", r, E()),
            "int" => r => new BigOp("int", E(), E(), r), "intind" => r => new BigOp("int", null, null, r),
            "sum" or "prod" => r => new BigOp(name, E(), E(), r), "lim" => r => new BigOp("lim", E(), null, r),
            "diff" => r => new Derivative(null, null, r), "diffn" => r => new Derivative(E(), null, r), _ => null
        };
        if (make != null)
        {
            if (HasSelection) { WrapSelection(make); return; }
            var n = make(E()); InsertNode(n); Set(n.Slots[0], 0, false); return;
        }
        if (HasSelection && name is not ("sup" or "sub" or "sq")) RemoveSelection();
        switch (name)
        {
            case "sup": MathsChar('^'); return;
            case "sub": MathsChar('_'); return;
            case "sq": var s = new Script(MathRow.Text("2"), null); if (HasSelection) Set(Row, Index, false); InsertNode(s); return;
            case "logb": InsertNode(new Sym("log")); var b = new Script(null, E()); InsertNode(b); Set(b.Sub!, 0, false); return;
            case "x10": InsertNode(new Sym("×")); InsertNode(new Sym("1")); InsertNode(new Sym("0")); var t = new Script(E(), null); InsertNode(t); Set(t.Sup!, 0, false); return;
        }
        if (LinearParser.Functions.Contains(name) || LinearParser.Tokens.ContainsValue(name) || name.Length == 1) { InsertNode(new Sym(name)); return; }
        foreach (var x in LinearParser.Parse(name).Items.ToList()) InsertNode(x); // units such as m s^(-1)
    }

    /// <summary>Starts or leaves maths entry inside a line of writing.</summary>
    public void ToggleInlineMaths()
    {
        if (Line.IsMaths) return;
        if (Row.Owner != null) { FinishToken(); var r = Row; while (r.Owner is { } o) { r = o.Parent!; if (o is InlineMath) { Set(r, r.Items.IndexOf(o) + 1, false); return; } } return; }
        Edit(() => { RemoveSelection(); var m = new InlineMath(); InsertNode(m); Set(m.Body, 0, false); });
    }

    public void NewLine() => Edit(() =>
    {
        RemoveSelection(); FinishToken();
        while (Row.Owner is { } o) Set(o.Parent!, o.Parent!.Items.IndexOf(o) + 1, false);
        int l = LineIndex; var n = new AnswerLine(Doc.Lines[l].IsMaths);
        var tail = Row.Items.GetRange(Index, Row.Items.Count - Index); Row.Items.RemoveRange(Index, tail.Count); foreach (var x in tail) n.Row.Add(x);
        Doc.Lines.Insert(l + 1, n); Set(n.Row, 0, false);
    });

    public void SetLineMode(bool maths) => Edit(() =>
    {
        int l = LineIndex; if (Doc.Lines[l].IsMaths == maths) return;
        var text = MathSerializer.ToLinear(Doc.Lines[l].Row); var n = new AnswerLine(maths, maths ? LinearParser.Parse(text.Replace("⟦", "").Replace("⟧", "")) : LinearParser.ParseProse(text));
        Doc.Lines[l] = n; Set(n.Row, n.Row.Items.Count, false);
    });

    // ---------- movement ----------
    void ExitRight() { var o = Row.Owner!; Set(o.Parent!, o.Parent!.Items.IndexOf(o) + 1, false); }

    public bool Right(bool extend = false)
    {
        if (!extend) { if (HasSelection) { var s = Selection!.Value; Set(s.b, s.j, false); return true; } FinishToken(); }
        if (Index < Row.Items.Count) { var n = Row.Items[Index]; if (!extend && n.Slots.Count > 0) Set(n.Slots[0], 0, false); else Set(Row, Index + 1, extend); return true; }
        if (Row.Owner is { } o)
        {
            int k = SlotIndex(o, Row);
            if (!extend && k + 1 < o.Slots.Count) Set(o.Slots[k + 1], 0, false); else Set(o.Parent!, o.Parent!.Items.IndexOf(o) + 1, extend);
            return true;
        }
        int l = LineIndex; if (l + 1 >= Doc.Lines.Count) return false; Set(Doc.Lines[l + 1].Row, 0, extend); return true;
    }

    public bool Left(bool extend = false)
    {
        if (!extend) { if (HasSelection) { var s = Selection!.Value; Set(s.a, s.i, false); return true; } FinishToken(); }
        if (Index > 0) { var n = Row.Items[Index - 1]; if (!extend && n.Slots.Count > 0) Set(n.Slots[^1], n.Slots[^1].Items.Count, false); else Set(Row, Index - 1, extend); return true; }
        if (Row.Owner is { } o)
        {
            int k = SlotIndex(o, Row);
            if (!extend && k > 0) Set(o.Slots[k - 1], o.Slots[k - 1].Items.Count, false); else Set(o.Parent!, o.Parent!.Items.IndexOf(o), extend);
            return true;
        }
        int l = LineIndex; if (l == 0) return false; Set(Doc.Lines[l - 1].Row, Doc.Lines[l - 1].Row.Items.Count, extend); return true;
    }

    public bool Vertical(int dir, bool extend = false)
    {
        if (!extend) FinishToken();
        var r = Row;
        while (!extend && r.Owner is { } o)
        {
            MathRow? to = (o, dir) switch
            {
                (Fraction f, -1) when r == f.Den => f.Num, (Fraction f, 1) when r == f.Num => f.Den,
                (Script s, -1) when r == s.Sub => s.Sup, (Script s, 1) when r == s.Sup => s.Sub,
                (BigOp b, -1) when r != b.Upper => b.Upper, (BigOp b, 1) when r != b.Lower => b.Lower,
                (Fence { Kind: "binom" } f, -1) when r == f.Second => f.Body, (Fence { Kind: "binom" } f, 1) when r == f.Body => f.Second, _ => null
            };
            if (to != null) { Set(to, to.Items.Count, false); return true; }
            if (o is Script && r == (dir > 0 ? ((Script)o).Sup : ((Script)o).Sub)) { Set(o.Parent!, o.Parent!.Items.IndexOf(o) + 1, false); return true; }
            r = o.Parent!;
        }
        int l = LineIndex + dir; if (l < 0 || l >= Doc.Lines.Count) return false;
        Set(Doc.Lines[l].Row, Math.Min(Index, Doc.Lines[l].Row.Items.Count), extend); return true;
    }

    public void Home(bool extend = false) { if (!extend) FinishToken(); Set(Row, 0, extend); }
    public void End(bool extend = false) { if (!extend) FinishToken(); Set(Row, Row.Items.Count, extend); }

    /// <summary>Tab order between slots. Returns false at the outer level so focus can leave the editor.</summary>
    public bool Tab(bool back)
    {
        FinishToken(); if (Row.Owner is not { } o) return false;
        int k = SlotIndex(o, Row) + (back ? -1 : 1);
        if (k >= 0 && k < o.Slots.Count) Set(o.Slots[k], back ? o.Slots[k].Items.Count : 0, false);
        else Set(o.Parent!, o.Parent!.Items.IndexOf(o) + (back ? 0 : 1), false);
        return true;
    }

    // ---------- deletion and clipboard ----------
    public void Backspace()
    {
        if (HasSelection) { Edit(RemoveSelection); return; }
        if (Index > 0)
        {
            var n = Row.Items[Index - 1];
            if (n.Slots.Count == 0 || n.Slots.All(s => s.IsEmpty)) Edit(() => { Row.RemoveAt(Index - 1); Set(Row, Index - 1, false); });
            else Set(n.Slots[^1], n.Slots[^1].Items.Count, false); // step inside rather than deleting a whole structure
            return;
        }
        if (Row.Owner is { } o) { Edit(() => Unwrap(o)); return; }
        int l = LineIndex; if (l == 0) return;
        Edit(() => { var prev = Doc.Lines[l - 1].Row; int at = prev.Items.Count; foreach (var x in Row.Items.ToList()) prev.Add(x); Doc.Lines.RemoveAt(l); Set(prev, at, false); });
    }
    public void Delete()
    {
        if (HasSelection) { Edit(RemoveSelection); return; }
        if (Index < Row.Items.Count)
        {
            var n = Row.Items[Index];
            if (n.Slots.Count == 0 || n.Slots.All(s => s.IsEmpty)) Edit(() => { Row.RemoveAt(Index); Set(Row, Index, false); }); else Set(n.Slots[0], 0, false);
            return;
        }
        if (Row.Owner != null) return;
        int l = LineIndex; if (l + 1 >= Doc.Lines.Count) return;
        Edit(() => { int at = Row.Items.Count; foreach (var x in Doc.Lines[l + 1].Row.Items.ToList()) Row.Add(x); Doc.Lines.RemoveAt(l + 1); Set(Row, at, false); });
    }
    void Unwrap(MathNode o)
    {
        var p = o.Parent!; int at = p.Items.IndexOf(o), caret = at; var slot = Row; var all = new List<MathNode>();
        foreach (var s in o.Slots) { if (s == slot) caret = at + all.Count; all.AddRange(s.Items); }
        if (o is Script sc && sc.Slots.Count == 2) { if (slot == sc.Sup) sc.DropSup(); else sc.DropSub(); int k = at + 1; foreach (var x in slot.Items) p.Insert(k++, x); Set(p, at + 1, false); return; }
        p.Items.RemoveAt(at); bool prose = o is InlineMath; int i = at;
        foreach (var x in all) p.Insert(i++, prose && x is Sym y ? new Sym(y.Text, true) : x);
        Set(p, caret, false);
    }

    public void Paste(AnswerDocument d) => Edit(() =>
    {
        RemoveSelection(); d = MathSerializer.FromJson(MathSerializer.ToJson(d));
        for (int l = 0; l < d.Lines.Count; l++)
        {
            if (l > 0 && Row.Owner == null) { int at = LineIndex; var tail = Row.Items.GetRange(Index, Row.Items.Count - Index); Row.Items.RemoveRange(Index, tail.Count); var nl = new AnswerLine(Doc.Lines[at].IsMaths); foreach (var x in tail) nl.Row.Add(x); Doc.Lines.Insert(at + 1, nl); Set(nl.Row, 0, false); }
            var items = d.Lines[l].Row.Items.ToList();
            if (InMaths) { foreach (var x in items) foreach (var y in x is InlineMath im ? im.Body.Items.ToList() : [x is Sym { Prose: true } p ? new Sym(p.Text) : x]) InsertNode(y); }
            else if (d.Lines[l].IsMaths && items.Count > 0) { var im = new InlineMath(); foreach (var x in items) im.Body.Add(x); InsertNode(im); }
            else foreach (var x in items) InsertNode(x);
        }
    });
    public void PasteText(string t) => Paste(LinearParser.ParseDocument(t, InMaths));
}
