"""Lists every file in the library with its real import status. Nothing is claimed as covered unless it was imported."""
from __future__ import annotations
import csv, hashlib, json, re, sys
from collections import Counter
from pathlib import Path
from .build import LIBRARY, OUT, ROOT, WORK, series_of

def scan() -> list[dict]:
    done = {}
    for f in WORK.glob("*/*.json"):
        r = json.loads(f.read_text("utf-8")); n = len(r["questions"]); ok = sum(q["state"] in ("auto", "approved") for q in r["questions"])
        done[r["qp"]] = (("no readable text (needs OCR)" if not n else "imported" if ok == n else "partly imported"), ok, n)
    out, sizes = [], Counter()
    files = sorted(LIBRARY.rglob("*.pdf"))
    for f in files: sizes[f.stat().st_size] += 1
    for f in files:
        rel = f.relative_to(LIBRARY).parts
        if rel[0] == "Grade Boundaries": continue
        kind = {"Question Papers": "question paper", "Mark Schemes": "mark scheme", "Inserts and Extras": "insert"}.get(f.parent.name, "specification" if "Specification" in f.name else "other")
        s = series_of(f.stem); st = done.get(str(f.relative_to(ROOT)))
        if kind == "question paper":
            ms = f.parent.parent / "Mark Schemes"; base = re.sub(r"\bQP\b", "", f.stem).strip(); paired = ms.exists() and any(re.sub(r"\bMS\b", "", m.stem).strip() == base for m in ms.glob("*.pdf"))
        else: paired = None
        sha = hashlib.sha256(f.read_bytes()).hexdigest() if sizes[f.stat().st_size] > 1 and f.stat().st_size < 3_000_000 else ""
        out.append({"subject": rel[0], "board": rel[1] if len(rel) > 2 else "", "paper": "/".join(rel[2:-2]) if len(rel) > 4 else (rel[2] if len(rel) > 3 else ""), "kind": kind, "series": s[0] if s else "", "year": s[1] if s else "", "file": str(f.relative_to(LIBRARY)), "bytes": f.stat().st_size, "sha256": sha, "scheme found": "" if paired is None else "yes" if paired else "no", "status": st[0] if st else "available, not imported" if kind == "question paper" else "available", "questions ready": st[1] if st else "", "questions found": st[2] if st else ""})
    seen = {}
    for r in out:
        if r["sha256"]:
            if r["sha256"] in seen: r["status"] = "duplicate of " + seen[r["sha256"]]
            else: seen[r["sha256"]] = r["file"]
    return out

def write() -> Counter:
    rows = scan(); OUT.mkdir(exist_ok=True)
    with (OUT / "inventory.csv").open("w", newline="", encoding="utf-8-sig") as f: w = csv.DictWriter(f, rows[0].keys()); w.writeheader(); w.writerows(rows)
    return Counter((r["kind"], re.sub(r"duplicate of.*", "duplicate", r["status"])) for r in rows)
if __name__ == "__main__": sys.stdout.reconfigure(encoding="utf-8"); print(*write().most_common(), sep="\n")
