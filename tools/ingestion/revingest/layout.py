"""Turns a PDF page into ordered lines of text with maths, plus separate figures and tables."""
from __future__ import annotations
import re, unicodedata
from dataclasses import dataclass, field
import pymupdf
from . import glyphs

SUP = str.maketrans("0123456789+-−–=()n", "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁻⁻⁼⁽⁾ⁿ")
SUB = str.maketrans("0123456789+-−–=()", "₀₁₂₃₄₅₆₇₈₉₊₋₋₋₌₍₎")
# Adobe Symbol encoding, as it appears in the private use area
SYMBOL = {0x22: "∀", 0x24: "∃", 0x2A: "×", 0x2B: "+", 0x2D: "−", 0x3C: "<", 0x3D: "=", 0x3E: ">", 0x44: "Δ", 0x46: "Φ", 0x47: "Γ", 0x4C: "Λ", 0x50: "Π", 0x51: "Θ", 0x53: "Σ", 0x57: "Ω", 0x59: "Ψ", 0x5C: "∴",
          0x61: "α", 0x62: "β", 0x64: "δ", 0x65: "ε", 0x66: "φ", 0x67: "γ", 0x68: "η", 0x6A: "φ", 0x6B: "κ", 0x6C: "λ", 0x6D: "μ", 0x6E: "ν", 0x70: "π", 0x71: "θ", 0x72: "ρ", 0x73: "σ", 0x74: "τ", 0x77: "ω", 0x78: "ξ", 0x79: "ψ", 0x7A: "ζ",
          0xA3: "≤", 0xA5: "∞", 0xAE: "→", 0xB0: "°", 0xB1: "±", 0xB3: "≥", 0xB4: "×", 0xB5: "∝", 0xB7: "•", 0xB8: "÷", 0xB9: "≠", 0xBA: "≡", 0xBB: "≈", 0xCE: "∈", 0xD0: "∠", 0xD6: "√", 0xD7: "·", 0xDE: "⇒", 0xE5: "∑", 0xF2: "∫", 0x28: "(", 0x29: ")", 0x2F: "/", 0x5B: "[", 0x5D: "]", 0x7C: "|", 0x20: " ", 0x2E: ".", 0x2C: ","}
# Ticks and arrows from the Wingdings fonts. Anything else in them is unknown.
DINGBATS = {"1": {0xFC: "✓", 0xFE: "✓", 0xFB: "✗", 0xE0: "→", 0xA7: "•", 0x20: " "}, "2": {0x50: "✓", 0x20: " "}, "3": {0x20: " "}}
JUNK = re.compile(r"DO NOT WRITE|Do not write|^\s*outside the\s*$|outside the box|^box$|^PMT$|^\s*Turn over\b|Turn over (?:for|►|$)|^\*[A-Z]?\d+[A-Z]?\d*\*$|BLANK PAGE|ANSWER IN THE SPACES|^\s*$|© ?(Pearson|OCR|UCLES|\d{4})", re.I)
SKIP_FONTS = ("BarCode", "Wingdings2", "Webdings")
OPS = set("=+−-–×÷<>≤≥≠±≈∝→⇒()[]/.,|:°·∈≡ \u2009\u2002\u200a")

@dataclass
class Tok:
    text: str; x0: float; y0: float; x1: float; y1: float; base: float; size: float; italic: bool = False; bold: bool = False; maths: str | None = None; mono: bool = False

@dataclass
class Line:
    toks: list[Tok]; page: int; y0: float; y1: float; base: float; x0: float; x1: float
    @property
    def plain(self) -> str:
        return re.sub(r"\s+", " ", "".join(t.text for t in self.toks)).strip()

@dataclass
class Figure:
    rect: pymupdf.Rect; page: int; labels: list[Tok] = field(default_factory=list); mask: list = field(default_factory=list)

@dataclass
class Table:
    rect: pymupdf.Rect; page: int; rows: list[list[str]]

@dataclass
class PageLayout:
    items: list; flags: set[str]

GREEK = {"Į": "α", "ȕ": "β", "Ȗ": "γ", "į": "δ", "İ": "ε", "ș": "θ", "Ȝ": "λ", "ȝ": "μ", "ʌ": "π", "ȡ": "ρ", "Ȧ": "ω", "ǻ": "Δ", "ȍ": "Ω", "௘": ""} # letters some files store a fixed distance from their real place

def clean(s: str, font: str) -> str:
    s = "".join(GREEK.get(c, c) for c in s); out = []; ding = re.search(r"Wingdings ?([23]?)", font); marks = DINGBATS[ding[1] or "1"] if ding else None
    for ch in s:
        o = ord(ch)
        if marks is not None and (0xF000 <= o <= 0xF0FF or o in marks and o != 0x20):
            out.append(marks.get(o & 0xFF, "\ufffd")); continue
        if 0xF000 <= o <= 0xF0FF:
            out.append(SYMBOL.get(o - 0xF000, "\ufffd"))
        elif "Symbol" in font and o < 256 and o in SYMBOL and not font.startswith("SegoeUI"):
            out.append(SYMBOL[o])
        elif ch in "\t\u00a0\u2002\u2003\u2009\u200a\u2005\u202f":
            out.append(" ")
        elif o in (3, 8): out.append(" ")
        elif o < 32 and o not in (7, 9, 10, 13): out.append("\ufffd") # a character the font can't name: never drop it silently
        elif ch in "\u00ad\u200b\ufeff" or o < 32:
            continue
        elif ch in "\u2011\u2010":
            out.append("-")
        else:
            out.append(ch)
    return re.sub("\ufffd{5,}", lambda m: "_" * len(m[0]), "".join(out)) # a long run of unnamed characters is a dotted answer line

FLAGS = pymupdf.TEXT_PRESERVE_WHITESPACE | pymupdf.TEXT_CID_FOR_UNKNOWN_UNICODE | pymupdf.TEXT_MEDIABOX_CLIP
_seen: dict[str, dict] = {}

def by_shape(page, span: dict, letters: dict) -> list[tuple[str, float, float]]:
    """Symbol font text, one character at a time, recognised from the way it is drawn."""
    if not letters:
        letters[None] = []
        for b in page.get_text("rawdict", flags=FLAGS)["blocks"]:
            for l in b.get("lines", []):
                for s in l["spans"]:
                    if glyphs.IS_SYMBOL.search(s["font"]): letters[(s["font"], round(s["bbox"][0], 1), round(s["bbox"][1], 1))] = s["chars"]
    if len(_seen) > 4: _seen.clear()
    cache = _seen.setdefault(page.parent.name or str(id(page.parent)), {})
    chars = letters.get((span["font"], round(span["bbox"][0], 1), round(span["bbox"][1], 1)))
    if chars is None: return [("\ufffd", span["bbox"][0], span["bbox"][2])] if span["text"].strip() else []
    if "shifted" not in cache:
        cache["shifted"] = 0
        for p in list(page.parent)[:12]: cache["shifted"] += sum(c["c"] in "\x0b\x0c\x0e\x10" for b in p.get_text("rawdict", flags=FLAGS)["blocks"] for l in b.get("lines", []) for s in l["spans"] if "SymbolMT" in s["font"] for c in s["chars"])
    shifted = cache["shifted"] > 5 and "SymbolMT" in span["font"]
    if shifted: # codes counted from 3 instead of 32, so an equals sign looks like a space
        chars = [{**c, "c": "\x04" if c["c"] == " " and 0.52 < (c["bbox"][2] - c["bbox"][0]) / span["size"] < 0.6 else c["c"]} for c in chars]
    out = []
    for c in chars:
        x0, x1 = c["bbox"][0], c["bbox"][2]; k = "=" if c["c"] == "\x04" else " " if c["c"] in " \t\u00a0\u2002\u2003\u2009\u200a\uf020" else glyphs.read(page, span["font"], c["c"], c["origin"][0], c["origin"][1], x1 - x0, span["size"], cache)
        if k == "\ufffd" and span["font"].split("+")[-1].startswith("Symbol"): k = glyphs.by_code(c["c"], (x1 - x0) / span["size"], shifted)
        if k == "\ufffd" and glyphs.ink(page, x0, c["origin"][1], x1 - x0, span["size"]) is None: continue # nothing is drawn there
        out.append((k, x0, x1))
    return out

def IS_CAMBRIA(f: str) -> bool: return "CambriaMath" in f.replace(" ", "") or f.split("+")[-1] == "Cambria"

def cambria(page) -> list[Tok]:
    """Letters set in Cambria Math, read from the glyphs that are drawn."""
    out = []
    for s in page.get_texttrace():
        if not IS_CAMBRIA(s["font"]) or abs(s["dir"][0] - 1) > 0.01 or not any(c[1] in glyphs.CAMBRIA or c[0] > 0x1d3ff for c in s["chars"]) and "Math" not in s["font"]: continue
        for u, g, o, b in s["chars"]:
            if g < 0: continue
            c = glyphs.CAMBRIA.get(g) or unicodedata.normalize("NFKC", chr(u)) if u or g in glyphs.CAMBRIA else ""
            if c: out.append(Tok(c, b[0], b[1], b[2], b[3], o[1], s["size"], g in glyphs.SLANTED, False))
    words: list[Tok] = [] # upright letters and digits set side by side are one word or number
    for t in out:
        p = words[-1] if words else None; gap = t.x0 - p.x1 if p else 99
        if p and not p.italic and not t.italic and abs(p.base - t.base) < 0.5 and abs(p.size - t.size) < 0.2 and -1 < gap < t.size * 0.6 and (p.text[-1].isalpha() and t.text.isalpha() and p.text.isascii() and t.text.isascii() or gap < t.size * 0.12 and re.fullmatch(r"[\d.]+", p.text + t.text) and (p.text + t.text).count(".") < 2):
            p.text += (" " if gap > t.size * 0.15 else "") + t.text; p.x1 = t.x1; p.y0 = min(p.y0, t.y0); p.y1 = max(p.y1, t.y1)
        else: words.append(t)
    return words

def tokens(page, clip=None) -> list[Tok]:
    toks = []; letters: dict = {}; maths = cambria(page) if any(IS_CAMBRIA(f[3]) and f[2] == "Type0" or "CambriaMath" in f[3].replace(" ", "") for f in page.get_fonts()) else []
    if maths: toks += [t for t in maths if t.text.strip() and (not clip or clip.contains(pymupdf.Point((t.x0 + t.x1) / 2, (t.y0 + t.y1) / 2)))]
    raw = page.get_text("rawdict", flags=FLAGS)["blocks"]; every = [s for b in raw for l in b.get("lines", []) for s in l["spans"]]
    for b in raw:
        for l in b.get("lines", []):
            for s in l["spans"]: s["text"] = "".join(c["c"] for c in s["chars"])
            words = "".join(s["text"] for s in l["spans"]).strip()
            if abs(l["dir"][0] - 1) > 0.01 or JUNK.search(words) and (words or not any("SymbolMT" in s["font"] for s in l["spans"])):
                continue
            for s in l["spans"]:
                f = s["font"]
                if maths and ("CambriaMath" in f.replace(" ", "") or IS_CAMBRIA(f) and (re.search(r"[\u0700-\u0dff\ufffd]", s["text"]) or any(abs(t.base - s["origin"][1]) < 1 and s["bbox"][0] - 1 < t.x0 < s["bbox"][2] - 1 for t in maths))): continue
                if any(k in f for k in SKIP_FONTS) and "\uf050" not in s["text"] or s["bbox"][1] > page.rect.height - 52 and re.fullmatch(r"\s*\d{1,3}\s*", s["text"]) or (clip and not clip.contains(pymupdf.Point((s["bbox"][0] + s["bbox"][2]) / 2, (s["bbox"][1] + s["bbox"][3]) / 2))):
                    continue
                if glyphs.IS_SYMBOL.search(f) and "Segoe" not in f:
                    _, y0, _, y1 = s["bbox"]; toks += [Tok(c, x0, y0, x1, y1, s["origin"][1], s["size"], "Italic" in f, "Bold" in f) for c, x0, x1 in by_shape(page, s, letters)]; continue
                xs = [c["origin"][0] for c in s["chars"]]
                if any(b < a - 0.5 for a, b in zip(xs, xs[1:])) or re.fullmatch(r"\s*\d+ \d+\s*", s["text"]) and any(o is not s and s["bbox"][0] < o["bbox"][0] < s["bbox"][2] and abs(o["origin"][1] - s["origin"][1]) < 1 for o in every) or not re.search(r"[A-Za-z]{3}", s["text"]) and any(b["bbox"][0] - a["bbox"][2] > 0.15 * s["size"] and a["c"] != " " != b["c"] for a, b in zip(s["chars"], s["chars"][1:])): # MathType sometimes draws a number from its last digit to its first
                    for c in sorted(s["chars"], key=lambda c: c["origin"][0]):
                        if c["c"] == " " and any(k["c"] != " " and k["bbox"][0] - 0.2 <= (c["bbox"][0] + c["bbox"][2]) / 2 < k["bbox"][2] for k in s["chars"]): continue # a space printed under a letter
                        if (t := clean(c["c"], f)): toks.append(Tok(t, c["bbox"][0], s["bbox"][1], c["bbox"][2], s["bbox"][3], c["origin"][1], s["size"], bool(s["flags"] & 2) or "Italic" in f or "Oblique" in f, bool(s["flags"] & 16) or "Bold" in f, None, "Courier" in f or "Consol" in f))
                    continue
                t = clean(s["text"], f)
                if not t:
                    continue
                x0, y0, x1, y1 = s["bbox"]
                toks.append(Tok(t, x0, y0, x1, y1, s["origin"][1], s["size"], bool(s["flags"] & 2) or "Italic" in f or "Oblique" in f, bool(s["flags"] & 16) or "Bold" in f, None, "Courier" in f or "Consol" in f))
    toks += radicals(page, clip); toks += moduli(page, toks, clip); drawn = arrows(page, toks, clip); toks += drawn
    if drawn and not letters: return vectors(toks)
    return join_brackets(toks, page) if letters else toks

def arrows(page, toks: list[Tok], clip=None) -> list[Tok]:
    """Arrows over vectors that are drawn as lines: a flat stroke with a small head at its right-hand end."""
    flat, small = [], []
    for d in page.get_drawings():
        for it in d["items"]:
            if it[0] != "l": continue
            a, b = it[1], it[2]
            if abs(a.y - b.y) < 0.4 and 5 < abs(a.x - b.x) < 45: flat.append((min(a.x, b.x), max(a.x, b.x), a.y))
            elif 1 < abs(a.x - b.x) < 6 and 0.5 < abs(a.y - b.y) < 4: small.append((a, b) if a.x > b.x else (b, a))
    out = []
    for im in page.get_image_info(): # some files paint the arrows of a whole line as one thin picture
        r = pymupdf.Rect(im["bbox"])
        if not (3 < r.height < 32 and r.width > 6): continue
        caps = sorted((t for t in toks if re.fullmatch(r"\s*[A-Z]{1,2}\s*", t.text) and r.x0 - 4 < t.x0 < r.x1 + 4 and r.y0 < t.base - t.size * 0.85 < r.y1 + 2), key=lambda t: (round(t.base), t.x0)); names: list[list[Tok]] = []
        for t in caps:
            if names and abs(names[-1][-1].base - t.base) < 1 and -1 < t.x0 - names[-1][-1].x1 < 1.5: names[-1].append(t)
            else: names.append([t])
        for g in names:
            if len("".join(t.text.strip() for t in g)) != 2: continue
            x0, x1, b, z = g[0].x0, g[-1].x1, g[0].base, g[0].size; px = page.get_pixmap(matrix=pymupdf.Matrix(4, 4), clip=pymupdf.Rect(x0, b - z * 1.35, x1, b - z * 0.76), colorspace=pymupdf.csGRAY, alpha=False); best = 0
            for row in range(px.height):
                line = px.samples[row * px.stride:row * px.stride + px.width]; best = max(best, sum(v < 150 for v in line) / max(1, px.width))
            if best > 0.5: out.append(Tok(glyphs.ARROW, x0, b - z, x1, b - z + 2, b - z, 8))
    for x0, x1, y in set(flat):
        if sum(abs(p.x - x1) < 1.5 and abs(p.y - y) < 1.2 for p, _ in small) < 2 or clip and not clip.contains(pymupdf.Point(x0 + 1, y + 6)): continue
        under = [t for t in toks if t.text.strip() and 0 < t.base - y < 16 and x0 - 4 < (t.x0 + t.x1) / 2 < x1 + 4]
        if under and re.fullmatch(r"[A-Za-z\s]{1,5}", "".join(t.text for t in sorted(under, key=lambda t: t.x0))): out.append(Tok(glyphs.ARROW, x0, y - 2, x1, y + 2, y, 8))
    return out

def moduli(page, toks: list[Tok], clip=None) -> list[Tok]:
    """Modulus bars that are drawn as pairs of short upright lines with something between them."""
    up, flat = [], []
    for d in page.get_drawings():
        for it in d["items"]:
            if it[0] != "l": continue
            a, b = it[1], it[2]
            if abs(a.x - b.x) < 0.3 and 8 < abs(a.y - b.y) < 34 and (d.get("width") or 0) < 1.2: up.append((a.x, min(a.y, b.y), max(a.y, b.y)))
            elif abs(a.y - b.y) < 0.6: flat.append((min(a.x, b.x), max(a.x, b.x), a.y))
    up = sorted(u for u in set(up) if not any(x0 - 1.5 < u[0] < x1 + 1.5 and (abs(y - u[1]) < 1.5 or abs(y - u[2]) < 1.5) for x0, x1, y in flat)); out = []; used = set()
    for i, u in enumerate(up):
        if i in used: continue
        j = next((j for j in range(i + 1, len(up)) if j not in used and abs(up[j][1] - u[1]) < 1 and abs(up[j][2] - u[2]) < 1 and 4 < up[j][0] - u[0] < 160 and any(u[0] < (t.x0 + t.x1) / 2 < up[j][0] and u[1] - 1 < t.base < u[2] + 1 and t.text.strip() for t in toks)), None)
        if j is None: continue
        used |= {i, j}; mid = (u[1] + u[2]) / 2 + 3.4; near = [t for t in toks if t.text.strip() and t.size > 9 and u[1] < t.base < u[2] + 1 and -40 < t.x0 - u[0] and t.x1 - up[j][0] < 40]; base = min((t.base for t in near), key=lambda b: abs(b - mid), default=mid)
        for x in (u[0], up[j][0]):
            if not clip or clip.contains(pymupdf.Point(x, mid)): out.append(Tok("|", x - 1, u[1], x + 1, u[2], base, 12))
    return out

def radicals(page, clip=None) -> list[Tok]:
    """Root signs that are drawn as lines: a long stroke up to the left end of a bar."""
    flat, up = [], []
    for d in page.get_drawings():
        for it in d["items"]:
            if it[0] != "l": continue
            a, b = it[1], it[2]
            if abs(a.y - b.y) < 0.6 and 3 < abs(a.x - b.x) < 330: flat.append((min(a.x, b.x), max(a.x, b.x), (a.y + b.y) / 2))
            elif abs(a.y - b.y) > 5:
                t, l = (a, b) if a.y < b.y else (b, a)
                if 0.7 < t.x - l.x < 0.75 * (l.y - t.y): up.append((t, l))
    out = []
    for x0, x1, y in flat:
        k = next(((t, l) for t, l in up if abs(t.x - x0) < 1.6 and abs(t.y - y) < 1.6), None)
        if k and not (clip and not clip.contains(k[1])) and not any(abs(o.x1 - x0) < 1 and abs(o.y0 - y) < 1 for o in out): out.append(Tok("√", k[1].x - 2, y, x0, k[1].y, k[1].y - 1.5, 12))
    return out

STACKS = {"⎛⎜⎝": "(", "⎞⎟⎠": ")", "⎡⎢⎣": "[", "⎤⎥⎦": "]", "⎧⎪⎨⎩": "{", "⎫⎪⎬⎭": "}", "⌠⎮⌡": "∫"}
ENDS = {"(": "⎛⎝", ")": "⎞⎠", "[": "⎡⎣", "]": "⎤⎦", "{": "⎧⎩", "}": "⎫⎭", "∫": "⌠⌡"}

def vectors(toks: list[Tok]) -> list[Tok]:
    """An arrow drawn over letters, as in the vector from P to Q, becomes one vector."""
    for t in toks: # an ordinary arrow printed right over two capital letters
        if t.text.strip() in ("→", "⟶") and (u := [k for k in toks if k is not t and k.text.strip() and 3 < k.base - t.base < 15 and min(k.x1, t.x1) - max(k.x0, t.x0) > 2]) and re.fullmatch(r"[A-Z]{2}", "".join(k.text.strip() for k in sorted(u, key=lambda k: k.x0))): t.text = glyphs.ARROW; t.size = 8
    arrow = sorted((t for t in toks if t.text == glyphs.ARROW), key=lambda t: (round(t.base), t.x0)); rest = [t for t in toks if t.text != glyphs.ARROW]; groups: list[list[Tok]] = []
    for t in arrow:
        if groups and abs(groups[-1][-1].base - t.base) < 1 and t.x0 - groups[-1][-1].x1 < 3: groups[-1].append(t)
        else: groups.append([t])
    for g in groups:
        x0, x1 = g[0].x0, max(t.x1 for t in g); under = sorted((t for t in rest if t.text.strip() and x0 - 3 < (t.x0 + t.x1) / 2 < x1 + 3 and 0 < t.base - g[0].base < 16), key=lambda t: t.x0); name = "".join(t.text.strip() for t in under)
        if re.fullmatch(r"[A-Za-z]{1,3}", name):
            used = {id(t) for t in under}; rest = [t for t in rest if id(t) not in used]; b = under[0]; rest.append(Tok(name, b.x0, b.y0, under[-1].x1, b.y1, b.base, max(b.size, 9), True, False, f"vec({name})"))
        elif g[0].size != 8: rest.append(Tok("\ufffd", x0, g[0].y0, x1, g[0].y1, g[0].base, g[0].size))
    return rest

def join_brackets(toks: list[Tok], page) -> list[Tok]:
    """Joins the stacked pieces of a tall bracket into one bracket on the line it surrounds. Anything that doesn't fit stays unreadable, so a person checks it."""
    toks = vectors(toks); piece = set("".join(STACKS)); bits, rest = [], []
    for t in toks:
        s = t.text.strip()
        if not s or not set(s) & piece: rest.append(t); continue
        if set(s) <= piece:
            w = (t.x1 - t.x0) / max(1, len(t.text)); lead = len(t.text) - len(t.text.lstrip())
            bits += [Tok(c, t.x0 + (lead + i) * w, t.y0, t.x0 + (lead + i + 1) * w, t.y1, t.base, t.size) for i, c in enumerate(s)]
        else: rest.append(Tok("".join("\ufffd" if c in piece else c for c in t.text), t.x0, t.y0, t.x1, t.y1, t.base, t.size, t.italic, t.bold))
    stacks: list[list[Tok]] = []
    for t in sorted(bits, key=lambda t: t.base):
        k = next((g for g in stacks if abs(g[0].x0 - t.x0) < 1.6 and -0.5 < t.base - g[-1].base < t.size * 1.35 and any(t.text in f and all(b.text in f for b in g) for f in STACKS)), None)
        if k is not None: k.append(t)
        else: stacks.append([t])
    made = []
    for g in stacks:
        kind = next((v for f, v in STACKS.items() if all(b.text in f for b in g)), None); have = {b.text for b in g}
        # each piece is drawn from just above its baseline to just below it, so the stack's middle is measured from both ends
        top, low = g[0].base - g[0].size * 0.93, g[-1].base + g[-1].size * 0.29; mid = (top + low) / 2; ok = kind and set(ENDS[kind]) <= have and low - top < 62
        made.append(Tok(kind if ok else "\ufffd", g[0].x0, top, max(b.x1 for b in g), low, mid + 3.2, 12))
    flat = [b for b in bars(page)] if made else []
    for m in made: # sit on the same line as the text or fraction beside it
        near = [t for t in rest if t.text.strip() and t.size >= 9 and abs(t.base - m.base) < 4 and -2 < min(abs(t.x0 - m.x1), abs(m.x0 - t.x1)) < 60]
        if near: m.base = min(near, key=lambda t: abs(t.base - m.base)).base
    columns: list[tuple] = []
    for a in made: # two rows with no line between them are a column vector or a binomial, not a fraction
        if a.text not in "([": continue
        b = min((m for m in made if m.text in ")]" and m.x0 > a.x0 and abs(m.y0 - a.y0) < 4), key=lambda m: m.x0, default=None)
        inside = [t for t in rest if b and t.text.strip() and a.x1 - 1 < (t.x0 + t.x1) / 2 < b.x0 + 1 and a.y0 < t.base < a.y1 + 2]
        if b is not None and inside and b.x0 - a.x1 < 90 and not any(a.x0 < f.x0 and f.x1 < b.x1 + 1 and a.y0 < f.y0 < a.y1 for f in flat):
            rows: list[list[Tok]] = []
            for t in sorted(inside, key=lambda t: t.base):
                if rows and t.base - rows[-1][0].base < 5: rows[-1].append(t)
                else: rows.append([t])
            if 2 <= len(rows) <= 4 and all(9 < q[0].base - p[0].base < 24 for p, q in zip(rows, rows[1:])) and len(columns) < 40:
                used = {id(t) for t in inside}; columns.append((a, b, used, ",".join(linear(x) for x in rows), len(rows))); continue
        if b is None or not inside or (not any(abs(t.base - a.base) < 3 for t in inside) and not any(a.x0 < f.x0 and f.x1 < b.x1 + 1 and a.y0 < f.y0 < a.y1 for f in flat)): a.text = "\ufffd"
    for a, b, used, text, n in columns:
        rest = [t for t in rest if id(t) not in used]; made = [m for m in made if m is not a and m is not b]; made.append(Tok(text, a.x0, a.y0, b.x1, a.y1, (a.y0 + a.y1) / 2 + 3.2, 12, False, False, f"binom({text})" if n == 2 else f"col({text})"))
    return rest + made

def within(toks: list[Tok], r) -> list[Tok]:
    """Tokens centred inside a cell. The page is only read once."""
    return [t for t in toks if r.x0 <= (t.x0 + t.x1) / 2 <= r.x1 and r.y0 <= (t.y0 + t.y1) / 2 <= r.y1]

def is_mark(t: Tok) -> bool:
    """Marks printed under a diagram, such as (3) or [3 marks], are never one of its labels."""
    return bool(re.match(r"\s*\(\d+\)\s*$|\s*\(Total|\s*\[\d{1,2}(\s*marks?)?\]\s*$", t.text))

def is_rule(t: Tok) -> bool:
    s = re.sub(r"\s", "", t.text)
    return len(s) >= 5 and set(s) <= set("._…")

def bars(page, clip=None) -> list[pymupdf.Rect]:
    out = []; drawn = page.get_drawings(); posts = [] # vertical lines, as (x, top, bottom)
    for d in drawn:
        for it in d["items"]:
            if it[0] == "l" and abs(it[1].x - it[2].x) < 0.6 and abs(it[1].y - it[2].y) > 6: posts.append((it[1].x, min(it[1].y, it[2].y), max(it[1].y, it[2].y)))
            elif it[0] == "re" and it[1].width < 1.6 and it[1].height > 6: posts.append(((it[1].x0 + it[1].x1) / 2, it[1].y0, it[1].y1))
            elif it[0] == "re" and it[1].height > 6 and (d.get("color") is not None or not d.get("fill") or sum(d["fill"]) < 1): posts += [(it[1].x0, it[1].y0, it[1].y1), (it[1].x1, it[1].y0, it[1].y1)]
    for d in drawn:
        for it in d["items"]:
            if it[0] == "l" and abs(it[1].y - it[2].y) < 0.6:
                r = pymupdf.Rect(min(it[1].x, it[2].x), it[1].y, max(it[1].x, it[2].x), it[1].y)
            elif it[0] == "re" and it[1].height < 1.6:
                r = pymupdf.Rect(it[1].x0, (it[1].y0 + it[1].y1) / 2, it[1].x1, (it[1].y0 + it[1].y1) / 2)
            else:
                continue
            if 3 < r.width < 260 and (clip is None or clip.y0 <= r.y0 <= clip.y1) and not any(min(abs(x - r.x0), abs(x - r.x1)) < 1.8 and y0 - 1.5 < r.y0 < y1 + 1.5 for x, y0, y1 in posts): # a line that meets an upright is a table border, not a fraction bar
                out.append(r)
    return sorted(out, key=lambda r: r.width)

def linear(toks: list[Tok]) -> str:
    """A run of tokens as linear maths, with raised and lowered text as powers and subscripts."""
    toks = sorted((t for t in toks if t.text.strip() or t.maths), key=lambda t: t.x0)
    if not toks:
        return ""
    size = max((t.size for t in toks if re.search(r"\w", t.text)), default=max(t.size for t in toks)); big = [t for t in toks if t.size > size * 0.82 and re.search(r"\w", t.text)] or toks; base = sorted(t.base for t in big)[len(big) // 2]
    out, mode, buf = "", "", ""
    def flush():
        nonlocal out, buf
        if buf:
            out += f"{'^' if mode == 'u' else '_'}({buf.strip()})"
        buf = ""
    for t in toks:
        s = t.maths or (f'"{t.text.strip()}"' if WORDS.fullmatch(t.text.strip()) and not NAMES.fullmatch(t.text.strip()) else re.sub(r"\s+", "", t.text).replace("–", "−").replace("-", "−"))
        m = "" if t.maths or t.size > size * 0.82 else "u" if t.base < base - size * 0.12 else "d" if t.base > base + size * 0.08 else ""
        if m != mode:
            flush(); mode = m
        if m: buf += s
        else: out += s
    flush()
    return re.sub(r'(?<=[A-Za-z,])""(?=[A-Za-z])', " ", out) # words set one by one

WORDS = re.compile(r"(?=.*[a-z]{3})[A-Za-z][A-Za-z ,'’-]*"); NAMES = re.compile(r"(?:a?(?:sin|cos|tan)h?|arc(?:sin|cos|tan)|cosec|sec|cot|log|ln|exp|lim|max|min|mol|dm|cm|mm|kg|Pa|Hz|eff|MeV|GeV|keV)")

def fold_fractions(toks: list[Tok], rules: list[pymupdf.Rect], widest: float = 170) -> tuple[list[Tok], list[pymupdf.Rect]]:
    """Replaces a bar with text above and below by one fraction token. Works outwards from the shortest bar."""
    left = []
    for r in rules:
        if r.width > widest:
            left.append(r); continue
        root = next((t for t in toks if t.text.strip() == "√" and not t.maths and abs(r.x0 - t.x1) < 4 and t.y0 - 6 < r.y0 < t.y1 and r.y0 < t.y0 + 5), None)
        if root is not None: # the bar of a root sign, perhaps inside a fraction
            toks, _ = fold_roots(toks, [r]); continue
        inside = [t for t in toks if t.text.strip() and not is_rule(t) and t.x0 > r.x0 - 3.5 and t.x1 < r.x1 + 3.5]
        up = [t for t in inside if r.y0 - 19 < t.base < r.y0 + 0.5]; down = [t for t in inside if r.y0 + 4 < t.base < r.y0 + 19]
        if not up or not down:
            left.append(r); continue
        a, b = linear(up), linear(down)
        if not a or not b:
            left.append(r); continue
        size = max(t.size for t in up + down); used = {id(t) for t in up + down}
        toks = [t for t in toks if id(t) not in used]
        if size < 8.6: # a small raised fraction is a power, as in t to the power of a half
            x0 = min(r.x0, *(t.x0 for t in up + down)); on = None
            if on is None and (minus := next((t for t in toks if t.text.strip() in ("−", "-", "–") and t.size < 9.5 and -1 < x0 - t.x1 < 2.5 and abs(t.base - r.y0 - 2) < 3), None)) is not None: # to the power of minus a half
                on = max((t for t in toks if t is not minus and t.text.strip() and t.size > size * 1.2 and -1 < minus.x0 - t.x1 < 5 and 5.2 < t.base - r.y0 < 15), key=lambda t: t.x1, default=None)
                if on is not None: toks = [t for t in toks if t is not minus]; x0 = minus.x0; a = "−" + (a if re.fullmatch(r"\w+", a) else f"({a})")
            if on is None: on = max((t for t in toks if t.text.strip() and t.size > size * 1.2 and -1 < x0 - t.x1 < 5 and 5.2 < t.base - r.y0 < 15), key=lambda t: t.x1, default=None)
            if on is not None: toks.append(Tok(f"^({a})/({b})", x0, on.y0, max(r.x1, *(t.x1 for t in up + down)), on.y1, on.base, on.size, True, False, f"^((({a})/({b})))")); continue
        toks.append(Tok(f"({a})/({b})", min(r.x0, *(t.x0 for t in up + down)), min(t.y0 for t in up), max(r.x1, *(t.x1 for t in up + down)), max(t.y1 for t in down), r.y0 + size * 0.27, max(size, 12), True, False, f"(({a})/({b}))"))
    return toks, left

def fold_roots(toks: list[Tok], rules: list[pymupdf.Rect]) -> tuple[list[Tok], list[pymupdf.Rect]]:
    left = list(rules)
    for v in [t for t in toks if t.text.strip() == "√"]:
        r = next((r for r in left if abs(r.x0 - v.x1) < 4 and v.y0 - 6 < r.y0 < v.y1), None)
        body = [t for t in toks if t is not v and r and r.x0 - 2 < (t.x0 + t.x1) / 2 < r.x1 + 2 and r.y0 < t.base < r.y0 + 24]
        if not body:
            continue
        left.remove(r); used = {id(t) for t in body} | {id(v)}; toks = [t for t in toks if id(t) not in used]
        toks.append(Tok(f"√({linear(body)})", v.x0, r.y0, r.x1, max(t.y1 for t in body), max(t.base for t in body if t.size > 8) if any(t.size > 8 for t in body) else body[0].base, 12, True, False, f"sqrt({linear(body)})"))
    return toks, left

def small_below(toks: list[Tok]) -> float:
    """Text under this size is a power or subscript. It depends on the page: AQA prints powers at 8.5 point beside 11 point text."""
    c: dict[float, int] = {}
    for t in toks:
        if not t.maths: c[round(t.size, 1)] = c.get(round(t.size, 1), 0) + len(t.text.strip())
    return min(0.8 * max(c, key=lambda k: (c[k], k)), 8.9) if any(c.values()) else 8.5

def fold_nuclides(toks: list[Tok]) -> list[Tok]:
    """Mass and atomic numbers stacked in front of a symbol, as in uranium-235, become one raised and lowered pair."""
    out = list(toks); i = 0
    while i < len(out) - 2:
        a, b, c = out[i], out[i + 1], out[i + 2]; prev = out[i - 1] if i else None
        if not any(t.maths for t in (a, b, c)) and max(a.size, b.size) < c.size * 0.82 and abs(a.base - b.base) > 4 and min(a.x1, b.x1) > max(a.x0, b.x0) and re.match(r"[A-Za-zα-ω]", c.text) and -2 < c.x0 - max(a.x1, b.x1) < 2.5 and (prev is None or prev.text.endswith(" ") or min(a.x0, b.x0) - prev.x1 > c.size * 0.2):
            up, low = (a, b) if a.base < b.base else (b, a); u, d = (re.sub(r"\s", "", t.text).replace("–", "−") for t in (up, low))
            if all(ord(k) in SUP for k in u) and all(ord(k) in SUB for k in d): out[i:i + 3] = [Tok(u.translate(SUP) + d.translate(SUB) + c.text, min(a.x0, b.x0), c.y0, c.x1, c.y1, c.base, c.size, False, c.bold)]
        i += 1
    return out

def limits(toks: list[Tok]) -> list[Tok]:
    """Integral signs, sums and tall brackets take the small numbers printed above and below them, and signs beside a tall fraction sit on its line."""
    toks = [Tok(**vars(t)) for t in toks]; ink = [t for t in toks if t.text.strip()]
    for v in [t for t in ink if t.text.strip() in ("∫", "∑", "Σ", "]", ")", "|") and not t.maths]:
        s = v.text.strip(); big = s in "∫∑Σ"; near = min((t for t in ink if t is not v and (t.maths or t.size > 9.2) and (-2 < t.x0 - v.x1 < 26 if big else -26 < t.x1 - v.x0 < 2) and abs(t.base - v.base) < 15 and t.text.strip() not in "∫∑Σ"), key=lambda t: abs(t.x0 - v.x1 if big else t.x1 - v.x0) + 0.3 * abs(t.base - v.base), default=None)
        if big and near: v.base = near.base
        base = near.base if near else v.base; found = {}
        for way in "ud":
            c = sorted((t for t in ink if t.size < 9.2 and not t.maths and v.x0 - (4 if big else -1) <= t.x0 < v.x1 + (12 if big else 7) and ((base - 34 < t.base < base - 8) if way == "u" else (base + 5 < t.base < base + 30))), key=lambda t: t.x0)
            if c:
                run = [c[0]]
                for t in sorted((t for t in ink if t.size < 9.2 and not t.maths and abs(t.base - c[0].base) < 2.5 and t.x0 > c[0].x0), key=lambda t: t.x0):
                    if -1 < t.x0 - run[-1].x1 < 3: run.append(t)
                found[way] = run
        if not found or not big and s == "|" and "d" not in found: continue
        used = {id(t) for r in found.values() for t in r}; toks = [t for t in toks if id(t) not in used]; ink = [t for t in ink if id(t) not in used]
        v.maths = s + "".join(f"{k}({linear(found[w])})" for w, k in (("d", "_"), ("u", "^")) if w in found); v.base = base if big else v.base; v.x1 = max([v.x1] + [t.x1 for r in found.values() for t in r]); v.size = max(v.size, 10)
    loose = re.compile(r"[=+−–\-×÷<>≤≥≠≈⇒→()\[\]{},.±∴\s]+")
    for t in [t for t in ink if t.size > 9 and not t.maths and loose.fullmatch(t.text)]:
        if any(o is not t and abs(o.base - t.base) < 2.6 and (o.maths or not loose.fullmatch(o.text)) and max(o.x0 - t.x1, t.x0 - o.x1) < 60 for o in ink): continue
        side = [o for o in ink if o is not t and (o.maths or o.size > 9 and not loose.fullmatch(o.text)) and 2.6 <= abs(o.base - t.base) < 9 and max(o.x0 - t.x1, t.x0 - o.x1) < 14]
        if side: t.base = min(side, key=lambda o: (abs(o.base - t.base), max(o.x0 - t.x1, t.x0 - o.x1))).base
    for t in [t for t in ink if not t.maths and re.fullmatch(r"\s*(?:sin|cos|tan|ln|log|cot|sec|cosec)\s*", t.text)]: # function names set a little high or low
        side = [o for o in ink if o is not t and (o.maths or o.size > 9) and max(o.x0 - t.x1, t.x0 - o.x1) < 9 and abs(o.base - t.base) < 6]
        if side and all(abs(o.base - t.base) >= 2.6 for o in side): t.base = min(side, key=lambda o: abs(o.base - t.base)).base
    return toks

def lines_of(toks: list[Tok], page: int) -> list[Line]:
    toks = limits([t for t in toks if not is_rule(t)]); lim = small_below(toks)
    body = sorted((t for t in toks if t.size >= lim or t.maths), key=lambda t: (not t.text.strip(), t.base, t.x0)); rows: list[list[Tok]] = []
    for t in body:
        for r in rows[-4:] if t.text.strip() else rows:
            if abs(r[0].base - t.base) < 2.6:
                r.append(t); break
        else:
            if t.text.strip() or t.maths: rows.append([t]) # a lone space must not start a line and capture a power
    for t in (t for t in toks if t.size < lim and not t.maths): # raised and lowered text joins the nearest line it touches
        best = min(rows, key=lambda r: abs(r[0].base - t.base) + min(max(0, t.x0 - k.x1, k.x0 - t.x1) for k in r) * 0.6, default=None)
        if best and abs(best[0].base - t.base) < 9 and min(max(0, t.x0 - k.x1, k.x0 - t.x1) for k in best) < 6:
            best.append(t)
        else:
            rows.append([t])
    out = []
    for r in rows:
        r.sort(key=lambda t: t.x0); r = fold_nuclides(r)
        groups = [r]
        k = next((i for i, t in enumerate(r) if i and t.x0 > 440 and re.fullmatch(r"\s*(\(\d{1,2}\)|\[\d{1,2} marks?\])\s*", t.text)), None)
        if k: groups = [r[:k], r[k:]] # a mark printed at the right-hand end of a line of text
        for r in groups:
            spaced = [] # separately placed words need a space between them
            for t in r:
                if spaced and t.x0 - spaced[-1].x1 > t.size * 0.22 and not spaced[-1].text.endswith(" ") and not t.text.startswith(" "): spaced.append(Tok(" ", spaced[-1].x1, t.y0, t.x0, t.y1, spaced[-1].base, spaced[-1].size))
                spaced.append(t)
            r = spaced; ink = [t for t in r if t.text.strip()]
            if ink: out.append(Line(r, page, min(t.y0 for t in ink), max(t.y1 for t in ink), ink[0].base, ink[0].x0, max(t.x1 for t in ink)))
    return sorted(out, key=lambda l: l.base)

def rich(line: Line, skip: int = 0) -> str:
    """The line as app text: plain words, with $maths$ where symbols need typesetting. `skip` drops leading characters."""
    toks = [t for t in line.toks]; top = max((t.size for t in toks if not t.maths and re.search(r"\w", t.text)), default=max((t.size for t in toks if not t.maths), default=12)); main = [t for t in toks if t.size >= top * 0.82 and not t.maths and re.search(r"\w", t.text)] or [t for t in toks if t.size >= top * 0.82 and not t.maths] or toks; size = max(t.size for t in main); base = main[0].base
    parts: list[list] = [] # kind, text: w words, o operator or number, m maths
    mixed = any(not t.bold and re.search(r"[A-Za-z]{3}", t.text) for t in toks) or not any(re.search(r"[A-Za-z]{3}", t.text) for t in toks) # not a line that is all in bold
    toks = [Tok(p, t.x0 if i == 0 else t.x1, t.y0, t.x1, t.y1, t.base, t.size, t.italic, t.bold, t.maths, t.mono) for t in toks for i, p in enumerate([t.text] if t.maths or t.mono else re.split(r"(?<=\S)( {5,})(?=\S|$)", t.text)) if p] # a wide gap typed as spaces
    toks = [Tok("\u2003", t.x0, t.y0, t.x1, t.y1, t.base, t.size) if re.fullmatch(r" {5,}", t.text) and t is not toks[0] and t is not toks[-1] else t for t in toks]
    prev = ink = None
    for at, t in enumerate(toks):
        s = t.text
        if skip and not t.maths:
            n = min(skip, len(s)); skip -= n; s = s[n:]
            if not s: continue
        if prev is not None and t.x0 - prev.x1 > size * 0.22 and parts and not parts[-1][1].endswith(" ") and not s.startswith(" "):
            parts.append(["o", " "])
        prev = t
        if s.strip() or t.maths:
            if ink is not None and t.x0 - ink.x1 > size * 1.4 and parts and any(re.search(r"[A-Za-z0-9=)]", p[1]) for p in parts) and (re.search(r"[<>≤≥≠∈]", "".join(k.text for k in toks[at:at + 9])) or t.maths or ink.maths): parts.append(["w", "\u2003"]) # a condition set apart from its formula
            ink = t
        small = t.size < size * 0.82 and not t.maths; shift = "u" if small and t.base < base - size * 0.12 else "d" if small and t.base > base + size * 0.06 else ""
        if t.maths and t.maths[0] == "^" and parts and parts[-1][0] != "m" and parts[-1][1].strip():
            before = parts[-1]; b = before[1].rstrip(); before[1] = b[:-1]; parts += [["m", b[-1]], ["m", t.maths]]
        elif t.maths: parts.append(["m", t.maths])
        elif shift and s.strip():
            v = s.strip().replace("–", "−").replace("-", "−"); before = parts[-1] if parts else None
            table = SUP if shift == "u" else SUB
            if before and before[0] != "m" and all(ord(c) in table for c in v) and not (len(before[1]) == 1 and before[1] in ("xyztfre)" if shift == "u" else "xyztfre")):
                before[1] = before[1].rstrip() + v.translate(table)
            else:
                if before and before[0] != "m" and before[1].strip(): # take the last symbol as the base
                    b = before[1].rstrip(); k = b[-1]; before[1] = b[:-1]; parts.append(["m", k])
                parts.append(["m", f"{'^' if shift == 'u' else '_'}({v})"])
        elif t.bold and mixed and re.fullmatch(r"\s*[a-ik-npqrsuvwj]\s*", s): # a vector, such as i or v
            if s != s.lstrip(): parts.append(["o", " "])
            parts.append(["m", f"bold({s.strip()})"])
            if s != s.rstrip(): parts.append(["o", " "])
        elif t.italic and re.fullmatch(r"\s*[A-Za-zα-ωΑ-Ω]{1,2}\s*", s) and (parts and re.search(r"[\d=+\-−×/(^)]\s*$", parts[-1][1]) or s.strip() not in ("or", "in", "is", "of", "to", "a.", "as", "at", "an", "if", "it", "on", "by", "be", "no", "so", "do", "we")):
            lead, tail = s[:len(s) - len(s.lstrip())], s[len(s.rstrip()):]
            if lead: parts.append(["o", " "])
            parts.append(["m", s.strip()])
            if tail: parts.append(["o", " "])
        elif s and all(c in OPS or c.isdigit() for c in s): parts.append(["o", s])
        elif t.bold and mixed and re.fullmatch(r"\s*[A-Za-z][A-Za-z ’'-]+\s*", s) and re.search("[A-Za-z]{2}", s): parts.append(["w", s[:len(s) - len(s.lstrip())] + "\ue000" + s.strip() + "\ue001" + s[len(s.rstrip()):]]) # a word in bold, such as not
        else: parts.append(["w", s])
    out, i = "", 0
    while i < len(parts):
        if parts[i][0] != "m":
            out += parts[i][1].replace("$", "").replace("*", "\\*"); i += 1; continue
        j = i; last = i
        while j < len(parts) and parts[j][0] != "w":
            if parts[j][0] == "m": last = j
            j += 1
        # pull in a number or bracketed expression that follows an operator, such as "= 3.2"
        tail = "".join(p[1] for p in parts[last + 1:j]); m = re.match(r"^(\s*[=<>≤≥≠≈+\-−–×/]\s*[\d.()+\-−–×/ ]*[\d)])(?=[\s.,;:]|$)", tail)
        body = "".join(p[1] for p in parts[i:last + 1]); extra = m[1] if m else ""
        head = re.search(r"(?:^|(?<=\s))((?:[\d.]+|\()+)$", out) # a coefficient or open bracket written just before
        if head and (body.count(")") > body.count("(") or head[1][-1].isdigit()): out = out[:head.start(1)]; body = head[1] + body
        body = re.sub(r'"[^"]*"|\s+', lambda m: m[0] if m[0][0] == '"' else "", body + extra).replace("–", "−")
        k = body.count(")") - body.count("(")
        if k > 0 and body.endswith(")" * k): body = body[:-k]; extra_close = ")" * k
        else: extra_close = ""
        out += f"${body}${extra_close}" + tail[len(m[1]) if m else 0:].replace("–", "−") if body else ""
        i = j
    out = re.sub("\ue001( ?)\ue000", r"\1", out).replace("\ue000", "**").replace("\ue001", "**")
    return joined(re.sub(r" *\u2003 *", "\u2003", re.sub(r"[^\S\u2003]+", " ", out)).replace(" .", ".").replace(" ,", ",").strip())

LOWER = str.maketrans("₀₁₂₃₄₅₆₇₈₉₊₋⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻", "0123456789+−0123456789+−")
def joined(s: str) -> str:
    """Powers and subscripts set letter by letter become one."""
    for _ in range(5): s = re.sub(r"([\^_])\(([^()]{1,14})\)\1\(([^()]{1,14})\)", r"\1(\2\3)", s)
    s = re.sub(r"([\^_])\(([^()]{1,14})\)\$([₀-₉₊₋]+|[⁰¹²³⁴-⁹⁺⁻]+)", lambda m: f"{m[1]}({m[2]}{m[3].translate(LOWER)})$" if (m[1] == "_") == (m[3][0] in "₀₁₂₃₄₅₆₇₈₉₊₋") else m[0], s) # $x_(n)$₊₁
    s = re.sub(r"([A-Za-z0-9)])\$?([⁰¹²³⁴-⁹⁻]+)\$?\^\(", lambda m: ("" if s[:m.start()].count("$") % 2 else "$") + m[1] + "^(" + m[2].translate(LOWER), s) # 4³$^(p)$
    return re.sub(r"\$([^$]*)\$", lambda m: "$" + apart(m[1]) + "$", s)

def apart(s: str) -> str:
    """Two statements with a comma between them, as in y = 2x + k, k ≠ 1, are set as two."""
    d = 0; out = ""
    for i, c in enumerate(s):
        d += (c in "([{") - (c in ")]}"); out += "$, $" if c == "," and d == 0 and 0 < i < len(s) - 1 else c
    return out

def mark_boxes(page, toks) -> list[pymupdf.Rect]:
    """The small box at the bottom right where an examiner writes the marks for a question."""
    out = []
    for t in toks:
        if t.x0 > 440 and re.fullmatch(r"\s*\d{1,2}\s*", t.text):
            c = pymupdf.Point((t.x0 + t.x1) / 2, (t.y0 + t.y1) / 2); near = [d["rect"] for d in page.get_drawings() if d["rect"].width < 46 and d["rect"].height < 56 and abs((d["rect"].x0 + d["rect"].x1) / 2 - c.x) < 24 and -44 < (d["rect"].y0 + d["rect"].y1) / 2 - c.y < 14]
            if near:
                u = pymupdf.Rect(near[0])
                for r in near: u |= r
                if 14 < u.width < 50 and 22 < u.height < 60 and u.contains(c): out.append(pymupdf.Rect(u.x0 - 2, u.y0 - 2, u.x1 + 2, u.y1 + 2))
    return out

def figure_boxes(page, rules, toks, margin: float = 0, skip=()) -> list[pymupdf.Rect]:
    """Groups nearby drawings and images into whole figures."""
    W = page.rect.width; keep = []
    for d in page.get_drawings():
        r = d["rect"]
        if r.x1 < margin or any(m.x0 <= r.x0 and r.x1 <= m.x1 and m.y0 <= r.y0 and r.y1 <= m.y1 for m in skip): continue
        if r.width > W * 0.93 or r.height > 640 or r.width * r.height > 0.5 * W * page.rect.height or r.y0 > 795 or r.y1 < 30 or r.x0 > 562 or r.x1 < 34 or (r.width < 0.1 and r.height < 0.1):
            continue
        if d.get("fill") == (1.0, 1.0, 1.0) and not d.get("color"):
            continue
        if r.height < 1.6 and (r.width > 430 or any(abs(r.y0 - b.y0) < 1.2 and abs(r.x0 - b.x0) < 2 for b in rules if b.width < 0)):
            continue
        keep.append(pymupdf.Rect(r.x0 - 0.5, r.y0 - 0.5, r.x1 + 0.5, r.y1 + 0.5))
    for im in page.get_image_info():
        r = pymupdf.Rect(im["bbox"]) & page.rect
        if r.width > 12 and r.height > 12 and r.width < W * 0.93 and r.y0 < 795 and r.x0 < 562 and r.x1 > 34:
            keep.append(r)
    if len(keep) > 4000:
        u = keep[0]
        for r in keep: u = u | r
        return [u]
    groups: list[pymupdf.Rect] = []
    for r in sorted(keep, key=lambda r: (r.y0, r.x0)):
        g = pymupdf.Rect(r.x0 - 9, r.y0 - 9, r.x1 + 9, r.y1 + 9)
        while True:
            hit = next((k for k in groups if k.intersects(g)), None)
            if hit is None: break
            groups.remove(hit); g = g | hit
        groups.append(g)
    return [pymupdf.Rect(g.x0 + 9, g.y0 + 9, g.x1 - 9, g.y1 - 9) for g in groups]

def answer_space(b, drawn, pictures, toks) -> bool:
    """Ruled lines to write on and the small box for a page's marks. The app has its own answer boxes."""
    if any(b.intersects(p) for p in pictures): return False
    if any(r.height > 1.6 and not (r.x0 > 440 and r.width < 46 and r.height < 56) for r in drawn if b.contains(pymupdf.Point((r.x0 + r.x1) / 2, (r.y0 + r.y1) / 2))): return False
    zone = pymupdf.Rect(b.x0 - 34, b.y0 - 15, b.x1 + 34, b.y1 + 17)
    return not any(t.text.strip() and not is_rule(t) and not (t.x0 > 440 and re.fullmatch(r"\s*\d{1,2}\s*", t.text)) and zone.contains(pymupdf.Point((t.x0 + t.x1) / 2, (t.y0 + t.y1) / 2)) for t in toks if t.x1 - t.x0 < 120)

def table_rows(every: list[Tok], rules, tab) -> list[list[str]] | None:
    rows = []
    for row in tab.rows:
        cells = []
        for c in row.cells:
            if c is None:
                return None # merged cells are kept as a figure
            r = pymupdf.Rect(c); t, _ = fold_fractions(within(every, r), [b for b in rules if r.contains(pymupdf.Point(b.x0 + 2, b.y0)) and b.width < r.width * 0.9])
            cells.append(" ".join(rich(l) for l in lines_of(t, 0)))
        rows.append(cells)
    return rows

def margin_numbers(page, margin: float) -> list[tuple[float, str, str | None]]:
    """AQA question numbers, read from the digits in the left margin rather than from the boxes around them."""
    rows: dict[int, list] = {}
    for w in page.get_text("words"):
        if w[2] < margin and 45 < w[1] < page.rect.height - 60 and re.fullmatch(r"[\d.]+", w[4]): rows.setdefault(next((k for k in rows if abs(k - w[3]) < 5), round(w[3])), []).append(w)
    out = []
    for y, ws in rows.items():
        s = "".join(w[4] for w in sorted(ws)); m = re.fullmatch(r"(\d\d)(?:\.?(\d{1,2}))?", s)
        if m: out.append((min(w[1] for w in ws), m[1], m[2]))
    return sorted(out)

def read_page(page, number: int, left: float = 58.0, margin: float = 0) -> PageLayout:
    flags: set[str] = set(); every = toks = [t for t in tokens(page) if t.x1 > margin or not re.fullmatch(r"[\d.\s]+", t.text)]; lines = rules = bars(page); wide = [b for b in figure_boxes(page, rules, toks, margin) if b.width > 60 and b.height > 60]
    toks, rules = fold_fractions(toks, [r for r in rules if not any(r.width < b.width * 0.8 and b.contains(pymupdf.Point((r.x0 + r.x1) / 2, r.y0)) for b in wide)]) # a line in a drawing is not a fraction bar
    toks, rules = fold_roots(toks, rules)
    totals = mark_boxes(page, toks) if margin else []; toks = [t for t in toks if not any(m.contains(pymupdf.Point((t.x0 + t.x1) / 2, (t.y0 + t.y1) / 2)) for m in totals)]
    boxes = figure_boxes(page, rules, toks, margin, totals); items: list = []; used: set[int] = set(); drawn = [d["rect"] for d in page.get_drawings()]; pictures = [pymupdf.Rect(i["bbox"]) for i in page.get_image_info()]
    for b in boxes:
        if b.width < 26 or b.height < 14: # stray underlines and single marks
            continue
        if answer_space(b, drawn, pictures, toks): continue
        try: tabs = [t for t in page.find_tables(use_layout=False, clip=pymupdf.Rect(b.x0 - 3, b.y0 - 3, b.x1 + 3, b.y1 + 3)).tables if t.row_count > 1 and t.col_count > 1 and pymupdf.Rect(t.bbox).get_area() > b.get_area() * 0.75] if b.width > 80 else []
        except Exception: tabs = []
        rows = table_rows(every, lines, tabs[0]) if tabs and tabs[0].row_count * tabs[0].col_count <= 240 else None # graph paper stays a picture
        if rows and sum(1 for r in rows for c in r if c) >= len(rows):
            items.append(Table(b, number, rows)); used |= {id(t) for t in toks if b.contains(pymupdf.Point((t.x0 + t.x1) / 2, (t.y0 + t.y1) / 2))}; continue
        zone = pymupdf.Rect(b.x0 - 34, b.y0 - 15, b.x1 + 34, b.y1 + 17); labels = []
        for t in toks:
            if id(t) in used or not t.text.strip() or t.maths and not b.contains(pymupdf.Point(t.x0, t.base)): continue
            mid = pymupdf.Point((t.x0 + t.x1) / 2, (t.y0 + t.y1) / 2); inside = b.contains(mid)
            if inside or zone.contains(mid) and t.x1 - t.x0 < 120 and t.x0 > left + 34 and not is_mark(t) and not any(k is not t and abs(k.base - t.base) < 2 and k.x0 < left + 34 and k.x1 > t.x0 - 60 and k.text.strip() for k in toks) and (t.italic or not re.match(r"^\s*[A-D]\s*$", t.text)):
                labels.append(t); used.add(id(t))
        rect = pymupdf.Rect(b)
        for t in labels: rect |= pymupdf.Rect(t.x0, t.y0, t.x1, t.y1)
        for t in toks: # anything already inside the picture must not appear again as text
            if id(t) not in used and t.x1 - t.x0 < 140 and rect.contains(pymupdf.Point((t.x0 + t.x1) / 2, (t.y0 + t.y1) / 2)) and not is_mark(t) and (t.italic or not re.fullmatch(r"\s*[A-D]\s*", t.text)): labels.append(t); used.add(id(t)); rect |= pymupdf.Rect(t.x0, t.y0, t.x1, t.y1)
        items.append(Figure(rect & page.rect, number, labels))
    items += lines_of([t for t in toks if id(t) not in used], number)
    if any("\ufffd" in t.text for t in toks): flags.add("unknown symbol")
    big = [b for b in boxes if b.width >= 26 and b.height >= 14]
    for d in page.get_drawings(): # tall brackets drawn as curves can't be read as text
        r = d["rect"]
        if 1.5 < r.width < 11 and 15 < r.height < 70 and any(i[0] == "c" for i in d["items"]) and r.x0 > margin and not any(b.contains(r) for b in big): flags.add("tall brackets")
    items.sort(key=lambda i: (i.base - 9 if isinstance(i, Line) else i.rect.y0, i.x0 if isinstance(i, Line) else i.rect.x0))
    items = whole(items, left, sideways(page)); centre_letters(items)
    for f in items: # part of a sentence or formula that was drawn, such as a root sign, can't be read as text
        if isinstance(f, Figure) and f.rect.height < 62 and any(isinstance(l, Line) and f.rect.y0 < l.base - 2 < f.rect.y1 and -45 < max(f.rect.x0 - l.x1, l.x0 - f.rect.x1) < 40 and not re.fullmatch(r"[A-D]", l.plain) for l in items): flags.add("formula as picture")
    return PageLayout(items, flags)

def sideways(page) -> list[pymupdf.Rect]:
    """Text printed up the side of a graph."""
    return [pymupdf.Rect(l["bbox"]) for b in page.get_text("dict")["blocks"] for l in b.get("lines", []) if abs(l["dir"][0]) < 0.1 and (s := "".join(k["text"] for k in l["spans"]).strip()) and not JUNK.search(s) and not re.search(r"WRITE|AREA|Leave|margin", s, re.I)]

def whole(items: list, left: float, turned: list = ()) -> list:
    """Labels a little way outside a drawing, such as the names of its axes, belong to it. So do two drawings with nothing between them."""
    letter = lambda l: isinstance(l, Line) and re.fullmatch(r"[A-D]( [A-D]){0,3}", l.plain) and (next(t for t in l.toks if t.text.strip()).bold or " " in l.plain or l.x0 < left + 40)
    label = lambda l: isinstance(l, Line) and len(l.plain) < 40 and not letter(l) and not re.search(r"[.?:;,=]$|=|\bFig(ure|\.)|\bTable\b|^\((?!\d*\w?\)/)|\bmarks?\b|^[•●]", l.plain) and not (l.x0 < left + 10 and re.match(r"\W*\d{1,2}(?![.\d])", l.plain) and (l.toks[0].bold or len(l.plain) > 4)) and not any(is_mark(t) or t.mono for t in l.toks)
    grown = True
    while grown:
        grown = False
        for f in [f for f in items if isinstance(f, Figure) and f.rect.width > 30 and f.rect.height > 25]:
            r = f.rect
            for l in [l for l in items if label(l)]:
                x, y = (l.x0 + l.x1) / 2, (l.y0 + l.y1) / 2; up = max(r.y0 - y, y - r.y1); side = max(r.x0 - l.x1, l.x0 - r.x1)
                if l.x0 <= left + 40 and not (up < 16 and re.fullmatch(r"[\d.,–− -]+", l.plain) or up < 28 and re.fullmatch(r"\S.{0,24} ?/ ?\S.{0,9}", l.plain)) and not (up < -6 and len(l.plain) < 32 and (r.height > 80 or not re.search(r"[a-z]{3,} [a-z]{2,} [a-z]{2,}", l.plain))): continue
                near = up < 16 and side < 46 and re.fullmatch(r"[\d.,–− -]+", l.plain) or up < 0 and side < 46 or up < 28 and side < 0 and (l.x0 > left + 40 or "/" in l.plain) and r.x0 - 12 < x < r.x1 + 12
                if not near or any(k is not l and isinstance(k, Line) and not label(k) and abs(k.base - l.base) < 3 for k in items): continue
                u = r | pymupdf.Rect(l.x0, l.y0, l.x1, l.y1)
                if any(isinstance(k, Line) and not label(k) and u.contains(pymupdf.Point((k.x0 + k.x1) / 2, (k.y0 + k.y1) / 2)) for k in items): continue
                f.rect = r = u; f.labels += l.toks; items = [k for k in items if k is not l]; grown = True
        figs = [f for f in items if isinstance(f, Figure)]
        for t in turned:
            f = min((f for f in figs if f.rect.width > 60 and f.rect.height > 45 and f.rect.y0 - 12 < (t.y0 + t.y1) / 2 < f.rect.y1 + 12 and max(f.rect.x0 - t.x1, t.x0 - f.rect.x1) < 40), key=lambda f: max(f.rect.x0 - t.x1, t.x0 - f.rect.x1), default=None)
            if f and not f.rect.contains(t): f.rect = f.rect | t; grown = True
        for a in figs:
            for b in figs:
                if a is b or not a in items or not b in items: continue
                gap = max(b.rect.y0 - a.rect.y1, a.rect.y0 - b.rect.y1); side = max(b.rect.x0 - a.rect.x1, a.rect.x0 - b.rect.x1); u = a.rect | b.rect
                if max(gap, 0) > 40 or max(side, 0) > 60 or gap > 0 and side > 0: continue
                if any(k is not a and k is not b and (letter(k) and u.y0 - 30 < k.base < u.y1 + 30 or u.y0 < (k.base - 3 if isinstance(k, Line) else (k.rect.y0 + k.rect.y1) / 2) < u.y1 and (not isinstance(k, Line) or gap > -5 or u.contains(pymupdf.Point((k.x0 + k.x1) / 2, (k.y0 + k.y1) / 2)))) for k in items): continue
                a.rect = u; a.labels += b.labels; items = [k for k in items if k is not b]; grown = True
    for f in items: # wording beside a drawing must not show in its picture
        if isinstance(f, Figure): f.mask = [m for l in items if isinstance(l, Line) for s in [max(t.size for t in l.toks)] for m in [pymupdf.Rect(l.x0 - 1, l.base - s * 0.8, l.x1 + 1, l.base + s * 0.28)] if m.intersects(f.rect + (-5, -5, 5, 5))]
    return items

def centre_letters(items: list):
    """An option letter can be centred beside two lines of text. The line just above it belongs to that letter, not to the option before."""
    for i in range(1, len(items)):
        a, b = items[i - 1], items[i]
        if isinstance(a, Line) and isinstance(b, Line) and re.fullmatch(r"[A-D]", b.plain) and 2 < b.base - a.base < 10 and a.x0 > b.x1: items[i - 1], items[i] = b, a

def crop(doc, f: Figure, pad: float = 5) -> bytes:
    r = pymupdf.Rect(f.rect.x0 - pad, f.rect.y0 - pad, f.rect.x1 + pad, f.rect.y1 + pad)
    px = doc[f.page].get_pixmap(matrix=pymupdf.Matrix(2.6, 2.6), clip=r, alpha=False)
    for m in f.mask:
        if not (box := (m * pymupdf.Matrix(2.6, 2.6)).irect & px.irect).is_empty: px.set_rect(box, (255,) * px.n)
    return px.tobytes("png")
