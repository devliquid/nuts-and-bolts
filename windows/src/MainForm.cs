using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using WTimer = System.Windows.Forms.Timer;

namespace NutsAndBolts
{
    internal class MainForm : Form
    {
        readonly List<NavButton> navs = new List<NavButton>();
        readonly List<PageBase> pages = new List<PageBase>();
        readonly Panel content;
        readonly Label statusL, countL, jobL;
        readonly Led jobLed;

        public MainForm()
        {
            Text = "Nuts & Bolts - PC Hardware Diagnostic & Repair Bench";
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.None;
            Size = new Size(Theme.S(1400), Theme.S(900));
            MinimumSize = new Size(Theme.S(1220), Theme.S(780));
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icons.MakeAppIcon(); } catch { }

            // header
            var header = new Panel { Dock = DockStyle.Top, Height = Theme.S(78), BackColor = Theme.Panel };
            var logo = new LogoView { Dock = DockStyle.Left };
            var right = new Panel { Dock = DockStyle.Right, Width = Theme.S(360), BackColor = Theme.Panel };
            bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
            var adminLed = new Led { On = admin ? Theme.Good : Theme.Bad, Location = new Point(Theme.S(10), Theme.S(18)) };
            var adminL = Theme.Lbl(admin ? "ADMINISTRATOR ACCESS  //  RAW HARDWARE OK" : "NOT ELEVATED - most tests need admin", Theme.Station, admin ? Theme.Good : Theme.Bad);
            adminL.Location = new Point(Theme.S(30), Theme.S(18));
            jobLed = new Led { On = Theme.Dim, Location = new Point(Theme.S(10), Theme.S(44)) };
            jobL = Theme.Lbl("BENCH IDLE", Theme.Station, Theme.Dim); jobL.Location = new Point(Theme.S(30), Theme.S(44));
            right.Controls.AddRange(new Control[] { adminLed, adminL, jobLed, jobL });
            header.Controls.Add(logo); header.Controls.Add(right);
            var hazard = new HazardBar();

            // nav
            var nav = new Panel { Dock = DockStyle.Left, Width = Theme.S(236), BackColor = Theme.Panel };
            var navFoot = new Label { UseMnemonic = false, Dock = DockStyle.Bottom, Height = Theme.S(54), ForeColor = Theme.Dim, Font = Theme.Small, Padding = new Padding(Theme.S(16), 0, 0, 0),
                Text = "Nuts & Bolts v1.0.2\nTests are non-destructive unless\nyou explicitly arm a write tool." };
            var wb = new WorkbenchPage();
            pages.Add(wb);
            pages.Add(new BenchPage("CPU", "STATION 02  //  CPU BENCH", "Processor Bench", "Correctness torture tests, throttling and per-core checks. Every test is self-verifying against known mathematical answers.", TestCatalog.Cpu));
            pages.Add(new BenchPage("Memory", "STATION 03  //  MEMORY BENCH", "Memory Bench", "Industry-standard RAM pattern tests (March C-, walking bits, own-address, bit-fade...) run on free memory - no other data is touched.", TestCatalog.Mem));
            pages.Add(new BenchPage("Storage", "STATION 04  //  STORAGE BENCH", "Storage Bench", "SMART / NVMe health, raw-sector benchmarks, surface sampling and file-system checks for HDDs, SSDs, NVMe, USB and memory cards.", TestCatalog.Sto));
            pages.Add(new RepairPage());
            pages.Add(new WipePage());
            pages.Add(new PlatterPage());
            pages.Add(new ReportsPage());
            wb.Rescanned = () => { foreach (var p in pages) if (p != wb) p.OnShown(); };
            string[,] nd = { { "STATION 01", "Workbench", "bench" }, { "STATION 02", "CPU Bench", "cpu" }, { "STATION 03", "Memory Bench", "ram" }, { "STATION 04", "Storage Bench", "disk" },
                             { "STATION 05", "Repair Toolbox", "wrench" }, { "STATION 06", "Low-Level Format", "format" }, { "STATION 07", "Platter Doctor", "platter" }, { "STATION 08", "Reports", "report" } };
            var navStack = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel, Padding = new Padding(0, Theme.S(12), 0, 0) };
            for (int i = nd.GetLength(0) - 1; i >= 0; i--)
            {
                int idx = i;
                var b = new NavButton(nd[i, 0], nd[i, 1], nd[i, 2]);
                b.Click += (s, e) => Show(idx);
                navs.Insert(0, b);
                navStack.Controls.Add(b);
            }
            nav.Controls.Add(navStack); nav.Controls.Add(navFoot);
            var navLine = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Border };

            content = new Panel { BackColor = Theme.Bg };
            foreach (var p in pages) { p.Dock = DockStyle.Fill; p.Visible = false; content.Controls.Add(p); }

            // status bar
            var status = new Panel { Dock = DockStyle.Bottom, Height = Theme.S(26), BackColor = Theme.Panel };
            statusL = Theme.Lbl("", Theme.Small, Theme.Dim); statusL.Location = new Point(Theme.S(12), Theme.S(5));
            countL = new Label { UseMnemonic = false, Dock = DockStyle.Right, Width = Theme.S(420), TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.Dim, Font = Theme.Small, Padding = new Padding(0, 0, Theme.S(12), 0) };
            status.Controls.Add(statusL); status.Controls.Add(countL);

            Theme.Dock(this, content, header, hazard, status, nav, navLine);

            var t = new WTimer { Interval = 500 };
            t.Tick += (s, e) => Tick();
            t.Start();
            Show(0);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int one = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref one, 4); } catch { }
        }

        void Show(int i)
        {
            for (int k = 0; k < pages.Count; k++)
            {
                navs[k].Selected = k == i;
                if (k == i) { pages[k].Visible = true; pages[k].BringToFront(); pages[k].OnShown(); }
                else pages[k].Visible = false;
            }
        }

        void Tick()
        {
            bool busy = Jobs.Busy;
            jobLed.On = busy ? (DateTime.Now.Millisecond < 500 ? Theme.Accent : Theme.AccentDark) : Theme.Dim;
            jobLed.Invalidate();
            jobL.Text = busy ? "WORKING: " + Jobs.Current.ToUpperInvariant() : "BENCH IDLE";
            jobL.ForeColor = busy ? Theme.Accent : Theme.Dim;
            var r = Session.Snapshot();
            countL.Text = string.Format("Session: {0} results  |  {1} pass  {2} warn  {3} fail", r.Count, r.Count(x => x.Status == TestStatus.Pass), r.Count(x => x.Status == TestStatus.Warn), r.Count(x => x.Status == TestStatus.Fail || x.Status == TestStatus.Error));
            statusL.Text = string.Format("{0}  |  {1}  |  {2} drive(s)", Hardware.Sys.Machine, Hardware.Sys.Cpu, Hardware.Disks.Count);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (Jobs.Busy)
            {
                if (MessageBox.Show(this, "A job is still running (" + Jobs.Current + "). Stop it and exit?\n\nWrite operations stop safely at the end of the current block.", "Nuts & Bolts", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) { e.Cancel = true; return; }
                if (RunEngine.Current != null) RunEngine.Current.Cancel();
                for (int i = 0; i < 100 && Jobs.Busy; i++) { Application.DoEvents(); Thread.Sleep(100); }
            }
            base.OnFormClosing(e);
        }
    }

    internal static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => MessageBox.Show("Unexpected error: " + e.Exception.Message + "\n\n" + e.Exception.StackTrace, "Nuts & Bolts", MessageBoxButtons.OK, MessageBoxIcon.Error);
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;
            Theme.Init();

            // splash while hardware is detected
            var splash = new Form { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.CenterScreen, Size = new Size(Theme.S(520), Theme.S(170)), BackColor = Theme.Panel, ShowInTaskbar = false, TopMost = true };
            var logo = new LogoView { Dock = DockStyle.Top, Height = Theme.S(90) };
            var msg = new Label { UseMnemonic = false, Dock = DockStyle.Fill, Text = "Tightening bolts... detecting CPU, memory and drives", ForeColor = Theme.Dim, Font = Theme.Body, TextAlign = ContentAlignment.MiddleCenter };
            splash.Controls.Add(msg); splash.Controls.Add(logo); splash.Controls.Add(new HazardBar { Dock = DockStyle.Bottom });
            splash.Show(); Application.DoEvents();
            var th = new Thread(() => { try { Hardware.RefreshAll(); } catch { } });
            th.Start();
            while (th.IsAlive) { Application.DoEvents(); Thread.Sleep(30); }
            splash.Close();

            var pending = RefreshJournal.Pending();
            if (pending != null)
            {
                if (MessageBox.Show(string.Format("A Deep Refresh on Disk {0} was interrupted (power loss or crash) while a 1 MB block at offset {1:N0} was temporarily inverted.\n\nRestore that block's original data now? (Strongly recommended.)", pending.Disk, pending.Offset),
                    "Nuts & Bolts - crash recovery", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                {
                    string res;
                    try { res = RefreshJournal.Restore(pending); } catch (Exception ex) { res = "Restore failed: " + ex.Message; }
                    MessageBox.Show(res, "Nuts & Bolts - crash recovery");
                }
            }
            Application.Run(new MainForm());
        }
    }
}
