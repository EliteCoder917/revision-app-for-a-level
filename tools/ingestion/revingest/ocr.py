"""Rebuilds OCR questions. Numbers are in the left margin, marks are printed as [2] at the right, and program code keeps its lines and indents."""
from __future__ import annotations
import re
from pathlib import Path
import pymupdf
from .edexcel import Builder, finish, new_part, place, table_options, walk, walk_all, words
from .layout import Line, Table, bars, fold_fractions, fold_roots, is_rule, lines_of, read_page, rich, tokens, within

SKIP = re.compile(r"^(.{0,3}OCR 20\d\d|Section [A-C]\b|SECTION [A-C]\b|Answer (all|any|both)|Turn over|PLEASE DO NOT|DO NOT WRITE|BLANK PAGE|H446|PMT$|Q\d+: .*©|If you (use|need) (this|additional|extra)|.{0,3}ANSWER SPACE|(EXTRA|ADDITIONAL) ANSWER)", re.I)
MARK = re.compile(r"\[(\d{1,2})\]\s*$")

def is_code(l: Line) -> bool:
    ink = [t for t in l.toks if t.text.strip()]; n = sum(len(t.text.strip()) for t in ink)
    return n > 0 and sum(len(t.text.strip()) for t in ink if t.mono) > 0.7 * n

GAP = "…………"
def add_code(b: Builder, l: Line, gaps: list = ()):
    """A line of code. A ruled line left for an answer, inside or after it, is shown as dots."""
    s = ""; prev = None; near = sorted((g for g in gaps if -2 < g.y0 - l.base < 6), key=lambda g: g.x0)
    for t in l.toks:
        if t.text.strip():
            for g in [g for g in near if g.x1 < t.x0 + (len(t.text) - len(t.text.lstrip())) * t.size * 0.6 + 4]: near.remove(g); s = s.rstrip(" ") + (" " if s.strip() and s.rstrip()[-1] not in "([." else "") + GAP + (" " if t.text.strip()[0] not in ")]." else "")
        s += t.text
    if near and near[-1].x0 > max(t.x1 for t in l.toks if t.text.strip()) - 4: s = s.rstrip() + ("" if s.rstrip()[-1:] in ("(", "[", ".") else " ") + GAP
    s = s.replace("\u00a0", " ").rstrip(); lead = len(s) - len(s.lstrip()); size = max(t.size for t in l.toks); at = l.toks[0].x0 + lead * size * 0.6; bs = b.cur["blocks"]
    if bs and bs[-1].get("_code") and bs[-1]["_p"] in (l.page, l.page - 1): bs[-1]["_code"].append((at, l.base, size, s.strip(), l.page)); bs[-1]["_p"] = l.page
    else: bs.append({"type": "code", "text": "", "_code": [(at, l.base, size, s.strip(), l.page)], "_p": l.page})

def lay_out_code(q: dict, gaps: dict = {}):
    """Turns positions on the page into spaces and blank lines."""
    for p in walk_all(q["root"]):
        for b in p["blocks"]:
            if b.get("_code"):
                ls = b["_code"]; left = min(x for x, *_ in ls); out = []; prev = None
                for x, base, size, s, page in ls:
                    if prev and prev[1] == page and base - prev[0] > size * 2.6: out.append((" " * max(0, round((g.x0 - left) / (size * 0.6))) + GAP) if (g := next((g for g in gaps.get(page, []) if prev[0] + 7 < g.y0 < base - 7), None)) else "")
                    out.append(" " * max(0, round((x - left) / (size * 0.6))) + s); prev = (base, page)
                b["text"] = "\n".join(out)

def trim(q: dict):
    """The numbers printed beside answer lines are not part of the question."""
    for p in walk_all(q["root"]):
        while p["blocks"] and p["blocks"][-1]["type"] == "text" and re.fullmatch(r"\d{1,2}\.?", p["blocks"][-1]["text"].strip()): p["blocks"].pop()
        for b in p["blocks"]:
            if b["type"] == "text": b["text"] = re.sub(r"(?<=[:a-z])\.$", "", b["text"]) if re.fullmatch(r"[A-Z][\w -]{2,28}:?\.", b["text"]) and " " not in b["text"].strip() or b["text"].endswith(":.") else b["text"]

def parse(path: Path, prefix: str):
    doc = pymupdf.open(path); b = Builder(doc, prefix); expected = 1; ended = False; gaps: dict = {}
    def close():
        q = b.q; lay_out_code(q, gaps); trim(q); finish(q, sum(p["marks"] for p in walk(q["root"]))); b.questions.append(q); b.q = None; b.stack = []
    for n in range(1, len(doc)):
        if ended: break
        if doc[n].rotation: doc[n].remove_rotation()
        page = read_page(doc[n], n)
        if b.q is not None: b.q["flags"] |= page.flags
        gaps[n] = [g for g in bars(doc[n]) if g.width > 14] + [pymupdf.Rect(t.x0, t.base, t.x1, t.base) for t in tokens(doc[n]) if is_rule(t)]
        for at, it in enumerate(page.items):
            if isinstance(it, Line) and re.match(r"OCR is committed to seeking|Oxford Cambridge and RSA|Copyright Information", it.plain):
                ended = True
                if b.q is not None and b.cur["blocks"] and b.cur["blocks"][-1]["type"] == "figure": b.cur["blocks"].pop() # the logo
            if isinstance(it, Line) and re.match(r"END OF QUESTION PAPER|(EXTRA|ADDITIONAL) ANSWER SPACE", it.plain, re.I): ended = True
            if ended: break
            if not isinstance(it, Line):
                if b.q is None: continue
                if isinstance(it, Table) or it.rect.height > 14: b.see(n, it)
                if isinstance(it, Table):
                    b.q["source"].extend(words(doc[n].get_textbox(it.rect)))
                    if not table_options(b.cur, it.rows): b.cur["blocks"].append({"type": "table", "rows": it.rows, "headerRow": True})
                elif it.rect.height > 14: b.figure(it)
                continue
            seen = False; unstar(it); s = it.plain; ink = [t for t in it.toks if t.text.strip()]
            if not ink or SKIP.match(s) or it.base < 62 and re.fullmatch(r"\d{1,2}", s): continue
            k = re.match(r"^(\d{1,2})\s*\*?(?=\s|\(|$)", s)
            if k and int(k[1]) == expected and ink[0].x0 < 64 and (ink[0].bold or len(ink) > 1 and ink[1].x0 > 66 or len(ink[0].text.strip()) > 3):
                if b.q is not None: close()
                b.q = {"number": k[1], "source": [], "root": new_part(), "flags": set(page.flags), "page": n}; b.stack = [b.q["root"]]; expected += 1; b.see(n, it); seen = True
                it = drop(it, k.end()); s = it.plain
                if not s: continue
            if b.q is None: continue
            if not seen and not (re.fullmatch(r"[\s._…]*", s)): b.see(n, it)
            m = MARK.search(s)
            if m and ink[-1].x1 > 430:
                it = drop_mark(it); s = it.plain if it else ""
            b.q["source"].extend(words(re.sub(r"[._…]{4,}", " ", s)))
            if s and it is not None:
                last = b.cur["blocks"][-1] if b.cur["blocks"] else {}; after = page.items[at + 1] if at + 1 < len(page.items) else None
                name = is_code(it) and last.get("type") == "text" and last.get("_y") is not None and last["_p"] == it.page and 0 < it.base - last["_y"] < 17.5 and not re.search(r"[.:;?!]$", last["text"]) and not re.match(r"\d\d?\s", s) and not (isinstance(after, Line) and is_code(after) and after.base - it.base < 17.5) # the name of a variable at the start of a line of a sentence
                if is_code(it) and not name and not re.match(r"^\(([a-h]|i{1,3}|iv|v)\)", s): add_code(b, it, gaps[n])
                elif re.fullmatch(r"\d{1,2}", s) and max(t.size for t in it.toks) < 9: b.q["flags"].add("stray number")
                else: place(b, it, s, 0)
            if m and ink[-1].x1 > 430:
                if b.cur["marks"]: b.q["flags"].add("two marks for one part")
                b.cur["marks"] = (b.cur["marks"] or 0) + int(m[1]); b.cur["_m"] = len(b.cur["blocks"])
    if b.q is not None: close()
    return b.questions, b.assets

def unstar(l: Line):
    """An asterisk by a label only means that the quality of writing is assessed."""
    first = [t for t in l.toks if t.text.strip()][:4]
    for i, t in enumerate(first):
        t.text = re.sub(r"(\([a-z]{1,4}\))\s*\*", r"\1 ", re.sub(r"\(([a-z]{1,4})\*\)", r"(\1)", t.text))
        if i and t.text.strip() == "*" and re.search(r"(\([a-z]{1,4}\)|^\d{1,2})\s*$", first[i - 1].text): t.text = " "

def drop(l: Line, n: int) -> Line:
    """The line without its first n visible characters."""
    out, left = [], n
    for t in l.toks:
        s = t.text
        while s and left > 0:
            if not s[0].isspace() or left < n: left -= 1
            s = s[1:]
        if s.strip() or out:
            if out or s.strip(): out.append(type(t)(s if out else s.lstrip(), t.x0, t.y0, t.x1, t.y1, t.base, t.size, t.italic, t.bold, t.maths, t.mono))
    ink = [t for t in out if t.text.strip()]
    return Line(out, l.page, l.y0, l.y1, l.base, ink[0].x0 if ink else l.x0, l.x1)

def drop_mark(l: Line) -> Line | None:
    text = "".join(t.text for t in l.toks); cut = text.rstrip().rfind("["); out, at = [], 0
    for t in l.toks:
        keep = t.text[:max(0, cut - at)]; at += len(t.text)
        if keep: out.append(type(t)(keep, t.x0, t.y0, t.x1, t.y1, t.base, t.size, t.italic, t.bold, t.maths, t.mono))
    return Line(out, l.page, l.y0, l.y1, l.base, l.x0, l.x1) if any(t.text.strip() for t in out) else None

ID = re.compile(r"\(?\b(\d{1,2})?\s*\*?\s*\(?([a-h])?\)?\s*\*?\s*\(?(i{1,3}|iv|vi{0,3})?\)?\s*\*?$")

def parse_scheme(path: Path) -> dict[tuple, dict]:
    """Tables of question, part, sub-part, answer, mark and guidance. The question columns are narrow and come first."""
    doc = pymupdf.open(path); out: dict[tuple, dict] = {}; cur = None; q = a = r = None
    for n in range(1, len(doc)):
        page = doc[n]
        if page.rotation: page.remove_rotation()
        try: tabs = page.find_tables(use_layout=False).tables
        except Exception: continue
        every = tokens(page); rules = bars(page)
        for tab in tabs:
            if tab.col_count < 3 or tab.row_count * tab.col_count > 500 or pymupdf.Rect(tab.bbox).width < page.rect.width * 0.5: continue
            for row in tab.rows:
                cells = sorted((pymupdf.Rect(c) for c in row.cells if c), key=lambda c: c.x0); texts = []; lines = []
                for c in cells:
                    t, left = fold_fractions(within(every, c), [x for x in rules if c.x0 - 1 < x.x0 and x.x1 < c.x1 + 1 and c.y0 + 2 < x.y0 < c.y1 - 2]); t, _ = fold_roots(t, left); ls = lines_of(t, n); lines.append(ls); texts.append(" ".join(l.plain for l in ls))
                wide = [i for i, c in enumerate(cells) if c.width > 105]
                if not wide or re.match(r"\s*Question", texts[0]): continue
                ids = "".join(texts[:wide[0]]).replace(" ", ""); m = re.fullmatch(r"(\d{1,2})?\*?\(?([a-h])?\)?\*?\(?(i{1,3}|iv|vi{0,3})?\)?\*?", ids)
                if ids and m:
                    if m[1] and int(m[1]) != q: q, a, r = int(m[1]), None, None
                    if m[2]: a, r = m[2], None
                    elif m[1] and not m[3]: a = r = None
                    if m[3]: r = m[3]
                    cur = (q, a, r); out.setdefault(cur, {"lines": [], "marks": None, "guidance": []})
                elif ids or cur is None: continue
                e = out[cur]; e.setdefault("boxes", []).append((n, cells[0].x0, min(c.y0 for c in cells), cells[-1].x1, max(c.y1 for c in cells))); e["lines"] += [rich(l) if not is_code(l) else code_text(l, cells[wide[0]].x0) for l in lines[wide[0]]]
                for i in range(wide[0] + 1, len(cells)):
                    k = re.match(r"\s*(\d{1,2})\b", texts[i])
                    if cells[i].width < 105 and k and e["marks"] is None: e["marks"] = int(k[1])
                    elif cells[i].width > 105: e["guidance"] += [rich(l) for l in lines[i]]
    return out

def code_text(l: Line, left: float) -> str:
    size = max(t.size for t in l.toks); return "\u00a0" * min(24, max(0, round((l.x0 - left - 6) / (size * 0.6)))) + "".join(t.text for t in l.toks).strip().replace("*", "\\*").replace("$", "")

BULLET = re.compile(r"^\s*[•●▪○◦\uf0b7\uf0a7\-–]\s*")

def row(entries: dict, q: int, a: str | None, r: str | None) -> dict | None:
    """The matching row. A question with a single part is sometimes labelled in one document but not the other."""
    e = entries.get((q, a, r))
    if e is None and r is None and a and (q, a, "ii") not in entries: e = entries.get((q, a, "i"))
    if e is None and a is None and (q, "b", None) not in entries and (q, "b", "i") not in entries: e = entries.get((q, "a", None))
    return e

def fill_marks(questions: list, entries: dict):
    """A mark printed inside a diagram isn't read from the paper, so it's taken from the official scheme."""
    from .build import short
    def go(q, p, keys):
        for c in p["parts"]: go(q, c, keys + [short(c["label"])])
        if not p["parts"] and not p["marks"]:
            e = row(entries, int(q["number"]), *(keys + [None, None])[:2])
            if e and e["marks"]: p["marks"] = e["marks"]
    for q in questions:
        if "part without marks" in q["flags"]:
            go(q, q["root"], []); q["total"] = sum(p["marks"] for p in walk(q["root"]))
            if all(p["marks"] for p in walk(q["root"])): q["flags"].discard("part without marks")

def scheme_for(entries: dict, q: int, a: str | None, r: str | None, marks: int, options) -> dict | None:
    e = row(entries, q, a, r)
    if not e or not any(l.strip() for l in e["lines"] + e["guidance"]): return None
    if e["marks"] is not None and e["marks"] != marks: return None # the wrong row, so a person should look
    if options: # one letter, or it isn't multiple choice after all
        m = re.fullmatch(r"\s*\(?([A-D])\)?\s*", " ".join(e["lines"])); return {"choices": [m[1]], "criteria": [{"id": "c1", "text": f"The answer is {m[1]}", "marks": 1, "kind": "B"}]} if m and marks == 1 else None
    text = [l for l in e["lines"] if l.strip()]; notes = "\n".join(l for l in e["guidance"] if l.strip()); points: list[str] = []
    for l in text:
        if BULLET.match(l):
            s = BULLET.sub("", l)
            if points and re.match(r"^\s*(…|\.{2,})", s): points[-1] += " " + s
            else: points.append(s)
        elif points: points[-1] += " " + l.strip()
    lead = [l for l in text[:next((i for i, l in enumerate(text) if BULLET.match(l)), len(text))]]
    if marks < 9 and len(points) >= marks and len(points) <= max(marks * 4, 8) and all(2 < len(p) < 700 for p in points) and not any("\u00a0\u00a0" in l for l in text):
        return {"criteria": [{"id": f"c{i}", "text": p.strip(), "marks": 1, "kind": "B"} for i, p in enumerate(points, 1)], "notes": "\n".join(x for x in [f"Up to {marks} marks.", *lead, notes] if x.strip())[:5000]}
    full = "\n".join(text)
    if marks == 1 and full and len(full) < 400: return {"criteria": [{"id": "c1", "text": full, "marks": 1, "kind": "B"}], **({"notes": notes[:5000]} if notes else {})}
    return {"criteria": [], "notes": (full + ("\n" + notes if notes else "")).strip()[:7000]}
