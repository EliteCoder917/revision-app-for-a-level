"""Reads OCR mark schemes: a table of Question, Answer, Marks and Guidance with bullets, code, small tables and level descriptions."""
from __future__ import annotations
import re
from pathlib import Path
import pymupdf
from .layout import Line, Tok, bars, fold_fractions, fold_roots, lines_of, tokens
from .mathread import strokes
from .msread import say

BULLET = re.compile(r"^\s*(?:[•●▪◦○\uf0b7·∙]|[-–−](?=\s|[A-Z¬…]))\s*|^\s*o\s+(?=\S)"); ROMAN = "i|ii|iii|iv|v|vi|vii|viii|ix"
JUNK = re.compile(r"^(?:PMT|H\d{3}/\d\d.*|Mark Scheme|(?:June|November|October) 20[\dx]{2}|\d{1,2}|Question|Answer|Marks?|Guidance|END OF MARK SCHEME)$", re.I); ONE = re.compile(r"(?<![A-Za-z0-9])\s*\(\s*(\d)\s*(?:marks?)?\s*\)")

NAME = re.compile(rf"\*?\(?\d{{0,2}}\)?\*?\(?(?:[a-h])?\)?\*?\(?(?:{ROMAN})?\)?\*?|Questi?|on|Question|PMT|[()*]", re.I)

def tables(page) -> list[tuple]:
    """Each separate table on a page."""
    H, V = strokes(page); V = [v for v in V if v[2] - v[1] > 5]; spans: list[list[float]] = []
    for _, a, b in sorted(V, key=lambda v: v[1]):
        if spans and a < spans[-1][1] + 6: spans[-1][1] = max(spans[-1][1], b)
        else: spans.append([a, b])
    return [c for a, b in spans if (c := columns(page, H, [v for v in V if a - 1 <= v[1] and v[2] <= b + 1]))]

def columns(page, H: list, V: list) -> tuple | None:
    """The edges of the answer, marks and guidance columns, and where rows start and end."""
    if not V: return None
    head = next((w for w in page.get_text("words") if w[4] == "Answer" and any(k[4] in ("Mark", "Marks") and abs(k[1] - w[1]) < 6 and k[0] > w[0] for k in page.get_text("words"))), None)
    if head and max(v[2] for v in V) < head[1]: return None # the tables above it are something else
    top, low = min(v[1] for v in V), max(v[2] for v in V); long: dict[float, float] = {}
    for x, a, b in V:
        k = next((k for k in long if abs(k - x) < 7), None)
        long[k if k is not None else x] = long.get(k, 0) + b - a if k is not None else b - a
    X = sorted(x for x, n in long.items() if n > 0.72 * (low - top)); cols = list(zip(X, X[1:]))
    best = None
    marks = [i for i, (a, b) in enumerate(cols) if 22 < b - a < 95 and i and a > X[0] + 190 and (i + 1 == len(cols) or X[-1] - b > 95)]
    if marks:
        i = marks[-1] if len(marks) < 2 or cols[marks[-1]][0] - cols[marks[0]][0] > 60 else marks[0]; k = 0
        words = [w for w in page.get_text("words") if top - 2 < (w[1] + w[3]) / 2 < low + 2]
        while k < i - 1 and cols[k][1] - cols[k][0] < 110 and all(NAME.fullmatch(w[4]) for w in words if cols[k][0] - 1 < (w[0] + w[2]) / 2 < cols[k][1] + 1): k += 1
        best = (X[0], cols[k][0], cols[i][0], cols[i][1], X[-1] if i + 1 < len(cols) else page.rect.width)
    if not best: return None
    m = (best[2] + best[3]) / 2; ys = [top]
    for y in sorted(h[2] for h in H if h[0] < m < h[1]) + [low]:
        if y - ys[-1] > 6: ys.append(y)
    return best, ys, H, V

def program(l: Line) -> str:
    """A line of code, with the answers that are printed in bold kept bold."""
    part = any(t.bold for t in l.toks if t.text.strip()) and not all(t.bold for t in l.toks if t.text.strip()); out = ""
    for t in l.toks:
        s = t.text.replace("*", "\\*")
        out += re.sub(r"^(\s*)(.*?)(\s*)$", r"\1**\2**\3", s) if part and t.bold and s.strip() else s
    return out.replace("****", "").rstrip()

def small(H, V, x0, x1, y0, y1) -> list[tuple]:
    """Tables printed inside a cell, as their boxes and inner lines."""
    v = [k for k in V if x0 + 3 < k[0] < x1 - 3 and y0 - 1 < k[1] and k[2] < y1 + 1]; h = [k for k in H if x0 - 1 < k[0] and k[1] < x1 + 1 and y0 + 3 < k[2] < y1 - 1 and k[1] - k[0] > 14]
    out = []
    for a in sorted(v, key=lambda k: k[1]):
        b = next((b for b in out if a[1] < b[3] + 3 and a[2] > b[1] - 3), None)
        if b: b[0] = min(b[0], a[0]); b[1] = min(b[1], a[1]); b[2] = max(b[2], a[0]); b[3] = max(b[3], a[2])
        else: out.append([a[0], a[1], a[0], a[2]])
    r = []
    for a, t, b, l in out:
        ends = [e for k in h if t - 3 < k[2] < l + 3 for e in k[:2]]; X = sorted({round(k[0]) for k in v if t - 2 < k[1] and k[2] < l + 2} | {round(min(ends)), round(max(ends))} if ends else {round(k[0]) for k in v if t - 2 < k[1] and k[2] < l + 2}); Y = sorted({round(k[2]) for k in h if t - 3 < k[2] < l + 3}); X = [x for i, x in enumerate(X) if not i or x - X[i - 1] > 4]; Y = [y for i, y in enumerate(Y) if not i or y - Y[i - 1] > 4]
        if len(X) >= 3 and len(Y) >= 2: r.append((X, Y))
    return r

def cell(toks: list[Tok], rules: list, H, V, x0, y0, x1, y1, n) -> list[dict]:
    """The lines of a cell: words, code with its indents, and rows of small tables."""
    T = [t for t in toks if x0 - 1 <= (t.x0 + t.x1) / 2 <= x1 + 1 and y0 - 1 <= t.base <= y1 + 2]; out = []
    for X, Y in small(H, V, x0, x1, y0, y1):
        inside = [t for t in T if X[0] - 2 < (t.x0 + t.x1) / 2 < X[-1] + 2 and Y[0] - 1 < t.base < Y[-1] + 3]; ids = {id(t) for t in inside}
        if not inside: out.append({"y": Y[0], "x": X[0], "x1": X[-1], "kind": "empty", "text": "", "page": n}); continue
        T = [t for t in T if id(t) not in ids]
        grid = []
        for a, b in zip(Y, Y[1:]):
            row = []
            for c, d in zip(X, X[1:]):
                k = [t for t in inside if c - 1 < (t.x0 + t.x1) / 2 < d + 1 and a - 1 < t.base < b + 2]; row.append(" ".join(say(l) for l in lines_of(k, n)).strip() if k else "")
            if any(row): grid.append((a, row))
        keep = [i for i in range(len(X) - 1) if any(row[i] for _, row in grid)] # leave out empty columns
        for a, row in grid: out.append({"y": a + 8, "x": X[0], "x1": X[-1], "kind": "row", "text": " | ".join(row[i] or " " for i in keep), "page": n})
    r = [b for b in rules if x0 - 1 < b.x0 and b.x1 < x1 + 1 and y0 < b.y0 < y1]; T, left = fold_fractions(T, r, 200); T, _ = fold_roots(T, left)
    for l in lines_of(T, n):
        ink = [t for t in l.toks if t.text.strip()]; code = ink and sum(len(t.text.strip()) for t in ink if t.mono) > 0.6 * sum(len(t.text.strip()) for t in ink)
        s = program(l) if code else say(l); s = re.sub(r"\s*\ufffd\s*", " – ", s)
        if not s.strip() or JUNK.match(s.strip()) and not (s.strip().isdigit() and l.base < y1 - 6 and n >= 0 and y1 < 545): continue
        first = ink[0]; w = first.size * 0.6; lead = len(first.text) - len(first.text.lstrip())
        out.append({"y": l.base, "x": first.x0 + lead * w if first.mono else first.x0, "x1": max(t.x1 for t in ink), "kind": "code" if code else "text", "text": s.strip(), "page": n, "bold": all(t.bold for t in ink), "first": len(ink[0].text.split()[0]) * first.size * 0.5 if ink[0].text.split() else 0, "size": first.size})
    return sorted(out, key=lambda d: d["y"])

LAB = re.compile(rf"^\s*(\d{{1,2}})?\s*\*?\s*\(?([a-h])?\)?\s*\*?\s*\(?({ROMAN})?\)?\s*\*?\s*$", re.I)

def read(path: Path) -> dict[tuple, dict]:
    doc = pymupdf.open(path); out: dict[tuple, dict] = {}; q = a = r = None; begun = False
    for n in range(len(doc)):
        page = doc[n]
        if page.rotation: page.remove_rotation()
        text = page.get_text()
        if not begun and not (re.search(r"^\s*Question", text, re.M) and re.search(r"\bAnswer\s*$", text, re.M) and re.search(r"^\s*Marks?\s*$", text, re.M)): continue
        found = tables(page)
        if not found or begun and len(re.findall(r"^\s*\d{1,2}\s?[a-g]\s*(?:\d\s*)*$", text, re.M)) > 5 or re.search(r"AO1\.1\s+AO1\.2\s+AO2\.1|^\s*Assessment Objectives\s*$", text, re.M) and begun: continue
        begun = True; toks = tokens(page); rules = bars(page)
        for (L0, A, M, G, E), ys, H, V, y0, y1 in ((*c, y0, y1) for c in found for y0, y1 in zip(c[1], c[1][1:])):
            lab = " ".join(t.text.strip() for t in sorted((t for t in toks if t.x1 < A + 3 and y0 - 1 < t.base < y1 + 1 and t.text.strip()), key=lambda t: t.x0)); lab = re.sub(r"\s+", " ", lab).replace("PMT", "").replace(" )", ")").replace("( ", "(").strip()
            ans = cell(toks, rules, H, V, A, y0, M, y1, n); mark = " ".join(t.text for t in sorted((t for t in toks if M - 1 < (t.x0 + t.x1) / 2 < G + 1 and y0 - 1 < t.base < y1 + 1), key=lambda t: (t.base, t.x0))); gd = cell(toks, rules, H, V, G, y0, E, y1, n)
            if re.search(r"Question", lab) and any(x["text"].startswith("Answer") for x in ans) or not ans and not gd and re.fullmatch(r"(?:Question|Answer|Marks?|Guidance|\s)*", lab + mark): continue
            m = LAB.match(lab)
            if m and any(m.groups()):
                if m[1] and int(m[1]) != q: q, a, r = int(m[1]), None, None
                if m[2]: a, r = m[2].lower(), None
                if m[3]: r = m[3].lower()
            elif lab: out.setdefault(("odd", lab, n), {"answer": ans, "guidance": gd, "marks": mark, "pages": {n}})
            if q is None: continue
            e = out.setdefault((q, a, r), {"answer": [], "guidance": [], "marks": "", "pages": set()}); e["answer"] += ans; e["guidance"] += gd; e["marks"] += " " + mark; e["pages"].add(n); e.setdefault("edge", (A, M, G, E))
    return out

def flow(L: list[dict], right: float) -> list[str]:
    """Joins lines that were only broken because the column ended."""
    out: list[str] = []; prev = None; left = {p: min(l["x"] for l in L if l["kind"] == "code" and l["page"] == p) for p in {l["page"] for l in L if l["kind"] == "code"}}
    for l in L:
        s = l["text"]
        if l["kind"] == "code": s = "\u00a0" * max(0, round((l["x"] - left[l["page"]]) / (l["size"] * 0.6))) + s
        same = prev and prev["kind"] == l["kind"] == "text" and prev["page"] == l["page"] and not BULLET.match(s) and prev["x1"] + l["first"] + 7 > right and l["y"] - prev["y"] < l["size"] * 1.75 and (not prev.get("bold") or l.get("bold"))
        if same: out[-1] += ("" if out[-1].endswith("-") and not out[-1].endswith(" -") else " ") + s
        else: out.append(s)
        prev = l
    return [x for x in out if x.strip()]

GENERIC = re.compile(r"^\W*(?:up to |max(?:imum)? ?(?:of )?)?\d+ ?marks?\b|^\W*(?:1|one|2|two) (?:mark )?(?:per|each|for each)\b|^\W*(?:e\.?g\.?|examples?|for example|or|any (?:one|two|three|four|\d))\W*:?\W*(?:from\W*)?$|^\W*award\b", re.I)

def build(e: dict, marks: int) -> tuple[dict | None, str]:
    A, M, G, E = e["edge"]; ans = flow(e["answer"], M); gd = flow(e["guidance"], E); why = "picture" if any(x["kind"] == "empty" for x in e["answer"]) else ""; full = "\n".join(ans); guide = "\n".join(gd)
    if not ans: return None, "no answer text"
    if re.search(r"mark band|level 3|high level", full, re.I): return {"criteria": [], "notes": (full + ("\n\nIndicative content:\n" + guide if guide else ""))[:9000]}, why
    pts: list[dict] = []; head: list[str] = []; code: list[str] = []; notes: list[str] = []; bullets = [s for s in ans if BULLET.match(s)]; kinds = {l["text"]: l["kind"] for l in e["answer"]}
    if bullets:
        for s in ans:
            if BULLET.match(s):
                t = BULLET.sub("", s).strip(); h = " ".join(head).strip(); head = []; pts.append({"text": (f"{h} " if h and not GENERIC.search(h) else "") + t}); notes += [h] if h and GENERIC.search(h) else []
            elif s.lstrip("\u00a0") in kinds and kinds[s.lstrip("\u00a0")] in ("code", "row"): 
                if pts and not code and re.search(r"(?::|…|e\.g\.?|\b(?:the|a|to|of|and|or|as|in|with|variable|called|from))\s*$", pts[-1]["text"]) and len(s) < 60: pts[-1]["text"] += " " + s.strip()
                else: code.append(s)
            elif re.fullmatch(r"\(?1 (?:mark )?(?:per|for each) ?[-−–•]?.{0,14}(?:max(?:imum)? ?\d+)?\)?", s.strip(), re.I): notes.append(s)
            elif not pts or re.search(r":\s*$", s) or len(s) < 40 and not code and s[:1].isupper(): head.append(s)
            else: code.append(s)
        code = [*code, *head]
    else: # no bullets: a point for each line that carries its own mark, or the whole answer
        ones = [ONE.search(s) for s in ans]
        if sum(int(o[1]) for o in ones if o) >= marks > 1 and not any(l["kind"] != "text" for l in e["answer"]): pts = [{"text": s} for s in ans]
        else: return {"criteria": [{"id": "c1", "text": full, "marks": marks, "kind": "B"}], **({"notes": guide} if guide else {})}, why
    for p in pts:
        f = ONE.findall(p["text"]); p["marks"] = sum(map(int, f)) if f else 1; p["text"] = ONE.sub("", p["text"]).strip()
    each = re.search(r"\b2 marks (?:for|per) each|1 mark (?:per|for each) (?:pair|identif\w+)", " ".join(notes) + full, re.I); total = sum(p["marks"] for p in pts)
    if total < marks and len(pts) == 1: pts[0]["marks"] = marks; total = marks
    if total < marks: # fewer bullets than marks: the whole answer, with what each mark is for
        return {"criteria": [{"id": "c1", "text": full, "marks": marks, "kind": "B"}], **({"notes": guide} if guide else {})}, why
    if total > marks: notes.insert(0, f"Up to {marks} mark{'s' * (marks > 1)}.")
    N = "\n".join(dict.fromkeys(x for x in (*notes, *(["Also shown in the mark scheme:"] if code and not re.match(r"(?i)\W*(?:e\.?g|example|accept|allow|note)", code[0]) else []), *code, *gd) if x))
    return {"criteria": [{"id": f"c{i}", "text": p["text"], "marks": p["marks"], "kind": "B"} for i, p in enumerate(pts, 1) if p["text"]], **({"notes": N[:9000]} if N else {})}, why
