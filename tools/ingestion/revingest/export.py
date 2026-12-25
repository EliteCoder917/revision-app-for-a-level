"""Exports checked questions as .revpack files. Questions still in the review queue are always left out."""
from __future__ import annotations
import json, sys, time
from pathlib import Path
from .build import COURSES, OUT, TYPED, WORK, blocks, full_marks
from .schemes import dress, official, saved, typed
from .packlib import load_topics, pack_topics, question_leaves, question_marks, write_pack

def export(key: str, boundaries: list[dict], out: Path = OUT) -> dict:
    c = COURSES[key]; topics = load_topics(c["topics"]) if c["topics"] else []; qs, papers, assets, held, skipped, unanswered, shown = [], [], {}, 0, [], [], 0; ok_topics = {t["id"] for t in topics}
    mine = [b for b in boundaries if b["board"] == c["board"] and b["specification"] == c["spec"]]
    for f in sorted((WORK / key).glob("*.json")):
        r = json.loads(f.read_text("utf-8")); use = [x.get("rebuilt") or (x["q"] if x["state"] in ("auto", "approved") else x["printed"]) for x in r["questions"] if x["state"] in ("auto", "approved") or x["state"] == "review" and x.get("printed")]; wait = [x["q"]["number"] for x in r["questions"] if x["state"] == "review" and not x.get("printed")]; held += sum(bool(q.get("asPrinted")) for q in use)
        if saved(key, r): had = typed(key, r); use = [dress(key, r, q, had) for q in use]
        if key in TYPED: shown += official(key, r, use)
        bad = [q["id"] + p["label"] for q in use for p in question_leaves(q) if p["response"]["type"] == "single" and not (p.get("scheme") or {}).get("choices")]
        for q in use: # without an official answer it can't be marked as multiple choice, so it's answered by writing the letter
            for p in question_leaves(q):
                if q["id"] + p["label"] in bad: p["blocks"] = p["blocks"] + [{"type": "text", "text": f"**{o['id']}** " + " ".join(b.get("text", "") for b in o["blocks"])} for o in p["response"]["options"]]; p["response"] = {"type": "short", "lines": 1}; p["scheme"].pop("choices", None)
        unanswered += bad
        if not use: skipped.append(r["label"] + " " + r["paper"]); continue
        for q in use:
            q["topics"] = [t for t in q["topics"] if t in ok_topics]
            names = {b["asset"] for b in blocks(q)} | {p["response"].get("background") for p in question_leaves(q)}
            names |= {b["asset"] for p in question_leaves(q) for b in (p.get("scheme") or {}).get("printed") or []}
            for n in names - {None}: assets[n] = (WORK / key / "img" / n).read_bytes()
        qs += use; parts = r["label"].split(); series, year = (parts[0], int(parts[1])) if len(parts) > 1 and parts[1].isdigit() else (r["label"], 0); total = sum(question_marks(q) for q in use)
        b = next((x for x in mine if x["component"] == r["code"] and x["series"] == series and x["year"] == year), None); full = full_marks(key, r["code"]) or (b or {}).get("maxMark"); whole = not wait and not r["gaps"] and (full is None or full == total)
        n = r["gaps"] + [int(x) for x in wait]; title = f"{r['label']} {r['paper']}"
        papers.append({"id": r["id"], "title": title if whole else f"{title} (part)", "code": r["code"] if whole else r["code"] + "-part", "series": series, "year": year, "maxMark": total, "minutes": r["minutes"] if whole else max(5, round(r["minutes"] * total / max(total, r["total"], full or 0))), "calculatorAllowed": c["subject"] != "Computer Science",
                       **({} if whole else {"rules": f"This paper isn't complete, so it can't be graded. {'Missing: question ' + ', '.join(map(str, sorted(n))) if n else str(total) + ' of ' + str(full) + ' marks were found'}."}), "questions": [q["id"] for q in use], "provenance": "pastPaper"})
    pack = {"schema": 1, "id": f"local-{key}", "version": time.strftime("%Y.%m.%d"), "title": f"{c['board']} {c['subject']} past papers (private)", "licence": "For your own revision on this PC. Do not share or upload.", "localOnly": True,
            "course": {"id": f"{c['board']}-{c['spec']}".lower().replace(" ", "-"), "qualification": "A level", "board": c["board"], "subject": c["subject"], "specification": c["spec"]}, "topics": pack_topics(topics), "papers": papers, "questions": qs, "boundaries": mine}
    if qs: write_pack(pack, assets, out / f"local-{key}.revpack")
    return {"course": key, "questions": len(qs), "printed": held, "no answer letter": len(unanswered), "scheme pages shown": shown, "papers": len(papers), "complete": sum("-part" not in p["code"] for p in papers), "graded": sum(any(b["component"] == p["code"] and b["series"] == p["series"] and b["year"] == p["year"] for b in mine) for p in papers), "skipped": skipped, "boundaries": len(mine)}

if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8"); from .boundaries import write
    b = write()
    for k in sys.argv[1:] or [k for k in COURSES if (WORK / k).exists()]: print(export(k, b))
