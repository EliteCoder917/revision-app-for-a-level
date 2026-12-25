"""Shows a question exactly as it was printed when it couldn't be rebuilt with confidence, so that no paper has gaps.
The wording is a picture of just that question. The answer boxes, marks and marking still work as usual."""
from __future__ import annotations
import copy, re
import pymupdf
from .packlib import leaves

UNSURE_PARTS = {"two marks for one part", "marks on a heading", "missing part label", "part without marks", "marks don't add up", "part number skipped", "no total", "choice of question", "unexpected marks"}
UNSURE_SCHEME = {"scheme symbol unknown", "scheme power missing"}

def picture(doc, boxes: list[tuple], pad: float = 5, gap: float = 30, zoom: float = 2.0, left: float | None = None, right: float | None = None) -> list[bytes]:
    """Joins the printed pieces of a question into one picture, leaving out answer lines and page furniture. Very long ones are split."""
    if not boxes: return []
    x0 = left if left is not None else max(20, min(b[1] for b in boxes) - 8); x1 = right if right is not None else min(doc[boxes[0][0]].rect.width - 14, max(b[3] for b in boxes) + 8); strips = []
    for n in sorted({b[0] for b in boxes}):
        cur = None
        for _, _, y0, _, y1 in sorted((b for b in boxes if b[0] == n), key=lambda b: b[2]):
            if cur and y0 - cur[2] < gap: cur[2] = max(cur[2], y1)
            else: cur = [n, y0, y1]; strips.append(cur)
    out, page_of, h = [], [], 0.0
    def flush():
        nonlocal page_of, h
        if not page_of: return
        d = pymupdf.open(); p = d.new_page(width=x1 - x0, height=h); y = 0
        for n, a, b in page_of: p.show_pdf_page(pymupdf.Rect(0, y, x1 - x0, y + b - a), doc, n, clip=pymupdf.Rect(x0, a, x1, b)); y += b - a + 4
        out.append(p.get_pixmap(matrix=pymupdf.Matrix(zoom, zoom), colorspace=pymupdf.csGRAY, alpha=False).tobytes("png")); page_of, h = [], 0.0
    for n, y0, y1 in strips:
        H = doc[n].rect.height; a, b = max(0, y0 - pad), min(H, y1 + pad)
        if page_of and page_of[-1][0] == n and a < page_of[-1][2]: a = page_of[-1][2]
        if b - a < 3: continue
        if h + b - a > 1500: flush()
        page_of.append((n, a, b)); h += b - a + 4
    flush(); return out

def make(app: dict, q: dict, doc, assets: dict, entries: dict, ms, flags: set[str], whole: bool = False) -> dict | None:
    """A version of the question whose wording is a picture. None when its place on the page isn't known."""
    boxes = q.get("boxes") or []
    if whole and boxes: # also anything drawn between the first and last line that the reader didn't recognise
        ns = sorted({b[0] for b in boxes}); more = [b for n in ns for b in with_drawings(doc, [x for x in boxes if x[0] == n], (n, min(x[2] for x in boxes if x[0] == n) - 2), (n, max(x[4] for x in boxes if x[0] == n) + 2))]
        boxes = boxes + [b for b in more if b[4] - b[2] > 16 and b[3] - b[1] > 30]
    pics = picture(doc, boxes)
    if not pics or not q["total"]: return None
    qid = app["id"]; plain = " ".join(q.get("plain") or [])[:3500]; out = {k: v for k, v in app.items() if k not in ("stimulus", "parts")}; out["asPrinted"] = True; out["stimulus"] = []
    for i, b in enumerate(pics): name = f"{qid}-printed{i or ''}.png"; assets[name] = b; out["stimulus"].append({"type": "figure", "asset": name, "alt": ("Question as printed: " + plain if i == 0 and plain else "Question as printed")})
    parts = copy.deepcopy(app["parts"]); found = [x for p in parts for x in leaves(p)]; keep = not (flags & UNSURE_PARTS) and sum(x["marks"] for x in found) == q["total"] and all(x["marks"] for x in found) and (len(found) == 1 or all(x["label"] for x in found))
    if not keep: parts = [{"id": f"{qid}-a", "label": "", "marks": q["total"], "blocks": [], "response": {"type": "extended", "lines": min(16, q["total"] * 2 + 1)}, "scheme": {"criteria": [], "notes": "No mark scheme was matched."}}]; found = parts
    schemes: dict[tuple, list] = {}
    def scheme_picture(key: tuple) -> list:
        if key not in schemes:
            rows = [b for k, e in entries.items() if k[0] == key[0] and (len(key) == 1 or k == key) for b in e.get("boxes", [])]; names = []
            for i, b in enumerate(picture(ms, sorted(rows, key=lambda b: (b[0], b[2])), pad=2, gap=14, zoom=1.8) if ms is not None else []): name = f"{qid}-scheme{len(schemes)}{'-' + str(i) if i else ''}.png"; assets[name] = b; names.append(name)
            schemes[key] = [{"type": "figure", "asset": n, "alt": "Mark scheme as printed"} for n in names]
        return schemes[key]
    def strip(p: dict):
        p["blocks"] = []
        for c in p.get("parts") or []: strip(c)
    for p in parts: strip(p)
    for p in found:
        s, r = p["scheme"], p["response"]; text = " ".join([c["text"] for c in s.get("criteria", [])] + [s.get("notes") or ""]); matched = "No mark scheme was matched" not in text
        good = matched and not re.search(r"[\ufffd\ue000-\uf8ff]", text) and not (flags & UNSURE_SCHEME)
        if r["type"] in ("single", "multi"):
            if good and s.get("choices"): r["options"] = [{"id": k, "blocks": [{"type": "text", "text": "Option " + k}]} for k in "ABCD"]
            else: p["response"] = {"type": "short", "lines": 1}
        if not good:
            pic = scheme_picture((int(app["number"]),)); p["scheme"] = {"criteria": [], "notes": "" if pic else "The mark scheme for this question couldn't be found automatically. Open it from Original papers.", **({"printed": pic} if pic else {})}
        if r["type"] == "drawing" and r.get("background") and r["background"] not in assets: r.pop("background")
    out["parts"] = parts
    if len(found) == 1 and found[0]["label"] == "" : found[0]["label"] = ""
    return out

TOTAL = re.compile(r"Total\s*for\s*Question\s*(\d+)\s*(?:is|=)?\s*(\d+)\s*marks?", re.I)

def scanned(doc) -> list[dict]:
    """Finds each question in a scanned Edexcel paper from its printed total. Returns numbers, marks, places on the page and the words read."""
    from .ocrtext import words
    out, boxes, plain = [], [], []; last = 0; began = (1, 52.0)
    for n in range(1, len(doc)):
        if doc[n].rotation: doc[n].remove_rotation()
        ws = [w for w in words(doc[n]) if 36 < w[0] and w[2] < 562 and 38 < w[1] and w[3] < doc[n].rect.height - 46]; rows: list[list] = []
        for w in sorted(ws, key=lambda w: (w[1] + w[3]) / 2):
            if rows and abs((rows[-1][0][1] + rows[-1][0][3]) / 2 - (w[1] + w[3]) / 2) < 5: rows[-1].append(w)
            else: rows.append([w])
        for r in rows:
            r.sort(); s = " ".join(w[4] for w in r); m = TOTAL.search(s)
            m2 = None if m else re.search(r"\(\s*Total\s*(\d{1,2})\s*marks?\s*\)", s, re.I)
            if m2: m = [None, str(last + 1), m2[1]]
            if m and int(m[1]) == last + 1:
                last += 1; out.append({"number": str(last), "total": int(m[2]), "boxes": with_drawings(doc, boxes, (boxes[0][0], boxes[0][2]) if boxes else began, (n, r[0][1])), "plain": plain, "page": boxes[0][0] if boxes else n}); boxes, plain = [], []; began = (n, r[0][3] + 4); continue
            if re.search(r"DO NOT WRITE|BLANK PAGE|TOTAL FOR (PAPER|SECTION)|Turn over|Answer ALL|Write your answers|must be answered with a cross|change your mind|mark your new answer|Question \d+ continued", s, re.I) or not re.search(r"[A-Za-z0-9]", s) or re.fullmatch(r"[\s._…\-—]*", s): continue
            boxes.append((n, min(w[0] for w in r), min(w[1] for w in r), max(w[2] for w in r), max(w[3] for w in r))); plain.append(s)
    return out

def with_drawings(doc, boxes: list[tuple], start: tuple, end: tuple) -> list[tuple]:
    """Adds anything drawn between, above or below the lines of text, such as a graph or an equation the reader missed. Answer lines run right across the page and are left out."""
    out = list(boxes); Z = 2
    for n in range(start[0], end[0] + 1):
        H = doc[n].rect.height; top = start[1] if n == start[0] else 52; bottom = end[1] if n == end[0] else H - 64
        mine = sorted((b for b in boxes if b[0] == n), key=lambda b: b[2]); spans = []; y = top
        for b in mine:
            if b[2] - y > 7: spans.append((y, b[2]))
            y = max(y, b[4])
        if bottom - y > 7: spans.append((y, bottom))
        if not spans: continue
        px = doc[n].get_pixmap(matrix=pymupdf.Matrix(Z, Z), colorspace=pymupdf.csGRAY, alpha=False); data, W = px.samples, px.stride; x0, x1 = 46 * Z, min(550 * Z, px.width - 1); wide = 0.8 * (x1 - x0)
        for y0, y1 in spans:
            rows = []
            for r in range(max(0, int(y0 * Z) + 2), min(px.height, int(y1 * Z) - 2)):
                line = data[r * W + x0:r * W + x1]; dark = [i for i, v in enumerate(line) if v < 165]
                rows.append((r, len(dark), dark[-1] - dark[0] if dark else 0, dark[0] if dark else 0, dark[-1] if dark else 0))
            keep = []; k = 0
            while k < len(rows): # a full-width line only a few pixels thick is somewhere to write
                j = k
                while j < len(rows) and rows[j][2] > wide: j += 1
                if 0 < j - k <= 5 * Z: k = j; continue
                keep += rows[k:max(j, k + 1)]; k = max(j, k + 1)
            ink = [r for r in keep if r[1]]
            if sum(r[1] for r in ink) < 60: continue
            run: list = []
            for r in ink + [None]:
                if run and (r is None or r[0] - run[-1][0] > 14 * Z):
                    if sum(q[1] for q in run) >= 40 and run[-1][0] - run[0][0] >= 3: out.append((n, 46 + min(q[3] for q in run) / Z, run[0][0] / Z, 46 + max(q[4] for q in run) / Z, run[-1][0] / Z))
                    run = []
                if r: run.append(r)
    return out
