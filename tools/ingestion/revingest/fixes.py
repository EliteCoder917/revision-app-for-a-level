"""Small corrections to questions the reader got nearly right, made by a person looking at the page.
They live in work/<course>/fixes.txt, outside the repository, and are applied each time the course is read again.

@9ph0-01-june-2025-q16            the end of a question's id, then any of:
- words                           remove a paragraph that is exactly this
= whole paragraph => new words    change a paragraph that is exactly this
~ old words => new words          change part of a paragraph; a ¶ in the new words starts another paragraph
fig 1-4 page 18 60 140 510 340 What it shows     replace drawings 1 to 4 with one cut from the paper (page, then left, top, right, bottom in points)
nofig 3                           remove a drawing
table 2 a | b ;; c | d            replace a drawing with a table; ### starts another, and a piece with no | is a paragraph
code 2 first line⏎second line      replace a drawing with program code
ok                                the flags have been looked at and the question is right
"""
from __future__ import annotations
import re
from pathlib import Path
import pymupdf

def load(file: Path) -> dict[str, list[str]]:
    out: dict = {}; cur = None
    for l in file.read_text("utf-8").splitlines() if file.exists() else []:
        if l.startswith("@"): cur = out.setdefault(l[1:].strip(), [])
        elif l.strip() and not l.startswith("//"): cur.append(l.rstrip())
    return out

def lists(q: dict) -> list[list]:
    """Every list of paragraphs in a question, in reading order."""
    out = [q["stimulus"]]
    def go(p):
        out.append(p["blocks"]); out.extend(o["blocks"] for o in (p.get("response") or {}).get("options") or [])
        for c in p.get("parts") or []: go(c)
    for p in q["parts"]: go(p)
    return out

def apply(rec: dict, lines: list[str], doc, assets: dict[str, bytes]):
    q = rec["q"]; figs = [(l, b) for l in lists(q) for b in l if b["type"] == "figure"]; made = 0
    def spot(l, b): return next(i for i, x in enumerate(l) if x is b)
    for s in lines:
        done = False
        if s == "ok": rec["flags"] = [f for f in rec["flags"] if f in ("no topic",)]; rec["state"] = "auto"; continue
        if s.startswith("- "):
            for l in lists(q):
                for b in [b for b in l if b.get("text") == s[2:]]: del l[spot(l, b)]; done = True
        elif s.startswith("= "):
            a, _, new = s[2:].partition(" => ")
            for l in lists(q):
                for b in [b for b in l if b.get("text") == a]: b["text"] = new; done = True
        elif s.startswith("~ "):
            a, _, new = s[2:].partition(" => ")
            for l in lists(q):
                for b in l:
                    if any(a in c for r in b.get("rows") or [] for c in r): b["rows"] = [[c.replace(a, new) for c in r] for r in b["rows"]]; done = True
                for b in [b for b in l if a in (b.get("text") or "").replace("\n", "⏎")]:
                    if b["type"] == "code": b["text"] = b["text"].replace("\n", "⏎").replace(a, new).replace("⏎", "\n"); done = True; continue
                    first, *rest = b["text"].replace(a, new).split("¶"); b["text"] = first.strip(); k = spot(l, b); l[k + 1:k + 1] = [{"type": "text", "text": r.strip()} for r in rest]; done = True
        elif m := re.match(r"(fig|nofig|table|code) (\d+)(?:-(\d+))?\s*(.*)$", s):
            these = figs[int(m[2]) - 1:int(m[3] or m[2])]; l, b = these[0]; k = spot(l, b); done = len(these) == int(m[3] or m[2]) - int(m[2]) + 1
            for l2, b2 in these: del l2[spot(l2, b2)]
            if m[1] == "code": l.insert(k, {"type": "code", "text": m[4].replace("⏎", "\n")})
            elif m[1] == "table": l[k:k] = [{"type": "table", "rows": [[c.strip() for c in r.split("|")] for r in t.split(";;")], "headerRow": True} if "|" in t else {"type": "text", "text": t.strip()} for t in m[4].split("###")]
            elif m[1] == "fig":
                p = re.match(r"page (\d+) ([\d.]+) ([\d.]+) ([\d.]+) ([\d.]+) (.+)$", m[4]); made += 1; name = f"{q['id']}-{900 + made}.png"
                assets[name] = doc[int(p[1]) - 1].get_pixmap(matrix=pymupdf.Matrix(2.6, 2.6), clip=pymupdf.Rect(*(float(p[i]) for i in (2, 3, 4, 5))), alpha=False).tobytes("png"); l.insert(k, {"type": "figure", "asset": name, "alt": p[6]})
        if not done: rec["flags"] = [*rec["flags"], "a correction no longer fits"]; rec["state"] = "review"; print("CORRECTION NOT USED", q["id"], s[:100])
