"""Reads symbols by their drawn shape. Exam PDFs store the same symbol under different codes (a minus sign can be saved as "3"), so the code can't be trusted.
Each symbol is compared with the standard Symbol font built into PyMuPDF. Fonts drawn differently use a table checked against the printed pages."""
from __future__ import annotations
import math, re
from functools import lru_cache
import pymupdf

IS_SYMBOL = re.compile(r"Symbol|Euclid|MT-?Extra")
# Tall brackets are built from stacked pieces. layout.join_brackets turns each stack into one bracket.
PIECES = {0xE6 + i: c for i, c in enumerate("⎛⎜⎝⎡⎢⎣⎧⎨⎩⎪")} | {0xF3 + i: c for i, c in enumerate("⌠⎮⌡⎞⎟⎠⎤⎥⎦⎫⎬⎭")}
PRIVATE = {0xF8EB + i: c for i, c in enumerate("⎛⎜⎝⎡⎢⎣⎧⎨⎩⎪⎮⎞⎟⎠⎤⎥⎦⎫⎬⎭")}
# Adobe Symbol encoding
NAMES = {i + 0x21: c for i, c in enumerate("!∀#∃%&∋()∗+,−./0123456789:;<=>?≅ΑΒΧΔΕΦΓΗΙϑΚΛΜΝΟΠΘΡΣΤΥςΩΞΨΖ[∴]⊥_")} | {i + 0x61: c for i, c in enumerate("αβχδεφγηιϕκλμνοπθρστυϖωξψζ{|}∼")} | {
    0xA2: "′", 0xA3: "≤", 0xA4: "/", 0xA5: "∞", 0xAB: "↔", 0xAC: "←", 0xAD: "↑", 0xAE: "→", 0xAF: "↓", 0xB0: "°", 0xB1: "±", 0xB2: "″", 0xB3: "≥", 0xB4: "×", 0xB5: "∝", 0xB6: "∂", 0xB7: "•", 0xB8: "÷", 0xB9: "≠", 0xBA: "≡", 0xBB: "≈", 0xBC: "…",
    0xC4: "⊗", 0xC5: "⊕", 0xC6: "∅", 0xC7: "∩", 0xC8: "∪", 0xC9: "⊃", 0xCA: "⊇", 0xCB: "⊄", 0xCC: "⊂", 0xCD: "⊆", 0xCE: "∈", 0xCF: "∉", 0xD0: "∠", 0xD1: "∇", 0xD5: "∏", 0xD6: "√", 0xD7: "·", 0xD8: "¬", 0xD9: "∧", 0xDA: "∨", 0xDB: "⇔", 0xDC: "⇐", 0xDD: "⇑", 0xDE: "⇒", 0xDF: "⇓", 0xE1: "⟨", 0xE5: "∑", 0xF1: "⟩", 0xF2: "∫"} | PIECES
SAME = {"Α": "A", "Β": "B", "Ε": "E", "Ζ": "Z", "Η": "H", "Ι": "I", "Κ": "K", "Μ": "M", "Ν": "N", "Ο": "O", "Ρ": "P", "Τ": "T", "Υ": "Y", "Χ": "X", "ο": "o", "∗": "*", "∼": "~", "ϕ": "φ", "ϑ": "θ"} # drawn alike, so use the everyday character
ARROW = "\u20d7" # a piece of the arrow drawn over a vector
EUCLID = {"EuclidSymbol": {"<": "<", "\x1d": "<", "\x1f": ">", ">": ">", "=": "=", "-": "−", "−": "−", "+": "+", ".": ".", "q": "×", "x": "≈", "a": "α", "|": "|", "½": "|", "µ": "|", "»": "≈", "á": "⟨", "ñ": "⟩", "§": "⟩", "´": "×", "·": "•", "¹": "≠", "Ù": "∧", "Þ": "⇒", "Î": "∈", "ò": "∫", "Ö": "√"},
          "EuclidExtra": {"d": "⦵", "9": "⦵", "U": "⇌", "\uf083": "⇌", "\uf0a1": "ℝ", "\uf0a5": "ℕ", "\uf0a2": "ℤ", "]": "ℤ", "\uf061": "↦"},
          "EuclidMathTwo": {"\x1f": "ℝ", "\uf084": "≤", "-": "≤", "\x01": "≤", "\uf061": "≤", "\uf085": "≥", ".": "≥", "\uf052": "ℝ", "\uf04e": "ℕ", "\x1b": "ℕ", "\uf05a": "ℤ", "Z": "ℤ", "\uf0e4": "∈"},
          "MT-Extra": {"\uf065": "⊙", "\uf0a1": "ℝ", "\uf0a5": "ℕ", "\uf0a2": "ℤ", "\uf06d": "∓", "\uf067": "•", "\uf06f": "°", "\uf05e": "↖", "\uf05a": "↗", "\uf05b": "↙", "\uf062": "↕", **{c: ARROW for c in "\uf075\uf072\uf076"}},
          "Euclid": {"!": "×", "×": "×", "<": "<", ">": ">"}, "SymbolTiger": {"r": "→"}}
W, H = 20, 28

def ink(page, x: float, base: float, width: float, size: float) -> list[float] | None:
    """The symbol as a small picture, measured from its baseline so that size and position don't matter."""
    r = pymupdf.Rect(x, base - size * 0.95, x + width, base + size * 0.35)
    if r.width < 0.5: return None
    px = page.get_pixmap(matrix=pymupdf.Matrix(W * 2 / r.width, H * 2 / r.height), clip=r, colorspace=pymupdf.csGRAY, alpha=False); s, st = px.samples, px.stride
    if px.width < W * 2 or px.height < H * 2: return None
    v = [1 - sum(s[(y * 2 + b) * st + x2 * 2 + a] for a in (0, 1) for b in (0, 1)) / 1020 for y in range(H) for x2 in range(W)]
    v = [sum(v[yy * W + xx] for yy in range(max(0, y - 1), min(H, y + 2)) for xx in range(max(0, x2 - 1), min(W, x2 + 2))) for y in range(H) for x2 in range(W)] # a slight blur forgives half a pixel
    return v if max(v) > 0.6 else None

def alike(a: list[float], b: list[float]) -> float:
    return sum(x * y for x, y in zip(a, b)) / math.sqrt(sum(x * x for x in a) * sum(y * y for y in b))

@lru_cache(maxsize=1)
def reference() -> list[tuple[str, float, list[float]]]:
    font = pymupdf.Font("symb"); out = []
    for name in NAMES.values():
        ch = {"·": "⋅", "Δ": "∆", "Ω": "Ω", "µ": "μ"}.get(name, name)
        if not font.has_glyph(ord(ch)): ch = name
        if not font.has_glyph(ord(ch)): continue
        adv = font.glyph_advance(ord(ch)); doc = pymupdf.open(); page = doc.new_page(width=200, height=200)
        for lean in (0, 0.21): # upright and sloping
            page = doc.new_page(width=200, height=200); tw = pymupdf.TextWriter(page.rect); tw.append((60, 100), ch, font=font, fontsize=40); tw.write_text(page, morph=(pymupdf.Point(60, 100), pymupdf.Matrix(1, 0, lean, 1, 0, 0)) if lean else None)
            v = ink(page, 60, 100, adv * 40, 40)
            if v: out.append((SAME.get(name, name), adv, v))
    return out

def read(page, font: str, ch: str, x: float, base: float, width: float, size: float, cache: dict) -> str:
    """The real character, or U+FFFD when it can't be recognised."""
    family = re.sub(r"-(?!Extra)[^-]*$|,.*", "", font.split("+")[-1]).replace("MTExtra", "MT-Extra"); table = EUCLID.get(family)
    if table is not None and ch == "µ" and width > size * 0.5: return "∝" # the narrow one is an upright bar
    if table is not None and (ch in table or family != "EuclidSymbol"): return table.get(ch, "\ufffd")
    if family == "MT-Symbol" or family.startswith("MT") and 0xF000 <= ord(ch) <= 0xF0FF and "Symbol" in font: return SAME.get(NAMES.get(ord(ch) - 0xF000), NAMES.get(ord(ch) - 0xF000)) or "\ufffd"
    if family.startswith(("Euclid", "MTExtra", "MT")) and "Symbol" not in family: return "\ufffd"
    key = (font, ch, round(width / size, 2))
    if key in cache: return cache[key]
    if ord(ch) in PRIVATE: return PRIVATE[ord(ch)]
    o = ord(ch); said = NAMES.get(o - 0xF000) if 0xF000 <= o <= 0xF0FF else ch if o > 0xFF and not 0xE000 <= o <= 0xF8FF else None
    got = SAME.get(said, said) or "\ufffd"; v = ink(page, x, base, width, size); score: dict[str, float] = {}
    if v is not None:
        claims = [SAME.get(c, c) for c in (said, NAMES.get(o), NAMES.get(o + 29), ch) if c]
        for n, adv, r in reference():
            if abs(adv - width / size) < 0.075 or (n in claims or n in "()[]") and 0.6 < width / size / adv < 1.4: score[n] = max(score.get(n, 0), alike(v, r))
    if score:
        first, *rest = sorted(score, key=score.get, reverse=True); gap = score[first] - (score[rest[0]] if rest else 0)
        claim = max(claims, key=lambda c: score.get(c, 0), default="")
        if score.get(claim, 0) > max(0.6, score[first] - 0.1): got = claim # the code and the drawing agree
        elif score[first] > 0.9 and gap > (0.05 if first in "+÷~" else 0.01 if first == "−" else 0.015) or score[first] > 0.8 and gap > 0.12: got = first # the code is wrong, but the drawing is clear
        elif first in "()" and score[first] > 0.78 and score[first] - max((v for k, v in score.items() if k not in (first, "[" if first == "(" else "]")), default=0) > 0.02: got = first # brackets are often squeezed to fit
    if got == "\ufffd" and ch in "°±×÷": got = ch # these codes are only ever used for themselves
    cache[key] = got; return got


def by_code(ch: str, wide: float, shifted: bool) -> str:
    """What a Symbol font code stands for, when the drawing is too unusual to recognise. Some files count their codes from 3 instead of 32."""
    o = ord(ch) - (0xF000 if ord(ch) >= 0xF000 else 0)
    if shifted: o += 0x1D if o <= 0x60 else 0x3F
    if o == 0x20: return " "
    if o == 0xB5: return "μ" if wide > 0.9 and not shifted else "∝"
    c = PIECES.get(o) or NAMES.get(o); c = SAME.get(c, c)
    if c is None: return "\ufffd"
    greek = "α" <= c <= "ω"; return c if shifted or o in PIECES and wide < 0.62 or greek and 0.75 < wide < 1.15 or c in "=" else "\ufffd"

# Cambria Math is saved in a way that loses letters: "ut" comes out as "uuuu". The number of each drawn glyph still says which letter it is.
def _cambria() -> dict[int, str]:
    U, L, G = "ABCDEFGHIJKLMNOPQRSTUVWXYZ", "abcdefghijklmnopqrstuvwxyz", "αβγδεζηθικλμνξοπρσςτυφχψω"; m: dict[int, str] = {}
    for at, letters in ((1827, U), (1853, L), (2009, G), (2885, U), (2911, L), (3002, U), (3028, L), (3080, G), (3133, U), (3159, L), (3250, U), (3276, L)): m |= {at + i: c for i, c in enumerate(letters)}
    for at in (882, 2868, 3116): m |= {at + i: str(i) for i in range(10)}
    return m | {481: ",", 484: ".", 512: "/", 514: "–", 543: "Δ", 959: "∆", 958: "√", 3397: "+", 3398: "−", 3400: "×", 3404: "=", 3406: "≈", 3407: "<", 3408: ">", 4666: "(", 4667: ")", 1372: "→", 1436: "⇒", 1503: "∝"}
CAMBRIA = _cambria(); SLANTED = {g for a, b in ((1827, 1879), (2009, 2034), (3002, 3054), (3080, 3105), (3250, 3302)) for g in range(a, b)}
