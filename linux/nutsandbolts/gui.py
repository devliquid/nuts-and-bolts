"""Tkinter interface: dark 'technician's workbench' theme."""
import datetime
import math
import os
import queue
import shutil
import subprocess
import sys
import time
import tkinter as tk
import tkinter.font as tkfont
from tkinter import ttk, messagebox, filedialog

from . import hardware, catalog, report, tools, __version__
from .core import (Options, Session, Jobs, TestDef, TestResult, PASS, INFO, WARN, FAIL, SKIP, ERROR, STOPPED, PENDING,
                   RUNNING, SEVERITY, is_root, fmt_bytes, fmt_dur, which)
from .runner import RunEngine, Item

C = dict(bg="#111317", panel="#1a1d23", panel2="#23272e", panel3="#2e333c", border="#373d48", text="#e2e6ec",
         dim="#8a929e", faint="#5f6570", accent="#ff8a16", accent_dark="#c46206", hazard="#ffc400", good="#2ecc71",
         warn="#f1c40f", bad="#eb4d3d", info="#48a6e8", console="#090b0d", phosphor="#76fa96", select="#3a3022")
STATUS_COLOR = {PASS: C["good"], WARN: C["warn"], FAIL: C["bad"], ERROR: C["bad"], INFO: C["info"], RUNNING: C["accent"]}
MAP_COLORS = ["#282d35", "#27ae60", "#1abc9c", "#f1c40f", "#f3781e", "#48a6e8", "#a269e6", "#eb3c32"]
F = {}


def pick(families, *wanted):
    for w in wanted:
        if w in families:
            return w
    return wanted[-1]


def init_fonts(root):
    fam = set(tkfont.families(root))
    disp = pick(fam, "Rajdhani", "Oswald", "Barlow Condensed", "Bahnschrift", "DejaVu Sans Condensed", "Liberation Sans Narrow", "DejaVu Sans", "Helvetica")
    body = pick(fam, "Inter", "Cantarell", "Ubuntu", "Noto Sans", "DejaVu Sans", "Helvetica")
    mono = pick(fam, "JetBrains Mono", "Ubuntu Mono", "DejaVu Sans Mono", "Liberation Mono", "Courier")
    F.update(body=(body, 10), bold=(body, 10, "bold"), small=(body, 9), smallb=(body, 9, "bold"),
             head=(disp, 22, "bold"), sub=(disp, 13, "bold"), huge=(disp, 28, "bold"), nav=(disp, 12, "bold"),
             mono=(mono, 10), monos=(mono, 9), station=(mono, 9, "bold"))


def style(root):
    s = ttk.Style(root)
    s.theme_use("clam")
    s.configure(".", background=C["panel"], foreground=C["text"], font=F["body"], bordercolor=C["border"],
                troughcolor=C["console"], focuscolor=C["accent"])
    s.configure("Treeview", background=C["panel"], fieldbackground=C["panel"], foreground=C["text"], rowheight=24, borderwidth=0)
    s.map("Treeview", background=[("selected", C["select"])], foreground=[("selected", C["text"])])
    s.configure("Treeview.Heading", background=C["panel2"], foreground=C["dim"], relief="flat", font=F["smallb"])
    s.map("Treeview.Heading", background=[("active", C["panel3"])])
    s.configure("Vertical.TScrollbar", background=C["panel3"], troughcolor=C["panel"], arrowcolor=C["dim"], bordercolor=C["panel"])
    s.configure("Horizontal.TScrollbar", background=C["panel3"], troughcolor=C["panel"], arrowcolor=C["dim"], bordercolor=C["panel"])
    for w in ("TCheckbutton", "TRadiobutton"):
        s.configure(w, background=C["panel"], foreground=C["text"], indicatorbackground=C["console"], indicatorcolor=C["console"])
        s.map(w, indicatorcolor=[("selected", C["accent"])], foreground=[("disabled", C["faint"])], background=[("active", C["panel"])])
    s.configure("TSpinbox", fieldbackground=C["panel2"], foreground=C["text"], arrowcolor=C["dim"], background=C["panel2"])
    s.configure("TCombobox", fieldbackground=C["panel2"], foreground=C["text"], arrowcolor=C["dim"], background=C["panel2"])
    s.map("TCombobox", fieldbackground=[("readonly", C["panel2"])], foreground=[("readonly", C["text"])])
    s.configure("TEntry", fieldbackground=C["console"], foreground=C["hazard"], insertcolor=C["hazard"])
    root.option_add("*TCombobox*Listbox.background", C["panel2"])
    root.option_add("*TCombobox*Listbox.foreground", C["text"])
    root.option_add("*TCombobox*Listbox.selectBackground", C["select"])


# ============================================================================ widgets

class Button(tk.Label):
    def __init__(self, master, text, command=None, kind="normal", width=None, **kw):
        super().__init__(master, text=text, font=F["bold"], padx=16, pady=6, cursor="hand2", bd=0,
                         highlightthickness=1, width=width or 0, **kw)
        self.kind, self.command, self._enabled, self._hover = kind, command, True, False
        self.bind("<Enter>", lambda e: self._set_hover(True))
        self.bind("<Leave>", lambda e: self._set_hover(False))
        self.bind("<Button-1>", self._click)
        self._paint()

    def _set_hover(self, h):
        self._hover = h
        self._paint()

    def _click(self, e):
        if self._enabled and self.command:
            self.command()

    def enable(self, on=True):
        self._enabled = bool(on)
        self.configure(cursor="hand2" if on else "arrow")
        self._paint()

    def _paint(self):
        if not self._enabled:
            bg, fg, bd = C["panel2"], C["faint"], C["border"]
        elif self.kind == "primary":
            bg, fg, bd = ("#ffa03c" if self._hover else C["accent"]), "#191006", C["accent_dark"]
        elif self.kind == "danger":
            bg, fg, bd = ("#fa5f4e" if self._hover else C["bad"]), "#ffffff", "#962014"
        else:
            bg, fg, bd = (C["panel3"] if self._hover else C["panel2"]), C["text"], (C["accent"] if self._hover else C["border"])
        self.configure(bg=bg, fg=fg, highlightbackground=bd, highlightcolor=bd)


class HazardBar(tk.Canvas):
    def __init__(self, master, h=7):
        super().__init__(master, height=h, bg="#141414", highlightthickness=0, bd=0)
        self.bind("<Configure>", self._draw)

    def _draw(self, e=None):
        self.delete("all")
        w, h = self.winfo_width(), self.winfo_height()
        x = -h
        while x < w + h:
            self.create_polygon(x, h, x + 14, h, x + 14 + h, 0, x + h, 0, fill=C["hazard"], outline="")
            x += 28


class Meter(tk.Canvas):
    def __init__(self, master, color=None):
        super().__init__(master, height=24, bg=C["bg"], highlightthickness=0, bd=0)
        self.value, self.caption, self.color = 0.0, "Ready", color or C["accent"]
        self.bind("<Configure>", lambda e: self.draw())

    def set(self, value, caption=None):
        self.value = max(0.0, min(1.0, value))
        if caption is not None:
            self.caption = caption
        self.draw()

    def draw(self):
        self.delete("all")
        w, h = self.winfo_width(), self.winfo_height()
        self.create_rectangle(0, 0, w - 1, h - 1, fill=C["console"], outline=C["border"])
        fill = int((w - 4) * self.value)
        x = 2
        while x < fill:
            self.create_rectangle(x, 3, min(x + 5, fill), h - 4, fill=self.color, outline="")
            x += 7
        self.create_text(w // 2, h // 2, text=self.caption, fill="#ffffff", font=F["smallb"])


class Console(tk.Frame):
    KINDS = {"normal": C["phosphor"], "dim": "#6ea078", "info": C["info"], "good": C["good"], "warn": C["warn"], "bad": C["bad"], "head": C["accent"]}

    def __init__(self, master, title):
        super().__init__(master, bg=C["console"], highlightthickness=1, highlightbackground=C["border"])
        head = tk.Frame(self, bg=C["panel2"], height=24)
        head.pack(fill="x")
        dots = tk.Canvas(head, width=50, height=22, bg=C["panel2"], highlightthickness=0)
        for i, c in enumerate((C["bad"], C["warn"], C["good"])):
            dots.create_oval(8 + i * 12, 7, 16 + i * 12, 15, fill=c, outline="")
        dots.pack(side="left")
        tk.Label(head, text=title, bg=C["panel2"], fg=C["dim"], font=F["station"]).pack(side="left")
        clr = tk.Label(head, text="clear", bg=C["panel2"], fg=C["dim"], font=F["small"], cursor="hand2")
        clr.pack(side="right", padx=8)
        clr.bind("<Button-1>", lambda e: self.text.delete("1.0", "end"))
        body = tk.Frame(self, bg=C["console"])
        body.pack(fill="both", expand=True)
        self.text = tk.Text(body, bg=C["console"], fg=C["phosphor"], font=F["mono"], bd=0, highlightthickness=0, wrap="none",
                            padx=8, pady=4, insertbackground=C["phosphor"])
        sb = ttk.Scrollbar(body, orient="vertical", command=self.text.yview)
        self.text.configure(yscrollcommand=sb.set)
        sb.pack(side="right", fill="y")
        self.text.pack(fill="both", expand=True)
        for k, col in self.KINDS.items():
            self.text.tag_configure(k, foreground=col)
        self.text.tag_configure("ts", foreground="#465a50")
        self.q = queue.Queue()
        self.after(120, self._pump)

    def log(self, msg, kind="normal"):
        self.q.put((msg, kind))

    def _pump(self):
        n = 0
        try:
            while n < 400:
                msg, kind = self.q.get_nowait()
                self.text.insert("end", datetime.datetime.now().strftime("%H:%M:%S") + "  ", "ts")
                self.text.insert("end", msg + "\n", kind if kind in self.KINDS else "normal")
                n += 1
        except queue.Empty:
            pass
        if n:
            if int(self.text.index("end-1c").split(".")[0]) > 6000:
                self.text.delete("1.0", "3000.0")
            self.text.see("end")
        self.after(120, self._pump)


class Card(tk.Frame):
    def __init__(self, master, title=None, stripe=None):
        super().__init__(master, bg=C["panel"], highlightthickness=1, highlightbackground=C["border"])
        if title:
            h = tk.Frame(self, bg=C["panel"])
            h.pack(fill="x", padx=12, pady=(10, 4))
            tk.Frame(h, bg=stripe or C["accent"], width=3, height=14).pack(side="left")
            tk.Label(h, text=title.upper(), bg=C["panel"], fg=C["dim"], font=F["smallb"]).pack(side="left", padx=6)
        self.body = tk.Frame(self, bg=C["panel"])
        self.body.pack(fill="both", expand=True, padx=12, pady=(0, 10))


class Notes(tk.Text):
    def __init__(self, master, **kw):
        super().__init__(master, bg=C["panel"], fg=C["text"], font=F["body"], bd=0, highlightthickness=0, wrap="word",
                         padx=2, pady=2, cursor="arrow", **kw)
        self.tag_configure("h", font=F["sub"], foreground=C["text"])
        self.tag_configure("sec", font=F["smallb"], foreground=C["accent"], spacing1=8)
        self.tag_configure("body", font=F["body"], foreground=C["text"])
        self.tag_configure("dim", font=F["small"], foreground=C["dim"])
        self.tag_configure("mono", font=F["monos"], foreground=C["dim"])
        self.tag_configure("warn", font=F["body"], foreground=C["warn"])
        for s, col in STATUS_COLOR.items():
            self.tag_configure("st_" + s, font=F["smallb"], foreground=col)
        self.configure(state="disabled")

    def clear(self):
        self.configure(state="normal")
        self.delete("1.0", "end")
        self.configure(state="disabled")

    def add(self, text, tag="body"):
        self.configure(state="normal")
        self.insert("end", text, tag)
        self.configure(state="disabled")
        return self

    def section(self, title, body):
        self.add("\n" + title.upper() + "\n", "sec").add(body + "\n", "body")


class CheckTree(tk.Frame):
    """Treeview with an optional check-box column and per-row status colouring."""

    def __init__(self, master, columns, check=True, height=10):
        super().__init__(master, bg=C["panel"])
        self.check = check
        cols = [c for c, _ in columns]
        self.tree = ttk.Treeview(self, columns=cols, show="headings", height=height, selectmode="browse")
        for c, w in columns:
            self.tree.heading(c, text=c.upper(), anchor="w")
            self.tree.column(c, width=w, anchor="w", stretch=(c == cols[-1]))
        sb = ttk.Scrollbar(self, orient="vertical", command=self.tree.yview)
        self.tree.configure(yscrollcommand=sb.set)
        sb.pack(side="right", fill="y")
        self.tree.pack(fill="both", expand=True)
        for s, col in STATUS_COLOR.items():
            self.tree.tag_configure("st_" + s, foreground=col)
        self.tree.tag_configure("na", foreground=C["faint"])
        self.objs, self.checked, self.on_toggle, self.can_check = {}, set(), None, None
        if check:
            self.tree.bind("<Button-1>", self._click, add="+")
            self.tree.bind("<space>", lambda e: self.toggle(self.tree.focus()))

    def _click(self, e):
        if self.tree.identify_region(e.x, e.y) == "cell" and self.tree.identify_column(e.x) == "#1":
            iid = self.tree.identify_row(e.y)
            if iid:
                self.toggle(iid)

    def toggle(self, iid, value=None):
        if not iid:
            return
        new = (iid not in self.checked) if value is None else value
        if new and self.can_check and not self.can_check(iid):
            return
        if new:
            self.checked.add(iid)
        else:
            self.checked.discard(iid)
        vals = list(self.tree.item(iid, "values"))
        vals[0] = ("☑ " if new else "☐ ") + vals[0][2:]
        self.tree.item(iid, values=vals)
        if self.on_toggle and value is None:
            self.on_toggle(iid)

    def add(self, obj, values, checked=False):
        vals = list(values)
        if self.check:
            vals[0] = ("☑ " if checked else "☐ ") + str(vals[0])
        iid = self.tree.insert("", "end", values=vals)
        self.objs[iid] = obj
        if checked:
            self.checked.add(iid)
        return iid

    def clear(self):
        self.tree.delete(*self.tree.get_children())
        self.objs.clear()
        self.checked.clear()

    def set(self, iid, col, value, status=None):
        vals = list(self.tree.item(iid, "values"))
        vals[col] = value
        self.tree.item(iid, values=vals)
        if status is not None:
            self.tree.item(iid, tags=("st_" + status,) if status in STATUS_COLOR else ("na",) if status == "na" else ())

    def selected(self):
        sel = self.tree.selection()
        return self.objs.get(sel[0]) if sel else None

    def checked_objs(self):
        return [self.objs[i] for i in self.tree.get_children() if i in self.checked]

    def iid_of(self, obj):
        return next((i for i, o in self.objs.items() if o is obj), None)


def spin(master, lo, hi, val, width=6):
    v = tk.IntVar(value=val)
    sp = ttk.Spinbox(master, from_=lo, to=hi, textvariable=v, width=width)
    return sp, v


def nut(canvas, cx, cy, r):
    pts = []
    for i in range(6):
        a = math.radians(60 * i)
        pts += [cx + r * math.cos(a), cy + r * math.sin(a)]
    canvas.create_polygon(pts, fill=C["accent"], outline="#783200", width=2)
    inner = []
    for i in range(6):
        a = math.radians(60 * i)
        inner += [cx + r * 0.82 * math.cos(a), cy + r * 0.82 * math.sin(a)]
    canvas.create_polygon(inner, fill="", outline="#ffc078", width=1)
    hr = r * 0.46
    canvas.create_oval(cx - hr, cy - hr, cx + hr, cy + hr, fill=C["bg"], outline="#ffa03c", width=2)


# ============================================================================ report prompt

def ask_report(root, results, title):
    if not results or all(r.status in (SKIP, STOPPED) for r in results):
        return
    w = tk.Toplevel(root, bg=C["panel"])
    w.title("Nuts & Bolts")
    w.transient(root)
    w.resizable(False, False)
    HazardBar(w).pack(fill="x")
    tk.Label(w, text=title.upper(), bg=C["panel"], fg=C["accent"], font=F["sub"]).pack(anchor="w", padx=20, pady=(16, 4))
    p = sum(r.status == PASS for r in results)
    wa = sum(r.status == WARN for r in results)
    f = sum(r.status in (FAIL, ERROR) for r in results)
    tk.Label(w, text=report.verdict(results), bg=C["panel"], fg=C["bad"] if f else C["warn"] if wa else C["good"], font=F["bold"]).pack(anchor="w", padx=20)
    tk.Label(w, text="{} passed   {} warnings   {} failed   ({} items)".format(p, wa, f, len(results)), bg=C["panel"], fg=C["text"]).pack(anchor="w", padx=20, pady=4)
    tk.Label(w, text="Would you like to save a report of what was found?", bg=C["panel"], fg=C["dim"]).pack(anchor="w", padx=20, pady=(12, 8))
    row = tk.Frame(w, bg=C["panel"])
    row.pack(fill="x", padx=20, pady=(4, 18))
    choice = []

    def pickc(c):
        choice.append(c)
        w.destroy()
    Button(row, "Save as PDF", lambda: pickc("pdf"), "primary").pack(side="left")
    Button(row, "Save as Text", lambda: pickc("txt")).pack(side="left", padx=8)
    Button(row, "Not now", w.destroy).pack(side="right")
    w.grab_set()
    root.wait_window(w)
    if choice:
        save_report(root, results, choice[0])


def save_report(root, results, kind):
    home = os.path.expanduser("~" + os.environ.get("SUDO_USER", "")) if os.environ.get("SUDO_USER") else os.path.expanduser("~")
    name = "NutsBolts_Report_{}_{}.{}".format(hardware.system.machine, datetime.datetime.now().strftime("%Y%m%d_%H%M"), kind)
    path = filedialog.asksaveasfilename(parent=root, title="Save Nuts & Bolts report", initialdir=home, initialfile=name,
                                        defaultextension="." + kind, filetypes=[("PDF document", "*.pdf")] if kind == "pdf" else [("Text file", "*.txt")])
    if not path:
        return
    try:
        if kind == "pdf":
            report.save_pdf(path, results)
        else:
            with open(path, "w") as f:
                f.write(report.text(results))
        uid, gid = os.environ.get("SUDO_UID") or os.environ.get("PKEXEC_UID"), os.environ.get("SUDO_GID")
        if uid and is_root():
            try:
                os.chown(path, int(uid), int(gid or uid))
            except OSError:
                pass
        if messagebox.askyesno("Nuts & Bolts", "Report saved to:\n{}\n\nOpen it now?".format(path), parent=root) and which("xdg-open"):
            subprocess.Popen(["xdg-open", path], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    except OSError as e:
        messagebox.showerror("Nuts & Bolts", "Could not save the report: {}".format(e), parent=root)


# ============================================================================ pages

class Page(tk.Frame):
    def __init__(self, app, station, title, subtitle):
        super().__init__(app.content, bg=C["bg"])
        self.app = app
        head = tk.Frame(self, bg=C["bg"])
        head.pack(fill="x", padx=18, pady=(8, 6))
        tk.Label(head, text=station, bg=C["bg"], fg=C["accent"], font=F["station"]).pack(anchor="w")
        tk.Label(head, text=title, bg=C["bg"], fg=C["text"], font=F["head"]).pack(anchor="w")
        tk.Label(head, text=subtitle, bg=C["bg"], fg=C["dim"], font=F["body"], anchor="w", justify="left").pack(anchor="w", fill="x")
        self.body = tk.Frame(self, bg=C["bg"])
        self.body.pack(fill="both", expand=True, padx=18, pady=(0, 14))

    def shown(self):
        pass

    def run_job(self, name, items, opt, console, meter, on_start=None, on_done=None, on_finish=None):
        eng = RunEngine(name, items, opt, console.log)
        if not eng.start():
            messagebox.showinfo("Nuts & Bolts", "Another job is already running: {}.\n\nStop it or wait for it to finish first.".format(Jobs.current), parent=self)
            return None

        def pump():
            try:
                while True:
                    ev, it, data = eng.events.get_nowait()
                    if ev == "start" and on_start:
                        on_start(it)
                    elif ev == "done" and on_done:
                        on_done(it, data)
                    elif ev == "finish":
                        meter.set(1 if not data else meter.value, "Stopped" if data else "Complete - {} item(s)".format(len(eng.results)))
                        if on_finish:
                            on_finish(eng.results, data)
                        return
            except queue.Empty:
                pass
            total, p = eng.progress()
            it = eng.items[min(eng.idx, len(eng.items) - 1)]
            sub = eng.ctx.sub if eng.ctx and eng.ctx.sub else ""
            meter.set(total, "[{}/{}]  {}{}   {:.0f}%".format(eng.idx + 1, len(eng.items), it.label, "  -  " + sub if sub else "", p * 100))
            self.after(150, pump)
        self.after(150, pump)
        return eng


class BenchPage(Page):
    def __init__(self, app, category, station, title, subtitle, tests):
        super().__init__(app, station, title, subtitle)
        self.category, self.tests, self.last, self.unsupported = category, tests, {}, set()
        bar = tk.Frame(self.body, bg=C["bg"])
        bar.pack(fill="x", pady=(0, 6))
        self.run_sel = Button(bar, "RUN SELECTED", lambda: self.run(False), "primary")
        self.run_all = Button(bar, "Run all", lambda: self.run(True))
        self.stop = Button(bar, "Stop", self.stop_job)
        self.stop.enable(False)
        for b in (self.run_sel, self.run_all, self.stop):
            b.pack(side="left", padx=(0, 8))
        Button(bar, "All", lambda: self.select_all(True)).pack(side="left", padx=(14, 4))
        Button(bar, "None", lambda: self.select_all(False)).pack(side="left")
        self.opts = {}
        specs = {"CPU": [("Torture time (s)", "cpu_seconds", 5, 3600, 20), ("Sustained load (s)", "sustain_seconds", 10, 3600, 60)],
                 "Memory": [("RAM to test (% of free)", "mem_percent", 5, 90, 50), ("Passes", "mem_passes", 1, 50, 1), ("Bit-fade wait (s)", "bitfade_seconds", 5, 3600, 30)],
                 "Storage": [("Benchmark MB", "bench_mb", 64, 16384, 512), ("Surface samples", "surface_samples", 100, 200000, 2000), ("Write-test MB", "write_mb", 64, 65536, 512)]}[category]
        for label, key, lo, hi, val in specs:
            tk.Label(bar, text=label, bg=C["bg"], fg=C["dim"], font=F["small"]).pack(side="left", padx=(14, 4))
            sp, var = spin(bar, lo, hi, val)
            sp.pack(side="left")
            self.opts[key] = var
        self.meter = Meter(self.body)
        self.meter.pack(fill="x", pady=(0, 8))
        self.console = Console(self.body, "TECH LOG  //  {} BENCH".format(category.upper()))
        self.console.pack(side="bottom", fill="x", pady=(10, 0))
        self.console.configure(height=220)
        self.console.pack_propagate(False)
        mid = tk.Frame(self.body, bg=C["bg"])
        mid.pack(fill="both", expand=True)
        notes_card = Card(mid, "Technician's notes")
        notes_card.pack(side="right", fill="both", padx=(10, 0))
        notes_card.configure(width=470)
        notes_card.pack_propagate(False)
        self.notes = Notes(notes_card.body)
        self.notes.pack(fill="both", expand=True)
        tc = Card(mid, "Drives & test procedures" if category == "Storage" else "Test procedures")
        tc.pack(side="left", fill="both", expand=True)
        self.disks = None
        if category == "Storage":
            tk.Label(tc.body, text="Tick the drives to test, then the procedures to run on them:", bg=C["panel"], fg=C["dim"], font=F["small"]).pack(anchor="w")
            self.disks = CheckTree(tc.body, [("Drive", 280), ("Type", 150), ("Size", 80), ("Mounted", 140)], height=4)
            self.disks.pack(fill="x", pady=(2, 10))
            self.disks.on_toggle = lambda iid: self.refresh_applicability()
        self.list = CheckTree(tc.body, [("Test", 320), ("Est. time", 100), ("Status", 80), ("Result", 240)])
        self.list.pack(fill="both", expand=True)
        for t in tests:
            self.list.add(t, (t.name, t.estimate, "-", ""), t.default_on)
        self.list.can_check = self._can_check
        self.list.tree.bind("<<TreeviewSelect>>", lambda e: self.show_notes(self.list.selected()))
        self.welcome()

    def welcome(self):
        n = self.notes
        n.clear()
        n.add(self.category.upper() + " BENCH\n", "h")
        n.add("Select any procedure to read what it does, whether it is safe, and how to read its results.\n", "dim")
        n.section("Getting started", "Tick procedures and press RUN SELECTED, or Run all. Progress shows in the meter and every step is written to the tech log. When the run finishes you will be asked whether to save a PDF or text report.")

    def _can_check(self, iid):
        t = self.list.objs[iid]
        if t in self.unsupported:
            messagebox.showinfo("Drive not supported", self.unsupported_text(t), parent=self)
            return False
        return True

    def select_all(self, on):
        for iid in self.list.tree.get_children():
            if not on or self.list.objs[iid] not in self.unsupported:
                self.list.toggle(iid, on)

    def shown(self):
        if self.disks is None:
            return
        keep = {d.name for d in self.disks.checked_objs()}
        first = not self.disks.objs
        self.disks.clear()
        for d in hardware.disks:
            self.disks.add(d, (d.title + ("  (system)" if d.is_system else ""), d.kind_name, fmt_bytes(d.size), d.mounts_text), first or d.name in keep)
        self.refresh_applicability()

    def unsupported_text(self, t):
        disks = self.disks.checked_objs() if self.disks else []
        lines = ['"{}" can\'t run on the selected drive(s):\n'.format(t.name)]
        if not disks:
            lines.append("  (no drive is ticked)")
        for d in disks:
            lines.append("  {} ({}): {}".format(d.path, d.kind_name, t.not_applicable(d) if t.not_applicable else "?"))
        ok = [d for d in hardware.disks if not (t.not_applicable and t.not_applicable(d))]
        lines.append("\nPlease pick a drive that this test supports, for example:\n" + "\n".join("  {} - {}".format(d.title, d.kind_name) for d in ok)
                     if ok else "\nNone of the drives in this PC are supported by this test.")
        return "\n".join(lines)

    def refresh_applicability(self):
        if self.disks is None:
            return
        disks = self.disks.checked_objs()
        for iid in self.list.tree.get_children():
            t = self.list.objs[iid]
            na = t.per_disk and (not disks or (t.not_applicable and all(t.not_applicable(d) for d in disks)))
            if na:
                self.unsupported.add(t)
                self.list.toggle(iid, False)
                self.list.set(iid, 2, "N/A", "na")
                self.list.set(iid, 3, "tick a drive first" if not disks else "not supported by the selected drive(s) - pick a supported drive")
            elif t in self.unsupported:
                self.unsupported.discard(t)
                self.list.toggle(iid, t.default_on)
                self.list.set(iid, 2, "-", "")
                self.list.set(iid, 3, "")
        sel = self.list.selected()
        if sel:
            self.show_notes(sel)

    def show_notes(self, t):
        if t is None:
            return
        n = self.notes
        n.clear()
        if t in self.unsupported:
            n.add("NOT AVAILABLE FOR THE SELECTED DRIVE(S)\n", "sec").add(self.unsupported_text(t) + "\n\n", "warn")
        n.add(t.name + "\n", "h")
        n.add("Estimated time: " + t.estimate + ("  (per drive)" if t.per_disk else "") + "\n", "dim")
        n.section("What this test does", t.what)
        n.section("Is it safe?", t.safety)
        n.section("Reading the results", t.reading)
        for r in self.last.get(t.id, []):
            n.add("\nLAST RESULT  ", "sec").add("[" + r.status + "] ", "st_" + r.status if r.status in STATUS_COLOR else "dim")
            n.add((r.target + ": " if r.target else "") + r.summary + "\n", "body")
            for d in r.details[:45]:
                n.add("  " + d + "\n", "mono")
            if r.recommendation:
                n.add("Recommendation: " + r.recommendation + "\n", "warn")

    def options(self):
        o = Options()
        for k, v in self.opts.items():
            try:
                setattr(o, k, int(v.get()))
            except (tk.TclError, ValueError):
                pass
        return o

    def stop_job(self):
        if RunEngine.current:
            RunEngine.current.stop()
        self.stop.enable(False)

    def run(self, all_tests):
        iids = [i for i in self.list.tree.get_children() if (all_tests or i in self.list.checked) and self.list.objs[i] not in self.unsupported]
        if not iids:
            messagebox.showinfo("Nuts & Bolts", "None of these procedures support the selected drive(s). Please pick a supported drive."
                                if self.unsupported and len(self.unsupported) == len(self.tests) else "Tick at least one test procedure first.", parent=self)
            return
        disks = self.disks.checked_objs() if self.disks else []
        if self.disks is not None and not disks:
            messagebox.showinfo("Nuts & Bolts", "Tick at least one drive to test.", parent=self)
            return
        items = []
        for iid in iids:
            t = self.list.objs[iid]
            if t.per_disk:
                for d in disks:
                    na = t.not_applicable(d) if t.not_applicable else None
                    if na:
                        self.console.log('Skipping "{}" on {}: {}'.format(t.name, d.path, na), "warn")
                    else:
                        items.append(Item(t, d))
            else:
                items.append(Item(t))
            self.last[t.id] = []
            self.list.set(iid, 2, "QUEUED", "")
            self.list.set(iid, 3, "")

        def start(it):
            iid = self.list.iid_of(it.test)
            if iid:
                self.list.set(iid, 2, "RUNNING", RUNNING)

        def done(it, r):
            self.last[it.test.id].append(r)
            iid = self.list.iid_of(it.test)
            if iid:
                rs = self.last[it.test.id]
                worst = max(rs, key=lambda x: SEVERITY.get(x.status, 0))
                self.list.set(iid, 2, worst.status, worst.status)
                self.list.set(iid, 3, " | ".join("{}: {}".format(x.target.split(":")[0].replace("Disk ", ""), x.status) for x in rs) if len(rs) > 1 else worst.summary)
                if self.list.selected() is it.test:
                    self.show_notes(it.test)

        def finish(results, cancelled):
            self.run_sel.enable(True)
            self.run_all.enable(True)
            self.stop.enable(False)
            for iid in self.list.tree.get_children():
                if self.list.tree.item(iid, "values")[2] in ("QUEUED", "RUNNING"):
                    self.list.set(iid, 2, "-", "")
            ask_report(self.app.root, results, "{} inspection {}".format(self.category, "stopped" if cancelled else "complete"))

        if self.run_job(self.category + " Bench", items, self.options(), self.console, self.meter, start, done, finish):
            self.run_sel.enable(False)
            self.run_all.enable(False)
            self.stop.enable(True)


class WorkbenchPage(Page):
    def __init__(self, app):
        super().__init__(app, "STATION 01  //  WORKBENCH", "Inspection Workbench", "Everything Nuts & Bolts found inside this PC, plus a one-click quick inspection.")
        top = tk.Frame(self.body, bg=C["bg"])
        top.pack(fill="x", pady=(0, 10))
        self.cards = {}
        for i, (k, title, stripe) in enumerate((("cpu", "Processor", C["accent"]), ("mem", "Memory", C["info"]), ("sys", "System", C["good"]))):
            c = Card(top, title, stripe)
            c.grid(row=0, column=i, sticky="nsew", padx=(0 if i == 0 else 10, 0))
            top.columnconfigure(i, weight=1, uniform="c")
            lbl = tk.Label(c.body, bg=C["panel"], fg=C["text"], font=F["body"], justify="left", anchor="nw", wraplength=380)
            lbl.pack(fill="both", expand=True)
            self.cards[k] = lbl
        if not is_root():
            warn = tk.Frame(self.body, bg="#3a1d1a", highlightthickness=1, highlightbackground=C["bad"])
            warn.pack(fill="x", pady=(0, 10))
            tk.Label(warn, text="Not running as root - drive health, raw-sector tests and repair tools need administrator access.",
                     bg="#3a1d1a", fg=C["text"]).pack(side="left", padx=10, pady=8)
            Button(warn, "Restart as root", app.restart_as_root, "primary").pack(side="right", padx=8, pady=6)
        bar = tk.Frame(self.body, bg=C["bg"])
        bar.pack(fill="x")
        self.quick_b = Button(bar, "QUICK INSPECTION", self.quick, "primary")
        self.quick_b.pack(side="left")
        self.stop_b = Button(bar, "Stop", lambda: RunEngine.current and RunEngine.current.stop())
        self.stop_b.enable(False)
        self.stop_b.pack(side="left", padx=8)
        Button(bar, "Rescan hardware", self.rescan).pack(side="left")
        tk.Label(bar, text="Fast health check (~2-4 min): CPU ID + 10 s torture + error log, RAM inventory + random-pattern test,\n"
                           "SMART / NVMe health, surface sample and kernel error log for every drive.",
                 bg=C["bg"], fg=C["dim"], font=F["small"], justify="left").pack(side="left", padx=12)
        self.meter = Meter(self.body)
        self.meter.pack(fill="x", pady=8)
        self.console = Console(self.body, "TECH LOG  //  WORKBENCH")
        self.console.pack(side="bottom", fill="x", pady=(10, 0))
        self.console.configure(height=200)
        self.console.pack_propagate(False)
        dc = Card(self.body, "Storage devices")
        dc.pack(fill="both", expand=True)
        self.disks = CheckTree(dc.body, [("Device", 90), ("Model", 250), ("Type", 160), ("Bus", 70), ("Capacity", 90), ("Mounted", 160), ("Notes", 220)], check=False)
        self.disks.pack(fill="both", expand=True)
        self.console.log("Nuts & Bolts {} ready. {} drive(s), {} logical CPUs, {} RAM detected.".format(
            __version__, len(hardware.disks), hardware.system.threads, fmt_bytes(hardware.system.ram_total, True)), "info")

    def shown(self):
        s = hardware.system
        self.cards["cpu"].configure(text="{}\n{} cores / {} threads\nMax {} MHz\nL2 {} KB  |  L3 {:.0f} MB".format(s.cpu, s.cores, s.threads, s.max_mhz, s.l2_kb, s.l3_kb / 1024.0))
        avail = 0
        for line in open("/proc/meminfo"):
            if line.startswith("MemAvailable:"):
                avail = int(line.split()[1]) * 1024
        self.cards["mem"].configure(text="{} installed\n{} module(s)\n{} free right now\n{:.0f}% in use".format(
            fmt_bytes(s.ram_total, True), s.ram_modules or "? (needs root)", fmt_bytes(avail, True), 100 - 100.0 * avail / max(1, s.ram_total)))
        self.cards["sys"].configure(text="{}\n{}\nBoard: {}\nBIOS: {}\nUp {}".format(s.machine, s.os, s.board or "?", s.bios or "?", fmt_dur(s.uptime)))
        self.disks.clear()
        for d in hardware.disks:
            iid = self.disks.add(d, (d.path, d.model, d.kind_name, d.bus_name, fmt_bytes(d.size), d.mounts_text,
                                     "System disk - protected from wipes" if d.is_system else "Removable" if d.removable else ""))

    def rescan(self):
        if Jobs.busy():
            messagebox.showinfo("Nuts & Bolts", "Wait for the running job to finish first.", parent=self)
            return
        hardware.refresh_all()
        self.app.refresh_pages()
        self.console.log("Hardware rescanned: {} drive(s) found.".format(len(hardware.disks)), "info")

    def quick(self):
        items = [Item(catalog.by_id(i)) for i in ("cpu.id", "cpu.int", "cpu.mce", "mem.inv", "mem.random", "mem.edac")]
        for d in hardware.disks:
            for i in ("sto.id", "sto.smart", "sto.nvme", "sto.surface", "sto.log"):
                t = catalog.by_id(i)
                if not (t.not_applicable and t.not_applicable(d)):
                    items.append(Item(t, d))

        def fin(results, cancelled):
            self.quick_b.enable(True)
            self.stop_b.enable(False)
            ask_report(self.app.root, results, "Quick inspection " + ("stopped" if cancelled else "complete"))
        if self.run_job("Quick Inspection", items, Options(cpu_seconds=10, mem_percent=25, surface_samples=400), self.console, self.meter, on_finish=fin):
            self.quick_b.enable(False)
            self.stop_b.enable(True)


class RepairPage(Page):
    def __init__(self, app):
        super().__init__(app, "STATION 05  //  REPAIR TOOLBOX", "Repair Toolbox", "Hardware-safe fixes for the problems the benches can find. Every tool explains exactly what it changes before it runs.")
        self.tools = tools.build_tools()
        self.console = Console(self.body, "TECH LOG  //  REPAIR TOOLBOX")
        self.console.pack(side="bottom", fill="x", pady=(10, 0))
        self.console.configure(height=220)
        self.console.pack_propagate(False)
        self.meter = Meter(self.body)
        self.meter.pack(side="bottom", fill="x", pady=(10, 0))
        rc = Card(self.body, "Technician's notes")
        rc.pack(side="right", fill="both", padx=(10, 0))
        rc.configure(width=520)
        rc.pack_propagate(False)
        act = tk.Frame(rc.body, bg=C["panel"])
        act.pack(side="bottom", fill="x", pady=(8, 0))
        tk.Label(act, text="Target:", bg=C["panel"], fg=C["dim"], font=F["smallb"]).pack(anchor="w")
        self.target = ttk.Combobox(act, state="readonly", width=56)
        self.target.pack(anchor="w", fill="x")
        self.target.bind("<<ComboboxSelected>>", lambda e: self.check_support())
        self.support = tk.Label(act, bg=C["panel"], fg=C["warn"], font=F["small"], justify="left", wraplength=470, anchor="w")
        self.support.pack(anchor="w", fill="x", pady=4)
        row = tk.Frame(act, bg=C["panel"])
        row.pack(anchor="w")
        self.run_b = Button(row, "RUN TOOL", self.run, "primary")
        self.run_b.pack(side="left")
        self.stop_b = Button(row, "Stop", lambda: RunEngine.current and RunEngine.current.stop())
        self.stop_b.enable(False)
        self.stop_b.pack(side="left", padx=8)
        self.notes = Notes(rc.body)
        self.notes.pack(fill="both", expand=True)
        lc = Card(self.body, "Tools")
        lc.pack(side="left", fill="both", expand=True)
        self.list = CheckTree(lc.body, [("Tool", 360), ("Target", 90), ("Last result", 120)], check=False)
        self.list.pack(fill="both", expand=True)
        for t in self.tools:
            self.list.add(t, (t.name, t.target, "-"))
        self.list.tree.bind("<<TreeviewSelect>>", lambda e: self.select())
        self.targets = []
        first = self.list.tree.get_children()[0]
        self.list.tree.selection_set(first)

    def shown(self):
        self.select()

    def select(self):
        t = self.list.selected()
        if t is None:
            return
        n = self.notes
        n.clear()
        n.add(t.name + "\n", "h")
        n.section("What it does", t.what)
        n.section("Is it safe?", t.safety)
        n.section("When to use it", t.when)
        if t.target == tools.VOLUME:
            self.targets = [(v, "{}  ({})  - {}".format(v.path, v.fstype or "no filesystem", ", ".join(v.mountpoints) or "not mounted")) for d in hardware.disks for v in d.volumes]
        elif t.target == tools.DISK:
            self.targets = [(d, d.summary) for d in hardware.disks]
        else:
            self.targets = [(None, "Whole system")]
        self.target.configure(values=[x[1] for x in self.targets], state="readonly" if t.target != tools.SYSTEM else "disabled")
        first_ok = next((i for i, (o, _) in enumerate(self.targets) if self.problem(t, o) is None), 0)
        if self.targets:
            self.target.current(first_ok)
        else:
            self.target.set("")
        self.check_support()

    def cur_target(self):
        i = self.target.current()
        return self.targets[i][0] if 0 <= i < len(self.targets) else None

    def problem(self, t, obj):
        if t.target != tools.SYSTEM:
            if not self.targets:
                return "No {}s were found, so this tool has nothing it can work on.".format("partition" if t.target == tools.VOLUME else "drive")
            if obj is None:
                return "Choose a target first."
        if not is_root():
            return "Repair tools need root. Use 'Restart as root' on the Workbench."
        return t.supports(obj) if t.supports else None

    def check_support(self):
        t = self.list.selected()
        if t is None:
            return
        why = self.problem(t, self.cur_target())
        if why is None:
            self.support.configure(text="")
            self.run_b.enable(not Jobs.busy())
        else:
            any_ok = any(self.problem(t, o) is None for o, _ in self.targets)
            noun = "partition" if t.target == tools.VOLUME else "drive"
            self.support.configure(text="Not available for this target: " + why +
                                   ("\nPlease pick a {} this tool supports.".format(noun) if any_ok and t.target != tools.SYSTEM else ""))
            self.run_b.enable(False)

    def run(self):
        t = self.list.selected()
        obj = self.cur_target()
        why = self.problem(t, obj)
        if why:
            messagebox.showinfo("Unsupported target", '"{}" can\'t be used here:\n\n{}\n\nPlease pick a target that this tool supports.'.format(t.name, why), parent=self)
            return
        where = self.target.get()
        if not messagebox.askyesno("Confirm repair", 'Run "{}"{}?\n\n{}'.format(t.name, " on " + where if t.target != tools.SYSTEM else "", t.safety), parent=self):
            return
        td = TestDef(t.id, "Repair", t.name, "", t.what, t.safety, "", t.run)
        it = Item(td, obj if t.target == tools.DISK else None, obj if t.target == tools.VOLUME else None)
        iid = self.list.iid_of(t)

        def fin(results, cancelled):
            self.stop_b.enable(False)
            if results:
                r = results[0]
                self.list.set(iid, 2, r.status, r.status)
                self.notes.add("\nRESULT  ", "sec").add("[" + r.status + "] ", "st_" + r.status if r.status in STATUS_COLOR else "dim").add(r.summary + "\n")
                if r.recommendation:
                    self.notes.add(r.recommendation + "\n", "warn")
            if t.id in ("fix.rescan", "fix.rw", "fix.fsck"):
                hardware.refresh_disks()
            self.check_support()
        if self.run_job(t.name, [it], Options(), self.console, self.meter, on_finish=fin):
            self.list.set(iid, 2, "RUNNING", RUNNING)
            self.run_b.enable(False)
            self.stop_b.enable(True)


class WipePage(Page):
    METHODS = (tools.ZERO, tools.NVME_FORMAT, tools.ATA_ERASE, tools.DISCARD)
    LABELS = {tools.ZERO: "Zero-Fill every sector (all drive types)", tools.NVME_FORMAT: "NVMe Format - firmware User Data Erase (NVMe)",
              tools.ATA_ERASE: "ATA Secure Erase - firmware erase (SATA, via hdparm)", tools.DISCARD: "Full-device TRIM wipe (SSD, via blkdiscard)"}

    def __init__(self, app):
        super().__init__(app, "STATION 06  //  LOW-LEVEL FORMAT", "Low-Level Format (Drive Wipe)",
                         "Erases a whole drive back to a blank, factory-like state using the deepest method the drive supports. DESTROYS ALL DATA on the chosen drive.")
        HazardBar(self.body).pack(fill="x", pady=(0, 10))
        self.console = Console(self.body, "TECH LOG  //  LOW-LEVEL FORMAT")
        self.console.pack(side="bottom", fill="x", pady=(10, 0))
        self.console.configure(height=190)
        self.console.pack_propagate(False)
        self.meter = Meter(self.body, C["bad"])
        self.meter.pack(side="bottom", fill="x", pady=(10, 0))
        self.meter.set(0, "Idle")
        rc = Card(self.body, "Wipe procedure", C["bad"])
        rc.pack(side="right", fill="both", padx=(10, 0))
        rc.configure(width=520)
        rc.pack_propagate(False)
        self.method = tk.StringVar(value=tools.ZERO)
        self.radios = {}
        for m in self.METHODS:
            rb = ttk.Radiobutton(rc.body, text=self.LABELS[m], variable=self.method, value=m, command=self.refresh_state)
            rb.pack(anchor="w", pady=(6, 0))
            self.radios[m] = rb
            if m == tools.ZERO:
                self.verify = tk.BooleanVar(value=True)
                self.verify_cb = ttk.Checkbutton(rc.body, text="Verify: read back every sector afterwards (doubles the time)", variable=self.verify)
                self.verify_cb.pack(anchor="w", padx=(22, 0))
        self.repart = tk.BooleanVar(value=True)
        ttk.Checkbutton(rc.body, text="When finished, create a new GPT partition and filesystem", variable=self.repart).pack(anchor="w", pady=(12, 0))
        self.advice = tk.Label(rc.body, bg=C["panel"], fg=C["dim"], font=F["small"], justify="left", wraplength=480, anchor="w")
        self.advice.pack(anchor="w", fill="x", pady=(10, 0))
        self.confirm_l = tk.Label(rc.body, text="Select a drive first.", bg=C["panel"], fg=C["hazard"], font=F["bold"])
        self.confirm_l.pack(anchor="w", pady=(14, 4))
        self.confirm = tk.StringVar()
        self.confirm.trace_add("write", lambda *a: self.refresh_state())
        ttk.Entry(rc.body, textvariable=self.confirm, width=24, font=F["mono"]).pack(anchor="w")
        row = tk.Frame(rc.body, bg=C["panel"])
        row.pack(anchor="w", pady=(14, 0))
        self.start_b = Button(row, "START WIPE", self.start, "danger")
        self.start_b.pack(side="left")
        self.start_b.enable(False)
        self.stop_b = Button(row, "Stop", self.stop)
        self.stop_b.enable(False)
        self.stop_b.pack(side="left", padx=8)
        self.stats = tk.Label(rc.body, bg=C["panel"], fg=C["text"], font=F["mono"], justify="left", anchor="w")
        self.stats.pack(anchor="w", pady=(14, 0))
        lc = Card(self.body, "Choose a drive", C["bad"])
        lc.pack(side="left", fill="both", expand=True)
        self.list = CheckTree(lc.body, [("Disk", 90), ("Model", 220), ("Type", 150), ("Size", 80), ("Status", 220)], check=False, height=6)
        self.list.pack(fill="x")
        self.list.tree.bind("<<TreeviewSelect>>", lambda e: self.refresh_state())
        info = Notes(lc.body)
        info.pack(fill="both", expand=True, pady=(10, 0))
        info.add('ABOUT "LOW-LEVEL FORMAT"\n', "sec")
        info.add("A true factory low-level format (writing servo tracks and sector headers onto the platters) has been impossible outside the factory since the early 1990s; drives no longer accept that command. What every 'LLF tool' really does today, and what Nuts & Bolts does, is one of these:\n\n")
        info.add("- Zero-Fill writes zeros to every addressable sector; the drive firmware swaps weak sectors for spares as it goes. Best for HDDs, USB sticks and memory cards.\n")
        info.add("- NVMe Format / ATA Secure Erase ask the drive's own firmware to erase every cell, including spare areas - fast and complete for SSDs.\n")
        info.add("- Full-device TRIM tells an SSD every block is free. Fast, zero wear.\n\n")
        info.add("None of these harm the hardware. They destroy the data. Any disk holding /, /boot, swap or this program is locked out.", "warn")
        self.ps = None
        self.after(500, self.tick)

    def shown(self):
        self.list.clear()
        for d in hardware.disks:
            iid = self.list.add(d, (d.path, d.model, d.kind_name, fmt_bytes(d.size), "PROTECTED - system disk" if d.is_system else "eligible"))
            self.list.set(iid, 4, "PROTECTED - system disk" if d.is_system else "eligible", FAIL if d.is_system else PASS)
        self.refresh_state()

    def refresh_state(self):
        d = self.list.selected()
        if d is None:
            for rb in self.radios.values():
                rb.state(["disabled"])
            self.confirm_l.configure(text="Select a drive first.")
            self.advice.configure(text="", fg=C["dim"])
            self.start_b.enable(False)
            return
        if not is_root():
            for rb in self.radios.values():
                rb.state(["disabled"])
            self.confirm_l.configure(text="Needs root.")
            self.advice.configure(text="Wiping drives needs administrator access. Use 'Restart as root' on the Workbench.", fg=C["warn"])
            self.start_b.enable(False)
            return
        if d.is_system:
            for rb in self.radios.values():
                rb.state(["disabled"])
            self.confirm_l.configure(text="Not supported - protected system disk.")
            self.advice.configure(text="{} can't be wiped: {}. A disk Linux is running from cannot be wiped while it runs.\n\nPlease pick a different (non-system) drive, or boot a live USB to wipe this one.".format(d.path, d.system_reason), fg=C["warn"])
            self.start_b.enable(False)
            return
        reasons = {m: tools.method_support(d, m) for m in self.METHODS}
        for m, rb in self.radios.items():
            rb.state(["!disabled"] if reasons[m] is None else ["disabled"])
        if reasons.get(self.method.get()):
            self.method.set(tools.NVME_FORMAT if reasons[tools.NVME_FORMAT] is None else tools.ZERO)
        self.verify_cb.state(["!disabled"] if self.method.get() == tools.ZERO else ["disabled"])
        if d.is_mechanical:
            a = "Mechanical drive: Zero-Fill is the right choice (~2-3 hours per TB, double with verify). Weak sectors get remapped while it writes."
        elif d.is_nvme:
            a = "NVMe SSD: NVMe Format is best (fast, erases spare areas, no wear). Zero-Fill works but costs a full drive-write of endurance."
        elif d.kind == hardware.SSD:
            a = "SATA SSD: ATA Secure Erase or TRIM wipe are best. Zero-Fill works but costs a full drive-write of endurance."
        else:
            a = "Flash media / unknown type: Zero-Fill works on every drive."
        off = ["{} is unavailable: {}".format(m, r) for m, r in reasons.items() if r]
        if off:
            a += "\n\n" + "\n".join(off) + "\nTo use a greyed-out method, please pick a drive that supports it."
        self.advice.configure(text=a, fg=C["dim"])
        code = "ERASE " + d.name
        self.confirm_l.configure(text="Type  {}  to arm the wipe:".format(code))
        self.start_b.enable(not Jobs.busy() and self.confirm.get().strip().upper() == code)

    def tick(self):
        p = self.ps
        if p:
            el = time.time() - p.began
            eta = fmt_dur((p.total - p.done) / 1e6 / p.mbps) if p.mbps > 0 and p.total > p.done else "-"
            self.stats.configure(text="Phase:    {}\nProgress: {} / {}\nSpeed:    {:.0f} MB/s\nElapsed:  {}\nETA:      {}\nErrors:   {}".format(
                p.phase, fmt_bytes(p.done), fmt_bytes(p.total), p.mbps, fmt_dur(el), eta, p.errors))
        self.after(500, self.tick)

    def stop(self):
        if RunEngine.current and messagebox.askyesno("Stop wipe", "Stop the wipe? The drive will be left partially erased.", parent=self):
            RunEngine.current.stop()

    def start(self):
        d = self.list.selected()
        m = self.method.get()
        why = tools.method_support(d, m) if d else "Select a drive."
        if why:
            messagebox.showinfo("Drive not supported", why + "\n\nPlease pick a drive this method supports.", parent=self)
            return
        if not messagebox.askyesno("Low-level format", "FINAL WARNING\n\nEvery file and partition on\n\n   {}  {}  ({})\n   mounted: {}\n\nwill be permanently destroyed using {}. This cannot be undone.\n\nContinue?".format(
                d.path, d.model, fmt_bytes(d.size), d.mounts_text, m), icon="warning", default="no", parent=self):
            return
        self.ps = tools.Stats()
        ps, verify, repart = self.ps, self.verify.get(), self.repart.get()
        td = TestDef("llf", "Low-Level Format", "Low-Level Format ({})".format(m), "", "Whole-drive wipe: signatures removed, then {}.".format(m), "", "",
                     lambda c: tools.wipe(c, m, verify, repart, ps))
        self.confirm.set("")

        def fin(results, cancelled):
            self.stop_b.enable(False)
            hardware.refresh_disks()
            self.shown()
            ask_report(self.app.root, results, "Low-level format " + ("stopped" if cancelled else "finished"))
        if self.run_job("Low-Level Format", [Item(td, d)], Options(), self.console, self.meter, on_finish=fin):
            self.start_b.enable(False)
            self.stop_b.enable(True)


class SectorMap(tk.Canvas):
    def __init__(self, master):
        super().__init__(master, bg=C["console"], highlightthickness=0)
        self.state = tools.SurfaceState()
        self.rects, self.shown_vals, self.cursor = [], bytearray(tools.CELLS), None
        self.bind("<Configure>", lambda e: self.build())
        self.blink = False
        self.after(400, self.refresh)

    def build(self):
        self.delete("all")
        w, h = self.winfo_width() - 16, self.winfo_height() - 16
        if w < 20 or h < 20:
            return
        n = tools.CELLS
        cell = 3
        for s in range(16, 2, -1):
            cols = w // s
            if cols and math.ceil(n / cols) * s <= h:
                cell = s
                break
        cols = max(1, w // cell)
        self.rects = []
        for i in range(n):
            x, y = 8 + (i % cols) * cell, 8 + (i // cols) * cell
            self.rects.append(self.create_rectangle(x, y, x + cell - 1, y + cell - 1, fill=MAP_COLORS[self.state.map[i]], outline=""))
        self.shown_vals = bytearray(self.state.map)
        self.cursor = None

    def set_state(self, st):
        self.state = st
        self.build()

    def refresh(self):
        st = self.state
        if self.rects:
            for i in range(tools.CELLS):
                v = st.map[i]
                if v != self.shown_vals[i]:
                    self.itemconfigure(self.rects[i], fill=MAP_COLORS[min(7, v)])
                    self.shown_vals[i] = v
            if self.cursor is not None:
                self.itemconfigure(self.rects[self.cursor], fill=MAP_COLORS[min(7, st.map[self.cursor])])
                self.cursor = None
            if st.end > st.start and st.start < st.pos < st.end:
                c = (st.pos - st.start) * tools.CELLS // (st.end - st.start)
                if 0 <= c < tools.CELLS:
                    self.blink = not self.blink
                    self.itemconfigure(self.rects[c], fill="#ffffff" if self.blink else C["accent"])
                    self.cursor = c
        self.after(400, self.refresh)


class PlatterPage(Page):
    MODES = ((tools.SCAN, "1. Surface Scan (read-only)", "Reads every sector, timing each block. Maps good, slow, weak and unreadable areas. Changes nothing - safe on any drive, including the system disk."),
             (tools.RECOVER, "2. Sector Recovery", "Scan, plus every unreadable sector is retried up to N times, moving the heads away and back between attempts. Recovered data is written back so the drive can relocate it to a healthy spare. Very slow blocks are rewritten too."),
             (tools.REFRESH, "3. Magnetic Refresh", "Reads each 1 MB block, writes the identical data straight back and verifies it - re-magnetizing weak bits at full strength before they fade, and forcing the drive to remap anything it can no longer hold. Includes Sector Recovery."),
             (tools.DEEP, "4. Deep Refresh (bit-flip exercise)", "Like Magnetic Refresh, but every block is first written INVERTED and verified, then restored and verified, so every magnetic domain flips both ways. A crash journal lets an interrupted block be restored on next launch. Twice as slow."))

    def __init__(self, app):
        super().__init__(app, "STATION 07  //  PLATTER DOCTOR", "Platter Doctor",
                         "Low-level surface maintenance and data recovery for mechanical hard drives, working sector-by-sector beneath the filesystem.")
        self.console = Console(self.body, "TECH LOG  //  PLATTER DOCTOR")
        self.console.pack(side="bottom", fill="x", pady=(10, 0))
        self.console.configure(height=150)
        self.console.pack_propagate(False)
        self.meter = Meter(self.body)
        self.meter.pack(side="bottom", fill="x", pady=(10, 0))
        self.meter.set(0, "Idle")
        lc = Card(self.body, "Patient & procedure")
        lc.pack(side="left", fill="y", padx=(0, 10))
        lc.configure(width=500)
        lc.pack_propagate(False)
        b = lc.body
        self.list = CheckTree(b, [("Disk", 80), ("Model", 200), ("Type", 140)], check=False, height=3)
        self.list.pack(fill="x")
        self.list.tree.bind("<<TreeviewSelect>>", lambda e: self.check_modes())
        self.show_all = tk.BooleanVar(value=False)
        ttk.Checkbutton(b, text="Show non-mechanical drives (not recommended)", variable=self.show_all, command=self.shown).pack(anchor="w", pady=(4, 0))
        self.mode = tk.StringVar(value=tools.SCAN)
        self.radios = {}
        for m, title, desc in self.MODES:
            rb = ttk.Radiobutton(b, text=title, variable=self.mode, value=m, command=self.show_desc)
            rb.pack(anchor="w", pady=(6, 0))
            self.radios[m] = rb
        self.desc = tk.Label(b, bg=C["panel2"], fg=C["text"], font=F["small"], wraplength=450, justify="left", anchor="nw", padx=8, pady=6)
        self.desc.pack(anchor="w", fill="x", pady=(8, 0))
        self.show_desc()
        self.mode_msg = tk.Label(b, bg=C["panel"], fg=C["warn"], font=F["small"], wraplength=460, justify="left")
        self.mode_msg.pack(anchor="w", pady=(8, 0))
        opt = tk.Frame(b, bg=C["panel"])
        # opt, zero_cb and row are packed later, pinned to the bottom so they never fall off-screen
        self.retries_sp, self.retries = self._opt(opt, "Retries", 1, 100, 8)
        self.from_sp, self.from_pct = self._opt(opt, "From %", 0, 99, 0)
        self.to_sp, self.to_pct = self._opt(opt, "To %", 1, 100, 100)
        self.zero_bad = tk.BooleanVar(value=False)
        self.zero_cb = ttk.Checkbutton(b, text="Zero-fill sectors that stay unreadable (forces remapping;\ntheir contents are already lost)", variable=self.zero_bad)
        row = tk.Frame(b, bg=C["panel"])
        row.pack(side="bottom", anchor="w", pady=(10, 0), before=self.list)
        self.zero_cb.pack(side="bottom", anchor="w", pady=(6, 0), before=self.list)
        opt.pack(side="bottom", anchor="w", pady=(8, 0), before=self.list)
        self.start_b = Button(row, "START PROCEDURE", self.start, "primary")
        self.start_b.pack(side="left")
        self.stop_b = Button(row, "Stop", lambda: RunEngine.current and RunEngine.current.stop())
        self.stop_b.enable(False)
        self.stop_b.pack(side="left", padx=8)
        rc = Card(self.body, "Surface map")
        rc.pack(side="left", fill="both", expand=True)
        tiles = tk.Frame(rc.body, bg=C["panel"])
        tiles.pack(fill="x")
        self.tiles = {}
        for i, (name, col) in enumerate((("Position", C["accent"]), ("Speed", C["accent"]), ("Elapsed", C["dim"]), ("ETA", C["dim"]), ("Slow", MAP_COLORS[3]),
                                         ("Very slow", MAP_COLORS[4]), ("Unreadable", MAP_COLORS[7]), ("Recovered", MAP_COLORS[5]), ("Remapped", MAP_COLORS[6]), ("Refreshed", MAP_COLORS[2]))):
            f = tk.Frame(tiles, bg=C["panel2"], highlightthickness=0)
            f.grid(row=i // 5, column=i % 5, sticky="nsew", padx=(0, 6), pady=(0, 6))
            tiles.columnconfigure(i % 5, weight=1)
            tk.Frame(f, bg=col, width=3).pack(side="left", fill="y")
            tk.Label(f, text=name.upper(), bg=C["panel2"], fg=C["dim"], font=F["station"]).pack(anchor="w", padx=6, pady=(4, 0))
            v = tk.Label(f, text="-", bg=C["panel2"], fg=C["text"], font=F["sub"])
            v.pack(anchor="w", padx=6, pady=(0, 4))
            self.tiles[name] = v
        legend = tk.Frame(rc.body, bg=C["panel"])
        legend.pack(side="bottom", fill="x", pady=(6, 0))
        for i, nm in enumerate(tools.STATE_NAMES):
            tk.Frame(legend, bg=MAP_COLORS[i], width=10, height=10).pack(side="left", padx=(0 if i == 0 else 7, 3))
            tk.Label(legend, text=nm, bg=C["panel"], fg=C["dim"], font=F["small"]).pack(side="left")
        self.map = SectorMap(rc.body)
        self.map.pack(fill="both", expand=True, pady=4)
        self.st = self.map.state
        self.after(400, self.stats)

    def show_desc(self):
        m = self.mode.get()
        self.desc.configure(text=next(d for k, _, d in self.MODES if k == m))

    def _opt(self, master, label, lo, hi, val):
        tk.Label(master, text=label, bg=C["panel"], fg=C["dim"], font=F["small"]).pack(side="left", padx=(0, 4))
        sp, v = spin(master, lo, hi, val, 5)
        sp.pack(side="left", padx=(0, 12))
        return sp, v

    def shown(self):
        self.list.clear()
        for d in hardware.disks:
            if self.show_all.get() or d.is_mechanical or d.kind == hardware.UNKNOWN:
                self.list.add(d, (d.path, d.model + (" (system)" if d.is_system else ""), d.kind_name))
        kids = self.list.tree.get_children()
        if kids:
            self.list.tree.selection_set(kids[0])
        else:
            self.console.log("No mechanical hard drives detected. Tick 'Show non-mechanical drives' to run a read-only Surface Scan on SSDs/flash.", "warn")
        self.check_modes()

    def write_block(self, d):
        if not is_root():
            return "Platter Doctor needs root for raw sector access. Use 'Restart as root' on the Workbench."
        return tools.write_block_reason(d)

    def check_modes(self):
        d = self.list.selected()
        if d is None:
            for rb in self.radios.values():
                rb.state(["disabled"])
            self.start_b.enable(False)
            self.mode_msg.configure(text="No mechanical hard drive found. Tick 'Show non-mechanical drives' for a read-only scan."
                                    if not self.list.tree.get_children() else "Pick a drive to examine.")
            return
        why = self.write_block(d)
        self.radios[tools.SCAN].state(["!disabled"] if is_root() else ["disabled"])
        for m in (tools.RECOVER, tools.REFRESH, tools.DEEP):
            self.radios[m].state(["!disabled"] if why is None else ["disabled"])
        self.zero_cb.state(["!disabled"] if why is None else ["disabled"])
        if why and self.mode.get() != tools.SCAN:
            self.mode.set(tools.SCAN)
            self.show_desc()
        self.mode_msg.configure(text="" if why is None else why + ("\nTo use the repair modes, please pick a non-system mechanical hard drive." if is_root() else ""))
        self.start_b.enable(is_root() and not Jobs.busy())

    def stats(self):
        s = self.st
        el = time.time() - s.began
        self.tiles["Position"].configure(text="{:.2f}%".format(100.0 * (s.pos - s.start) / (s.end - s.start)) if s.end > s.start else "-")
        self.tiles["Speed"].configure(text="{:.0f} MB/s".format(s.mbps) if s.mbps else "-")
        self.tiles["Elapsed"].configure(text=fmt_dur(el) if s.end else "-")
        self.tiles["ETA"].configure(text=fmt_dur((s.end - s.pos) / 1e6 / s.mbps) if s.mbps else "-")
        for k, v in (("Slow", s.slow), ("Very slow", s.very_slow), ("Unreadable", s.unrecoverable), ("Recovered", s.recovered), ("Remapped", s.remapped), ("Refreshed", s.rewritten)):
            self.tiles[k].configure(text="{:,}".format(v))
        self.after(400, self.stats)

    def start(self):
        d = self.list.selected()
        if d is None:
            messagebox.showinfo("Nuts & Bolts", "Select a drive first.", parent=self)
            return
        try:
            job = tools.SurfaceJob(self.mode.get(), int(self.retries.get()), self.zero_bad.get(), float(self.from_pct.get()), float(self.to_pct.get()))
        except (tk.TclError, ValueError):
            messagebox.showinfo("Nuts & Bolts", "Check the numeric options.", parent=self)
            return
        if job.end_pct <= job.start_pct:
            messagebox.showinfo("Nuts & Bolts", "'To %' must be larger than 'From %'.", parent=self)
            return
        if job.mode != tools.SCAN:
            why = self.write_block(d)
            if why:
                messagebox.showinfo("Drive not supported", why + "\n\nPlease pick a drive this procedure supports.", parent=self)
                return
            mounted = [mp for v in d.volumes for mp in v.mountpoints]
            if mounted and messagebox.askyesno("Platter Doctor", "{} has mounted filesystems: {}\n\nWrite modes need exclusive access. Unmount them now?".format(d.path, ", ".join(mounted)), parent=self):
                for mp in mounted:
                    subprocess.run(["umount", mp])
                hardware.refresh_disks()
                d = hardware.find_disk(d.name) or d
            if not messagebox.askyesno("Platter Doctor", "{} will write to {} ({}).\n\nExisting data is preserved: each block is read, rewritten with the same data and verified{}.\n\nIf the drive is failing, back up irreplaceable files first.\n\nStart now?".format(
                    job.mode, d.path, d.model, ", except sectors that cannot be read at all, which will be zero-filled" if job.zero_bad else ""), icon="warning", default="no", parent=self):
                return
        self.st = tools.SurfaceState()
        self.map.set_state(self.st)
        st = self.st
        td = TestDef("pd." + job.mode, "Platter Doctor", "Platter Doctor - " + job.mode, "", "Sector-level surface procedure ({}) on the physical disk, beneath the filesystem.".format(job.mode), "", "",
                     lambda c: tools.platter_doctor(c, job, st))

        def fin(results, cancelled):
            self.stop_b.enable(False)
            hardware.refresh_disks()
            self.check_modes()
            ask_report(self.app.root, results, "Platter Doctor " + ("stopped" if cancelled else "complete"))
        if self.run_job("Platter Doctor", [Item(td, d)], Options(), self.console, self.meter, on_finish=fin):
            self.start_b.enable(False)
            self.stop_b.enable(True)


class ReportsPage(Page):
    def __init__(self, app):
        super().__init__(app, "STATION 08  //  REPORTS", "Inspection Reports", "Every result from this session. Save it as a PDF or plain-text report for your records or your customer.")
        bar = tk.Frame(self.body, bg=C["bg"])
        bar.pack(fill="x", pady=(0, 8))
        Button(bar, "SAVE PDF", lambda: self.save("pdf"), "primary").pack(side="left")
        Button(bar, "Save text", lambda: self.save("txt")).pack(side="left", padx=8)
        Button(bar, "Clear session", self.clear).pack(side="left")
        lc = Card(self.body, "Results this session")
        lc.pack(fill="x")
        self.list = CheckTree(lc.body, [("Time", 70), ("Area", 110), ("Test", 280), ("Target", 200), ("Status", 70), ("Summary", 300)], check=False, height=9)
        self.list.pack(fill="both", expand=True)
        pc = Card(self.body, "Report preview")
        pc.pack(fill="both", expand=True, pady=(10, 0))
        self.preview = tk.Text(pc.body, bg=C["console"], fg=C["text"], font=F["monos"], bd=0, highlightthickness=0, wrap="none")
        self.preview.pack(fill="both", expand=True)

    def shown(self):
        rs = Session.snapshot()
        self.list.clear()
        for r in rs:
            iid = self.list.add(r, (r.started.strftime("%H:%M:%S"), r.category, r.name, r.target, r.status, r.summary))
            self.list.set(iid, 4, r.status, r.status)
        self.preview.delete("1.0", "end")
        self.preview.insert("end", report.text(rs))

    def save(self, kind):
        rs = Session.snapshot()
        if not rs:
            messagebox.showinfo("Nuts & Bolts", "No results yet - run some tests first.", parent=self)
        else:
            save_report(self.app.root, rs, kind)

    def clear(self):
        if messagebox.askyesno("Nuts & Bolts", "Clear all results from this session?", parent=self):
            Session.clear()
            self.shown()


# ============================================================================ app

class NavButton(tk.Frame):
    def __init__(self, master, station, text, icon, command):
        super().__init__(master, bg=C["panel"], height=52, cursor="hand2")
        self.pack_propagate(False)
        self.bar = tk.Frame(self, bg=C["panel"], width=4)
        self.bar.pack(side="left", fill="y", pady=6)
        self.icon = tk.Canvas(self, width=34, height=34, bg=C["panel"], highlightthickness=0)
        self.icon.pack(side="left", padx=(12, 6))
        self.kind = icon
        txt = tk.Frame(self, bg=C["panel"])
        txt.pack(side="left", fill="y", pady=6)
        self.st = tk.Label(txt, text=station, bg=C["panel"], fg=C["dim"], font=F["station"], anchor="w")
        self.st.pack(anchor="w")
        self.tx = tk.Label(txt, text=text, bg=C["panel"], fg="#c4cad4", font=F["nav"], anchor="w")
        self.tx.pack(anchor="w")
        self.selected = False
        for w in (self, self.icon, txt, self.st, self.tx):
            w.bind("<Button-1>", lambda e: command())
            w.bind("<Enter>", lambda e: self.paint(True))
            w.bind("<Leave>", lambda e: self.paint(False))
        self.paint(False)

    def paint(self, hover=False):
        bg = C["panel2"] if self.selected else "#1f2229" if hover else C["panel"]
        for w in (self, self.icon, self.st, self.tx, self.st.master):
            w.configure(bg=bg)
        self.bar.configure(bg=C["accent"] if self.selected else bg)
        self.st.configure(fg=C["accent"] if self.selected else C["dim"])
        self.tx.configure(fg=C["text"] if self.selected else "#c4cad4")
        col = C["accent"] if self.selected else C["text"] if hover else C["dim"]
        c = self.icon
        c.delete("all")
        k = self.kind
        if k == "bench":
            c.create_rectangle(4, 13, 30, 29, outline=col, width=2)
            c.create_rectangle(12, 6, 22, 13, outline=col, width=2)
            c.create_line(4, 20, 30, 20, fill=col, width=2)
        elif k == "cpu":
            c.create_rectangle(9, 9, 25, 25, outline=col, width=2)
            c.create_rectangle(14, 14, 20, 20, fill=col, outline="")
            for o in (12, 17, 22):
                c.create_line(o, 3, o, 8, fill=col, width=2)
                c.create_line(o, 26, o, 31, fill=col, width=2)
                c.create_line(3, o, 8, o, fill=col, width=2)
                c.create_line(26, o, 31, o, fill=col, width=2)
        elif k == "ram":
            c.create_rectangle(2, 11, 32, 23, outline=col, width=2)
            for i in range(4):
                c.create_rectangle(5 + i * 7, 14, 9 + i * 7, 20, fill=col, outline="")
            for i in range(7):
                c.create_line(5 + i * 4, 23, 5 + i * 4, 27, fill=col, width=2)
        elif k == "disk":
            c.create_rectangle(6, 3, 28, 31, outline=col, width=2)
            c.create_oval(10, 7, 24, 21, outline=col, width=2)
            c.create_oval(16, 13, 18, 15, fill=col, outline=col)
            c.create_line(24, 28, 19, 17, fill=col, width=2)
        elif k == "wrench":
            c.create_line(7, 27, 20, 14, fill=col, width=5, capstyle="round")
            c.create_arc(17, 3, 31, 17, start=100, extent=290, style="arc", outline=col, width=4)
        elif k == "format":
            c.create_polygon(17, 3, 32, 30, 2, 30, outline=col, fill="", width=2)
            c.create_line(17, 13, 17, 21, fill=col, width=2)
            c.create_oval(16, 24, 18, 26, fill=col, outline=col)
        elif k == "platter":
            c.create_oval(3, 3, 31, 31, outline=col, width=2)
            c.create_oval(10, 10, 24, 24, outline=col, width=2)
            c.create_oval(15, 15, 19, 19, fill=col, outline=col)
            c.create_line(31, 32, 21, 14, fill=C["accent"], width=3)
        elif k == "report":
            c.create_polygon(7, 3, 21, 3, 28, 10, 28, 31, 7, 31, outline=col, fill="", width=2)
            for i in range(4):
                c.create_line(11, 14 + i * 4, 24 if i < 3 else 18, 14 + i * 4, fill=col, width=2)


class App:
    def __init__(self, root):
        self.root = root
        root.title("Nuts & Bolts - PC Hardware Diagnostic & Repair Bench")
        root.configure(bg=C["bg"])
        root.geometry("1400x900")
        root.minsize(1220, 780)
        try:
            icon = tk.PhotoImage(file=os.path.join(os.path.dirname(__file__), "icon.png"))
            root.iconphoto(True, icon)
            self._icon = icon
        except tk.TclError:
            pass
        header = tk.Frame(root, bg=C["panel"], height=78)
        header.pack(fill="x")
        header.pack_propagate(False)
        logo = tk.Canvas(header, width=520, height=78, bg=C["panel"], highlightthickness=0)
        logo.pack(side="left")
        nut(logo, 52, 39, 30)
        logo.create_text(96, 30, text="NUTS", anchor="w", fill=C["text"], font=F["huge"], tags="t1")
        x = logo.bbox("t1")[2] + 4
        logo.create_text(x, 30, text="&", anchor="w", fill=C["accent"], font=F["huge"], tags="t2")
        x = logo.bbox("t2")[2] + 4
        logo.create_text(x, 30, text="BOLTS", anchor="w", fill=C["text"], font=F["huge"])
        logo.create_text(98, 62, text="PC HARDWARE DIAGNOSTIC  //  REPAIR BENCH  //  LINUX", anchor="w", fill=C["dim"], font=F["station"])
        right = tk.Frame(header, bg=C["panel"])
        right.pack(side="right", padx=16)
        root_ok = is_root()
        tk.Label(right, text="● ROOT ACCESS  //  RAW HARDWARE OK" if root_ok else "● NOT ROOT - most tests need root",
                 bg=C["panel"], fg=C["good"] if root_ok else C["bad"], font=F["station"]).pack(anchor="w", pady=(16, 4))
        self.job_l = tk.Label(right, text="● BENCH IDLE", bg=C["panel"], fg=C["dim"], font=F["station"])
        self.job_l.pack(anchor="w")
        HazardBar(root).pack(fill="x")
        status = tk.Frame(root, bg=C["panel"], height=26)
        status.pack(side="bottom", fill="x")
        self.status_l = tk.Label(status, bg=C["panel"], fg=C["dim"], font=F["small"])
        self.status_l.pack(side="left", padx=12)
        self.count_l = tk.Label(status, bg=C["panel"], fg=C["dim"], font=F["small"])
        self.count_l.pack(side="right", padx=12)
        nav = tk.Frame(root, bg=C["panel"], width=236)
        nav.pack(side="left", fill="y")
        nav.pack_propagate(False)
        tk.Frame(root, bg=C["border"], width=1).pack(side="left", fill="y")
        self.content = tk.Frame(root, bg=C["bg"])
        self.content.pack(side="left", fill="both", expand=True)
        self.pages = [WorkbenchPage(self),
                      BenchPage(self, "CPU", "STATION 02  //  CPU BENCH", "Processor Bench", "Correctness torture tests, throttling and frequency checks. Every test is self-verifying against known answers.", catalog.CPU),
                      BenchPage(self, "Memory", "STATION 03  //  MEMORY BENCH", "Memory Bench", "Industry-standard RAM pattern tests (March C-, walking bits, own-address, bit-fade...) on free memory - no other data is touched.", catalog.MEM),
                      BenchPage(self, "Storage", "STATION 04  //  STORAGE BENCH", "Storage Bench", "SMART / NVMe health, raw-sector benchmarks, surface sampling and filesystem checks for HDDs, SSDs, NVMe, USB and memory cards.", catalog.STO),
                      RepairPage(self), WipePage(self), PlatterPage(self), ReportsPage(self)]
        tk.Frame(nav, bg=C["panel"], height=12).pack()
        self.navs = []
        for i, (st, tx, ic) in enumerate((("STATION 01", "Workbench", "bench"), ("STATION 02", "CPU Bench", "cpu"), ("STATION 03", "Memory Bench", "ram"),
                                          ("STATION 04", "Storage Bench", "disk"), ("STATION 05", "Repair Toolbox", "wrench"), ("STATION 06", "Low-Level Format", "format"),
                                          ("STATION 07", "Platter Doctor", "platter"), ("STATION 08", "Reports", "report"))):
            b = NavButton(nav, st, tx, ic, lambda i=i: self.show(i))
            b.pack(fill="x")
            self.navs.append(b)
        tk.Label(nav, text="Nuts & Bolts v{}\nTests are non-destructive unless\nyou explicitly arm a write tool.".format(__version__),
                 bg=C["panel"], fg=C["dim"], font=F["small"], justify="left").pack(side="bottom", anchor="w", padx=16, pady=12)
        self.current = None
        self.show(0)
        root.protocol("WM_DELETE_WINDOW", self.close)
        self.tick()

    def show(self, i):
        for k, p in enumerate(self.pages):
            self.navs[k].selected = k == i
            self.navs[k].paint()
            if k == i:
                p.pack(fill="both", expand=True)
                p.shown()
            else:
                p.pack_forget()
        self.current = i

    def refresh_pages(self):
        for p in self.pages:
            p.shown()

    def tick(self):
        busy = Jobs.busy()
        self.job_l.configure(text="● WORKING: " + Jobs.current.upper() if busy else "● BENCH IDLE",
                             fg=(C["accent"] if int(time.time() * 2) % 2 else C["accent_dark"]) if busy else C["dim"])
        rs = Session.snapshot()
        self.count_l.configure(text="Session: {} results  |  {} pass  {} warn  {} fail".format(
            len(rs), sum(r.status == PASS for r in rs), sum(r.status == WARN for r in rs), sum(r.status in (FAIL, ERROR) for r in rs)))
        self.status_l.configure(text="{}  |  {}  |  {} drive(s)".format(hardware.system.machine, hardware.system.cpu, len(hardware.disks)))
        self.root.after(500, self.tick)

    def restart_as_root(self):
        here = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
        env = ["env", "DISPLAY=" + os.environ.get("DISPLAY", ""), "XAUTHORITY=" + os.environ.get("XAUTHORITY", os.path.expanduser("~/.Xauthority")),
               "PYTHONPATH=" + here]
        appimage = os.environ.get("APPIMAGE")
        if which("pkexec") and appimage:
            # root can't see the user's FUSE mount, so relaunch the AppImage in extract-and-run mode
            cmd = ["pkexec"] + env + ["APPIMAGE_EXTRACT_AND_RUN=1", "NUTSBOLTS_NO_ELEVATE=1", appimage]
        elif which("pkexec"):
            cmd = ["pkexec"] + env + [sys.executable, "-m", "nutsandbolts"]
        else:
            messagebox.showinfo("Nuts & Bolts", "pkexec is not available. Start Nuts & Bolts from a terminal with:\n\nsudo -E python3 -m nutsandbolts", parent=self.root)
            return
        try:
            subprocess.Popen(cmd, cwd=here)
        except OSError as e:
            messagebox.showerror("Nuts & Bolts", "Could not restart as root: {}".format(e), parent=self.root)
            return
        self.root.after(1500, self.root.destroy)

    def close(self):
        if Jobs.busy():
            if not messagebox.askyesno("Nuts & Bolts", "A job is still running ({}). Stop it and exit?\n\nWrite operations stop safely at the end of the current block.".format(Jobs.current), parent=self.root):
                return
            if RunEngine.current:
                RunEngine.current.stop()
            for _ in range(100):
                if not Jobs.busy():
                    break
                self.root.update()
                time.sleep(0.1)
        self.root.destroy()


def main(smoke_dir=None):
    try:
        root = tk.Tk()
    except tk.TclError as e:
        print("Could not open a window ({}). Is a graphical session available? For root, launch with the 'nutsandbolts' script or pkexec.".format(e))
        return 1
    init_fonts(root)
    style(root)
    splash = tk.Label(root, text="Tightening bolts... detecting CPU, memory and drives", bg=C["bg"], fg=C["dim"], font=F["body"])
    splash.pack(expand=True, fill="both")
    root.geometry("1400x900")
    root.update()
    hardware.refresh_all()
    splash.destroy()
    pending = tools.Journal.pending() if is_root() else None
    if pending and messagebox.askyesno("Nuts & Bolts - crash recovery",
                                       "A Deep Refresh on /dev/{} was interrupted while a block at offset {:,} was temporarily inverted.\n\nRestore that block's original data now? (Strongly recommended.)".format(pending["disk"], pending["offset"])):
        try:
            msg = tools.Journal.restore(pending)
        except OSError as e:
            msg = "Restore failed: {}".format(e)
        messagebox.showinfo("Nuts & Bolts - crash recovery", msg)
    app = App(root)
    if smoke_dir is not None:
        os.makedirs(smoke_dir, exist_ok=True)
        for i in range(len(app.pages)):
            app.show(i)
            for _ in range(10):
                root.update()
                time.sleep(0.05)
            if which("import"):
                subprocess.run(["import", "-window", "root", os.path.join(smoke_dir, "page{}.png".format(i))], stderr=subprocess.DEVNULL)
        print("GUI smoke test OK: {} pages built".format(len(app.pages)))
        root.destroy()
        return 0
    root.mainloop()
    return 0
