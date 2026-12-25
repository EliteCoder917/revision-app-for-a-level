"""Reads official grade boundary files. Every figure keeps its source file, and odd rows are skipped, never guessed."""
from __future__ import annotations
import csv, json, re
from pathlib import Path
import pymupdf
from .build import LIBRARY, OUT

NUM = re.compile(r"^\d{1,4}$")
EDUQAS = {"BIOLOGY": "Biology", "CHEMISTRY": "Chemistry", "PHYSICS": "Physics", "COMPUTER SCIENCE": "Computer Science", "ECONOMICS": "Economics", "ENGLISH LANGUAGE": "English Language", "ENGLISH LITERATURE": "English Literature", "GEOGRAPHY": "Geography", "PSYCHOLOGY": "Psychology"}

def rows(path: Path):
    for page in pymupdf.open(path):
        cur, y = [], None
        for w in sorted(page.get_text("words"), key=lambda w: ((w[1] + w[3]) / 2, w[0])):
            m = (w[1] + w[3]) / 2
            if y is None or abs(m - y) < 3.2: cur.append(w); y = m if y is None else y
            else: yield [k[4] for k in sorted(cur)]; cur, y = [w], m
        if cur: yield [k[4] for k in sorted(cur)]

def make(board, subject, spec, series, year, comp, mx, marks, grades, kind, src, variant=None):
    marks = [int(m) for m in marks]
    if len(marks) != len(grades) or any(a <= b for a, b in zip(marks, marks[1:])) or marks[0] > mx: return None
    return {"id": re.sub(r"[^a-z0-9]+", "-", f"{board}-{spec}-{comp or 'subject'}-{series}-{year}".lower()).strip("-"), "version": 1, "board": board, "qualification": "A level", "subject": subject, "specification": spec, "series": series, "year": year, "component": comp, "maxMark": mx, "type": kind, "source": src, "thresholds": [{"grade": g, "min": m} for g, m in zip(grades, marks)]}

def tail(r: list[str]) -> list[str]:
    n = len(r)
    while n and NUM.match(r[n - 1]): n -= 1
    return r[n:]

def read_all() -> list[dict]:
    out, base = [], LIBRARY / "Grade Boundaries"; A6, AE = ["A*", "A", "B", "C", "D", "E"], ["A", "B", "C", "D", "E"]
    def add(b):
        if b: out.append(b)
    for f in sorted(base.rglob("*.pdf")):
        m = re.match(r"(June|January|October) (20\d\d)", f.stem)
        if not m: continue
        series, year, board, src = m[1], int(m[2]), f.parent.name, f"{f.parent.name} official grade boundaries, {m[1]} {m[2]}"; prev = None; spec = None; subj = ""
        for r in rows(f):
            t = " ".join(r); n = [int(x) for x in tail(r)]
            if board == "Edexcel":
                k = re.match(r"^(9[A-Z]{2}\d) A Level (.+?) (Raw|Subject) ", t)
                if k and len(n) == 8 and n[-1] == 0:
                    if k[3] == "Subject": add(make(board, k[2], k[1], series, year, "", n[0], n[1:7], A6, "subject", src))
                    else: prev = (k[1], k[2], n)
                    continue
                p = re.match(r"^Paper 0?(\d)", t)
                if p and prev: add(make(board, prev[1], prev[0], series, year, f"0{p[1]}", prev[2][0], prev[2][1:7], A6, "notionalComponent", src))
                prev = None
            elif board == "Edexcel IAL":
                k = re.match(r"^(W[A-Z]{2}\d\d) (Unit \d+: .+?) Raw ", t)
                if k and len(n) == 7 and n[-1] == 0: add(make(board, k[2], k[1], series, year, k[1], n[0], n[1:6], AE, "notionalComponent", src))
            elif board == "AQA" and "A level" in f.stem:
                k = re.match(r"^(\d{4}) ([A-Z][A-Z ()&:,'\-]+?) (?=\d{2,3} )", t)
                if k and "/" not in t and len(n) == 7: add(make(board, k[2].title().replace(" Adv", ""), k[1], series, year, "", n[0], n[1:], A6, "subject", src))
                k = re.search(r"(\d{4})/(\w+) (.+?) (\d{2,3}(?: \d+){6})$", t)
                if k: v = [int(x) for x in k[4].split()]; add(make(board, k[3].title(), k[1], series, year, k[2], v[0], v[1:], A6, "notionalComponent", src))
            elif board == "Eduqas" and "A level" in f.stem:
                k = re.match(r"^A(\d{3})QS (.+?) \d", t)
                if k: spec = EDUQAS.get(k[2].strip()); subj = spec or ""; add(make(board, subj, ("Geography 2016" if subj == "Geography" else subj + " 2015"), series, year, "", n[0], n[1:], A6, "subject", src)) if spec and len(n) == 7 else None; continue
                k = re.match(r"^A\d{3}U(\d)0 (Component \d: .+?) (\d+) [\d.]+ ((?:\d+ ?){6})$", t)
                if k and spec: add(make(board, subj, ("Geography 2016" if subj == "Geography" else subj + " 2015"), series, year, k[1], int(k[3]), k[4].split(), A6, "notionalComponent", src))
    w = next((base / "WJEC").glob("*.csv"), None)
    if w:
        for r in csv.DictReader(w.open(encoding="utf-8-sig")):
            s, y = r["Series"].split(); subj = {"Mathematics": "Maths", "Further Mathematics": "Further Maths"}.get(r["Subject"], r["Subject"]); sp = subj + (" 2017" if "Maths" in subj else " 2016" if subj == "Geography" else " 2015"); opt = re.search(r"\((\w+)\)$", r["Full title"])
            b = make("WJEC", subj, sp, s, int(y), r["Unit"] + (f"-{opt[1]}" if subj == "History" and opt else ""), int(r["Max raw mark"]), [r["Raw " + g] for g in AE], AE, "notionalComponent", f"WJEC mark to UMS converter, {r['Series']}")
            if b: b["qualification"] = r["Level"] or "A level"; out.append(b)
    seen = {}
    for b in out: seen.setdefault(b["id"], b)
    return list(seen.values())

def write() -> list[dict]:
    b = read_all(); OUT.mkdir(exist_ok=True); (OUT / "grade-boundaries.json").write_text(json.dumps(b, ensure_ascii=False, indent=1), "utf-8"); return b
if __name__ == "__main__":
    from collections import Counter
    b = write(); print(len(b), Counter((x["board"], x["year"]) for x in b)); print([x for x in b if x["id"] == "edexcel-9ph0-01-june-2023"])
