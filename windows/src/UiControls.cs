using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace NutsAndBolts
{
    internal static class Theme
    {
        public static float Scale = 1f;
        public static int S(int v) { return (int)Math.Round(v * Scale); }
        public static float Sf(float v) { return v * Scale; }

        public static readonly Color Bg = Color.FromArgb(17, 19, 23);
        public static readonly Color Panel = Color.FromArgb(26, 29, 35);
        public static readonly Color Panel2 = Color.FromArgb(35, 39, 46);
        public static readonly Color Panel3 = Color.FromArgb(46, 51, 60);
        public static readonly Color Border = Color.FromArgb(55, 61, 72);
        public static readonly Color Text = Color.FromArgb(226, 230, 236);
        public static readonly Color Dim = Color.FromArgb(138, 146, 158);
        public static readonly Color Accent = Color.FromArgb(255, 138, 22);
        public static readonly Color AccentDark = Color.FromArgb(196, 98, 6);
        public static readonly Color Hazard = Color.FromArgb(255, 196, 0);
        public static readonly Color Good = Color.FromArgb(46, 204, 113);
        public static readonly Color Warn = Color.FromArgb(241, 196, 15);
        public static readonly Color Bad = Color.FromArgb(235, 77, 61);
        public static readonly Color Info = Color.FromArgb(72, 166, 232);
        public static readonly Color ConsoleBg = Color.FromArgb(9, 11, 13);
        public static readonly Color Phosphor = Color.FromArgb(118, 250, 150);

        public static Font Body, Bold, Small, SmallBold, Head, Sub, Mono, MonoSmall, Station, Huge, NavFont;

        public static void Init()
        {
            string disp = Has("Bahnschrift SemiBold") ? "Bahnschrift SemiBold" : "Segoe UI Semibold";
            string dispC = Has("Bahnschrift SemiBold Condensed") ? "Bahnschrift SemiBold Condensed" : disp;
            Body = new Font("Segoe UI", 9.5f);
            Bold = new Font("Segoe UI Semibold", 9.5f);
            Small = new Font("Segoe UI", 8.5f);
            SmallBold = new Font("Segoe UI Semibold", 8.5f);
            Head = new Font(disp, 19f);
            Sub = new Font(disp, 11.5f);
            Huge = new Font(dispC, 26f);
            NavFont = new Font(disp, 10.5f);
            Mono = new Font("Consolas", 9.5f);
            MonoSmall = new Font("Consolas", 8.5f);
            Station = new Font("Consolas", 8.5f, FontStyle.Bold);
        }

        static bool Has(string family)
        {
            using (var f = new InstalledFontCollection())
                return f.Families.Any(x => x.Name.Equals(family, StringComparison.OrdinalIgnoreCase));
        }

        public static Color ForStatus(TestStatus s)
        {
            switch (s)
            {
                case TestStatus.Pass: return Good;
                case TestStatus.Warn: return Warn;
                case TestStatus.Fail: case TestStatus.Error: return Bad;
                case TestStatus.Info: return Info;
                case TestStatus.Running: return Accent;
                default: return Dim;
            }
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Color Mix(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static void DarkScroll(Control c)
        {
            if (c.IsHandleCreated) Native.SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
            else c.HandleCreated += (s, e) => Native.SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
        }

        public static Label Lbl(string text, Font f, Color c)
        {
            return new Label { UseMnemonic = false, Text = text, Font = f, ForeColor = c, AutoSize = true, BackColor = Color.Transparent };
        }

        public static NumericUpDown Num(int min, int max, int val, int width)
        {
            var n = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, val)), Width = S(width), BackColor = Panel2, ForeColor = Text, BorderStyle = BorderStyle.FixedSingle, Font = Body };
            return n;
        }

        /// <summary>Adds a Fill control plus edge-docked controls listed outermost first.</summary>
        public static void Dock(Control parent, Control fill, params Control[] edgesOuterToInner)
        {
            if (fill != null) { fill.Dock = DockStyle.Fill; parent.Controls.Add(fill); }
            for (int i = edgesOuterToInner.Length - 1; i >= 0; i--) parent.Controls.Add(edgesOuterToInner[i]);
        }
    }

    // ------------------------------------------------------------------ icons & logo

    internal static class Icons
    {
        public static void Draw(Graphics g, string key, RectangleF r, Color c)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = r.X, y = r.Y, w = r.Width, h = r.Height;
            using (var p = new Pen(c, Math.Max(1.4f, w / 13f)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var b = new SolidBrush(c))
            {
                switch (key)
                {
                    case "bench":
                        g.DrawRectangle(p, x + w * .08f, y + h * .38f, w * .84f, h * .48f);
                        g.DrawRectangle(p, x + w * .34f, y + h * .18f, w * .32f, h * .2f);
                        g.DrawLine(p, x + w * .08f, y + h * .58f, x + w * .92f, y + h * .58f);
                        g.FillRectangle(b, x + w * .44f, y + h * .52f, w * .12f, h * .14f);
                        break;
                    case "cpu":
                        g.DrawRectangle(p, x + w * .24f, y + h * .24f, w * .52f, h * .52f);
                        g.FillRectangle(b, x + w * .38f, y + h * .38f, w * .24f, h * .24f);
                        for (int i = 0; i < 3; i++)
                        {
                            float o = .34f + i * .16f;
                            g.DrawLine(p, x + w * o, y + h * .06f, x + w * o, y + h * .22f);
                            g.DrawLine(p, x + w * o, y + h * .78f, x + w * o, y + h * .94f);
                            g.DrawLine(p, x + w * .06f, y + h * o, x + w * .22f, y + h * o);
                            g.DrawLine(p, x + w * .78f, y + h * o, x + w * .94f, y + h * o);
                        }
                        break;
                    case "ram":
                        g.DrawRectangle(p, x + w * .05f, y + h * .3f, w * .9f, h * .36f);
                        for (int i = 0; i < 4; i++) g.FillRectangle(b, x + w * (.12f + i * .2f), y + h * .38f, w * .13f, h * .2f);
                        for (int i = 0; i < 7; i++) g.DrawLine(p, x + w * (.14f + i * .12f), y + h * .66f, x + w * (.14f + i * .12f), y + h * .78f);
                        break;
                    case "disk":
                        using (var path = Theme.Round(new RectangleF(x + w * .14f, y + h * .08f, w * .72f, h * .84f), w * .08f)) g.DrawPath(p, path);
                        g.DrawEllipse(p, x + w * .27f, y + h * .2f, w * .46f, w * .46f);
                        g.FillEllipse(b, x + w * .46f, y + h * .39f, w * .08f, w * .08f);
                        g.DrawLine(p, x + w * .72f, y + h * .82f, x + w * .55f, y + h * .5f);
                        break;
                    case "wrench":
                        g.DrawLine(new Pen(c, w * .14f) { StartCap = LineCap.Round, EndCap = LineCap.Round }, x + w * .2f, y + h * .8f, x + w * .58f, y + h * .42f);
                        g.DrawArc(new Pen(c, w * .12f), x + w * .5f, y + h * .1f, w * .38f, h * .38f, 100, 290);
                        break;
                    case "format":
                        var tri = new[] { new PointF(x + w * .5f, y + h * .08f), new PointF(x + w * .94f, y + h * .88f), new PointF(x + w * .06f, y + h * .88f) };
                        g.DrawPolygon(p, tri);
                        g.DrawLine(p, x + w * .5f, y + h * .38f, x + w * .5f, y + h * .62f);
                        g.FillEllipse(b, x + w * .45f, y + h * .7f, w * .1f, w * .1f);
                        break;
                    case "platter":
                        g.DrawEllipse(p, x + w * .08f, y + h * .08f, w * .84f, h * .84f);
                        g.DrawEllipse(p, x + w * .28f, y + h * .28f, w * .44f, h * .44f);
                        g.FillEllipse(b, x + w * .44f, y + h * .44f, w * .12f, h * .12f);
                        g.DrawLine(new Pen(Theme.Accent, Math.Max(1.6f, w / 10f)) { StartCap = LineCap.Round, EndCap = LineCap.Round }, x + w * .92f, y + h * .95f, x + w * .6f, y + h * .4f);
                        break;
                    case "report":
                        var pg = new[] { new PointF(x + w * .2f, y + h * .06f), new PointF(x + w * .62f, y + h * .06f), new PointF(x + w * .82f, y + h * .26f), new PointF(x + w * .82f, y + h * .94f), new PointF(x + w * .2f, y + h * .94f) };
                        g.DrawPolygon(p, pg);
                        for (int i = 0; i < 4; i++) g.DrawLine(p, x + w * .32f, y + h * (.4f + i * .13f), x + w * (i == 3 ? .55f : .7f), y + h * (.4f + i * .13f));
                        break;
                }
            }
        }

        public static void Nut(Graphics g, RectangleF r)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, rad = Math.Min(r.Width, r.Height) / 2;
            var pts = new PointF[6];
            for (int i = 0; i < 6; i++) { double a = Math.PI / 180 * (60 * i); pts[i] = new PointF(cx + (float)(rad * Math.Cos(a)), cy + (float)(rad * Math.Sin(a))); }
            using (var lg = new LinearGradientBrush(new RectangleF(r.X, r.Y, r.Width, r.Height), Color.FromArgb(255, 176, 66), Color.FromArgb(190, 86, 4), 60f))
                g.FillPolygon(lg, pts);
            using (var pen = new Pen(Color.FromArgb(120, 50, 0), Math.Max(1f, rad / 16))) g.DrawPolygon(pen, pts);
            // bevel highlight
            var inner = new PointF[6];
            for (int i = 0; i < 6; i++) { double a = Math.PI / 180 * (60 * i); inner[i] = new PointF(cx + (float)(rad * .82 * Math.Cos(a)), cy + (float)(rad * .82 * Math.Sin(a))); }
            using (var pen = new Pen(Color.FromArgb(90, 255, 230, 180), Math.Max(1f, rad / 20))) g.DrawPolygon(pen, inner);
            float hr = rad * .46f;
            using (var hb = new SolidBrush(Theme.Bg)) g.FillEllipse(hb, cx - hr, cy - hr, hr * 2, hr * 2);
            using (var tp = new Pen(Color.FromArgb(150, 255, 160, 60), Math.Max(1f, rad / 18)))
            {
                g.DrawEllipse(tp, cx - hr, cy - hr, hr * 2, hr * 2);
                g.DrawArc(tp, cx - hr * .72f, cy - hr * .72f, hr * 1.44f, hr * 1.44f, 200, 120);
            }
        }

        public static Icon MakeAppIcon()
        {
            var bmp = new Bitmap(64, 64);
            using (var g = Graphics.FromImage(bmp)) { g.Clear(Color.Transparent); Nut(g, new RectangleF(2, 2, 60, 60)); }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }

    // ------------------------------------------------------------------ controls

    internal class BoltButton : Control
    {
        public bool Primary, Danger;
        bool hover, down;
        public BoltButton(string text, bool primary)
        {
            Text = text; Primary = primary;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            Font = Theme.Bold; Cursor = Cursors.Hand;
            Size = new Size(Theme.S(130), Theme.S(34));
            BackColor = Color.Transparent;
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Color fill, border, text;
            if (!Enabled) { fill = Theme.Panel2; border = Theme.Border; text = Color.FromArgb(90, 96, 106); }
            else if (Danger) { fill = hover ? Color.FromArgb(250, 95, 78) : Theme.Bad; border = Color.FromArgb(150, 30, 20); text = Color.White; }
            else if (Primary) { fill = hover ? Color.FromArgb(255, 160, 60) : Theme.Accent; border = Theme.AccentDark; text = Color.FromArgb(25, 16, 6); }
            else { fill = hover ? Theme.Panel3 : Theme.Panel2; border = hover ? Theme.Accent : Theme.Border; text = Theme.Text; }
            if (down && Enabled) fill = Theme.Mix(fill, Color.Black, .18f);
            using (var path = Theme.Round(r, Theme.Sf(4)))
            {
                using (var lg = new LinearGradientBrush(r, Theme.Mix(fill, Color.White, Enabled ? .08f : 0f), Theme.Mix(fill, Color.Black, .08f), 90f)) g.FillPath(lg, path);
                using (var p = new Pen(border)) g.DrawPath(p, path);
            }
            // rivets
            if (Enabled && (Primary || Danger))
            {
                float rv = Theme.Sf(2.2f);
                using (var rb = new SolidBrush(Color.FromArgb(90, 0, 0, 0)))
                {
                    g.FillEllipse(rb, Theme.Sf(6), Height / 2f - rv, rv * 2, rv * 2);
                    g.FillEllipse(rb, Width - Theme.Sf(6) - rv * 2, Height / 2f - rv, rv * 2, rv * 2);
                }
            }
            TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), text, TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    internal class NavButton : Control
    {
        public string IconKey, Station;
        bool selected, hover;
        public bool Selected { get { return selected; } set { selected = value; Invalidate(); } }
        public NavButton(string station, string text, string icon)
        {
            Station = station; Text = text; IconKey = icon;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(52); Dock = DockStyle.Top; Cursor = Cursors.Hand;
        }
        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(selected ? Theme.Panel2 : hover ? Color.FromArgb(31, 34, 41) : Theme.Panel);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (selected)
            {
                using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, 0, Theme.S(6), Theme.S(4), Height - Theme.S(12));
            }
            int ic = Theme.S(24);
            Icons.Draw(g, IconKey, new RectangleF(Theme.S(18), (Height - ic) / 2f, ic, ic), selected ? Theme.Accent : hover ? Theme.Text : Theme.Dim);
            TextRenderer.DrawText(g, Station, Theme.Station, new Point(Theme.S(54), Theme.S(8)), selected ? Theme.Accent : Theme.Dim, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, Text, Theme.NavFont, new Point(Theme.S(53), Theme.S(23)), selected ? Theme.Text : Color.FromArgb(196, 202, 212), TextFormatFlags.NoPrefix);
        }
    }

    internal class HazardBar : Control
    {
        public HazardBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(7); Dock = DockStyle.Top;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Color.FromArgb(20, 20, 20));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Theme.Sf(14);
            using (var b = new SolidBrush(Theme.Hazard))
                for (float x = -Height; x < Width + Height; x += s * 2)
                    g.FillPolygon(b, new[] { new PointF(x, Height), new PointF(x + s, Height), new PointF(x + s + Height, 0), new PointF(x + Height, 0) });
        }
    }

    internal class MeterBar : Control
    {
        double value;
        public string Caption = "";
        public Color FillColor = Theme.Accent;
        public double Value { get { return value; } set { this.value = Math.Max(0, Math.Min(1, value)); Invalidate(); } }
        public MeterBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = Theme.S(24);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, Theme.Sf(3)))
            {
                using (var b = new SolidBrush(Theme.ConsoleBg)) g.FillPath(b, path);
                g.SetClip(path);
                float seg = Theme.Sf(6), fillW = (float)(r.Width * value);
                using (var lg = new LinearGradientBrush(new RectangleF(0, 0, Math.Max(1, Width), Height), Theme.Mix(FillColor, Color.Black, .25f), FillColor, 0f))
                    for (float x = 2; x < fillW - 1; x += seg)
                        g.FillRectangle(lg, x, 3, Math.Min(seg - Theme.Sf(1.5f), fillW - x), Height - 6);
                g.ResetClip();
                using (var p = new Pen(Theme.Border)) g.DrawPath(p, path);
            }
            string t = Caption.Length > 0 ? Caption : (value * 100).ToString("0") + "%";
            TextRenderer.DrawText(g, t, Theme.SmallBold, ClientRectangle, Color.White, TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    internal class Card : Panel
    {
        public string Title;
        public Color Stripe = Theme.Accent;
        public Card(string title)
        {
            Title = title;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Panel;
            Padding = new Padding(Theme.S(12), Theme.S(title == null ? 10 : 34), Theme.S(12), Theme.S(10));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(r, Theme.Sf(6)))
            {
                using (var b = new SolidBrush(Theme.Panel)) g.FillPath(b, path);
                using (var p = new Pen(Theme.Border)) g.DrawPath(p, path);
            }
            if (Title != null)
            {
                using (var b = new SolidBrush(Stripe)) g.FillRectangle(b, Theme.S(12), Theme.S(13), Theme.S(3), Theme.S(13));
                TextRenderer.DrawText(g, Title.ToUpperInvariant(), Theme.SmallBold, new Point(Theme.S(20), Theme.S(11)), Theme.Dim, TextFormatFlags.NoPrefix);
                // corner screws
                float sr = Theme.Sf(2.5f);
                using (var sb = new SolidBrush(Theme.Panel3))
                {
                    g.FillEllipse(sb, Width - Theme.S(14), Theme.S(10), sr * 2, sr * 2);
                    g.FillEllipse(sb, Width - Theme.S(14), Height - Theme.S(14), sr * 2, sr * 2);
                }
            }
        }
    }

    internal class ConsoleBox : UserControl, ILogSink
    {
        readonly RichTextBox box;
        readonly ConcurrentQueue<Tuple<string, LogKind>> q = new ConcurrentQueue<Tuple<string, LogKind>>();
        readonly Timer timer;
        public ConsoleBox(string title)
        {
            BackColor = Theme.ConsoleBg;
            Padding = new Padding(Theme.S(1));
            var head = new Panel { Dock = DockStyle.Top, Height = Theme.S(24), BackColor = Theme.Panel2 };
            head.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(Theme.Bad)) e.Graphics.FillEllipse(b, Theme.S(10), Theme.S(8), Theme.S(8), Theme.S(8));
                using (var b = new SolidBrush(Theme.Warn)) e.Graphics.FillEllipse(b, Theme.S(22), Theme.S(8), Theme.S(8), Theme.S(8));
                using (var b = new SolidBrush(Theme.Good)) e.Graphics.FillEllipse(b, Theme.S(34), Theme.S(8), Theme.S(8), Theme.S(8));
                TextRenderer.DrawText(e.Graphics, title, Theme.Station, new Point(Theme.S(52), Theme.S(5)), Theme.Dim, TextFormatFlags.NoPrefix);
            };
            var clear = new Label { UseMnemonic = false, Text = "clear", Font = Theme.Small, ForeColor = Theme.Dim, AutoSize = true, Cursor = Cursors.Hand, Dock = DockStyle.Right, Padding = new Padding(0, Theme.S(4), Theme.S(8), 0) };
            clear.Click += (s, e) => box.Clear();
            head.Controls.Add(clear);
            box = new RichTextBox
            {
                BackColor = Theme.ConsoleBg, ForeColor = Theme.Phosphor, Font = Theme.Mono, BorderStyle = BorderStyle.None,
                ReadOnly = true, WordWrap = false, DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Both
            };
            Theme.DarkScroll(box);
            var pad = new Panel { BackColor = Theme.ConsoleBg, Padding = new Padding(Theme.S(8), Theme.S(4), 0, 0) };
            box.Dock = DockStyle.Fill;
            pad.Controls.Add(box);
            Theme.Dock(this, pad, head);
            timer = new Timer { Interval = 120 };
            timer.Tick += (s, e) => Flush();
            timer.Start();
        }

        public void Log(string text, LogKind kind) { q.Enqueue(Tuple.Create(text, kind)); }

        void Flush()
        {
            if (q.IsEmpty) return;
            Tuple<string, LogKind> item;
            int n = 0;
            box.SuspendLayout();
            while (n < 400 && q.TryDequeue(out item))
            {
                n++;
                Color c;
                switch (item.Item2)
                {
                    case LogKind.Dim: c = Color.FromArgb(110, 160, 120); break;
                    case LogKind.Info: c = Theme.Info; break;
                    case LogKind.Good: c = Theme.Good; break;
                    case LogKind.Warn: c = Theme.Warn; break;
                    case LogKind.Bad: c = Theme.Bad; break;
                    case LogKind.Head: c = Theme.Accent; break;
                    default: c = Theme.Phosphor; break;
                }
                box.SelectionStart = box.TextLength;
                box.SelectionLength = 0;
                box.SelectionColor = Color.FromArgb(70, 90, 80);
                box.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  ");
                box.SelectionColor = c;
                box.AppendText(item.Item1 + "\n");
            }
            if (box.TextLength > 600000) { box.Select(0, box.TextLength / 2); box.SelectedText = ""; }
            box.SelectionStart = box.TextLength;
            box.ScrollToCaret();
            box.ResumeLayout();
        }

        protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
    }

    internal class DarkList : ListView
    {
        public DarkList()
        {
            View = View.Details; FullRowSelect = true; HideSelection = false; OwnerDraw = true;
            BackColor = Theme.Panel; ForeColor = Theme.Text; BorderStyle = BorderStyle.None; Font = Theme.Body;
            HeaderStyle = ColumnHeaderStyle.Nonclickable;
            DoubleBuffered = true;
            Theme.DarkScroll(this);
        }
        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (var b = new SolidBrush(Theme.Panel2)) e.Graphics.FillRectangle(b, e.Bounds);
            using (var p = new Pen(Theme.Border)) { e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1); e.Graphics.DrawLine(p, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5); }
            var r = e.Bounds; r.X += Theme.S(6);
            TextRenderer.DrawText(e.Graphics, e.Header.Text.ToUpperInvariant(), Theme.SmallBold, r, Theme.Dim, TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
        protected override void OnDrawItem(DrawListViewItemEventArgs e) { }
        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            var g = e.Graphics;
            var it = e.Item;
            bool sel = it.Selected;
            Color bg = sel ? Color.FromArgb(58, 48, 34) : (e.ItemIndex % 2 == 0 ? Theme.Panel : Color.FromArgb(29, 32, 39));
            using (var b = new SolidBrush(bg)) g.FillRectangle(b, e.Bounds);
            var r = e.Bounds;
            if (e.ColumnIndex == 0)
            {
                if (sel) using (var b = new SolidBrush(Theme.Accent)) g.FillRectangle(b, r.X, r.Y, Theme.S(3), r.Height);
                if (CheckBoxes)
                {
                    int s = Math.Min(r.Height - 4, Theme.S(13));
                    var box = new Rectangle(r.X + Theme.S(5), r.Y + (r.Height - s) / 2, s, s);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var b = new SolidBrush(it.Checked ? Theme.Accent : Theme.ConsoleBg)) g.FillRectangle(b, box);
                    using (var p = new Pen(it.Checked ? Theme.AccentDark : Theme.Border)) g.DrawRectangle(p, box);
                    if (it.Checked)
                        using (var p = new Pen(Color.FromArgb(25, 16, 6), Math.Max(1.6f, s / 6f)))
                            g.DrawLines(p, new[] { new PointF(box.X + s * .22f, box.Y + s * .52f), new PointF(box.X + s * .42f, box.Y + s * .72f), new PointF(box.X + s * .78f, box.Y + s * .3f) });
                    r = new Rectangle(r.X + s + Theme.S(10), r.Y, r.Width - s - Theme.S(10), r.Height);
                }
                else r = new Rectangle(r.X + Theme.S(6), r.Y, r.Width - Theme.S(6), r.Height);
            }
            else r = new Rectangle(r.X + Theme.S(6), r.Y, r.Width - Theme.S(6), r.Height);
            Color fc = it.UseItemStyleForSubItems || e.ColumnIndex == 0 ? it.ForeColor : e.SubItem.ForeColor;
            Font f = it.UseItemStyleForSubItems || e.ColumnIndex == 0 ? (it.Font ?? Font) : (e.SubItem.Font ?? Font);
            TextRenderer.DrawText(g, e.SubItem.Text, f, r, fc, TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            FitLast();
        }
        public void FitLast()
        {
            if (Columns.Count == 0) return;
            int used = 0;
            for (int i = 0; i < Columns.Count - 1; i++) used += Columns[i].Width;
            int w = ClientSize.Width - used - 4;
            if (w > Theme.S(80)) Columns[Columns.Count - 1].Width = w;
        }
        public void Cols(params object[] nameWidth)
        {
            for (int i = 0; i < nameWidth.Length; i += 2) Columns.Add((string)nameWidth[i], Theme.S((int)nameWidth[i + 1]));
        }
    }

    internal class Notes : RichTextBox
    {
        public Notes()
        {
            BackColor = Theme.Panel; ForeColor = Theme.Text; BorderStyle = BorderStyle.None; ReadOnly = true; Font = Theme.Body;
            DetectUrls = false; ScrollBars = RichTextBoxScrollBars.Vertical; Cursor = Cursors.Arrow;
            Theme.DarkScroll(this);
        }
        public Notes Add(string s, Font f, Color c)
        {
            SelectionStart = TextLength; SelectionLength = 0;
            SelectionFont = f; SelectionColor = c;
            AppendText(s);
            return this;
        }
        public Notes Section(string title, string body)
        {
            Add("\n" + title.ToUpperInvariant() + "\n", Theme.SmallBold, Theme.Accent);
            Add(body + "\n", Theme.Body, Theme.Text);
            return this;
        }
        public void ScrollTop() { SelectionStart = 0; ScrollToCaret(); }
    }

    internal class SectorMapView : Control
    {
        public SurfaceState State;
        bool blink;
        readonly Timer t;
        public static readonly Color[] Palette =
        {
            Color.FromArgb(40, 45, 53), Color.FromArgb(39, 174, 96), Color.FromArgb(26, 188, 156), Color.FromArgb(241, 196, 15),
            Color.FromArgb(243, 120, 30), Color.FromArgb(72, 166, 232), Color.FromArgb(162, 105, 230), Color.FromArgb(235, 60, 50)
        };
        public static readonly string[] Names = { "Untested", "Good", "Refreshed", "Slow", "Very slow", "Recovered", "Remapped", "Unreadable" };
        public SectorMapView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.ConsoleBg;
            t = new Timer { Interval = 250 };
            t.Tick += (s, e) => { blink = !blink; Invalidate(); };
            t.Start();
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.ConsoleBg);
            int n = SurfaceState.Cells;
            int pad = Theme.S(8);
            int W = Width - pad * 2, H = Height - pad * 2;
            if (W < 10 || H < 10) return;
            int cell = 3;
            for (int s = 16; s >= 3; s--)
            {
                int cols = W / s;
                if (cols <= 0) continue;
                int rows = (n + cols - 1) / cols;
                if (rows * s <= H) { cell = s; break; }
            }
            int c2 = W / cell;
            var map = State != null ? State.Map : null;
            int cur = -1;
            if (State != null && State.End > State.Start && State.Pos > State.Start && State.Pos < State.End)
                cur = (int)((State.Pos - State.Start) * n / (State.End - State.Start));
            var brushes = Palette.Select(c => new SolidBrush(c)).ToArray();
            try
            {
                for (int i = 0; i < n; i++)
                {
                    int x = pad + (i % c2) * cell, y = pad + (i / c2) * cell;
                    byte st = map == null ? (byte)0 : map[i];
                    g.FillRectangle(brushes[Math.Min(7, (int)st)], x, y, cell - 1, cell - 1);
                }
                if (cur >= 0 && cur < n)
                {
                    int x = pad + (cur % c2) * cell, y = pad + (cur / c2) * cell;
                    using (var b = new SolidBrush(blink ? Color.White : Theme.Accent)) g.FillRectangle(b, x, y, cell - 1, cell - 1);
                }
            }
            finally { foreach (var b in brushes) b.Dispose(); }
        }
        protected override void Dispose(bool disposing) { if (disposing) t.Dispose(); base.Dispose(disposing); }
    }

    internal class LogoView : Control
    {
        public LogoView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Width = Theme.S(440);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Panel);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            int s = Height - Theme.S(18);
            Icons.Nut(g, new RectangleF(Theme.S(16), (Height - s) / 2f, s, s));
            float x = Theme.S(22) + s;
            using (var wb = new SolidBrush(Theme.Text)) using (var ob = new SolidBrush(Theme.Accent))
            {
                var f = Theme.Huge;
                float ty = Theme.S(6);
                g.DrawString("NUTS", f, wb, x, ty);
                float w1 = g.MeasureString("NUTS", f).Width - Theme.S(6);
                g.DrawString("&", f, ob, x + w1, ty);
                float w2 = g.MeasureString("&", f).Width - Theme.S(6);
                g.DrawString("BOLTS", f, wb, x + w1 + w2, ty);
            }
            TextRenderer.DrawText(g, "PC HARDWARE DIAGNOSTIC  //  REPAIR BENCH", Theme.Station, new Point((int)x + Theme.S(3), Height - Theme.S(22)), Theme.Dim, TextFormatFlags.NoPrefix);
        }
    }

    internal class Led : Control
    {
        public Color On = Theme.Good;
        public Led()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent; Size = new Size(Theme.S(14), Theme.S(14));
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Color.FromArgb(60, On))) g.FillEllipse(b, 0, 0, Width - 1, Height - 1);
            using (var b = new SolidBrush(On)) g.FillEllipse(b, Width * .22f, Height * .22f, Width * .56f, Height * .56f);
            using (var b = new SolidBrush(Color.FromArgb(160, Color.White))) g.FillEllipse(b, Width * .32f, Height * .3f, Width * .18f, Height * .16f);
        }
    }
}
