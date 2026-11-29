using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using WTimer = System.Windows.Forms.Timer;

namespace NutsAndBolts
{
    // =====================================================================================
    //  Runs a queue of tests on a worker thread and reports back to the UI
    // =====================================================================================
    internal sealed class RunEngine
    {
        public static RunEngine Current;
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        public void Cancel() { cts.Cancel(); }

        public static bool Start(Control owner, string jobName, List<JobItem> items, TestOptions opt, ConsoleBox con, MeterBar meter,
            Action<JobItem> itemStart, Action<JobItem, TestResult> itemDone, Action<List<TestResult>, bool> finished)
        {
            if (!Jobs.TryAcquire(jobName))
            {
                MessageBox.Show(owner, "Another job is already running: " + Jobs.Current + ".\n\nStop it or wait for it to finish first.", "Nuts & Bolts", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            var eng = new RunEngine();
            Current = eng;
            var results = new List<TestResult>();
            TestContext live = null;
            int idx = 0;
            string label = "";
            var timer = new WTimer { Interval = 150 };
            timer.Tick += (s, e) =>
            {
                var c = live;
                double p = c == null ? 0 : c.ProgressValue;
                meter.Value = (idx + p) / Math.Max(1, items.Count);
                string sub = c != null && !string.IsNullOrEmpty(c.SubStatus) ? "  -  " + c.SubStatus : "";
                meter.Caption = string.Format("[{0}/{1}]  {2}{3}   {4:0}%", idx + 1, items.Count, label, sub, p * 100);
            };
            timer.Start();
            con.Log(string.Format("=== {0}: {1} item(s) queued ===", jobName, items.Count), LogKind.Head);
            var th = new Thread(() =>
            {
                try
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        if (eng.cts.IsCancellationRequested) break;
                        var it = items[i];
                        idx = i; label = it.Label;
                        var ctx = new TestContext { Token = eng.cts.Token, Sink = con, Disk = it.Disk, Volume = it.Volume, Opt = opt };
                        live = ctx;
                        var ii = it;
                        if (itemStart != null) owner.BeginInvoke(new Action(() => itemStart(ii)));
                        con.Log("> " + it.Label, LogKind.Head);
                        var sw = Stopwatch.StartNew();
                        var started = DateTime.Now;
                        TestResult r;
                        string na = it.Disk != null && it.Test.NotApplicable != null ? it.Test.NotApplicable(it.Disk) : null;
                        if (na != null) r = new TestResult(TestStatus.Skipped, na);
                        else
                        {
                            try { r = it.Test.Run(ctx) ?? new TestResult(TestStatus.Error, "The test returned no result."); }
                            catch (OperationCanceledException) { r = new TestResult(TestStatus.Cancelled, "Stopped by user."); }
                            catch (Exception ex)
                            {
                                var root = ex; while (root.InnerException != null && !(root is OperationCanceledException)) root = root.InnerException;
                                if (root is OperationCanceledException) r = new TestResult(TestStatus.Cancelled, "Stopped by user.");
                                else { r = new TestResult(TestStatus.Error, root.Message); r.D(root.GetType().Name + ": " + root.Message); }
                            }
                        }
                        r.TestId = it.Test.Id; r.TestName = it.Test.Name; r.Category = it.Test.Category;
                        if (it.Disk != null) r.Target = it.Disk.Title; else if (it.Volume != null) r.Target = "Volume " + it.Volume.Display;
                        r.What = it.Test.What ?? ""; r.Started = started; r.Duration = sw.Elapsed;
                        results.Add(r);
                        Session.Add(r);
                        LogKind k = r.Status == TestStatus.Pass ? LogKind.Good : r.Status == TestStatus.Fail || r.Status == TestStatus.Error ? LogKind.Bad : r.Status == TestStatus.Warn ? LogKind.Warn : LogKind.Info;
                        con.Log(string.Format("  [{0}] {1}  ({2})", Report.StatusTag(r.Status), r.Summary, Fmt.Dur(r.Duration)), k);
                        var rr = r;
                        owner.BeginInvoke(new Action(() => itemDone(ii, rr)));
                    }
                }
                finally
                {
                    MemArena.Release();
                    Jobs.Release();
                    bool cancelled = eng.cts.IsCancellationRequested;
                    con.Log(cancelled ? "=== Stopped ===" : "=== Complete ===", LogKind.Head);
                    owner.BeginInvoke(new Action(() =>
                    {
                        timer.Stop(); timer.Dispose();
                        meter.Value = cancelled ? meter.Value : 1;
                        meter.Caption = cancelled ? "Stopped" : "Complete - " + results.Count + " item(s)";
                        Current = null;
                        finished(results, cancelled);
                    }));
                }
            });
            th.IsBackground = true;
            th.Start();
            return true;
        }
    }

    // =====================================================================================
    //  Report prompt
    // =====================================================================================
    internal static class ReportPrompt
    {
        public static void Ask(IWin32Window owner, List<TestResult> results, string title)
        {
            if (results == null || results.Count == 0 || results.All(r => r.Status == TestStatus.Skipped || r.Status == TestStatus.Cancelled)) return;
            using (var f = new Form())
            {
                f.Text = "Nuts & Bolts"; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent;
                f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false; f.BackColor = Theme.Panel;
                f.ClientSize = new Size(Theme.S(520), Theme.S(250));
                f.HandleCreated += (s, e) => { int one = 1; Native.DwmSetWindowAttribute(f.Handle, 20, ref one, 4); };
                var hz = new HazardBar();
                var t = Theme.Lbl(title.ToUpperInvariant(), Theme.Sub, Theme.Accent); t.Location = new Point(Theme.S(20), Theme.S(22));
                int pass = results.Count(r => r.Status == TestStatus.Pass), warn = results.Count(r => r.Status == TestStatus.Warn),
                    fail = results.Count(r => r.Status == TestStatus.Fail || r.Status == TestStatus.Error);
                var v = Theme.Lbl(Report.Verdict(results), Theme.Bold, fail > 0 ? Theme.Bad : warn > 0 ? Theme.Warn : Theme.Good); v.Location = new Point(Theme.S(20), Theme.S(54));
                var c = Theme.Lbl(string.Format("{0} passed   {1} warnings   {2} failed   ({3} items)", pass, warn, fail, results.Count), Theme.Body, Theme.Text); c.Location = new Point(Theme.S(20), Theme.S(80));
                var q = Theme.Lbl("Would you like to save a report of what was found?", Theme.Body, Theme.Dim); q.Location = new Point(Theme.S(20), Theme.S(118));
                var bp = new BoltButton("Save as PDF", true) { Location = new Point(Theme.S(20), Theme.S(180)), Width = Theme.S(140) };
                var bt = new BoltButton("Save as Text", false) { Location = new Point(Theme.S(170), Theme.S(180)), Width = Theme.S(140) };
                var bn = new BoltButton("Not now", false) { Location = new Point(Theme.S(380), Theme.S(180)), Width = Theme.S(120) };
                string choice = null;
                bp.Click += (s, e) => { choice = "pdf"; f.Close(); };
                bt.Click += (s, e) => { choice = "txt"; f.Close(); };
                bn.Click += (s, e) => f.Close();
                f.Controls.AddRange(new Control[] { t, v, c, q, bp, bt, bn, hz });
                f.ShowDialog(owner);
                if (choice != null) Save(owner, results, choice);
            }
        }

        public static void Save(IWin32Window owner, List<TestResult> results, string kind)
        {
            using (var d = new SaveFileDialog())
            {
                d.Title = "Save Nuts & Bolts report";
                d.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                d.FileName = "NutsBolts_Report_" + Environment.MachineName + "_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + (kind == "pdf" ? ".pdf" : ".txt");
                d.Filter = kind == "pdf" ? "PDF document (*.pdf)|*.pdf" : "Text file (*.txt)|*.txt";
                if (d.ShowDialog(owner) != DialogResult.OK) return;
                try
                {
                    if (kind == "pdf") Report.SavePdf(d.FileName, results);
                    else File.WriteAllText(d.FileName, Report.Text(results), System.Text.Encoding.UTF8);
                    if (MessageBox.Show(owner, "Report saved to:\n" + d.FileName + "\n\nOpen it now?", "Nuts & Bolts", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                        Process.Start(new ProcessStartInfo(d.FileName) { UseShellExecute = true });
                }
                catch (Exception ex) { MessageBox.Show(owner, "Could not save the report: " + ex.Message, "Nuts & Bolts", MessageBoxButtons.OK, MessageBoxIcon.Error); }
            }
        }
    }

    // =====================================================================================
    //  Page base
    // =====================================================================================
    internal class PageBase : Panel
    {
        protected readonly Panel Body;
        readonly string station, title, subtitle;
        public PageBase(string station, string title, string subtitle)
        {
            this.station = station; this.title = title; this.subtitle = subtitle;
            BackColor = Theme.Bg;
            Padding = new Padding(Theme.S(18), Theme.S(6), Theme.S(18), Theme.S(14));
            var head = new Panel { Dock = DockStyle.Top, Height = Theme.S(82), BackColor = Theme.Bg };
            head.Paint += (s, e) =>
            {
                var g = e.Graphics;
                TextRenderer.DrawText(g, this.station, Theme.Station, new Point(0, Theme.S(8)), Theme.Accent, TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, this.title, Theme.Head, new Point(-Theme.S(2), Theme.S(22)), Theme.Text, TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, this.subtitle, Theme.Body, new Rectangle(0, Theme.S(56), head.Width, Theme.S(24)), Theme.Dim, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
            head.Resize += (s, e) => head.Invalidate();
            Body = new Panel { BackColor = Theme.Bg };
            Theme.Dock(this, Body, head);
        }
        public virtual void OnShown() { }

        protected static Panel Pad(Control c, int l, int t, int r, int b, DockStyle dock, int size)
        {
            var p = new Panel { Dock = dock, BackColor = Theme.Bg, Padding = new Padding(Theme.S(l), Theme.S(t), Theme.S(r), Theme.S(b)) };
            if (dock == DockStyle.Top || dock == DockStyle.Bottom) p.Height = Theme.S(size); else if (dock != DockStyle.Fill) p.Width = Theme.S(size);
            c.Dock = DockStyle.Fill;
            p.Controls.Add(c);
            return p;
        }

        protected static FlowLayoutPanel Flow()
        {
            return new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Theme.Bg, Padding = new Padding(0, Theme.S(4), 0, 0) };
        }

        protected static Label OptLabel(string t)
        {
            var l = Theme.Lbl(t, Theme.Small, Theme.Dim);
            l.Margin = new Padding(Theme.S(14), Theme.S(9), Theme.S(4), 0);
            return l;
        }

        protected static void SetStatus(ListViewItem it, int col, TestStatus s, string text)
        {
            while (it.SubItems.Count <= col) it.SubItems.Add("");
            it.UseItemStyleForSubItems = false;
            it.SubItems[col].Text = text;
            it.SubItems[col].ForeColor = Theme.ForStatus(s);
            it.SubItems[col].Font = Theme.SmallBold;
        }
    }

    // =====================================================================================
    //  Bench page: CPU / Memory / Storage
    // =====================================================================================
    internal class BenchPage : PageBase
    {
        readonly string category;
        readonly List<TestDef> tests;
        readonly DarkList list;
        readonly DarkList diskList;
        readonly Notes notes;
        readonly ConsoleBox con;
        readonly MeterBar meter;
        readonly BoltButton runSel, runAll, stop;
        readonly NumericUpDown n1, n2, n3;
        readonly Dictionary<string, List<TestResult>> last = new Dictionary<string, List<TestResult>>();
        bool suppress;
        readonly HashSet<TestDef> unsupported = new HashSet<TestDef>();

        public BenchPage(string category, string station, string title, string subtitle, List<TestDef> tests) : base(station, title, subtitle)
        {
            this.category = category; this.tests = tests;
            // toolbar
            var bar = Flow(); bar.Dock = DockStyle.Top; bar.Height = Theme.S(46);
            runSel = new BoltButton("RUN SELECTED", true) { Width = Theme.S(140) };
            runAll = new BoltButton("Run all", false) { Width = Theme.S(96) };
            stop = new BoltButton("Stop", false) { Width = Theme.S(80), Enabled = false };
            var selAll = new BoltButton("All", false) { Width = Theme.S(50) };
            var selNone = new BoltButton("None", false) { Width = Theme.S(58) };
            foreach (var b in new Control[] { runSel, runAll, stop }) b.Margin = new Padding(0, 0, Theme.S(8), 0);
            selAll.Margin = new Padding(Theme.S(14), 0, Theme.S(4), 0); selNone.Margin = new Padding(0, 0, Theme.S(4), 0);
            bar.Controls.AddRange(new Control[] { runSel, runAll, stop, selAll, selNone });
            if (category == "CPU")
            {
                n1 = Theme.Num(5, 3600, 20, 64); n2 = Theme.Num(10, 3600, 60, 64);
                bar.Controls.AddRange(new Control[] { OptLabel("Torture time (s)"), n1, OptLabel("Sustained load (s)"), n2 });
            }
            else if (category == "Memory")
            {
                n1 = Theme.Num(5, 90, 50, 56); n2 = Theme.Num(1, 50, 1, 50); n3 = Theme.Num(5, 3600, 30, 60);
                bar.Controls.AddRange(new Control[] { OptLabel("RAM to test (% of free)"), n1, OptLabel("Passes"), n2, OptLabel("Bit-fade wait (s)"), n3 });
            }
            else
            {
                n1 = Theme.Num(64, 16384, 512, 66); n2 = Theme.Num(100, 200000, 2000, 76); n3 = Theme.Num(64, 65536, 512, 70);
                bar.Controls.AddRange(new Control[] { OptLabel("Benchmark MB"), n1, OptLabel("Surface samples"), n2, OptLabel("Write-test MB"), n3 });
            }
            foreach (Control c in bar.Controls) if (c is NumericUpDown) c.Margin = new Padding(0, Theme.S(5), 0, 0);

            meter = new MeterBar { Caption = "Ready" };
            var meterP = Pad(meter, 0, 4, 0, 6, DockStyle.Top, 36);

            con = new ConsoleBox("TECH LOG  //  " + category.ToUpperInvariant() + " BENCH");
            var conP = Pad(con, 0, 10, 0, 0, DockStyle.Bottom, 230);

            // notes card
            var notesCard = new Card("Technician's notes");
            notes = new Notes();
            notes.Dock = DockStyle.Fill;
            notesCard.Controls.Add(notes);
            var notesP = Pad(notesCard, 10, 0, 0, 0, DockStyle.Right, 470);

            // tests card
            var testsCard = new Card(category == "Storage" ? "Drives & test procedures" : "Test procedures");
            list = new DarkList { CheckBoxes = true };
            list.Cols("Test", 300, "Est. time", 100, "Status", 74, "Result", 200);
            foreach (var t in tests)
            {
                var it = new ListViewItem(t.Name) { Tag = t, Checked = t.DefaultOn };
                it.SubItems.Add(t.Estimate);
                SetStatus(it, 2, TestStatus.Pending, "-");
                it.SubItems.Add("");
                list.Items.Add(it);
            }
            list.SelectedIndexChanged += (s, e) => { if (list.SelectedItems.Count > 0) ShowNotes((TestDef)list.SelectedItems[0].Tag); };
            if (category == "Storage")
            {
                diskList = new DarkList { CheckBoxes = true };
                diskList.Cols("Drive", 260, "Type", 140, "Size", 80, "Letters", 120);
                var dl = Pad(diskList, 0, 0, 0, 10, DockStyle.Top, 128);
                var cap = Theme.Lbl("Tick the drives to test, then the procedures to run on them:", Theme.Small, Theme.Dim);
                cap.Dock = DockStyle.Top;
                Theme.Dock(testsCard, list, dl, cap);
                diskList.ItemChecked += (s, e) => { if (!suppress) RefreshApplicability(); };
                list.ItemCheck += (s, e) =>
                {
                    if (suppress || e.NewValue != CheckState.Checked) return;
                    var t = (TestDef)list.Items[e.Index].Tag;
                    if (!unsupported.Contains(t)) return;
                    e.NewValue = CheckState.Unchecked;
                    BeginInvoke(new Action(() => MessageBox.Show(this, UnsupportedText(t), "Drive not supported", MessageBoxButtons.OK, MessageBoxIcon.Information)));
                };
            }
            else { list.Dock = DockStyle.Fill; testsCard.Controls.Add(list); }

            Theme.Dock(Body, testsCard, bar, meterP, conP, notesP);

            runSel.Click += (s, e) => Run(false);
            runAll.Click += (s, e) => Run(true);
            stop.Click += (s, e) => { if (RunEngine.Current != null) RunEngine.Current.Cancel(); stop.Enabled = false; };
            selAll.Click += (s, e) => { foreach (ListViewItem i in list.Items) i.Checked = true; };
            selNone.Click += (s, e) => { foreach (ListViewItem i in list.Items) i.Checked = false; };
            ShowWelcome();
        }

        void ShowWelcome()
        {
            notes.Clear();
            notes.Add(category.ToUpperInvariant() + " BENCH\n", Theme.Sub, Theme.Text);
            notes.Add("Select any procedure in the list to read what it does, whether it is safe, and how to read its results.\n", Theme.Body, Theme.Dim);
            notes.Section("Getting started", "Tick the procedures you want and press RUN SELECTED, or Run all. Progress shows in the meter and every step is written to the tech log below. When the run finishes you will be asked whether to save a PDF or text report.");
        }

        public override void OnShown()
        {
            if (diskList != null) FillDisks();
            list.FitLast();
            if (diskList != null) diskList.FitLast();
        }

        void FillDisks()
        {
            var checkedNums = new HashSet<int>(diskList.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => ((DiskInfo)i.Tag).Number));
            suppress = true;
            bool first = diskList.Items.Count == 0;
            diskList.Items.Clear();
            foreach (var d in Hardware.Disks)
            {
                var it = new ListViewItem(d.Title + (d.IsSystem ? "  (system)" : "")) { Tag = d, Checked = first || checkedNums.Contains(d.Number) };
                it.SubItems.Add(d.KindName); it.SubItems.Add(Fmt.Bytes(d.Size, false)); it.SubItems.Add(d.LettersText);
                diskList.Items.Add(it);
            }
            suppress = false;
            RefreshApplicability();
        }

        List<DiskInfo> CheckedDisks()
        {
            return diskList == null ? new List<DiskInfo>() : diskList.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (DiskInfo)i.Tag).ToList();
        }

        string UnsupportedText(TestDef t)
        {
            var disks = CheckedDisks();
            var sb = new System.Text.StringBuilder();
            sb.Append("\"" + t.Name + "\" can't run on the selected drive(s):\n\n");
            if (disks.Count == 0) sb.Append("  (no drive is ticked)\n");
            foreach (var d in disks) sb.Append("  Disk " + d.Number + " (" + d.KindName + "): " + t.NotApplicable(d) + "\n");
            var ok = Hardware.Disks.Where(d => t.NotApplicable(d) == null).ToList();
            sb.Append(ok.Count > 0
                ? "\nPlease pick a drive that this test supports, for example:\n" + string.Join("\n", ok.Select(d => "  " + d.Title + " - " + d.KindName).ToArray())
                : "\nNone of the drives in this PC are supported by this test.");
            return sb.ToString();
        }

        void RefreshApplicability()
        {
            if (diskList == null) return;
            var disks = CheckedDisks();
            suppress = true;
            foreach (ListViewItem it in list.Items)
            {
                var t = (TestDef)it.Tag;
                bool na = t.PerDisk && (disks.Count == 0 || (t.NotApplicable != null && disks.All(d => t.NotApplicable(d) != null)));
                if (na)
                {
                    unsupported.Add(t);
                    it.Checked = false;
                    it.ForeColor = Color.FromArgb(95, 101, 112);
                    SetStatus(it, 2, TestStatus.Skipped, "N/A");
                    it.SubItems[3].Text = disks.Count == 0 ? "tick a drive first" : "not supported by the selected drive(s) - pick a supported drive";
                }
                else if (unsupported.Remove(t))
                {
                    it.Checked = t.DefaultOn;
                    it.ForeColor = Theme.Text;
                    SetStatus(it, 2, TestStatus.Pending, "-");
                    it.SubItems[3].Text = "";
                }
            }
            suppress = false;
            if (list.SelectedItems.Count > 0) ShowNotes((TestDef)list.SelectedItems[0].Tag);
        }

        void ShowNotes(TestDef t)
        {
            notes.Clear();
            if (unsupported.Contains(t))
            {
                notes.Add("NOT AVAILABLE FOR THE SELECTED DRIVE(S)\n", Theme.SmallBold, Theme.Warn);
                notes.Add(UnsupportedText(t) + "\n\n", Theme.Body, Theme.Warn);
            }
            notes.Add(t.Name + "\n", Theme.Sub, Theme.Text);
            notes.Add("Estimated time: " + t.Estimate + (t.PerDisk ? "  (per drive)" : ""), Theme.Small, Theme.Dim);
            notes.Section("What this test does", t.What);
            notes.Section("Is it safe?", t.Safety);
            notes.Section("Reading the results", t.Reading);
            List<TestResult> rs;
            if (last.TryGetValue(t.Id, out rs) && rs.Count > 0)
            {
                notes.Add("\nLAST RESULT\n", Theme.SmallBold, Theme.Accent);
                foreach (var r in rs)
                {
                    notes.Add("[" + Report.StatusTag(r.Status) + "] ", Theme.SmallBold, Theme.ForStatus(r.Status));
                    notes.Add((r.Target.Length > 0 ? r.Target + ": " : "") + r.Summary + "\n", Theme.Body, Theme.Text);
                    foreach (var dl in r.Details.Take(45)) notes.Add("  " + dl + "\n", Theme.MonoSmall, Theme.Dim);
                    if (r.Recommendation.Length > 0) notes.Add("Recommendation: " + r.Recommendation + "\n", Theme.Body, Theme.Warn);
                    notes.Add("\n", Theme.Small, Theme.Dim);
                }
            }
            notes.ScrollTop();
        }

        TestOptions Options()
        {
            var o = new TestOptions();
            if (category == "CPU") { o.CpuSeconds = (int)n1.Value; o.SustainSeconds = (int)n2.Value; }
            else if (category == "Memory") { o.MemPercent = (int)n1.Value; o.MemPasses = (int)n2.Value; o.BitFadeSeconds = (int)n3.Value; }
            else { o.BenchMB = (int)n1.Value; o.SurfaceSamples = (int)n2.Value; o.WriteTestMB = (int)n3.Value; }
            return o;
        }

        void Run(bool all)
        {
            var chosen = list.Items.Cast<ListViewItem>().Where(i => (all || i.Checked) && !unsupported.Contains((TestDef)i.Tag)).ToList();
            if (chosen.Count == 0) { MessageBox.Show(this, diskList != null && unsupported.Count == list.Items.Count ? "None of these procedures support the selected drive(s). Please pick a supported drive." : "Tick at least one test procedure first.", "Nuts & Bolts"); return; }
            var items = new List<JobItem>();
            var disks = diskList == null ? null : diskList.Items.Cast<ListViewItem>().Where(i => i.Checked).Select(i => (DiskInfo)i.Tag).ToList();
            if (diskList != null && disks.Count == 0) { MessageBox.Show(this, "Tick at least one drive to test.", "Nuts & Bolts"); return; }
            foreach (var it in chosen)
            {
                var t = (TestDef)it.Tag;
                if (t.PerDisk)
                {
                    foreach (var d in disks)
                    {
                        string na = t.NotApplicable == null ? null : t.NotApplicable(d);
                        if (na == null) items.Add(new JobItem { Test = t, Disk = d });
                        else con.Log(string.Format("Skipping \"{0}\" on Disk {1}: {2}", t.Name, d.Number, na), LogKind.Warn);
                    }
                }
                else items.Add(new JobItem { Test = t });
                last[t.Id] = new List<TestResult>();
                SetStatus(it, 2, TestStatus.Pending, "QUEUED");
                it.SubItems[3].Text = "";
            }
            bool ok = RunEngine.Start(this, category + " Bench", items, Options(), con, meter,
                ji => { var li = Find(ji.Test); if (li != null) SetStatus(li, 2, TestStatus.Running, "RUNNING"); },
                (ji, r) =>
                {
                    var li = Find(ji.Test);
                    last[ji.Test.Id].Add(r);
                    if (li != null)
                    {
                        var worst = last[ji.Test.Id].OrderByDescending(x => Report.Severity(x.Status)).First();
                        SetStatus(li, 2, worst.Status, Report.StatusTag(worst.Status));
                        li.SubItems[3].Text = last[ji.Test.Id].Count > 1 ? string.Join(" | ", last[ji.Test.Id].Select(x => "D" + (x.Target.Length > 5 ? x.Target.Substring(5, x.Target.IndexOf(':') > 5 ? x.Target.IndexOf(':') - 5 : 1) : "") + ": " + Report.StatusTag(x.Status)).ToArray()) : worst.Summary;
                        if (li.Selected) ShowNotes(ji.Test);
                    }
                },
                (results, cancelled) =>
                {
                    runSel.Enabled = runAll.Enabled = true; stop.Enabled = false;
                    foreach (ListViewItem li in list.Items) if (li.SubItems[2].Text == "QUEUED" || li.SubItems[2].Text == "RUNNING") SetStatus(li, 2, TestStatus.Pending, "-");
                    ReportPrompt.Ask(this, results, category + " inspection " + (cancelled ? "stopped" : "complete"));
                });
            if (ok) { runSel.Enabled = runAll.Enabled = false; stop.Enabled = true; }
        }

        ListViewItem Find(TestDef t) { return list.Items.Cast<ListViewItem>().FirstOrDefault(i => i.Tag == t); }
    }

    // =====================================================================================
    //  Workbench (dashboard)
    // =====================================================================================
    internal class WorkbenchPage : PageBase
    {
        readonly Label cpuL, memL, sysL;
        readonly DarkList disks;
        readonly ConsoleBox con;
        readonly MeterBar meter;
        readonly BoltButton quick, stop;
        public Action Rescanned;

        public WorkbenchPage() : base("STATION 01  //  WORKBENCH", "Inspection Workbench", "Everything Nuts & Bolts found inside this PC, plus a one-click quick inspection.")
        {
            var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(150), ColumnCount = 3, RowCount = 1, BackColor = Theme.Bg, Margin = Padding.Empty };
            for (int i = 0; i < 3; i++) top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            Func<string, Color, Label> card = (title, stripe) =>
            {
                var c = new Card(title) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, Theme.S(10), 0), Stripe = stripe };
                var l = new Label { UseMnemonic = false, Dock = DockStyle.Fill, ForeColor = Theme.Text, Font = Theme.Body, BackColor = Theme.Panel };
                c.Controls.Add(l);
                top.Controls.Add(c);
                return l;
            };
            cpuL = card("Processor", Theme.Accent);
            memL = card("Memory", Theme.Info);
            sysL = card("System", Theme.Good);
            ((Control)sysL.Parent).Margin = Padding.Empty;

            var diskCard = new Card("Storage devices");
            disks = new DarkList();
            disks.Cols("Disk", 60, "Model", 250, "Type", 150, "Interface", 80, "Capacity", 86, "Health", 80, "Letters", 110, "Notes", 200);
            disks.Dock = DockStyle.Fill;
            diskCard.Controls.Add(disks);

            var bar = Flow(); bar.Dock = DockStyle.Top; bar.Height = Theme.S(52); bar.Padding = new Padding(0, Theme.S(10), 0, 0);
            quick = new BoltButton("QUICK INSPECTION", true) { Width = Theme.S(180), Height = Theme.S(36) };
            stop = new BoltButton("Stop", false) { Width = Theme.S(80), Height = Theme.S(36), Enabled = false };
            var rescan = new BoltButton("Rescan hardware", false) { Width = Theme.S(140), Height = Theme.S(36) };
            var desc = Theme.Lbl("Fast health check (~2-4 min): CPU ID + 10 s torture + error log, RAM inventory + random-pattern test,\nSMART / NVMe health, surface sample, dirty bit and error logs for every drive.", Theme.Small, Theme.Dim);
            desc.Margin = new Padding(Theme.S(12), Theme.S(2), 0, 0);
            quick.Margin = stop.Margin = rescan.Margin = new Padding(0, 0, Theme.S(8), 0);
            bar.Controls.AddRange(new Control[] { quick, stop, rescan, desc });

            meter = new MeterBar { Caption = "Ready" };
            var meterP = Pad(meter, 0, 6, 0, 4, DockStyle.Top, 36);
            con = new ConsoleBox("TECH LOG  //  WORKBENCH");
            var conP = Pad(con, 0, 10, 0, 0, DockStyle.Bottom, 210);
            var topP = Pad(top, 0, 0, 0, 10, DockStyle.Top, 160);
            Theme.Dock(Body, diskCard, topP, bar, meterP, conP);

            quick.Click += (s, e) => Quick();
            stop.Click += (s, e) => { if (RunEngine.Current != null) RunEngine.Current.Cancel(); };
            rescan.Click += (s, e) =>
            {
                if (Jobs.Busy) { MessageBox.Show(this, "Wait for the running job to finish first.", "Nuts & Bolts"); return; }
                Cursor = Cursors.WaitCursor;
                Hardware.RefreshAll();
                Cursor = Cursors.Default;
                OnShown();
                con.Log("Hardware rescanned: " + Hardware.Disks.Count + " drive(s) found.", LogKind.Info);
                if (Rescanned != null) Rescanned();
            };
            con.Log("Nuts & Bolts ready. " + Hardware.Disks.Count + " drive(s), " + Hardware.Sys.Threads + " logical CPUs, " + Fmt.Bytes(Hardware.Sys.RamTotal, true) + " RAM detected.", LogKind.Info);
        }

        public override void OnShown()
        {
            var s = Hardware.Sys;
            cpuL.Text = string.Format("{0}\n{1} cores / {2} threads\nRated {3} MHz\nL2 {4} KB  |  L3 {5} MB", s.Cpu, s.Cores, s.Threads, s.MaxMhz, s.L2KB, s.L3KB / 1024.0);
            var ms = new Native.MEMORYSTATUSEX(); Native.GlobalMemoryStatusEx(ms);
            memL.Text = string.Format("{0} installed\n{1} module(s)\n{2} free right now\n{3}% in use", Fmt.Bytes(s.RamTotal, true), s.RamModules, Fmt.Bytes(ms.ullAvailPhys, true), ms.dwMemoryLoad);
            sysL.Text = string.Format("{0}\n{1}\nBoard: {2}\nBIOS: {3}\nUp {4}", s.Machine, s.OS, s.Board, s.Bios, Fmt.Dur(s.Uptime));
            disks.Items.Clear();
            foreach (var d in Hardware.Disks)
            {
                var it = new ListViewItem("Disk " + d.Number) { Tag = d };
                it.SubItems.Add(d.Model); it.SubItems.Add(d.KindName); it.SubItems.Add(d.BusName); it.SubItems.Add(Fmt.Bytes(d.Size, false));
                var hs = d.WmiHealth == "Healthy" ? TestStatus.Pass : d.WmiHealth == "Warning" ? TestStatus.Warn : d.WmiHealth == "Unhealthy" ? TestStatus.Fail : TestStatus.Pending;
                SetStatus(it, 5, hs, d.WmiHealth);
                it.SubItems.Add(d.LettersText);
                it.SubItems.Add(d.IsSystem ? "System disk - protected from wipes" : d.Removable ? "Removable" : "");
                disks.Items.Add(it);
            }
            disks.FitLast();
        }

        void Quick()
        {
            var all = TestCatalog.All;
            Func<string, TestDef> T = id => all.First(t => t.Id == id);
            var items = new List<JobItem>();
            foreach (var id in new[] { "cpu.id", "cpu.int", "cpu.whea", "mem.inv", "mem.random", "mem.mdsched" }) items.Add(new JobItem { Test = T(id) });
            foreach (var d in Hardware.Disks)
                foreach (var id in new[] { "sto.id", "sto.smart", "sto.nvme", "sto.surface", "sto.dirty", "sto.events" })
                {
                    var t = T(id);
                    if (t.NotApplicable != null && t.NotApplicable(d) != null) continue;
                    items.Add(new JobItem { Test = t, Disk = d });
                }
            var o = new TestOptions { CpuSeconds = 10, MemPercent = 25, SurfaceSamples = 400 };
            bool ok = RunEngine.Start(this, "Quick Inspection", items, o, con, meter, null, (ji, r) => { },
                (results, cancelled) =>
                {
                    quick.Enabled = true; stop.Enabled = false;
                    ReportPrompt.Ask(this, results, "Quick inspection " + (cancelled ? "stopped" : "complete"));
                });
            if (ok) { quick.Enabled = false; stop.Enabled = true; }
        }
    }

    internal static class TestCatalog
    {
        public static List<TestDef> Cpu = CpuTests.Build();
        public static List<TestDef> Mem = MemTests.Build();
        public static List<TestDef> Sto = StorageTests.Build();
        public static List<TestDef> All { get { return Cpu.Concat(Mem).Concat(Sto).ToList(); } }
    }

    // =====================================================================================
    //  Repair toolbox
    // =====================================================================================
    internal class RepairPage : PageBase
    {
        readonly List<RepairTool> tools = RepairTools.Build();
        readonly DarkList list;
        readonly Notes notes;
        readonly ComboBox target;
        readonly Label targetLbl;
        readonly Label support;
        readonly BoltButton run, stop;
        readonly ConsoleBox con;
        readonly MeterBar meter;

        public RepairPage() : base("STATION 05  //  REPAIR TOOLBOX", "Repair Toolbox", "Hardware-safe fixes for the problems the benches can find. Every tool explains exactly what it changes before it runs.")
        {
            var lc = new Card("Tools");
            list = new DarkList { MultiSelect = false };
            list.Cols("Tool", 330, "Target", 90, "Last result", 120);
            foreach (var t in tools)
            {
                var it = new ListViewItem(t.Name) { Tag = t };
                it.SubItems.Add(t.Target == ToolTarget.Volume ? "volume" : t.Target == ToolTarget.Disk ? "disk" : "system");
                SetStatus(it, 2, TestStatus.Pending, "-");
                list.Items.Add(it);
            }
            list.Dock = DockStyle.Fill; lc.Controls.Add(list);

            var rc = new Card("Technician's notes");
            notes = new Notes();
            var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Theme.S(120), BackColor = Theme.Panel, FlowDirection = FlowDirection.LeftToRight, WrapContents = true };
            targetLbl = Theme.Lbl("Target:", Theme.SmallBold, Theme.Dim); targetLbl.Margin = new Padding(0, Theme.S(8), Theme.S(6), 0);
            target = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.S(330), BackColor = Theme.Panel2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat, Font = Theme.Body };
            run = new BoltButton("RUN TOOL", true) { Width = Theme.S(130), Margin = new Padding(0, Theme.S(8), Theme.S(8), 0) };
            stop = new BoltButton("Stop", false) { Width = Theme.S(80), Enabled = false, Margin = new Padding(0, Theme.S(8), 0, 0) };
            support = new Label { UseMnemonic = false, ForeColor = Theme.Warn, Font = Theme.Small, AutoSize = true, MaximumSize = new Size(Theme.S(480), 0), Margin = new Padding(0, Theme.S(4), 0, 0) };
            actions.Controls.AddRange(new Control[] { targetLbl, target, support, run, stop });
            actions.SetFlowBreak(target, true);
            actions.SetFlowBreak(support, true);
            target.SelectedIndexChanged += (s, e) => CheckSupport();
            Theme.Dock(rc, notes, actions);
            var rcP = Pad(rc, 10, 0, 0, 0, DockStyle.Right, 520);

            meter = new MeterBar { Caption = "Ready" };
            var meterP = Pad(meter, 0, 10, 0, 0, DockStyle.Bottom, 34);
            con = new ConsoleBox("TECH LOG  //  REPAIR TOOLBOX");
            var conP = Pad(con, 0, 10, 0, 0, DockStyle.Bottom, 240);
            Theme.Dock(Body, lc, conP, meterP, rcP);

            list.SelectedIndexChanged += (s, e) => SelectTool();
            run.Click += (s, e) => Run();
            stop.Click += (s, e) => { if (RunEngine.Current != null) RunEngine.Current.Cancel(); };
            list.Items[0].Selected = true;
        }

        RepairTool Cur { get { return list.SelectedItems.Count == 0 ? null : (RepairTool)list.SelectedItems[0].Tag; } }

        public override void OnShown() { SelectTool(); }

        void SelectTool()
        {
            var t = Cur;
            if (t == null) return;
            notes.Clear();
            notes.Add(t.Name + "\n", Theme.Sub, Theme.Text);
            notes.Section("What it does", t.What);
            notes.Section("Is it safe?", t.Safety);
            notes.Section("When to use it", t.When);
            notes.ScrollTop();
            target.Items.Clear();
            if (t.Target == ToolTarget.Volume)
            {
                foreach (var d in Hardware.Disks) foreach (var v in d.Volumes.Where(x => x.Letters.Length > 0))
                        target.Items.Add(new KeyValuePair<string, object>(string.Format("{0}  -  {1} free of {2}  (Disk {3})", v.Display, Fmt.Bytes(v.FreeBytes, false), Fmt.Bytes(v.TotalBytes, false), d.Number), v));
                target.Enabled = true;
            }
            else if (t.Target == ToolTarget.Disk)
            {
                foreach (var d in Hardware.Disks) target.Items.Add(new KeyValuePair<string, object>(d.Summary, d));
                target.Enabled = true;
            }
            else { target.Items.Add(new KeyValuePair<string, object>("Whole system", null)); target.Enabled = false; }
            target.DisplayMember = "Key";
            if (target.Items.Count > 0)
            {
                int firstOk = 0;
                if (t.Supports != null) for (int i = 0; i < target.Items.Count; i++) if (t.Supports(((KeyValuePair<string, object>)target.Items[i]).Value) == null) { firstOk = i; break; }
                target.SelectedIndex = firstOk;
            }
            CheckSupport();
        }

        string SupportProblem(RepairTool t, object tgt)
        {
            if (t.Target == ToolTarget.None) return null;
            if (target.Items.Count == 0) return t.Target == ToolTarget.Volume ? "No volumes with a drive letter were found, so this tool has nothing it can work on." : "No drives were found.";
            if (tgt == null) return "Choose a target first.";
            return t.Supports == null ? null : t.Supports(tgt);
        }

        void CheckSupport()
        {
            var t = Cur;
            if (t == null) return;
            object tgt = target.SelectedItem == null ? null : ((KeyValuePair<string, object>)target.SelectedItem).Value;
            string why = SupportProblem(t, tgt);
            bool anyOk = t.Target == ToolTarget.None || target.Items.Cast<KeyValuePair<string, object>>().Any(x => SupportProblem(t, x.Value) == null);
            if (why == null) { support.Text = ""; run.Enabled = !Jobs.Busy; }
            else
            {
                support.Text = "Not available for this target: " + why + (anyOk ? "\nPlease pick a " + (t.Target == ToolTarget.Volume ? "volume" : "drive") + " this tool supports." : "\nNone of the connected " + (t.Target == ToolTarget.Volume ? "volumes" : "drives") + " are supported by this tool.");
                run.Enabled = false;
            }
        }

        void Run()
        {
            var t = Cur;
            if (t == null) return;
            object tgt = target.SelectedItem == null ? null : ((KeyValuePair<string, object>)target.SelectedItem).Value;
            string why = SupportProblem(t, tgt);
            if (why != null) { MessageBox.Show(this, "\"" + t.Name + "\" can't be used here:\n\n" + why + "\n\nPlease pick a " + (t.Target == ToolTarget.Volume ? "volume" : "drive") + " that this tool supports.", "Unsupported target", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            string where = target.SelectedItem == null ? "" : ((KeyValuePair<string, object>)target.SelectedItem).Key;
            if (MessageBox.Show(this, "Run \"" + t.Name + "\"" + (t.Target != ToolTarget.None ? " on " + where : "") + "?\n\n" + t.Safety, "Confirm repair", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            var def = new TestDef { Id = t.Id, Category = "Repair", Name = t.Name, What = t.What, Run = t.Run };
            var ji = new JobItem { Test = def, Volume = tgt as VolumeInfo, Disk = tgt as DiskInfo };
            var li = list.SelectedItems[0];
            bool ok = RunEngine.Start(this, t.Name, new List<JobItem> { ji }, new TestOptions(), con, meter,
                x => SetStatus(li, 2, TestStatus.Running, "RUNNING"),
                (x, r) => SetStatus(li, 2, r.Status, Report.StatusTag(r.Status)),
                (results, cancelled) =>
                {
                    stop.Enabled = false; CheckSupport();
                    if (results.Count > 0)
                    {
                        var r = results[0];
                        notes.Add("\nRESULT\n", Theme.SmallBold, Theme.Accent);
                        notes.Add("[" + Report.StatusTag(r.Status) + "] ", Theme.SmallBold, Theme.ForStatus(r.Status));
                        notes.Add(r.Summary + "\n", Theme.Body, Theme.Text);
                        if (r.Recommendation.Length > 0) notes.Add(r.Recommendation + "\n", Theme.Body, Theme.Warn);
                    }
                    if (t.Id == "fix.rescan" || t.Id == "fix.online") Hardware.RefreshDisks();
                });
            if (ok) { run.Enabled = false; stop.Enabled = true; }
        }
    }

    // =====================================================================================
    //  Low-level format
    // =====================================================================================
    internal class WipePage : PageBase
    {
        readonly DarkList disks;
        readonly RadioButton rZero, rReinit, rTrim;
        readonly CheckBox cVerify, cPart;
        readonly TextBox confirm;
        readonly Label confirmLbl, stats, advice;
        readonly BoltButton start, stop;
        readonly ConsoleBox con;
        readonly MeterBar meter;
        ProgressStats ps;
        readonly WTimer timer;

        public WipePage() : base("STATION 06  //  LOW-LEVEL FORMAT", "Low-Level Format (Drive Wipe)", "Erases a whole drive back to a blank, factory-like state using the deepest method the drive type supports. DESTROYS ALL DATA on the chosen drive.")
        {
            var lc = new Card("Choose a drive") { Stripe = Theme.Bad };
            disks = new DarkList { MultiSelect = false };
            disks.Cols("Disk", 56, "Model", 220, "Type", 140, "Size", 80, "Status", 180);
            disks.Dock = DockStyle.Fill;
            var info = new Notes { Dock = DockStyle.Bottom, Height = Theme.S(230) };
            info.Add("ABOUT \"LOW-LEVEL FORMAT\"\n", Theme.SmallBold, Theme.Accent);
            info.Add("A true factory low-level format (writing the servo tracks and sector headers onto the platters) has been impossible outside the factory since the early 1990s; drives do not accept that command. What every 'LLF tool' really does today, and what Nuts & Bolts does, is one of these:\n", Theme.Body, Theme.Text);
            info.Add("- Zero-Fill: writes zeros to every addressable sector. While it does that, the drive firmware automatically swaps weak/pending sectors for spares. Best for mechanical drives, USB sticks and memory cards.\n", Theme.Body, Theme.Text);
            info.Add("- Firmware Reinitialize: Windows tells an NVMe drive to run its own internal Format/Sanitize, which erases every cell, including spare areas, in seconds.\n", Theme.Body, Theme.Text);
            info.Add("- Full-device TRIM: tells an SSD that every block is free. Fast and zero wear.\n", Theme.Body, Theme.Text);
            info.Add("None of these harm the hardware. They destroy the data. The Windows disk, and any disk holding the page file or this program, is locked out.", Theme.Body, Theme.Warn);
            Theme.Dock(lc, disks, info);

            var rc = new Card("Wipe procedure") { Stripe = Theme.Bad };
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Panel };
            Func<string, RadioButton> radio = t => new RadioButton { Text = t, ForeColor = Theme.Text, Font = Theme.Bold, AutoSize = true, Margin = new Padding(0, Theme.S(6), 0, 0) };
            rZero = radio("Zero-Fill every sector (all drive types)");
            rReinit = radio("Firmware Reinitialize (NVMe Format / Sanitize)");
            rTrim = radio("Full-device TRIM wipe (SSD)");
            cVerify = new CheckBox { Text = "Verify: read back every sector afterwards (doubles the time)", ForeColor = Theme.Text, AutoSize = true, Checked = true, Margin = new Padding(Theme.S(18), Theme.S(2), 0, 0) };
            cPart = new CheckBox { Text = "When finished, create a new partition and assign a drive letter", ForeColor = Theme.Text, AutoSize = true, Checked = true, Margin = new Padding(0, Theme.S(12), 0, 0) };
            advice = new Label { UseMnemonic = false, ForeColor = Theme.Dim, Font = Theme.Small, AutoSize = true, MaximumSize = new Size(Theme.S(440), 0), Margin = new Padding(0, Theme.S(10), 0, 0) };
            confirmLbl = Theme.Lbl("Select a drive first.", Theme.Bold, Theme.Hazard); confirmLbl.Margin = new Padding(0, Theme.S(16), 0, Theme.S(4));
            confirm = new TextBox { Width = Theme.S(220), BackColor = Theme.ConsoleBg, ForeColor = Theme.Hazard, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Mono, CharacterCasing = CharacterCasing.Upper };
            var row = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Panel, Margin = new Padding(0, Theme.S(14), 0, 0) };
            start = new BoltButton("START WIPE", false) { Danger = true, Width = Theme.S(160), Height = Theme.S(38), Enabled = false };
            stop = new BoltButton("Stop", false) { Width = Theme.S(80), Height = Theme.S(38), Enabled = false, Margin = new Padding(Theme.S(8), 0, 0, 0) };
            row.Controls.AddRange(new Control[] { start, stop });
            stats = new Label { UseMnemonic = false, ForeColor = Theme.Text, Font = Theme.Mono, AutoSize = true, Margin = new Padding(0, Theme.S(14), 0, 0), Text = "" };
            flow.Controls.AddRange(new Control[] { rZero, cVerify, rReinit, rTrim, cPart, advice, confirmLbl, confirm, row, stats });
            flow.Dock = DockStyle.Fill; rc.Controls.Add(flow);
            var rcP = Pad(rc, 10, 0, 0, 0, DockStyle.Right, 500);

            meter = new MeterBar { Caption = "Idle", FillColor = Theme.Bad };
            var meterP = Pad(meter, 0, 10, 0, 0, DockStyle.Bottom, 34);
            con = new ConsoleBox("TECH LOG  //  LOW-LEVEL FORMAT");
            var conP = Pad(con, 0, 10, 0, 0, DockStyle.Bottom, 200);
            var hz = new HazardBar { Dock = DockStyle.Top };
            var hzP = Pad(hz, 0, 0, 0, 10, DockStyle.Top, 17);
            Theme.Dock(Body, lc, hzP, conP, meterP, rcP);

            disks.SelectedIndexChanged += (s, e) => Recheck();
            foreach (var rb in new[] { rZero, rReinit, rTrim }) rb.CheckedChanged += (s, e) => Recheck();
            confirm.TextChanged += (s, e) => Recheck();
            start.Click += (s, e) => Start();
            stop.Click += (s, e) =>
            {
                if (RunEngine.Current != null && MessageBox.Show(this, "Stop the wipe? The drive will be left partially erased and unusable until wiped or partitioned again.", "Stop wipe", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    RunEngine.Current.Cancel();
            };
            timer = new WTimer { Interval = 500 };
            timer.Tick += (s, e) => ShowStats();
        }

        DiskInfo Cur { get { return disks.SelectedItems.Count == 0 ? null : (DiskInfo)disks.SelectedItems[0].Tag; } }

        public override void OnShown()
        {
            disks.Items.Clear();
            foreach (var d in Hardware.Disks)
            {
                var it = new ListViewItem(d.Number.ToString()) { Tag = d };
                it.SubItems.Add(d.Model); it.SubItems.Add(d.KindName); it.SubItems.Add(Fmt.Bytes(d.Size, false));
                if (d.IsSystem) { SetStatus(it, 4, TestStatus.Fail, "PROTECTED - system disk"); it.ForeColor = Theme.Dim; }
                else SetStatus(it, 4, TestStatus.Pass, "eligible");
                disks.Items.Add(it);
            }
            disks.FitLast();
            Recheck();
        }

        void Recheck()
        {
            var d = Cur;
            bool busy = Jobs.Busy;
            if (d == null)
            {
                rZero.Enabled = rReinit.Enabled = rTrim.Enabled = false;
                confirmLbl.Text = "Select a drive first."; start.Enabled = false; advice.Text = "";
                return;
            }
            if (d.IsSystem)
            {
                rZero.Enabled = rReinit.Enabled = rTrim.Enabled = false;
                confirmLbl.Text = "Not supported - protected system disk.";
                advice.Text = "Disk " + d.Number + " can't be wiped: " + d.SystemReason + ". A disk Windows is running from cannot be wiped from inside Windows.\n\nPlease pick a different (non-system) drive, or boot from another drive / a USB installer to wipe this one.";
                advice.ForeColor = Theme.Warn;
                start.Enabled = false; return;
            }
            advice.ForeColor = Theme.Dim;
            rZero.Enabled = true;
            rReinit.Enabled = d.IsNvme || d.Kind == DriveKind.SataSSD;
            rTrim.Enabled = d.IsFlash && d.Trim != 0;
            if (!rZero.Checked && !rReinit.Checked && !rTrim.Checked) { if (d.IsNvme) rReinit.Checked = true; else rZero.Checked = true; }
            if (rReinit.Checked && !rReinit.Enabled) rZero.Checked = true;
            if (rTrim.Checked && !rTrim.Enabled) rZero.Checked = true;
            cVerify.Enabled = rZero.Checked;
            string a;
            if (d.IsMechanical) a = "Mechanical drive: Zero-Fill is the right choice. Expect roughly 2-3 hours per TB (double with verify). Any weak sectors get remapped by the drive while it is being written.";
            else if (d.IsNvme) a = "NVMe SSD: Firmware Reinitialize is best (fast, erases spare areas, no wear). If the drive refuses it, use TRIM wipe. Zero-Fill works but costs one full drive-write of flash endurance.";
            else if (d.Kind == DriveKind.SataSSD) a = "SATA SSD: TRIM wipe is fast and wear-free. Firmware Reinitialize may not be supported on SATA. Zero-Fill works but uses one full drive-write of endurance.";
            else a = "Flash media / unknown type: Zero-Fill is the universal method and works on every drive.";
            if (!rReinit.Enabled) a += "\n\nFirmware Reinitialize is unavailable: it needs an NVMe or SATA SSD and this is a " + d.KindName + ".";
            if (!rTrim.Enabled) a += "\n\nTRIM wipe is unavailable: " + (d.IsFlash ? "this drive (or its adapter) does not support TRIM." : "TRIM only exists on solid-state/flash drives.");
            if (!rReinit.Enabled || !rTrim.Enabled) a += " To use a greyed-out method, please pick a drive that supports it.";
            advice.Text = a;
            string code = "ERASE " + d.Number;
            confirmLbl.Text = "Type  " + code + "  to arm the wipe:";
            start.Enabled = !busy && confirm.Text.Trim() == code;
        }

        void ShowStats()
        {
            if (ps == null) return;
            var el = DateTime.Now - ps.Began;
            string eta = ps.MBps > 0 && ps.Total > ps.Done ? Fmt.Dur(TimeSpan.FromSeconds((ps.Total - ps.Done) / 1e6 / ps.MBps)) : "-";
            stats.Text = string.Format("Phase:    {0}\nProgress: {1} / {2}\nSpeed:    {3:0} MB/s\nElapsed:  {4}\nETA:      {5}\nErrors:   {6}", ps.Phase, Fmt.Bytes(ps.Done, false), Fmt.Bytes(ps.Total, false), ps.MBps, Fmt.Dur(el), eta, ps.Errors);
        }

        void Start()
        {
            var d = Cur;
            if (d == null || d.IsSystem) return;
            var m = rReinit.Checked ? WipeMethod.FirmwareReinit : rTrim.Checked ? WipeMethod.TrimWipe : WipeMethod.ZeroFill;
            if (MessageBox.Show(this, string.Format("FINAL WARNING\n\nEvery file and partition on\n\n   Disk {0}: {1}  ({2})\n   {3}\n\nwill be permanently destroyed using {4}. This cannot be undone.\n\nContinue?", d.Number, d.Model, Fmt.Bytes(d.Size, false), d.LettersText, m),
                "Low-level format", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            ps = new ProgressStats();
            bool verify = cVerify.Checked, part = cPart.Checked;
            var def = new TestDef { Id = "llf", Category = "Low-Level Format", Name = "Low-Level Format (" + m + ")", What = "Whole-drive wipe: partition table removed, then " + m + ".", Run = c => Wiper.Run(c, m, verify, part, ps) };
            var ji = new JobItem { Test = def, Disk = d };
            confirm.Text = "";
            bool ok = RunEngine.Start(this, "Low-Level Format", new List<JobItem> { ji }, new TestOptions(), con, meter, null, (x, r) => { },
                (results, cancelled) =>
                {
                    timer.Stop(); ShowStats();
                    stop.Enabled = false;
                    Hardware.RefreshDisks();
                    OnShown();
                    ReportPrompt.Ask(this, results, "Low-level format " + (cancelled ? "stopped" : "finished"));
                });
            if (ok) { start.Enabled = false; stop.Enabled = true; timer.Start(); }
        }
    }

    // =====================================================================================
    //  Platter Doctor
    // =====================================================================================
    internal class StatTile : Control
    {
        public string Caption, Value = "-";
        public Color Accent = Theme.Text;
        public StatTile(string caption, Color c)
        {
            Caption = caption; Accent = c;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Size = new Size(Theme.S(104), Theme.S(50)); Margin = new Padding(0, 0, Theme.S(6), Theme.S(6));
        }
        public void Set(string v) { if (v != Value) { Value = v; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Panel2);
            using (var b = new SolidBrush(Accent)) g.FillRectangle(b, 0, 0, Theme.S(3), Height);
            TextRenderer.DrawText(g, Caption.ToUpperInvariant(), Theme.Station, new Point(Theme.S(9), Theme.S(5)), Theme.Dim, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, Value, Theme.Sub, new Point(Theme.S(8), Theme.S(21)), Theme.Text, TextFormatFlags.NoPrefix);
        }
    }

    internal class PlatterPage : PageBase
    {
        readonly DarkList disks;
        readonly CheckBox showAll, cZero, cForce;
        readonly RadioButton rScan, rRecover, rRefresh, rDeep;
        readonly Label modeMsg;
        readonly NumericUpDown nRetries, nStart, nEnd;
        readonly BoltButton start, stop;
        readonly SectorMapView map;
        readonly ConsoleBox con;
        readonly MeterBar meter;
        readonly Dictionary<string, StatTile> tiles = new Dictionary<string, StatTile>();
        readonly WTimer timer;
        SurfaceState st = new SurfaceState();

        public PlatterPage() : base("STATION 07  //  PLATTER DOCTOR", "Platter Doctor", "Low-level surface maintenance and data recovery for mechanical hard drives, working sector-by-sector beneath the file system.")
        {
            var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Theme.Panel };
            var lc = new Card("Patient & procedure");
            disks = new DarkList { MultiSelect = false, Width = Theme.S(410), Height = Theme.S(140) };
            disks.Cols("Disk", 50, "Model", 200, "Type", 120, "Size", 70);
            showAll = new CheckBox { Text = "Show non-mechanical drives (not recommended)", ForeColor = Theme.Dim, AutoSize = true, Font = Theme.Small };
            left.Controls.Add(disks); left.Controls.Add(showAll);
            Func<string, string, RadioButton> mode = (t, desc) =>
            {
                var rb = new RadioButton { Text = t, ForeColor = Theme.Text, Font = Theme.Bold, AutoSize = true, Margin = new Padding(0, Theme.S(8), 0, 0) };
                var l = new Label { UseMnemonic = false, Text = desc, ForeColor = Theme.Dim, Font = Theme.Small, AutoSize = true, MaximumSize = new Size(Theme.S(400), 0), Margin = new Padding(Theme.S(18), 0, 0, 0) };
                left.Controls.Add(rb); left.Controls.Add(l);
                return rb;
            };
            rScan = mode("1. Surface Scan (read-only)", "Reads every sector, timing each block. Maps good, slow, weak and unreadable areas. Changes nothing, so it is safe on any drive, including the Windows disk.");
            rRecover = mode("2. Sector Recovery", "Scan, plus every unreadable sector is retried up to N times, moving the heads away and back between attempts. Recovered data is written back so the drive can relocate it to a healthy spare. Very slow blocks are rewritten too.");
            rRefresh = mode("3. Magnetic Refresh", "Reads each 1 MB block, writes the identical data straight back and verifies it. This re-magnetizes weak bits at full strength before they fade, and forces the drive to remap anything it can no longer hold. Includes Sector Recovery.");
            rDeep = mode("4. Deep Refresh (bit-flip exercise)", "Like Magnetic Refresh, but every block is first written INVERTED (every 1 becomes 0) and verified, then restored and verified, so every magnetic domain is flipped both ways. A crash journal on the system drive lets an interrupted block be restored on next launch. Twice as slow.");
            rScan.Checked = true;
            modeMsg = new Label { UseMnemonic = false, ForeColor = Theme.Warn, Font = Theme.Small, AutoSize = true, MaximumSize = new Size(Theme.S(400), 0), Margin = new Padding(0, Theme.S(8), 0, 0) };
            left.Controls.Add(modeMsg);
            var opt = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Panel, Margin = new Padding(0, Theme.S(12), 0, 0) };
            nRetries = Theme.Num(1, 100, 8, 52); nStart = Theme.Num(0, 99, 0, 52); nEnd = Theme.Num(1, 100, 100, 56);
            Func<string, Label> ol = t => { var l = Theme.Lbl(t, Theme.Small, Theme.Dim); l.Margin = new Padding(0, Theme.S(5), Theme.S(4), 0); return l; };
            opt.Controls.AddRange(new Control[] { ol("Retries"), nRetries, ol("  From %"), nStart, ol("  To %"), nEnd });
            left.Controls.Add(opt);
            cZero = new CheckBox { Text = "Zero-fill sectors that stay unreadable (forces remapping;\ntheir contents are already lost)", ForeColor = Theme.Text, AutoSize = true, Font = Theme.Small, Margin = new Padding(0, Theme.S(8), 0, 0) };
            cForce = new CheckBox { Text = "Force-dismount volumes that are in use", ForeColor = Theme.Text, AutoSize = true, Font = Theme.Small, Margin = new Padding(0, Theme.S(4), 0, 0) };
            left.Controls.Add(cZero); left.Controls.Add(cForce);
            var row = new FlowLayoutPanel { AutoSize = true, BackColor = Theme.Panel, Margin = new Padding(0, Theme.S(12), 0, Theme.S(8)) };
            start = new BoltButton("START PROCEDURE", true) { Width = Theme.S(170), Height = Theme.S(38) };
            stop = new BoltButton("Stop", false) { Width = Theme.S(80), Height = Theme.S(38), Enabled = false, Margin = new Padding(Theme.S(8), 0, 0, 0) };
            row.Controls.AddRange(new Control[] { start, stop });
            left.Controls.Add(row);
            var note = new Label { UseMnemonic = false, ForeColor = Theme.Dim, Font = Theme.Small, AutoSize = true, MaximumSize = new Size(Theme.S(400), 0), Text = "Write modes need exclusive access: the drive's volumes are locked and dismounted for the duration, and the Windows disk is refused. Back up anything irreplaceable first - a dying drive can fail completely under a full surface pass." };
            left.Controls.Add(note);
            left.Dock = DockStyle.Fill; lc.Controls.Add(left);
            var lcP = Pad(lc, 0, 0, 10, 0, DockStyle.Left, 500);

            var rc = new Card("Surface map");
            var tileFlow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Theme.S(118), BackColor = Theme.Panel, WrapContents = true };
            foreach (var t in new[] { new KeyValuePair<string, Color>("Position", Theme.Accent), new KeyValuePair<string, Color>("Speed", Theme.Accent), new KeyValuePair<string, Color>("Elapsed", Theme.Dim), new KeyValuePair<string, Color>("ETA", Theme.Dim),
                new KeyValuePair<string, Color>("Slow", SectorMapView.Palette[3]), new KeyValuePair<string, Color>("Very slow", SectorMapView.Palette[4]), new KeyValuePair<string, Color>("Unreadable", SectorMapView.Palette[7]),
                new KeyValuePair<string, Color>("Recovered", SectorMapView.Palette[5]), new KeyValuePair<string, Color>("Remapped", SectorMapView.Palette[6]), new KeyValuePair<string, Color>("Refreshed", SectorMapView.Palette[2]) })
            {
                var tile = new StatTile(t.Key, t.Value);
                tiles[t.Key] = tile; tileFlow.Controls.Add(tile);
            }
            map = new SectorMapView { State = st };
            var legend = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(28), BackColor = Theme.Panel };
            legend.Paint += (s, e) =>
            {
                int x = 0;
                for (int i = 0; i < SectorMapView.Names.Length; i++)
                {
                    using (var b = new SolidBrush(SectorMapView.Palette[i])) e.Graphics.FillRectangle(b, x, Theme.S(10), Theme.S(10), Theme.S(10));
                    TextRenderer.DrawText(e.Graphics, SectorMapView.Names[i], Theme.Small, new Point(x + Theme.S(14), Theme.S(7)), Theme.Dim, TextFormatFlags.NoPrefix);
                    x += Theme.S(14) + TextRenderer.MeasureText(SectorMapView.Names[i], Theme.Small).Width + Theme.S(2);
                }
            };
            var mapP = Pad(map, 0, 4, 0, 4, DockStyle.Fill, 0);
            Theme.Dock(rc, mapP, tileFlow, legend);

            meter = new MeterBar { Caption = "Idle" };
            var meterP = Pad(meter, 0, 10, 0, 0, DockStyle.Bottom, 34);
            con = new ConsoleBox("TECH LOG  //  PLATTER DOCTOR");
            var conP = Pad(con, 0, 10, 0, 0, DockStyle.Bottom, 190);
            Theme.Dock(Body, rc, conP, meterP, lcP);

            showAll.CheckedChanged += (s, e) => OnShown();
            disks.SelectedIndexChanged += (s, e) => CheckModes();
            start.Click += (s, e) => Start();
            stop.Click += (s, e) => { if (RunEngine.Current != null) RunEngine.Current.Cancel(); };
            timer = new WTimer { Interval = 400 };
            timer.Tick += (s, e) => Stats();
        }

        public override void OnShown()
        {
            disks.Items.Clear();
            foreach (var d in Hardware.Disks.Where(x => showAll.Checked || x.IsMechanical || x.Kind == DriveKind.Unknown))
            {
                var it = new ListViewItem(d.Number.ToString()) { Tag = d };
                it.SubItems.Add(d.Model + (d.IsSystem ? " (system)" : "")); it.SubItems.Add(d.KindName); it.SubItems.Add(Fmt.Bytes(d.Size, false));
                disks.Items.Add(it);
            }
            CheckModes();
            if (disks.Items.Count == 0)
                con.Log("No mechanical hard drives detected. Tick 'Show non-mechanical drives' to scan SSDs/flash with Surface Scan.", LogKind.Warn);
            else disks.Items[0].Selected = true;
        }

        /// <summary>Returns why write modes can't be used on this drive, or null if they can.</summary>
        static string WriteBlock(DiskInfo d)
        {
            if (d.IsSystem) return "Disk " + d.Number + " is the system disk (" + d.SystemReason + "). Windows can't let go of it while it is running, so only Surface Scan (read-only) is available.";
            if (d.IsFlash) return "Disk " + d.Number + " is a " + d.KindName + ". It has no magnetic platters, so Recovery / Refresh would only add flash wear. Only Surface Scan is available.";
            if (d.Kind == DriveKind.Virtual) return "Disk " + d.Number + " is a virtual/RAID volume. The physical drives behind it can't be reached sector-by-sector, so only Surface Scan is available.";
            return null;
        }

        void CheckModes()
        {
            if (disks.SelectedItems.Count == 0)
            {
                foreach (var rb in new[] { rScan, rRecover, rRefresh, rDeep }) rb.Enabled = false;
                start.Enabled = false;
                modeMsg.Text = disks.Items.Count == 0 ? "No supported drive found. Platter Doctor is built for mechanical hard drives - connect one, or tick 'Show non-mechanical drives' to run a read-only scan." : "Pick a drive to examine.";
                return;
            }
            var d = (DiskInfo)disks.SelectedItems[0].Tag;
            string why = WriteBlock(d);
            rScan.Enabled = true;
            rRecover.Enabled = rRefresh.Enabled = rDeep.Enabled = why == null;
            cZero.Enabled = cForce.Enabled = why == null;
            if (why != null && !rScan.Checked) rScan.Checked = true;
            modeMsg.Text = why == null ? "" : why + "\nTo use the repair modes, please pick a non-system mechanical hard drive.";
            start.Enabled = !Jobs.Busy;
        }

        void Stats()
        {
            var s = st;
            double secs = (DateTime.Now - s.Began).TotalSeconds;
            tiles["Position"].Set(s.End > s.Start ? (100.0 * (s.Pos - s.Start) / (s.End - s.Start)).ToString("0.00") + "%" : "-");
            tiles["Speed"].Set(s.MBps > 0 ? s.MBps.ToString("0") + " MB/s" : "-");
            tiles["Elapsed"].Set(Fmt.Dur(TimeSpan.FromSeconds(secs)));
            tiles["ETA"].Set(s.MBps > 0 ? Fmt.Dur(TimeSpan.FromSeconds((s.End - s.Pos) / 1e6 / s.MBps)) : "-");
            tiles["Slow"].Set(s.Slow.ToString("N0")); tiles["Very slow"].Set(s.VerySlow.ToString("N0"));
            tiles["Unreadable"].Set(s.Unrecoverable.ToString("N0")); tiles["Recovered"].Set(s.Recovered.ToString("N0"));
            tiles["Remapped"].Set(s.Remapped.ToString("N0")); tiles["Refreshed"].Set(s.Rewritten.ToString("N0"));
        }

        void Start()
        {
            if (disks.SelectedItems.Count == 0) { MessageBox.Show(this, "Select a drive first.", "Nuts & Bolts"); return; }
            var d = (DiskInfo)disks.SelectedItems[0].Tag;
            var job = new SurfaceJob
            {
                Mode = rDeep.Checked ? SurfaceMode.DeepRefresh : rRefresh.Checked ? SurfaceMode.Refresh : rRecover.Checked ? SurfaceMode.Recover : SurfaceMode.Scan,
                Retries = (int)nRetries.Value, ZeroUnrecoverable = cZero.Checked, ForceDismount = cForce.Checked,
                StartPct = (double)nStart.Value, EndPct = (double)nEnd.Value
            };
            if (job.EndPct <= job.StartPct) { MessageBox.Show(this, "'To %' must be larger than 'From %'.", "Nuts & Bolts"); return; }
            if (job.Mode != SurfaceMode.Scan)
            {
                string why = WriteBlock(d);
                if (why != null) { MessageBox.Show(this, why + "\n\nPlease pick a drive this procedure supports.", "Drive not supported", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                string extra = "";
                if (MessageBox.Show(this, string.Format("{0} will write to Disk {1} ({2}).\n\nAll of its volumes ({3}) will be locked and dismounted until the procedure ends. Existing data is preserved: each block is read, rewritten with the same data and verified{4}.\n\nIf the drive is failing, back up irreplaceable files first.{5}\n\nStart now?",
                    job.Mode, d.Number, d.Model, d.LettersText, job.ZeroUnrecoverable ? ", except sectors that cannot be read at all, which will be zero-filled" : "", extra),
                    "Platter Doctor", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }
            st = new SurfaceState();
            map.State = st;
            var def = new TestDef { Id = "pd." + job.Mode, Category = "Platter Doctor", Name = "Platter Doctor - " + job.Mode, What = "Sector-level surface procedure (" + job.Mode + ") performed directly on the physical disk, beneath the file system.", Run = c => PlatterDoctor.Run(c, job, st) };
            var s0 = st;
            bool ok = RunEngine.Start(this, "Platter Doctor", new List<JobItem> { new JobItem { Test = def, Disk = d } }, new TestOptions(), con, meter, null, (x, r) => { },
                (results, cancelled) =>
                {
                    timer.Stop(); Stats();
                    stop.Enabled = false; CheckModes();
                    Hardware.RefreshDisks();
                    ReportPrompt.Ask(this, results, "Platter Doctor " + (cancelled ? "stopped" : "complete"));
                });
            if (ok) { start.Enabled = false; stop.Enabled = true; timer.Start(); }
        }
    }

    // =====================================================================================
    //  Reports
    // =====================================================================================
    internal class ReportsPage : PageBase
    {
        readonly DarkList list;
        readonly RichTextBox preview;
        public ReportsPage() : base("STATION 08  //  REPORTS", "Inspection Reports", "Every result from this session. Save it as a PDF or plain-text report for your records or your customer.")
        {
            var bar = Flow(); bar.Dock = DockStyle.Top; bar.Height = Theme.S(48);
            var pdf = new BoltButton("SAVE PDF", true) { Width = Theme.S(120) };
            var txt = new BoltButton("Save text", false) { Width = Theme.S(110) };
            var clr = new BoltButton("Clear session", false) { Width = Theme.S(130) };
            foreach (var b in new[] { pdf, txt, clr }) b.Margin = new Padding(0, 0, Theme.S(8), 0);
            bar.Controls.AddRange(new Control[] { pdf, txt, clr });
            var lc = new Card("Results this session");
            list = new DarkList();
            list.Cols("Time", 70, "Area", 110, "Test", 280, "Target", 200, "Status", 70, "Summary", 300);
            list.Dock = DockStyle.Fill; lc.Controls.Add(list);
            var lcP = Pad(lc, 0, 0, 0, 10, DockStyle.Top, 300);
            var pc = new Card("Report preview");
            preview = new RichTextBox { BackColor = Theme.ConsoleBg, ForeColor = Theme.Text, Font = Theme.MonoSmall, BorderStyle = BorderStyle.None, ReadOnly = true, WordWrap = false };
            Theme.DarkScroll(preview);
            preview.Dock = DockStyle.Fill; pc.Controls.Add(preview);
            Theme.Dock(Body, pc, bar, lcP);
            pdf.Click += (s, e) => { var r = Session.Snapshot(); if (r.Count == 0) Nothing(); else ReportPrompt.Save(this, r, "pdf"); };
            txt.Click += (s, e) => { var r = Session.Snapshot(); if (r.Count == 0) Nothing(); else ReportPrompt.Save(this, r, "txt"); };
            clr.Click += (s, e) => { if (MessageBox.Show(this, "Clear all results from this session?", "Nuts & Bolts", MessageBoxButtons.YesNo) == DialogResult.Yes) { Session.Clear(); OnShown(); } };
        }
        void Nothing() { MessageBox.Show(this, "No results yet - run some tests first.", "Nuts & Bolts"); }
        public override void OnShown()
        {
            var rs = Session.Snapshot();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var r in rs)
            {
                var it = new ListViewItem(r.Started.ToString("HH:mm:ss"));
                it.SubItems.Add(r.Category); it.SubItems.Add(r.TestName); it.SubItems.Add(r.Target);
                SetStatus(it, 4, r.Status, Report.StatusTag(r.Status));
                it.SubItems.Add(r.Summary);
                list.Items.Add(it);
            }
            list.EndUpdate();
            list.FitLast();
            preview.Text = Report.Text(rs);
        }
    }
}
