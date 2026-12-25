"""Reads Edexcel science mark schemes: one marking point for each bullet, matched to the (1) printed beside it."""
from __future__ import annotations
import re, unicodedata
from pathlib import Path
import pymupdf
from .edexcel import QID
from .layout import Line, Tok, bars, fold_fractions, fold_roots, lines_of, rich, tokens, within

BULLET = re.compile(r"^\s*(?:[•●▪◦\uf0b7·]|[-–](?=\s))\s*"); ONE = re.compile(r"\(\s*(\d)\s*\)"); ALONE = re.compile(r"^\s*\(\s*(\d)\s*\)\s*$")
OR = re.compile(r"^\s*(?:\*\*)?\s*or\s*(?:\*\*)?\s*:?\s*$", re.I)

GENERIC = re.compile(r"following points?|makes? reference|^An? (?:explanation|description|calculation|answer|diagram|statement)\b|^Any \w+ from:?$|assesses a student|^EITHER$|^Max(?:imum)? ?\d", re.I)

def balanced(s: str, i: int) -> int:
    d = 0
    for k in range(i, len(s)):
        d += (s[k] == "(") - (s[k] == ")")
        if d == 0: return k + 1
    return -1

def lower(s: str) -> str:
    """A small fraction beside a sign or a word is only a fraction, not a power; after a root it's what's under the root."""
    i = 0; s = re.sub(r"(?<=[A-Za-z])\$([A-Za-z])\^(?=\(\(\()", r"\1 $^", s) # "of" before a fraction: its last letter isn't maths
    while (i := s.find("^(((", i)) >= 0:
        e = balanced(s, i + 1); before = s[:i].rstrip()
        if e < 0: i += 1; continue
        inner = s[i + 2:e - 1]; p = before[-1:]
        if p == "√": s = before[:-1] + f"sqrt({inner})" + s[e:]
        elif not p or p in "=+−–-×÷·($≈<>/ :,;~∝" or before.endswith("))") or len(before) < i: s = s[:i] + inner + s[e:]
        else: i = e
    return s

DOWN = str.maketrans("⁰¹²³⁴⁵⁶⁷⁸⁹⁻", "0123456789−"); UP = str.maketrans("0123456789-−–", "⁰¹²³⁴⁵⁶⁷⁸⁹⁻⁻⁻")

def level(s: str) -> str:
    """Moves a bracket into the maths it belongs to, when only one of a pair ended up inside the dollar signs."""
    bits = s.split("$")
    if len(bits) % 2 == 0: return s
    for i in range(1, len(bits), 2):
        for _ in range(3):
            d = low = 0
            for c in bits[i]: d += (c == "(") - (c == ")"); low = min(low, d)
            if low < 0 and (m := re.search(r"(\(?[\d.+−× ]*\()([\d.+−× ]*)$|\(([\d.+−× ]*)$", bits[i - 1])):
                at = bits[i - 1].rindex("("); bits[i] = re.sub(r" ", "", bits[i - 1][at:]) + bits[i]; bits[i - 1] = bits[i - 1][:at]
            elif low >= 0 and d > 0 and (m := re.match(r"[\d.+−×=<> ]{0,14}\)", bits[i + 1])): bits[i] += re.sub(r" ", "", m[0]); bits[i + 1] = bits[i + 1][m.end():]
            else: break
    return "$".join(bits)

def smooth(s: str) -> str:
    """Joins numbers, powers and brackets that were cut where italics start or stop."""
    s = re.sub(r"(\$[^$]*\d)\$(\.\d+)", r"\1\2$", s) # $F=8$.99
    s = re.sub(r"([A-Za-z0-9)\"])\$([⁰¹²³⁴⁵⁶⁷⁸⁹⁻]+)\^\(", lambda m: f"${m[1]}^(" + m[2].translate(DOWN), s) # e$⁻^(0.2t)$
    s = re.sub(r"([A-Za-z0-9)\"])([⁰¹²³⁴⁵⁶⁷⁸⁹⁻]+)\$\^\(", lambda m: f"${m[1]}^(" + m[2].translate(DOWN), s)
    s = re.sub(r"\^\(([−–-]?\d*\.)\)([⁰¹²³⁴⁵⁶⁷⁸⁹]+)", lambda m: f"^({m[1]}" + m[2].translate(DOWN) + ")", s) # ^(0.)⁵
    s = re.sub(r"(?<![\d.])0(\d{1,4})\.(?=[A-Za-z$)×]|\s*$)", r"0.\1", s)
    s = re.sub(r"\$([)A-Za-z0-9 ]*\)?)\^\(([−–-]?\d+)\$\)", lambda m: m[1] + m[2].translate(UP), s) # (3 m$)^(2$)
    s = re.sub(r"\$\)\^\(([−–-]?\d+)\)", lambda m: ")" + m[1].translate(UP) + "$", s) # (28$)^(2)=2.9$
    s = re.sub(r"(\d)\$(\d)\^\(([−–-]?\d+)\)", lambda m: m[1] + m[2] + m[3].translate(UP) + "$", s) # 1$0^(−3)$
    s = re.sub(r"sqrt\(([^()]*?),\)", r"sqrt(\1),", s); s = re.sub(r"(?<=\d) ?\$\^\((st|nd|rd|th)\)\$", r"\1", s); s = re.sub(r"\b([A-Za-z]) \$\^\(", r"$\1^(", s)
    s = level(s); s = re.sub(r"°\$", "$°", s) if re.search(r"\$[^$]*°\$", s) else s
    s = re.sub(r"\$\s*\$", "", s); i = 0
    while (i := s.find("√$(", i)) >= 0: # a root sign beside a fraction covers it
        e = balanced(s, i + 2); i += 1
        if e > 0: s = s[:i - 1] + f"$sqrt({s[i + 1:e]})" + s[e:]
    return s

def say(l: Line) -> str:
    s = lower(rich(l)); s = re.sub(r"\$[\^_]\([•¯]\)\$", "• ", s); s = re.sub(r"\$[\^_]\(•\)", "• $", s)
    for _ in range(6): s = re.sub(r"([\^_])\(([^()]{1,12})\)\1\(([^()]{1,12})\)", r"\1(\2\3)", s) # letters of one index set one by one
    s = re.sub(r"(?<=[⁰¹²³⁴⁵⁶⁷⁸⁹])(?=[A-Za-z]{1,4}\b)", " ", s); s = re.sub(r"\$([\d.]*)\^\(o\)\$|\^\(o\)", lambda m: (m[1] or "") + "°" if m[0][0] == "$" else "°", s)
    s = smooth(s.replace("\u2010", "−")); s = re.sub(r"\^\((\d)/\)", r"^(\1)/", s)
    s = re.sub(r"([A-Za-z]*)\$([A-Za-z]{1,2})\^\([-−–]?(\d)\)\$", lambda m: m[1] + m[2] + "⁻" + "⁰¹²³⁴⁵⁶⁷⁸⁹"[int(m[3])] if m[1] and re.search(r"\([-−–]", m[0]) else m[0], s) # a unit set partly in italics
    return s.strip()

def read(path: Path) -> dict[tuple, dict]:
    doc = pymupdf.open(path); out: dict[tuple, dict] = {}; q = a = r = None
    for n in range(0 if len(doc) < 21 and "pecimen" in path.name else 2, len(doc)):
        page = doc[n]
        if page.rotation: page.remove_rotation()
        every = tokens(page); words = [t for t in every if re.search(r"alculat|xample|ndicative|EITHER|\bOR\b", t.text)]
        rules = [b for b in bars(page) if not any(abs(b.y0 - t.base) < 4 and b.x0 < t.x1 and b.x1 > t.x0 for t in words)] # an underlined heading isn't a fraction
        try: tabs = page.find_tables(use_layout=False).tables
        except Exception: continue
        for tab in tabs:
            if tab.col_count < 3 or tab.row_count * tab.col_count > 400: continue
            for row in tab.rows:
                cells = [pymupdf.Rect(c) for c in row.cells if c]
                if len(cells) < 2: continue
                parts = []
                for c in cells:
                    mine = within(every, c); ones = [t for t in mine if ALONE.match(t.text)]; ids = {id(t) for t in ones}; t, left = fold_fractions([t for t in mine if id(t) not in ids], [b for b in rules if c.x0 - 1 < b.x0 and b.x1 < c.x1 + 1 and c.y0 + 2 < b.y0 < c.y1 - 2]); t, _ = fold_roots(t, left); parts.append((lines_of(t, n), [(n, t.base, int(ALONE.match(t.text)[1])) for t in ones]))
                texts = [" ".join(l.plain for l in ls) for ls, _ in parts]; joined = " ".join(texts)
                if re.search(r"Acceptable|Question\s*[Nn]umber|^Question|Indicative content.*Mark$", joined[:90]) and not re.match(r"^\*?\s*\d{1,2}\s*\(?[a-h]?", texts[0]): continue
                name = re.sub(r"\s+", " ", texts[0].strip()); name = re.sub(r"^(\*?\s*\d{1,2})\s*\(?([a-h])\)?\s*\(?(i{1,3}|iv|v)\)?$", r"\1(\2)(\3)", name)
                name = re.sub(r"^\(?([a-h])\)?\s?\(?(i{1,3}|iv|v)\)?$", r"(\1)(\2)", name)
                m = QID.match(name) if name and len(name) < 18 else None
                if m and (m[1] or m[2] or m[3]):
                    if m[1]: q, a, r = int(m[1]), None, None
                    if m[2]: a, r = m[2].lower(), None
                    if m[3]: r = m[3].lower()
                if q is None: continue
                e = out.setdefault((q, a, r), {"answer": [], "ones": [], "guidance": [], "marks": None, "pages": set()}); e["pages"].add(n); body = list(range(1 if m or not texts[0].strip() or cells[0].width < 70 else 0, len(cells)))
                if body and re.fullmatch(r"\(?\s*\d{1,2}\s*\)?", texts[body[-1]].strip()): e["marks"] = (e["marks"] or 0) + int(re.sub(r"\D", "", texts[body[-1]])); body = body[:-1]
                wide = [i for i in body if cells[i].width > 75]; first = True
                for i in body:
                    ls, ones = parts[i]; e["ones"] += ones if i <= (wide[0] + 1 if wide else i) else []
                    if i in wide:
                        target = e["answer"] if first else e["guidance"]; first = False
                        for l in ls:
                            for t in l.toks: # a (1) at the end of the words
                                pass
                            s = say(l); mm = re.search(r"\(\s*1\s*\)\s*$", s)
                            if mm and target is e["answer"]: e["ones"].append((n, l.base, 1)); s = s[:mm.start()].rstrip()
                            if s.strip(): target.append((n, l.base, l.x0, s))
                    elif not ones and texts[i].strip() and not first: e["guidance"] += [(n, l.base, l.x0, say(l)) for l in ls]
    return out

def build(e: dict, marks: int) -> tuple[dict | None, str]:
    """Marking points for one part, and what's doubtful about them."""
    L = sorted(e["answer"], key=lambda l: (l[0], l[1])); ones = sorted(e["ones"]); guide = "\n".join(l[3] for l in sorted(e["guidance"], key=lambda l: (l[0], l[1])) if not re.fullmatch(r"\(?\d+\)?", l[3]))
    if not L: return None, "no answer text"
    if marks == 6 and (len(ones) < 3 or any(re.search(r"assesses a student|indicative content|\bIC\s?1\b", l[3], re.I) for l in L)):
        s = indicative(e)
        if s: return s, ""
    pts: list[dict] = []; head: list[str] = []; limits: list[str] = []; bullets = any(BULLET.match(l[3]) for l in L)
    if bullets:
        for i, (n, y, x, s) in enumerate(L):
            later = any(BULLET.match(k[3]) for k in L[i + 1:])
            if BULLET.match(s):
                h = " ".join(head).strip(); pts.append({"at": (n, y), "end": (n, y), "x": x, "text": [(f"{h} " if h and not GENERIC.search(h) else "") + BULLET.sub("", s)], "marks": 0, "alt": bool(pts) and pts[-1].pop("or", False)}); limits += [h] if re.search(r"max|any (?:two|three|one|four|\d)", h, re.I) else []; head = []
            elif not pts: head.append(s)
            elif OR.match(s) and later and BULLET.match(next((k[3] for k in L[i + 1:]), "")): pts[-1]["or"] = True
            elif later and not re.match(r"(?:\*\*)?or\b", s, re.I) and (x < pts[-1]["x"] + 5 and y - pts[-1]["end"][1] > 15 or len(s) < 48 and s.rstrip().endswith(":") or GENERIC.search(s) and len(s) < 90): head.append(s)
            else: pts[-1]["text"].append(s); pts[-1]["end"] = (n, y)
    else:
        for n, y, x, s in L: # no bullets: each (1) takes the lines nearest to it
            k = min(range(len(ones)), key=lambda i: (abs(ones[i][0] - n) * 1000 + abs(ones[i][1] - y))) if ones else 0
            if pts and pts[-1].get("k") == k: pts[-1]["text"].append(s); pts[-1]["end"] = (n, y)
            else: pts.append({"at": (n, y), "end": (n, y), "x": x, "text": [s], "marks": 0, "k": k})
    key = lambda p: p[0] * 1000 + p[1]; why = ""
    if len(ones) == len(pts):
        for p, o in zip(pts, ones): p["marks"] = o[2]
    else:
        for o in ones:
            c = [p for p in pts if key(p["at"]) - 14 <= key(o)]; p = c[-1] if c else pts[0]
            if p["marks"] and (free := [x for x in pts if not x["marks"] and abs(key(x["at"]) - key(o)) < 30]): p = free[0]
            p["marks"] += o[2]
    if (alt := next((i for i, p in enumerate(pts) if p.get("alt")), None)) is not None: # the second method is often printed without its marks
        if not any(p["marks"] for p in pts[alt:]):
            for p in pts[alt:]: p["marks"] = 1
    for i in range(len(pts) - 1, 0, -1): # a bullet with no mark of its own goes with the one before it
        if not pts[i]["marks"] and pts[i - 1]["marks"]: pts[i - 1]["text"] += pts[i]["text"]; pts.pop(i)
    if len(pts) > 1 and not pts[0]["marks"]: pts[1]["text"] = pts[0]["text"] + pts[1]["text"]; pts.pop(0)
    total = sum(p["marks"] for p in pts); alternatives = any(OR.match(l[3]) for l in L)
    if total < marks: why = f"{total} of {marks}"
    elif total > marks and not alternatives and not limits and total > marks * 2: why = f"{total} of {marks}"
    if any(p.get("alt") for p in pts): first = next(i for i, p in enumerate(pts) if p.get("alt")); extra = f"The points from number {first + 1} are an alternative to the ones before them."
    else: extra = f"Any {marks} marks from these points." if total > marks and not why else ""
    notes = "\n".join(x for x in (extra, *limits, guide) if x)
    return {"criteria": [{"id": f"c{i}", "text": tick("\n".join(join(p["text"]))), "marks": max(1, p["marks"]), "kind": "B"} for i, p in enumerate(pts, 1)], **({"notes": notes[:6000]} if notes else {})}, why

JUNK = re.compile(r"^(?:Number of|indicative|marking points?|seen in|answer$|IC (?:points?|mark)|Max\b|linkage|final mark|mark$|marks? awarded|\d(?:[–-]\d)?(?: \d)*$|structure (?:of|and)|and (?:sustained|lines)|sustained|lines of|reasoning|Answer (?:shows|is|has)|coherent|logical|fully|demonstrated|throughout|partially|linkages|unstructured|The following table|Marks are awarded|This question assesses|[\d\s–-]+$)", re.I)
IC = re.compile(r"\bIC\s?(\d)\b[:.]?\s*")

def indicative(e: dict) -> dict | None:
    """Six-mark questions marked on content and structure: the points, and how they turn into marks."""
    L = [l[3] for l in sorted(e["answer"], key=lambda l: (l[0], l[1]))]; at = next((i for i, s in enumerate(L) if re.search(r"indicative content", s, re.I)), None); numbered = any(IC.search(s) for s in L); pts: list[str] = []
    if at is None and not numbered: at = next((i for i, s in enumerate(L) if BULLET.match(s)), None); at = at - 1 if at is not None else None
    if at is None and not numbered: return None
    for s in L[(at + 1 if at is not None else 0):]:
        s = re.sub(r"\s*(?:Max linkage mark|Max final mark|IC mark|Max linkage)\s*", " ", s); s = re.sub(r"(?:\s+\d){2,}$", "", s).strip()
        if not s: continue
        if numbered:
            bits = IC.split(s)
            if len(bits) > 1:
                if bits[0].strip() and pts and not JUNK.match(bits[0].strip()): pts[-1] += " " + bits[0].strip()
                pts += [b.strip() for b in bits[2::2]]; continue
        elif BULLET.match(s) or re.match(r"[1-9]\.\s*[A-Z]", s): pts.append(re.sub(r"^[1-9]\.\s*", "", BULLET.sub("", s))); continue
        if not pts or JUNK.match(s): continue
        pts[-1] += "\nOr" if OR.match(s) else ("\n" if re.match(r"or\b", s, re.I) else " ") + s
    pts = [p for p in pts if len(p) > 6]
    if len(pts) < 3: return None
    guide = "\n".join(l[3] for l in sorted(e["guidance"], key=lambda l: (l[0], l[1])) if not JUNK.match(l[3]) and not re.search(r"linkage|structured|lines of reasoning|table shows|indicative content|marks are awarded|marking points|for example", l[3], re.I) and len(l[3]) > 12)
    return {"criteria": [], "notes": "Indicative content:\n" + "\n".join("• " + p for p in pts) + "\n\nMarks for content: 6 points 4 marks, 5 or 4 points 3 marks, 3 or 2 points 2 marks, 1 point 1 mark.\nMarks for structure: up to 2 for a coherent, logical answer with linked, fully sustained reasoning; 1 if it's partly linked; 0 if there are no links." + ("\n\n" + guide if guide else "")}

def tick(s: str) -> str:
    """A (1) printed between two alternatives only says they earn the same mark."""
    s = re.sub(r"\s*\(\s*1\s*\)\s*(?:OR|Or)\b", "\nOr", s); s = re.sub(r"\s*\(\s*1\s*\)\s*(?=\n|$)", "", s)
    s = re.sub(r"(?<=\d) ?x ?(?=10[⁻⁰¹²³⁴⁵⁶⁷⁸⁹^])", " × ", s); return re.sub(r"\nOr\s*…\s*", "\nOr ", s)

def join(ls: list[str]) -> list[str]:
    """Wrapped lines run on; alternatives start a new line."""
    out: list[str] = []
    for s in ls:
        if OR.match(s): out.append("Or")
        elif out and out[-1] != "Or" and not re.match(r"or\b", s, re.I): out[-1] += " " + s
        elif out and out[-1] == "Or": out[-1] = "Or " + s
        else: out.append(s)
    return out

def spread(doc, page: int, number: int) -> dict | None:
    """Indicative content printed on the page after its marks table."""
    got: list[tuple] = []; on = False
    for n in range(page, min(page + 3, len(doc))):
        if doc[n].rotation: doc[n].remove_rotation()
        for l in lines_of(tokens(doc[n]), n):
            s = say(l)
            if re.search(r"^\W*indicative content", s, re.I): on = True; got = [(n, l.base, l.x0, "Indicative content")]; right = l.x0 + 0.42 * doc[n].rect.width; continue
            if on and (re.search(r"Total for Question", s) or l.x0 < got[0][2] - 25 and re.match(r"^\W*(?:\d{1,2}\s*\(?[a-h]\b|\(?[a-h]\)|\d{1,2}\s*$)", s)): return indicative({"answer": got, "guidance": []})
            if on and l.x0 < right and not re.fullmatch(r"PMT|Question|Number|\d", s): got.append((n, l.base, l.x0, s))
    return indicative({"answer": got, "guidance": []}) if got else None
