"""Turns LaTeX into the app's own maths notation. Anything it doesn't know raises an error, so a question is never shown with wrong maths."""
from __future__ import annotations
import re

class Unknown(ValueError): pass
SYMBOL = {"veebar": "⊻", "oplus": "⊕", "alpha": "α", "beta": "β", "gamma": "γ", "delta": "δ", "epsilon": "ε", "varepsilon": "ε", "zeta": "ζ", "eta": "η", "theta": "θ", "vartheta": "θ", "iota": "ι", "kappa": "κ", "lambda": "λ", "mu": "μ", "nu": "ν", "xi": "ξ", "pi": "π", "rho": "ρ", "sigma": "σ", "tau": "τ", "phi": "φ", "varphi": "φ", "chi": "χ", "psi": "ψ", "omega": "ω",
          "Gamma": "Γ", "Delta": "Δ", "Theta": "Θ", "Lambda": "Λ", "Pi": "Π", "Sigma": "Σ", "Phi": "Φ", "Psi": "Ψ", "Omega": "Ω", "times": "×", "div": "÷", "pm": "±", "mp": "∓", "cdot": "·", "leq": "≤", "le": "≤", "leqslant": "≤", "geq": "≥", "ge": "≥", "geqslant": "≥", "neq": "≠", "ne": "≠", "approx": "≈", "equiv": "≡", "propto": "∝", "sim": "~", "lt": "<", "gt": ">",
          "infty": "∞", "to": "→", "rightarrow": "→", "longrightarrow": "→", "leftarrow": "←", "Rightarrow": "⇒", "implies": "⇒", "Leftrightarrow": "⇔", "iff": "⇔", "rightleftharpoons": "⇌", "uparrow": "↑", "downarrow": "↓", "in": "∈", "notin": "∉", "cap": "∩", "cup": "∪", "subset": "⊂", "emptyset": "∅", "partial": "∂", "nabla": "∇", "angle": "∠", "degree": "°", "circ": "°", "prime": "′", "ldots": "…", "dots": "…", "cdots": "…", "therefore": "∴", "because": "∵", "bullet": "•", "ell": "l", "hbar": "ħ", "langle": "⟨", "rangle": "⟩", "perp": "⊥", "parallel": "∥", "wedge": "∧", "vee": "∨", "land": "∧", "lor": "∨", "neg": "¬", "lnot": "¬", "oplus": "⊕", "forall": "∀", "exists": "∃", "colon": ":", "mid": "|", "vert": "|", "%": "%", "&": "&", "#": "#", "_": "_", "$": "", "{": "{", "}": "}", "lbrace": "{", "rbrace": "}", "backslash": "\\", "mapsto": "↦", "star": "*", "ast": "*", "odot": "⊙", "triangle": "△", "triangledown": "▽", "bigtriangleup": "△", "i": "i", "j": "j", "imath": "i", "jmath": "j", "square": "□", "checkmark": "✓", "pounds": "£", "ohm": "Ω", "micro": "μ", "not": "", "setminus": "\\", "varnothing": "∅", "Longrightarrow": "⇒", "longleftrightarrow": "⇌", "leftrightarrow": "↔", "leftharpoons": "⇌", "varpropto": "∝", "lvert": "|", "rvert": "|", "lfloor": "⌊", "rfloor": "⌋", "gg": "≫", "ll": "≪", "simeq": "≃", "cong": "≅", "vdots": "⋮", "blacksquare": "■"}
FUNCTIONS = {"sin", "cos", "tan", "sec", "cosec", "csc", "cot", "ln", "log", "exp", "arcsin", "arccos", "arctan", "sinh", "cosh", "tanh", "max", "min", "gcd"}
SETS = {"R": "ℝ", "Z": "ℤ", "N": "ℕ", "Q": "ℚ", "C": "ℂ"}
SPACE = {",", ";", ":", "!", " ", "quad", "qquad", "enspace", "displaystyle", "textstyle", "limits", "nolimits", "left", "right", "big", "Big", "bigg", "Bigg", "bigl", "bigr", "Bigl", "Bigr", "biggl", "biggr", "nonumber", "hfill", "thinspace", "middle"}
STYLE = {"mathrm", "mathbf", "boldsymbol", "mathit", "mathsf", "bm", "operatorname", "mathcal", "mathtt", "textbf", "textit"}
ACCENT = {"vec": "vec", "overrightarrow": "vec", "hat": "hat", "widehat": "hat", "bar": "bar", "overline": "bar", "dot": "dot"}

def tokens(s: str) -> list[str]: return re.findall(r"\\[A-Za-z]+|\\.|[{}^_&]|\d+(?:\.\d+)?|\s+|.", s, re.S)

def linear(s: str) -> str:
    t = tokens(s.strip()); out, i = _row(t, 0, None)
    if i != len(t): raise Unknown("unbalanced braces")
    r = re.sub(r"\s+", " ", out).strip()
    if r.count("(") != r.count(")") and not re.search(r"[\[\]]", r): raise Unknown("unbalanced brackets")
    return r

def _skip(t, i):
    while i < len(t) and t[i].isspace(): i += 1
    return i

def _arg(t, i) -> tuple[str, int]:
    i = _skip(t, i)
    if i >= len(t): raise Unknown("missing argument")
    if t[i] == "{":
        out, j = _row(t, i + 1, "}")
        return out, j + 1
    return _atom(t, i)

def _raw(t, i) -> tuple[str, int]:
    i = _skip(t, i)
    if i >= len(t) or t[i] != "{": raise Unknown("expected braces")
    d, j = 1, i + 1
    while j < len(t) and d:
        d += (t[j] == "{") - (t[j] == "}"); j += 1
    return "".join(t[i + 1:j - 1]), j

def _limits(t, i) -> tuple[str | None, str | None, int]:
    lo = hi = None
    while True:
        k = _skip(t, i)
        if k < len(t) and t[k] == "\\limits": i = k + 1; continue
        if k < len(t) and t[k] == "_" and lo is None: lo, i = _arg(t, k + 1)
        elif k < len(t) and t[k] == "^" and hi is None: hi, i = _arg(t, k + 1)
        else: return lo, hi, i

def _safe(s: str) -> str: return s.replace(",", "‚") if s.count("(") == s.count(")") and "," in re.sub(r"\([^()]*\)", "", s) else s

def _atom(t, i) -> tuple[str, int]:
    x = t[i]
    if x == "{":
        out, j = _row(t, i + 1, "}"); return out, j + 1
    if x[0] != "\\" or len(x) == 1: return ("−" if x == "-" else x), i + 1
    c = x[1:]
    if c in ("quad", "qquad", "enspace"): return "\x02", i + 1 # a gap that can be seen, such as before "x > 0"
    if c in SPACE: return " ", i + 1
    if c in ("frac", "dfrac", "tfrac", "cfrac"):
        a, i = _arg(t, i + 1); b, i = _arg(t, i); return f"(({a})/({b}))", i
    if c == "sqrt":
        j = _skip(t, i + 1); n = None
        if j < len(t) and t[j] == "[":
            k = t.index("]", j); n, _ = _row(t[j + 1:k], 0, None); j = k + 1
        a, j = _arg(t, j); return (f"root({n},{_safe(a)})" if n else f"sqrt({_safe(a)})"), j
    if c in ("binom", "dbinom", "tbinom"):
        a, i = _arg(t, i + 1); b, i = _arg(t, i); return f"binom({a},{b})", i
    if c in ("int", "sum", "prod", "lim"):
        lo, hi, j = _limits(t, i + 1); rest = []
        if c == "lim":
            body, j = _row(t, j, "}", stop_rel=True); return f"lim({_safe(lo or '')},{_safe(body)})", j
        if c == "int":
            depth = 0; k = j # up to the matching dx
            while k < len(t):
                if t[k] == "{": depth += 1
                elif t[k] == "}":
                    if depth == 0: break
                    depth -= 1
                m = depth == 0 and (t[k] == "d" or t[k] in ("\\mathrm", "\\text") and "".join(t[k:k + 4]).endswith("{d}"))
                if m:
                    v = _skip(t, k + (1 if t[k] == "d" else 4))
                    if v < len(t) and (t[v].isalpha() or t[v][1:] in SYMBOL and t[v][0] == "\\"):
                        body, _ = _row(t[j:k], 0, None); var, e = _atom(t, v)
                        return (f"int({_safe(lo)},{_safe(hi)},{_safe(body)},{var})" if lo is not None and hi is not None else f"int({_safe(body)},{var})"), e
                k += 1
            if re.search(r"(?:\\(?:mathrm|text)\{)?d\}?\s*\\?[A-Za-z]", "".join(t[j:])): return "∫ ", j # such as dh over something, where the d is inside a fraction
            raise Unknown("integral without dx")
        if lo is None and hi is None: return {"sum": "∑", "prod": "∏"}[c], j # written without limits
        body, j = _row(t, j, "}", stop_rel=True); return f"{c}({_safe(lo or '')},{_safe(hi or '')},{_safe(body)})", j
    if c in ACCENT:
        a, i = _arg(t, i + 1); return f"{ACCENT[c]}({a})", i
    if c == "mathbb":
        a, i = _raw(t, i + 1); return SETS[a.strip()] if a.strip() in SETS else a, i
    if c in STYLE:
        a, i = _arg(t, i + 1); return (f"bold({a})" if c in ("mathbf", "boldsymbol", "bm") and re.fullmatch(r"[A-Za-zα-ω]{1,2}", a) else a), i
    if c in ("text", "textrm", "mbox", "textnormal"):
        a, i = _raw(t, i + 1); a = a.replace('"', ""); return (f'"{a}"' if a.strip() else " "), i
    if c in ("ce",): raise Unknown("chemistry command")
    if c == "begin":
        env, j = _raw(t, i + 1); k = j; body = []
        while k < len(t) and t[k] != "\\end": body.append(t[k]); k += 1
        _, k = _raw(t, k + 1); rows = [r for r in "".join(body).split("\\\\") if r.strip()]
        if env in ("pmatrix", "bmatrix") and len(rows) == 2 and "&" not in "".join(body): return f"binom({linear(rows[0])},{linear(rows[1])})", k
        if env in ("pmatrix", "bmatrix") and 3 <= len(rows) <= 6 and "&" not in "".join(body): return f"col({','.join(linear(r) for r in rows)})", k
        raise Unknown(f"environment {env}")
    if c in FUNCTIONS: return " " + c + " ", i + 1
    if c in SYMBOL: return SYMBOL[c], i + 1
    if c == "|": return "‖", i + 1
    raise Unknown(f"\\{c}")

def _row(t, i, end, stop_rel=False) -> tuple[str, int]:
    out = ""
    while i < len(t):
        x = t[i]
        if x == end: return out, i
        if x == "}" : raise Unknown("stray brace")
        if stop_rel and (x in ("=", "<", ">") or x[1:] in ("leq", "geq", "approx", "Rightarrow", "neq", "le", "ge") and x[0] == "\\"): return out, i
        if x in ("^", "_"):
            a, j = _arg(t, i + 1)
            if x == "^" and a.strip() == "°": out += "°"
            elif x == "^" and set(a.strip()) == {"′"}: out += a.strip()
            else: out += f"{x}({a})"
            i = j; continue
        if x == "&": raise Unknown("alignment")
        if x == "~" : out += " "; i += 1; continue
        a, i = _atom(t, i); out += a
    if end is not None and not stop_rel: raise Unknown("missing brace")
    return out, i

def tidy(s: str) -> str:
    """Puts back commands whose backslash was lost when the reply was read, such as a tab where \\text should be."""
    s = re.sub("\t(?=ext|imes|heta|an|o\\b|au|herefore|riangle|frac|bf|ilde)", r"\\t", s); s = re.sub("\x0c(?=rac|orall)", r"\\f", s); s = re.sub("\x08(?=eta|ar|oldsymbol|inom|egin|ullet|ecause|m)", r"\\b", s); s = re.sub("\r(?=ightarrow|ho|angle|ight)", r"\\r", s); s = re.sub(r"\n(?=(eq|e|u|abla|ot|mid)\b)(?=[^$]*\$)", r"\\n", s) if "$" in s else s
    s = re.sub(r"\\\\(?=[A-Za-z]{2,})(?!\\)", r"\\", s) if "\\begin" not in s else s
    s = re.sub(r"\\u([0-9a-fA-F]{4})", lambda m: chr(int(m[1], 16)), s).replace("\\textsterling", "£").replace("\\pounds", "£").replace("\\textdegree", "°"); s = re.sub(r"\\text\{\s*°\s*\}", "°", s); s = re.sub(r"\\text(alpha|beta|gamma|mu|theta|pi|lambda|omega)(?![a-z])", lambda m: SYMBOL[m[1]], s); s = re.sub(r"\\newline\b|\\(?:begin|end)\{itemize\}", "\n", s); s = re.sub(r"\\item\b\s*", "\n• ", s)
    s = re.sub(r"\\text\{([^{}]*)\}", lambda m: "\\text{" + re.sub(r"\\mu\s?", "μ", m[1]).replace("\\Omega", "Ω").replace("\\circ", "°") + "}", s)
    s = re.sub(r"\\tag\*?\s*(?:\{[^}]*\})?|\t?\bag\*\s*(?:\{[^}]*\})", r" \\quad ", s)
    s = re.sub(r"(?m)^(\s*)(?:\$\s*(?:-|\\bullet)\s*(?:\\quad|\\;|\\,)*\s*\$|\\bullet(?![A-Za-z])|-(?=\s+[A-Za-z$£]))\s*", r"\1• ", s) # bullet points in all the ways they get typed
    s = re.sub(r"(?m)^\s*\$\s*(?:-|\\bullet)\s*\\text\{\s*([^{}$]*)\}\s*\$$", r"• \1", s); s = re.sub(r"(?m)^\s*\$\s*(?:-|\\bullet)\s*(?:\\text\{\s*([^{}$]*)\}|\\quad)\s*(?=[^$]+\$)", lambda m: "• " + (m[1] or "") + "$", s)
    s = re.sub(r"\$\s*(?:\\(?:quad|qquad|,|;| )\s*)+\$", "    ", s) # a gap between words
    s = re.sub(r"\\[hv]space\*?\s*\{[^}]*\}", " ", s); s = re.sub(r"\\\[(.*?)\\\]", r"$\1$", s, flags=re.S); s = re.sub(r"\\\((.*?)\\\)", r"$\1$", s, flags=re.S); s = re.sub(r"\\(?:begin|end)\{aligned\}", " ", s)
    s = re.sub(r"(?<=[A-Za-z0-9}])[ ]+\\text\{(?=[A-Za-z])", r"\\,\\text{", s) # a space between a value and its unit
    s = re.sub(r"([\^_])\((-?\w{1,3})\)", r"\1{\2}", s)
    s = re.sub(r"(?m)^\*(?!\s)([^*$\n]+)\*$", r"\1", s) # a whole line in italics
    return re.sub(r"\\n(?![a-z])", "\n", s)

def cases(s: str) -> str:
    """A function defined in pieces becomes one line for each piece."""
    def lines(m): return "\n".join(f"${m[1]}{r.replace('&', ' \\quad ')}$" for r in m[2].split("\\\\") if r.strip())
    return re.sub(r"\$+([^$]*?)\\begin\{cases\}(.*?)\\end\{cases\}\s*\$+", lines, s, flags=re.S)

def soft(s: str) -> str:
    """For marking notes: as rich, but odd notation becomes plain text instead of an error."""
    try: return rich(s)
    except (Unknown, ValueError, IndexError): pass
    s = tidy(s).replace("$", " "); s = re.sub(r"\\[dt]?frac\s*\{([^{}]*)\}\s*\{([^{}]*)\}", r"(\1)/(\2)", s)
    for _ in range(3): s = re.sub(r"\\(?:mathbf|mathrm|text|boldsymbol|mathit|vec|overrightarrow|operatorname|bm)\s*\{([^{}]*)\}", r"\1", s)
    s = re.sub(r"\\([A-Za-z]+)", lambda m: SYMBOL.get(m[1], {"int": "∫", "sum": "∑", "sqrt": "√"}.get(m[1], " " if m[1] in SPACE else m[1])), s)
    return re.sub(r"[ \t]+", " ", re.sub(r"\^\{?\s*2\s*\}?", "²", s).replace("{", "(").replace("}", ")").replace("\\", " ").replace("*", "\\*")).strip()

def rich(s: str) -> str:
    """Prose with $LaTeX$ in it, as app text."""
    s = re.sub(r"\\(?:emph|textit|underline)\s*\{([^{}$]*)\}", r"\1", re.sub(r"\\textbf\s*\{([^{}$]*)\}", r"**\1**", cases(tidy(s)))); s = "".join(p if k % 2 else re.sub(r"\\(?:text|mathrm)\s*\{([^{}]*)\}", r"\1", p) for k, p in enumerate(re.split(r"((?<!\\)\$+[^$]*\$+)", s)))
    s = "".join(p if k % 2 else re.sub(r"\\([A-Za-z]+)(?![A-Za-z{])", lambda m: SYMBOL.get(m[1], " " if m[1] in SPACE else m[0]), re.sub(r"\\([%&#_])", r"\1", p)) for k, p in enumerate(re.split(r"((?<!\\)\$+[^$]*\$+)", s))) if "$" in s else s
    if "$" not in s and "\\" in s and not re.search(r"[A-Za-z]{4,}", re.sub(r"\\[A-Za-z]+", " ", s)): s = f"${s.strip()}$" # maths whose dollar signs were forgotten
    s = "".join(p if k % 2 else re.sub(r"([A-Za-z]{1,4})\^\{(-?\d+)\}", r"$\\text{\1}^{\2}$", p) for k, p in enumerate(re.split(r"((?<!\\)\$+[^$]*\$+)", s))) # units typed as plain words
    out = []
    for k, part in enumerate(re.split(r"(?<!\\)\$+", s)):
        if k % 2 == 0: out.append(re.sub(r"(?<!\\)\*\*(?=\S)([^*\n]+?)(?<=\S)\*\*", "\x01\\1\x01", part).replace("\\$", "").replace("\\%", "%").replace("*", "\\*").replace("\\\\*", "\\*").replace("\x01", "**"))
        elif part.strip():
            m = linear(part); out.append(m if re.fullmatch(r"[\d.,\s]+", m) else f"${m}$")
    if len(re.split(r"(?<!\\)\$+", s)) % 2 == 0: raise Unknown("unclosed maths")
    r = "".join(out)
    if re.search(r"\\(?!\*)[A-Za-z]+", re.sub(r"\$[^$]*\$", "", r)): raise Unknown("command outside maths")
    r = re.sub(r"\$\s*(?:\x02\s*)+|(?:\s*\x02)+\s*\$", "$", r); r = re.sub(r"\s*\x02[\s\x02]*(?=\")|(?<=\")\s*\x02[\s\x02]*", " ", r); r = re.sub(r"\s*(?:\x02\s*)+", '"\u2003"', r)
    return re.sub(r"[ \t]+", " ", r).strip()

def spoken(s: str) -> str:
    """A description for screen readers, with no notation left in it."""
    return re.sub(r"[$\u2003]|\\\*", "", soft(s)).replace('"', "")
