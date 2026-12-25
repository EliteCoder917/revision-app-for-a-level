"""Runs the importer on an original two-page paper made here, so the tests need no exam material."""
import pymupdf, pytest
from revingest import edexcel
from revingest.build import classify, response, series_of, to_app
from revingest.packlib import load_topics, question_leaves, read_pack, validate, write_pack

B, R, I = "tibo", "tiro", "tiit"

def paper(path):
    d = pymupdf.open(); d.new_page()
    p = d.new_page(); w = lambda x, y, s, f=R, z=12: p.insert_text((x, y), s, fontname=f, fontsize=z)
    w(43, 80, "1", B); w(61, 80, "Which quantity is a vector?"); y = 110
    for k, t in zip("ABCD", ("energy", "force", "mass", "power")): w(95, y, k, B); w(115, y, t); y += 20
    w(350, y, "(Total for Question 1 = 1 mark)", B)
    w(43, 260, "2", B); w(61, 260, "A trolley of mass 2.0 kg rolls down a ramp as shown."); p.draw_line((150, 380), (330, 380)); p.draw_line((150, 380), (330, 300)); p.draw_line((330, 300), (330, 380)); w(340, 345, "ramp")
    w(61, 420, "(a) State what is meant by acceleration."); w(496, 420, "(1)", B); w(61, 450, "(b) The speed "); w(136, 450, "v", I); w(143, 450, " is given by "); w(210, 450, "v", I); w(216, 445, "2", R, 7); w(222, 450, " = 2"); w(244, 450, "as", I); w(256, 450, "."); w(79, 470, "(i) Calculate the final speed."); w(496, 470, "(2)", B); w(330, 500, "Speed = ............................"); w(76, 530, "(ii) Explain why the measured speed is lower."); w(496, 530, "(2)", B); w(350, 560, "(Total for Question 2 = 5 marks)", B)
    d.save(path)

def scheme(path):
    d = pymupdf.open(); d.new_page(); d.new_page(); p = d.new_page()
    rows = [("Question Number", "Acceptable answers", "Mark"), ("1", "The only correct answer is B", "1"), ("2(a)", "Rate of change of velocity (1)", "1"), ("2(b)(i)", "Use of the equation (1)|Speed = 3.0 m/s (1)", "2"), ("2(b)(ii)", "Friction acts (1)|So resultant force is less (1)", "2")]; y = 80
    for r in rows:
        for x0, x1, t in zip((60, 150, 450), (150, 450, 520), r):
            p.draw_rect((x0, y, x1, y + 44))
            for i, l in enumerate(t.split("|")): p.insert_text((x0 + 5, y + 16 + i * 15), l, fontname=R, fontsize=11)
        y += 44
    d.save(path)

@pytest.fixture
def built(tmp_path):
    paper(tmp_path / "q.pdf"); scheme(tmp_path / "m.pdf"); qs, assets = edexcel.parse(tmp_path / "q.pdf", "t"); e = edexcel.parse_scheme(tmp_path / "m.pdf"); tp = load_topics("edexcel-9ph0")
    return [(to_app(q, f"t-q{q['number']}", {"subject": "Physics"}, tp, e, edexcel.scheme_for, "Original test paper", 0), q) for q in qs], assets

def test_structure_marks_and_types(built):
    (a, qa), (b, qb) = built[0]; assert not qa["flags"] - {"no topic"} and not qb["flags"] - {"no topic"}
    p = a["parts"][0]; assert p["response"]["type"] == "single" and [o["blocks"][0]["text"] for o in p["response"]["options"]] == ["energy", "force", "mass", "power"] and p["scheme"]["choices"] == ["B"]
    assert [x["label"] for x in b["parts"]] == ["(a)", "(b)"] and [x["label"] for x in b["parts"][1]["parts"]] == ["(i)", "(ii)"]; assert [x["marks"] for x in question_leaves(b)] == [1, 2, 2]; assert [x["response"]["type"] for x in question_leaves(b)] == ["extended", "numeric", "extended"]
    assert any(x["type"] == "figure" for x in b["stimulus"]) and "ramp" not in " ".join(x.get("text", "") for x in b["stimulus"]).replace("a ramp as", ""); assert "$v^(2)=2as$" in b["parts"][1]["blocks"][0]["text"].replace(" ", ""); assert len(list(question_leaves(b))[1]["scheme"]["criteria"]) == 2

def test_pack_round_trip_and_checks(built, tmp_path):
    qs = [q for q, _ in built[0]]; pack = {"schema": 1, "id": "t", "version": "1", "title": "t", "licence": "original", "course": {"id": "c"}, "topics": [{k: v for k, v in t.items() if k != "keywords"} for t in load_topics("edexcel-9ph0")], "papers": [{"id": "p", "maxMark": 6, "questions": [q["id"] for q in qs]}], "questions": qs, "boundaries": []}
    write_pack(pack, built[1], tmp_path / "t.revpack"); again, files = read_pack(tmp_path / "t.revpack"); assert again == pack and files == built[1]; pack["papers"][0]["maxMark"] = 7; assert any("add up to 6" in e for e in validate(pack, built[1])); assert any("missing image" in e for e in validate(pack, {}))

def test_missing_marks_are_flagged(tmp_path):
    d = pymupdf.open(); d.new_page(); p = d.new_page(); p.insert_text((43, 80), "1", fontname=B, fontsize=12); p.insert_text((61, 80), "(a) Explain resonance in a bridge.", fontname=R, fontsize=12); p.insert_text((496, 80), "(1)", fontname=B, fontsize=12); p.insert_text((61, 100), "(b) State one use of damping.", fontname=R, fontsize=12); p.insert_text((350, 120), "(Total for Question 1 = 4 marks)", fontname=B, fontsize=12); d.save(tmp_path / "x.pdf"); q = edexcel.parse(tmp_path / "x.pdf", "x")[0][0]; assert "marks don't add up" in q["flags"] or "part without marks" in q["flags"]

def test_names_and_topics():
    assert series_of("June 2024 (v2) QP") == ("June", 2024, "v2") and series_of("Specimen QP") is None
    assert classify("Calculate the half-life of the radioactive isotope", load_topics("edexcel-9ph0"))[0] == "ph-11.2"; assert response({"blocks": [{"type": "text", "text": "Sketch the graph on the axes"}], "marks": 2}, "Physics", "g.png") == {"type": "drawing", "background": "g.png"}


def test_aqa_answer_key_grids():
    from revingest.aqa import key_grid
    assert key_grid("Q 7 8 9 10 A B C D A Q 11 12 13 14 Ans A A B C") == [(7, "B"), (8, "C"), (9, "D"), (10, "A"), (11, "A"), (12, "A"), (13, "B"), (14, "C")]
    assert key_grid("Total 6 | 7 8 9 10 A A C D") == [(7, "A"), (8, "A"), (9, "C"), (10, "D")]  # a page total is not a question number
    assert key_grid("7 8 9 10 A B") == []  # never guess when the counts differ


def test_separate_mechanics_and_statistics_papers_get_their_own_names():
    assert series_of("June 2023 QP (Mech)") == ("June", 2023, "Mech") and series_of("June 2023 QP (Stats)") == ("June", 2023, "Stats")
    assert series_of("June 2023 QP") == ("June", 2023, None)


def test_powers_are_kept_and_missing_ones_are_noticed():
    from revingest.edexcel import NO_POWER
    from revingest.layout import Tok, clean, lines_of, rich
    t = lambda s, x, base, size, w: Tok(s, x, base - size, x + w, base, base, size)
    line = lines_of([t("3.5 × 10", 121, 152, 12, 40), t("22", 161, 146.5, 8.52, 9), t(" N ", 170, 152, 12, 12), t("A longer line of ordinary text at the usual size", 93, 105, 11, 200)], 1)[-1]
    assert rich(line) == "3.5 × 10²² N"
    assert NO_POWER.search("3.5 × 10 N") and NO_POWER.search("2 x 10.") and not NO_POWER.search("3.5 × 10²² N") and not NO_POWER.search("5 × 100") and not NO_POWER.search("$3×10^(4)$ m")
    assert rich(lines_of([t("nuclide ", 60, 80, 11, 40), t("56", 110, 74.5, 8.5, 8), t("27", 110, 82, 8.5, 8), t("Fe", 118, 80, 12, 12)], 1)[0]) == "nuclide ⁵⁶₂₇Fe"
    assert clean("\uf050", "Wingdings2") == "✓" and clean("\uf050", "Symbol") == "Π"


def test_layout_repairs():
    from revingest.edexcel import carry, new_part, room_to_write
    from revingest.layout import Line, Tok, centre_letters
    t = lambda s, x, base, w=40: Tok(s, x, base - 11, x + w, base, base, 11)
    line = lambda base, *ts: Line(list(ts), 1, base - 11, base, base, ts[0].x0, ts[-1].x1)
    items = [line(100, t("B", 90, 100, 8), t("second", 110, 100)), line(124, t("starts above", 110, 124)), line(130, t("C", 90, 130, 8)), line(136, t("ends below", 110, 136))]
    centre_letters(items); assert [i.plain for i in items] == ["Bsecond", "C", "starts above", "ends below"]  # a letter centred beside two lines
    assert not room_to_write(line(100, t("T =", 200, 100, 20), t("al", 224, 100, 9))) and room_to_write(line(100, t("Speed =", 200, 100), t("m", 420, 100, 9)))
    a, b = new_part("(a)"), new_part("(b)"); a.update(marks=2, blocks=[{"type": "text", "text": "Find x."}, {"type": "text", "text": "The rope then breaks under the load of the whole plank."}], _m=1); carry(a, b)
    assert [x["text"] for x in b["blocks"]] == ["The rope then breaks under the load of the whole plank."] and len(a["blocks"]) == 1


def test_symbols_are_read_by_shape_whatever_their_code():
    from revingest import glyphs
    font = pymupdf.Font("symb"); page = pymupdf.open().new_page(width=300, height=200)
    def draw(s, x, y): tw = pymupdf.TextWriter(page.rect); tw.append((x, y), s, font=font, fontsize=12); tw.write_text(page); return font.glyph_advance(ord(s)) * 12
    for i, (code, drawn) in enumerate([("3", "−"), ("O", "="), ("1", "+"), ("3", "3"), ("u", "×"), ("r", "±"), (".", "("), ("T", "θ"), ("S", "π"), ("x", "•")]): # wrong codes found in real papers
        w = draw(drawn, 20 + i * 25, 60); assert glyphs.read(page, "SymbolMT", code, 20 + i * 25, 60, w, 12, {}) == drawn
    assert glyphs.read(page, "SymbolMT", "3", 250, 150, 6.5, 12, {}) == "\ufffd"  # nothing drawn there: say so, never guess


def test_small_raised_fraction_is_a_power():
    from revingest.layout import Tok, fold_fractions, lines_of, rich
    t = lambda s, x, base, size, w: Tok(s, x, base - size, x + w, base, base, size, s == "t")
    toks, _ = fold_fractions([t("v = 3", 60, 100, 12, 30), t("t", 91, 100, 12, 4), t("1", 96, 90, 7, 4), t("2", 96, 99, 7, 4)], [pymupdf.Rect(95.5, 92, 100.5, 92)])
    assert "t^(((1)/(2)))" in rich(lines_of(toks, 1)[0])


def test_answer_prompts_stay_with_their_own_part():
    from revingest.edexcel import starts_background as s
    assert s("Given that") and s("Priya timed how long each candle burned in a sealed jar.")
    assert not s("the height of the ramp and the average speed of the trolley") and not s("Colours of the first pair Red-topped, long-stemmed, × Blue-topped, short-stemmed") and not s("Answer kg")


def test_table_borders_are_not_fraction_bars():
    from revingest.layout import bars
    page = pymupdf.open().new_page(); page.draw_line((100, 100), (160, 100)); page.draw_line((200, 100), (260, 100)); page.draw_line((200, 100), (200, 140))
    assert [round(b.x0) for b in bars(page)] == [100]


def test_ocr_code_marks_and_labels(tmp_path):
    from revingest import ocr
    from revingest.edexcel import walk
    d = pymupdf.open(); d.new_page(); p = d.new_page(); w = lambda x, y, s, f="helv": p.insert_text((x, y), s, fontname=f, fontsize=11)
    w(50, 90, "1", "hebo"); w(72, 90, "This program adds numbers."); w(72, 110, "for i = 1 to 3", "cour"); w(98, 124, "total = total + i", "cour"); w(72, 138, "next i", "cour"); w(72, 170, "(a)*", "hebo"); w(95, 170, "State what the program prints."); w(95, 190, "." * 60); w(530, 190, "[2]", "hebo"); w(72, 220, "(b)", "hebo"); w(95, 220, "Name the type of loop used."); w(530, 220, "[1]", "hebo"); w(200, 260, "END OF QUESTION PAPER", "hebo")
    f = tmp_path / "q.pdf"; d.save(f); qs, _ = ocr.parse(f, "x"); q = qs[0]
    assert len(qs) == 1 and q["total"] == 3 and [(x["label"], x["marks"]) for x in walk(q["root"])] == [("(a)", 2), ("(b)", 1)]
    assert next(b["text"] for b in q["root"]["blocks"] if b["type"] == "code") == "for i = 1 to 3\n    total = total + i\nnext i"
    e = {(1, "a", None): {"lines": ["● Six", "● … because 1 + 2 + 3", "● On one line"], "marks": 2, "guidance": []}}
    assert [c["text"] for c in ocr.scheme_for(e, 1, "a", None, 2, None)["criteria"]] == ["Six … because 1 + 2 + 3", "On one line"] and ocr.scheme_for(e, 1, "a", None, 3, None) is None


def test_a_question_shown_as_printed_keeps_its_drawing_and_drops_answer_lines():
    from revingest import printed
    d = pymupdf.open(); p = d.new_page(); p.insert_text((60, 100), "7 The graph shows a line.", fontsize=11); p.draw_line((150, 130), (150, 220)); p.draw_line((150, 220), (260, 220)); p.draw_line((150, 220), (250, 140)); p.insert_text((60, 260), "Find its gradient.", fontsize=11)
    for y in range(300, 420, 24): p.draw_line((46, y), (549, y))
    text = [(0, 60, 90, 200, 102), (0, 60, 250, 160, 262)]; got = printed.with_drawings(d, text, (0, 90), (0, 700)); extra = [b for b in got if b not in text]
    assert len(extra) == 1 and 125 < extra[0][2] < 135 and 215 < extra[0][4] < 225  # the graph, and none of the lines to write on
    q = {"total": 3, "boxes": got, "plain": ["The graph shows a line."]}; app = {"id": "x-q7", "number": "7", "topics": [], "parts": [{"id": "x-q7-a", "label": "", "marks": 3, "blocks": [{"type": "text", "text": "garbled"}], "response": {"type": "working"}, "scheme": {"criteria": [], "notes": "No mark scheme was matched."}}]}; assets = {}
    out = printed.make(app, q, d, assets, {(7, None, None): {"boxes": [(0, 60, 90, 200, 102)]}}, d, {"unknown symbol"}); part = out["parts"][0]
    assert out["asPrinted"] and part["marks"] == 3 and part["blocks"] == [] and part["scheme"]["printed"] and len(assets) == 2 and app["parts"][0]["blocks"]


def test_marks_from_the_scheme_only_fix_a_paper_when_they_explain_everything():
    from revingest.build import reconcile
    from revingest.edexcel import new_part
    def paper(*marks): return [{"number": str(i), "total": m, "root": {**new_part(), "marks": m}, "flags": set()} for i, m in enumerate(marks, 1)]
    row = lambda e, q, a, r: e.get((q, a, r)); qs = paper(4, 0, 6); reconcile(qs, {(2, None, None): {"marks": 5}}, 15, row); assert [q["total"] for q in qs] == [4, 5, 6]
    qs = paper(4, 0, 6); reconcile(qs, {(2, None, None): {"marks": 5}}, 20, row); assert [q["total"] for q in qs] == [4, 0, 6]  # five more are still missing, so nothing is assumed


def test_latex_becomes_app_maths_or_is_refused():
    import pytest as pt
    from revingest.latex import Unknown, linear, rich
    for a, b in [(r"\frac{dy}{dx} = 3x^2", "((dy)/(dx)) = 3x^(2)"), (r"\int_{0}^{\frac{\pi}{2}} \sin 2x \, \mathrm{d}x", "int(0,((π)/(2)), sin 2x ,x)"), (r"\sum_{r=1}^{n} r^2 = 5", "sum(r=1,n, r^(2) )= 5"), (r"\sqrt[3]{x+1}", "root(3,x+1)"), (r"30^{\circ}", "30°"), (r"x \in \mathbb{R}", "x ∈ ℝ"), (r"\overrightarrow{AB} = \begin{pmatrix} 3 \\ -2 \end{pmatrix}", "vec(AB) = binom(3,−2)"), (r"\left(\frac{1}{2}x\right)", "( ((1)/(2))x )")]: assert linear(a).replace(" ", "") == b.replace(" ", ""), a
    assert rich(r"Find $x$ when $y = 2$, to 3 s.f. (5 marks)") == "Find $x$ when $y = 2$, to 3 s.f. (5 marks)"
    for bad in (r"\begin{pmatrix} 1 & 2 \\ 3 & 4 \end{pmatrix}", r"\foo{x}", r"\frac{1}{2", r"\int x^2"):
        with pt.raises((Unknown, ValueError)): linear(bad)


def test_transcribed_questions_must_agree_with_the_paper():
    import copy, pytest as pt
    from revingest.latex import rich
    from revingest.transcribe import convert
    assert rich("Given $x \text{ cm}$ and $\theta = \frac{1}{2}$") == 'Given $x " cm"$ and $θ = ((1)/(2))$'
    base = {"id": "p-q4", "number": "4", "topics": [], "stimulus": [], "parts": [], "asPrinted": True}; plain = "4 A stone falls freely from rest through 45 metres. (a) Find the time taken. (2) (b) State one assumption you made. (1)"
    good = {"unreadable": False, "intro": [{"kind": "text", "text": "A stone falls freely from rest through 45 metres."}], "parts": [{"label": "(a)", "intro": [{"kind": "text", "text": "Find the time taken."}], "marks": 2, "answer": "working", "scheme": {"points": [{"text": "Uses $s = \\frac{1}{2}gt^2$", "marks": 1}, {"text": "3.0 s", "marks": 1}], "notes": ""}}, {"label": "(b)", "intro": [{"kind": "text", "text": "State one assumption you made."}], "marks": 1, "answer": "written", "scheme": {"points": [{"text": "No air resistance", "marks": 1}], "notes": ""}}]}
    q, _ = convert(good, base, 3, plain, [], False); assert [(p["label"], p["marks"], p["response"]["type"], len(p["scheme"]["criteria"])) for p in q["parts"]] == [("(a)", 2, "working", 2), ("(b)", 1, "extended", 1)] and "asPrinted" not in q
    def bad(change, total=3):
        r = copy.deepcopy(good); change(r)
        with pt.raises(ValueError): convert(r, base, total, plain, [], False)
    bad(lambda r: r["parts"].pop()); bad(lambda r: None, 4); bad(lambda r: r["parts"][0].update(marks=3)); bad(lambda r: r.update(unreadable=True))
    bad(lambda r: r["intro"][0].update(text="A stone is thrown upwards quickly from the ground through 45 metres.")); bad(lambda r: r["parts"][0]["intro"][0].update(text="Find the time taken $\\mystery{x}$.")); bad(lambda r: r["intro"][0].update(text="A stone falls freely."))

def test_typed_maths_becomes_app_text():
    from revingest.latex import rich
    assert rich(r"$\mathbf{v} = 6t\mathbf{i} - 5t^{\frac{3}{2}}\mathbf{j}$").count("bold(") == 3
    assert rich("- a mean of $3$\n- a \\textbf{rough} plane") == "• a mean of 3\n• a **rough** plane"
    assert '"\u2003"' in rich(r"$y = \ln x \quad x > 0$") # the condition stays apart from the formula
    assert rich(r"$n = 31 \quad \sum r = 174.9$").count("∑") == 1

def test_shared_marks_and_pseudocode_indents():
    from revingest.transcribe import indent, settle
    part = lambda l, m, t: {"label": l, "marks": m, "answer": "working", "intro": [{"kind": "text", "text": t}]}
    ps = settle({"intro": [], "parts": [part("(a)", 1, "State one."), part("(b)(i)", 3, "find $P(X = 4)$"), part("(b)(ii)", 3, "find $P(X > 7)$")]}, {"number": "1", "parts": []}, 4)["parts"]
    assert [(p["label"], p["marks"]) for p in ps] == [("(a)", 1), ("(b)(i) and (ii)", 3)]
    assert indent("01 for i = 0 to 4\n02 if x == i then\n03 return i\n04 endif\n05 next i").split("\n")[2] == "03     return i"

def test_typed_scheme_must_match_the_page():
    from revingest.schemes import check, scheme
    part = {"marks": 2, "response": {"type": "working"}, "scheme": {}}; e = {"points": [{"code": "M1", "text": "$\\tan x = 3\\sqrt{3}$", "marks": 1}, {"code": "A1", "text": "$x = 79.1^\\circ$", "marks": 1}], "notes": ""}
    assert check(e, part, "tan x = 3 3 x = 79.1") is None and [c["kind"] for c in scheme(e, part)["criteria"]] == ["M", "A"]
    e["points"][1]["text"] = "$x = 97.1^\\circ, y = 55.2, z = 40.8$"; assert "numbers" in check(e, part, "tan x = 3 3 x = 79.1")
