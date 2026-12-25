"""Reads and writes .revpack files. The layout matches Revision.Core.Content.PackFile."""
import hashlib, json, zipfile
from pathlib import Path

SCHEMA = 1

def write_pack(pack: dict, assets: dict[str, bytes], path: Path) -> None:
    errors = validate(pack, assets)
    if errors:
        raise ValueError("\n".join(errors[:25]))
    files = {"pack.json": json.dumps(pack, ensure_ascii=False, separators=(",", ":")).encode("utf-8")}
    files |= {"assets/" + n: b for n, b in assets.items()}
    manifest = {n: hashlib.sha256(b).hexdigest() for n, b in sorted(files.items())}
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(".part")
    with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED) as z:
        for n, b in [*files.items(), ("manifest.json", json.dumps(manifest).encode())]:
            info = zipfile.ZipInfo(n, (2020, 1, 1, 0, 0, 0))  # fixed time, so the same content gives the same file
            info.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(info, b)
    tmp.replace(path)

def read_pack(path: Path) -> tuple[dict, dict[str, bytes]]:
    with zipfile.ZipFile(path) as z:
        manifest = json.loads(z.read("manifest.json"))
        files = {n: z.read(n) for n in manifest}
    for n, b in files.items():
        if hashlib.sha256(b).hexdigest() != manifest[n]:
            raise ValueError(f"{n} is damaged")
    return json.loads(files["pack.json"]), {n[7:]: b for n, b in files.items() if n.startswith("assets/")}

def leaves(part: dict):
    if part.get("parts"):
        for p in part["parts"]:
            yield from leaves(p)
    elif part.get("response", {}).get("type", "none") != "none":
        yield part

def question_leaves(q: dict):
    for p in q["parts"]:
        yield from leaves(p)

def question_marks(q: dict) -> int:
    return sum(p["marks"] for p in question_leaves(q))

def blocks_of(part: dict):
    yield from part.get("blocks", [])
    for o in part.get("response", {}).get("options") or []:
        yield from o["blocks"]
    for p in part.get("parts") or []:
        yield from blocks_of(p)
    yield from (part.get("scheme") or {}).get("solution") or []
    yield from (part.get("scheme") or {}).get("printed") or []

def validate(pack: dict, assets: dict[str, bytes]) -> list[str]:
    e, ids, parts, topics = [], set(), set(), {t["id"] for t in pack["topics"]}
    for q in pack["questions"]:
        if q["id"] in ids:
            e.append(f"{q['id']} is used twice")
        ids.add(q["id"])
        e += [f"{q['id']}: unknown topic {t}" for t in q.get("topics", []) if t not in topics]
        found = list(question_leaves(q))
        if not found:
            e.append(f"{q['id']}: nothing to answer")
        for p in found:
            if p["id"] in parts:
                e.append(f"part {p['id']} is used twice")
            parts.add(p["id"])
            s = p.get("scheme")
            if not s:
                e.append(f"{p['id']}: no mark scheme")
                continue
            if p["response"]["type"] in ("single", "multi"):
                opts = {o["id"] for o in p["response"].get("options", [])}
                if len(opts) < 2 or not s.get("choices") or not set(s["choices"]) <= opts:
                    e.append(f"{p['id']}: options and answer don't match")
            crit = s.get("criteria", [])
            if crit and not s.get("levels"):
                routes = {}
                for c in crit:
                    routes[c.get("route")] = routes.get(c.get("route"), 0) + c.get("marks", 1)
                total = routes.pop(None, 0) + max(routes.values(), default=0)
                if total < p["marks"]:
                    e.append(f"{p['id']}: scheme covers {total} of {p['marks']} marks")
        for b in [*q.get("stimulus", []), *(b for p in q["parts"] for b in blocks_of(p))]:
            if b.get("asset") and b["asset"] not in assets:
                e.append(f"{q['id']}: missing image {b['asset']}")
    for p in pack["papers"]:
        qs = [q for q in pack["questions"] if q["id"] in p["questions"]]
        if len(qs) != len(p["questions"]):
            e.append(f"{p['id']}: unknown question")
        total = sum(question_marks(q) for q in qs if not q.get("optionalGroup"))
        if not any(q.get("optionalGroup") for q in qs) and total != p["maxMark"]:
            e.append(f"{p['id']}: questions add up to {total}, not {p['maxMark']}")
    return e

def load_topics(name: str) -> list[dict]:
    """Topic files list id, name, parent and matching keywords. Keywords stay out of the pack."""
    data = json.loads((Path(__file__).parent.parent / "topics" / f"{name}.json").read_text("utf-8"))
    return data["topics"]

def pack_topics(topics: list[dict]) -> list[dict]:
    return [{k: v for k, v in t.items() if k != "keywords"} for t in topics]
