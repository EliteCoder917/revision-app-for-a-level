"""Desktop tool for checking imported questions against the original page. Run: python -m revingest.admin"""
from __future__ import annotations
import base64, json, tkinter as tk
from tkinter import filedialog, messagebox, simpledialog, ttk
import pymupdf
from .build import COURSES, OUT, ROOT, WORK, on_disk, pairs, run, summary
from .packlib import load_topics, question_leaves

TYPES = ["single", "multi", "numeric", "short", "working", "extended", "maths", "drawing", "table"]

class Admin(tk.Tk):
    def __init__(self):
        super().__init__(); self.title("Question review"); self.geometry("1420x860"); self.minsize(1000, 600)
        self.rec = self.item = self.img = None; self.zoom, self.page, self.box = 1.25, 0, None; self.fields = []
        top = ttk.Frame(self, padding=8); top.pack(fill="x")
        self.course = ttk.Combobox(top, state="readonly", width=24, values=[k for k in COURSES if (WORK / k).exists()] or list(COURSES)); self.course.pack(side="left"); self.course.bind("<<ComboboxSelected>>", lambda _: self.load())
        self.show = ttk.Combobox(top, state="readonly", width=20, values=["Needs review", "Passed checks", "Approved", "Rejected", "Everything"]); self.show.current(0); self.show.pack(side="left", padx=6); self.show.bind("<<ComboboxSelected>>", lambda _: self.fill())
        for t, c in (("Import papers", self.do_import), ("Export packs", self.do_export), ("Grade boundaries", self.do_bounds), ("Inventory", self.do_inventory), ("New question", self.do_new)): ttk.Button(top, text=t, command=c).pack(side="left", padx=2)
        self.note = ttk.Label(top, text=""); self.note.pack(side="left", padx=10)
        pan = ttk.PanedWindow(self, orient="horizontal"); pan.pack(fill="both", expand=True)
        left = ttk.Frame(pan); self.tree = ttk.Treeview(left, columns=("why",), show="tree headings"); self.tree.heading("#0", text="Question"); self.tree.heading("why", text="Reason"); self.tree.column("#0", width=190); self.tree.column("why", width=170); sb = ttk.Scrollbar(left, command=self.tree.yview); self.tree.configure(yscrollcommand=sb.set); sb.pack(side="right", fill="y"); self.tree.pack(fill="both", expand=True); self.tree.bind("<<TreeviewSelect>>", self.pick); pan.add(left, weight=1)
        mid = ttk.Frame(pan); bar = ttk.Frame(mid); bar.pack(fill="x")
        for t, c in (("Previous page", lambda: self.turn(-1)), ("Next page", lambda: self.turn(1)), ("−", lambda: self.scale(0.8)), ("+", lambda: self.scale(1.25)), ("Mark scheme", self.flip), ("Use selection as diagram", self.crop)): ttk.Button(bar, text=t, command=c).pack(side="left", padx=1, pady=2)
        self.cv = tk.Canvas(mid, bg="#666", highlightthickness=0); ys = ttk.Scrollbar(mid, command=self.cv.yview); self.cv.configure(yscrollcommand=ys.set); ys.pack(side="right", fill="y"); self.cv.pack(fill="both", expand=True); self.cv.bind("<ButtonPress-1>", self.down); self.cv.bind("<B1-Motion>", self.drag); self.cv.bind("<MouseWheel>", lambda e: self.cv.yview_scroll(-e.delta // 60, "units")); pan.add(mid, weight=3)
        right = ttk.Frame(pan); act = ttk.Frame(right, padding=6); act.pack(side="bottom", fill="x")
        for t, c in (("Save", lambda: self.save(None)), ("Approve", lambda: self.save("approved")), ("Back to review", lambda: self.save("review")), ("Reject", lambda: self.save("rejected"))): ttk.Button(act, text=t, command=c).pack(side="left", padx=2)
        self.ec = tk.Canvas(right, highlightthickness=0); es = ttk.Scrollbar(right, command=self.ec.yview); self.ec.configure(yscrollcommand=es.set); es.pack(side="right", fill="y"); self.ec.pack(fill="both", expand=True); self.form = ttk.Frame(self.ec, padding=8); self.fw = self.ec.create_window(0, 0, anchor="nw", window=self.form); self.form.bind("<Configure>", lambda _: self.ec.configure(scrollregion=self.ec.bbox("all"))); self.ec.bind("<Configure>", lambda e: self.ec.itemconfigure(self.fw, width=e.width)); pan.add(right, weight=3)
        self.scheme = False
        if self.course["values"]: self.course.current(0); self.load()

    # ---- list ----
    def load(self): self.recs = on_disk([self.course.get()]); self.fill()
    def fill(self):
        self.tree.delete(*self.tree.get_children()); want = {"Needs review": "review", "Passed checks": "auto", "Approved": "approved", "Rejected": "rejected"}.get(self.show.get()); n = 0
        for i, r in enumerate(self.recs):
            qs = [(j, x) for j, x in enumerate(r["questions"]) if want in (None, x["state"])]
            if not qs: continue
            p = self.tree.insert("", "end", text=f"{r['label']} {r['paper']}", values=(f"{len(qs)}",), open=len(self.recs) < 4)
            for j, x in qs: self.tree.insert(p, "end", iid=f"{i}:{j}", text=f"Question {x['q']['number']} ({x['total']} marks)", values=(", ".join(x["flags"]),)); n += 1
        c = [x["state"] for r in self.recs for x in r["questions"]]; self.note["text"] = f"{n} shown. {c.count('review')} to review, {c.count('auto')} passed checks, {c.count('approved')} approved."
    def pick(self, _):
        s = self.tree.selection()
        if not s or ":" not in s[0]: return
        i, j = map(int, s[0].split(":")); self.rec, self.item = self.recs[i], self.recs[i]["questions"][j]; self.page = self.item["page"]; self.scheme = False; self.draw(); self.edit()

    # ---- source page ----
    def path(self): p = self.rec["ms"] if self.scheme and self.rec["ms"] else self.rec["qp"]; return ROOT / p if p else None
    def draw(self):
        self.cv.delete("all"); self.box = None
        if not self.rec or not self.path(): return
        d = pymupdf.open(self.path()); self.page = max(0, min(self.page, len(d) - 1)); px = d[self.page].get_pixmap(matrix=pymupdf.Matrix(self.zoom, self.zoom)); self.img = tk.PhotoImage(data=base64.b64encode(px.tobytes("png"))); self.cv.create_image(0, 0, anchor="nw", image=self.img); self.cv.configure(scrollregion=(0, 0, px.width, px.height))
    def turn(self, n): self.page += n; self.draw()
    def scale(self, k): self.zoom = max(0.5, min(3, self.zoom * k)); self.draw()
    def flip(self): self.scheme = not self.scheme; self.page = 5 if self.scheme else self.item["page"] if self.item else 0; self.draw()
    def down(self, e): self.start = (self.cv.canvasx(e.x), self.cv.canvasy(e.y)); self.cv.delete("sel")
    def drag(self, e): x, y = self.cv.canvasx(e.x), self.cv.canvasy(e.y); self.cv.delete("sel"); self.cv.create_rectangle(*self.start, x, y, outline="#0f6a5e", width=2, tags="sel"); self.box = (min(x, self.start[0]), min(y, self.start[1]), max(x, self.start[0]), max(y, self.start[1]))
    def crop(self):
        if not self.box or not self.item: return messagebox.showinfo("Diagram", "Drag a box on the page first.")
        r = pymupdf.Rect(*(v / self.zoom for v in self.box)); name = f"{self.item['q']['id']}-c{len(list((WORK / self.rec['course'] / 'img').glob(self.item['q']['id'] + '-c*'))) + 1}.png"
        (WORK / self.rec["course"] / "img" / name).write_bytes(pymupdf.open(self.path())[self.page].get_pixmap(matrix=pymupdf.Matrix(2.6, 2.6), clip=r).tobytes("png")); alt = simpledialog.askstring("Diagram", "Describe the diagram for screen readers:", parent=self) or "Diagram"
        self.collect(); part = next(question_leaves(self.item["q"]), None); target = self.item["q"]["stimulus"] if self.item["q"]["stimulus"] or part is None else part["blocks"]; target.append({"type": "figure", "asset": name, "alt": alt}); self.edit()

    # ---- editor ----
    def edit(self):
        for w in self.form.winfo_children(): w.destroy()
        self.fields = []; q = self.item["q"]; ttk.Label(self.form, text=f"{q['source']}", wraplength=460).pack(anchor="w"); ttk.Label(self.form, text="Flags: " + (", ".join(self.item["flags"]) or "none"), foreground="#8f5a00", wraplength=460).pack(anchor="w", pady=(0, 6)); ttk.Label(self.form, text="Maths goes between $ signs, such as $x^(2)$ or $((a)/(b))$. Use **bold** and *italic*.", wraplength=460).pack(anchor="w")
        tp = COURSES[self.rec["course"]]["topics"]; self.topics = [t for t in load_topics(tp)] if tp else []; f = ttk.LabelFrame(self.form, text="Topics"); f.pack(fill="x", pady=4); self.tl = tk.Listbox(f, selectmode="multiple", height=5, exportselection=False); self.tl.pack(fill="x")
        for i, t in enumerate(self.topics):
            self.tl.insert("end", ("    " if t.get("parent") else "") + t["name"])
            if t["id"] in q["topics"]: self.tl.selection_set(i); self.tl.see(i)
        self.blocks("Shared information", q["stimulus"]); [self.part(p) for p in q["parts"]]
    def text(self, parent, value, height, put):
        t = tk.Text(parent, height=height, wrap="word", undo=True, font=("Segoe UI", 10)); t.insert("1.0", value); t.pack(fill="x", pady=1); self.fields.append(lambda: put(t.get("1.0", "end").rstrip("\n")))
    def blocks(self, title, bs):
        if not bs: return
        f = ttk.LabelFrame(self.form, text=title); f.pack(fill="x", pady=4)
        for b in bs:
            row = ttk.Frame(f); row.pack(fill="x"); ttk.Button(row, text="Remove", command=lambda b=b: (self.collect(), bs.remove(b), self.edit())).pack(side="right", anchor="n")
            if b["type"] == "table": self.text(row, "\n".join(" | ".join(r) for r in b["rows"]), min(8, len(b["rows"]) + 1), lambda v, b=b: b.__setitem__("rows", [[c.strip() for c in l.split("|")] for l in v.split("\n") if l.strip()]))
            elif b["type"] == "figure":
                p = WORK / self.rec["course"] / "img" / b["asset"]
                if p.exists(): px = pymupdf.Pixmap(str(p)); px.shrink(2 if px.width > 900 else 1); im = tk.PhotoImage(data=base64.b64encode(px.tobytes("png"))); l = ttk.Label(row, image=im); l.image = im; l.pack(anchor="w")
                self.text(row, b.get("alt", ""), 2, lambda v, b=b: b.__setitem__("alt", v))
            else: self.text(row, b.get("text", ""), max(2, min(8, len(b.get("text", "")) // 55 + 1)), lambda v, b=b: b.__setitem__("text", v))
    def part(self, p):
        self.blocks(f"Part {p['label']}" if p["label"] else "Question", p["blocks"])
        if p.get("parts"): [self.part(c) for c in p["parts"]]; return
        f = ttk.LabelFrame(self.form, text=f"Answer {p['label']}"); f.pack(fill="x", pady=4); row = ttk.Frame(f); row.pack(fill="x"); ttk.Label(row, text="Marks").pack(side="left"); m = ttk.Spinbox(row, from_=1, to=40, width=5); m.set(p["marks"]); m.pack(side="left", padx=4); t = ttk.Combobox(row, values=TYPES, state="readonly", width=12); t.set(p["response"]["type"]); t.pack(side="left", padx=4); ttk.Label(row, text="Unit").pack(side="left"); u = ttk.Entry(row, width=10); u.insert(0, p["response"].get("unit", "")); u.pack(side="left", padx=4)
        def put():
            p["marks"] = int(m.get()); p["response"]["type"] = t.get()
            if u.get().strip(): p["response"]["unit"] = u.get().strip()
            else: p["response"].pop("unit", None)
        self.fields.append(put); s = p["scheme"]
        if p["response"].get("options"):
            for o in p["response"]["options"]:
                if o["blocks"][0]["type"] == "text": self.text(f, o["blocks"][0]["text"], 1, lambda v, o=o: o["blocks"][0].__setitem__("text", v))
            a = ttk.Entry(f, width=10); a.insert(0, ",".join(s.get("choices", []))); ttk.Label(f, text="Correct letters").pack(anchor="w"); a.pack(anchor="w"); self.fields.append(lambda: s.__setitem__("choices", [x.strip().upper() for x in a.get().split(",") if x.strip()]))
        ttk.Label(f, text="Marking points, one per line. Start a line with 2: to make it worth 2 marks.").pack(anchor="w"); self.text(f, "\n".join((f"{c['marks']}: " if c.get("marks", 1) > 1 else "") + c["text"].replace("\n", " ") for c in s.get("criteria", [])), 6, lambda v: s.__setitem__("criteria", self.points(v))); ttk.Label(f, text="Notes for marking").pack(anchor="w"); self.text(f, s.get("notes", ""), 4, lambda v: s.__setitem__("notes", v) if v else s.pop("notes", None))
    @staticmethod
    def points(v):
        out = []
        for i, l in enumerate([l.strip() for l in v.split("\n") if l.strip()], 1):
            n, rest = (int(l.split(":", 1)[0]), l.split(":", 1)[1].strip()) if l.split(":", 1)[0].isdigit() and ":" in l else (1, l); out.append({"id": f"c{i}", "text": rest, "marks": n, "kind": "B"})
        return out
    def collect(self):
        for f in self.fields: f()
        if self.topics: self.item["q"]["topics"] = [self.topics[i]["id"] for i in self.tl.curselection()]
    def problems(self):
        q = self.item["q"]; e = []
        for p in question_leaves(q):
            s = p["scheme"]; c = sum(x["marks"] for x in s.get("criteria", []))
            if p["response"]["type"] in ("single", "multi") and (not s.get("choices") or not set(s["choices"]) <= {o["id"] for o in p["response"].get("options", [])}): e.append(f"Part {p['label'] or '1'}: choose the correct letter.")
            elif s.get("criteria") and c < p["marks"]: e.append(f"Part {p['label'] or '1'}: the points cover {c} of {p['marks']} marks.")
            elif not s.get("criteria") and not s.get("notes") and not s.get("choices"): e.append(f"Part {p['label'] or '1'}: add a mark scheme.")
        return e
    def save(self, state):
        if not self.item: return
        try: self.collect()
        except ValueError: return messagebox.showerror("Save", "Marks must be whole numbers.")
        if state == "approved":
            if e := self.problems(): return messagebox.showerror("Not ready", "\n".join(e))
            self.item["q"]["reviewed"] = True
        elif state: self.item["q"]["reviewed"] = False
        if state: self.item["state"] = state
        self.item["total"] = sum(p["marks"] for p in question_leaves(self.item["q"])); f = WORK / self.rec["course"] / f"{self.rec['id']}.json"; tmp = f.with_suffix(".tmp"); tmp.write_text(json.dumps(self.rec, ensure_ascii=False, indent=1), "utf-8"); tmp.replace(f)
        nxt = self.tree.next(self.tree.selection()[0]) if state and self.tree.selection() else None; self.fill()
        if nxt and self.tree.exists(nxt): self.tree.selection_set(nxt); self.tree.see(nxt)

    # ---- actions ----
    def busy(self, f):
        self.configure(cursor="watch"); self.update()
        try: return f()
        except Exception as e: messagebox.showerror("Something went wrong", str(e))
        finally: self.configure(cursor="")
    def do_import(self):
        k = self.course.get(); n = len(list(pairs(COURSES[k])))
        if n and messagebox.askokcancel("Import papers", f"Read {n} papers for {k}? Questions you've approved or rejected are kept."): r = self.busy(lambda: run([k])); self.load(); r and messagebox.showinfo("Imported", summary(r))
    def do_export(self):
        from .boundaries import read_all; from .export import export
        r = self.busy(lambda: export(self.course.get(), read_all())); r and messagebox.showinfo("Exported", f"{r['questions']} questions in {r['papers']} papers. {r['held']} are still waiting for review and were left out.\n\nSaved in {OUT}")
    def do_bounds(self):
        from .boundaries import write
        r = self.busy(write); r and messagebox.showinfo("Grade boundaries", f"{len(r)} sets read from the official files.\nSaved as {OUT / 'grade-boundaries.json'}")
    def do_inventory(self):
        from .inventory import write
        r = self.busy(write); r and messagebox.showinfo("Inventory", "\n".join(f"{a}, {b}: {n}" for (a, b), n in r.most_common()) + f"\n\nSaved as {OUT / 'inventory.csv'}")
    def do_new(self):
        k = self.course.get(); f = WORK / k / "manual.json"; f.parent.mkdir(parents=True, exist_ok=True); (f.parent / "img").mkdir(exist_ok=True); r = json.loads(f.read_text("utf-8")) if f.exists() else {"id": "manual", "course": k, "paper": "Your questions", "code": "manual", "label": "Added by hand", "minutes": 30, "qp": "", "ms": None, "sha": "", "gaps": [], "total": 0, "questions": [], "status": "ok", "error": None}
        n = len(r["questions"]) + 1; r["questions"].append({"q": {"id": f"manual-{k}-{n}", "version": 1, "number": str(n), "topics": [], "difficulty": 3, "stimulus": [], "parts": [{"id": f"manual-{k}-{n}-a", "label": "", "marks": 1, "blocks": [{"type": "text", "text": "Type the question here."}], "response": {"type": "extended", "lines": 4}, "scheme": {"criteria": []}}], "provenance": "original", "source": "Written by hand", "reviewed": False}, "flags": [], "page": 0, "total": 1, "state": "review"}); f.write_text(json.dumps(r, ensure_ascii=False, indent=1), "utf-8"); self.show.current(0); self.load()

def main():
    try: __import__("ctypes").windll.shcore.SetProcessDpiAwareness(1) # sharp text on scaled screens
    except (AttributeError, OSError): pass
    Admin().mainloop()

if __name__ == "__main__": main()
