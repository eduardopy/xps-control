using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace XpsControl
{
    class Theme
    {
        public Color Back, Button, Text, Muted, Accent, OnAccent, Error;
        public static readonly Theme Dark = new Theme { Back = C(0x1C1C1E), Button = C(0x2E2E32), Text = C(0xF2F2F2), Muted = C(0xA8A8AE), Accent = C(0x4C9FFF), OnAccent = C(0x071A30), Error = C(0xFF8A80) };
        public static readonly Theme Light = new Theme { Back = C(0xF5F5F7), Button = C(0xE2E2E7), Text = C(0x1B1B1D), Muted = C(0x5C5C63), Accent = C(0x0A5FC4), OnAccent = Color.White, Error = C(0xB3261E) };
        static Color C(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }
        public static Theme FromWindows()
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0);
            return v is int && (int)v == 1 ? Light : Dark;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = radius * 2;
            var p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>A flat button with rounded corners. To the keyboard and to screen readers it is still a normal button.</summary>
    class RoundButton : Button
    {
        readonly Theme theme; readonly float radius;
        bool over, down, lit;
        public RoundButton(Theme theme, float radius)
        {
            this.theme = theme; this.radius = radius;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        /// <summary>Whether this is the current setting.</summary>
        public bool Lit { get { return lit; } set { lit = value; AccessibleDescription = value ? "Current setting" : ""; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill = lit ? theme.Accent : theme.Button;
            if (down) fill = ControlPaint.Dark(fill, 0.02f); else if (over) fill = ControlPaint.Light(fill, 0.15f);
            using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), radius))
            {
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                if (Focused && ShowFocusCues) using (var pen = new Pen(theme.Text, Math.Max(1, radius / 4))) g.DrawPath(pen, path);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, lit ? theme.OnAccent : theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>A row of buttons of which one is the current setting.</summary>
    class ChoiceRow<T>
    {
        public readonly TableLayoutPanel Panel;
        readonly Dictionary<T, RoundButton> buttons = new Dictionary<T, RoundButton>();

        public ChoiceRow(Theme theme, int height, int gap, IEnumerable<KeyValuePair<T, string>> choices, Action<T> pick, int lines = 1)
        {
            var list = choices.ToList();
            int across = (list.Count + lines - 1) / lines;
            Panel = new TableLayoutPanel { Height = height * lines + gap * (lines - 1), ColumnCount = across, RowCount = lines, Margin = Padding.Empty };
            for (int i = 0; i < across; i++) Panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / across));
            for (int i = 0; lines > 1 && i < lines; i++) Panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height + (i < lines - 1 ? gap : 0)));
            foreach (var c in list)
            {
                bool last = Panel.Controls.Count >= across * (lines - 1);
                var b = new RoundButton(theme, height / 6f) { Text = c.Value, Dock = DockStyle.Fill, Margin = new Padding(0, 0, gap, last ? 0 : gap) };
                b.Click += (s, e) => pick(c.Key);
                buttons[c.Key] = b;
                Panel.Controls.Add(b);
            }
        }

        public void Select(T value, bool known = true)
        {
            foreach (var b in buttons) b.Value.Lit = known && EqualityComparer<T>.Default.Equals(b.Key, value);
        }
    }

    /// <summary>One live figure with a graph of the last two minutes. The readings are kept in memory only.</summary>
    class Tile : Control
    {
        const int Keep = 60;
        readonly Theme theme; readonly Font small, large; readonly float scale;
        readonly List<double> points = new List<double>();
        string value = "–"; double top;

        /// <summary>Top is the reading that fills the graph; 0 fits it to the highest one shown.</summary>
        public Tile(Theme theme, Font font, float scale, string title, double top)
        {
            this.theme = theme; this.scale = scale; this.top = top; Text = title; TabStop = false;
            small = new Font(font.FontFamily, 11 * scale, GraphicsUnit.Pixel);
            large = new Font(font.FontFamily, 14 * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
        }

        public void Add(double? reading, string text, double? newTop = null)
        {
            if (newTop != null) top = newTop.Value;
            if (reading != null) { points.Add(reading.Value); if (points.Count > Keep) points.RemoveAt(0); }
            value = reading == null ? "–" : text;
            AccessibleName = Text + " " + (reading == null ? "not available" : text);
            Invalidate();
        }

        public void Restart() { points.Clear(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            using (var path = Theme.Round(box, 6 * scale))
            {
                using (var brush = new SolidBrush(theme.Button)) g.FillPath(brush, path);
                if (points.Count > 1)
                {
                    double high = top > 0 ? top : Math.Max(1, points.Max() * 1.2);
                    float graph = Height * 0.42f, stepX = box.Width / (Keep - 1), x0 = box.Right - stepX * (points.Count - 1);
                    var line = points.Select((p, i) => new PointF(x0 + stepX * i, box.Bottom - 1 - (float)(Math.Max(0, Math.Min(1, p / high)) * graph))).ToList();
                    var area = line.Concat(new[] { new PointF(box.Right, box.Bottom), new PointF(x0, box.Bottom) }).ToArray();
                    g.SetClip(path);
                    using (var brush = new SolidBrush(Color.FromArgb(50, theme.Accent))) g.FillPolygon(brush, area);
                    using (var pen = new Pen(theme.Accent, 1.5f * scale)) g.DrawLines(pen, line.ToArray());
                    g.ResetClip();
                }
            }
            int pad = (int)(8 * scale);
            const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, Text, small, new Rectangle(pad, (int)(5 * scale), Width - 2 * pad, (int)(16 * scale)), theme.Muted, Flags);
            TextRenderer.DrawText(g, value, large, new Rectangle(pad, (int)(20 * scale), Width - 2 * pad, (int)(20 * scale)), theme.Text, Flags);
        }
    }

    /// <summary>One line of a list with bars. Second follows First in a quieter color.</summary>
    class BarLine { public string Label, Text; public double First, Second; }

    /// <summary>A label, a thin bar and the figure itself on each line, all to the same scale.</summary>
    class Bars : Control
    {
        readonly Theme theme; readonly float scale, labels, figures;
        List<BarLine> lines = new List<BarLine>();

        /// <summary>Labels and figures are the parts of the width that the two columns of text take.</summary>
        public Bars(Theme theme, float scale, float labels, float figures)
        {
            this.theme = theme; this.scale = scale; this.labels = labels; this.figures = figures; TabStop = false; Margin = Padding.Empty; Height = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
        }

        int Line { get { return (int)(22 * scale); } }

        public void Show(IEnumerable<BarLine> now)
        {
            lines = now.ToList();
            Height = Line * lines.Count;
            AccessibleName = string.Join("; ", lines.Select(l => l.Label + ": " + l.Text));
            Invalidate();
        }

        /// <summary>Square where the bar starts, rounded where it ends.</summary>
        void Bar(Graphics g, Color color, float x, float y, float width, float height, bool end)
        {
            if (width <= 0) return;
            using (var brush = new SolidBrush(color))
            {
                float r = Math.Min(height / 2, width / 2);
                if (!end || width < 3 * scale) { g.FillRectangle(brush, x, y, Math.Max(width, scale), height); return; }
                using (var p = new GraphicsPath())
                {
                    p.AddLine(x, y, x + width - r, y);
                    p.AddArc(x + width - 2 * r, y, 2 * r, 2 * r, 270, 90); p.AddArc(x + width - 2 * r, y + height - 2 * r, 2 * r, 2 * r, 0, 90);
                    p.AddLine(x + width - r, y + height, x, y + height);
                    p.CloseFigure();
                    g.FillPath(brush, p);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(theme.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            int left = (int)(Width * labels), right = (int)(Width * figures), gap = (int)(8 * scale);
            float room = Width - left - right - gap, high = 8 * scale, space = 2 * scale;
            double most = lines.Count == 0 ? 0 : lines.Max(l => l.First + l.Second);
            for (int i = 0; i < lines.Count; i++)
            {
                var l = lines[i]; int y = i * Line;
                TextRenderer.DrawText(g, l.Label, Font, new Rectangle((int)(3 * scale), y, left - gap, Line), theme.Text, Flags); // in line with the other labels
                TextRenderer.DrawText(g, l.Text, Font, new Rectangle(Width - right, y, right, Line), theme.Muted, Flags | TextFormatFlags.Right);
                if (most <= 0) continue;
                float first = (float)(l.First / most * (room - space)), second = (float)(l.Second / most * (room - space)), top = y + (Line - high) / 2;
                Bar(g, theme.Accent, left, top, first, high, second <= 0);
                Bar(g, theme.Muted, left + (first > 0 ? first + space : 0), top, second, high, true);
            }
        }
    }

    /// <summary>The short message near the bottom of the screen when a mode changes. It never takes the keyboard or a click.</summary>
    class Popup : Form
    {
        readonly Theme theme; readonly float scale; readonly Font small, large;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1800 };
        string title = "", note = "";

        public Popup(Theme theme, Font font, float scale)
        {
            this.theme = theme; this.scale = scale;
            small = new Font(font.FontFamily, 13 * scale, GraphicsUnit.Pixel);
            large = new Font(font.FontFamily, 20 * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = theme.Button; Opacity = 0.96; Text = "XPS Control message";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            timer.Tick += (s, e) => { timer.Stop(); Hide(); };
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                const int TopMost = 0x8, ClickThrough = 0x20, ToolWindow = 0x80, NoActivate = 0x8000000;
                var p = base.CreateParams;
                p.ExStyle |= TopMost | ClickThrough | ToolWindow | NoActivate;
                return p;
            }
        }

        /// <summary>Does without the message when Windows will not let it draw, such as behind the lock screen or an admin prompt.</summary>
        public void Say(string newTitle, string newNote)
        {
            try { Draw(newTitle, newNote); }
            catch (OutOfMemoryException) { Hide(); } // what .NET calls any refusal to draw
            catch (ExternalException) { Hide(); }
        }

        void Draw(string newTitle, string newNote)
        {
            title = newTitle; note = newNote;
            int width = Math.Max(TextRenderer.MeasureText(title, large).Width, TextRenderer.MeasureText(note, small).Width) + (int)(48 * scale);
            var a = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(width, a.Width - 40), (int)(76 * scale));
            Location = new Point(a.Left + (a.Width - Width) / 2, a.Bottom - Height - (int)(60 * scale));
            using (var path = Theme.Round(new RectangleF(0, 0, Width, Height), 12 * scale)) Region = new Region(path);
            timer.Stop(); timer.Start();
            if (!Visible) Show();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            const TextFormatFlags Flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            e.Graphics.Clear(theme.Button);
            TextRenderer.DrawText(e.Graphics, title, large, new Rectangle(0, (int)(12 * scale), Width, (int)(30 * scale)), theme.Text, Flags);
            TextRenderer.DrawText(e.Graphics, note, small, new Rectangle(0, (int)(44 * scale), Width, (int)(22 * scale)), theme.Muted, Flags);
        }
    }

    enum Page { Home, Modes, Display, Power, Battery, Sound, Laptop, System }

    /// <summary>Everything the Display page shows, read together because one change can move several of them.</summary>
    class DisplayState
    {
        public ColorState Color; public ScreenSaving Saving; public RefreshState Screen; public int? Brightness; public bool? Auto, Contrast; public GameState Games; public ColorTuning Tuning;
        public readonly List<string> Problems = new List<string>();

        public static DisplayState Read(IHardware hw)
        {
            var d = new DisplayState();
            Action<string, Action> Try = (what, read) => { try { read(); } catch (Exception e) { d.Problems.Add(what + ": " + e.Message); } };
            Try("Color", () => d.Color = hw.ReadColor());
            Try("Screen power saving", () => d.Saving = hw.ReadScreenSaving());
            Try("Refresh rate", () => d.Screen = hw.ReadRefresh());
            Try("Brightness", () => d.Brightness = hw.ReadBrightness());
            Try("Automatic brightness", () => d.Auto = hw.ReadAutoBrightness());
            Try("Contrast", () => d.Contrast = hw.ReadContrast());
            Try("Picture", () => d.Tuning = hw.ReadTuning());
            Try("Games", () => d.Games = hw.ReadGames());
            return d;
        }
    }

    class MainForm : Form
    {
        readonly IHardware hw;
        readonly Theme theme = Theme.FromWindows();
        readonly float scale;
        readonly FlowLayoutPanel body, column;
        readonly Panel view; // the part that scrolls when a page is taller than the screen; the page buttons stay put
        readonly Dictionary<Page, FlowLayoutPanel> pages = new Dictionary<Page, FlowLayoutPanel>();
        readonly ChoiceRow<Page> tabs;
        readonly Label status, header;
        readonly Popup popup;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2000 };
        readonly System.Windows.Forms.Timer alertTimer = new System.Windows.Forms.Timer { Interval = 60000 }; // runs only if the owner turned on the alert, Quiet at low battery or the comparison of modes
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1); // one hardware call at a time
        readonly ChargeAlert alert = new ChargeAlert();
        FlowLayoutPanel into; // where the next label or row goes
        Page page = Page.Home;
        bool exiting, started, startHidden, polling;

        int S(int px) { return (int)Math.Round(px * scale); }

        public MainForm(IHardware hw, float? forcedScale, bool startHidden)
        {
            this.hw = hw; this.startHidden = startHidden;
            using (var g = CreateGraphics()) scale = forcedScale ?? g.DpiX / 96f;
            Font = new Font("Segoe UI", S(13), FontStyle.Regular, GraphicsUnit.Pixel);
            Text = "XPS Control"; BackColor = theme.Back; ForeColor = theme.Text;
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = false;
            ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            Icon = MakeIcon();
            popup = new Popup(theme, Font, scale);

            body = Column(new Padding(S(16), S(10), S(12), S(12)));
            Controls.Add(body);
            into = body;
            header = AddLabel(hw.Model, theme.Muted);
            view = new Panel { AutoScroll = true, Margin = Padding.Empty };
            view.HandleCreated += (s, e) => { if (theme == Theme.Dark) SetWindowTheme(view.Handle, "DarkMode_Explorer", null); }; // a dark scroll bar
            column = Column(Padding.Empty);
            view.Controls.Add(column);
            body.Controls.Add(view);
            foreach (Page p in Enum.GetValues(typeof(Page)))
            {
                pages[p] = Column(Padding.Empty);
                pages[p].Visible = p == Page.Home;
                column.Controls.Add(pages[p]);
            }
            status = AddLabel("Reading the laptop…", theme.Muted, 10);
            // At the bottom, so that they stay put: the window grows upwards from the taskbar.
            tabs = AddRow(new[] { Choice(Page.Home, "Home"), Choice(Page.Modes, "Modes"), Choice(Page.Display, "Display"), Choice(Page.Power, "Power"), Choice(Page.Battery, "Battery"), Choice(Page.Sound, "Sound"), Choice(Page.Laptop, "Laptop"), Choice(Page.System, "System") }, ShowPage, 2);
            tabs.Panel.Margin = new Padding(0, S(6), 0, 0);
            tabs.Select(Page.Home);

            tray = new NotifyIcon { Icon = Icon, Text = "XPS Control", Visible = true, ContextMenuStrip = new ContextMenuStrip() };
            tray.ContextMenuStrip.Items.Add("Open", null, (s, e) => Open());
            tray.ContextMenuStrip.Items.Add("Exit", null, (s, e) => { exiting = true; Close(); });
            tray.ContextMenuStrip.Opening += (s, e) => { menuTimer.Start(); RefreshMenu(); };
            tray.ContextMenuStrip.Closed += (s, e) => menuTimer.Stop(); // nothing is read once it is closed
            menuTimer.Tick += (s, e) => RefreshMenu();
            tray.MouseClick += (s, e) => { if (e.Button != MouseButtons.Left) return; if (Visible) Hide(); else if (sinceLeft == null || sinceLeft.ElapsedMilliseconds > 600) Open(); }; // the click on the icon may be what closed it
            leaving.Tick += (s, e) => { leaving.Stop(); if (Visible && !stayOpen && LeftForAnother()) { Hide(); sinceLeft = System.Diagnostics.Stopwatch.StartNew(); } };
            Deactivate += (s, e) => leaving.Start();
            Activated += (s, e) => leaving.Stop();
            timer.Tick += async (s, e) => await Poll();
            VisibleChanged += (s, e) => { timer.Enabled = Visible; foreach (var t in tiles) t.Restart(); }; // nothing is read while the window is hidden
            alertTimer.Tick += (s, e) => { CheckBattery(); Measure(); };
            Load += (s, e) => Start();
        }

        readonly System.Windows.Forms.Timer leaving = new System.Windows.Forms.Timer { Interval = 150 }; // Windows needs a moment to settle on the next window
        System.Diagnostics.Stopwatch sinceLeft;
        bool stayOpen = true; // until the choice has been read
        public bool KeepOpen; // for tests that click from outside

        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);

        /// <summary>False for this app's own dialogs, and while an admin prompt covers everything.</summary>
        static bool LeftForAnother()
        {
            int id; IntPtr now = GetForegroundWindow();
            if (now == IntPtr.Zero || GetWindowThreadProcessId(now, out id) == 0) return false;
            return id != System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        static FlowLayoutPanel Column(Padding padding) { return new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty, Padding = padding }; }

        async void Start()
        {
            if (started) return;
            started = true;
            Fit();
            await Build();
        }

        /// <summary>Started by Windows at sign-in, the app begins in the tray: same work, no window.</summary>
        protected override void SetVisibleCore(bool value)
        {
            if (startHidden)
            {
                startHidden = false;
                if (!IsHandleCreated) CreateHandle();
                BeginInvoke((Action)Start);
                value = false;
            }
            base.SetVisibleCore(value);
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr window, string name, string parts);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = theme == Theme.Dark ? 1 : 0;
            DwmSetWindowAttribute(Handle, 20, ref dark, 4); // a title bar to match; older Windows versions just refuse
        }

        async void ShowPage(Page next)
        {
            page = next;
            body.SuspendLayout();
            foreach (var p in pages) p.Value.Visible = p.Key == next;
            body.ResumeLayout();
            view.AutoScrollPosition = Point.Empty;
            tabs.Select(next);
            Fit();
            if (!started) return;
            try
            {
                if (next == Page.Home) await Poll();
                if (next == Page.Display) await RefreshDisplay(); // the brightness keys may have been used
                if (next == Page.Power) await RefreshPower();
                if (next == Page.Battery) await RefreshBattery();
                if (next == Page.Sound) await RefreshSound(); // the volume keys may have been used
                if (next == Page.System) { await RefreshSoftware(); await RefreshStartup(); }
                if (next == Page.Laptop) { await RefreshLaptop(); await UpdateWifi(); }
            }
            catch (Exception e) { Say(e.Message, true); }
        }

        int RowWidth { get { return S(400); } }

        Label AddLabel(string text, Color color, int top = 0, bool bold = false)
        {
            var l = new Label { Text = text, ForeColor = color, AutoSize = true, MaximumSize = new Size(RowWidth, 0), Margin = new Padding(0, S(top), 0, S(4)), UseMnemonic = false };
            if (bold) l.Font = new Font(Font, FontStyle.Bold);
            into.Controls.Add(l);
            return l;
        }

        void Heading(string text) { AddLabel(text, theme.Text, 10, true); }
        Label Note(string text) { return AddLabel(text, theme.Muted, 4); }

        ChoiceRow<T> AddRow<T>(IEnumerable<KeyValuePair<T, string>> choices, Action<T> pick, int lines = 1)
        {
            var row = new ChoiceRow<T>(theme, S(34), S(4), choices, pick, lines);
            row.Panel.Width = RowWidth + S(4); // the last button's own gap
            into.Controls.Add(row.Panel);
            return row;
        }

        static KeyValuePair<T, string> Choice<T>(T k, string v) { return new KeyValuePair<T, string>(k, v); }

        /// <summary>An Off and On row for a setting that is simply on or off.</summary>
        void AddSwitch(string what, bool now, Func<bool> read, Action<bool> set, string off = "Off", string on = "On")
        {
            ChoiceRow<bool> row = null;
            row = AddRow(new[] { Choice(false, off), Choice(true, on) }, v => Apply("Changing " + what, () => set(v), async () => row.Select(await Run(read)),
                char.ToUpper(what[0]) + what.Substring(1) + (v ? " is on." : " is off.")));
            row.Select(now);
        }

        /// <summary>One line: what it is on the left, Off and On on the right.</summary>
        ChoiceRow<bool> AddToggle(string label, Action<bool> set, Func<Task> refresh)
        {
            var row = new ChoiceRow<bool>(theme, S(28), S(4), new[] { Choice(false, "Off"), Choice(true, "On") }, on => Apply("Changing it", () => set(on), refresh, label + (on ? ": on." : ": off.")));
            foreach (Control b in row.Panel.Controls) b.AccessibleName = label + ", " + b.Text;
            row.Panel.Dock = DockStyle.Fill;
            var line = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Width = RowWidth + S(4), Height = S(28), Margin = new Padding(0, S(2), 0, S(2)) };
            line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 70)); line.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
            line.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            line.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty, AutoEllipsis = true, UseMnemonic = false });
            line.Controls.Add(row.Panel);
            into.Controls.Add(line);
            return row;
        }

        async Task<T> Run<T>(Func<T> work)
        {
            await gate.WaitAsync();
            try { return await Task.Run(work); } finally { gate.Release(); }
        }

        /// <summary>Applies a change, then shows what the laptop now reports, whether or not the change worked.</summary>
        async void Apply(string what, Action change, Func<Task> refresh, string done = null)
        {
            Say(done == null ? "Applying " + what + "…" : what + "…", false);
            string error = null;
            try { await Run(() => { change(); return 0; }); }
            catch (Exception e) { error = e.Message; }
            try { await refresh(); } catch (Exception e) { error = error ?? e.Message; }
            Say(error ?? done ?? what + " is set.", error != null);
        }

        void Say(string text, bool error) { status.Text = text; status.ForeColor = error ? theme.Error : theme.Muted; Fit(); }

        async Task Build()
        {
            var problems = new List<string>();
            Func<string, Page, Func<Task>, Task> Section = async (name, where, add) =>
            {
                into = pages[where];
                try { await add(); } catch (Exception e) { problems.Add(name + ": " + e.Message); }
                Fit();
            };
            into = pages[Page.Home];
            BuildTiles();
            await Section("Modes", Page.Home, BuildModes);
            await Section("Battery", Page.Home, BuildCharge);
            await Section("Mode editor", Page.Modes, BuildEditor);
            await Section("Automatic modes", Page.Modes, BuildAutomatic);
            await Section("Thermal mode", Page.Modes, BuildThermal);
            await Section("Display", Page.Display, async () => problems.AddRange(await BuildDisplay()));
            await Section("Power", Page.Power, BuildPower);
            await Section("Battery records", Page.Battery, BuildBattery);
            await Section("Sound", Page.Sound, BuildSound);
            await Section("Presence", Page.Laptop, BuildPresence);
            await Section("Touchpad", Page.Laptop, BuildTouchpad);
            await Section("Wi-Fi", Page.Laptop, BuildWifi);
            await Section("Updates", Page.System, BuildUpdates);
            await Section("Background software", Page.System, BuildSoftware);
            await Section("Startup apps", Page.System, BuildStartup);
            await Section("Windows suggestions", Page.System, BuildSuggestions);
            await Section("This app", Page.System, BuildApp);
            into = pages[Page.System];
            BuildShortcuts();
            Say(problems.Count == 0 ? "Ready." : string.Join("\n", problems), problems.Count > 0);
            SystemEvents.PowerModeChanged += PowerChanged;
            FollowCharger();
            await Poll();
        }

        // ---- Home: live figures ----

        readonly List<Tile> tiles = new List<Tile>();
        bool hasFan;

        void BuildTiles()
        {
            var grid = new TableLayoutPanel { ColumnCount = 3, RowCount = 2, Width = RowWidth + S(4), Height = 2 * S(64), Margin = new Padding(0, S(4), 0, 0) };
            for (int i = 0; i < 3; i++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            for (int i = 0; i < 2; i++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            foreach (var t in new[] { Choice("CPU", 100), Choice("Warmest sensor", 100), Choice("Battery", 0), Choice("Graphics", 100), Choice("Memory", 0), Choice("Download", 0) })
            {
                var tile = new Tile(theme, Font, scale, t.Key, t.Value) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(4), S(4)) };
                tiles.Add(tile);
                grid.Controls.Add(tile);
            }
            into.Controls.Add(grid);
        }

        static KeyValuePair<string, double> Choice(string title, int top) { return new KeyValuePair<string, double>(title, top); }

        static string Number(double? v, string format = "0") { return v == null ? "" : v.Value.ToString(format, CultureInfo.CurrentCulture); }

        void ShowLive(LiveState s)
        {
            tiles[0].Add(s.Cpu, Number(s.Cpu) + "%" + (s.Ghz == null ? "" : "  " + Number(s.Ghz, "0.0") + " GHz"));
            tiles[1].Add(s.Temperature, Number(s.Temperature) + " °C");
            tiles[2].Add(s.Watts == null ? null : (double?)Math.Abs(s.Watts.Value), Number(s.Watts == null ? null : (double?)Math.Abs(s.Watts.Value), "0.0") + " W " + (s.Watts > 0 ? "in" : s.Watts < 0 ? "out" : ""));
            tiles[3].Add(s.Gpu, Number(s.Gpu) + "%");
            tiles[4].Add(s.Memory, Number(s.Memory, "0.0") + " of " + Number(s.MemoryTotal) + " GB", s.MemoryTotal);
            hasFan |= s.Fan != null; // a fan is worth more than the download speed, and there is room for one of them
            tiles[5].Text = hasFan ? "Fan" : "Download";
            if (hasFan) tiles[5].Add(s.Fan, s.Fan > 0 ? Number(s.Fan) + " rpm" : "Off");
            else tiles[5].Add(s.Mbps, Number(s.Mbps, s.Mbps < 10 ? "0.0" : "0") + " Mbps");
        }

        async Task Poll()
        {
            ShowHeader();
            if (polling || !Visible || page != Page.Home || tiles.Count == 0) return;
            polling = true;
            try { ShowLive(await Run((Func<LiveState>)ReadLive)); }
            catch (Exception) { ShowLive(new LiveState()); } // every tile then shows a dash
            finally { polling = false; }
        }

        System.Diagnostics.Stopwatch lastLive;

        /// <summary>After a pause, the first reading would be an average over the whole pause, so it is dropped.</summary>
        LiveState ReadLive()
        {
            if (lastLive == null || lastLive.ElapsedMilliseconds > 6000) { hw.ReadLive(); Thread.Sleep(300); }
            lastLive = System.Diagnostics.Stopwatch.StartNew();
            return hw.ReadLive();
        }

        const string Dot = "  \u00B7  ";

        /// <summary>Charge, power source and time left; null without a battery.</summary>
        static string BatteryLine(string watts = null)
        {
            var p = SystemInformation.PowerStatus;
            if (p.BatteryLifePercent < 0 || p.BatteryLifePercent > 1) return null;
            bool pluggedIn = p.PowerLineStatus == PowerLineStatus.Online;
            int minutes = pluggedIn || p.BatteryLifeRemaining <= 0 ? 0 : p.BatteryLifeRemaining / 60;
            return Math.Round(p.BatteryLifePercent * 100) + "% " + (pluggedIn ? "plugged in" : "on battery") + (watts == null ? "" : Dot + watts) +
                (minutes > 0 ? Dot + (minutes >= 60 ? minutes / 60 + " h " : "") + minutes % 60 + " min left" : "");
        }

        void ShowHeader() { string battery = BatteryLine(); if (battery != null) header.Text = hw.Model + Dot + battery; }

        // ---- The menu of the tray icon ----

        readonly System.Windows.Forms.Timer menuTimer = new System.Windows.Forms.Timer { Interval = 2000 }; // runs only while the menu is open
        ToolStripMenuItem liveItem, batteryItem, boostItem, rateItem, microphoneItem;
        bool readingMenu;

        /// <summary>What the menu says about the CPU, heat and fan. Leaves out what the laptop does not tell.</summary>
        public static string LiveLine(LiveState s)
        {
            var parts = new List<string>();
            if (s.Cpu != null) parts.Add("CPU " + Number(s.Cpu) + "%" + (s.Ghz == null ? "" : " at " + Number(s.Ghz, "0.0") + " GHz"));
            if (s.Temperature != null) parts.Add(Number(s.Temperature) + " \u00B0C");
            if (s.Fan != null) parts.Add(s.Fan > 0 ? "fan " + Number(s.Fan) + " rpm" : "fan off");
            return parts.Count == 0 ? "No live readings" : string.Join(Dot, parts);
        }

        void BuildMenu(ModeState now)
        {
            var menu = tray.ContextMenuStrip.Items;
            var items = new List<ToolStripItem>();
            liveItem = new ToolStripMenuItem("Reading\u2026", null, (s, e) => Open());
            batteryItem = new ToolStripMenuItem("", null, (s, e) => Open());
            items.Add(liveItem); items.Add(batteryItem); items.Add(new ToolStripSeparator());
            foreach (var p in Profile.All)
            {
                string name = p.Name;
                var item = new ToolStripMenuItem(name + " mode", null, (s, e) => ApplyMode(name)) { Tag = name };
                modeItems.Add(item); items.Add(item);
            }
            items.Add(new ToolStripSeparator());
            if (now.Boost != null) items.Add(boostItem = new ToolStripMenuItem("CPU boost", null, (s, e) => SwitchBoost()));
            if (now.Screen != null)
            {
                items.Add(rateItem = new ToolStripMenuItem("Refresh rate"));
                var rates = new List<int> { 0 };
                if (now.Screen.CanBeDynamic) rates.Add(RefreshState.Dynamically);
                foreach (int each in rates.Concat(RefreshRules.Choices(now.Screen)))
                {
                    int hz = each; string name = RateName(hz);
                    rateItem.DropDownItems.Add(new ToolStripMenuItem(name, null, (s, e) => FromKeyboard(() => { hw.SetRefresh(hz); return Choice(name, "Screen refresh rate"); }, RefreshModes)) { Tag = hz });
                }
            }
            items.Add(microphoneItem = new ToolStripMenuItem("Mute microphone", null, (s, e) => SwitchMicrophone()));
            items.Add(new ToolStripSeparator());
            for (int i = 0; i < items.Count; i++) menu.Insert(i, items[i]); // before Open and Exit
        }

        static string RateName(int hz) { return hz == 0 ? "Auto" : hz == RefreshState.Dynamically ? "Dynamic" : hz + " Hz"; }

        void SwitchBoost()
        {
            FromKeyboard(() =>
            {
                bool on = hw.ReadBoost() != true;
                hw.SetBoost(on);
                return Choice(on ? "CPU boost on" : "CPU boost off", on ? "Full speed when needed" : "Cooler and quieter, but much slower");
            }, RefreshModes);
        }

        /// <summary>Fills in the open menu. The battery shows at once, the rest a moment later.</summary>
        async void RefreshMenu()
        {
            if (liveItem == null || readingMenu) return; // still being built, or slow to answer
            readingMenu = true;
            try
            {
                string battery = BatteryLine();
                batteryItem.Visible = battery != null;
                if (batteryItem.Text == "") batteryItem.Text = battery ?? "";
                var live = await Run((Func<LiveState>)ReadLive);
                liveItem.Text = LiveLine(live);
                if (battery != null) batteryItem.Text = BatteryLine(live.Watts == null || live.Watts == 0 ? null : Number(Math.Abs(live.Watts.Value), "0.0") + (live.Watts > 0 ? " W in" : " W out"));
                var sound = await Run(hw.ReadSound);
                microphoneItem.Visible = sound != null && sound.Microphone != null;
                microphoneItem.Checked = sound != null && sound.MicrophoneMuted;
                await RefreshModes(); // they may have been changed in Windows
            }
            catch (Exception e) { liveItem.Text = e.Message; }
            finally { readingMenu = false; }
        }

        // ---- Home: modes and refresh rate ----

        ChoiceRow<string> modeRow;
        ChoiceRow<int> rateRow;
        ChoiceRow<bool> homeBoost;
        Label boostNote;
        Label modeNote;
        readonly List<ToolStripMenuItem> modeItems = new List<ToolStripMenuItem>();

        async Task BuildModes()
        {
            var now = await Run(() => { Profile.Load(hw); return Profile.Read(hw); });
            Heading("Mode");
            modeRow = AddRow(Profile.All.Select(p => Choice(p.Name, p.Name)), ApplyMode);
            modeNote = Note("");
            if (now.Boost != null)
            {
                Heading("CPU boost");
                homeBoost = AddRow(new[] { Choice(false, "Off"), Choice(true, "On") }, on => Apply("CPU boost", () => hw.SetBoost(on), RefreshModes, "CPU boost is " + (on ? "on" : "off") + (hw.PluggedIn ? " while plugged in." : " on battery.")));
                boostNote = Note("");
            }
            if (now.Screen != null)
            {
                Heading("Screen refresh rate");
                var rates = RefreshRules.Choices(now.Screen).Select(r => Choice(r, r + " Hz"));
                var first = new List<KeyValuePair<int, string>> { Choice(0, "Auto") };
                if (now.Screen.CanBeDynamic) first.Add(Choice(RefreshState.Dynamically, "Dynamic"));
                rateRow = AddRow(first.Concat(rates), hz => Apply(hz == 0 ? "Auto refresh rate" : hz < 0 ? "Dynamic refresh rate" : hz + " Hz", () => hw.SetRefresh(hz), RefreshModes));
                Note("Auto: " + now.Screen.Rates.Max() + " Hz plugged in, " + RefreshRules.Everyday(now.Screen.Rates) + " Hz on battery." +
                    (now.Screen.CanBeDynamic ? " Dynamic: " + RefreshRules.Everyday(now.Screen.Rates) + " Hz, faster while you scroll or draw." : ""));
            }
            BuildMenu(now);
            ShowModes(now);
        }

        /// <summary>Sets a mode and remembers it for the current power source.</summary>
        void Pick(string name)
        {
            hw.SetOption(Profile.Slot(hw.PluggedIn), name);
            Profile.Named(name).Apply(hw);
        }

        void ApplyMode(string name)
        {
            if (!Visible) SwitchFromOutside(() => Profile.Named(name)); else Apply(name + " mode", () => Pick(name), RefreshModes);
        }

        /// <summary>A mode change from the shortcut or the tray, announced on screen because the window may be hidden.</summary>
        async void SwitchFromOutside(Func<Profile> choose)
        {
            string title, text;
            try
            {
                var next = await Run(() => { var p = choose(); Pick(p.Name); return p; });
                title = next.Name; text = next.Note;
            }
            catch (Exception e) { title = "XPS Control"; text = e.Message; }
            popup.Say(title, text);
            try { await RefreshModes(); } catch (Exception e) { Say(e.Message, true); }
        }

        async Task RefreshModes() { ShowModes(await Run(() => Profile.Read(hw))); }

        void ShowModes(ModeState now)
        {
            if (modeRow == null) return; // still being built
            var mode = Profile.Match(now);
            modeRow.Select(mode == null ? "" : mode.Name, mode != null);
            int? hz = mode == null ? null : mode.RateFor(now.Screen);
            modeNote.Text = mode == null ? "Your own mix of settings. Pick a mode to replace it." : mode.NoteWith(now.Boost) + (hz == null ? "." : ", " + hz + " Hz.");
            if (rateRow != null && now.Screen != null) rateRow.Select(now.Screen.Auto ? 0 : now.Screen.Dynamic ? RefreshState.Dynamically : now.Screen.Current);
            foreach (var item in modeItems) item.Checked = mode != null && (string)item.Tag == mode.Name;
            if (homeBoost != null)
            {
                homeBoost.Select(now.Boost == true, now.Boost != null);
                boostNote.Text = "Picking a mode also sets this: " + string.Join(", ", Profile.All.Select(p => p.Name + (p.Boost == null ? " leaves it" : p.Boost.Value ? " on" : " off"))) + ". You can switch it here afterwards. Off is cooler and quieter, but much slower.";
            }
            if (boostItem != null) { boostItem.Checked = now.Boost == true; boostItem.Text = "CPU boost: " + (now.Boost == true ? "on" : "off"); }
            if (rateItem != null && now.Screen != null)
            {
                int set = now.Screen.Auto ? 0 : now.Screen.Dynamic ? RefreshState.Dynamically : now.Screen.Current;
                rateItem.Text = "Refresh rate: " + RateName(set);
                foreach (ToolStripMenuItem item in rateItem.DropDownItems) item.Checked = (int)item.Tag == set;
            }
            tray.Text = "XPS Control" + (mode == null ? "" : ": " + mode.Name + (now.Boost == null ? "" : now.Boost.Value ? ", boost on" : ", boost off"));
            ShowEditor();
        }

        bool? wasPluggedIn;

        /// <summary>Follows the charger: the mode last picked for this power source comes back, and Auto refresh rate adjusts.</summary>
        async void FollowCharger()
        {
            bool pluggedIn = hw.PluggedIn, changed = wasPluggedIn != pluggedIn; // Windows also calls this when only the charge changed
            wasPluggedIn = pluggedIn;
            string error = null;
            if (changed)
                try
                {
                    var set = await Run<Profile>(() =>
                    {
                        if (hw.GetOption("FollowCharger") == "0") return null;
                        var p = Profile.Named(hw.GetOption(Profile.Slot(pluggedIn)));
                        if (p == null || Profile.Match(Profile.Read(hw)) == p) return null;
                        p.Apply(hw);
                        return p;
                    });
                    if (set != null) popup.Say(set.Name, set.Note);
                    await PutBackLater(pluggedIn);
                }
                catch (Exception e) { error = e.Message; }
            try
            {
                await Run(() => { hw.ApplyAutoRefresh(); return 0; });
                await RefreshModes();
            }
            catch (Exception e) { error = error ?? e.Message; }
            if (error != null) Say(error, true);
            if (alertTimer.Enabled) CheckBattery();
        }

        void PowerChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != Microsoft.Win32.PowerModes.Suspend && IsHandleCreated) BeginInvoke((Action)FollowCharger);
        }

        // ---- Modes page: what each mode does ----

        string editing = "Balanced";
        ChoiceRow<string> editRow;
        ChoiceRow<Guid> powerRow;
        ChoiceRow<int> boostRow; // -1: leave it alone
        ChoiceRow<ScreenRate> screenRow;

        async Task BuildEditor()
        {
            var now = await Run(() => Profile.Read(hw));
            var mode = Profile.Match(now);
            if (mode != null) editing = mode.Name;
            Heading("Choose a mode to edit");
            editRow = AddRow(Profile.All.Select(p => Choice(p.Name, p.Name)), name => { editing = name; ShowEditor(); });
            Heading("Windows power mode");
            powerRow = AddRow(new[] { Choice(PowerModes.Efficiency, "Efficiency"), Choice(PowerModes.Balanced, "Balanced"), Choice(PowerModes.Performance, "Performance") }, v => Edit(p => { p.Power = v; return p; }));
            if (now.Boost != null)
            {
                Heading("CPU boost");
                boostRow = AddRow(new[] { Choice(-1, "Leave as it is"), Choice(0, "Off"), Choice(1, "On") }, v => Edit(p => { p.Boost = v < 0 ? (bool?)null : v == 1; return p; }));
            }
            if (now.Screen != null)
            {
                Heading("Refresh rate");
                screenRow = AddRow(new[] { Choice(ScreenRate.Keep, "Leave as it is"), Choice(ScreenRate.Everyday, RefreshRules.Everyday(now.Screen.Rates) + " Hz"), Choice(ScreenRate.Highest, now.Screen.Rates.Max() + " Hz") }, v => Edit(p => { p.Screen = v; return p; }));
            }
            var reset = AddRow(new[] { Choice(true, "Back to the original settings for this mode") }, v => Edit(p => null));
            reset.Panel.Margin = new Padding(0, S(12), 0, 0);
            Heading("Follow the charger");
            Note("Brings back the mode you last picked on battery, or plugged in.").Margin = new Padding(0, 0, 0, S(4));
            AddSwitch("following the charger", await Run(() => hw.GetOption("FollowCharger")) != "0", () => hw.GetOption("FollowCharger") != "0", on => hw.SetOption("FollowCharger", on ? null : "0"));
            ShowEditor();
        }

        /// <summary>Saves a change to the mode being edited, and applies it if the laptop is in that mode now.</summary>
        void Edit(Func<Profile, Profile> change)
        {
            string name = editing;
            Apply("Saving " + name, () =>
            {
                var old = Profile.Named(name);
                bool inUse = Profile.Match(Profile.Read(hw)) == old;
                var p = change(Profile.Parse(name, old.Save())); // a copy; null goes back to the original
                foreach (string saved in Profile.SavedAs(name)) hw.SetOption("Mode " + saved, null);
                if (p != null) hw.SetOption("Mode " + name, p.Save());
                foreach (string slot in DrainSlots(name)) hw.SetOption(slot, null); // what was measured no longer describes this mode
                Profile.Load(hw);
                if (inUse) Profile.Named(name).Apply(hw);
            }, RefreshModes, name + " mode is saved.");
        }

        void ShowEditor()
        {
            if (editRow == null || powerRow == null) return;
            var p = Profile.Named(editing);
            editRow.Select(editing);
            powerRow.Select(p.Power);
            if (boostRow != null) boostRow.Select(p.Boost == null ? -1 : p.Boost.Value ? 1 : 0);
            if (screenRow != null) screenRow.Select(p.Screen);
        }

        async Task BuildThermal()
        {
            var now = await Run(hw.ReadThermal);
            if (now == null) return;
            Heading("Dell thermal mode");
            ChoiceRow<Thermal> row = null;
            var all = new[] { Choice(Thermal.Quiet, "Quiet"), Choice(Thermal.Cool, "Cool"), Choice(Thermal.Balanced, "Balanced"), Choice(Thermal.Performance, "Ultra") };
            var names = all.Where(c => (now.Supported & c.Key) != 0).ToList();
            row = AddRow(names, m => Apply(names.First(n => n.Key == m).Value + " thermal mode", () => hw.SetThermal(m),
                async () => row.Select((await Run(hw.ReadThermal)).Current)));
            row.Select(now.Current);
        }

        // ---- Home: battery ----

        async Task BuildCharge()
        {
            var now = await Run(hw.ReadCharge);
            string health = null;
            try { health = await Run(hw.ReadBatteryHealth); } catch (Exception) { } // some batteries do not say
            Heading("Battery");
            if (health != null) AddLabel(health, theme.Muted);
            if (now == null) { await BuildAlert(); return; }
            var all = new[] { Choice("Adaptive", "Adaptive"), Choice("Standard", "Standard"), Choice("Express", "Fast"), Choice("PrimAcUse", "Plugged in") };
            var names = all.Where(c => now.Supported.Count == 0 || now.Supported.Contains(c.Key)).ToList();
            ChoiceRow<string> row = null; Label caption = null; TrackBar slider = null;
            Action<ChargeState> show = s =>
            {
                row.Select(s.Mode);
                if (slider == null) return;
                if (s.Stop != null) slider.Value = Math.Max(slider.Minimum, Math.Min(slider.Maximum, s.Stop.Value));
                caption.Text = s.Mode == "Custom" ? "Stops charging at " + s.Stop + "%, starts again below " + s.Start + "%" : "Charge limit is off. Drag to set one.";
            };
            Func<Task> refresh = async () => show(await Run(hw.ReadCharge));
            row = AddRow(names, t => Apply(names.First(n => n.Key == t).Value + " charging", () => hw.SetChargeMode(t), refresh));
            if (now.Stop != null && (now.Supported.Count == 0 || now.Supported.Contains("Custom")))
            {
                caption = AddLabel("", theme.Muted, 6);
                slider = AddSlider("Charge limit", ChargeRules.MinStop, ChargeRules.MaxStop,
                    v => caption.Text = "Stop charging at " + v + "%",
                    v => Apply(v + "% charge limit", () => hw.SetChargeLimit(v), refresh));
            }
            show(now);
        }

        async Task BuildAlert()
        {
            AddLabel("Apps cannot set a charge limit on this laptop. Look for one in the BIOS menu (System page).", theme.Muted);
            bool now = await Run(() => hw.GetOption("ChargeAlert")) != null;
            AddSwitch("the charge alert", now, () => hw.GetOption("ChargeAlert") != null, on =>
            {
                hw.SetOption("ChargeAlert", on ? "1" : null);
                Invoke((Action)(() => { alertOn = on; WatchBattery(); }));
            }, "No alert", "Alert at " + ChargeAlert.Level + "%");
            alertOn = now; WatchBattery();
        }

        bool alertOn; int lowLimit; // 0: Quiet at low battery is off
        readonly LowBattery low = new LowBattery();
        ModeState beforeLow;

        void WatchBattery() { alertTimer.Enabled = alertOn || lowLimit > 0 || measuring; }

        async void CheckBattery()
        {
            float part = SystemInformation.PowerStatus.BatteryLifePercent;
            if (part > 1) return; // no battery, or Windows does not know
            int level = (int)Math.Round(part * 100); bool pluggedIn = hw.PluggedIn;
            if (alertOn && alert.Due(level, pluggedIn))
                tray.ShowBalloonTip(10000, "Battery at " + level + "%", "You can unplug now. Stopping near 80% is easier on the battery.", ToolTipIcon.Info);
            if (lowLimit > 0 && low.Due(level, pluggedIn, lowLimit))
            {
                beforeLow = await UseFor("Quiet", "Battery at " + level + "%") ?? beforeLow;
            }
            else if (!pluggedIn && beforeLow != null && level > lowLimit + 5) // plugged in, Windows uses the settings for that anyway
            {
                var old = beforeLow; beforeLow = null;
                await PutBack("Quiet", old, "Your earlier settings are back");
            }
        }

        // ---- Modes page: automatic modes ----

        List<AppRule> rules = new List<AppRule>();
        FlowLayoutPanel ruleList;
        FrontWindow front;
        AppRule active; ModeState beforeApp;
        Task starting = Task.FromResult(0);

        /// <summary>Sets a mode without remembering it as the owner's choice. Gives the settings from before, or null if nothing changed.</summary>
        async Task<ModeState> UseFor(string mode, string why)
        {
            try
            {
                var old = await Run(() =>
                {
                    var now = Profile.Read(hw); var p = Profile.Named(mode);
                    if (Profile.Match(now) == p) return null;
                    p.Apply(hw);
                    if (p.Boost == null) now.Boost = null; // not touched, so not to be put back either
                    return now;
                });
                if (old != null) { popup.Say(mode, why); await RefreshModes(); }
                return old;
            }
            catch (Exception e) { Say(e.Message, true); return null; }
        }

        /// <summary>What PutBack could not undo yet, because Windows keeps these settings for each power source.</summary>
        readonly List<Tuple<string, ModeState, string>> later = new List<Tuple<string, ModeState, string>>();

        async Task PutBackLater(bool pluggedIn)
        {
            var due = later.Where(l => l.Item2.PluggedIn == pluggedIn).ToList();
            if (due.Count == 0) return;
            later.RemoveAll(due.Contains);
            bool chosen = await Run(() => hw.GetOption("FollowCharger") != "0" && Profile.Named(hw.GetOption(Profile.Slot(pluggedIn))) != null);
            if (!chosen) foreach (var l in due) await PutBack(l.Item1, l.Item2, l.Item3); // the mode picked for this source has just been set otherwise
        }

        /// <summary>Undoes UseFor, unless the owner or the charger has changed the mode since.</summary>
        async Task PutBack(string mode, ModeState old, string why)
        {
            if (old.PluggedIn != hw.PluggedIn) { later.Add(Tuple.Create(mode, old, why)); return; }
            try
            {
                if (!await Run(() =>
                {
                    var now = Profile.Read(hw); var used = Profile.Named(mode);
                    if (Profile.Match(now) != used) return false;
                    if (used.Boost != null && now.Boost != used.Boost) old.Boost = null; // the owner has switched it since
                    Profile.Restore(hw, old);
                    return true;
                })) return;
                await RefreshModes();
                popup.Say(modeRow == null || Profile.Match(old) == null ? "Your own mix" : Profile.Match(old).Name, why);
            }
            catch (Exception e) { Say(e.Message, true); }
        }

        void FrontChanged(string program, int id)
        {
            var rule = active != null ? null : AppRule.For(rules, program);
            if (rule == null) return;
            active = rule;
            starting = BeginApp(rule);
            try { Follow(System.Diagnostics.Process.GetProcessById(id)); }
            catch (Exception) { EndApp(); } // it has closed again, or Windows protects it
        }

        async Task BeginApp(AppRule rule) { beforeApp = await UseFor(rule.Mode, rule.Program + " is open"); }

        void Follow(System.Diagnostics.Process p)
        {
            p.EnableRaisingEvents = true;
            p.Exited += (s, e) => { try { BeginInvoke((Action)EndApp); } catch (InvalidOperationException) { } }; // this app is closing too
        }

        async void EndApp()
        {
            await starting;
            var rule = active;
            if (rule == null) return;
            var same = System.Diagnostics.Process.GetProcessesByName(System.IO.Path.GetFileNameWithoutExtension(rule.Program)).FirstOrDefault();
            if (same != null) try { Follow(same); return; } catch (Exception) { } // many apps run as several programs
            var old = beforeApp; active = null; beforeApp = null;
            if (old != null) await PutBack(rule.Mode, old, rule.Program + " has closed");
        }

        async Task BuildAutomatic()
        {
            var saved = await Run(() => new[] { hw.GetOption("AppModes"), hw.GetOption("LowBattery") });
            Heading("While an app is open");
            Note("Switches when its window comes to the front, and back when the app closes.").Margin = new Padding(0, 0, 0, S(4));
            ruleList = Column(Padding.Empty);
            into.Controls.Add(ruleList);
            AddRow(new[] { Choice(true, "Add an app…") }, v => ChooseApp());
            Heading("Quiet when the battery is low");
            int.TryParse(saved[1], out lowLimit);
            if (lowLimit < 0 || lowLimit > 95) lowLimit = 0;
            ChoiceRow<int> row = null;
            row = AddRow(new[] { Choice(0, "Off"), Choice(20, "At 20%"), Choice(30, "At 30%"), Choice(50, "At 50%") }, v => Apply("Saving", () => hw.SetOption("LowBattery", v == 0 ? null : v.ToString(CultureInfo.InvariantCulture)), () =>
            {
                lowLimit = v; row.Select(v); WatchBattery();
                if (v > 0) CheckBattery();
                return Task.FromResult(0);
            }, v == 0 ? "Quiet at low battery is off." : "Quiet starts at " + v + "%."));
            row.Select(lowLimit);
            WatchBattery();
            UseRules(AppRule.Parse(saved[0]));
        }

        void UseRules(List<AppRule> now)
        {
            rules = now;
            if (rules.Count > 0 && front == null) front = new FrontWindow(FrontChanged);
            if (rules.Count == 0 && front != null) { front.Dispose(); front = null; }
            Fill(ruleList, () =>
            {
                foreach (var each in rules)
                {
                    var r = each;
                    AddLabel(r.Program, theme.Muted, 4);
                    AddRow(Profile.All.Select(p => Choice(p.Name, p.Name)).Concat(new[] { Choice("", "Remove") }), mode => SaveRules(mode == "" ? rules.Where(x => x != r).ToList() : rules.Select(x => x == r ? new AppRule { Program = r.Program, Mode = mode } : x).ToList())).Select(r.Mode);
                }
            });
        }

        void SaveRules(List<AppRule> now)
        {
            Apply("Saving", () => hw.SetOption("AppModes", now.Count == 0 ? null : AppRule.Save(now)), () => { UseRules(now); return Task.FromResult(0); }, "Automatic modes are saved.");
        }

        /// <summary>Replaces what a list shows.</summary>
        void Fill(FlowLayoutPanel list, Action add)
        {
            var before = into;
            list.SuspendLayout();
            foreach (var c in list.Controls.Cast<Control>().ToList()) c.Dispose();
            into = list;
            try { add(); } finally { into = before; list.ResumeLayout(); Fit(); }
        }

        /// <summary>A menu of the apps with a window now, and a way to pick any other.</summary>
        void ChooseApp()
        {
            var menu = new ContextMenuStrip();
            var open = System.Diagnostics.Process.GetProcesses().Where(p => p.MainWindowHandle != IntPtr.Zero && p.MainWindowTitle != "" && p.Id != System.Diagnostics.Process.GetCurrentProcess().Id)
                .Select(p => p.ProcessName + ".exe").Distinct(StringComparer.OrdinalIgnoreCase).Where(n => !string.Equals(n, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)); // the frame that all store apps share
            foreach (string each in open.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)) { string name = each; menu.Items.Add(name.Replace("&", "&&"), null, (s, e) => AddRule(name)); }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Another program…", null, (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "Programs|*.exe", Title = "Choose a program" })
                    if (d.ShowDialog(this) == DialogResult.OK) AddRule(System.IO.Path.GetFileName(d.FileName));
            });
            menu.Show(Cursor.Position);
        }

        void AddRule(string program)
        {
            if (AppRule.For(rules, program) != null) { Say(program + " is already in the list.", true); return; }
            SaveRules(rules.Concat(new[] { new AppRule { Program = program, Mode = "Performance" } }).ToList());
        }

        // ---- Display page ----

        ChoiceRow<string> lookRow, colorRow;
        ChoiceRow<int> savingRow;
        ChoiceRow<bool> autoRow, contrastRow, latencyRow;
        ChoiceRow<int> limitRow;
        SliderLine strengthLine, contrastLine, midtoneLine;
        ChoiceRow<bool> tuningReset;
        Label lookNote, colorNote, brightnessText;
        TrackBar brightness;

        async Task<List<string>> BuildDisplay()
        {
            var now = await Run(() => DisplayState.Read(hw));
            var looks = Look.For(now.Color, now.Saving);
            if (looks.Count > 1)
            {
                Heading("Display profile");
                lookRow = AddRow(looks.Select(l => Choice(l.Name, l.Name)), name => Apply(name, () => Look.All.First(l => l.Name == name).Apply(hw), RefreshDisplay));
                lookNote = Note("");
            }
            if (now.Brightness != null)
            {
                Heading("Brightness");
                brightnessText = AddLabel("", theme.Muted);
                brightness = AddSlider("Brightness", 0, 100, v => brightnessText.Text = v + "%", v => Apply(v + "% brightness", () => hw.SetBrightness(v), RefreshDisplay), 150);
            }
            if (now.Auto != null)
            {
                autoRow = AddRow(new[] { Choice(false, "Manual"), Choice(true, "Follow the room's light") }, on => Apply(on ? "Automatic brightness" : "Manual brightness", () => hw.SetAutoBrightness(on), RefreshDisplay));
            }
            if (now.Color != null)
            {
                Heading("Color");
                colorRow = AddRow(now.Color.Modes.Select(m => Choice(m, m)), m => Apply(m + " color", () => hw.SetColor(m), RefreshDisplay));
                colorNote = Note("");
            }
            if (now.Tuning != null)
            {
                Heading("Picture (Intel)");
                strengthLine = AddSliderLine("Color strength", ColorTuning.Min, ColorTuning.Max, v => Tune(t => t.Strength = v));
                contrastLine = AddSliderLine("Contrast", ColorTuning.Min, ColorTuning.Max, v => Tune(t => t.Contrast = v));
                midtoneLine = AddSliderLine("Mid-tones", ColorTuning.Min, ColorTuning.Max, v => Tune(t => t.Midtones = v));
                tuningReset = AddRow(new[] { Choice(true, "Back to the normal picture") }, v => Apply("The normal picture", () => hw.SetTuning(new ColorTuning()), RefreshDisplay));
                Note("Works in Standard color. Judge color strength by eye: the driver cannot report it back.");
            }
            if (now.Saving != null)
            {
                Heading("Screen power saving on battery (Intel)");
                string[] words = now.Saving.Max == 3 ? new[] { "Off", "Low", "Medium", "High" } : null;
                savingRow = AddRow(Enumerable.Range(0, now.Saving.Max + 1).Select(i => new KeyValuePair<int, string>(i, words != null ? words[i] : i == 0 ? "Off" : i.ToString())),
                    l => Apply(l == 0 ? "Screen power saving off" : "Screen power saving", () => hw.SetScreenSaving(l), RefreshDisplay));
                Note("Dims the backlight and shifts contrast to hide it. Off gives the truest picture.");
            }
            if (now.Contrast != null) contrastRow = AddToggle("More contrast in bright light (Intel)", hw.SetContrast, RefreshDisplay);
            if (now.Games != null)
            {
                Heading("Games (Intel)");
                if (now.Games.Max > 0) limitRow = AddRow(now.Games.Limits().Select(l => Choice(l, l == 0 ? "No limit" : l + " fps")), l => Apply(l == 0 ? "No frame limit" : l + " fps limit", () => hw.SetFrameLimit(l), RefreshDisplay));
                if (now.Games.LowLatency != null) latencyRow = AddToggle("Low latency", hw.SetLowLatency, RefreshDisplay);
                Note("A frame limit saves battery and heat in games.");
            }
            Heading("More in Windows");
            AddRow(new[] { Choice("ms-settings:nightlight", "Night light"), Choice("colorcpl.exe", "Color profiles"), Choice("ms-settings:display", "All settings") }, OpenWindows);
            ShowDisplay(now);
            return now.Problems;
        }

        /// <summary>Changes one of the picture sliders and keeps the other two.</summary>
        void Tune(Action<ColorTuning> change)
        {
            Apply("Changing the picture", () => { var t = hw.ReadTuning(); if (t == null) throw new HardwareException("Intel's picture settings are not available now."); change(t); hw.SetTuning(t); }, RefreshDisplay, "Picture changed.");
        }

        async Task RefreshDisplay()
        {
            ShowDisplay(await Run(() => DisplayState.Read(hw)));
            await RefreshModes(); // a display profile may have moved the refresh rate
        }

        void ShowDisplay(DisplayState now)
        {
            if (lookRow != null)
            {
                var look = Look.Match(now.Color, now.Saving, now.Screen);
                lookRow.Select(look == null ? "" : look.Name, look != null);
                lookNote.Text = look == null ? "Your own mix of the settings below." : look.Note;
            }
            if (brightness != null && now.Brightness != null) { brightness.Value = Math.Max(0, Math.Min(100, now.Brightness.Value)); brightnessText.Text = now.Brightness + "%"; }
            if (autoRow != null) autoRow.Select(now.Auto == true, now.Auto != null);
            if (colorRow != null)
            {
                colorRow.Select(now.Color == null ? "" : now.Color.Mode, now.Color != null);
                colorNote.Text = "Accurate shows colors as intended in every app. HDR is for HDR video and games.";
            }
            if (savingRow != null) savingRow.Select(now.Saving == null ? 0 : now.Saving.Level, now.Saving != null);
            if (strengthLine != null)
            {
                bool usable = now.Tuning != null && now.Tuning.Usable;
                var tune = now.Tuning ?? new ColorTuning();
                strengthLine.Show(tune.Strength, usable); contrastLine.Show(tune.Contrast, usable); midtoneLine.Show(tune.Midtones, usable);
                tuningReset.Select(true, false); tuningReset.Panel.Enabled = usable;
            }
            if (contrastRow != null) contrastRow.Select(now.Contrast == true, now.Contrast != null);
            if (limitRow != null) limitRow.Select(now.Games == null ? 0 : now.Games.Limit, now.Games != null);
            if (latencyRow != null) latencyRow.Select(now.Games != null && now.Games.LowLatency == true, now.Games != null);
            Fit();
        }

        // ---- Power page ----

        class PlanRow { public PlanSetting Setting; public ChoiceRow<uint> Row; public Label Heading; }
        readonly List<PlanRow> planRows = new List<PlanRow>();
        ChoiceRow<bool> sourceRow;
        bool showPlugged;

        async Task BuildPower()
        {
            showPlugged = hw.PluggedIn;
            sourceRow = AddRow(new[] { Choice(false, "On battery"), Choice(true, "Plugged in") }, async plugged => { showPlugged = plugged; try { await RefreshPower(); } catch (Exception e) { Say(e.Message, true); } });
            sourceRow.Panel.Margin = new Padding(0, S(4), 0, 0);
            Note("Each has its own settings. Windows keeps them, so they also work while this app is closed.");
            foreach (var each in PlanSetting.All)
            {
                var s = each;
                var now = await Run(() => new[] { hw.ReadPlanSetting(s, false), hw.ReadPlanSetting(s, true) });
                if (now[0] == null) continue;
                var row = new PlanRow { Setting = s, Heading = AddLabel(s.Title, theme.Text, 8, true) };
                row.Row = AddRow(s.BatteryOnly ? s.Choices(now[0]) : s.Choices(now), v =>
                {
                    bool plugged = showPlugged;
                    Apply("Changing it", () => hw.SetPlanSetting(s, plugged, v), RefreshPower, s.Title + ": " + s.Name(v) + (plugged ? ", plugged in." : ", on battery."));
                });
                if (s.Note != null) Note(s.Note);
                planRows.Add(row);
            }
            await RefreshPower();
        }

        async Task RefreshPower()
        {
            if (sourceRow == null) return;
            bool plugged = showPlugged;
            var now = await Run(() => planRows.Select(r => hw.ReadPlanSetting(r.Setting, plugged)).ToList());
            sourceRow.Select(plugged);
            for (int i = 0; i < now.Count; i++)
            {
                planRows[i].Row.Select(now[i] ?? 0, now[i] != null);
                planRows[i].Heading.Visible = planRows[i].Row.Panel.Visible = !(plugged && planRows[i].Setting.BatteryOnly);
            }
            Fit();
        }

        // ---- Battery page ----

        /// <summary>Where a mode's measurements are kept: as the mode is, then with boost switched on or off afterwards, which makes a big difference.</summary>
        static string[] DrainSlots(string mode) { return new[] { Drain + mode, Drain + mode + BoostOn, Drain + mode + BoostOff }; }
        const string BoostOn = ", boost on", BoostOff = ", boost off", Drain = "Drain ", Measuring = "Compare modes", AppHours = "App list hours";
        Label lifeText;
        Bars dayBars, appBars, modeBars;
        ChoiceRow<int> periodRow;
        Label appNote;
        AppPowerList[] appPower;
        double fullWh;
        int period; // 0: the last day, 1: the last week
        bool measuring, readingBattery;
        DateTime appsRead; int appHours = 24;
        readonly DrainMeter meter = new DrainMeter();

        Bars AddBars(float labels, float figures)
        {
            var b = new Bars(theme, scale, labels, figures) { Width = RowWidth };
            into.Controls.Add(b);
            return b;
        }

        static string Time(double hours) { int m = (int)Math.Round(hours * 60); return m >= 60 ? m / 60 + " h" + (m % 60 == 0 ? "" : " " + m % 60 + " min") : m + " min"; }
        static string Wh(double v) { return Number(v, "0.0") + " Wh"; }

        async Task BuildBattery()
        {
            Heading("How long it lasts");
            lifeText = AddLabel("", theme.Muted);
            Heading("The last 7 days on battery");
            Note("In use, then asleep or off in gray.").Margin = new Padding(0, 0, 0, S(4));
            dayBars = AddBars(0.24f, 0.3f);
            Heading("What used it");
            periodRow = AddRow(new[] { Choice(0, "Last 24 hours"), Choice(1, "Last 7 days") }, v => { period = v; ShowApps(); });
            periodRow.Panel.Margin = new Padding(0, 0, 0, S(4));
            appBars = AddBars(0.4f, 0.3f);
            appNote = Note("");
            Note("Reading this list is the slowest thing the app does, so it only happens when you open this page, and at most:").Margin = new Padding(0, 0, 0, S(4));
            int.TryParse(await Run(() => hw.GetOption(AppHours)), out appHours);
            if (appHours != 1 && appHours != 12) appHours = 24;
            ChoiceRow<int> oftenRow = null;
            oftenRow = AddRow(new[] { Choice(24, "Once a day"), Choice(12, "Twice a day"), Choice(1, "Every hour") }, v => Apply("Saving", () => hw.SetOption(AppHours, v == 24 ? null : v.ToString(CultureInfo.InvariantCulture)), () => { appHours = v; oftenRow.Select(v); return Task.FromResult(0); }, "Saved."));
            oftenRow.Select(appHours);
            oftenRow.Panel.Margin = new Padding(0, 0, 0, S(4));
            AddRow(new[] { Choice(true, "Read it now") }, async v => { try { await RefreshBattery(true); } catch (Exception e) { Say(e.Message, true); } });
            Heading("Which mode lasts longest");
            Note("While this is on, the app compares the battery once a minute as you work on battery. It depends on what you do, so give each mode a few hours.").Margin = new Padding(0, 0, 0, S(4));
            measuring = await Run(() => hw.GetOption(Measuring)) != null;
            AddSwitch("comparing the modes", measuring, () => hw.GetOption(Measuring) != null, on =>
            {
                hw.SetOption(Measuring, on ? "1" : null);
                BeginInvoke((Action)(() => { measuring = on; WatchBattery(); Measure(); }));
            });
            WatchBattery();
            modeBars = AddBars(0.42f, 0.42f);
            modeBars.Margin = new Padding(0, S(6), 0, S(4));
            AddRow(new[] { Choice(true, "Start the comparison over") }, v => Apply("Starting over", () => { foreach (string slot in Profile.All.SelectMany(p => DrainSlots(p.Name))) hw.SetOption(slot, null); }, ShowMeasured, "The comparison starts over."));
            await ShowMeasured();
            ShowApps();
        }

        async Task RefreshBattery(bool appsToo = false)
        {
            if (modeBars == null) return;
            await ShowMeasured();
            if (readingBattery) return;
            readingBattery = true;
            string problem = null;
            // Not through the gate: it takes a few seconds, and the other controls should keep working.
            try { ShowHistory(await Task.Run((Func<BatteryHistory>)hw.ReadBatteryHistory)); } catch (Exception e) { problem = e.Message; }
            if (appsToo || appPower == null || BatteryRecords.Due(appsRead, appHours, DateTime.Now))
            {
                Say("Reading which apps used the battery\u2026", false);
                try { appPower = await Task.Run((Func<AppPowerList[]>)hw.ReadAppPower); appsRead = DateTime.Now; } catch (Exception e) { problem = problem ?? e.Message; }
            }
            readingBattery = false;
            ShowApps();
            try { await ShowMeasured(); } catch (Exception e) { problem = problem ?? e.Message; }
            Say(problem ?? "Ready.", problem != null);
        }

        void ShowHistory(BatteryHistory h)
        {
            if (h == null) { lifeText.Text = "Windows found no battery."; return; }
            fullWh = h.Full;
            var says = new List<string>();
            if (h.Watts == null) says.Add("Not enough use on battery in the last 7 days to say.");
            else says.Add("About " + Time(h.Full / h.Watts.Value) + " of use from a full battery, at " + Number(h.Watts, "0.0") + " W on average.");
            if (h.SleepLoss != null) says.Add("Asleep or off, it loses about " + Number(h.SleepLoss, "0.0") + "% an hour.");
            if (h.Uncounted >= 1) says.Add("Another " + Wh(h.Uncounted) + " went around restarts, where Windows did not keep proper time.");
            string health = Readings.Health(h.Design * 1000, h.Full * 1000, h.Cycles);
            if (health != null) says.Add(health + ".");
            lifeText.Text = string.Join("\n", says);
            dayBars.Show(h.Days.Select(d => new BarLine { Label = d.Day.ToString("ddd d MMM", CultureInfo.CurrentCulture), First = d.Used, Second = d.Asleep, Text = d.Used + d.Asleep < 0.05 ? "none" : Number(d.Used, "0.0") + " + " + Wh(d.Asleep) }));
        }

        string ReadAt() { return "Read " + (appsRead.Date == DateTime.Today ? "today" : appsRead.ToString("ddd d MMM", CultureInfo.CurrentCulture)) + " at " + appsRead.ToString("t", CultureInfo.CurrentCulture) + "."; }

        void ShowApps()
        {
            const int Shown = 7;
            periodRow.Select(period);
            var now = appPower == null ? null : appPower[period];
            if (now == null || now.Total <= 0) { appBars.Show(new BarLine[0]); appNote.Text = now == null ? "Not read yet." : "Windows has no use on battery on record for this time. " + ReadAt(); Fit(); return; }
            Func<string, double, BarLine> line = (name, wh) => new BarLine { Label = name, First = wh, Text = Wh(wh) + ", " + Number(100 * wh / now.Total) + "%" };
            var lines = now.Apps.Take(Shown).Select(a => line(a.Name, a.Wh)).ToList();
            var rest = now.Apps.Skip(Shown).ToList();
            if (rest.Count > 0) lines.Add(line(rest.Count + (rest.Count == 1 ? " other" : " others"), rest.Sum(a => a.Wh)));
            appBars.Show(lines);
            appNote.Text = "An app in front also counts the screen. Windows could not tie the other " + Number(100 * (1 - now.Known / now.Total)) + "% to any app. " + ReadAt();
            Fit();
        }

        async Task ShowMeasured()
        {
            var now = await Run(() => Profile.All.SelectMany(p => DrainSlots(p.Name)).Select(slot => Tuple.Create(slot, ModeDrain.Parse(hw.GetOption(slot)))).ToList());
            modeBars.Show(now.Where(m => m.Item2.Hours > 0 || !(m.Item1.EndsWith(BoostOn) || m.Item1.EndsWith(BoostOff))).Select(m =>
            {
                var d = m.Item2; double? lasts = d.Lasts(fullWh);
                return new BarLine { Label = m.Item1.Substring(Drain.Length), First = lasts ?? 0, Text = lasts != null ? Time(lasts.Value) + ", from " + Time(d.Hours) : d.Hours > 0 ? Time(d.Hours) + " measured so far" : "not measured yet" };
            }));
            Fit();
        }

        /// <summary>Adds the last minute to the mode in use, if the owner turned the comparison on.</summary>
        async void Measure()
        {
            if (!measuring) return;
            try
            {
                bool added = await Run(() =>
                {
                    int? left = hw.ReadBatteryLeft();
                    var state = left == null ? null : Profile.Read(hw); var mode = state == null ? null : Profile.Match(state);
                    string slot = mode == null ? null : DrainSlots(mode.Name)[state.Boost == null || state.Boost == (mode.Boost ?? true) ? 0 : state.Boost.Value ? 1 : 2];
                    var more = meter.Step(DateTime.UtcNow, left, slot);
                    if (more == null) return false;
                    var all = ModeDrain.Parse(hw.GetOption(slot));
                    all.Hours += more.Hours; all.Wh += more.Wh;
                    hw.SetOption(slot, all.Save());
                    return true;
                });
                if (added && Visible && page == Page.Battery) await ShowMeasured();
            }
            catch (Exception e) { Say(e.Message, true); }
        }

        // ---- Sound page ----

        SliderLine speakerLine, microphoneLine;
        ChoiceRow<bool> speakerMute, microphoneMute;

        async Task BuildSound()
        {
            var now = await Run(hw.ReadSound);
            if (now == null) Note("Windows found no sound device.");
            if (now != null && now.Speakers != null)
            {
                Heading("Speakers or headphones");
                speakerLine = AddSliderLine("Volume", 0, 100, v => Apply("Volume " + v + "%", () => hw.SetVolume(false, v), RefreshSound));
                speakerMute = AddToggle("Mute", on => hw.SetMute(false, on), RefreshSound);
            }
            if (now != null && now.Microphone != null)
            {
                Heading("Microphone");
                microphoneLine = AddSliderLine("Level", 0, 100, v => Apply("Microphone " + v + "%", () => hw.SetVolume(true, v), RefreshSound));
                microphoneMute = AddToggle("Mute the microphone", on => hw.SetMute(true, on), RefreshSound);
            }
            Heading("More in Windows");
            AddRow(new[] { Choice("ms-settings:sound", "Sound"), Choice("ms-settings:apps-volume", "Volume per app"), Choice("ms-settings:camera", "Camera effects") }, OpenWindows);
            Note("Windows keeps the switches for bass, noise removal and camera effects to itself, so these buttons open its own pages.");
            ShowSound(now);
        }

        void ShowSound(SoundState now)
        {
            if (speakerLine != null) { speakerLine.Show(now == null ? 0 : now.Speakers ?? 0, now != null && now.Speakers != null); speakerMute.Select(now != null && now.SpeakersMuted, now != null); }
            if (microphoneLine != null) { microphoneLine.Show(now == null ? 0 : now.Microphone ?? 0, now != null && now.Microphone != null); microphoneMute.Select(now != null && now.MicrophoneMuted, now != null); }
        }

        async Task RefreshSound() { ShowSound(await Run(hw.ReadSound)); }

        // ---- Laptop page ----

        readonly Dictionary<PresenceSwitch, ChoiceRow<bool>> presenceRows = new Dictionary<PresenceSwitch, ChoiceRow<bool>>();
        ChoiceRow<bool> tapRow, scrollRow, mouseRow;
        TrackBar speed; Label speedText;

        async Task BuildPresence()
        {
            var now = await Run(hw.ReadPresence);
            if (now == null) return;
            Heading("When you are away or looking away");
            foreach (var p in now) { var s = p.Key; presenceRows[s] = AddToggle(s.Label, on => hw.SetPresence(s, on), RefreshLaptop); }
            Note("Windows does this with the camera's presence sensor.");
            AddRow(new[] { Choice("ms-settings:presence", "Distance and timing in Windows") }, OpenWindows);
            ShowPresence(now);
        }

        void ShowPresence(List<KeyValuePair<PresenceSwitch, bool>> now)
        {
            foreach (var row in presenceRows) row.Value.Select(now != null && now.Any(p => p.Key == row.Key && p.Value), now != null);
        }

        async Task BuildTouchpad()
        {
            var now = await Run(hw.ReadTouchpad);
            if (now == null) return;
            Heading("Touchpad");
            tapRow = AddToggle("Tap to click", on => hw.SetTouchpad(t => t.Tap = on), RefreshLaptop);
            scrollRow = AddToggle("Reverse scrolling", on => hw.SetTouchpad(t => t.Reversed = on), RefreshLaptop);
            mouseRow = AddToggle("Stay on with a mouse plugged in", on => hw.SetTouchpad(t => t.WithMouse = on), RefreshLaptop);
            speedText = AddLabel("", theme.Muted, 4);
            speed = AddSlider("Pointer speed", 1, 20, v => speedText.Text = "Pointer speed " + v, v => Apply("Pointer speed " + v, () => hw.SetTouchpad(t => t.Speed = v), RefreshLaptop));
            ShowTouchpad(now);
        }

        void ShowTouchpad(TouchpadState now)
        {
            if (tapRow == null) return;
            tapRow.Select(now != null && now.Tap, now != null); scrollRow.Select(now != null && now.Reversed, now != null); mouseRow.Select(now != null && now.WithMouse, now != null);
            if (now == null) return;
            speed.Value = Math.Max(speed.Minimum, Math.Min(speed.Maximum, now.Speed)); speedText.Text = "Pointer speed " + now.Speed;
        }

        async Task RefreshLaptop()
        {
            if (presenceRows.Count > 0) ShowPresence(await Run(hw.ReadPresence));
            if (tapRow != null) ShowTouchpad(await Run(hw.ReadTouchpad));
        }

        Label wifiNote;

        async Task BuildWifi()
        {
            var now = await Run(hw.ReadWifi);
            if (now == null) return;
            Heading("Wi-Fi");
            wifiNote = AddLabel(WifiBands.Describe(now), theme.Muted);
            if (now.Bands.Count < 2) return;
            ChoiceRow<string> row = null;
            row = AddRow(now.Bands, v => Apply("Changing the band, Wi-Fi drops for a few seconds", () => hw.SetWifiBand(v), async () =>
            {
                var after = await Run(hw.ReadWifi);
                row.Select(after == null ? "" : after.Band, after != null);
                if (after != null) wifiNote.Text = WifiBands.Describe(after);
            }, "Wi-Fi now prefers: " + now.Bands.First(b => b.Key == v).Value + "."));
            Note("Helps when your router uses one name for all bands. If 5 GHz has its own name, join that instead.");
            row.Select(now.Band, now.Band != null);
        }

        async Task UpdateWifi()
        {
            if (wifiNote == null) return;
            var now = await Run(hw.ReadWifi);
            if (now != null) wifiNote.Text = WifiBands.Describe(now);
        }

        // ---- System page ----

        FlowLayoutPanel startupList;

        async Task BuildStartup()
        {
            Heading("Apps that open with Windows");
            Note("Off keeps the app installed, but it no longer opens by itself. Counts from the next sign-in.").Margin = new Padding(0, 0, 0, S(4));
            startupList = Column(Padding.Empty);
            into.Controls.Add(startupList);
            await RefreshStartup();
        }

        async Task RefreshStartup()
        {
            if (startupList == null) return;
            var now = await Run(hw.ReadStartupApps);
            Fill(startupList, () =>
            {
                if (now.Count == 0) Note("None besides parts of Windows and drivers.");
                foreach (var each in now) { var a = each; AddToggle(a.Name, on => hw.SetStartupApp(a, on), RefreshStartup).Select(a.On); }
            });
        }

        FlowLayoutPanel updateList;
        bool checking;

        Task BuildUpdates()
        {
            Heading("Updates");
            Note("Looks in Dell's list for this model and in Windows Update. It goes online only when you click, and installs nothing.").Margin = new Padding(0, 0, 0, S(4));
            AddRow(new[] { Choice(true, "Check for updates") }, v => CheckUpdates());
            updateList = Column(Padding.Empty);
            into.Controls.Add(updateList);
            return Task.FromResult(0);
        }

        async void CheckUpdates()
        {
            if (checking) return;
            checking = true;
            Say("Asking Dell and Windows Update. This can take a minute…", false);
            try
            {
                var found = await Task.Run((Func<UpdateList>)hw.CheckUpdates); // not through the gate: it is slow, and the other controls should keep working
                Fill(updateList, () =>
                {
                    if (found.Compared > 0) Note("Compared " + found.Compared + " of Dell's packages with this laptop.");
                    if (found.Items.Count == 0 && found.Problems.Count == 0) Note("Everything found is up to date.");
                    foreach (var each in found.Items)
                    {
                        var u = each; string details = u.Details();
                        AddLabel(u.Name, theme.Text, 6).Margin = new Padding(0, S(6), 0, 0);
                        if (details != "") AddLabel(details, theme.Muted);
                        if (u.Page != null) AddRow(new[] { Choice(u.Page, "Open Dell's page for it") }, OpenSite);
                    }
                    if (found.Items.Any(u => u.Page == null)) AddRow(new[] { Choice("ms-settings:windowsupdate", "Open Windows Update") }, OpenWindows);
                });
                int n = found.Items.Count;
                Say(found.Problems.Count > 0 ? string.Join("\n", found.Problems) : n == 0 ? "Up to date." : n + (n == 1 ? " update" : " updates") + " available.", found.Problems.Count > 0);
            }
            catch (Exception e) { Say(e.Message, true); }
            finally { checking = false; }
        }

        FlowLayoutPanel releaseList;

        async void CheckRelease()
        {
            Say("Asking GitHub\u2026", false);
            try
            {
                string latest = await Task.Run((Func<string>)hw.LatestRelease);
                bool newer = Versions.Newer(latest, App.Version);
                Fill(releaseList, () => { if (newer) AddRow(new[] { Choice(AppRelease.Page, "Open the page for " + latest) }, OpenSite).Panel.Margin = new Padding(0, S(4), 0, 0); });
                Say(latest == null ? "Nothing has been released on GitHub yet." : newer ? "Version " + latest + " is out." : "You have the newest version.", false);
            }
            catch (Exception e) { Say(e.Message, true); }
        }

        /// <summary>Opens a web page through the desktop, so that the browser does not get this app's admin rights.</summary>
        void OpenSite(string address)
        {
            try
            {
                const int Desktop = 0, DesktopWindow = 8, NeedDispatch = 1;
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true));
                object none = null; int window = 0;
                dynamic desktop = shell.Windows().FindWindowSW(Desktop, ref none, DesktopWindow, ref window, NeedDispatch);
                desktop.Document.Application.ShellExecute(address);
            }
            catch (Exception e) { Say("The page could not be opened: " + e.Message, true); }
        }

        async Task BuildSuggestions()
        {
            var now = await Run(hw.ReadSuggestions);
            if (now == null) return;
            Heading("Windows' tips, promoted apps and offers");
            AddSwitch("suggestions in Windows", now == true, () => hw.ReadSuggestions() == true, hw.SetSuggestions, "Off", "Shown");
            Note("In Start, Settings, File Explorer and notifications. Some of it changes at the next sign-in.");
        }

        readonly Dictionary<SoftwareGroup, Action<SoftwareState>> softwareRows = new Dictionary<SoftwareGroup, Action<SoftwareState>>();

        async Task BuildSoftware()
        {
            foreach (var each in SoftwareGroup.All)
            {
                var g = each;
                var now = await Run(() => hw.ReadSoftware(g));
                if (now == null) continue;
                Heading(g.Title);
                var caption = AddLabel("", theme.Muted);
                ChoiceRow<bool> row = null;
                softwareRows[g] = d =>
                {
                    if (d == null) { caption.Text = "Not installed."; return; }
                    string size = d.Megabytes >= 1000 ? (d.Megabytes / 1000.0).ToString("0.0") + " GB" : d.Megabytes + " MB";
                    caption.Text = d.Programs == 0 ? "Not running, so it uses no memory." : d.Programs + (d.Programs == 1 ? " program" : " programs") + ", about " + size + " of memory" + (d.Paused ? ". Click Paused again to end them." : ".");
                    row.Select(d.Paused);
                };
                row = AddRow(new[] { Choice(false, "Running"), Choice(true, "Paused") }, pause =>
                {
                    if (pause && MessageBox.Show(this, g.Warning, "XPS Control", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                    Apply(pause ? "Pausing " + g.Name : "Restoring " + g.Name, () => { if (pause) hw.PauseSoftware(g); else hw.RestoreSoftware(g); }, RefreshSoftware,
                        pause ? "Paused: " + g.Name + "." : g.Name + " can run again. Some of it starts at the next sign-in.");
                });
                softwareRows[g](now);
            }
        }

        async Task RefreshSoftware()
        {
            foreach (var row in softwareRows) { var g = row.Key; row.Value(await Run(() => hw.ReadSoftware(g))); }
            Fit();
        }

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);

        /// <summary>Ctrl+Alt and a letter, once the owner has turned it on.</summary>
        class Hotkey { public int Id; public string Option, Label; public Keys Key; public Action Do; }
        List<Hotkey> hotkeys = new List<Hotkey>();

        /// <summary>Windows only accepts this from the window's own thread.</summary>
        void Listen(Hotkey h, bool on)
        {
            const uint Alt = 1, Ctrl = 2, NoRepeat = 0x4000;
            UnregisterHotKey(Handle, h.Id);
            if (on && !RegisterHotKey(Handle, h.Id, Alt | Ctrl | NoRepeat, (uint)h.Key)) throw new HardwareException("Another program already uses Ctrl+Alt+" + h.Key + ".");
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x312) { int id = m.WParam.ToInt32(); foreach (var h in hotkeys.Where(h => h.Id == id)) h.Do(); } // WM_HOTKEY
            base.WndProc(ref m);
        }

        /// <summary>A change from the keyboard, announced on screen because the window may be hidden.</summary>
        async void FromKeyboard(Func<KeyValuePair<string, string>> change, Func<Task> refresh)
        {
            KeyValuePair<string, string> said;
            try { said = await Run(change); await refresh(); } catch (Exception e) { said = Choice("XPS Control", e.Message); }
            popup.Say(said.Key, said.Value);
        }

        void NextRate()
        {
            FromKeyboard(() =>
            {
                var s = hw.ReadRefresh();
                if (s == null) throw new HardwareException("The screen has only one refresh rate.");
                int everyday = RefreshRules.Everyday(s.Rates), hz = s.Current == s.Rates.Max() ? everyday : s.Rates.Max();
                hw.SetRefresh(hz);
                return Choice(hz + " Hz", "Screen refresh rate");
            }, RefreshModes);
        }

        void SwitchMicrophone()
        {
            FromKeyboard(() =>
            {
                var s = hw.ReadSound();
                if (s == null || s.Microphone == null) throw new HardwareException("Windows found no microphone.");
                bool mute = !s.MicrophoneMuted;
                hw.SetMute(true, mute);
                return Choice(mute ? "Microphone off" : "Microphone on", mute ? "Nobody can hear you" : "Others can hear you");
            }, RefreshSound);
        }

        async Task BuildApp()
        {
            bool auto = await Run(hw.ReadAutostart);
            Heading("This app");
            Note("You have version " + App.Version + ". Looking for a newer one goes online to GitHub, only when you click, and installs nothing.").Margin = new Padding(0, 0, 0, S(4));
            AddRow(new[] { Choice(true, "Look for a newer version") }, v => CheckRelease());
            releaseList = Column(Padding.Empty);
            into.Controls.Add(releaseList);
            Heading("Start with Windows");
            Note("Installs this version in Program Files and starts it in the tray. After an update, click On again.").Margin = new Padding(0, 0, 0, S(4));
            AddSwitch("starting with Windows", auto, hw.ReadAutostart, hw.SetAutostart);
            Heading("When you click somewhere else");
            stayOpen = KeepOpen || await Run(() => hw.GetOption("Stay open")) != null;
            AddSwitch("staying open", stayOpen, () => hw.GetOption("Stay open") != null, on =>
            {
                hw.SetOption("Stay open", on ? "1" : null);
                BeginInvoke((Action)(() => stayOpen = KeepOpen || on));
            }, "Close to the tray", "Stay open");
            Note("Closed, the app reads nothing. The live graphs only run while the window is open.");
            Heading("Keyboard shortcuts");
            hotkeys = new List<Hotkey>
            {
                new Hotkey { Id = 1, Option = "Shortcut", Label = "Next mode: Ctrl+Alt+P", Key = Keys.P, Do = () => SwitchFromOutside(() => Profile.After(Profile.Match(Profile.Read(hw)))) },
                new Hotkey { Id = 2, Option = "Shortcut rate", Label = "Refresh rate: Ctrl+Alt+R", Key = Keys.R, Do = NextRate },
                new Hotkey { Id = 3, Option = "Shortcut microphone", Label = "Microphone on or off: Ctrl+Alt+M", Key = Keys.M, Do = SwitchMicrophone },
                new Hotkey { Id = 4, Option = "Shortcut window", Label = "Open or hide this window: Ctrl+Alt+X", Key = Keys.X, Do = () => { if (Visible) Hide(); else Open(); } }
            };
            var problems = new List<string>();
            foreach (var each in hotkeys)
            {
                var h = each; ChoiceRow<bool> row = null;
                row = AddToggle(h.Label, on => { Invoke((Action)(() => Listen(h, on))); hw.SetOption(h.Option, on ? "1" : null); }, async () => row.Select(await Run(() => hw.GetOption(h.Option)) != null));
                bool now = await Run(() => hw.GetOption(h.Option)) != null;
                row.Select(now);
                if (now) try { Listen(h, true); } catch (HardwareException e) { problems.Add(e.Message); }
            }
            if (problems.Count > 0) throw new HardwareException(string.Join(" ", problems));
        }

        /// <summary>Things this app leaves to the BIOS and to Windows, one click away.</summary>
        void BuildShortcuts()
        {
            Heading("Shortcuts");
            AddRow(new[] { Choice(true, "BIOS menu…"), Choice(false, "Copy report") }, bios => { if (bios) AskForBios(); else CopyReport(); }).Panel.Margin = new Padding(0, 0, 0, S(4));
            AddRow(new[] { Choice("ms-settings:windowsupdate", "Windows updates"), Choice("ms-settings:appsfeatures", "Uninstall apps") }, OpenWindows);
        }

        void AskForBios()
        {
            if (MessageBox.Show(this, "Restart into the BIOS menu now?\n\nSave your work first. Changes you make in that menu can stop Windows from starting, so only touch settings you know. A charge limit is usually called Battery Charge Configuration.",
                "XPS Control", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                Apply("Restarting into the BIOS menu", hw.RestartToBios, () => Task.FromResult(0), "Restarting into the BIOS menu.");
        }

        async void CopyReport()
        {
            Say("Writing the report…", false);
            try { Clipboard.SetText(await Run(hw.Report)); Say("Report copied. It has no serial numbers.", false); }
            catch (Exception e) { Say(e.Message, true); }
        }

        /// <summary>Opens a page of Windows Settings, or a Windows tool, which is always taken from System32.</summary>
        void OpenWindows(string target)
        {
            if (!target.StartsWith("ms-settings:")) target = System.IO.Path.Combine(Environment.SystemDirectory, target);
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); }
            catch (Exception e) { Say(e.Message, true); }
        }

        /// <summary>Previews while moving; applies once the mouse is released or the keys have been still for a moment.</summary>
        TrackBar AddSlider(string name, int min, int max, Action<int> preview, Action<int> apply, int wait = 700)
        {
            var t = MakeSlider(name, min, max, preview, apply, wait);
            into.Controls.Add(t);
            return t;
        }

        TrackBar MakeSlider(string name, int min, int max, Action<int> preview, Action<int> apply, int wait)
        {
            var t = new TrackBar { AccessibleName = name, Minimum = min, Maximum = max, LargeChange = 5, SmallChange = 1, TickStyle = TickStyle.None, AutoSize = false, Width = RowWidth, Height = S(28), Margin = Padding.Empty, BackColor = theme.Back };
            var settle = new System.Windows.Forms.Timer { Interval = wait };
            // Scroll can also fire when the program moves the slider, so it only updates the caption.
            // A change needs real input: a released mouse button or a slider key. The wheel scrolls the page instead.
            Action settleSoon = () => { settle.Stop(); settle.Start(); };
            var keys = new[] { Keys.Left, Keys.Right, Keys.Up, Keys.Down, Keys.PageUp, Keys.PageDown, Keys.Home, Keys.End };
            t.Scroll += (s, e) => preview(t.Value);
            t.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) settleSoon(); };
            t.KeyUp += (s, e) => { if (keys.Contains(e.KeyCode)) settleSoon(); };
            t.MouseWheel += (s, e) =>
            {
                ((HandledMouseEventArgs)e).Handled = true;
                view.AutoScrollPosition = new Point(0, Math.Max(0, -view.AutoScrollPosition.Y - e.Delta));
            };
            settle.Tick += (s, e) => { if (Control.MouseButtons != MouseButtons.None) return; settle.Stop(); preview(t.Value); apply(t.Value); };
            return t;
        }

        /// <summary>A caption with its percentage on the left and a slider on the right.</summary>
        class SliderLine
        {
            public string Name; public Label Caption; public TrackBar Bar;
            public void Preview(int v) { Caption.Text = Name + " " + v + "%"; }
            public void Show(int v, bool usable = true) { Bar.Value = Math.Max(Bar.Minimum, Math.Min(Bar.Maximum, v)); Preview(v); Bar.Enabled = usable; }
        }

        SliderLine AddSliderLine(string name, int min, int max, Action<int> apply)
        {
            var line = new SliderLine { Name = name, Caption = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty, UseMnemonic = false } };
            line.Bar = MakeSlider(name, min, max, line.Preview, apply, 300);
            line.Bar.Dock = DockStyle.Fill;
            var row = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Width = RowWidth + S(4), Height = S(28), Margin = new Padding(0, S(2), 0, S(2)) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38)); row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62));
            row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            row.Controls.Add(line.Caption); row.Controls.Add(line.Bar);
            into.Controls.Add(row);
            return line;
        }

        void Fit()
        {
            var a = Screen.PrimaryScreen.WorkingArea;
            var want = column.PreferredSize;
            int around = body.PreferredSize.Height - view.Height, room = a.Height - S(60) - around; // title bar and margins
            bool tall = want.Height > room;
            var size = new Size(RowWidth + S(4) + (tall ? SystemInformation.VerticalScrollBarWidth : 0), Math.Min(want.Height, room));
            if (view.Size != size) view.Size = size;
            ClientSize = body.PreferredSize;
            Location = new Point(a.Right - Width - S(10), a.Bottom - Height - S(10));
        }

        async void Open()
        {
            Show(); Fit(); Activate();
            await Poll();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
            SystemEvents.PowerModeChanged -= PowerChanged;
            foreach (var h in hotkeys) UnregisterHotKey(Handle, h.Id);
            if (front != null) front.Dispose();
            alertTimer.Stop(); timer.Stop(); menuTimer.Stop(); popup.Dispose(); tray.Visible = false; tray.Dispose();
            base.OnFormClosing(e);
        }

        static Icon MakeIcon()
        {
            using (var bmp = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(bmp))
                using (var pen = new Pen(Theme.Dark.Accent, 4) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.DrawArc(pen, 4, 5, 24, 24, 150, 240);
                    g.DrawLine(pen, 16, 17, 22, 11);
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }
    }

    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Contains("--self-test")) return SelfTest.Run();
            bool demo = args.Contains("--demo");
            bool first;
            using (var one = new Mutex(true, demo ? "XpsControl.Demo" : "XpsControl.SingleInstance", out first))
            {
                if (!first) { MessageBox.Show("XPS Control is already running. Look for it in the tray.", "XPS Control"); return 1; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string s = args.FirstOrDefault(a => a.StartsWith("--scale="));
                float? scale = s == null ? (float?)null : float.Parse(s.Substring(8), CultureInfo.InvariantCulture);
                Application.Run(new MainForm(demo ? new DemoHardware(args.Contains("--locked")) : (IHardware)new DellHardware(), scale, args.Contains("--tray")) { KeepOpen = args.Contains("--stay") });
                return 0;
            }
        }
    }
}
