"""Rebuilds questions the page reader wasn't sure about. Gemini types out the printed question, and nothing it writes is used unless it agrees with the paper.
Every reply is saved, so the same question is never sent twice. Stays inside the free limit: --limit sets the most requests for one run."""
from __future__ import annotations
import argparse, base64, hashlib, json, re, sys, threading, time, urllib.error, urllib.request
from collections import Counter
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import pymupdf
from . import figures as finder
from .build import COURSES, ROOT, TYPED, WORK, classify
from .latex import Unknown, rich, soft, spoken, tidy
from .packlib import load_topics, question_leaves

MODEL = "gemini-3.5-flash-lite"
S = {"type": "string"}; I = {"type": "integer"}
BLOCK = {"type": "object", "properties": {"kind": {"type": "string", "enum": ["text", "table", "code", "figure"]}, "text": S, "rows": {"type": "array", "items": {"type": "array", "items": S}}, "image": I, "box": {"type": "array", "items": I}, "description": S}, "required": ["kind"]}
SCHEMA = {"type": "object", "properties": {"intro": {"type": "array", "items": BLOCK}, "parts": {"type": "array", "items": {"type": "object", "properties": {
    "label": S, "intro": {"type": "array", "items": BLOCK}, "marks": I, "answer": {"type": "string", "enum": ["written", "working", "number", "choice", "drawing"]}, "unit": S,
    "options": {"type": "array", "items": {"type": "object", "properties": {"letter": S, "text": S}, "required": ["letter", "text"]}},
    "scheme": {"type": "object", "properties": {"points": {"type": "array", "items": {"type": "object", "properties": {"text": S, "marks": I}, "required": ["text", "marks"]}}, "correct_letter": S, "notes": S}, "required": ["points", "notes"]}}, "required": ["label", "intro", "marks", "answer", "scheme"]}}, "unreadable": {"type": "boolean"}}, "required": ["intro", "parts", "unreadable"]}
SYSTEM = r"""You are typing out a printed A-level exam question and its official mark scheme, exactly. You are not answering it.
Rules:
- Copy the wording exactly. Do not correct, shorten, explain or add anything. Keep British spelling.
- Put all maths, including single variables, numbers with powers, units with powers and chemical formulae, in LaTeX between $ signs. Use standard commands only: \frac, \sqrt, ^, _, \int, \sum, \lim, \vec, \overrightarrow, \binom, pmatrix, Greek letters, \mathbb{R}, \text{}. End every integral with \, dx. Do not use align or cases.
- "intro" at the top is everything before the first part. Each part has its own full label, such as (a), (b)(i) or, for papers numbered like that, 03.2. If there are no parts, use one part with an empty label and put all the wording in the top "intro".
- Text printed just before a part's label belongs to that part's "intro".
- "marks" is the number printed for that part. Leave the printed marks, "Total for Question", question number, page furniture and answer lines out of the wording.
- "answer": choice for A to D questions (give every option), number when the paper prints an answer line with a unit or "=", drawing when something must be drawn, working for calculations and proofs, otherwise written.
- Diagrams, graphs, photos and circuit drawings: add a block of kind figure where it appears, with "image" (0 for the first picture), "box" as [top, left, bottom, right] from 0 to 1000 tight around the whole drawing with its labels, and a short description. Type tables as kind table and program code as kind code with its line breaks and indents.
- "scheme": each creditworthy point with its marks, in the order given, adding up to at least the part's marks. For choice give correct_letter. Put extra guidance, accepted alternatives and level descriptions in notes. If no mark scheme picture covers a part, leave points empty.
- Set unreadable to true if any wording can't be read with certainty."""

def words_of(s: str) -> Counter: return Counter(w.lower() for w in re.findall(r"[A-Za-z]{4,}", re.sub(r"\\[A-Za-z]+", " ", s)))
def digits_of(s: str) -> Counter:
    s = s.translate(str.maketrans("⁰¹²³⁴⁵⁶⁷⁸⁹₀₁₂₃₄₅₆₇₈₉", "01234567890123456789")); return Counter(re.findall(r"\d", s))
def overlap(a: Counter, b: Counter) -> float: return 1.0 if not a else sum((a & b).values()) / sum(a.values())

NAMES = {"\\neg": "¬", "\\lnot": "¬", "\\leqslant": "≤", "\\leq": "≤", "\\geqslant": "≥", "\\geq": "≥", "\\neq": "≠", "\\equiv": "≡", "\\approx": "≈", "\\pm": "±", "\\pi": "π", "\\theta": "θ", "\\alpha": "α", "\\beta": "β", "\\lambda": "λ", "\\mu": "μ", "\\int": "∫", "\\sum": "∑", "\\sqrt": "√", "\\land": "∧", "\\wedge": "∧", "\\lor": "∨", "\\vee": "∨", "\\times": "×", "\\Omega": "Ω", "\\Delta": "Δ"}
def symbols_of(s: str) -> Counter:
    """Signs and letters that change the meaning of maths: a lost minus sign or a θ for a π."""
    for a, b in NAMES.items(): s = re.sub(re.escape(a) + r"(?![A-Za-z])", b, s)
    return Counter(c for c in s.replace("–", "−").replace("‒", "−") if c in "¬≤≥≠≡≈±πθαβλμ∫∑√∧∨×ΩΔ=+<>") + Counter({"−": len(re.findall(r"(?<![A-Za-z])[-−](?=\s*[\w(\\√])", s.replace("–", "−")))})

def key_of() -> str:
    for l in (ROOT / ".env").read_text("utf-8").splitlines():
        if l.startswith("GEMINI_API_KEY="): return l.split("=", 1)[1].strip().strip('"')
    raise SystemExit("Add GEMINI_API_KEY to .env first.")

class Stop(Exception): pass
class Gemini:
    """One shared pace for every thread: 12 requests a minute, and an immediate stop when the day's free limit is reached."""
    def __init__(self, limit: int, per_minute: int = 12, once: bool = False): self.once = once; self.key, self.left, self.gap, self.next, self.lock, self.stopped = key_of(), limit, 60 / per_minute, 0.0, threading.Lock(), ""
    def ask(self, images: list[bytes], text: str, system: str = SYSTEM, schema: dict = SCHEMA, most: int = 16384) -> dict:
        body = json.dumps({"systemInstruction": {"parts": [{"text": system}]}, "contents": [{"role": "user", "parts": [*([{"text": text}] if text else []), *({"text": b} if isinstance(b, str) else {"inlineData": {"mimeType": "image/png", "data": base64.b64encode(b).decode()}} for b in images)]}],
                           "generationConfig": {"temperature": 0, "maxOutputTokens": most, "responseMimeType": "application/json", "responseJsonSchema": schema, "thinkingConfig": {"thinkingLevel": "low"}}}).encode()
        for tries in range(5):
            with self.lock:
                if self.stopped or self.left <= 0: raise Stop(self.stopped or "limit for this run")
                self.left -= 1; wait = self.next - time.time(); self.next = max(self.next, time.time()) + self.gap
            if wait > 0: time.sleep(wait)
            try:
                r = json.load(urllib.request.urlopen(urllib.request.Request(f"https://generativelanguage.googleapis.com/v1beta/models/{MODEL}:generateContent", body, {"content-type": "application/json", "x-goog-api-key": self.key}), timeout=240)); c = (r.get("candidates") or [{}])[0]
                if c.get("finishReason") != "STOP": raise ValueError("incomplete reply")
                return json.loads("".join(p.get("text", "") for p in c["content"]["parts"] if not p.get("thought")))
            except urllib.error.HTTPError as e:
                m = e.read().decode("utf-8", "replace")
                if e.code == 429 and "PerDay" in m: self.stopped = "Google's free limit for today is used up"; raise Stop(self.stopped)
                if e.code not in (429, 500, 502, 503, 504): raise ValueError(f"HTTP {e.code}")
                time.sleep(8 * (tries + 1))
            except (TimeoutError, urllib.error.URLError, json.JSONDecodeError): time.sleep(4)
        raise ValueError("no reply")

def cut(img: bytes, box: list[int]) -> bytes:
    """A drawing cut out of the printed question, widened until its edges run through blank paper."""
    px = pymupdf.Pixmap(img); W, H = px.width, px.height; s, st, n = px.samples, px.stride, px.n
    if len(box) != 4 or not (0 <= box[0] < box[2] <= 1000 and 0 <= box[1] < box[3] <= 1000): raise ValueError("bad box")
    y0, x0, y1, x1 = int(box[0] * H / 1000) - 6, int(box[1] * W / 1000) - 6, int(box[2] * H / 1000) + 6, int(box[3] * W / 1000) + 6; y0, x0, y1, x1 = max(0, y0), max(0, x0), min(H - 1, y1), min(W - 1, x1)
    row = lambda y: any(s[y * st + x * n] < 150 for x in range(x0, x1)); col = lambda x: any(s[y * st + x * n] < 150 for y in range(y0, y1))
    for _ in range(45):
        go = False
        if y0 > 0 and row(y0): y0 -= 1; go = True
        if y1 < H - 1 and row(y1): y1 += 1; go = True
        if x0 > 0 and col(x0): x0 -= 1; go = True
        if x1 < W - 1 and col(x1): x1 += 1; go = True
        if not go: break
    if (y1 - y0) < 20 or (x1 - x0) < 20: raise ValueError("bad box")
    d = pymupdf.open(); p = d.new_page(width=(x1 - x0) / 2, height=(y1 - y0) / 2); p.insert_image(pymupdf.Rect(-x0 / 2, -y0 / 2, (W - x0) / 2, (H - y0) / 2), stream=img)
    return p.get_pixmap(matrix=pymupdf.Matrix(2, 2), colorspace=pymupdf.csGRAY, alpha=False).tobytes("png")

def wording(reply: dict) -> str:
    """Everything a reply says the question contains, for comparing two attempts."""
    bs = [*(reply.get("intro") or []), *(b for p in reply.get("parts") or [] for b in p.get("intro") or [])]
    return tidy(" ".join([(b.get("text") or "") + " " + " ".join(c for r in b.get("rows") or [] for c in r) for b in bs] + [o["text"] for p in reply.get("parts") or [] for o in p.get("options") or []]))

def agree(a: dict, b: dict) -> bool:
    """Two separate attempts read the same words and the same numbers."""
    x, y = wording(a), wording(b); return min(overlap(digits_of(x), digits_of(y)), overlap(digits_of(y), digits_of(x))) >= 0.97 and min(overlap(words_of(x), words_of(y)), overlap(words_of(y), words_of(x))) >= 0.97 and symbols_of(x) == symbols_of(y)

def convert(reply: dict, base: dict, total: int, plain: str, pics: list[bytes], scanned: bool, agreed: bool = False, by_hand: bool = False, known: dict | None = None) -> tuple[dict, dict[str, bytes]]:
    """Builds the question, or raises ValueError saying why the reply can't be trusted."""
    if reply.get("unreadable") and not by_hand: raise ValueError("Gemini wasn't certain of the wording")
    reply = settle(reply, base, total); known = known or {}
    qid = base["id"]; assets: dict[str, bytes] = {}; seen: list[str] = []; figures = 0; spots: list = []
    seq = [*(reply.get("intro") or []), *(b for p in reply["parts"] for b in [*(p.get("intro") or []), *({"kind": "text", "text": o["text"]} for o in p.get("options") or [] if len(o["text"]) > 3)])]
    def blocks(bs: list) -> list:
        nonlocal figures
        out = []
        for b in bs or []:
            k = b["kind"]
            if k == "text" and (b.get("text") or "").strip():
                seen.append(b["text"]); out += [{"type": "text", "text": rich(t)} for t in re.split(r"\n\s*\n", b["text"]) if t.strip()]
            elif k == "code" and b.get("text"): seen.append(b["text"]); out.append({"type": "code", "text": b["text"].replace("\t", "    ").strip("\n")})
            elif k == "table" and b.get("rows"): seen.append(" ".join(c for r in b["rows"] for c in r)); w = max(len(r) for r in b["rows"]); out.append({"type": "table", "rows": [[rich(c) for c in r] + [""] * (w - len(r)) for r in b["rows"]], "headerRow": True})
            elif k == "figure":
                if b.get("keep"): out.append({"type": "figure", "asset": b["keep"], "alt": spoken(b.get("description") or "Diagram")[:300]}); continue
                i = b.get("image", 0)
                if not 0 <= i < len(pics): raise ValueError("figure from the wrong picture")
                spot = None if b.get("exact") else finder.place(seq, next(n for n, x in enumerate(seq) if x is b), pics, b.get("box") or [0, 0, 1000, 1000], i)
                if spot and spot in spots: continue # two drawings side by side come as one picture
                spots.append(spot); figures += 1; name = f"{qid}-t{figures}.png"; assets[name] = finder.crop(pics[spot[0]], spot[1]) if spot else cut(pics[i], b.get("box") or []); out.append({"type": "figure", "asset": name, "alt": spoken(b.get("description") or "Diagram")[:300]}); seen.append(b.get("description") or "") if False else None
        return out
    out = {k: v for k, v in base.items() if k not in ("stimulus", "parts", "asPrinted")}; out["stimulus"] = blocks(reply.get("intro")); parts = []; labels = set()
    if not reply["parts"]: raise ValueError("no parts")
    for i, p in enumerate(reply["parts"]):
        lab = p["label"] or ""; m = p["marks"]; p.setdefault("scheme", {"points": [], "notes": ""})
        if m < 1 or lab in labels: raise ValueError("marks or labels don't make sense")
        labels.add(lab); bs = blocks(p.get("intro")); sch = p["scheme"]; pts = [x for x in sch.get("points") or [] if x["text"].strip() and x["marks"] > 0]; notes = rich_lines(sch.get("notes") or ""); s: dict = {"criteria": []}; kind = p["answer"]
        if kind == "choice":
            ops = p.get("options") or []; seen += [o["text"] for o in ops] if not any(b["kind"] == "table" for b in [*(reply.get("intro") or []), *(p.get("intro") or [])]) else []; L = [o["letter"].strip(" ().").upper() for o in ops]; right = (sch.get("correct_letter") or "").strip(" ().").upper() or next(iter(known.get(lab) or known.get("") or []), "")
            if L != list("ABCDE")[:len(L)] or len(L) < 3 or right and right not in L: raise ValueError("options or answer incomplete")
            if all(len(o["text"].strip()) < 2 for o in ops) and not (bs and bs[-1]["type"] == "figure") and not (not bs and out["stimulus"] and out["stimulus"][-1]["type"] == "figure") and not any(b["type"] == "table" for b in bs + out["stimulus"]): # the choices themselves are drawings
                end = {"kind": "figure"}; spot = finder.place(seq + [end], len(seq), pics, [500, 0, 1000, 1000], len(pics) - 1)
                if spot and spot[1][3] - spot[1][1] > 120: figures += 1; name = f"{qid}-t{figures}.png"; assets[name] = finder.crop(pics[spot[0]], spot[1]); (bs if bs else out["stimulus"]).append({"type": "figure", "asset": name, "alt": "The choices A to D"})
            for o in ops: o["text"] = o["text"].strip() or o["letter"].strip(" ().").upper()
            r = {"type": "single", "options": [{"id": a, "blocks": [{"type": "text", "text": rich(o["text"])}]} for a, o in zip(L, ops)]}; s = {"choices": [right] if right else [], "criteria": [{"id": "c1", "text": f"The answer is {right}", "marks": m, "kind": "B"}] if right else []}
        else:
            r = {"type": "drawing"} if kind == "drawing" else {"type": "numeric", "lines": max(3, m + 1), **({"unit": p["unit"].replace("$", "")} if p.get("unit") and len(p["unit"]) < 14 and "\\" not in p["unit"] else {})} if kind == "number" else {"type": "working" if kind == "working" else "extended", "lines": 2 if m == 1 else min(14, m * 2 + 1)}
            if kind == "drawing":
                fig = next((b["asset"] for b in reversed(out["stimulus"] + bs) if b["type"] == "figure"), None)
                asks = " ".join(b.get("text", "") for b in bs)
                own = any(b.get("asset") == fig for b in bs) # a drawing shared by the whole question is only drawn on when the part says so
                if fig and (own or re.search(r"diagram|figure", asks, re.I)) and re.search(r"\bcomplet|\badd\b|\bon (?:the|your|to) (?:the )?(?:diagram|graph|grid|axes|figure|circuit)|Diagram \d|\bbelow\b|provided|\blabel\b", asks, re.I): r["background"] = fig; bs[:] = [b for b in bs if b.get("asset") != fig] # the drawing itself is where the answer goes
            if pts and sum(x["marks"] for x in pts) >= m and len(pts) <= max(8, m * 4): s = {"criteria": [{"id": f"c{j}", "text": soft(x["text"]), "marks": min(x["marks"], m), "kind": "B"} for j, x in enumerate(pts, 1)], **({"notes": notes} if notes else {})}
            else: s = {"criteria": [], "notes": "\n".join(x for x in [*(f"{soft(x['text'])} ({x['marks']})" for x in pts), notes] if x)}
        parts.append({"id": f"{qid}-{re.sub(r'[^a-z0-9]+', '-', lab.lower()).strip('-') or 'a'}", "label": lab, "marks": m, "blocks": bs, "response": r, "scheme": s})
    if sum(p["marks"] for p in parts) != total: raise ValueError(f"marks add up to {sum(p['marks'] for p in parts)}, not {total}")
    if len(parts) == 1 and not parts[0]["blocks"]: parts[0]["blocks"], out["stimulus"] = out["stimulus"], []
    if not any(p["blocks"] for p in parts) and not out["stimulus"]: raise ValueError("no wording")
    if by_hand: out["parts"] = parts; return out, assets
    text = tidy(" ".join(seen)); a, b = words_of(plain), words_of(text); need = 0.8 if agreed else 0.86 if scanned else 0.93 # an independent check against the words read from the page
    if overlap(a, b) < need: raise ValueError(f"wording missing ({overlap(a, b):.2f}): {list((a - b))[:6]}")
    if overlap(b, a) < need: raise ValueError(f"wording added ({overlap(b, a):.2f}): {list((b - a))[:6]}")
    x, y = digits_of(re.sub(r"(?<![\^_/)])\(\d{1,2}\)|\[\d{1,2}( marks?)?\]|^\W*0?\s*\d{1,2}\b", " ", plain)), digits_of(text) # numbers printed inside a diagram stay in its picture
    if not agreed and sum(y.values()) > 3 and overlap(y, x) < (0.7 if scanned else 0.85): raise ValueError(f"numbers added or changed ({overlap(y, x):.2f})")
    if not figures and sum(x.values()) > 3 and overlap(x, y) < (0.7 if scanned else 0.85): raise ValueError(f"numbers missing ({overlap(x, y):.2f})")
    if not agreed: # scans have no text of their own to compare symbols with, so they always need two matching attempts when there is maths
        u, v = symbols_of(text), symbols_of(plain); off = sum(((u - v) + (v - u)).values())
        if u and scanned: raise ValueError("maths from a scan needs a second look")
        if off > 1 + 0.08 * sum(u.values()): raise ValueError(f"symbols differ: extra {dict(u - v)}, missing {dict(v - u)}")
    if not scanned and not agreed: # every letter and figure of the maths must be on the page
        extra = marks_of(text) - marks_of(plain)
        if sum(extra.values()) > 1 + 0.012 * sum(marks_of(text).values()): raise ValueError(f"letters differ: extra {dict(extra)}")
    out["parts"] = parts; return out, assets

def marks_of(s: str) -> Counter:
    """Every letter, Greek letter and figure, whatever its size or place."""
    import unicodedata
    for a, b in NAMES.items(): s = re.sub(re.escape(a) + r"(?![A-Za-z])", b, s)
    s = re.sub(r"\\(?:sin|cos|tan|sec|cot|ln|log|lim|exp|arcsin|arccos|arctan|max|min)(?![A-Za-z])", lambda m: m[0][1:], s); s = re.sub(r"\\begin\{\w+\}|\\end\{\w+\}|\\[A-Za-z]+", " ", s)
    return Counter(c for c in unicodedata.normalize("NFKC", s).lower() if c.isalnum())

def lead(blocks: list | None, tag: str) -> bool:
    """Writes a part's own number in front of what it asks for."""
    for b in reversed(blocks or []):
        if b["kind"] != "text" or not (b.get("text") or "").strip(): continue
        ls = b["text"].split("\n"); n = next((i for i in range(len(ls) - 1, -1, -1) if re.search(r"[a-z]{3}", re.sub(r"\$[^$]*\$|where .*", "", ls[i]))), None)
        if n is None: continue
        if not ls[n].lstrip().startswith("("): ls[n] = f"{tag} {ls[n].lstrip()}"
        b["text"] = "\n".join(ls); return True
    return False

def indent(code: str) -> str:
    """Puts back the indents of pseudocode that was typed flush left, following its own if, for and end lines."""
    ls = [l for l in code.split("\n") if l.strip()]; m = [re.match(r"^(\s*\d{1,2}[ \t]+)?(.*)$", l) for l in ls]
    if len(ls) < 4 or any(x[2][:1] in (" ", "\t") for x in m) or not any(re.match(r"(end(if|function|procedure|while)|next)\b", x[2], re.I) for x in m): return code
    out, d = [], 0
    for x in m:
        t = x[2].strip(); close = re.match(r"(end\s?(if|function|procedure|while|class|switch)|next|until|else|elseif)\b", t, re.I); d = max(0, d - bool(close)); out.append((x[1] or "").rstrip() + (" " if x[1] else "") + "  " * d + t)
        if re.match(r"(function|procedure|while|for|do|else|elseif|class|public (function|procedure))\b", t, re.I) or re.match(r"if\b.*\bthen\W*$", t, re.I) or re.match(r"if\b", t, re.I) and "then" not in t.lower(): d += 1
    return "\n".join(out)

def settle(reply: dict, base: dict, total: int) -> dict:
    """Puts parts in the shape the paper gives them: a heading isn't a part, and parts that share one printed mark stay together."""
    reply = json.loads(json.dumps(reply)); ps = reply.get("parts") or []; num = str(base["number"])
    for p in ps: p.setdefault("scheme", {"points": [], "notes": ""}); p["label"] = re.sub(r"\s+", "", p.get("label") or "")
    for b in [*(reply.get("intro") or []), *(b for p in ps for b in p.get("intro") or [])]:
        if b["kind"] in ("text", "code") and b.get("text"):
            b["text"] = re.sub(r"[.…]{12,}", "……………", b["text"]); ls = [l for l in b["text"].split("\n") if l.strip()]
            if b["kind"] == "text" and len(ls) > 2 and (sum(bool(re.match(r"\s*0?\d{1,2}\s+\S", l)) for l in ls) >= 0.9 * len(ls) and re.search(r"\bend(if|function|procedure|while)\b|\bnext\b|==|print", b["text"]) or re.search(r"^\s*end(if|function|procedure|while)\b", b["text"], re.M)): b["kind"] = "code"
            if b["kind"] == "code": b["text"] = indent(b["text"])
    first = next((b for b in [*(reply.get("intro") or []), *(ps[0].get("intro") or [] if ps else [])] if b.get("text")), None)
    if first: first["text"] = re.sub(rf"^\s*0?{num}\s*[.)]?\s+(?=[A-Z(\\$\[])", "", first["text"])
    for p in ps: # a part's own label isn't part of its wording
        b = next((b for b in p.get("intro") or [] if b.get("text")), None); tail = re.findall(r"\(\w+\)", p["label"])
        for b in [b for b in p.get("intro") or [] if b["kind"] == "text" and b.get("text")]:
            for t in reversed(tail): b["text"] = re.sub(rf"(?m)^\s*{re.escape(t)}\*?\s+(?=[A-Z$])", "", b["text"])
        p["intro"] = [b for b in p.get("intro") or [] if b["kind"] != "text" or (b.get("text") or "").strip()]
    for p in ps:
        if p["label"].strip(".") == num: p["label"] = ""
        if p["answer"] == "choice": # a table whose rows are the choices: the letters go in the table and each choice reads as its row
            t = next((b for b in [*(p.get("intro") or []), *(reply.get("intro") or [])] if b["kind"] == "table" and len(b.get("rows") or []) == 5), None); ops = p.get("options") or []
            if t and len(ops) == 4:
                if [r[0].strip(" .") for r in t["rows"][1:]] != list("ABCD"): t["rows"] = [["", *t["rows"][0]], *([x, *r] for x, r in zip("ABCD", t["rows"][1:]))]
                for o, r in zip(ops, t["rows"][1:]): o["text"] = ", ".join(c for c in r[1:] if c.strip())
    for i in range(len(ps) - 2, -1, -1): # "(b)" followed by "(b)(i)" is only a heading
        a, b = ps[i], ps[i + 1]
        if a["label"] and b["label"].startswith(a["label"]) and b["label"] != a["label"] and sum(p["marks"] for p in ps) - a["marks"] >= total: b["intro"] = (a.get("intro") or []) + (b.get("intro") or []); b["scheme"] = b["scheme"] if b["scheme"].get("points") else a["scheme"]; ps.pop(i)
    joint = [m for p in question_leaves(base) for m in [re.fullmatch(r"\((\w+)\)\s*to\s*\((\w+)\)", p["label"] or "")] if m]; tails = {(m[1], m[2]) for m in joint}; i = 0
    while i < len(ps) - 1:
        a, b = ps[i], ps[i + 1]; sa, sb = re.fullmatch(r"(.*)\((\w+)\)", a["label"]), re.fullmatch(r"(.*)\((\w+)\)", b["label"]); stem = sa and sb and sa[1] == sb[1]
        if b["marks"] == 0 or a["marks"] == 0 or stem and (sa[2], sb[2]) in tails:
            if sa: lead(a.get("intro"), f"({sa[2]})")
            tag = f"({sb[2]})" if sb else b["label"]; a["intro"] = (a.get("intro") or []) + ([] if lead(b.get("intro"), tag) else [{"kind": "text", "text": tag}]) + (b.get("intro") or []); a["marks"] += 0 if a["marks"] == b["marks"] <= sum(p["marks"] for p in ps) - total else b["marks"]; a["label"] = a["label"] + (f" and ({sb[2]})" if sb else ""); a["scheme"] = {**a["scheme"], "points": (a["scheme"].get("points") or []) + (b["scheme"].get("points") or []), "notes": "\n".join(x for x in (a["scheme"].get("notes"), b["scheme"].get("notes")) if x)}; ps.pop(i + 1)
        else: i += 1
    i = 0
    while i < len(ps) - 1: # one mark printed for two parts and typed against both
        a, b = ps[i], ps[i + 1]; sa, sb = re.fullmatch(r"(.*)\((\w+)\)", a["label"]), re.fullmatch(r"(.*)\((\w+)\)", b["label"].split(" and ")[0])
        if sa and sb and sa[1] and sa[1] == sb[1] and a["marks"] == b["marks"] <= sum(p["marks"] for p in ps) - total:
            lead(a.get("intro"), f"({sa[2]})"); lead(b.get("intro"), f"({sb[2]})"); a["intro"] = (a.get("intro") or []) + (b.get("intro") or []); a["label"] += f" and ({sb[2]})"; ps.pop(i + 1)
        else: i += 1
    reply["parts"] = ps; return reply

def rich_lines(s: str) -> str: return "\n".join(x for x in (soft(l) for l in tidy(s).split("\n")) if x.strip())[:6000]

def nearby_scheme(ms, q: str) -> list[bytes]:
    """Pages of the mark scheme that start this question, for schemes whose tables couldn't be read."""
    from .ocrtext import words
    hits = {}
    for n in range(2, len(ms)):
        ws = [(w[0], w[1], w[4]) for w in ms[n].get_text("words")] or [(w[0], w[1], w[4]) for w in words(ms[n])]
        for x, y, t in ws:
            m = re.match(r"^\(?0?(\d{1,2})[.)(a-z*]*", t)
            if x < ms[n].rect.width * 0.16 and 60 < y < ms[n].rect.height - 50 and m: hits.setdefault(int(m[1]), []).append(n)
    pages = sorted(set(hits.get(int(q), []))); 
    if not pages: return []
    first = pages[0] if len(pages) < 4 else pages[-2]; later = [min(v) for k, v in hits.items() if k == int(q) + 1 and min(v) >= first]; last = min(later[0] if later else first + 1, first + 2)
    return [ms[n].get_pixmap(matrix=pymupdf.Matrix(1.6, 1.6), colorspace=pymupdf.csGRAY, alpha=False).tobytes("png") for n in range(first, last + 1) if n < len(ms)]

SCHEME_ONLY = {"no mark scheme", "scheme symbol unknown", "scheme power missing", "no topic"}

def with_labels(q: dict) -> list[tuple[str, dict]]:
    """Every answerable part with its whole label, such as (b)(ii)."""
    out = []
    def go(p, above):
        lab = above + re.sub(r"\s+", "", p["label"] or "")
        if p.get("parts"):
            for c in p["parts"]: go(c, lab)
        else: out.append((lab, p))
    for p in q["parts"]: go(p, "")
    return out

def original(q: dict, reply: dict | None) -> dict:
    """The question as the page reader read it, which was right all along. Only mark schemes that couldn't be read are filled in, from the reply or as printed."""
    new = json.loads(json.dumps(q["q"])); printed = [b for p in question_leaves(q["printed"]) for b in p["scheme"].get("printed") or []]; got = {re.sub(r"\s+", "", p.get("label") or ""): p for p in (reply or {}).get("parts") or []}
    for lab, p in with_labels(new):
        s = p["scheme"]; text = " ".join([c["text"] for c in s.get("criteria", [])] + [s.get("notes") or ""])
        if s.get("choices") or text.strip() and "No mark scheme was matched" not in text and not re.search(r"[\ufffd\ue000-\uf8ff]", text) and "scheme power missing" not in q["flags"]: continue
        m = re.fullmatch(r"(.*?)\((\w+)\)to\((\w+)\)", lab); names = [lab] if not m else [m[1] + f"({x})" for x in ("i", "ii", "iii", "iv", "v")][:["i", "ii", "iii", "iv", "v"].index(m[3]) + 1] if m[3] in ("i", "ii", "iii", "iv", "v") else [lab]
        hits = [got[n] for n in names if n in got] or ([next(iter(got.values()))] if len(got) == 1 and len(with_labels(new)) == 1 else []) or ([got[re.sub(r"\(\w+\)$", "", lab)]] if re.sub(r"\(\w+\)$", "", lab) in got else []); pts = [x for h in hits for x in h["scheme"].get("points") or [] if x["text"].strip() and x["marks"] > 0]; notes = "\n".join(n for n in (rich_lines(h["scheme"].get("notes") or "") for h in hits) if n)
        letter = next((h["scheme"].get("correct_letter") for h in hits if h["scheme"].get("correct_letter")), "").strip(" ().").upper()
        if p["response"]["type"] == "single":
            if letter in {o["id"] for o in p["response"]["options"]}: p["scheme"] = {"choices": [letter], "criteria": [{"id": "c1", "text": f"The answer is {letter}", "marks": p["marks"], "kind": "B"}]}; continue
            p["scheme"] = {"choices": []}; continue
        if pts and sum(x["marks"] for x in pts) >= p["marks"] and len(pts) <= max(8, p["marks"] * 4): p["scheme"] = {"criteria": [{"id": f"c{j}", "text": soft(x["text"]), "marks": min(x["marks"], p["marks"]), "kind": "B"} for j, x in enumerate(pts, 1)], **({"notes": notes} if notes else {})}
        elif pts or notes: p["scheme"] = {"criteria": [], "notes": "\n".join(x for x in [*(f"{soft(x['text'])} ({x['marks']})" for x in pts), notes] if x)}
        else: p["scheme"] = {"criteria": [], "notes": "" if printed else "The mark scheme for this question couldn't be found automatically. Open it from Original papers.", **({"printed": printed[:4]} if printed else {})}
    if any(p["scheme"].get("choices") == [] for _, p in with_labels(new)): raise ValueError("the correct letter wasn't found")
    return new

def targets(keys: list[str]):
    for k in keys:
        for f in sorted((WORK / k).glob("*.json")):
            r = json.loads(f.read_text("utf-8"))
            for q in r["questions"]:
                if q["state"] in ("review", "auto") and q.get("printed"): yield k, f, r, q

def with_points(again: dict, first: dict) -> dict:
    """A second attempt only covers the question; the marking points came with the first one."""
    old = {re.sub(r"\s+", "", p.get("label") or ""): p for p in first.get("parts") or []}; again = json.loads(json.dumps(again))
    for p in again.get("parts") or []:
        f = old.get(re.sub(r"\s+", "", p.get("label") or ""))
        if f and f.get("marks") == p.get("marks") and not (p.get("scheme") or {}).get("points") and f.get("scheme"): p["scheme"] = f["scheme"]
    return again

def keep_schemes(new: dict, base: dict) -> None:
    old = {p["label"]: p for p in question_leaves(base)} # a scheme that was already read properly is kept
    for p in new["parts"]:
        o = old.get(p["label"]) or old.get(re.sub(r"^\([a-h]\)", "", p["label"])); s = p["scheme"]
        if not s.get("choices") and not s["criteria"] and not s.get("notes"):
            if o and (o["scheme"].get("criteria") or o["scheme"].get("notes")) and not o["scheme"].get("printed"): p["scheme"] = o["scheme"]
            else: p["scheme"] = {"criteria": [], "notes": "" , "printed": [b for x in question_leaves(base) for b in x["scheme"].get("printed") or []][:4]} if any(x["scheme"].get("printed") for x in question_leaves(base)) else {"criteria": [], "notes": "The mark scheme for this question couldn't be found automatically. Open it from Original papers."}

def one(g: Gemini, k: str, r: dict, q: dict) -> str:
    base = q["printed"]; img = WORK / k / "img"; pics = [(img / b["asset"]).read_bytes() for b in base["stimulus"]]; sch = [(img / n).read_bytes() for n in dict.fromkeys(b["asset"] for p in question_leaves(base) for b in p["scheme"].get("printed") or [])]
    store = WORK / k / "ai"; store.mkdir(exist_ok=True); qid = base["id"]; file = store / f"{qid}.json"; sign = hashlib.sha256(b"".join(pics)).hexdigest(); saved = json.loads(file.read_text("utf-8")) if file.exists() else None
    hand = WORK / k / "hand" / f"{qid}.json" # typed or corrected by a person looking at the page
    if hand.exists() and "reply" in json.loads(hand.read_text("utf-8")): saved = saved or {"sign": sign, "reply": {}}; saved["sign"] = sign
    if (saved is None or saved["sign"] != sign) and g.once: raise Stop("not typed yet")
    known = {lab: p["scheme"]["choices"] for lab, p in with_labels(q["q"]) if p["scheme"].get("choices")}
    if saved is None or saved["sign"] != sign:
        if not sch and r["ms"]: ms = pymupdf.open(ROOT / r["ms"]); [p.remove_rotation() for p in ms if p.rotation]; sch = nearby_scheme(ms, base["number"])
        known = [f"{p['label'] or 'whole question'}: {p['marks']}" for p in question_leaves(base)]
        text = f"The first {len(pics)} picture(s) show question {base['number']} of a {COURSES[k]['board']} A-level {COURSES[k]['subject']} paper, worth {q['total']} marks in total. " + (f"The other {len(sch)} picture(s) show the official mark scheme. They may also show other questions: use only question {base['number']}." if sch else "There is no mark scheme picture, so leave points empty.") + (f" Marks by part as printed: {'; '.join(known)}." if len(known) > 1 else "")
        saved = {"sign": sign, "model": MODEL, "reply": g.ask(pics + sch[:5], text)}; file.write_text(json.dumps(saved, ensure_ascii=False), "utf-8")
    if hand.exists():
        h = json.loads(hand.read_text("utf-8")); reply = with_points(h.get("reply") or saved[h["use"]], saved["reply"])
        for a, b in h.get("replace", []): text = json.dumps(reply, ensure_ascii=False); n = text.count(json.dumps(a, ensure_ascii=False)[1:-1]); reply = json.loads(text.replace(json.dumps(a, ensure_ascii=False)[1:-1], json.dumps(b, ensure_ascii=False)[1:-1])); assert n, f"nothing to replace: {a}"
        if "intro" in h: reply["intro"] = h["intro"]
        for lab, edit in h.get("parts", {}).items(): next(p for p in reply["parts"] if re.sub(r"\s+", "", p["label"]) == lab).update(edit)
        for b in [*reply["intro"], *(b for p in reply["parts"] for b in p["intro"])]: # a drawing taken straight from a page of the paper, for pictures that were cut short: box in points
            if b.get("read"): b["keep"] = list(dict.fromkeys(re.findall(r'"([^"]+-\d+\.png)"', json.dumps(q["q"], ensure_ascii=False))))[b["read"] - 1] # a drawing the reader already found
            if b.get("page"):
                pg = pymupdf.open(ROOT / r["qp"])[b.pop("page") - 1]; pg.remove_rotation(); x0, y0, x1, y1 = b["box"]; W, H = pg.rect.width, pg.rect.height
                pics = [*pics, pg.get_pixmap(matrix=pymupdf.Matrix(2, 2), colorspace=pymupdf.csGRAY, alpha=False).tobytes("png")]; b["image"] = len(pics) - 1; b["exact"] = True; b["box"] = [int(y0 / H * 1000), int(x0 / W * 1000), int(y1 / H * 1000), int(x1 / W * 1000)]
        new, assets = convert(reply, base, q["total"], "", pics, True, True, by_hand=True, known=known)
        keep_schemes(new, base)
        for n, b in assets.items(): (img / n).write_bytes(b)
        return json.dumps(new, ensure_ascii=False)
    if set(q["flags"]) <= SCHEME_ONLY and k not in TYPED: return json.dumps(original(q, saved["reply"]), ensure_ascii=False)
    plain = " ".join(q.get("plain") or []) or base["stimulus"][0]["alt"].replace("Question as printed: ", ""); scan = "read from a scan" in q["flags"]
    q.pop("agreed", None)
    try: new, assets = convert(saved["reply"], base, q["total"], plain, pics, scan, known=known)
    except (ValueError, KeyError, TypeError, IndexError) as e: # one more try, saying what was wrong
        if "second" not in saved:
            if g.once or g.left <= 0 or g.stopped: raise
            saved["second"] = g.ask(pics, f"The picture shows question {base['number']} of a {COURSES[k]['board']} A-level {COURSES[k]['subject']} paper, worth {q['total']} marks in total. A first attempt at typing it was rejected: {e}. Look at every symbol carefully, put all maths between $ signs, and make the marks add up to {q['total']}. There is no mark scheme picture this time, so leave points empty."); file.write_text(json.dumps(saved, ensure_ascii=False), "utf-8")
        again = with_points(saved["second"], saved["reply"])
        # the paper's own text often lacks numbers inside equations, so also use what the page recogniser sees in the picture, and whether both attempts agree
        from .ocrtext import words; seen = []
        for b in pics: d = pymupdf.open(); px = pymupdf.Pixmap(b); pg = d.new_page(width=px.width / 2, height=px.height / 2); pg.insert_image(pg.rect, stream=b); seen.append(" ".join(w[4] for w in words(pg)))
        both = agree(saved["reply"], again); last = None
        for attempt in (again, saved["reply"]):
            for ref in (plain, plain + " " + " ".join(w for w in " ".join(seen).split() if re.search(r"\d", w))):
                try: new, assets = convert(attempt, base, q["total"], ref, pics, scan, both, known=known); break
                except (ValueError, KeyError, TypeError, IndexError) as x: last = last or x
            else: continue
            break
        else: raise last
        if both: q["agreed"] = True
    keep_schemes(new, base)
    for n, b in assets.items(): (img / n).write_bytes(b)
    return json.dumps(new, ensure_ascii=False)

BATCH = re.sub(r'- "scheme":.*\n', "", SYSTEM).replace("a printed A-level exam question and its official mark scheme, exactly.", "printed A-level exam questions, exactly. Each question's pictures come right after its number.") + r"""
- Give every question in "questions", with "number" as given. For its figures, "image" counts only that question's own pictures, from 0.
- Copy maths symbol by symbol: every letter, power, subscript, sign, bar and arrow. Vectors printed in bold are \mathbf{}.
- Write a word that is printed in bold inside a sentence as **word**. Start each bullet point with "• " on its own line.
- Leave out lines to write on and the bare numbers or words that only label them, such as 1 and 2, unless the wording needs them. In program code, show a gap to fill in as …….
- Logic is written with \neg, \land, \lor, \veebar and \equiv. Karnaugh maps, truth tables, arrays and trace tables are tables, not figures.
- When a table has the choices A to D in its rows, type the table and also give every option as its row's words."""
ONE = {**SCHEMA["properties"]["parts"]["items"]["properties"]}; ONE.pop("scheme")
BATCH_SCHEMA = {"type": "object", "properties": {"questions": {"type": "array", "items": {"type": "object", "properties": {"number": S, "intro": SCHEMA["properties"]["intro"], "parts": {"type": "array", "items": {"type": "object", "properties": ONE, "required": ["label", "intro", "marks", "answer"]}}, "unreadable": {"type": "boolean"}}, "required": ["number", "intro", "parts", "unreadable"]}}}, "required": ["questions"]}

def type_out(keys: list[str], limit: int, most: int = 5, only: list[str] | None = None) -> None:
    """Types questions a few at a time, which uses far fewer of the day's free requests. Results are saved like single ones and checked afterwards by a normal run."""
    g = Gemini(limit); jobs = []; done = Counter(); lock = threading.Lock(); by: dict[str, list] = {}
    for k, f, r, q in targets(keys):
        qid = q["printed"]["id"]; img = WORK / k / "img"; pics = [(img / b["asset"]).read_bytes() for b in q["printed"]["stimulus"]]; file = WORK / k / "ai" / f"{qid}.json"; sign = hashlib.sha256(b"".join(pics)).hexdigest()
        if file.exists() and json.loads(file.read_text("utf-8"))["sign"] == sign or only and not any(o in qid for o in only): continue
        by.setdefault(r["id"], []).append((k, q, pics, file, sign))
    for qs in by.values():
        cur: list = []
        for x in qs:
            if cur and (len(cur) >= most or sum(len(c[2]) for c in cur) + len(x[2]) > 11 or sum(c[1]["total"] for c in cur) + x[1]["total"] > (80 if x[0].startswith("ocr") else 48)): jobs.append(cur); cur = []
            cur.append(x)
        if cur: jobs.append(cur)
    def work(js):
        k = js[0][0]; parts = [f"These are questions from an {COURSES[k]['board']} A-level {COURSES[k]['subject']} paper. Type out all {len(js)} of them."]
        for _, q, pics, _, _ in js:
            known = [f"{lab}: {p['marks']}" for lab, p in with_labels(q["printed"])]; parts.append(f"Question {q['q']['number']}, worth {q['total']} marks in total." + (f" Marks by part as printed: {'; '.join(known)}." if len(known) > 1 else "")); parts += pics
        try: got = {re.sub(r"\D", "", str(x["number"])): x for x in g.ask(parts, "", BATCH, BATCH_SCHEMA, 40000)["questions"]}
        except Stop: done["waiting"] += len(js); return
        except ValueError as e: done[str(e)] += len(js); return
        for _, q, pics, file, sign in js:
            x = got.get(str(q["q"]["number"]))
            if not x: done["left out"] += 1; continue
            file.parent.mkdir(exist_ok=True); file.write_text(json.dumps({"sign": sign, "model": MODEL, "reply": x}, ensure_ascii=False), "utf-8"); done["typed"] += 1
        with lock: print(js[0][1]["q"]["id"], "+", len(js) - 1, flush=True)
    print(len(jobs), "requests for", sum(map(len, jobs)), "questions", flush=True)
    if limit:
        with ThreadPoolExecutor(6) as ex: list(ex.map(work, jobs))
    print(dict(done), "| requests used:", limit - g.left, "|", g.stopped or "ok")

def run(keys: list[str], limit: int, only: list[str] | None = None, once: bool = False) -> None:
    g = Gemini(limit, once=once); todo = [t for t in targets(keys) if not only or t[3]["q"]["id"] in only]; done = Counter(); why = Counter(); lock = threading.Lock(); changed: dict[Path, dict] = {}
    def work(t):
        k, f, r, q = t
        try: new, note = one(g, k, r, q), None
        except Stop as e:
            new, note = None, "not sent yet: " + str(e)
            if set(q["flags"]) <= SCHEME_ONLY and q["state"] == "review" and all(p["scheme"].get("choices") or p["response"]["type"] != "single" for p in question_leaves(q["q"])): new = json.dumps(original(q, None), ensure_ascii=False)
        except (ValueError, KeyError, TypeError, IndexError) as e: new, note = None, str(e)[:160]
        with lock: changed.setdefault(f, {})[q["q"]["id"]] = (json.loads(new) if new else None, note); done["rebuilt" if new else "waiting" if note.startswith("not sent") else "still printed"] += 1; why[re.sub(r"[\d.]+|:.*", "", note or "")] += bool(note)
    with ThreadPoolExecutor(6) as ex: list(ex.map(work, todo))
    for f, m in changed.items():
        r = json.loads(f.read_text("utf-8")); topics = load_topics(COURSES[r["course"]]["topics"]) if COURSES[r["course"]]["topics"] else []
        for q in r["questions"]:
            if q["q"]["id"] in m:
                new, note = m[q["q"]["id"]]; q.pop("rebuilt", None); q["aiNote"] = note
                if new:
                    if not new["topics"] and topics: new["topics"] = classify(json.dumps(new, ensure_ascii=False), topics)
                    q["rebuilt"] = new
        f.write_text(json.dumps(r, ensure_ascii=False, indent=1), "utf-8")
    print(dict(done), "| requests used:", limit - g.left, "|", g.stopped or "ok"); print("reasons:", why.most_common(8))

if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8"); a = argparse.ArgumentParser(); a.add_argument("courses", nargs="+"); a.add_argument("--limit", type=int, default=0, help="most requests to send; 0 only uses saved replies"); a.add_argument("--only", nargs="*"); a.add_argument("--once", action="store_true", help="first attempts only, for checking by eye"); a.add_argument("--batch", action="store_true", help="type several questions with each request"); o = a.parse_args(); type_out(o.courses, o.limit, only=o.only) if o.batch else run(o.courses, o.limit, o.only, o.once)
