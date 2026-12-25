"""Pairs papers with schemes, builds packs and keeps the review queue."""
from __future__ import annotations
import hashlib, json, re, sys, time, traceback
from collections import Counter
import pymupdf
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path
from . import fixes
from .edexcel import NO_POWER
from .packlib import load_topics, pack_topics, question_leaves, write_pack

ROOT = Path(__file__).resolve().parents[3]
LIBRARY, WORK, OUT = ROOT / "A Level Past Papers", ROOT / "tools/ingestion/work", ROOT / "local-packs"
# folder, course id, spec, subject name, topic file, {paper folder: (code, title, minutes, calculator)}
COURSES = {
    "edexcel-physics": dict(folder="Physics/Edexcel", board="Edexcel", spec="9PH0", subject="Physics", topics="edexcel-9ph0", parser="edexcel", papers={"Paper 1": ("01", 105), "Paper 2": ("02", 105), "Paper 3": ("03", 150)}),
    "edexcel-maths": dict(folder="Maths/Edexcel", board="Edexcel", spec="9MA0", subject="Maths", topics="edexcel-9ma0", parser="edexcel", papers={"Paper 1": ("01", 120), "Paper 2": ("02", 120), "Paper 3": ("03", 120)}),
    "edexcel-chemistry": dict(folder="Chemistry/Edexcel", board="Edexcel", spec="9CH0", subject="Chemistry", topics="chemistry", parser="edexcel", papers={"Paper 1": ("01", 105), "Paper 2": ("02", 105), "Paper 3": ("03", 150)}),
    "edexcel-biology-a": dict(folder="Biology/Edexcel A", board="Edexcel", spec="9BN0", subject="Biology A", topics="biology", parser="edexcel", papers={"Paper 1": ("01", 120), "Paper 2": ("02", 120), "Paper 3": ("03", 120)}),
    "edexcel-biology-b": dict(folder="Biology/Edexcel B", board="Edexcel", spec="9BI0", subject="Biology B", topics="biology", parser="edexcel", papers={"Paper 1": ("01", 105), "Paper 2": ("02", 105), "Paper 3": ("03", 150)}),
    "ocr-computer-science": dict(folder="Computer Science/OCR", board="OCR", spec="H446", subject="Computer Science", topics="ocr-h446", parser="ocr", papers={"Paper 1": ("01", 150), "Paper 2": ("02", 150)}),
    "aqa-physics": dict(folder="Physics/AQA", board="AQA", spec="7408", subject="Physics", topics="edexcel-9ph0", parser="aqa", papers={"Paper 1": ("1", 120), "Paper 2": ("2", 120), "Paper 3A": ("3A", 70)}),
    "aqa-biology": dict(folder="Biology/AQA", board="AQA", spec="7402", subject="Biology", topics="biology", parser="aqa", papers={"Paper 1": ("1", 120), "Paper 2": ("2", 120), "Paper 3": ("3", 120)}),
    "aqa-chemistry": dict(folder="Chemistry/AQA", board="AQA", spec="7405", subject="Chemistry", topics="chemistry", parser="aqa", papers={"Paper 1": ("1", 120), "Paper 2": ("2", 120), "Paper 3": ("3", 120)}),
    "aqa-maths": dict(folder="Maths/AQA", board="AQA", spec="7357", subject="Maths", topics="edexcel-9ma0", parser="aqa", papers={"Paper 1": ("1", 120), "Paper 2": ("2", 120), "Paper 3": ("3", 120)}),
    "aqa-psychology": dict(folder="Psychology/AQA", board="AQA", spec="7182", subject="Psychology", topics="psychology", parser="aqa", papers={"Paper 1": ("1", 120), "Paper 2": ("2", 120), "Paper 3": ("3", 120)}),
}
WARN_ONLY = {"no topic"}

# Marks for each whole paper, so a paper is only called complete when everything was found
FULL = {'edexcel-physics': (90, 90, 120), 'edexcel-maths': (100, 100, 100), 'edexcel-chemistry': (90, 90, 120), 'edexcel-biology-a': (100, 100, 100), 'edexcel-biology-b': (90, 90, 120), 'aqa-physics': (85, 85, 45), 'aqa-chemistry': (105, 105, 90), 'aqa-biology': (91, 91, 78), 'aqa-psychology': (96, 96, None), 'ocr-computer-science': (140, 140)}

def full_marks(key: str, code: str) -> int | None:
    m = FULL.get(key, ())[int("".join(c for c in code[:2] if c.isdigit()) or 1) - 1:][:1]; return m[0] // 2 if m and m[0] and code.endswith(("mech", "stats")) else m[0] if m else None

def from_scan(q: dict) -> dict:
    """A scanned question has one answer. A one-mark question with rows A to D is multiple choice."""
    root = {"label": "", "marks": q["total"], "blocks": [], "parts": [], "figs": [], "answer": None}; found = {m[1] for s in q["plain"] for m in [re.match(r"^\W*(?:[OoÜ0Q©®Cc]\s+)?([A-D])\b", s)] if m}
    if q["total"] == 1 and len(found) >= 3: root["options"] = [[k, "Option " + k] for k in "ABCD"]
    return {**q, "root": root, "flags": {"read from a scan"}}

def reconcile(qs: list[dict], entries: dict, full: int | None, row) -> None:
    """Puts right a paper whose marks don't reach its printed total, but only when the official scheme accounts for the whole difference."""
    from .edexcel import walk
    for q in qs: # an essay with a choice of titles is worth one title's marks
        ls = walk(q["root"])
        if "choice of question" in q["flags"] and len(ls) > 1 and len({p["marks"] for p in ls}) == 1: q["total"] = ls[0]["marks"]
    short_by = (full or 0) - sum(q["total"] for q in qs)
    if not full or not short_by: return
    fixes = []
    def go(q, p, keys):
        for c in p["parts"]: go(q, c, keys + [short(c["label"])])
        if not p["parts"]:
            e = row(entries, int(q["number"]), *(keys + [None, None])[:2])
            if e and e.get("marks") and e["marks"] != p["marks"]: fixes.append((q, p, e["marks"]))
    for q in qs: go(q, q["root"], [])
    if fixes and sum(m - p["marks"] for _, p, m in fixes) == short_by:
        for q, p, m in fixes: q["total"] += m - p["marks"]; p["marks"] = m; q["flags"].discard("part without marks")

def series_of(name: str) -> tuple[str, int, str | None] | None:
    m = re.match(r"(June|January|October|November|Nov|Jan|Oct)\s+(20\d\d)\s*(?:(?:QP|MS)\s*)?(?:\((v\d|R|IAL|Mech|Stats)\))?", name)
    if not m: return None
    return {"Nov": "November", "Jan": "January", "Oct": "October"}.get(m[1], m[1]), int(m[2]), m[3] if m[3] and m[3] != "IAL" else None

def pairs(course: dict):
    for paper, (code, minutes) in course["papers"].items():
        base = LIBRARY / course["folder"] / paper
        schemes = {re.sub(r"\bMS\b", "", p.stem).strip(): p for p in (base / "Mark Schemes").glob("*.pdf")} if (base / "Mark Schemes").exists() else {}
        for qp in sorted((base / "Question Papers").glob("*.pdf")) if (base / "Question Papers").exists() else []:
            yield paper, code, minutes, qp, schemes.get(re.sub(r"\bQP\b", "", qp.stem).strip())

def short(label: str) -> str: return label.split(" to ")[0].strip("()").split(".")[-1]
def slug(s: str) -> str: return re.sub(r"[^a-z0-9]+", "-", s.lower()).strip("-")
def text_of(q: dict) -> str:
    def walk(p): return " ".join([b.get("text", "") + " " + " ".join(c for r in b.get("rows", []) for c in r) for b in p["blocks"]] + [v for _, v in p.get("options", [])] + [walk(c) for c in p["parts"]])
    return walk(q["root"])

def classify(text: str, topics: list[dict]) -> list[str]:
    t = " " + re.sub(r"[^a-z0-9.\-/^ ]+", " ", text.lower().replace("‑", "-")) + " "; score = Counter()
    for x in topics:
        for k in x.get("keywords", []):
            n = len(re.findall(r"(?<![a-z])" + re.escape(k) + (r"(?![a-z])" if len(k) < 5 else ""), t))
            if n: score[x["id"]] += min(n, 3) * (1 + k.count(" ") * 1.6 + len(k) / 14)
    best = score.most_common(2)
    return [i for i, s in best if s >= 1.2 and s >= best[0][1] * 0.6]

DRAW = re.compile(r"\b(draw|sketch|plot|complete the (diagram|graph|circuit|free|figure)|add (to|arrows|labels)|label the)\b", re.I)
CALC = re.compile(r"\b(calculate|determine|show that|find|deduce whether|estimate|solve|prove|hence)\b", re.I)

def response(p: dict, subject: str, fig: str | None) -> dict:
    words = " ".join(b.get("text", "") for b in p["blocks"]); m = p["marks"]
    if p.get("optionFigs"): return {"type": "single", "options": [{"id": k, "blocks": [{"type": "figure", "asset": a, "alt": f"Diagram {k}"}]} for (k, _), a in zip(p["options"], p["optionFigs"])]}
    if p.get("options"): return {"type": "single", "options": [{"id": k, "blocks": [{"type": "text", "text": v}]} for k, v in p["options"]]}
    if DRAW.search(words) and not (subject == "Maths" and not re.search(r"\bsketch\b", words, re.I)): return {"type": "drawing", **({"background": fig} if fig and re.search(r"axes|grid|diagram|graph|figure|circuit|below", words, re.I) else {})}
    if p.get("answer") and p["answer"]["label"]: return {"type": "numeric", "lines": max(3, m + 1), **({"unit": p["answer"]["unit"]} if p["answer"]["unit"] and len(p["answer"]["unit"]) < 14 else {})}
    if subject == "Maths" or CALC.search(words): return {"type": "working", "lines": min(12, m * 2 + 1)}
    return {"type": "extended", "lines": 2 if m == 1 else min(14, m * 2 + 1)}

def to_app(q: dict, qid: str, course: dict, topics, entries, sfor, source: str, pos: float) -> dict:
    tidy = lambda bs: [{k: v for k, v in b.items() if not k.startswith("_")} for b in bs]
    def conv(p, path, keys, fig):
        fig = p["figs"][-1] if p["figs"] else fig; pid = f"{qid}-{'-'.join(path) or 'a'}"; o = {"id": pid, "label": p["label"], "marks": p["marks"], "blocks": tidy(p["blocks"])}
        if p["parts"]: o["marks"] = 0; o["parts"] = [conv(c, path + [short(c["label"]) or f"x{i}"], keys + [short(c["label"]) or None], fig) for i, c in enumerate(p["parts"])]; return o
        o["response"] = response(p, course["subject"], fig); s = sfor(entries, int(q["number"]), keys[0] if keys else None, keys[1] if len(keys) > 1 else None, p["marks"], p.get("options")) if entries else None
        bg = o["response"].get("background")
        if bg: o["blocks"] = [b for b in o["blocks"] if b.get("asset") != bg] # the drawing pad already shows it
        if s is None: q["flags"].add("no mark scheme"); s = {"criteria": [], "notes": "No mark scheme was matched."}
        if s.get("choices") and p["marks"] != 1: q["flags"].add("unexpected marks")
        written = " ".join([c["text"] for c in s["criteria"]] + [s.get("notes", "")])
        if NO_POWER.search(written): q["flags"].add("scheme power missing")
        if re.search(r"[\ufffd\ue000-\uf8ff]", written): q["flags"].add("scheme symbol unknown")
        o["scheme"] = s; return o
    root = q["root"]
    if root["parts"]: stim, parts = tidy(root["blocks"]), [conv(c, [short(c["label"]) or f"x{i}"], [short(c["label"]) or None], root["figs"][-1] if root["figs"] else None) for i, c in enumerate(root["parts"])]
    else: stim, parts = [], [conv(root, [], [], None)]
    tp = classify(text_of(q), topics) if topics else []
    if not tp: q["flags"].add("no topic")
    return {"id": qid, "version": 1, "number": q["number"], "topics": tp, "difficulty": min(5, max(1, round(1 + 3 * pos + (q["total"] >= 6)))), "stimulus": stim, "parts": parts, "provenance": "pastPaper", "source": source, "reviewed": False}

TYPED = {"edexcel-maths", "edexcel-physics", "ocr-computer-science"} # courses where every question is typed out from its page, not only the ones the reader was unsure about

def build_paper(args) -> dict:
    key, paper, code, minutes, qp, ms = args; course = COURSES[key]; t0 = time.time()
    from . import aqa, edexcel, ocr, printed
    mod = {"edexcel": edexcel, "aqa": aqa, "ocr": ocr}[course["parser"]]
    ser = series_of(qp.stem); label = f"{ser[0]} {ser[1]}" + (f" ({ser[2]})" if ser and ser[2] else "") if ser else re.sub(r"\s*QP.*", "", qp.stem)
    if ser and ser[2] in ("Mech", "Stats"): code, minutes = f"{code}-{ser[2].lower()}", minutes // 2 # one half of a paper, printed separately
    pid = slug(f"{course['board']}-{course['spec']}-{code}-{label}"); rec = {"id": pid, "course": key, "paper": paper, "code": code, "label": label, "minutes": minutes, "qp": str(qp.relative_to(ROOT)), "ms": str(ms.relative_to(ROOT)) if ms else None, "sha": hashlib.sha256(qp.read_bytes()).hexdigest(), "questions": [], "status": "failed", "error": None}
    try:
        topics = load_topics(course["topics"]) if course["topics"] else []
        qs, assets = mod.parse(qp, pid); doc = pymupdf.open(qp); msdoc = pymupdf.open(ms) if ms else None
        for d_ in (doc, msdoc):
            for pg in d_ or []:
                if pg.rotation: pg.remove_rotation()
        scan = not qs and course["parser"] == "edexcel"
        if scan: qs = [from_scan(q) for q in printed.scanned(doc)]
        entries = mod.parse_scheme(ms) if ms else {}
        if hasattr(mod, "fill_marks"): mod.fill_marks(qs, entries)
        full = full_marks(key, code)
        if not scan and full and course["parser"] == "edexcel" and sum(q["total"] for q in qs) != full: # part of the text is garbled, so read the page images as well
            seen = printed.scanned(doc)
            if sum(q["total"] for q in seen) == full or sum(q["total"] for q in seen) > sum(q["total"] for q in qs):
                good = {q["number"]: q for q in qs}
                qs = [good[q["number"]] if q["number"] in good and good[q["number"]]["total"] == q["total"] else from_scan(q) for q in seen]
        if not scan: reconcile(qs, entries, full, getattr(mod, "row", lambda e, q, a, r: e.get((q, a, r)) or (e.get((q, a, None)) if not r else None)))
        for i, q in enumerate(qs):
            app = to_app(q, f"{pid}-q{q['number']}", course, topics, entries, mod.scheme_for, f"{course['board']} {course['subject']}, {paper}, {label}, question {q['number']}", i / max(1, len(qs) - 1))
            if sum(p["marks"] for p in question_leaves(app)) != q["total"] or not q["total"]: q["flags"].add("marks don't add up")
            if not app["topics"] and topics and q.get("plain"):
                app["topics"] = classify(" ".join(q["plain"]), topics)
                if app["topics"]: q["flags"].discard("no topic")
            rec["questions"].append({"q": app, "flags": sorted(q["flags"]), "page": q.get("page", 1), "total": q["total"], "missing": q.get("missing", {}), "plain": q.get("plain") or [], "state": "auto" if not (q["flags"] - WARN_ONLY) else "review"})
            if rec["questions"][-1]["state"] == "review" or key in TYPED: rec["questions"][-1]["printed"] = printed.make(app, q, doc, assets, entries, msdoc, q["flags"], whole=key in TYPED and not (WORK / key / "ai" / f"{app['id']}.json").exists())
        fixed = fixes.load(WORK / key / "fixes.txt")
        for r in rec["questions"]:
            if (lines := next((v for i, v in fixed.items() if r["q"]["id"].endswith("-" + i)), None)): fixes.apply(r, lines, doc, assets)
        nums = [int(q["number"]) for q in qs]; rec["gaps"] = [n for n in range(1, max(nums, default=0) + 1) if n not in nums]; rec["total"] = sum(q["total"] for q in qs); rec["status"] = "ok" if qs else "empty"
        d = WORK / key; (d / "img").mkdir(parents=True, exist_ok=True); used = {b["asset"] for r in rec["questions"] for v in (r["q"], r.get("printed")) if v for b in blocks(v)} | {p["response"].get("background") for r in rec["questions"] for v in (r["q"], r.get("printed")) if v for p in question_leaves(v)}
        for n, b in assets.items():
            if n in used: (d / "img" / n).write_bytes(b)
        old = d / f"{pid}.json"
        if old.exists(): keep_reviews(json.loads(old.read_text("utf-8")), rec)
        old.write_text(json.dumps(rec, ensure_ascii=False, indent=1), "utf-8")
    except Exception as e: rec["error"] = f"{type(e).__name__}: {e}"; rec["trace"] = traceback.format_exc()[-600:]
    rec["seconds"] = round(time.time() - t0, 2); return rec

def keep_reviews(old: dict, new: dict):
    """Work a person has already checked is never overwritten by a re-run."""
    done = {r["q"]["id"]: r for r in old["questions"] if r["state"] in ("approved", "rejected")}
    new["questions"] = [done.get(r["q"]["id"], r) for r in new["questions"]]

def blocks(q: dict):
    def walk(p):
        yield from (b for b in p["blocks"] if b.get("asset"))
        yield from (b for o in (p.get("response") or {}).get("options") or [] for b in o["blocks"] if b.get("asset"))
        for c in p.get("parts") or []: yield from walk(c)
    yield from (b for b in q["stimulus"] if b.get("asset"))
    for p in q["parts"]: yield from walk(p)
    yield from (b for p in question_leaves(q) for b in (p.get("scheme") or {}).get("printed") or [])

def run(keys: list[str], workers: int = 8, only: list[str] = ()) -> list[dict]:
    jobs = [(k, *p) for k in keys for p in pairs(COURSES[k]) if not only or any(slug(f"{p[1]}-{p[3].stem}").startswith(o) for o in only)]
    names = Counter((j[0], j[2], series_of(j[4].stem) or j[4].stem) for j in jobs); clash = [n for n, c in names.items() if c > 1]
    if clash: raise ValueError(f"Two papers would be saved under one name: {clash}")
    with ProcessPoolExecutor(workers) as ex: return list(ex.map(build_paper, jobs))

def on_disk(keys: list[str]) -> list[dict]: return [json.loads(f.read_text("utf-8")) for k in keys for f in sorted((WORK / k).glob("*.json"))]

def summary(recs: list[dict]) -> str:
    out = []
    for k in dict.fromkeys(r["course"] for r in recs):
        rs = [r for r in recs if r["course"] == k]; qs = [q for r in rs for q in r["questions"]]; ok = sum(q["state"] != "review" for q in qs); f = Counter(x for q in qs for x in q["flags"])
        out.append(f"{k}: {len(rs)} papers ({sum(bool(r['error']) for r in rs)} failed), {len(qs)} questions, {ok} passed checks ({100 * ok / max(1, len(qs)):.0f}%), {len(qs) - ok} for review. Flags: {dict(f.most_common(12))}")
    return "\n".join(out)

if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    if sys.argv[1:2] == ["--status"]: print(summary(on_disk([p.name for p in sorted(WORK.iterdir()) if p.is_dir()]))); raise SystemExit
    ks = [k for k in (sys.argv[1:] or ["edexcel-physics"]) if k in COURSES]; r = run(ks, only=[a for a in sys.argv[1:] if a not in COURSES]) # after the course: 02-june-2017 reads just that paper again; print(summary(r)); print([x["error"] for x in r if x["error"]][:4]); print("slowest", max(x["seconds"] for x in r))
