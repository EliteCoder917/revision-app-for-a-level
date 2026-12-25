"""Rebuilds AQA questions. Numbers sit in boxes at the left margin, such as 0 2 . 1, and marks are printed as [2 marks]."""
from __future__ import annotations
import re
from pathlib import Path
import pymupdf
from .edexcel import Builder, carry, finish, new_part, place, table_options, walk, words
from .edexcel import scheme_for as _scheme_for
from .layout import margin_numbers, Line, Table, bars, fold_fractions, fold_roots, lines_of, read_page, rich, tokens, within

SKIP = re.compile(r"^(IB/[A-Z]|Question \d+ continues|Do not write|END OF|Section [A-D]|Answer (all|both|only)|There are no questions|DO NOT WRITE|Turn over|Each of|For each (question|answer)|Only one answer|CORRECT METHOD|If you want|You may do your|Copyright|\*\d+\*|Extra space|.{0,4}WRONG METHODS|as shown\.?$|You must )", re.I)
MARK = re.compile(r"\[(\d{1,2}) marks?\]")

def parse(path: Path, prefix: str):
    doc = pymupdf.open(path); b = Builder(doc, prefix); ended = False
    def close():
        q = b.q; finish(q, sum(p["marks"] for p in walk(q["root"]))); b.questions.append(q); b.q = None
    for n in range(1, len(doc)):
        if doc[n].rotation: doc[n].remove_rotation()
        M = 108.0; page = read_page(doc[n], n, margin=M if margin_numbers(doc[n], 108.0) or b.q is not None else 0); nums = margin_numbers(doc[n], M)
        items = sorted([*page.items, *[(y - 6, a, c) for y, a, c in nums]], key=lambda i: i[0] if isinstance(i, tuple) else i.base - 9 if isinstance(i, Line) else i.rect.y0)
        if b.q is not None: b.q["flags"] |= page.flags
        small_print = False
        for it in items:
            if isinstance(it, Line) and re.match(r"END OF QUESTIONS", it.plain, re.I): ended = True
            if isinstance(it, Line) and re.match(r"There are no questions|Copyright (information|©)|For confidentiality purposes|Permission to reproduce", it.plain, re.I): small_print = True
            if ended or small_print and not isinstance(it, tuple): continue
            if isinstance(it, tuple):
                small_print = False; num = str(int(it[1])); sub = it[2]
                if b.q is None or b.q["number"] != num:
                    if int(num) == 0 or int(num) > 60 or (b.questions or b.q) and int(num) != int((b.q or b.questions[-1])["number"]) + 1: continue
                    old, last = b.q, b.cur; root = new_part()
                    tail = []
                    if old is not None: # background printed above a question's number belongs to that question
                        carry(last, root); moved = said(root)
                        if root["blocks"]: cut = old.get("_mb", len(old.get("boxes", []))); tail = old["boxes"][cut:]; old["boxes"] = old["boxes"][:cut]
                        for w in moved:
                            if w in old["source"]: old["source"].remove(w)
                        close()
                    b.q = {"number": num, "source": said(root), "root": root, "flags": set(page.flags), "page": n, "boxes": tail + [(n, 46.0, it[0] + 4, 108.0, it[0] + 20)]}; b.stack = [b.q["root"]]
                if sub:
                    have = [p["label"].split(".")[1] for p in b.stack[0]["parts"]]
                    if sub in have: continue
                    if int(sub) != len(have) + 1: b.q["flags"].add("part number skipped")
                    last = b.cur; del b.stack[1:]; p = new_part(f"{it[1]}.{sub}"); carry(last, p); b.stack[0]["parts"].append(p); b.stack.append(p)
                continue
            if not isinstance(it, Line):
                r = it.rect
                if b.q is None or not isinstance(it, Table) and re.search(r"answer per question|CORRECT METHOD|completely fill", " ".join(t.text for t in it.labels)): continue
                if isinstance(it, Table) or r.height > 16 and r.width > 26 and not (r.x0 > 440 and r.height < 24): b.see(n, it)
                if isinstance(it, Table):
                    b.q["source"].extend(words(doc[n].get_textbox(r)))
                    if not table_options(b.cur, it.rows): b.cur["blocks"].append({"type": "table", "rows": it.rows, "headerRow": True})
                elif r.height > 16 and r.width > 26 and not (r.x0 > 440 and r.height < 24): b.figure(it)
                continue
            s = it.plain
            if b.q is None or SKIP.match(s) or (it.base < 75 or it.x0 > 470) and re.fullmatch(r"\d+", s): continue
            if re.fullmatch(r"\d{1,2}", s) and max(t.size for t in it.toks) < 10: b.q["flags"].add("stray number"); continue
            b.see(n, it); m = MARK.search(s)
            if m:
                b.q["_mb"] = len(b.q["boxes"])
                b.cur["marks"] = b.cur["marks"] or int(m[1]); b.cur.setdefault("_m", len(b.cur["blocks"])); keep = [t for t in it.toks if not re.search(r"\[?\s*\d* ?marks?\]?", t.text)]
                if not "".join(t.text for t in keep).strip() or it.x0 > 380: continue
                it = Line(keep, it.page, it.y0, it.y1, it.base, it.x0, it.x1); s = it.plain
            b.q["source"].extend(words(re.sub(r"[._…]{4,}", " ", s))); place(b, it, s, 0)
    if b.q is not None: close()
    return b.questions, b.assets

QID = re.compile(r"^\s*0?(\d{1,2})\s*(?:[.\-]\s*(\d{1,2}))?\s*$")
def said(part: dict) -> list[str]: return words(" ".join(b.get("text", "") + " " + " ".join(c for r in b.get("rows", []) for c in r) for b in part["blocks"]))

def by_columns(page, n: int, edges: list[float], top: float, cur, out, rules):
    """Reads a scheme whose rows have no ruled lines, using the header's column edges."""
    cols = []
    for i, x in enumerate(edges[:-1]):
        r = pymupdf.Rect(x, top, edges[i + 1], page.rect.height - 38); t, left = fold_fractions(tokens(page, r), [b for b in rules if x - 1 < b.x0 and b.x1 < edges[i + 1] + 1 and b.y0 > top and b.width < (edges[i + 1] - x) * 0.7]); t, _ = fold_roots(t, left); cols.append(lines_of(t, n))
    marks = [(l.base, QID.match(l.plain)) for l in cols[0] if QID.match(l.plain)]
    starts = [(y - 9, (int(m[1]), m[2], None)) for y, m in marks]
    for c, ls in enumerate(cols[1:], 1):
        for l in ls:
            if re.fullmatch(r"Answers?|Additional comments?/? ?Guidelines?|Marks?|AO|Question|Marking guidance|Total|Comments?|Typical solution", l.plain, re.I): continue
            key = next((k for y, k in reversed(starts) if l.base >= y), cur)
            if key is None: continue
            if c == 1 and re.match(r"^\s*[A-D]\s*(\(AO|$)", l.plain): out.setdefault(key, {"lines": [], "marks": None, "guidance": []})["lines"].insert(0, l.plain); continue
            e = out.setdefault(key, {"lines": [], "marks": None, "guidance": []})
            if c == 1: e["lines"].append(rich(l))
            elif c == len(cols) - 1 or re.fullmatch(r"\d{1,2}|.*AO\d.*", l.plain) and c >= len(cols) - 2: e["marks"] = e["marks"] or (int(l.plain) if l.plain.isdigit() else None)
            else: e["guidance"].append(rich(l))
    for (y, k), nxt in zip(starts, [s for s, _ in starts[1:]] + [max((l.base for ls in cols for l in ls), default=page.rect.height - 60) + 8]): out.setdefault(k, {"lines": [], "marks": None, "guidance": []}).setdefault("boxes", []).append((n, edges[0], y, edges[-1], nxt))
    return starts[-1][1] if starts else cur

def parse_scheme(path: Path) -> dict[tuple, dict]:
    doc = pymupdf.open(path); out: dict[tuple, dict] = {}; cur = None; extra: dict[tuple, dict] = {}
    for n in range(1, len(doc)):
        page = doc[n]
        if page.rotation: page.remove_rotation()
        rules = bars(page); every = tokens(page)
        if re.search(r"^\s*Question\s*\n\s*(Key|Answer|Marking Guidance)\s*$", page.get_text(), re.M): # one question and its letter per row
            for l in lines_of(every, n):
                m = re.match(r"^(\d) ?(\d) ([A-D])(?= |$)(?! ?(?:&|/|,|and\b|or\b))", l.plain) # "B & C" has no single answer
                if m: extra[(int(m[1] + m[2]), None, None)] = {"lines": [m[3]], "marks": 1, "guidance": []}
        try: tabs = page.find_tables(use_layout=False).tables
        except Exception: continue
        for tab in tabs:
            if tab.col_count < 3 or tab.row_count * tab.col_count > 400: continue
            head = " ".join((c or "") for c in tab.extract()[0])
            if tab.row_count == 1 and re.search(r"Question", head) and re.search(r"Answer|Marking", head) and all(tab.rows[0].cells):
                hc = [pymupdf.Rect(c) for c in tab.rows[0].cells]; cur = by_columns(page, n, [c.x0 for c in hc] + [hc[-1].x1], hc[0].y1, cur, out, rules); break # one pass covers the whole page
            for row in tab.rows:
                cells = [pymupdf.Rect(c) for c in row.cells if c]
                if len(cells) < 2: continue
                lines = []
                for c in cells:
                    t, left = fold_fractions(within(every, c), [x for x in rules if c.x0 - 1 < x.x0 and x.x1 < c.x1 + 1 and c.y0 + 2 < x.y0 < c.y1 - 2]); t, _ = fold_roots(t, left); lines.append(lines_of(t, n))
                texts = [" ".join(l.plain for l in ls) for ls in lines]; m = QID.match(texts[0])
                if m: cur = (int(m[1]), m[2], None); out.setdefault(cur, {"lines": [], "marks": None, "guidance": []})
                elif texts[0].strip().lower().startswith("question") or cur is None: continue
                e = out[cur]; e.setdefault("boxes", []).append((n, cells[0].x0, min(c.y0 for c in cells), cells[-1].x1, max(c.y1 for c in cells)))
                if len(texts) > 1 and re.match(r"^\s*[A-D]\s*(\(|$)", texts[1]): e["lines"] = [texts[1]] + e["lines"]; e["guidance"] += texts[2:]; continue # multiple choice key
                body = [i for i in range(1 if m or len(texts[0]) < 9 else 0, len(cells))]; last = [i for i in body if cells[i].width < 75 and re.fullmatch(r"\s*\d{1,2}\s*|.*AO\d.*|\s*", texts[i])]
                for i in last:
                    if re.fullmatch(r"\s*\d{1,2}\s*", texts[i]) and e["marks"] is None: e["marks"] = int(texts[i])
                body = [i for i in body if i not in last]
                for k, i in enumerate(body): (e["lines"] if k == 0 else e["guidance"]).extend(rich(l) for l in lines[i])
    whole = "\n|\n".join(re.sub(r"^MARK SCHEME.*\n\s*\n?\s*\d{1,2}\s*\n|\bPMT\b", "", doc[n].get_text().lstrip()) for n in range(1, len(doc))) # a grid can run over a page break
    for a, b in key_grid(whole): out[(a, None, None)] = {"lines": [b], "marks": 1, "guidance": []}
    plain: dict[tuple, dict] = {}; plain_scheme(doc, plain)
    for k, e in [*extra.items(), *plain.items()]: # fills gaps only; ruled tables are more reliable
        if e["lines"] and not out.get(k, {}).get("lines"): out[k] = e
    return out

def key_grid(text: str) -> list[tuple[int, str]]:
    """Answer keys printed as a row of question numbers above a row of letters, the letters sometimes labelled "A" for answer.
    A bar marks a page break: it ends a run of numbers (a page total may come just before) but may fall between numbers and letters."""
    seq = [w for w in re.split(r"\s+", re.sub(r"worth\s+1\s+mark|\d+\s+marks?\b", " ", text)) if w]; found = []; i = 0
    while i < len(seq):
        nums = []; keys = []
        while i < len(seq) and re.fullmatch(r"\d{1,2}", seq[i]):
            v = int(seq[i]); nums = nums + [v] if nums and v == nums[-1] + 1 else [v]; i += 1
        while nums and i < len(seq) and re.fullmatch(r"\||Ans(wers?)?", seq[i]): i += 1
        while nums and i < len(seq) and re.fullmatch(r"[A-D]", seq[i]): keys.append(seq[i]); i += 1
        if len(keys) == len(nums) + 1 and keys[0] == "A": keys = keys[1:]
        if len(nums) >= 4 and len(nums) == len(keys): found += zip(nums, keys)
        if not nums: i += 1
    return found

def plain_scheme(doc, out: dict):
    """Schemes for essay subjects are plain text under headings such as 0 3 or 0 3 . 1."""
    cur, last = None, 0
    for n in range(2, len(doc)):
        for l in lines_of(tokens(doc[n]), n):
            s = l.plain; m = re.match(r"^(\d) (\d)(?: \. (\d))?(?=\s|$)", s) or re.fullmatch(r"(\d)(\d)(?:\.(\d))?", s)
            if m and l.x0 < 110 and last <= int(m[1] + m[2]) <= last + 1 or (m and l.x0 < 110 and cur is None and int(m[1] + m[2]) == 1): last = int(m[1] + m[2]); cur = (last, m[3], None); out[cur] = {"lines": [], "marks": None, "guidance": []}; continue
            if cur is None or re.match(r"MARK SCHEME|^\d{1,2}$|Copyright|Section [A-D]$", s): continue
            if MARK.search(s) and not out[cur]["lines"]: out[cur]["guidance"].clear(); out[cur]["started"] = True; continue
            (out[cur]["lines"] if out[cur].get("started") else out[cur]["guidance"]).append(rich(l))
    for e in out.values():
        if e.pop("started", None): e["guidance"] = []

def scheme_for(entries: dict, q: int, a: str | None, r: str | None, marks: int, options) -> dict | None:
    e = entries.get((q, a, None)) or (entries.get((q, None, None)) if a is None or a == "1" else None)
    if not e: return None
    if options:
        t = " ".join(e["lines"]).strip(); m = re.match(r"^\s*([A-D])\b", t)
        return {"choices": [m[1]], "criteria": [{"id": "c1", "text": f"The answer is {m[1]}", "marks": 1, "kind": "B"}]} if m else None
    text = [l for l in e["lines"] if l.strip()]; full = "\n".join(text)
    if not full or re.fullmatch(r"[A-D]", full.strip()) or marks == 1 and re.match(r"^\s*[A-D]\s*(\(AO|\n|$)", full): return None # a letter answer needs options to choose from
    notes = "\n".join(l for l in e["guidance"] if l.strip()); ticks = [re.sub(r"[✓✔]+\s*\d?", "", l).strip() for l in text if re.search(r"[✓✔]", l)]
    if len(ticks) >= marks and len(ticks) <= marks * 3 and all(len(t) > 3 for t in ticks): return {"criteria": [{"id": f"c{i}", "text": t, "marks": 1, "kind": "B"} for i, t in enumerate(ticks, 1)], **({"notes": notes[:5000]} if notes else {})}
    if marks == 1 and len(full) < 400: return {"criteria": [{"id": "c1", "text": re.sub(r"\s*[✓✔]+", "", full), "marks": 1, "kind": "B"}], **({"notes": notes[:5000]} if notes else {})}
    return {"criteria": [], "notes": (full + ("\n" + notes if notes else ""))[:6000]}
