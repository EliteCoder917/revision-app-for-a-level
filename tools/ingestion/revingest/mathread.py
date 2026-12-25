"""Reads Edexcel maths mark schemes: a table of Scheme, Marks and AOs for each question, then the notes on marking it."""
from __future__ import annotations
import re
from pathlib import Path
import pymupdf
from .layout import Line, Tok, bars, fold_fractions, fold_roots, lines_of, tokens
from .msread import balanced, say

CODE = re.compile(r"(d{0,2}[MAB]\s?\d)\s?((?:\*|ft|cso|cao|dep|d|oe|\s)*)"); TOTAL = re.compile(r"^\W*\(?\[?(\d{1,2})\)?\]?\W*$"); END = re.compile(r"\(?\s*(?:Total\s*)?\d{1,2}\s*marks?\s*\)?|^\W*notes\b|^\W*Question\s*\d+\s*(?:continued\s*)?notes", re.I)
LABEL = re.compile(r"(?<![A-Za-z])\(?([a-h])\)?(?=\W|\d|$)\s*(?:\(?(i{1,3}|iv|v)\)?(?=\W|$))?|\((i{1,3}|iv|v)\)"); JUNK = re.compile(r"^(?:PMT|\d{1,3}|Pearson Edexcel Level.*|.*Sample Assessment Materials.*|.*Issue \d.*|Question|Scheme|Marks|AOs?|continued|blank page)$", re.I)

def region(toks: list[Tok], rules: list, x0: float, y0: float, x1: float, y1: float, n: int) -> list[Line]:
    t = [k for k in toks if x0 <= (k.x0 + k.x1) / 2 <= x1 and y0 <= k.base <= y1 + 1]; r = [b for b in rules if x0 - 1 < b.x0 and b.x1 < x1 + 1 and y0 < b.y0 < y1]
    seen = set(); t = [k for k in t if not ((c := (k.text, round(k.x0), round(k.base))) in seen or seen.add(c))]
    t = [Tok(**{**vars(k), "text": "..."}) if re.fullmatch(r"\s*[.…]{4,}\s*", k.text) and k.x1 - k.x0 < 130 else k for k in t]
    t, left = fold_fractions(t, r, 330); t, _ = fold_roots(t, left); out = lines_of(t, n)
    for l in out: # two things side by side
        toks_: list[Tok] = []; last = None
        for k in l.toks:
            if k.text.strip() or k.maths:
                if last is not None and k.x0 - last.x1 > 26 and len(last.text.strip()) + len(k.text.strip()) > 1 and not re.fullmatch(r"\s*(?:\(?[a-h]\)|d?[MAB]\d\S*:?|•|[ivx]+\)|\(i+\))\s*", last.text): toks_.append(Tok(" ⁞ ", last.x1, k.y0, k.x0, k.y1, l.base, 11))
                last = k
            toks_.append(k)
        l.toks = toks_
    return out

def strokes(page) -> tuple[list, list]:
    """Horizontal and vertical lines of tables."""
    H, V = [], []
    for d in page.get_drawings():
        for it in d["items"]:
            if it[0] == "l":
                a, b = it[1], it[2]
                if abs(a.y - b.y) < 0.8 and abs(a.x - b.x) > 12: H.append((min(a.x, b.x), max(a.x, b.x), a.y))
                elif abs(a.x - b.x) < 0.8 and abs(a.y - b.y) > 6: V.append((a.x, min(a.y, b.y), max(a.y, b.y)))
            elif it[0] == "re":
                r = it[1]
                if r.height < 2 and r.width > 12: H.append((r.x0, r.x1, (r.y0 + r.y1) / 2))
                elif r.width < 2 and r.height > 6: V.append(((r.x0 + r.x1) / 2, r.y0, r.y1))
                elif r.width > 12 and r.height > 6: H += [(r.x0, r.x1, r.y0), (r.x0, r.x1, r.y1)]; V += [(r.x0, r.y0, r.y1), (r.x1, r.y0, r.y1)]
    return H, V

def cuts(H: list, x: float, y0: float, y1: float) -> list[float]:
    """Where lines cross a column, from top to bottom."""
    ys = sorted(y for a, b, y in H if a <= x <= b and y0 - 2 < y < y1 + 2); out = [y0]
    for y in ys:
        if y - out[-1] > 5: out.append(y)
    if y1 - out[-1] > 5: out.append(y1)
    return out

def heads(page, toks: list[Tok]) -> list[dict]:
    words = [w for w in page.get_text("words")]; out = []
    for w in words:
        if not re.fullmatch(r"Scheme", w[4]): continue
        row = [v for v in words if abs((v[1] + v[3]) / 2 - (w[1] + w[3]) / 2) < 14]; m = next((v for v in row if re.fullmatch(r"Marks?", v[4]) and v[0] > w[2]), None); a = next((v for v in row if re.fullmatch(r"AOs?", v[4]) and v[0] > w[2]), None); q = next((v for v in row if re.match(r"Qu|Q$|Alt|\d", v[4]) and v[2] < w[0]), None)
        if m: out.append({"y": max(v[3] for v in (w, m)), "top": min(w[1], m[1]), "scheme": w, "marks": m, "aos": a, "q": q, "text": " ".join(v[4] for v in sorted(row, key=lambda v: v[0]) if v[2] < w[0])})
    return sorted(out, key=lambda h: h["y"])

def clean(s: str) -> str:
    s = re.sub(r"\s*⁞\s*", "\u2003\u2003", s.strip(" ⁞")).replace("„", "≤"); s = re.sub(r"(?<=\$) …\s?(?=[−\d])", " ≥ ", s); s = re.sub(r"[ \t\n]+", " ", s).strip(); return re.sub(r"\s*\.{8,}\s*|-{8,}|_{6,}", "", s).strip()

def ident(s: str, q: int | None) -> tuple[int | None, str | None, str | None, bool]:
    """Question, letter and numeral named in a label cell, and whether it's another way of doing a part."""
    alt = not re.search(r"(?:way|method)\s*1\b", s, re.I) and bool(re.search(r"\balt|\bway\b|\bor\b|special|\bSC\b|method", s, re.I)); s = re.sub(r"(?i)(?:alt\w*|way|method)\s*\d*|cont\w*|qu\w*|part|\bor\b|via|division|notes?", " ", s)
    m = re.match(r"\W*(\d{1,2})(?!\d)", s); num = int(m[1]) if m else None; rest = s[m.end():] if m else s; k = LABEL.search(rest); a = r = None
    if k: a, r = k[1], k[2] or k[3]
    return num, a, r, alt

def read(path: Path, numbers: list[int]) -> list[dict]:
    """Rows of marks and lines of notes, in order, each with the question and part it belongs to."""
    doc = pymupdf.open(path); out: list[dict] = []; q = a = r = None; alt = False; cols = None; on = False; shift = 0
    for n in range(len(doc)):
        page = doc[n]
        if page.rotation: page.remove_rotation()
        toks = tokens(page); rules = bars(page); H, V = strokes(page); hs = heads(page, toks); W, B = page.rect.width, page.rect.height; y = 0
        if not hs and q is None: continue
        spots = [(h["top"] - 1, h) for h in hs]
        # what's above the first header carries on from the page before
        blocks = []
        if q is not None: blocks.append((0, spots[0][0] if spots else B, None))
        for i, (t, h) in enumerate(spots): blocks.append((t, spots[i + 1][0] if i + 1 < len(spots) else B, h))
        for top, low, h in blocks:
            if h:
                sx0, mx0 = h["scheme"][0], h["marks"][0]; mid = h["y"] + 14; X = sorted({round(x, 1) for x, u, v in V if u - 3 < mid < v + 3}); left = [x for x in X if (h["q"][2] if h["q"] else 0) - 4 < x < sx0]; right = [x for x in X if h["scheme"][2] < x < mx0 + 3]; after = [x for x in X if x > h["marks"][2] - 4]
                left.sort(key=lambda x: -sum(min(v, low) - max(u, h["y"]) for x2, u, v in V if abs(x2 - x) < 1.5 and v > h["y"] and u < low)) # the longest line, not one inside a small table
                cols = (left[0] if left else (h["q"][2] + 12 if h["q"] else 100), right[-1] if right else mx0 - 12, after[0] if after else (h["aos"][0] - 6 if h["aos"] else W)); num, a2, r2, alt = ident(h["text"], q); alt = alt and num is None
                if num is not None and num in numbers and num != q: q, a, r = num, a2, r2
                on = True; y = h["y"] + 1
            else: y = 0
            end = low
            if not h and cols and any(re.fullmatch(r"\s*\d\.\d[abc]?\s*", t.text) and t.x0 > cols[2] - 4 and t.base < low for t in toks) and any(CODE.fullmatch(t.text.strip()) and cols[1] - 2 < (t.x0 + t.x1) / 2 < cols[2] + 6 for t in toks): on = True # a table carried on without its heading
            if on and cols:
                L, R, M = cols; mk = [t for t in toks if R - 2 < (t.x0 + t.x1) / 2 < M + 6 and y < t.base < low and t.text.strip()]
                if not h and not any(CODE.search(t.text) for t in mk): on = False # the table ended on the page before
                stop = [l for l in region(toks, [], 0, y, W, low, n) if END.search(l.plain.strip()) and (l.x0 > L or re.match(r"\W*(?:notes|question)", l.plain, re.I)) and len(l.plain) < 60]
                if on and stop: end = stop[0].base + 3
            if on and cols: # a letter typed in the same run as the words beside it
                L = cols[0]; more = []
                for t in toks:
                    if t.x0 < L - 2 and t.x1 > L + 8 and y < t.base < end and (m := re.match(r"\s*(\([a-h]\))\s+(?=\S)", t.text)): more += [Tok(m[1], t.x0, t.y0, L - 1, t.y1, t.base, t.size), Tok(t.text[m.end():], L + 1, t.y0, t.x1, t.y1, t.base, t.size, t.italic, t.bold)]
                    else: more.append(t)
                toks = more
            if on and cols:
                L, R, M = cols; ys = cuts([k for k in H if k[0] < L + 8 and k[1] > L + 0.3 * (R - L)], L + 5, y, end); lab = cuts(H, max(8, L - 12), y, end)
                names = [(l.base, l.y0, l.plain) for l in region(toks, [], 0, y, L, end, n) if not JUNK.match(l.plain.strip()) or l.plain.strip().isdigit()]
                for i in range(len(names) - 1, 0, -1): # "(b)" with "Way 2" under it
                    if re.match(r"(?i)\W*(?:way|alt|method)", names[i][2]) and names[i][0] - names[i - 1][0] < 24: names[i - 1] = (*names[i - 1][:2], names[i - 1][2] + " " + names.pop(i)[2])
                for u, v in zip(ys, ys[1:]):
                    codes = []; tot = False
                    for l in region(toks, [], R, u, M, v, n):
                        s = re.sub(r"\bDM(?=\d)", "dM", re.sub(r"M\s?\(A\)\s?(?=\d)", "A", l.plain.replace("−", "-"))); found = [(m[1].replace(" ", ""), re.sub(r"\s", "", m[2])) for m in CODE.finditer(s)]
                        codes += [(l.base, c, t) for c, t in found]
                        if not found and TOTAL.match(s): tot = True
                    text = [l for l in region(toks, rules, L, u, R, v, n) if l.plain.strip() and (l.plain.strip().isdigit() or not JUNK.match(l.plain.strip()))]
                    cell = next(((c, d) for c, d in zip(lab, lab[1:]) if c - 2 <= (u + v) / 2 <= d + 2), (y, end)); here = [x for x in names if cell[0] - 1 <= x[0] <= cell[1] + 2]
                    if not here or any(u + 8 < c < v - 8 for c in lab): here = [x for x in names if u - 1 <= x[0] <= v + 2] or here # one box beside several label boxes
                    several = sum(bool(LABEL.search(x[2])) for x in here) > 1
                    if len(here) > 1 and not several: here = [(here[0][0], here[0][1], " ".join(x[2] for x in here))]
                    def named(y_: float) -> tuple | None: return next((x for x in reversed(here) if x[0] <= y_ + 6), here[0] if here else None)
                    def use(x: tuple | None) -> bool:
                        nonlocal q, a, r, shift
                        if not x: return False
                        num, a2, r2, al = ident(x[2], q)
                        if num is not None and shift + num in numbers and shift: num += shift
                        elif num == 1 and q == 5 and max(numbers) == 10: shift = 5; num = 6 # the 2018 specimen Paper 3 starts again at 1 for Mechanics
                        if num is not None and num in numbers and num != q and (q is None or num > q): q, a, r = num, None, None
                        if a2 and a2 != a: a, r = a2, None
                        if r2: r = r2
                        return al
                    if codes:
                        near: dict[int, list[Line]] = {i: [] for i in range(len(codes))}; whose = [named(c[0]) if several else None for c in codes]
                        for l in text:
                            own = named(l.base) if several else None; pick = [i for i in range(len(codes)) if whose[i] is own] or list(range(len(codes)))
                            near[min(pick, key=lambda i: (abs(codes[i][0] - l.base), i))].append(l)
                        if not several and len(ys) > 3 and len(codes) > 1 and any(not v2 for v2 in near.values()): # several marks for the same working
                            al = use(named(v - 8)); out.append({"q": q, "a": a, "r": r, "alt": alt or al, "code": "".join(c + t for _, c, t in codes), "marks": sum(int(c[-1]) for _, c, _ in codes), "text": [say(l) for l in text], "page": n, "kind": "row"})
                        else:
                            for i, (cy, c, t) in enumerate(codes):
                                al = use(named(cy) if several else named(v - 8)); out.append({"q": q, "a": a, "r": r, "alt": alt or al, "code": c + t, "marks": int(c[-1]), "text": [say(l) for l in near[i]], "page": n, "kind": "row"})
                    elif not text: use(named(v - 8)) if here else None
                    elif not tot: al = use(named(v - 8)); out.append({"q": q, "a": a, "r": r, "alt": alt or al, "code": "", "marks": 0, "text": [say(l) for l in text], "page": n, "kind": "loose"})
                y = end
                if stop: on = False
            if y < low - 5 and q is not None:
                for l in region(toks, rules, 0, y, W, min(low, B - 30), n):
                    s = clean(say(l))
                    if re.search(r"\w", s) and "\ufffd \ufffd" not in s and not JUNK.match(s) and not END.fullmatch(s): out.append({"q": q, "a": None, "r": None, "text": s, "page": n, "kind": "note", "x": l.x0})
    return out

PART = re.compile(r"^\W{0,2}(?:Q?\d{1,2}\s*)?\(?([a-h])\)\W?\s*(?:\(?(i{1,3}|iv|v)\)?)?(?=\W|\s|$)|^\d{1,2}\s?([a-h])\b|^\((i{1,3}|iv|v)\)")

def match(rows: list[dict], number: int, parts: list[tuple]) -> list[tuple[dict | None, str]]:
    """Points and notes for each part of a question, given as (letter, numeral, marks), and what's doubtful."""
    mine = [e for e in rows if e["q"] == number]; main = [e for e in mine if e["kind"] == "row" and not e["alt"]]; other = [e for e in mine if e["kind"] == "row" and e["alt"]]; loose = [e for e in mine if e["kind"] == "loose"]; got: dict[int, list] = {i: [] for i in range(len(parts))}; extra: dict[int, list] = {i: [] for i in range(len(parts))}
    # part by part: the first rows that carry the letter fill it up to its marks, whatever comes after is another method
    for a in dict.fromkeys(p[0] for p in parts):
        idx = [i for i, p in enumerate(parts) if p[0] == a]; pool = [e for e in main if e["a"] == a or a is None or len(set(p[0] for p in parts)) == 1 and e["a"] is None]
        if len(idx) > 1 and all(any(e["r"] == parts[i][1] for e in pool) for i in idx): # numerals are printed too
            for i in idx:
                have = 0
                for e in (e for e in pool if e["r"] == parts[i][1] or i == idx[0] and e["r"] is None):
                    if have >= parts[i][2]: extra[i].append(e)
                    else: got[i].append(e); have += e["marks"]
            continue
        k = 0; have = 0
        for e in pool:
            while k < len(idx) - 1 and have >= parts[idx[k]][2]: k += 1; have = 0
            if have >= parts[idx[k]][2]: extra[idx[k]].append(e)
            else: got[idx[k]].append(e); have += e["marks"]
    for i in range(1, len(parts)): # a part whose letter was left out follows on from the part before
        if not got[i] and extra[i - 1] and sum(e["marks"] for e in extra[i - 1]) >= parts[i][2]:
            have = 0
            while extra[i - 1] and have < parts[i][2]: e = extra[i - 1].pop(0); got[i].append(e); have += e["marks"]
            if have != parts[i][2]: extra[i - 1] = got[i] + extra[i - 1]; got[i] = []
    for e in other: extra[next((i for i, p in enumerate(parts) if p[0] == e["a"] and (e["r"] is None or p[1] in (None, e["r"]))), 0)].append(e)
    notes: dict[int, list[str]] = {i: [] for i in range(len(parts))}; at = None; num = None
    for e in (e for e in mine if e["kind"] == "note"):
        s = e["text"]
        if (m := PART.match(s)) and ((x := m[1] or m[2 + 1]) in {p[0] for p in parts} or m[4]):
            if x: at, num = x, m[2]
            else: num = m[4]
        for i in [i for i, p in enumerate(parts) if (at is None or p[0] == at) and (num is None or p[1] in (None, num))] or [i for i, p in enumerate(parts) if p[0] == at]: notes[i].append(s)
    out = []
    for i, (a, r, marks) in enumerate(parts):
        pts = [dict(e) for e in got[i]]
        for j in range(len(pts) - 1, -1, -1): # two marks for the same working
            if len(pts) > 1 and not any(clean(x) for x in pts[j]["text"]):
                k = pts[j - 1] if j else pts[1]; k["marks"] += pts[j]["marks"]; k["code"] = k["code"] + pts[j]["code"] if j else pts[j]["code"] + k["code"]; pts.pop(j)
        total = sum(e["marks"] for e in pts); L = [x for e in loose if e["a"] == a and (not r or e["r"] in (None, r)) for x in e["text"]]
        if not pts: out.append((None, "no rows")); continue
        lines = flow(notes[i]); alt = [f"{e['code']}: " + " ".join(e["text"]) for e in extra[i]]; text = "\n".join([*L, *lines, *(["Another method:", *alt] if alt else [])])
        crit = [{"id": f"c{j}", "text": "\n".join(clean(x) for x in e["text"] if re.search(r"\w", clean(x))), "marks": e["marks"], "kind": next((c for c in "MAB" if c in e["code"]), "B"), "code": e["code"]} for j, e in enumerate(pts, 1)]; why = f"{total} of {marks}" if total != marks else ""
        if not why and any(not c["text"] for c in crit): why = "empty point"
        out.append(({"criteria": crit, **({"notes": text[:6000]} if text else {})}, why))
    return out

def flow(L: list[str]) -> list[str]:
    """Wrapped note lines run on; a mark code, a part, a bullet or an example starts a new line."""
    out: list[str] = []
    for s in L:
        s = re.sub(r"^\(?[a-h]\)?(?:\((?:i{1,3}|iv|v)\))?\W*$|^Notes?:?$", "", s).strip()
        if not s or re.fullmatch(r"[\d\s.−-]{1,40}", s): continue
        if out and not re.match(r"^\W{0,2}(?:\(?[a-h]\)|(?:\d(?:st|nd|rd|th)\s*)?d{0,2}[MAB]\d|SC\b|NB|N\.B|Notes?\b|Alt|OR\b|or\b|e\.?g|Eg|•|Condone|Allow|Do not|Way|Method|If\b)", s) and len(out[-1]) + len(s) < 900 and not out[-1].endswith(":"): out[-1] += " " + s
        else: out.append(s)
    return out
