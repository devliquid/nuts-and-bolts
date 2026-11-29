"""Text and PDF inspection reports (no third-party libraries)."""
import datetime
import textwrap

from . import hardware
from .core import PASS, INFO, WARN, FAIL, ERROR, SKIP, STOPPED, SEVERITY, fmt_bytes, fmt_dur


def verdict(results):
    if not results:
        return "No tests run yet."
    if any(r.status == FAIL for r in results):
        return "PROBLEMS FOUND - see recommendations."
    if any(r.status in (WARN, ERROR) for r in results):
        return "MOSTLY HEALTHY - some warnings need attention."
    return "ALL CLEAR - no hardware problems detected."


def _counts(results):
    return (sum(r.status == PASS for r in results), sum(r.status == WARN for r in results),
            sum(r.status in (FAIL, ERROR) for r in results), sum(r.status == INFO for r in results))


def _recs(results):
    return sorted([r for r in results if r.recommendation and r.status not in (PASS, SKIP, STOPPED)],
                  key=lambda r: -SEVERITY.get(r.status, 0))


def _groups(results):
    seen = []
    for r in results:
        if r.category not in seen:
            seen.append(r.category)
    return [(c, [r for r in results if r.category == c]) for c in seen]


def text(results):
    s = hardware.system
    bar = "=" * 92
    out = [bar, "  NUTS & BOLTS  -  PC HARDWARE INSPECTION REPORT (Linux)", bar,
           "Generated:   " + datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S"),
           "Computer:    " + s.machine, "OS:          " + s.os,
           "Processor:   {}  ({} cores / {} threads, {} MHz)".format(s.cpu, s.cores, s.threads, s.max_mhz),
           "Memory:      {} in {} module(s)".format(fmt_bytes(s.ram_total, True), s.ram_modules or "?"),
           "Motherboard: " + s.board, "BIOS:        " + s.bios, "Drives:"]
    for d in hardware.disks:
        out.append("   - " + d.summary + ("  [system disk]" if d.is_system else ""))
    p, w, f, i = _counts(results)
    out += ["", "VERDICT:     " + verdict(results),
            "Results:     {} passed, {} warnings, {} failed/errors, {} informational, {} total".format(p, w, f, i, len(results)), ""]
    recs = _recs(results)
    if recs:
        out += [bar, "  TECHNICIAN'S RECOMMENDATIONS", bar]
        for n, r in enumerate(recs, 1):
            out.append("{}. [{}] {}{}".format(n, r.status, r.name, " - " + r.target if r.target else ""))
            out += ["     " + l for l in textwrap.wrap(r.recommendation, 86)]
        out.append("")
    for cat, rs in _groups(results):
        out += [bar, "  " + cat.upper(), bar]
        for r in rs:
            out.append("[{:<5}] {}{}".format(r.status, r.name, "   (" + r.target + ")" if r.target else ""))
            out.append("        Run {}, took {}".format(r.started.strftime("%H:%M:%S"), fmt_dur(r.duration)))
            if r.what:
                out += ["        " + l for l in textwrap.wrap("What it does: " + r.what, 84)]
            out += ["        " + l for l in textwrap.wrap("Result: " + r.summary, 84)]
            out += ["          " + d for d in r.details]
            out.append("")
    out += [bar, "Nuts & Bolts tests are non-destructive unless a wipe or write-mode Platter Doctor run was",
            "explicitly armed by the user. In-OS RAM tests cannot reach memory the kernel is using;",
            "boot memtest86+ for full coverage."]
    return "\n".join(out) + "\n"


# ---------------------------------------------------------------------------- PDF

DARK, GRAY, ORANGE = (30, 34, 40), (105, 112, 122), (240, 128, 16)
GREEN, RED, AMBER, BLUE, WHITE = (30, 150, 80), (200, 50, 40), (200, 140, 0), (40, 110, 190), (255, 255, 255)


def color_for(s):
    return {PASS: GREEN, FAIL: RED, ERROR: RED, WARN: AMBER, INFO: BLUE}.get(s, GRAY)


class MiniPdf:
    W, H, M = 612.0, 792.0, 46.0

    def __init__(self):
        self.pages = []
        self._new()

    @staticmethod
    def _f(v):
        return ("%.2f" % v).rstrip("0").rstrip(".")

    def _rgb(self, c):
        return " ".join(self._f(x / 255.0) for x in c)

    @staticmethod
    def _esc(s):
        s = (s or "").replace("—", "-").replace("–", "-").replace("‘", "'").replace("’", "'")
        s = s.replace("“", '"').replace("”", '"').replace("\t", " ")
        out = []
        for ch in s:
            if ch in "\\()":
                out.append("\\" + ch)
            elif 32 <= ord(ch) <= 126:
                out.append(ch)
            else:
                out.append("?")
        return "".join(out)

    def _new(self):
        self.cur = []
        self.pages.append(self.cur)
        H, W, M = self.H, self.W, self.M
        self.cur.append("{} rg 0 {} {} 40 re f\n".format(self._rgb((28, 31, 37)), self._f(H - 40), self._f(W)))
        x = -20.0
        while x < W:
            self.cur.append("{} rg {} {} m {} {} l {} {} l {} {} l f\n".format(self._rgb((255, 196, 0)), self._f(x), self._f(H - 46),
                            self._f(x + 11), self._f(H - 46), self._f(x + 17), self._f(H - 40), self._f(x + 6), self._f(H - 40)))
            x += 22
        self._text("NUTS", M, H - 27, "F2", 15, ORANGE)
        self._text("&", M + 44, H - 27, "F2", 15, WHITE)
        self._text("BOLTS", M + 58, H - 27, "F2", 15, ORANGE)
        self._text("PC Hardware Diagnostic & Repair Bench", M + 118, H - 26, "F1", 9, (190, 196, 205))
        self._text("Page %d" % len(self.pages), W - M - 40, 24, "F1", 8, GRAY)
        self._text("Generated by Nuts & Bolts", M, 24, "F1", 8, GRAY)
        self.y = H - 70

    def _text(self, s, x, y, font, size, c):
        self.cur.append("BT /{} {} Tf {} rg {} {} Td ({}) Tj ET\n".format(font, self._f(size), self._rgb(c), self._f(x), self._f(y), self._esc(s)))

    def need(self, h):
        if self.y - h < 50:
            self._new()

    def gap(self, h):
        self.y -= h
        if self.y < 50:
            self._new()

    def line(self, s, font, size, c, indent=0):
        self.need(size + 3)
        self._text(s, self.M + indent, self.y, font, size, c)
        self.y -= size + 3.5

    def para(self, s, font, size, c, indent=0):
        cw = 0.6 * size if font == "F3" else 0.5 * size
        mx = max(10, int((self.W - 2 * self.M - indent) / cw))
        for raw in (s or "").split("\n"):
            if font == "F3":
                t = raw
                while len(t) > mx:
                    self.line(t[:mx], font, size, c, indent)
                    t = "  " + t[mx:]
                self.line(t, font, size, c, indent)
            else:
                for l in textwrap.wrap(raw, mx) or [""]:
                    self.line(l, font, size, c, indent)

    def title(self, s):
        self._text(s, self.M, self.y, "F2", 20, DARK)
        self.y -= 10
        self.cur.append("{} rg {} {} 120 3 re f\n".format(self._rgb(ORANGE), self._f(self.M), self._f(self.y)))
        self.y -= 16

    def heading(self, s):
        self.need(40)
        self.y -= 8
        self.cur.append("{} rg {} {} {} 20 re f\n".format(self._rgb((236, 238, 242)), self._f(self.M - 4), self._f(self.y - 5), self._f(self.W - 2 * self.M + 8)))
        self.cur.append("{} rg {} {} 4 20 re f\n".format(self._rgb(ORANGE), self._f(self.M - 4), self._f(self.y - 5)))
        self._text(s.upper(), self.M + 6, self.y, "F2", 11.5, DARK)
        self.y -= 24

    def kv(self, k, v):
        self.need(13)
        self._text(k, self.M, self.y, "F2", 9, GRAY)
        self._text(v, self.M + 110, self.y, "F1", 9, DARK)
        self.y -= 13

    def banner(self, s, c):
        self.need(30)
        self.cur.append("{} rg {} {} {} 24 re f\n".format(self._rgb(c), self._f(self.M - 4), self._f(self.y - 8), self._f(self.W - 2 * self.M + 8)))
        self._text(s, self.M + 6, self.y, "F2", 12, WHITE)
        self.y -= 30

    def status(self, tag, c, title):
        self.need(18)
        self.cur.append("{} rg {} {} 44 13 re f\n".format(self._rgb(c), self._f(self.M), self._f(self.y - 3)))
        self._text(tag, self.M + 22 - len(tag) * 2.9, self.y, "F2", 8.5, WHITE)
        self._text(title, self.M + 52, self.y, "F2", 10.5, DARK)
        self.y -= 16

    def save(self, path):
        objs = ["<< /Type /Catalog /Pages 2 0 R >>", ""]
        for base in ("Helvetica", "Helvetica-Bold", "Courier", "Helvetica-Oblique"):
            objs.append("<< /Type /Font /Subtype /Type1 /BaseFont /%s /Encoding /WinAnsiEncoding >>" % base)
        kids = []
        for p in self.pages:
            content = "".join(p)
            objs.append("<< /Length %d >>\nstream\n%sendstream" % (len(content.encode("latin-1")), content))
            cid = len(objs)
            objs.append("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R /F4 6 0 R >> >> /Contents %d 0 R >>" % cid)
            kids.append(len(objs))
        objs[1] = "<< /Type /Pages /Kids [%s] /Count %d >>" % (" ".join("%d 0 R" % k for k in kids), len(kids))
        out = bytearray(b"%PDF-1.4\n%NB\n")
        offsets = []
        for i, o in enumerate(objs):
            offsets.append(len(out))
            out += ("%d 0 obj\n%s\nendobj\n" % (i + 1, o)).encode("latin-1")
        xref = len(out)
        out += ("xref\n0 %d\n0000000000 65535 f \n" % (len(objs) + 1)).encode()
        for o in offsets:
            out += ("%010d 00000 n \n" % o).encode()
        out += ("trailer\n<< /Size %d /Root 1 0 R /Info << /Title (Nuts & Bolts Hardware Report) /Producer (Nuts & Bolts) >> >>\nstartxref\n%d\n%%%%EOF\n"
                % (len(objs) + 1, xref)).encode()
        with open(path, "wb") as f:
            f.write(out)


def save_pdf(path, results):
    s = hardware.system
    pdf = MiniPdf()
    pdf.title("PC Hardware Inspection Report")
    pdf.gap(4)
    for k, v in (("Generated", datetime.datetime.now().strftime("%Y-%m-%d %H:%M:%S")), ("Computer", s.machine), ("Operating system", s.os),
                 ("Processor", "{} ({}C/{}T, {} MHz)".format(s.cpu, s.cores, s.threads, s.max_mhz)),
                 ("Memory", "{} in {} module(s)".format(fmt_bytes(s.ram_total, True), s.ram_modules or "?")),
                 ("Motherboard", s.board), ("BIOS", s.bios)):
        pdf.kv(k, v)
    for d in hardware.disks:
        pdf.kv("Disk " + d.name, "{} - {}, {}{}".format(d.model, d.kind_name, fmt_bytes(d.size), " (system)" if d.is_system else ""))
    pdf.gap(8)
    vc = RED if any(r.status == FAIL for r in results) else AMBER if any(r.status in (WARN, ERROR) for r in results) else GREEN
    pdf.banner("VERDICT: " + verdict(results), vc)
    p, w, f, i = _counts(results)
    pdf.line("{} passed  |  {} warnings  |  {} failed/errors  |  {} info  |  {} total".format(p, w, f, i, len(results)), "F1", 9.5, DARK)
    recs = _recs(results)
    if recs:
        pdf.heading("Technician's Recommendations")
        for n, r in enumerate(recs, 1):
            pdf.line("{}. [{}] {}{}".format(n, r.status, r.name, " - " + r.target if r.target else ""), "F2", 9.5, color_for(r.status))
            pdf.para(r.recommendation, "F1", 9, DARK, 14)
            pdf.gap(2)
    for cat, rs in _groups(results):
        pdf.heading(cat + " Results")
        for r in rs:
            pdf.need(60)
            pdf.status(r.status, color_for(r.status), r.name + ("  -  " + r.target if r.target else ""))
            pdf.para("Result: " + r.summary, "F2", 9, DARK, 14)
            if r.what:
                pdf.para("What it does: " + r.what, "F4", 8.5, GRAY, 14)
            for d in r.details:
                pdf.para(d, "F3", 7.5, DARK, 20)
            pdf.line("Run {}, duration {}".format(r.started.strftime("%Y-%m-%d %H:%M:%S"), fmt_dur(r.duration)), "F4", 7.5, GRAY, 14)
            pdf.gap(6)
    pdf.gap(6)
    pdf.para("Nuts & Bolts tests are non-destructive unless a wipe or a write-mode Platter Doctor run was explicitly armed by the user. "
             "In-OS RAM tests cannot reach memory the kernel is using; boot memtest86+ for full coverage.", "F4", 8, GRAY)
    pdf.save(path)
