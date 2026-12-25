"""Rebuilds Edexcel questions from page layout. Anything uncertain is flagged for a person to check."""
from __future__ import annotations
import re
from collections import Counter
from pathlib import Path
import pymupdf
from .layout import Figure, Line, Table, crop, read_page, rich

ROMAN = ("i", "ii", "iii", "iv", "v", "vi", "vii")
SKIP = re.compile(r"^(SECTION [A-D]|Answer ALL|Answer all|Write your answers|Some questions must|If you change your mind|mark your new answer|and then mark your|Questions? \d+ (to|–|-) ?\d+|TOTAL FOR|BLANK|Question \d+ continued|\(?Total for (Multiple|Section)|Turn over|END|DO NOT|Leave|blank$|For questions? \d|indicate your answer|PLEASE CHECK|\S*\.(?:JPE?G|PNG)\)?$|[a-z]+-\d{4,}\)$|Put a cross|Use the space|Source:|\(Source)", re.I)
TOTAL = re.compile(r"\(Total for Question\s*(\d+)\s*(?:is|=)\s*(\d+)\s*marks?\)", re.I)
REFER = re.compile(r"Questions?\s+(\d{1,2})\s*(?:(?:and|to|,|–|-)\s*(\d{1,2}))?.{0,40}\b(?:refer|relate|use the|are about|is about)", re.I)
MARK = re.compile(r"^\((\d{1,2})\)$")

def new_part(label=""): return {"label": label, "marks": 0, "blocks": [], "parts": [], "figs": [], "answer": None}

class Builder:
    def __init__(self, doc, assets_prefix: str):
        self.doc, self.prefix, self.assets, self.questions, self.q, self.stack = doc, assets_prefix, {}, [], None, []; self.shared, self.span = None, range(0)
    @property
    def cur(self): return self.stack[-1] if self.stack else None
    def text(self, s: str, line: Line | None = None):
        if not s or self.cur is None: return
        b = self.cur["blocks"]
        near = b and b[-1]["type"] == "text" and line is not None and b[-1].get("_y") is not None and b[-1]["_p"] == line.page and line.base - b[-1]["_y"]
        if near and 0 < near < 17.5 and (re.search(r"\S ?= ?[^=]{1,40}$", b[-1]["text"]) and not re.search(r"[.,:;]$", b[-1]["text"]) and re.match(r"[^=]{1,70} ?= ?[^=]{1,40}$", s) or re.search(r"\bwhere \S+ is |^\$[^$]+\$ is ", b[-1]["text"]) and re.match(r"\$[^$]+\$ is ", s) and not re.search(r"\band$", b[-1]["text"])): near = 99 # each quantity in a list of data keeps its own line
        if near and 0 < near < (34 if re.match(r"[a-z]", s) and "=" not in s and len(b[-1]["text"]) > 30 and "$((" in b[-1]["text"][-90:] and not re.search(r"[.?!:;,”]$", b[-1]["text"]) else 17.5) and not re.match(r"•|\d{1,2}\. \S", s): # a line with a fraction in it sits further from the next
            b[-1]["text"] += " " + s; b[-1]["_y"] = line.base
        else: b.append({"type": "text", "text": s, "_y": line.base if line else None, "_p": line.page if line else None})
    def see(self, n: int, it, into: dict | None = None):
        """Remembers where each piece of a question was printed."""
        q = into if into is not None else self.q
        if q is None: return
        r = pymupdf.Rect(it.x0, it.y0, it.x1, it.y1) if isinstance(it, Line) else it.rect; q.setdefault("boxes", []).append((n, r.x0, r.y0, r.x1, r.y1))
        if isinstance(it, Line): q.setdefault("plain", []).append(re.sub(r"[._…]{4,}", "", it.plain))
        elif isinstance(it, Table): q.setdefault("plain", []).append("; ".join(" | ".join(r) for r in it.rows))
    def figure(self, f: Figure):
        name = f"{self.prefix}-{len(self.assets) + 1}.png"; self.assets[name] = crop(self.doc, f)
        words = " ".join(t.text.strip() for t in f.labels)[:200]
        self.cur["blocks"].append({"type": "figure", "asset": name, "alt": "Diagram" + (f" labelled: {words}" if words else ""), "_f": f}); self.cur["figs"].append(name)

def parse(path: Path, prefix: str) -> tuple[list[dict], dict[str, bytes]]:
    doc = pymupdf.open(path); b = Builder(doc, prefix); expected = 1; options: list = []
    def close(total: int):
        q = b.q
        if b.shared and int(q["number"]) in b.span: # information printed once for several questions is repeated for each
            q["root"]["blocks"] = [dict(x) for x in b.shared["blocks"]] + q["root"]["blocks"]; q["boxes"] = b.shared.get("boxes", []) + q.get("boxes", []); q["plain"] = b.shared.get("plain", []) + q.get("plain", [])
        finish(q, total); b.questions.append(q); b.q = None; b.stack = []
    for n in range(1, len(doc)):
        if doc[n].rotation: doc[n].remove_rotation()
        page = read_page(doc[n], n)
        if b.q is not None: b.q["flags"] |= page.flags
        for it in page.items:
            if isinstance(it, Line) and b.q is None:
                r = REFER.search(it.plain)
                if r: b.shared = new_part(); b.span = range(int(r[1]), int(r[2] or r[1]) + 1); b.stack = [b.shared]
                if r and (more := re.search(r"\brefer to (?!the (?:information|following|diagram|graph|table|text|passage))(.{15,})", it.plain)): t = rich(it); k = t.find("refer to ") + 9; b.text(t[k].upper() + t[k + 1:], it) # the information itself starts on this line
                if r: continue
            if not isinstance(it, Line):
                if b.q is None and b.shared is not None and b.stack and b.stack[0] is b.shared:
                    b.see(n, it, b.shared)
                    if isinstance(it, Table): b.shared["blocks"].append({"type": "table", "rows": it.rows, "headerRow": True})
                    elif it.rect.height > 14: b.figure(it)
                if b.q is None: continue
                if isinstance(it, Table) or it.rect.height > 14: b.see(n, it)
                b.q.setdefault("source", []).extend(words(doc[n].get_textbox(it.rect) if isinstance(it, Table) else ""))
                if isinstance(it, Table):
                    if not table_options(b.cur, it.rows): b.cur["blocks"].append({"type": "table", "rows": it.rows, "headerRow": True})
                elif it.rect.height > 14: b.figure(it)
                continue
            s = it.plain
            m = TOTAL.search(s)
            if b.q is not None and not m and not SKIP.match(s): b.q.setdefault("source", []).extend(words(re.sub(r"[._…]{4,}", " ", s)))
            if m:
                if b.q is not None: close(int(m[2])); expected = int(m[1]) + 1
                continue
            first = next((t for t in it.toks if t.text.strip()), None)
            k = re.match(r"^\*?\s*(\d{1,2})\s*\.?(?=\s|$|\()", s)
            if b.q is None or (k and int(k[1]) == expected + 0 and b.q["number"] != k[1] and first.bold and it.x0 < 62):
                if not (k and int(k[1]) == expected and it.x0 < 62 and first.bold):
                    if b.stack and b.stack[0] is b.shared and not SKIP.match(s): b.see(n, it, b.shared); b.text(rich(it), it)
                    continue
                if b.q is not None: b.q["flags"].add("no total"); close(sum(p["marks"] for p in walk(b.q["root"])))
                b.q = {"number": k[1], "source": words(s), "root": new_part(), "flags": set(page.flags), "page": n}; b.stack = [b.q["root"]]; expected = int(k[1]); b.see(n, it)
                skip = len("".join(t.text for t in it.toks)) - len("".join(t.text for t in it.toks).lstrip().lstrip("*").lstrip()[len(k[1]):].lstrip(" ."))
                s = s[k.end():].strip(); place(b, it, s, skip); continue
            if SKIP.match(s): continue
            b.see(n, it)
            if re.fullmatch(r"\d{1,2}", s):
                if 60 < it.base < 780: b.q["flags"].add("stray number")
                continue
            if MARK.match(s) and it.x0 > 400:
                if b.cur["marks"]: b.q["flags"].add("two marks for one part")
                b.cur["marks"] = int(MARK.match(s)[1]); b.cur["_m"] = len(b.cur["blocks"]); continue
            place(b, it, s, 0)
    if b.q is not None: b.q["flags"].add("no total"); close(sum(p["marks"] for p in walk(b.q["root"])))
    return b.questions, b.assets

def starts_background(t: str) -> bool:
    """A full sentence, or an opening such as "Given that". Prompts beside answer lines are neither."""
    t = t.replace("*", "").strip()
    return len(t) > 45 and t[0].upper() == t[0] and t[-1] in ".:?!”\"’" or bool(re.match(r"(Given|When|In an? |In the |It is|Using )", t))

def carry(last: dict, new: dict):
    """Information printed after one part's marks introduces the next part. Answer lines, grids and option tables can follow the marks too, so the move starts at the first full sentence, or at a captioned figure just before it."""
    if last is None or last["parts"] or not last["marks"] or "_m" not in last: return
    opts = last.get("options"); bs = last["blocks"]
    if opts and not all(v for _, v in opts): return # the options are still in the blocks
    k = next((i for i in range(last["_m"], len(bs)) if bs[i]["type"] == "text" and starts_background(bs[i]["text"])), len(bs))
    if k < len(bs) and k - 2 >= last["_m"] and re.match(r"\**Figure \d+\**$", bs[k - 1].get("text", "").strip()) and bs[k - 2]["type"] == "figure": k -= 2
    moved = bs[k:]; del bs[k:]; names = [b["asset"] for b in moved if b["type"] == "figure"]
    for b in moved: b.pop("_y", None)
    last["figs"] = [f for f in last["figs"] if f not in names]; new["blocks"] = moved + new["blocks"]; new["figs"] = names + new["figs"]

def place(b: Builder, it: Line, s: str, skip: int):
    """Handles part labels, options and answer lines, then adds what's left as text."""
    raw = "".join(t.text for t in it.toks)
    while True:
        m = re.match(r"^\*?\s*\(([a-h]|i{1,3}|iv|vi{0,2})\)\s*", s)
        if not m or it.x0 > 112: break
        lab = m[1]; at = raw.find(f"({lab})", max(0, skip - 1))
        depth = 2 if lab in ROMAN and len(b.stack) > 1 and not (lab == "i" and b.stack[1]["label"] == "(h)") else 1
        if depth == 1 and lab in ROMAN and lab not in "abcdefgh": depth = 2
        last = b.cur; del b.stack[depth:]
        if len(b.stack) < depth: b.q["flags"].add("missing part label"); b.stack.append(new_part("")); b.stack[0]["parts"].append(b.stack[-1])
        p = new_part(f"({lab})"); carry(last, p); b.stack[-1]["parts"].append(p); b.stack.append(p)
        skip = at + len(lab) + 2 if at >= 0 else skip; s = s[m.end():]
    a = re.match(r"^(.{1,60}?)\s*=\s*[._…]{4,}\s*(.*)$", raw.strip()) or re.match(r"^(.{1,60}?)\s*=\s*$", raw.strip()) if it.x0 > 150 else None
    if not a and it.x0 > 150 and not re.match(r"^\(", s) and b.cur is not None: # the dotted line is sometimes drawn, not typed
        u = re.match(r"^([A-Za-z][^=]{1,58}?)\s*=\s*([A-Za-zΩ°%][\w Ω°%/⁻−\-–.()]{0,13})?$", s)
        if u and not re.search(r"\d", u[1]) and room_to_write(it): b.cur["answer"] = {"label": u[1].strip(), "unit": rich(it).split("=")[-1].strip().replace("$", "") if u[2] else ""}; return
    if a:
        if b.cur is not None: b.cur["answer"] = {"label": a[1].strip(), "unit": (a[2].strip() if a.lastindex and a.lastindex > 1 else "")}
        return
    t = re.sub(r"[._…]{5,}", "", rich(it, skip)).strip()
    opts = split_options(it, skip)
    if opts and not b.stack[-1]["parts"]:
        for k, v in opts: b.cur.setdefault("options", []).append([k, v])
        if "_m" in b.cur: b.cur["_m"] = len(b.cur["blocks"])
        return
    o = b.cur.get("options") if b.cur else None
    if o and t and it.x0 > 70 and len(o) < 5 and not re.match(r"^\(", t): o[-1][1] = (o[-1][1] + " " + t).strip(); return # wrapped option
    t = re.sub(r"([.?])(?: ?\.)+$", r"\1", t) # what is left of a dotted line
    t = re.sub(r"^\\\* ?(?=[A-Z])", "", re.sub(r"\$(\d+)\^\((st|nd|rd|th)\)\$", r"\1\2", re.sub(r"([Tt]ick) \(3\)", r"\1 (✓)", t))) # a star only marks a question where the quality of writing counts
    if t and t not in ".": b.text(t, it)
    if t and b.cur and (bs := b.cur["blocks"]) and bs[-1]["type"] == "text": bs[-1]["text"] = re.sub(r"\b(sub|[Bb]readth|[Dd]epth|[Nn]on|[Mm]ulti)- (?=[a-z])", r"\1-", bs[-1]["text"]) # a word split between two lines

def room_to_write(it: Line) -> bool:
    """True when nothing, or a wide gap, follows the equals sign. "T = al" in the middle of a page is a formula, not an answer line."""
    ink = [t for t in it.toks if t.text.strip()]; k = next((i for i, t in enumerate(ink) if "=" in t.text), None)
    if k is None: return False
    if not ink[k].text.rstrip().endswith("="): return bool(re.search(r"=\s{6,}\S", ink[k].text))
    return k + 1 == len(ink) or ink[k + 1].x0 - ink[k].x1 > 36

def split_options(it: Line, skip: int) -> list[tuple[str, str]] | None:
    """Finds bold A to D labels on a line, one per line or side by side."""
    marks = [i for i, t in enumerate(it.toks) if t.bold and re.fullmatch(r"\s*[A-D]\s*", t.text)]
    if not marks or any(t.text.strip() and re.search(r"[A-Za-z0-9]", t.text) for t in it.toks[:marks[0]]): return None
    out = []
    for a, i in enumerate(marks):
        seg = it.toks[i + 1:marks[a + 1] if a + 1 < len(marks) else None]
        out.append((it.toks[i].text.strip(), rich(Line(seg, it.page, it.y0, it.y1, it.base, it.x0, it.x1)) if any(t.text.strip() for t in seg) else ""))
    return out

def table_options(part: dict, rows: list[list[str]]) -> bool:
    lab = lambda r: next((c.strip() for c in r[:2] if re.fullmatch(r"[\s☐□\ufffd]*[A-D]", c.strip())), None)
    found = [(re.sub(r"[^A-D]", "", lab(r)), r) for r in rows if lab(r)]
    if [k for k, _ in found] != list("ABCD"): return False
    head = rows[0] if not lab(rows[0]) else None
    for k, r in found:
        cells = [(head[i] if head else "", c) for i, c in enumerate(r) if c.strip() and not re.fullmatch(r"[\s☐□\ufffd]*[A-D]", c.strip())]
        part.setdefault("options", []).append([k, "; ".join(f"{h}: {c}" if h.strip() else c for h, c in cells)])
    return True

def walk(p): return [x for c in p["parts"] for x in walk(c)] if p["parts"] else [p]

def words(s: str) -> list[str]: return re.findall(r"[A-Za-z]{3,}", s)

def share_marks(p: dict):
    """Sub-parts printed with one mark between them become one part, so no mark is invented."""
    out, held = [], None
    for c in p["parts"]:
        share_marks(c)
        if held and not c["parts"]:
            c["blocks"] = held["blocks"] + [{"type": "text", "text": f"**{c['label']}**"}] + c["blocks"]; c["label"] = f"{held['label'].split(' to ')[0]} to {c['label']}"; c["figs"] = held["figs"] + c["figs"]; c["shared"] = held.get("shared", held["label"]); held = None
        elif held: out.append(held); held = None
        if not c["parts"] and not c["marks"] and not c.get("options"): held = c
        else: out.append(c)
    if held:
        if out and not out[-1]["parts"] and out[-1]["marks"]: held["orphan"] = True
        out.append(held)
    p["parts"] = out

def tall_brackets(s: str) -> bool:
    """A function next to a fraction with no bracket means a tall bracket was lost."""
    return bool(re.search(r"(?:\b|\d)(?:f|g|h|ln|sin|cos|tan|log)\s*\$?\s*\(\([^$]*?\)/\(", s)) or bool(re.search(r"\)\)\$?\s*\$?\^\(", s))

NO_POWER = re.compile(r"[×x] ?\$?10\$?(?=\s*(?:$|[A-Za-zΩµμ(,;]|\.(?:\s|$)))")

def finish(q: dict, total: int):
    share_marks(q["root"]); q["total"] = total; leaves = walk(q["root"])
    have = Counter(w for p in walk_all(q["root"]) for b in p["blocks"] for w in words(b.get("text", "") + " " + b.get("alt", "") + " " + " ".join(c for r in b.get("rows", []) for c in r)))
    have += Counter(w for p in walk_all(q["root"]) for _, v in p.get("options", []) for w in words(v)); have += Counter(w for p in walk_all(q["root"]) if p["answer"] for w in words(p["answer"]["label"] + " " + p["answer"]["unit"]))
    want = Counter(q.pop("source", [])); missing = want - have; q["missing"] = dict(missing.most_common(12)) # an independent check that no wording was lost
    if sum(missing.values()) > max(2, 0.03 * sum(want.values())): q["flags"].add("wording missing")
    if len(leaves) == 1 and not leaves[0]["marks"]: leaves[0]["marks"] = total
    if sum(p["marks"] for p in leaves) != total: q["flags"].add("marks don't add up")
    for p in walk_all(q["root"]):
        if p["parts"] and p["marks"]: q["flags"].add("marks on a heading")
        if p.get("options"):
            if any(NO_POWER.search(v) for _, v in p["options"]): q["flags"].add("power missing")
            tidy_options(p); keys = [k for k, _ in p["options"]]
            if keys != list("ABCD"): q["flags"].add("options incomplete")
            elif not all(v for _, v in p["options"]):
                figs = [b for b in p["blocks"] if b["type"] == "figure"]
                if not any(v for _, v in p["options"]) and len(figs) >= 4: # four separate graphs become the four options
                    four = figs[-4:]; four.sort(key=lambda b: (b["_f"].page, round(b["_f"].rect.y0 / 60), b["_f"].rect.x0))
                    p["optionFigs"] = [b["asset"] for b in four]; p["blocks"] = [b for b in p["blocks"] if not any(b is f for f in four)]; p["options"] = [[k, f"Diagram {k}"] for k in "ABCD"]
                elif figs: q["flags"].add("option diagrams unclear")
                else: q["flags"].add("blank option")
        for b in p["blocks"]:
            if re.fullmatch(r"\**(either|or)\**", b.get("text", "").strip(), re.I): q["flags"].add("choice of question")
            t = b.get("text", "") + " ".join(c for r in b.get("rows", []) for c in r)
            if re.search(r"[∫∑\ufffd]", t) or tall_brackets(t) or t.replace("[", "(").count("(") != t.replace("]", ")").count(")") and "$" in t: q["flags"].add("complex equation")
            if re.search(r"[\ue000-\uf8ffíìîïðñòóôõøùúûýþÿ¸»ÔÕÖØÞßãåæ]", re.sub(r"[A-Za-z]{2,}[íìîïñòóôõøùúûýåæ][a-z]+|[A-Z][øåæñóí][a-z]+", "", t)): q["flags"].add("unknown symbol")
            if NO_POWER.search(t): q["flags"].add("power missing")
            if b["type"] == "figure" and b["_f"].rect.height > 640: q["flags"].add("whole-page figure")
    if not any(b for p in walk_all(q["root"]) for b in p["blocks"]): q["flags"].add("no wording")
    for p in leaves:
        if not p["marks"]: q["flags"].add("part without marks")

def tidy_options(p: dict):
    """Merges repeated letters, and fills blank letters from a four-row answer grid printed beside them."""
    seen: dict[str, str] = {}
    for k, v in p["options"]: seen[k] = seen.get(k) or v
    p["options"] = [[k, seen[k]] for k in sorted(seen)]
    if list(seen) and sorted(seen) == list("ABCD") and not any(seen.values()):
        t = next((b for b in p["blocks"] if b["type"] == "table" and len(b["rows"]) in (4, 5)), None)
        if t:
            head = t["rows"][0] if len(t["rows"]) == 5 else None; rows = t["rows"][-4:]
            if all(any(c.strip() for c in r) for r in rows):
                p["options"] = [[k, "; ".join(f"{head[i]}: {c}" if head and head[i].strip() else c for i, c in enumerate(r) if c.strip())] for k, r in zip("ABCD", rows)]; p["blocks"].remove(t)

def walk_all(p):
    yield p
    for c in p["parts"]: yield from walk_all(c)

# ---------- mark schemes ----------
QID = re.compile(r"^\*?\s*(?:Q(?:uestion)?\s*)?(\d{1,2})?\s*\.?\s*(?:\(?([a-h])\)?)?\s*(?:\(\s*(i{1,3}|iv|vi{0,2})\s*\))?\s*(?:$|(?=\s|\())", re.I)

def parse_scheme(path: Path) -> dict[tuple, dict]:
    """Mark scheme entries by (question, part, subpart)."""
    doc = pymupdf.open(path); out: dict[tuple, dict] = {}; q = a = r = None
    from .layout import bars, fold_fractions, fold_roots, lines_of, tokens, within
    for n in range(2, len(doc)):
        page = doc[n]
        if page.rotation: page.remove_rotation() # some schemes are stored sideways
        rules = bars(page); every = tokens(page)
        try: tabs = page.find_tables(use_layout=False).tables
        except Exception: continue
        for tab in tabs:
            if tab.col_count < 3 or tab.row_count * tab.col_count > 400: continue
            for row in tab.rows:
                cells = [pymupdf.Rect(c) for c in row.cells if c]
                if len(cells) < 2: continue
                lines = []
                for c in cells:
                    t, left = fold_fractions(within(every, c), [b for b in rules if c.x0 - 1 < b.x0 and b.x1 < c.x1 + 1 and c.y0 + 2 < b.y0 < c.y1 - 2]); t, _ = fold_roots(t, left); lines.append([l for l in lines_of(t, n)])
                texts = [" ".join(l.plain for l in ls) for ls in lines]; joined = " ".join(texts)
                if re.search(r"Acceptable|Question\s*Number|^Question|Scheme.*Marks|Indicative content.*Mark$", joined[:90], re.I) and not re.match(r"^\*?\s*\d{1,2}\s*\(?[a-h]?", texts[0]): continue
                m = QID.match(texts[0].strip()) if texts[0].strip() and len(texts[0]) < 16 else None
                if m and (m[1] or m[2] or m[3]):
                    if m[1]: q, a, r = int(m[1]), None, None
                    if m[2]: a, r = m[2].lower(), None
                    if m[3]: r = m[3].lower()
                if q is None: continue
                e = out.setdefault((q, a, r), {"lines": [], "marks": None, "guidance": []}); e.setdefault("boxes", []).append((n, min(c.x0 for c in cells), min(c.y0 for c in cells), max(c.x1 for c in cells), max(c.y1 for c in cells)))
                big = max(range(1 if len(cells) > 2 else 0, len(cells)), key=lambda i: cells[i].width)
                for i, ls in enumerate(lines):
                    if i == 0 and m: continue
                    if i == len(lines) - 1 and re.fullmatch(r"\(?\d{1,2}\)?", texts[i].strip()): e["marks"] = (e["marks"] or 0) + int(texts[i].strip("() ")); continue
                    (e["lines"] if i <= big or cells[i].width > cells[big].width * 0.8 and not e["lines"] else e["guidance"]).extend(rich(l) for l in ls)
    return out

def scheme_for(entries: dict, q: int, a: str | None, r: str | None, marks: int, options) -> dict | None:
    e = entries.get((q, a, r)) or (entries.get((q, a, None)) if r and (q, a, None) in entries and sum(1 for k in entries if k[0] == q and k[1] == a) == 1 else None) or (entries.get((q, None, None)) if a and not any(k[0] == q and k[1] for k in entries) else None)
    if not e: return None
    text = [l for l in e["lines"] if l.strip()]; full = "\n".join(text)
    if options:
        m = re.search(r"(?:only correct answer is|correct answer is|answer is)\s*([A-D])\b", full, re.I) or re.match(r"^\s*([A-D])\b(?!\s*is not)", full)
        if not m: return None
        why = [l for l in text if not re.search(r"correct answer is", l, re.I)]
        return {"choices": [m[1].upper()], "criteria": [{"id": "c1", "text": f"The answer is {m[1].upper()}", "marks": 1, "kind": "B"}], **({"solution": [{"type": "text", "text": " ".join(why)}]} if why else {})}
    if not full.strip(): return None
    notes = "\n".join(l for l in e["guidance"] if l.strip() and not re.fullmatch(r"\(?\d+\)?", l.strip()))
    points, buf = [], []
    for l in text: # each "(1)" ends one marking point
        for piece in re.split(r"(\(\s*1\s*\))", l):
            if re.fullmatch(r"\(\s*1\s*\)", piece):
                if buf: points.append(" ".join(buf).strip(" •·")); buf = []
            elif piece.strip(): buf.append(piece.strip())
    points = [p for p in points if len(p) > 2]
    if len(points) >= marks and len(points) <= marks * 3:
        if buf and len(" ".join(buf)) > 3: notes = (" ".join(buf) + "\n" + notes).strip()
        return {"criteria": [{"id": f"c{i}", "text": p, "marks": 1, "kind": "B"} for i, p in enumerate(points, 1)], **({"notes": notes} if notes else {})}
    return {"criteria": [], "notes": (full + ("\n" + notes if notes else ""))[:6000]} # marked as a whole, out of the full amount
