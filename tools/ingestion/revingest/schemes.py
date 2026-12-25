"""Types out the official mark schemes. Tables in the PDFs often come out scrambled, so Gemini types them from the pages, several questions at a time to stay inside the free limit.
A typed scheme is only used when its marks add up and every number in it can be found on the mark scheme's own pages."""
from __future__ import annotations
import argparse, json, re, sys, threading
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import pymupdf
from .build import COURSES, ROOT, WORK
from .latex import soft, tidy
from .transcribe import I, S, Gemini, Stop, with_labels

SCHEMA = {"type": "object", "properties": {"schemes": {"type": "array", "items": {"type": "object", "properties": {"question": S, "label": S, "points": {"type": "array", "items": {"type": "object", "properties": {"code": S, "text": S, "marks": I}, "required": ["text", "marks"]}}, "correct_letter": S, "notes": S}, "required": ["question", "label", "points", "notes"]}}}, "required": ["schemes"]}
SYSTEM = r"""You are typing out an official A-level mark scheme from pictures of its pages, exactly. You are not answering or judging anything.
Rules:
- Give one entry for every question and part you are asked for, in the same order, with "question" and "label" copied exactly from the request.
- "points": every creditworthy point in the order printed, with its marks. Put the mark code (such as M1, A1, B1, dM1, A1*) in "code" when one is printed. "text" says what earns that mark: the printed working or statement for it, kept exactly. Join lines that belong to the same mark. The points' marks add up to at least the part's marks.
- Never include assessment objective numbers (1.1b, 2.1, AO1), part totals such as (4), page furniture or the question's own wording.
- "notes": extra guidance, accepted alternatives, "allow" and "do not accept" comments, example calculations and level descriptions that go with that part. Leave out general marking principles. For very long commentary keep only what decides whether marks are given.
- If a question has alternative methods, use the first for "points" and put the others in "notes".
- For multiple choice give "correct_letter" and one point.
- Put all maths in LaTeX between $ signs: \frac, \sqrt, ^, _, \int, \vec, Greek letters, \text{} for units. Look carefully at every root sign, power, minus sign and fraction. Do not use align or tables.
- If a part's mark scheme isn't on these pages, give it no points and write "not on these pages" in "notes"."""

def text_of(pg) -> list[tuple]:
    """Words with their places, read from the page itself or, for scans, from its picture."""
    ws = [(w[0], w[1], w[4]) for w in pg.get_text("words")]
    if len(ws) < 25:
        from .ocrtext import words
        ws = [(w[0], w[1], w[4]) for w in words(pg)]
    return ws

def tables(ms, pages: list[list[tuple]]) -> int:
    """The first page with a marking table; the pages before it are general guidance with numbered lists of their own."""
    for n, ws in enumerate(pages):
        W = ms[n].rect.width; left = [y for x, y, t in ws if x < W * 0.25 and re.match(r"(Question|Number|Qu?\.?$)", t)]; right = [y for x, y, t in ws if x > W * 0.6 and re.match(r"Marks?$|AOs?$", t)]
        if any(abs(a - b) < 26 for a in left for b in right): return n
    return 1

def starts(ms, numbers: list[int]) -> tuple[dict[int, int], list[list[tuple]]]:
    """The page where each question's marking begins. Question numbers only go up, so the longest rising run of numbers in the first column is the real one."""
    pages = [text_of(p) for p in ms]; seen = []; first = tables(ms, pages)
    for n, ws in enumerate(pages):
        W, H = ms[n].rect.width, ms[n].rect.height
        for x, y, t in sorted(ws, key=lambda w: w[1]):
            m = re.match(r"^\(?0?(\d{1,2})(?:$|[.)(*a-z])", t)
            if x < W * 0.2 and 45 < y < H - 45 and m and int(m[1]) in numbers and n >= first: seen.append((n, y, int(m[1]), bool(re.match(r"^\(?0?\d{1,2}[.(]?\(?[a-z*]", t))))
    best: list[tuple[int, int]] = [] # score, index before
    for i, (n, y, v, lab) in enumerate(seen):
        s, b = 0, -1
        for j in range(i):
            if seen[j][2] <= v and best[j][0] > s and (seen[j][2] == v or v - seen[j][2] <= 3): s, b = best[j][0], j
        gain = (3 if lab else 1) if b < 0 or seen[b][2] != v else 0.05
        best.append((s + gain, b))
    out: dict[int, int] = {}; i = max(range(len(best)), key=lambda k: best[k][0], default=-1)
    while i >= 0: out[seen[i][2]] = min(out.get(seen[i][2], 999), seen[i][0]); i = best[i][1]
    return out, pages

def groups(at: dict[int, int], numbers: list[int], begin: int, last: int, most: int = 6, pages: int = 8) -> list[tuple[list[int], int, int]]:
    """Neighbouring questions whose pages fit in one request."""
    known = sorted(at); first = {v: max((at[k] for k in known if k <= v), default=begin) for v in numbers}; ends = {v: next((at[k] for k in known if k > v), last) for v in numbers}; out = []; cur: list[int] = []
    for v in numbers:
        if cur and (len(cur) >= most or ends[v] - first[cur[0]] + 1 > pages and (first[v], ends[v]) != (first[cur[0]], ends[cur[0]])): out.append((cur, first[cur[0]], max(ends[c] for c in cur))); cur = []
        cur.append(v)
    if cur: out.append((cur, first[cur[0]], max(ends[c] for c in cur)))
    return [(q, a, min(b, a + 11)) for q, a, b in out]

def version(x: dict) -> dict | None: return x.get("rebuilt") or x["q"] if x["state"] in ("auto", "approved") else x.get("rebuilt") or x.get("printed") if x["state"] == "review" else None

def wording(p: dict) -> str: return " ".join(b.get("text", "") for b in p["blocks"] if b["type"] == "text")[:140]

NUMBER = re.compile(r"\d+(?:\.\d+)?")
def plain(s: str) -> str: return re.sub(r"\\[A-Za-z]+", " ", re.sub(r"\\[,;:! ]|\{,\}", "", tidy(s)))
def numbers(s: str) -> set[str]: return {m for m in NUMBER.findall(re.sub(r"(?<=\d)[ \u2009](?=\d{3}\b)", "", plain(s))) if len(m) > 1}
def words(s: str) -> set[str]: return {w.lower() for w in re.findall(r"[A-Za-z]{5,}", plain(s))}

def check(e: dict, p: dict, page: str) -> str | None:
    """Why a typed scheme can't be used, or None when it's sound."""
    if p["response"]["type"] == "single":
        L = (e.get("correct_letter") or "").strip(" ().").upper(); old = p["scheme"].get("choices") or []
        return "no letter" if L not in {o["id"] for o in p["response"]["options"]} else f"letter differs: {old[0]} was read, {L} typed" if old and old != [L] else None
    pts = [x for x in e["points"] if x["text"].strip() and x["marks"] > 0]; m = p["marks"]; got = sum(x["marks"] for x in pts)
    if "not on these pages" in (e.get("notes") or "").lower() and not pts: return "not on the pages"
    if not pts: return None if len(e.get("notes") or "") > 40 else "nothing typed"
    if got < m: return f"only {got} of {m} marks"
    if len(pts) > max(8, m * 4): return "too many points"
    text = " ".join(x["text"] for x in pts) + " " + (e.get("notes") or ""); have = numbers(page) | {a + b for a, b in re.findall(r"(\d+) ?(\.\d+)", page)}; squeezed = re.sub(r"\s", "", page); n = numbers(text); lost = {x for x in n if x not in have and x not in squeezed}
    if len(lost) > max(1, 0.12 * len(n)): return f"numbers not on the page: {sorted(lost)[:6]}"
    w = words(text); pw = page.lower(); away = {x for x in w if x not in pw}
    if len(away) > max(2, 0.12 * len(w)): return f"words not on the page: {sorted(away)[:6]}"
    return None

def scheme(e: dict, p: dict) -> dict:
    m = p["marks"]
    if p["response"]["type"] == "single": L = e["correct_letter"].strip(" ().").upper(); return {"choices": [L], "criteria": [{"id": "c1", "text": f"The answer is {L}", "marks": m, "kind": "B"}]}
    pts = [x for x in e["points"] if x["text"].strip() and x["marks"] > 0]; notes = "\n".join(x for x in (soft(l) for l in tidy(e.get("notes") or "").split("\n")) if x.strip())[:6000]
    kind = lambda c: next((k for k in "MAB" if k in (c or "").upper()), "B")
    return {"criteria": [{"id": f"c{j}", "text": "\n".join(soft(l) for l in tidy(x["text"]).split("\n") if l.strip()), "marks": min(x["marks"], m), "kind": kind(x.get("code"))} for j, x in enumerate(pts, 1)], **({"notes": notes} if notes else {})}

def label(s: str) -> str: return re.sub(r"\s+", "", s or "").lower().replace("wholequestion", "").replace("whole", "")

def name(k: str, r: dict, number: int) -> str:
    """What the mark scheme itself calls a question. The 2018 specimen Paper 3 starts again at 1 for Mechanics."""
    return f"Section B (Mechanics) question {number - 5}" if r["id"].endswith("03-specimen") and k == "edexcel-maths" and number > 5 else f"question {number}"

def request(k: str, r: dict, vs: list[dict]) -> str:
    out = []
    for v in vs:
        for lab, p in with_labels(v): out.append(f'question "{v["number"]}"' + (f" (printed as {name(k, r, int(v['number']))})" if name(k, r, int(v["number"])) != f"question {v['number']}" else "") + f', label "{lab}", {p["marks"]} mark{"s" * (p["marks"] > 1)}' + (", multiple choice" if p["response"]["type"] == "single" else "") + (f": {wording(p)}" if wording(p) else ""))
    return f"These pages are from the mark scheme of an {COURSES[k]['board']} A-level {COURSES[k]['subject']} paper. They may also show parts of other questions: ignore those. Type out the mark scheme for exactly these:\n" + "\n".join(out)

def saved(k: str, r: dict) -> list[dict]:
    d = WORK / k / "schemes"; return [json.loads(f.read_text("utf-8")) for f in sorted(d.glob(f"{r['id']}.*.json"))] if d.exists() else []

def typed(k: str, r: dict) -> dict[tuple[str, str], dict]:
    """Every scheme typed so far for a paper; later attempts and hand corrections win."""
    return {(str(e["question"]).strip(), label(e["label"])): {**e, "page": s["page"], "hand": s.get("hand", False)} for s in sorted(saved(k, r), key=lambda s: (s.get("hand", False), s.get("try", 1))) for e in s["reply"]["schemes"]}

READY: dict[str, dict] = {}
IC_MARKS = "Marks for content: 6 points 4 marks, 5 or 4 points 3 marks, 3 or 2 points 2 marks, 1 point 1 mark.\nMarks for structure: up to 2 for a coherent, logical answer with linked, fully sustained reasoning; 1 if it's partly linked; 0 if there are no links."

def ready(k: str) -> dict[str, dict]:
    """Schemes typed by hand, and those read by the table reader, by question and part. What's typed by hand wins."""
    d = WORK / k / "schemes"; out = {}
    for f in ("read.txt", "hand.txt"):
        if (d / f).exists(): out |= json.loads((d / f).read_text("utf-8"))
    return out

def dress(k: str, r: dict, v: dict, had: dict | None = None, why: list | None = None) -> dict:
    """Puts typed schemes into a question. A part whose typed scheme didn't pass keeps what it had."""
    had = typed(k, r) if had is None else had
    fixed = ready(k) if k not in READY else READY[k]; READY[k] = fixed
    for lab, p in with_labels(v):
        if (own := fixed.get(f"{v['id']} {lab}")) and (own.get("criteria") or own.get("notes") or own.get("choices")): p["scheme"] = json.loads(json.dumps(own)); continue
        e = had.get((str(v["number"]), label(lab))) or (had.get((str(v["number"]), "")) if len(with_labels(v)) == 1 else None)
        if not e: why is not None and why.append((v["id"], lab, "not typed")); continue
        w = None if e["hand"] else check(e, p, e["page"])
        if w: why is not None and why.append((v["id"], lab, w)); continue
        new = scheme(e, p)
        if not new["criteria"] and p["scheme"].get("criteria"): continue
        p["scheme"] = new
    return v

MISSING = re.compile(r"couldn't be found automatically|No mark scheme was matched")

def official(k: str, r: dict, qs: list[dict]) -> int:
    """Shows the official mark scheme's own pages for parts whose typed points couldn't be found on them, and for parts with no scheme at all. Returns how many parts that was."""
    f = WORK / k / "unsure-schemes.txt"; unsure = set(f.read_text("utf-8").split("\n")) if f.exists() else set(); todo = []
    for q in qs:
        for lab, p in with_labels(q):
            s = p.get("scheme") or {}; text = " ".join([c["text"] for c in s.get("criteria") or []] + [s.get("notes") or ""])
            if f"{q['id']} {lab}" in READY.get(k, {}): continue
            if p["response"]["type"] != "single" and (f"{q['id']} {lab}" in unsure or not s.get("printed") and (not text.strip() or MISSING.search(text))): todo.append((q, p))
    if not todo or not r["ms"]: return 0
    ms = pymupdf.open(ROOT / r["ms"]); [p.remove_rotation() for p in ms if p.rotation]; nums = sorted(int(q["number"]) for q in qs); at, pages = starts(ms, nums); known = sorted(at); made: dict[int, list] = {}
    for q, p in todo:
        n = int(q["number"])
        if n not in made:
            a = max((at[v] for v in known if v <= n), default=tables(ms, pages)); b = next((at[v] for v in known if v > n), len(ms) - 1); made[n] = []
            for i in range(a, min(b, a + 2, len(ms) - 1) + 1):
                name_ = f"{q['id']}-ms{i}.png"; pg = ms[i]; (WORK / k / "img" / name_).write_bytes(pg.get_pixmap(matrix=pymupdf.Matrix(1.5, 1.5), colorspace=pymupdf.csGRAY, alpha=False, clip=pymupdf.Rect(20, 30, pg.rect.width - 12, pg.rect.height - 20)).tobytes("png")); made[n].append({"type": "figure", "asset": name_, "alt": "The official mark scheme for this question"})
        p["scheme"] = {"criteria": [], "notes": "", "printed": made[n]}
    return len(todo)

def run(keys: list[str], limit: int, again: bool = False, papers: list[str] | None = None) -> None:
    g = Gemini(limit); jobs = []; done = Counter(); lock = threading.Lock()
    for k in keys:
        for f in sorted((WORK / k).glob("*.json")):
            r = json.loads(f.read_text("utf-8"))
            if not r["ms"] or papers and not any(p in r["id"] for p in papers): continue
            vs = {int(v["number"]): v for v in map(version, r["questions"]) if v}; had = typed(k, r); need = set()
            for n, v in vs.items():
                why: list = []; dress(k, r, json.loads(json.dumps(v)), had, why)
                if any(w == "not typed" or again and not w.startswith("letter") for _, _, w in why): need.add(n)
            if need: jobs.append((k, r, vs, need, had))
    def work(k, r, vs, qs, a, b, pics, page, attempt):
        try: reply = g.ask(pics, request(k, r, [vs[q] for q in qs]), SYSTEM, SCHEMA, 48000)
        except Stop: done["waiting"] += 1; return
        except ValueError as e: done[str(e)] += 1; return
        d = WORK / k / "schemes"; d.mkdir(exist_ok=True); (d / f"{r['id']}.{qs[0]}-{qs[-1]}.{attempt}.json").write_text(json.dumps({"try": attempt, "pages": [a, b], "page": page, "reply": reply}, ensure_ascii=False), "utf-8")
        with lock: done["typed"] += 1; print(r["id"], qs[0], "-", qs[-1], flush=True)
    with ThreadPoolExecutor(6) as ex:
        for k, r, vs, need, had in jobs:
            if g.left <= 0 or g.stopped: done["papers waiting"] += 1; continue
            ms = pymupdf.open(ROOT / r["ms"]); [p.remove_rotation() for p in ms if p.rotation]; nums = sorted(vs); at, pages = starts(ms, nums); at = {**at, **AT.get(r["id"], {})}
            for qs, a, b in groups(at, nums, tables(ms, pages), len(ms) - 1):
                if not need & set(qs): continue
                attempt = 1 + max((s.get("try", 1) for s in saved(k, r) if set(range(s["pages"][0], s["pages"][1] + 1)) & set(range(a, b + 1))), default=0)
                pics = [ms[n].get_pixmap(matrix=pymupdf.Matrix(1.7, 1.7), colorspace=pymupdf.csGRAY, alpha=False).tobytes("png") for n in range(a, b + 1)]
                ex.submit(work, k, r, vs, qs, a, b, pics, " ".join(w[2] for n in range(a, b + 1) for w in pages[n]), attempt)
    print(dict(done), "| requests used:", limit - g.left, "|", g.stopped or "ok"); report(keys, papers)

AT: dict[str, dict[int, int]] = {} # pages found by eye where the numbers couldn't be read

def report(keys: list[str], papers: list[str] | None = None, show: int = 0) -> None:
    for k in keys:
        why: list = []; n = 0
        for f in sorted((WORK / k).glob("*.json")):
            r = json.loads(f.read_text("utf-8"))
            if papers and not any(p in r["id"] for p in papers): continue
            had = typed(k, r)
            for x in r["questions"]:
                v = version(x)
                if v: n += len(with_labels(v)); dress(k, r, v, had, why)
        print(k, "parts", n, "used", n - len(why), Counter(re.sub(r":.*|\d+ of \d+", "", w) for *_, w in why).most_common())
        for i, lab, w in [x for x in why if x[2] != "not typed"][:show]: print("  ", i, lab, w)

if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8"); a = argparse.ArgumentParser(); a.add_argument("courses", nargs="+"); a.add_argument("--limit", type=int, default=0); a.add_argument("--again", action="store_true", help="also retry parts that failed the checks"); a.add_argument("--papers", nargs="*"); a.add_argument("--show", type=int, default=0); o = a.parse_args()
    if o.limit: run(o.courses, o.limit, o.again, o.papers)
    if not o.limit or o.show: report(o.courses, o.papers, o.show or 40)
