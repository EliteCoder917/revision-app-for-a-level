using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Revision.Core.Maths;
namespace Revision.App.Controls;

/// <summary>A laid-out piece of maths. X and Y are the baseline origin relative to the parent.</summary>
public sealed class Box
{
    public double W, Asc, Desc, X, Y;
    public MathRow? Row; public MathNode? Node; public List<Box> Kids = [];
    public Action<DrawingContext, Point>? Draw;
    /// <summary>For rows: caret x, baseline y, ascent and descent for each index.</summary>
    public List<(double x, double y, double a, double d)> Carets = [];
    public double H => Asc + Desc;
    public Box Add(Box k, double x, double y = 0) { k.X = x; k.Y = y; Kids.Add(k); W = Math.Max(W, x + k.W); Asc = Math.Max(Asc, k.Asc - y); Desc = Math.Max(Desc, k.Desc + y); return this; }
    public void Render(DrawingContext dc, Point p) { Draw?.Invoke(dc, p); foreach (var k in Kids) k.Render(dc, new Point(p.X + k.X, p.Y + k.Y)); }
}

public sealed class MathLayout(Brush ink, Brush faint, double dpi)
{
    static readonly Typeface Up = new(new FontFamily("Cambria Math, Cambria"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface Bd = new(new FontFamily("Cambria"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static readonly Typeface It = new(new FontFamily("Cambria"), FontStyles.Italic, FontWeights.Normal, FontStretches.Normal);
    public static readonly Typeface Prose = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly HashSet<string> Rel = ["=", "<", ">", "≤", "≥", "≠", "≈", "→", "⇒", "∝", "∴", "∈"], Bin = ["+", "−", "×", "÷", "±", "·"];

    Box Glyph(string s, double size, Typeface f, double padL = 0, double padR = 0, double? asc = null)
    {
        var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, f, size, ink, dpi); double w = t.WidthIncludingTrailingWhitespace, b = t.Baseline;
        return new Box { W = w + padL + padR, Asc = asc ?? size * 0.76, Desc = size * 0.22, Draw = (dc, p) => dc.DrawText(t, new Point(p.X + padL, p.Y - b)) };
    }
    Pen Line(double size) => new(ink, Math.Max(1, size * 0.055)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

    /// <summary>Lays out one row. A finite <paramref name="wrap"/> splits it over several visual lines.</summary>
    public Box Row(MathRow r, double size, double wrap = double.PositiveInfinity, bool slot = false)
    {
        var o = new Box { Row = r, Asc = size * 0.76, Desc = size * 0.22 };
        if (r.IsEmpty)
        {
            if (slot) { double w = size * 0.55; o.W = w + 2; o.Draw = (dc, p) => dc.DrawRoundedRectangle(null, new Pen(faint, 1) { DashStyle = new DashStyle([2, 2], 0) }, new Rect(p.X + 1, p.Y - size * 0.66, w, size * 0.82), 2, 2); }
            o.Carets.Add((slot ? size * 0.28 : 0, 0, o.Asc, o.Desc)); return o;
        }
        var boxes = new Box[r.Items.Count]; for (int i = 0; i < boxes.Length; i++) if (r.Items[i] is not (Script or Sym { Prose: false, Text: "(" or ")" })) boxes[i] = Node(r, i, size);
        for (int i = 0; i < boxes.Length; i++) if (r.Items[i] is Script) boxes[i] = Node(r, i, size, i > 0 ? boxes[i - 1] : null);
        var open = new Stack<int>(); for (int i = 0; i < boxes.Length; i++) if (r.Items[i] is Sym { Prose: false } s) { if (s.Text == "(") open.Push(i); else if (s.Text == ")") { int j = open.Count > 0 ? open.Pop() : i; double a = 0, d = 0; for (int k = j + 1; k < i; k++) if (boxes[k] != null) { a = Math.Max(a, boxes[k].Asc); d = Math.Max(d, boxes[k].Desc); } if (j != i) boxes[j] = Paren(true, a, d, size); boxes[i] = Paren(false, a, d, size); } }
        foreach (var i in open) boxes[i] = Paren(true, 0, 0, size);
        for (int i = 0; i < boxes.Length; i++) if (r.Items[i] is Script && i > 0 && r.Items[i - 1] is Sym { Prose: false, Text: ")" }) boxes[i] = Node(r, i, size, boxes[i - 1]);
        // break into visual lines
        var lines = new List<(int from, int to)>(); int start = 0, brk = -1; double x = 0;
        for (int i = 0; i < boxes.Length; i++)
        {
            if (x + boxes[i].W > wrap && i > start && r.Items[i] is not (Script or Sym { Prose: true, Text: " " })) { int cut = brk > start ? brk : i; lines.Add((start, cut)); start = cut; x = 0; for (int k = cut; k < i; k++) x += boxes[k].W; brk = -1; }
            x += boxes[i].W; if (r.Items[i] is Sym { Text: " " } or InlineMath || r.Items[i] is Sym { Prose: false } q && Rel.Contains(q.Text)) brk = i + 1;
        }
        lines.Add((start, boxes.Length)); double y = 0, prevD = 0; o.Asc = 0; o.Desc = 0;
        for (int l = 0; l < lines.Count; l++)
        {
            var (f, t) = lines[l]; double a = size * 0.76, d = size * 0.22; for (int i = f; i < t; i++) { a = Math.Max(a, boxes[i].Asc); d = Math.Max(d, boxes[i].Desc); }
            if (l > 0) y += prevD + a + size * 0.35; x = 0;
            for (int i = f; i < t; i++) { o.Carets.Add(CaretFor(r, boxes, i, x, y, size)); o.Add(boxes[i], x, y); x += boxes[i].W; }
            if (l == lines.Count - 1) o.Carets.Add(CaretFor(r, boxes, t, x, y, size)); prevD = d; if (l == 0) o.Asc = Math.Max(o.Asc, a); o.Desc = Math.Max(o.Desc, y + d);
        }
        return o;
    }
    static (double, double, double, double) CaretFor(MathRow r, Box[] b, int i, double x, double y, double size)
    { double a = size * 0.76, d = size * 0.22; if (i > 0 && r.Items[i - 1].Slots.Count > 0 && r.Items[i - 1] is not (Script or InlineMath)) { a = Math.Max(a, b[i - 1].Asc); d = Math.Max(d, b[i - 1].Desc); } return (x, y, a, d); }

    Box Paren(bool open, double a, double d, double size)
    {
        if (a < size * 0.85 && d < size * 0.4) return Glyph(open ? "(" : ")", size, Up); a += size * 0.04; d += size * 0.04; double w = size * 0.3 + (a + d) * 0.03;
        return new Box { W = w + size * 0.08, Asc = a, Desc = d, Draw = (dc, p) => { double x0 = p.X + (open ? w : size * 0.08), bow = open ? p.X + size * 0.02 : p.X + w + size * 0.06; var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(new Point(x0, p.Y - a), false, false); c.BezierTo(new Point(bow, p.Y - a + (a + d) * 0.28), new Point(bow, p.Y + d - (a + d) * 0.28), new Point(x0, p.Y + d), true, true); } dc.DrawGeometry(null, Line(size), g); } };
    }

    Box Node(MathRow r, int i, double size, Box? prev = null)
    {
        var n = r.Items[i]; double axis = size * 0.27, small = Math.Max(9.5, size * 0.72); var b = n switch
        {
            Sym { Prose: true } s => Glyph(s.Text, size * 0.94, Prose), Sym s => Symbol(r, i, s, size), Fraction f => Frac(f, size, small, axis), Script s => Scripts(s, size, small, prev),
            Root q => RootBox(q, size, small), Fence f => FenceBox(f, size, small, axis), Column v => ColumnBox(v, size, small, axis), BigOp g => Big(g, size, small, axis), Derivative d => Deriv(d, size, small, axis), Accent a => AccentBox(a, size), InlineMath m => Inline(m, size), _ => new Box()
        }; b.Node = n; return b;
    }
    Box Symbol(MathRow r, int i, Sym s, double size)
    {
        var t = s.Text; if (t == " ") return new Box { W = size * 0.28, Asc = size * 0.76, Desc = size * 0.22 };
        if (s.IsFunction) { bool script = i + 1 < r.Items.Count && (r.Items[i + 1] is Script or Sym { Text: "(" }); return Glyph(t, size, Up, i > 0 ? size * 0.12 : 0, script ? 0 : size * 0.14); }
        bool rel = Rel.Contains(t), bin = Bin.Contains(t); if (bin && t is "−" or "+" or "±") bin = i > 0 && !(r.Items[i - 1] is Sym p && (Rel.Contains(p.Text) || Bin.Contains(p.Text) || p.Text is "(" or ","));
        double pad = rel ? size * 0.26 : bin ? size * 0.2 : 0; return Glyph(t, size, t.Length == 1 && (char.IsAsciiLetter(t[0]) || t[0] is >= 'α' and <= 'ω') ? _bold ? Bd : It : Up, pad, t == "," ? size * 0.16 : pad);
    }
    Box Frac(Fraction f, double size, double small, double axis)
    {
        double s = f.Parent?.Owner is Fraction or Script ? small : size * 0.9; var a = Row(f.Num, s, slot: true); var b = Row(f.Den, s, slot: true); double w = Math.Max(a.W, b.W) + size * 0.3, gap = size * 0.14; var o = new Box { W = w + size * 0.12 }; double m = size * 0.06;
        o.Add(a, m + (w - a.W) / 2, -axis - gap - a.Desc); o.Add(b, m + (w - b.W) / 2, -axis + gap + b.Asc); o.W = w + size * 0.12; o.Draw = (dc, p) => dc.DrawLine(Line(size), new Point(p.X + m, p.Y - axis), new Point(p.X + m + w, p.Y - axis)); return o;
    }
    Box Scripts(Script s, double size, double small, Box? prev)
    {
        double a = prev?.Asc ?? size * 0.76, d = prev?.Desc ?? size * 0.22; var o = new Box { Asc = size * 0.76, Desc = size * 0.22 };
        if (s.Sup != null) { var u = Row(s.Sup, small, slot: true); o.Add(u, size * 0.05, -Math.Max(size * 0.38, a - size * 0.38) - u.Desc * 0.6); }
        if (s.Sub != null) { var u = Row(s.Sub, small, slot: true); o.Add(u, size * 0.03, Math.Max(size * 0.2, d - size * 0.05) + Math.Max(0, u.Asc - small * 0.76)); }
        o.W += size * 0.05; return o;
    }
    Box RootBox(Root q, double size, double small)
    {
        var b = Row(q.Body, size, slot: true); double top = b.Asc + size * 0.16, bot = b.Desc + size * 0.02, hook = size * 0.5; double lead = 0; var o = new Box();
        if (q.Index != null) { var k = Row(q.Index, small * 0.85, slot: true); lead = Math.Max(0, k.W - hook * 0.45); o.Add(k, 0, -(top + bot) * 0.45 + bot - k.Desc); }
        o.Add(b, lead + hook + size * 0.06); o.W = lead + hook + b.W + size * 0.16; o.Asc = Math.Max(o.Asc, top + size * 0.06); o.Desc = Math.Max(o.Desc, bot);
        o.Draw = (dc, p) => { double x = p.X + lead, h = top + bot; var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(new Point(x + size * 0.04, p.Y + bot - h * 0.42), false, false); c.LineTo(new Point(x + hook * 0.32, p.Y + bot - h * 0.48), true, true); c.LineTo(new Point(x + hook * 0.62, p.Y + bot), true, true); c.LineTo(new Point(x + hook, p.Y - top), true, true); c.LineTo(new Point(p.X + lead + hook + b.W + size * 0.12, p.Y - top), true, true); } dc.DrawGeometry(null, Line(size), g); }; return o;
    }
    Box FenceBox(Fence f, double size, double small, double axis)
    {
        if (f.Kind == "binom") { var a = Row(f.Body, small, slot: true); var b = Row(f.Second!, small, slot: true); double w = Math.Max(a.W, b.W), ua = axis + size * 0.12 + a.H, db = -axis + size * 0.12 + b.H; var l = Paren(true, Math.Max(size, ua), Math.Max(size * 0.5, db), size); var r = Paren(false, l.Asc, l.Desc, size); var x = new Box(); x.Add(l, 0); x.Add(a, l.W + (w - a.W) / 2, -axis - size * 0.12 - a.Desc); x.Add(b, l.W + (w - b.W) / 2, -axis + size * 0.12 + b.Asc); x.Add(r, l.W + w); return x; }
        var c = Row(f.Body, size, slot: true); double pad = size * 0.22, t = c.Asc + size * 0.06, d = c.Desc + size * 0.06; var o = new Box(); o.Add(c, pad); o.W = c.W + pad * 2; o.Asc = t; o.Desc = d; o.Draw = (dc, p) => { foreach (var x in new[] { p.X + pad * 0.45, p.X + o.W - pad * 0.45 }) dc.DrawLine(Line(size), new Point(x, p.Y - t), new Point(x, p.Y + d)); }; return o;
    }
    Box ColumnBox(Column v, double size, double small, double axis)
    {
        var rows = v.Rows.Select(r => Row(r, small, slot: true)).ToList(); double gap = size * 0.22, w = rows.Max(r => r.W), h = rows.Sum(r => r.H) + gap * (rows.Count - 1), up = axis + h / 2;
        var l = Paren(true, up + size * 0.05, h - up + size * 0.05, size); var r2 = Paren(false, l.Asc, l.Desc, size); var o = new Box(); o.Add(l, 0); double y = -up;
        foreach (var r in rows) { o.Add(r, l.W + (w - r.W) / 2, y + r.Asc); y += r.H + gap; }
        o.Add(r2, l.W + w); return o;
    }
    Box Big(BigOp g, double size, double small, double axis)
    {
        var o = new Box(); var body = Row(g.Body, size, slot: true); var lo = g.Lower == null ? null : Row(g.Lower, small, slot: true); var up = g.Upper == null ? null : Row(g.Upper, small, slot: true); double x;
        if (g.Kind == "int")
        {
            double half = Math.Max(size * 0.95, Math.Max(body.Asc - axis, body.Desc + axis) + size * 0.15), w = size * 0.62; var s = new Box { W = w, Asc = axis + half, Desc = half - axis, Draw = (dc, p) => { double cx = p.X + w / 2, cy = p.Y - axis, h = half; var q = new StreamGeometry(); using (var c = q.Open()) { c.BeginFigure(new Point(cx + size * 0.27, cy - h * 0.86), false, false); c.BezierTo(new Point(cx + size * 0.2, cy - h * 1.05), new Point(cx + size * 0.04, cy - h), new Point(cx + size * 0.02, cy - h * 0.62), true, true); c.LineTo(new Point(cx - size * 0.02, cy + h * 0.62), true, true); c.BezierTo(new Point(cx - size * 0.04, cy + h), new Point(cx - size * 0.2, cy + h * 1.05), new Point(cx - size * 0.27, cy + h * 0.86), true, true); } dc.DrawGeometry(null, new Pen(ink, Math.Max(1.2, size * 0.075)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, q); } };
            o.Add(s, 0); x = w; double bx = x; if (up != null) { o.Add(up, x, -axis - half + up.Asc * 0.75); bx = Math.Max(bx, x + up.W); } if (lo != null) { o.Add(lo, x - size * 0.16, -axis + half + lo.Desc * 0.1); bx = Math.Max(bx, x - size * 0.16 + lo.W); }
            x = bx + size * 0.12; o.Add(body, x); x += body.W + size * 0.14; var d = Glyph("d", size, It); o.Add(d, x); x += d.W; var v = Row(g.Var!, size, slot: true); o.Add(v, x); o.W = x + v.W + size * 0.06; return o;
        }
        var sym = g.Kind == "lim" ? Glyph("lim", size, Up) : Glyph(g.Kind == "sum" ? "∑" : "∏", size * 1.45, Up); double y0 = g.Kind == "lim" ? 0 : size * 0.12, wide = Math.Max(sym.W, Math.Max(lo?.W ?? 0, up?.W ?? 0)); if (g.Kind != "lim") { sym.Asc = size * 1.05; sym.Desc = size * 0.35; }
        o.Add(sym, (wide - sym.W) / 2, y0); if (lo != null) o.Add(lo, (wide - lo.W) / 2, y0 + sym.Desc + lo.Asc + size * 0.02); if (up != null) o.Add(up, (wide - up.W) / 2, y0 - sym.Asc - up.Desc - size * 0.02); o.Add(body, wide + size * 0.16); o.W += size * 0.06; return o;
    }
    Box Deriv(Derivative d, double size, double small, double axis)
    {
        double s = size * 0.9; Box Mk(bool top) { var l = new Box { Asc = s * 0.76, Desc = s * 0.22 }; var g = Glyph("d", s, It); l.Add(g, 0); double x = g.W; if (!top) { var v = Row(d.Var, s, slot: true); l.Add(v, x); x += v.W; } if (d.Order != null) { if (top) { var k = Row(d.Order, small * 0.95, slot: true); l.Add(k, x + 1, -s * 0.42); } else { var k = Row(d.Order, small * 0.95, slot: true); k.Row = null; l.Add(k, x + 1, -s * 0.42); } } return l; }
        var a = Mk(true); var b = Mk(false); double w = Math.Max(a.W, b.W) + size * 0.2, gap = size * 0.12; var o = new Box(); o.Add(a, (w - a.W) / 2, -axis - gap - a.Desc); o.Add(b, (w - b.W) / 2, -axis + gap + b.Asc); var body = Row(d.Body, size, slot: true); o.Add(body, w + size * 0.12); o.W += size * 0.06; o.Draw = (dc, p) => dc.DrawLine(Line(size), new Point(p.X, p.Y - axis), new Point(p.X + w, p.Y - axis)); return o;
    }
    bool _bold; // inside bold(…), used for vectors
    Box AccentBox(Accent a, double size)
    {
        if (a.Kind == "bold") { bool was = _bold; _bold = true; try { return Row(a.Body, size, slot: true); } finally { _bold = was; } }
        var b = Row(a.Body, size, slot: true); var o = new Box(); o.Add(b, 1); o.W = b.W + 2; double y = b.Asc + size * 0.06; o.Asc = y + size * 0.16;
        o.Draw = (dc, p) => { var pen = Line(size); double l = p.X + 1, r = p.X + o.W - 1, t = p.Y - y, m = (l + r) / 2, h = size * 0.1; switch (a.Kind) { case "bar": dc.DrawLine(pen, new(l, t), new(r, t)); break; case "vec": dc.DrawLine(pen, new(l, t), new(r, t)); dc.DrawLine(pen, new(r - h, t - h * 0.8), new(r, t)); dc.DrawLine(pen, new(r - h, t + h * 0.8), new(r, t)); break; case "hat": dc.DrawLine(pen, new(m - h * 1.4, t), new(m, t - h * 1.2)); dc.DrawLine(pen, new(m, t - h * 1.2), new(m + h * 1.4, t)); break; default: dc.DrawEllipse(ink, null, new(m, t - h * 0.4), size * 0.05, size * 0.05); break; } }; return o;
    }
    Box Inline(InlineMath m, double size) { var b = Row(m.Body, size * 1.04, slot: true); var o = new Box(); o.Add(b, size * 0.08); o.W = b.W + size * 0.16; return o; }

    /// <summary>Finds the box drawn for a row, with its origin.</summary>
    public static (Box box, Point at)? Find(Box root, MathRow r, Point p) { if (root.Row == r) return (root, p); foreach (var k in root.Kids) if (Find(k, r, new Point(p.X + k.X, p.Y + k.Y)) is { } f) return f; return null; }

    /// <summary>Nearest caret position to a point given relative to the box's baseline origin.</summary>
    public static (MathRow row, int index) Hit(Box row, Point p)
    {
        int best = 0; double bd = double.MaxValue; for (int i = 0; i < row.Carets.Count; i++) { var c = row.Carets[i]; double dy = p.Y < c.y - c.a ? c.y - c.a - p.Y : p.Y > c.y + c.d ? p.Y - c.y - c.d : 0, d = dy * 1000 + Math.Abs(p.X - c.x); if (d < bd) { bd = d; best = i; } }
        foreach (var k in row.Kids) if (k.Node is { Slots.Count: > 0 } && p.X >= k.X && p.X <= k.X + k.W && p.Y >= k.Y - k.Asc - 3 && p.Y <= k.Y + k.Desc + 3) { var q = new Point(p.X - k.X, p.Y - k.Y); Box? near = null; double nd = double.MaxValue; foreach (var (b, o) in Rows(k, new Point())) { double dx = Math.Max(0, Math.Max(o.X - q.X, q.X - o.X - b.W)), dy = Math.Max(0, Math.Max(o.Y - b.Asc - q.Y, q.Y - o.Y - b.Desc)), d = dx + dy * 1.5; if (d < nd) { nd = d; near = b; no = o; } } if (near != null && nd < 6) return Hit(near, new Point(q.X - no.X, q.Y - no.Y)); }
        return (row.Row!, best);
    }
    [ThreadStatic] static Point no;
    static IEnumerable<(Box, Point)> Rows(Box b, Point p) { foreach (var k in b.Kids) { var q = new Point(p.X + k.X, p.Y + k.Y); if (k.Row != null) yield return (k, q); else foreach (var r in Rows(k, q)) yield return r; } }
}
