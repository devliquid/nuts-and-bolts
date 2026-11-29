using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace NutsAndBolts
{
    internal static class Report
    {
        public static string StatusTag(TestStatus s)
        {
            switch (s)
            {
                case TestStatus.Pass: return "PASS";
                case TestStatus.Warn: return "WARN";
                case TestStatus.Fail: return "FAIL";
                case TestStatus.Info: return "INFO";
                case TestStatus.Skipped: return "SKIP";
                case TestStatus.Error: return "ERROR";
                case TestStatus.Cancelled: return "STOPPED";
                default: return s.ToString().ToUpperInvariant();
            }
        }

        public static string Text(List<TestResult> results)
        {
            var sb = new StringBuilder();
            string bar = new string('=', 92);
            var s = Hardware.Sys;
            sb.AppendLine(bar);
            sb.AppendLine("  NUTS & BOLTS  -  PC HARDWARE INSPECTION REPORT");
            sb.AppendLine(bar);
            sb.AppendLine("Generated:   " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Computer:    " + s.Machine);
            sb.AppendLine("OS:          " + s.OS);
            sb.AppendLine("Processor:   " + s.Cpu + "  (" + s.Cores + " cores / " + s.Threads + " threads, " + s.MaxMhz + " MHz)");
            sb.AppendLine("Memory:      " + Fmt.Bytes(s.RamTotal, true) + " in " + s.RamModules + " module(s)");
            sb.AppendLine("Motherboard: " + s.Board);
            sb.AppendLine("BIOS:        " + s.Bios);
            sb.AppendLine("Drives:");
            foreach (var d in Hardware.Disks) sb.AppendLine("   - " + d.Summary + (d.IsSystem ? "  [system disk]" : ""));
            sb.AppendLine();
            int pass = results.Count(r => r.Status == TestStatus.Pass), warn = results.Count(r => r.Status == TestStatus.Warn),
                fail = results.Count(r => r.Status == TestStatus.Fail || r.Status == TestStatus.Error), info = results.Count(r => r.Status == TestStatus.Info);
            sb.AppendLine("VERDICT:     " + Verdict(results));
            sb.AppendLine(string.Format("Results:     {0} passed, {1} warnings, {2} failed/errors, {3} informational, {4} total", pass, warn, fail, info, results.Count));
            sb.AppendLine();
            var recs = results.Where(r => r.Recommendation.Length > 0 && (r.Status == TestStatus.Fail || r.Status == TestStatus.Warn || r.Status == TestStatus.Error || r.Status == TestStatus.Info)).ToList();
            if (recs.Count > 0)
            {
                sb.AppendLine(bar);
                sb.AppendLine("  TECHNICIAN'S RECOMMENDATIONS");
                sb.AppendLine(bar);
                int i = 1;
                foreach (var r in recs.OrderByDescending(r => Severity(r.Status)))
                {
                    sb.AppendLine(string.Format("{0}. [{1}] {2}{3}", i++, StatusTag(r.Status), r.TestName, r.Target.Length > 0 ? " - " + r.Target : ""));
                    foreach (var line in Wrap(r.Recommendation, 86)) sb.AppendLine("     " + line);
                }
                sb.AppendLine();
            }
            foreach (var cat in results.GroupBy(r => r.Category))
            {
                sb.AppendLine(bar);
                sb.AppendLine("  " + cat.Key.ToUpperInvariant());
                sb.AppendLine(bar);
                foreach (var r in cat)
                {
                    sb.AppendLine(string.Format("[{0,-5}] {1}{2}", StatusTag(r.Status), r.TestName, r.Target.Length > 0 ? "   (" + r.Target + ")" : ""));
                    sb.AppendLine(string.Format("        Run {0:HH:mm:ss}, took {1}", r.Started, Fmt.Dur(r.Duration)));
                    if (r.What.Length > 0) foreach (var line in Wrap("What it does: " + r.What, 84)) sb.AppendLine("        " + line);
                    foreach (var line in Wrap("Result: " + r.Summary, 84)) sb.AppendLine("        " + line);
                    foreach (var dl in r.Details) sb.AppendLine("          " + dl);
                    sb.AppendLine();
                }
            }
            sb.AppendLine(bar);
            sb.AppendLine("Nuts & Bolts tests are non-destructive unless a wipe or write-mode Platter Doctor run was");
            sb.AppendLine("explicitly armed by the user. In-Windows RAM tests cannot reach memory used by Windows;");
            sb.AppendLine("schedule the boot-time Windows Memory Diagnostic for full coverage.");
            return sb.ToString();
        }

        public static int Severity(TestStatus s)
        {
            switch (s) { case TestStatus.Fail: return 5; case TestStatus.Error: return 4; case TestStatus.Warn: return 3; case TestStatus.Info: return 1; default: return 0; }
        }

        public static string Verdict(List<TestResult> results)
        {
            if (results.Count == 0) return "No tests run yet.";
            if (results.Any(r => r.Status == TestStatus.Fail)) return "PROBLEMS FOUND - see recommendations.";
            if (results.Any(r => r.Status == TestStatus.Warn || r.Status == TestStatus.Error)) return "MOSTLY HEALTHY - some warnings need attention.";
            return "ALL CLEAR - no hardware problems detected.";
        }

        public static IEnumerable<string> Wrap(string text, int width)
        {
            var words = (text ?? "").Split(' ');
            var line = new StringBuilder();
            foreach (var w in words)
            {
                if (line.Length + w.Length + 1 > width && line.Length > 0) { yield return line.ToString(); line.Clear(); }
                if (line.Length > 0) line.Append(' ');
                line.Append(w);
            }
            if (line.Length > 0) yield return line.ToString();
        }

        // ------------------------------------------------------------ PDF

        public static void SavePdf(string path, List<TestResult> results)
        {
            var pdf = new MiniPdf();
            var s = Hardware.Sys;
            pdf.Title("PC Hardware Inspection Report");
            pdf.Gap(4);
            pdf.KV("Generated", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            pdf.KV("Computer", s.Machine);
            pdf.KV("Operating system", s.OS);
            pdf.KV("Processor", s.Cpu + " (" + s.Cores + "C/" + s.Threads + "T, " + s.MaxMhz + " MHz)");
            pdf.KV("Memory", Fmt.Bytes(s.RamTotal, true) + " in " + s.RamModules + " module(s)");
            pdf.KV("Motherboard", s.Board);
            pdf.KV("BIOS", s.Bios);
            foreach (var d in Hardware.Disks) pdf.KV("Disk " + d.Number, d.Model + " - " + d.KindName + ", " + Fmt.Bytes(d.Size, false) + (d.IsSystem ? " (system)" : ""));
            pdf.Gap(8);
            var verdict = Verdict(results);
            Color vc = results.Any(r => r.Status == TestStatus.Fail) ? MiniPdf.Red : results.Any(r => r.Status == TestStatus.Warn || r.Status == TestStatus.Error) ? MiniPdf.Amber : MiniPdf.Green;
            pdf.Banner("VERDICT: " + verdict, vc);
            pdf.Line(string.Format("{0} passed  |  {1} warnings  |  {2} failed/errors  |  {3} info  |  {4} total",
                results.Count(r => r.Status == TestStatus.Pass), results.Count(r => r.Status == TestStatus.Warn),
                results.Count(r => r.Status == TestStatus.Fail || r.Status == TestStatus.Error), results.Count(r => r.Status == TestStatus.Info), results.Count), "F1", 9.5f, MiniPdf.Dark, 0);
            var recs = results.Where(r => r.Recommendation.Length > 0 && r.Status != TestStatus.Pass && r.Status != TestStatus.Skipped).OrderByDescending(r => Severity(r.Status)).ToList();
            if (recs.Count > 0)
            {
                pdf.Heading("Technician's Recommendations");
                int i = 1;
                foreach (var r in recs)
                {
                    pdf.Line(string.Format("{0}. [{1}] {2}{3}", i++, StatusTag(r.Status), r.TestName, r.Target.Length > 0 ? " - " + r.Target : ""), "F2", 9.5f, MiniPdf.ColorFor(r.Status), 0);
                    pdf.Para(r.Recommendation, "F1", 9, MiniPdf.Dark, 14);
                    pdf.Gap(2);
                }
            }
            foreach (var cat in results.GroupBy(r => r.Category))
            {
                pdf.Heading(cat.Key + " Results");
                foreach (var r in cat)
                {
                    pdf.Need(60);
                    pdf.Status(StatusTag(r.Status), MiniPdf.ColorFor(r.Status), r.TestName + (r.Target.Length > 0 ? "  -  " + r.Target : ""));
                    pdf.Para("Result: " + r.Summary, "F2", 9, MiniPdf.Dark, 14);
                    if (r.What.Length > 0) pdf.Para("What it does: " + r.What, "F4", 8.5f, MiniPdf.Gray, 14);
                    foreach (var dl in r.Details) pdf.Para(dl, "F3", 7.5f, MiniPdf.Dark, 20);
                    pdf.Line(string.Format("Run {0:yyyy-MM-dd HH:mm:ss}, duration {1}", r.Started, Fmt.Dur(r.Duration)), "F4", 7.5f, MiniPdf.Gray, 14);
                    pdf.Gap(6);
                }
            }
            pdf.Gap(6);
            pdf.Para("Nuts & Bolts tests are non-destructive unless a wipe or a write-mode Platter Doctor run was explicitly armed by the user. In-Windows RAM tests cannot reach memory in use by Windows; schedule the boot-time Windows Memory Diagnostic for full coverage.", "F4", 8, MiniPdf.Gray, 0);
            pdf.Save(path);
        }
    }

    /// <summary>Tiny dependency-free PDF writer (Helvetica / Courier, US Letter).</summary>
    internal sealed class MiniPdf
    {
        public static readonly Color Dark = Color.FromArgb(30, 34, 40), Gray = Color.FromArgb(105, 112, 122), Orange = Color.FromArgb(240, 128, 16),
            Green = Color.FromArgb(30, 150, 80), Red = Color.FromArgb(200, 50, 40), Amber = Color.FromArgb(200, 140, 0), Blue = Color.FromArgb(40, 110, 190);

        public static Color ColorFor(TestStatus s)
        {
            switch (s) { case TestStatus.Pass: return Green; case TestStatus.Fail: case TestStatus.Error: return Red; case TestStatus.Warn: return Amber; case TestStatus.Info: return Blue; default: return Gray; }
        }

        const float W = 612, H = 792, M = 46;
        readonly List<StringBuilder> pages = new List<StringBuilder>();
        StringBuilder cur;
        float y;

        public MiniPdf() { NewPage(); }

        static string F(float v) { return v.ToString("0.##", CultureInfo.InvariantCulture); }
        static string Rgb(Color c) { return F(c.R / 255f) + " " + F(c.G / 255f) + " " + F(c.B / 255f); }

        static string Esc(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in s ?? "")
            {
                char c = ch;
                if (c == '—' || c == '–') c = '-';
                else if (c == '‘' || c == '’') c = '\'';
                else if (c == '“' || c == '”') c = '"';
                else if (c == '•') c = '*';
                else if (c == '\t') c = ' ';
                if (c == '\\' || c == '(' || c == ')') sb.Append('\\');
                sb.Append(c < 32 || c > 126 ? '?' : c);
            }
            return sb.ToString();
        }

        void NewPage()
        {
            cur = new StringBuilder();
            pages.Add(cur);
            // header band with hazard stripe
            cur.Append(Rgb(Color.FromArgb(28, 31, 37))).Append(" rg 0 ").Append(F(H - 40)).Append(" ").Append(F(W)).Append(" 40 re f\n");
            for (float x = -20; x < W; x += 22)
                cur.Append(Rgb(Color.FromArgb(255, 196, 0))).Append(" rg ").Append(F(x)).Append(" ").Append(F(H - 46)).Append(" m ").Append(F(x + 11)).Append(" ").Append(F(H - 46)).Append(" l ").Append(F(x + 17)).Append(" ").Append(F(H - 40)).Append(" l ").Append(F(x + 6)).Append(" ").Append(F(H - 40)).Append(" l f\n");
            Text("NUTS", M, H - 27, "F2", 15, Orange);
            Text("&", M + 44, H - 27, "F2", 15, Color.White);
            Text("BOLTS", M + 58, H - 27, "F2", 15, Orange);
            Text("PC Hardware Diagnostic & Repair Bench", M + 118, H - 26, "F1", 9, Color.FromArgb(190, 196, 205));
            Text("Page " + pages.Count, W - M - 40, 24, "F1", 8, Gray);
            Text("Generated by Nuts & Bolts", M, 24, "F1", 8, Gray);
            y = H - 70;
        }

        void Text(string s, float x, float yy, string font, float size, Color c)
        {
            cur.Append("BT /").Append(font).Append(' ').Append(F(size)).Append(" Tf ").Append(Rgb(c)).Append(" rg ")
               .Append(F(x)).Append(' ').Append(F(yy)).Append(" Td (").Append(Esc(s)).Append(") Tj ET\n");
        }

        public void Need(float h) { if (y - h < 50) NewPage(); }
        public void Gap(float h) { y -= h; if (y < 50) NewPage(); }

        public void Line(string s, string font, float size, Color c, float indent)
        {
            Need(size + 3);
            Text(s, M + indent, y, font, size, c);
            y -= size + 3.5f;
        }

        static float CharW(string font, float size) { return font == "F3" ? 0.6f * size : 0.5f * size; }

        public void Para(string s, string font, float size, Color c, float indent)
        {
            int max = (int)((W - 2 * M - indent) / CharW(font, size));
            foreach (var raw in (s ?? "").Split('\n'))
            {
                if (font == "F3")
                {
                    string t = raw;
                    while (t.Length > max) { Line(t.Substring(0, max), font, size, c, indent); t = "  " + t.Substring(max); }
                    Line(t, font, size, c, indent);
                }
                else foreach (var l in Report.Wrap(raw, max)) Line(l, font, size, c, indent);
            }
        }

        public void Title(string s)
        {
            Text(s, M, y, "F2", 20, Dark);
            y -= 10;
            cur.Append(Rgb(Orange)).Append(" rg ").Append(F(M)).Append(' ').Append(F(y)).Append(" 120 3 re f\n");
            y -= 16;
        }

        public void Heading(string s)
        {
            Need(40);
            y -= 8;
            cur.Append(Rgb(Color.FromArgb(236, 238, 242))).Append(" rg ").Append(F(M - 4)).Append(' ').Append(F(y - 5)).Append(' ').Append(F(W - 2 * M + 8)).Append(" 20 re f\n");
            cur.Append(Rgb(Orange)).Append(" rg ").Append(F(M - 4)).Append(' ').Append(F(y - 5)).Append(" 4 20 re f\n");
            Text(s.ToUpperInvariant(), M + 6, y, "F2", 11.5f, Dark);
            y -= 24;
        }

        public void KV(string k, string v)
        {
            Need(13);
            Text(k, M, y, "F2", 9, Gray);
            Text(v, M + 110, y, "F1", 9, Dark);
            y -= 13;
        }

        public void Banner(string s, Color c)
        {
            Need(30);
            cur.Append(Rgb(c)).Append(" rg ").Append(F(M - 4)).Append(' ').Append(F(y - 8)).Append(' ').Append(F(W - 2 * M + 8)).Append(" 24 re f\n");
            Text(s, M + 6, y, "F2", 12, Color.White);
            y -= 30;
        }

        public void Status(string tag, Color c, string title)
        {
            Need(18);
            cur.Append(Rgb(c)).Append(" rg ").Append(F(M)).Append(' ').Append(F(y - 3)).Append(" 44 13 re f\n");
            Text(tag, M + 22 - tag.Length * 2.9f, y, "F2", 8.5f, Color.White);
            Text(title, M + 52, y, "F2", 10.5f, Dark);
            y -= 16;
        }

        public void Save(string path)
        {
            var objs = new List<string>();
            objs.Add("<< /Type /Catalog /Pages 2 0 R >>");
            objs.Add(""); // pages placeholder
            objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
            objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
            objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>");
            objs.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Oblique /Encoding /WinAnsiEncoding >>");
            var kids = new List<int>();
            foreach (var p in pages)
            {
                string content = p.ToString();
                objs.Add("<< /Length " + Encoding.ASCII.GetByteCount(content) + " >>\nstream\n" + content + "endstream");
                int contentId = objs.Count;
                objs.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R /F2 4 0 R /F3 5 0 R /F4 6 0 R >> >> /Contents " + contentId + " 0 R >>");
                kids.Add(objs.Count);
            }
            objs[1] = "<< /Type /Pages /Kids [" + string.Join(" ", kids.Select(k => k + " 0 R").ToArray()) + "] /Count " + kids.Count + " >>";
            using (var ms = new MemoryStream())
            {
                var offsets = new List<long>();
                Action<string> w = t => { var b = Encoding.ASCII.GetBytes(t); ms.Write(b, 0, b.Length); };
                w("%PDF-1.4\n%âã\n".Replace("âã", "NB"));
                for (int i = 0; i < objs.Count; i++)
                {
                    offsets.Add(ms.Position);
                    w((i + 1) + " 0 obj\n" + objs[i] + "\nendobj\n");
                }
                long xref = ms.Position;
                w("xref\n0 " + (objs.Count + 1) + "\n0000000000 65535 f \n");
                foreach (var o in offsets) w(o.ToString("0000000000") + " 00000 n \n");
                w("trailer\n<< /Size " + (objs.Count + 1) + " /Root 1 0 R /Info << /Title (Nuts & Bolts Hardware Report) /Producer (Nuts & Bolts) >> >>\nstartxref\n" + xref + "\n%%EOF\n");
                File.WriteAllBytes(path, ms.ToArray());
            }
        }
    }
}
