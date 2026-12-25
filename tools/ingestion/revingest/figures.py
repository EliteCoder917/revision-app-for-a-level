"""Finds a drawing in the picture of a printed question from the wording printed just before and after it, so that labels, axes and units around the edge are never cut off."""
from __future__ import annotations
import hashlib, json, re
from functools import lru_cache
import pymupdf
from .build import WORK

NOISE = re.compile(r"^\W*(\(?\[?\d{1,2}\]?\)?|\d{1,2} marks?|Total.*|Question \d+ continued|.*[.…·]{8,}.*|.*\bTotal for Question\b.*|\W*)\W*$", re.I)
norm = lambda s: re.sub(r"[^a-z0-9]", "", s.lower())

@lru_cache(maxsize=64)
def read(img: bytes) -> list[tuple]:
    """Words on a picture with their places in its own pixels. Kept on disk because reading is slow."""
    f = WORK / "ocr" / f"{hashlib.sha256(img).hexdigest()[:24]}.json"
    if f.exists(): return [tuple(w) for w in json.loads(f.read_text("utf-8"))]
    from .ocrtext import words
    px = pymupdf.Pixmap(img); d = pymupdf.open(); pg = d.new_page(width=px.width / 2, height=px.height / 2); pg.insert_image(pg.rect, stream=img)
    out = [(w[0] * 2, w[1] * 2, w[2] * 2, w[3] * 2, w[4]) for w in words(pg)]; f.parent.mkdir(exist_ok=True); f.write_text(json.dumps(out, ensure_ascii=False), "utf-8"); return out

def lines(img: bytes) -> list[dict]:
    rows: list[list] = []
    for w in sorted(read(img), key=lambda w: (w[1] + w[3]) / 2):
        for r in rows[-3:]:
            if abs((r[0][1] + r[0][3]) / 2 - (w[1] + w[3]) / 2) < 9: r.append(w); break
        else: rows.append([w])
    out = []
    for r in rows: r.sort(); out.append({"x0": r[0][0], "y0": min(w[1] for w in r), "x1": max(w[2] for w in r), "y1": max(w[3] for w in r), "text": " ".join(w[4] for w in r), "words": [norm(w[4]) for w in r if norm(w[4])]})
    return out

def find(want: list[str], ls: list[dict], after: float, last: bool) -> tuple[dict | None, float]:
    """The printed line that best matches the end (or start) of a piece of typed wording, below a given height, and how well."""
    best, score, at = None, 0.0, -1
    for i, l in enumerate(ls):
        if l["y0"] < after or not l["words"]: continue
        near = l["words"]; hit = sum(any(a == b or len(a) > 4 and (a in b or b in a) for b in near) for a in want); part = hit / len(want); own = sum(b in want for b in near) / len(near)
        s = part + 0.35 * own + (0.15 if (near[-1] == want[-1] if last else near[0] == want[0] or len(near) > 1 and near[1] == want[0]) else 0)
        if s > score + (0.0 if last else 0.05): best, score, at = l, s, i
    if best is None or score < 0.75: return None, 0.0
    if last and best["words"][-1] != want[-1]: # the wording runs on to a short last line
        nxt = next((l for l in ls[at + 1:at + 3] if l["words"]), None)
        if nxt and nxt["y0"] - best["y1"] < 26 and nxt["words"][-1] == want[-1] and sum(w in want for w in nxt["words"]) >= 0.7 * len(nxt["words"]): best = nxt
    return best, score

def ink_box(img: bytes, y0: float, y1: float, blank: list[dict], ls: list[dict], ticks: bool) -> tuple[int, int, int, int] | None:
    """The drawing between two heights, without the question number, answer lines, printed marks or slivers of the wording around it."""
    px = pymupdf.Pixmap(img); s, st, n, W, H = px.samples, px.stride, px.n, px.width, px.height; y0, y1 = max(0, int(y0)), min(H, int(y1)); rows = []
    num = [l for l in ls if l["x0"] < 60 and re.fullmatch(r"\W*\d{1,2}\W*", l["text"]) and l["x1"] < 75]
    for y in range(y0, y1):
        cut = [(b["x0"] - 6, b["x1"] + 6) for b in blank + num if b["y0"] - 4 <= y <= b["y1"] + 4]; row = s[y * st: y * st + W * n: n]
        if y0 < 60 and y < 60 and any(row[x] < 175 for x in range(7, 50)) and not any(row[x] < 175 for x in range(50, 70)): cut.append((0, 50)) # the question's own number
        xs = [x for x in range(7, W - 9) if row[x] < 175 and not any(a <= x <= b for a, b in cut)] if min(row[7:W - 9], default=255) < 175 else []
        if xs: rows.append((y, xs[0], xs[-1]))
    if not rows: return None
    groups = [[rows[0]]]
    for r in rows[1:]: (groups[-1].append(r) if r[0] - groups[-1][-1][0] < 7 else groups.append([r]))
    box = lambda g: (min(r[1] for r in g), g[0][0], max(r[2] for r in g), g[-1][0])
    def waste(g, top: bool) -> bool:
        a, b, c, d = box(g); inside = [l for l in ls if l["y0"] > b - 8 and l["y1"] < d + 8]
        if d - b < 9 and c - a > W * 0.4: return True # a dotted answer line
        if top and b <= y0 + 1 and d - b < 26 and y0 > 0 or not top and d >= y1 - 2 and d - b < 26 and y1 < H: return True # part of a line of wording
        if top and a < 60 and c - a > 100 and d - b < 22: return True # "Question 6 continued"
        if ticks and not top and c < W * 0.18 and d - b < 40: return True # a column of tick boxes
        return bool(inside) and d - b < 34 and all(NOISE.match(l["text"]) for l in inside) and (c - a < 60) and (a > W * 0.8 or a < 60 or abs((a + c) / 2 - W / 2) < 60 and top)
    while len(groups) > 1 and waste(groups[0], True): groups.pop(0)
    while len(groups) > 1 and waste(groups[-1], False): groups.pop()
    return box([r for g in groups for r in g])

def words_of(b: dict) -> list[str]:
    t = " ".join(c for r in b.get("rows") or [] for c in r) if b["kind"] == "table" else b.get("text") or ""
    t = re.sub(r"\\(?:frac|sqrt|text|mathbf|left|right|quad|qquad|overrightarrow|mathrm|times|circ)\b|[{}$\\^_]", " ", t); return [norm(w) for w in t.split() if norm(w)]

def place(seq: list[dict], k: int, pics: list[bytes], box: list[int], guess: int) -> tuple[int, tuple] | None:
    """Where figure number k of a run of blocks is: which picture, and left, top, right, bottom in pixels."""
    before = next((words_of(b) for b in reversed(seq[:k]) if b["kind"] != "figure" and len(words_of(b)) > 0), []); after = next((words_of(b) for b in seq[k + 1:] if b["kind"] != "figure" and len(words_of(b)) > 0), []); found = []
    for n in sorted(range(len(pics)), key=lambda n: n != guess):
        ls = lines(pics[n]); start, a = find(before[-7:], ls, 0, True) if before else (None, 0.0); stop, b = find(after[:7], ls, start["y1"] + 2 if start else 0, False) if after else (None, 0.0); found.append((a + b + 0.05 * (n == guess), -n, n, ls, start, stop))
    _, _, n, ls, start, stop = max(found, key=lambda x: x[:2]); img = pics[n]; H = pymupdf.Pixmap(img).height; W = pymupdf.Pixmap(img).width
    top = start["y1"] + 2 if start else 0; bottom = stop["y0"] - 2 if stop else H
    if not (before or after) or before and not start or after and not stop:
        if n != guess: ls = lines(pics[guess]); n, img = guess, pics[guess]; H = pymupdf.Pixmap(img).height; W = pymupdf.Pixmap(img).width
        if len(box) != 4: return None
        said = {w for b in seq for w in words_of(b)}; mid = (box[0] + box[2]) * H / 2000 # typed in another order than printed: take the space between the lines of wording around the place the reply gives
        text = [l for l in ls if len(l["words"]) >= 4 and sum(w in said for w in l["words"]) >= 0.8 * len(l["words"]) and not NOISE.match(l["text"])]
        top = max((l["y1"] + 2 for l in text if (l["y0"] + l["y1"]) / 2 < mid), default=0); bottom = min((l["y0"] - 2 for l in text if (l["y0"] + l["y1"]) / 2 >= mid), default=H)
        if bottom - top < 30: return None
    inside = [l for l in ls if l["y0"] >= top - 4 and l["y1"] <= bottom + 4]
    for l in inside: # the last few words of the wording above, on a line of their own
        if before and l["words"] and l["y0"] < top + 34 and l["x0"] < W * 0.2 and l["words"] == before[-len(l["words"]):]: top = l["y1"] + 2; inside = [x for x in inside if x is not l]; break
    blank = [l for l in inside if NOISE.match(l["text"]) and (l["x0"] > W * 0.8 or re.search(r"[.…·]{8,}|Question \d+ continued", l["text"]))]
    r = ink_box(img, top, bottom, blank, inside, not after)
    if r is None or r[3] - r[1] < 24 or r[2] - r[0] < 24 or not after and r[2] < W * 0.18: return None
    return n, r

def crop(img: bytes, r: tuple) -> bytes:
    px = pymupdf.Pixmap(img); W, H = px.width, px.height; x0, y0, x1, y1 = max(0, r[0] - 6), max(0, r[1] - 6), min(W, r[2] + 7), min(H, r[3] + 7)
    d = pymupdf.open(); p = d.new_page(width=(x1 - x0) / 2, height=(y1 - y0) / 2); p.insert_image(pymupdf.Rect(-x0 / 2, -y0 / 2, (W - x0) / 2, (H - y0) / 2), stream=img)
    return p.get_pixmap(matrix=pymupdf.Matrix(2, 2), colorspace=pymupdf.csGRAY, alpha=False).tobytes("png")
