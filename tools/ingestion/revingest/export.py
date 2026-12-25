"""Exports checked questions as .revpack files. Questions still in the review queue are always left out."""
from __future__ import annotations
import json, sys, time
from pathlib import Path
from .build import COURSES, OUT, WORK, blocks
from .packlib import load_topics, pack_topics, question_leaves, question_marks, write_pack

def export(key: str, boundaries: list[dict], out: Path = OUT) -> dict:
    c = COURSES[key]; topics = load_topics(c["topics"]) if c["topics"] else []; qs, papers, assets, held, skipped = [], [], {}, 0, []; ok_topics = {t["id"] for t in topics}
    mine = [b for b in boundaries if b["board"] == c["board"] and b["specification"] == c["spec"]]
    for f in sorted((WORK / key).glob("*.json")):
        r = json.loads(f.read_text("utf-8")); use = [x["q"] for x in r["questions"] if x["state"] in ("auto", "approved")]; wait = [x["q"]["number"] for x in r["questions"] if x["state"] == "review"]; held += len(wait)
        if not use: skipped.append(r["label"] + " " + r["paper"]); continue
        for q in use:
            q["topics"] = [t for t in q["topics"] if t in ok_topics]
            names = {b["asset"] for b in blocks(q)} | {p["response"].get("background") for p in question_leaves(q)}
            for n in names - {None}: assets[n] = (WORK / key / "img" / n).read_bytes()
        qs += use; parts = r["label"].split(); series, year = (parts[0], int(parts[1])) if len(parts) > 1 and parts[1].isdigit() else (r["label"], 0); total = sum(question_marks(q) for q in use)
        b = next((x for x in mine if x["component"] == r["code"] and x["series"] == series and x["year"] == year), None); whole = not wait and not r["gaps"] and (b is None or b["maxMark"] == total)
        n = r["gaps"] + [int(x) for x in wait]; title = f"{r['label']} {r['paper']}"
        papers.append({"id": r["id"], "title": title if whole else f"{title} ({len(use)} questions)", "code": r["code"] if whole else r["code"] + "-part", "series": series, "year": year, "maxMark": total, "minutes": r["minutes"] if whole else max(5, round(r["minutes"] * total / max(total, r["total"], b["maxMark"] if b else 0))), "calculatorAllowed": c["subject"] != "Computer Science",
                       **({} if whole else {"rules": f"This paper isn't complete, so it can't be graded. Waiting for review: {', '.join(map(str, sorted(n))) if n else 'some questions'}."}), "questions": [q["id"] for q in use], "provenance": "pastPaper"})
    pack = {"schema": 1, "id": f"local-{key}", "version": time.strftime("%Y.%m.%d"), "title": f"{c['board']} {c['subject']} past papers (private)", "licence": "For your own revision on this PC. Do not share or upload.", "localOnly": True,
            "course": {"id": f"{c['board']}-{c['spec']}".lower().replace(" ", "-"), "qualification": "A level", "board": c["board"], "subject": c["subject"], "specification": c["spec"]}, "topics": pack_topics(topics), "papers": papers, "questions": qs, "boundaries": mine}
    if qs: write_pack(pack, assets, out / f"local-{key}.revpack")
    return {"course": key, "questions": len(qs), "held": held, "papers": len(papers), "complete": sum("-part" not in p["code"] for p in papers), "graded": sum(any(b["component"] == p["code"] and b["series"] == p["series"] and b["year"] == p["year"] for b in mine) for p in papers), "skipped": skipped, "boundaries": len(mine)}

if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8"); from .boundaries import write
    b = write()
    for k in sys.argv[1:] or [k for k in COURSES if (WORK / k).exists()]: print(export(k, b))
