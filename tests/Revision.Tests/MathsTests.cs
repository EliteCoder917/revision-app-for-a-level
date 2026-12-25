using Revision.Core.Maths;
namespace Revision.Tests;

public class MathsTests
{
    static MathEditorModel Ed(string typed = "") { var e = new MathEditorModel(maths: true); e.Type(typed); return e; }
    static string L(string typed) => Ed(typed).ToLinear();

    [Fact] public void Exponent_is_raised_immediately_and_right_exits() { var e = Ed("x^3"); Assert.IsType<Script>(e.Doc.Lines[0].Row.Items[1]); e.Right(); e.Type("+2"); Assert.Equal("x^(3)+2", e.ToLinear()); }
    [Fact] public void Edit_3_to_12_with_keyboard_only() { var e = Ed("x^3"); e.Right(); e.Type("+2"); e.Left(); e.Left(); e.Left(); e.Backspace(); e.Type("12"); Assert.Equal("x^(12)+2", e.ToLinear()); Assert.Equal("x^{12}+2", MathSerializer.ToLatex(e.Doc.Lines[0].Row)); }
    [Theory]
    [InlineData("x^12", "x^(12)")] [InlineData("x^(-2)", "x^(−2)")] [InlineData("x^(n+1)", "x^(n+1)")] [InlineData("x^-2", "x^(−2)")]
    [InlineData("v_0", "v_(0)")] [InlineData("x_1^2", "x_(1^(2))")] [InlineData("(x+1)/(x-2)", "((x+1)/(x−2))")] [InlineData("(x+1)/(x-2)+3", "((x+1)/(x−2))+3")]
    [InlineData("sqrt(x^2", "sqrt(x^(2))")] [InlineData("1/2", "((1)/(2))")] [InlineData("3+2x/5", "3+((2x)/(5))")] [InlineData("a<=b", "a≤b")] [InlineData("a>=b", "a≥b")] [InlineData("a!=b", "a≠b")]
    [InlineData("2pi ", "2π ")] [InlineData("theta+alpha=", "θ+α=")] [InlineData("alphabet+", "alphabet+")] [InlineData("sin(x)", "sin(x)")] [InlineData("(1+(2/3", "(1+(((2)/(3))")]
    public void Typing(string typed, string expected) => Assert.Equal(expected, L(typed).Replace("2π ", "2π "));
    [Fact] public void Root_spans_nested_power() { var e = Ed("sqrt(x^2"); e.Right(); e.Type("+1)"); e.Type("+5"); Assert.Equal("sqrt(x^(2)+1)+5", e.ToLinear()); }
    [Fact] public void Scientific_notation() { var e = Ed("3.2*10^-5"); Assert.Equal("3.2×10^(−5)", e.ToLinear()); Assert.Equal(3.2e-5, Calculator.Eval(e.Doc.Lines[0].Row), 12); }
    [Fact] public void Nested_fraction() { var e = Ed("1/(1+1/x"); e.Right(); e.Type(")"); e.Type("=y"); Assert.Equal("((1)/(1+((1)/(x))))=y", e.ToLinear()); }

    [Fact]
    public void Integral_and_derivative_templates_have_slots_in_tab_order()
    {
        var e = Ed(); e.Insert("int"); e.Type("0"); Assert.True(e.Tab(false)); e.Type("pi"); e.Tab(false); e.Type("x^2"); e.Right(); e.Tab(false); e.Type("x"); e.Tab(false); e.Type("="); Assert.Equal("int(0,π,x^(2),x)=", e.ToLinear());
        e = Ed(); e.Insert("diffn"); e.Type("2"); e.Tab(false); e.Type("x"); e.Tab(false); e.Type("y"); e.Tab(true); Assert.Equal("diffn(2,x,y)", e.ToLinear()); Assert.Contains("\\frac{d^{2}}{dx^{2}}", MathSerializer.ToLatex(e.Doc.Lines[0].Row)); e.Tab(false); e.Tab(false); Assert.False(e.Tab(false));
    }
    [Fact]
    public void Undo_redo_restores_expression_and_caret() { var e = Ed("x^3"); e.Right(); e.Type("+2"); var full = e.ToJson(); e.Undo(); e.Undo(); Assert.Equal("x^(3)", e.ToLinear()); e.Redo(); e.Redo(); Assert.Equal(full, e.ToJson()); e.Type("y"); Assert.EndsWith("+2y", e.ToLinear()); }
    [Fact]
    public void Every_structure_survives_save_and_linear_round_trip()
    {
        foreach (var s in new[] { "((x^(2)+1)/(sqrt(x)))", "int(0,1,x^(2),x)+int(cos(x),x)", "root(3,x)+abs(x−1)", "binom(n,r)p^(r)", "sum(r=1,n,r^(2))", "lim(h→0,((f(x+h)−f(x))/(h)))", "diffn(2,x,y)", "vec(a)+hat(n)", "log_(2)(8)", "x_(1)^(2)", "2πsin(2θ)", "2bold(i)−a bold(j)", "col(1,−8,2)=2col(a,b,c)" })
        { var d = LinearParser.ParseDocument(s, true); var j = MathSerializer.ToJson(d); Assert.Equal(j, MathSerializer.ToJson(MathSerializer.FromJson(j))); Assert.Equal(s, MathSerializer.ToLinear(d)); Assert.Equal(j, MathSerializer.ToJson(LinearParser.ParseDocument(MathSerializer.ToLinear(d), true))); }
    }
    [Fact]
    public void Prose_is_never_changed_and_can_hold_inline_maths()
    {
        var e = new MathEditorModel(maths: false); e.Type("pi and x^3 cost 1/2 - "); Assert.Equal("pi and x^3 cost 1/2 - ", e.ToLinear()); e.ToggleInlineMaths(); e.Type("x^3"); e.ToggleInlineMaths(); e.Type(" ok"); Assert.Equal("pi and x^3 cost 1/2 - ⟦x^(3)⟧ ok", e.ToLinear());
        var r = MathSerializer.FromJson(e.ToJson()); Assert.Equal(e.ToLinear(), MathSerializer.ToLinear(r));
    }
    [Fact]
    public void Multi_line_selection_copy_paste_and_line_joins()
    {
        var e = Ed("a=1"); e.NewLine(); e.Type("b=2"); e.SelectAll(); var c = e.CopySelection()!; e.Backspace(); Assert.Equal("", e.ToLinear()); e.Paste(c); Assert.Equal("a=1\nb=2", e.ToLinear()); e.Home(); e.Backspace(); Assert.Equal("a=1b=2", e.ToLinear());
        e = Ed("x+1"); e.Home(); e.End(true); e.Insert("sqrt"); Assert.Equal("sqrt(x+1)", e.ToLinear()); e.SelectAll(); e.TypeChar('/'); Assert.StartsWith("((sqrt(x+1))/(", e.ToLinear());
    }
    [Theory, InlineData("Asqrt(x)", "A sqrt(x)"), InlineData("2xsqrt(x+2)", "2x sqrt(x+2)"), InlineData("abint(0,1,x,x)", "ab int(0,1,x,x)"), InlineData("tbold(i)", "t bold(i)"), InlineData("sqrt(x)", "sqrt(x)")]
    public void A_letter_before_a_structure_stays_a_letter(string s, string read) => Assert.Equal(read, MathSerializer.ToLinear(LinearParser.ParseDocument(s, true)));
    [Fact] public void Incomplete_expression_survives_reload() { var e = Ed("x^"); var d = MathSerializer.FromJson(e.ToJson()); Assert.Equal("x^()", MathSerializer.ToLinear(d)); }
    [Fact] public void Backspace_steps_into_structures_before_deleting() { var e = Ed("1/2"); e.Right(); e.Backspace(); Assert.Equal("((1)/(2))", e.ToLinear()); e.Backspace(); e.Backspace(); Assert.Equal("1", e.ToLinear()); }
    [Fact] public void Random_typing_never_breaks_the_model()
    {
        var rnd = new Random(1); const string keys = "x2+-*/^_()=<!pi sqrt,.";
        for (int k = 0; k < 300; k++)
        {
            var e = new MathEditorModel(maths: k % 3 != 0);
            for (int n = 0; n < 60; n++)
                switch (rnd.Next(14)) { case 0: e.Left(rnd.Next(3) == 0); break; case 1: e.Right(rnd.Next(3) == 0); break; case 2: e.Backspace(); break; case 3: e.Delete(); break; case 4: e.Undo(); break; case 5: e.Redo(); break; case 6: e.Insert(new[] { "int", "frac", "sqrt", "diffn", "sum", "abs", "vec", "sq", "x10" }[rnd.Next(9)]); break; case 7: e.Vertical(rnd.Next(2) * 2 - 1); break; case 8: e.NewLine(); break; case 9: e.Tab(rnd.Next(2) == 0); break; default: e.TypeChar(keys[rnd.Next(keys.Length)]); break; }
            var j = e.ToJson(); Assert.Equal(j, MathSerializer.ToJson(MathSerializer.FromJson(j)));
        }
    }

    [Theory]
    [InlineData("2+3*4", 14)] [InlineData("(2+3)*4", 20)] [InlineData("2^3^2", 512)] [InlineData("-3^2", -9)] [InlineData("sin(30)", 0.5)] [InlineData("sin^(-1)(0.5)", 30)] [InlineData("5!", 120)] [InlineData("binom(5,2)", 10)] [InlineData("2π", 6.283185307)]
    [InlineData("log_(2)(8)", 3)] [InlineData("ln(e)", 1)] [InlineData("root(3,-27)", -3)] [InlineData("((1)/(4))", 0.25)] [InlineData("sin^(2)(30)", 0.25)] [InlineData("1/2/2", 0.25)] [InlineData("50%", 0.5)]
    public void Calculator_works(string s, double v) => Assert.Equal(v, Calculator.Eval(s), 8);
    [Fact] public void Calculator_radians() => Assert.Equal(1, Calculator.Eval("sin(π/2)", AngleMode.Radians), 10);
    [Theory] [InlineData("1/0")] [InlineData("2+")] [InlineData("(2")] [InlineData("sqrt(-1)")] [InlineData("System.IO")] [InlineData("int(0,1,x,x)")] [InlineData("x+1")] [InlineData("tan(90)")] [InlineData("")]
    public void Calculator_gives_clear_errors(string s) => Assert.Throws<CalcException>(() => Calculator.Eval(s));
}
