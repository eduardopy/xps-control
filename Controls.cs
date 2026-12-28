using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace XpsControl
{
    class Theme
    {
        public Color Back, Rail, Card, Control, Line, Text, Muted, Accent, OnAccent, Error;
        public static readonly Theme Dark = new Theme { Back = C(0x1C1C1E), Rail = C(0x161618), Card = C(0x29292C), Control = C(0x3A3A3F), Line = C(0x37373B), Text = C(0xF2F2F2), Muted = C(0xA8A8AE), Accent = C(0x4C9FFF), OnAccent = C(0x071A30), Error = C(0xFF8A80) };
        public static readonly Theme Light = new Theme { Back = C(0xF3F3F5), Rail = C(0xE9E9ED), Card = C(0xFFFFFF), Control = C(0xE6E6EA), Line = C(0xE8E8EC), Text = C(0x1B1B1D), Muted = C(0x5C5C63), Accent = C(0x0A5FC4), OnAccent = Color.White, Error = C(0xB3261E) };
        static Color C(int rgb) { return Color.FromArgb(255, Color.FromArgb(rgb)); }
        public static Theme FromWindows()
        {
            object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0);
            return v is int && (int)v == 1 ? Light : Dark;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var p = new GraphicsPath();
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    /// <summary>Characters of the icon font that Windows includes.</summary>
    static class Glyph
    {
        public const string Home = "\uE80F", Battery = "\uE945", Display = "\uE7F4", Devices = "\uE767", Apps = "\uE71D", Settings = "\uE713", Down = "\uE70D", Next = "\uE76C", Outside = "\uE8A7", Info = "\uE946", Check = "\uE73E", Copy = "\uE8C8";
    }

    /// <summary>What all controls share: colors, sizes, fonts and the tooltips.</summary>
    class Kit
    {
        public const TextFormatFlags Plain = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding, OneLine = Plain | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis, Middle = OneLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        public readonly Theme Theme; public readonly float Scale;
        public readonly Font Text, Small, Strong, Title, Value, Icons, SmallIcons;
        public Action Changed = () => { }; // something may need another height
        readonly ToolTip tips;

        public Kit(Theme theme, float scale)
        {
            Theme = theme; Scale = scale;
            Text = Face("Segoe UI", 13); Small = Face("Segoe UI", 12); Strong = Face("Segoe UI Semibold", 13); Title = Face("Segoe UI Semibold", 18); Value = Face("Segoe UI Semibold", 15);
            string icons = Exists("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets"; // Windows 11, Windows 10
            Icons = Face(icons, 18); SmallIcons = Face(icons, 11);
            tips = new ToolTip { AutoPopDelay = 30000, InitialDelay = 400, ReshowDelay = 100, OwnerDraw = true };
            tips.Popup += (s, e) => { var size = Measure(tips.GetToolTip(e.AssociatedControl), Small, S(300)); e.ToolTipSize = new Size(size.Width + S(20), size.Height + S(16)); };
            tips.Draw += (s, e) =>
            {
                e.Graphics.Clear(Theme.Control);
                using (var pen = new Pen(Theme.Muted)) e.Graphics.DrawRectangle(pen, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
                TextRenderer.DrawText(e.Graphics, e.ToolTipText, Small, new Rectangle(S(10), S(8), e.Bounds.Width - S(18), e.Bounds.Height - S(12)), Theme.Text, Plain | TextFormatFlags.WordBreak);
            };
        }

        Font Face(string family, int px) { return new Font(family, S(px), GraphicsUnit.Pixel); }
        static bool Exists(string family) { using (var f = new Font(family, 10)) return f.Name == family; }

        public int S(int px) { return (int)Math.Round(px * Scale); }
        public static Size Measure(string text, Font font, int width) { return string.IsNullOrEmpty(text) ? Size.Empty : TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), Plain | TextFormatFlags.WordBreak); }
        public static int Wide(string text, Font font) { return TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), Plain | TextFormatFlags.SingleLine).Width; }

        public void Tip(Control c, string text) { tips.SetToolTip(c, text ?? ""); }
        /// <summary>For touch, which has no hovering.</summary>
        public void ShowTip(Control c, Point at) { tips.Show(tips.GetToolTip(c), c, at, 8000); }

        public static void Fill(Graphics g, RectangleF r, float radius, Color color)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(r, radius)) using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
        }

        public void Ring(Graphics g, Control c, float radius)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = Math.Max(1, 1.5f * Scale);
            using (var path = Theme.Round(new RectangleF(w / 2, w / 2, c.Width - w - 0.5f, c.Height - w - 0.5f), radius)) using (var pen = new Pen(Theme.Text, w)) g.DrawPath(pen, path);
        }

        public ContextMenuStrip Menu()
        {
            var m = new ContextMenuStrip();
            Dress(m);
            return m;
        }

        public void Dress(ContextMenuStrip m) { m.Renderer = new MenuLook(this); m.Font = Text; m.ForeColor = Theme.Text; m.BackColor = Theme.Card; }
    }

    /// <summary>Menus in the same colors as the window.</summary>
    class MenuLook : ToolStripProfessionalRenderer
    {
        class Colors : ProfessionalColorTable
        {
            readonly Theme t;
            public Colors(Theme t) { this.t = t; UseSystemColors = false; }
            public override Color ToolStripDropDownBackground { get { return t.Card; } }
            public override Color ImageMarginGradientBegin { get { return t.Card; } }
            public override Color ImageMarginGradientMiddle { get { return t.Card; } }
            public override Color ImageMarginGradientEnd { get { return t.Card; } }
            public override Color MenuBorder { get { return t.Control; } }
            public override Color MenuItemBorder { get { return t.Control; } }
            public override Color MenuItemSelected { get { return t.Control; } }
            public override Color SeparatorDark { get { return t.Control; } }
            public override Color SeparatorLight { get { return t.Card; } }
        }

        readonly Kit kit;
        public MenuLook(Kit kit) : base(new Colors(kit.Theme)) { this.kit = kit; RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = e.Item.Enabled ? kit.Theme.Text : kit.Theme.Muted; base.OnRenderItemText(e); }
        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = kit.Theme.Text; base.OnRenderArrow(e); }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, Glyph.Check, kit.SmallIcons, new Rectangle(e.ImageRectangle.X, 0, e.ImageRectangle.Width, e.Item.Height), kit.Theme.Accent, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoClipping);
        }
    }

    // ---- Layout: blocks below each other, each as high as its content needs ----

    interface IBlock { int HeightFor(int width); }
    /// <summary>A block with a thin line above it, unless it is the first in its card.</summary>
    interface ILined { bool Line { set; } }

    class Stack : Panel, IBlock
    {
        protected readonly Kit Kit;
        readonly HashSet<Control> gone = new HashSet<Control>(); // Visible would also be false on a page that is not showing

        public Stack(Kit kit) { Kit = kit; DoubleBuffered = true; Margin = Padding.Empty; BackColor = kit.Theme.Back; Size = Size.Empty; }

        public void Show(Control c, bool on) { c.Visible = on; if (on) gone.Remove(c); else gone.Add(c); }

        protected IEnumerable<Control> Parts { get { return Controls.Cast<Control>().Where(c => !gone.Contains(c)); } }
        protected static int High(Control c, int width) { var b = c as IBlock; return b == null ? c.Height : b.HeightFor(width - c.Margin.Horizontal); }

        /// <summary>0 without content, so that an empty card or list leaves no trace.</summary>
        public virtual int HeightFor(int width)
        {
            int inner = width - Padding.Horizontal, sum = 0;
            foreach (var c in Parts) { int h = High(c, inner); if (h > 0) sum += h + c.Margin.Vertical; }
            return sum == 0 ? 0 : sum + Padding.Vertical;
        }

        /// <summary>First says whether nothing in the card comes before this.</summary>
        public virtual void Arrange(bool first = true)
        {
            int inner = Width - Padding.Horizontal, y = Padding.Top;
            foreach (var c in Parts.ToList())
            {
                int h = High(c, inner);
                if (h == 0) { c.SetBounds(Padding.Left, y, 0, 0); continue; }
                var lined = c as ILined;
                if (lined != null) lined.Line = !first;
                c.SetBounds(Padding.Left + c.Margin.Left, y + c.Margin.Top, inner - c.Margin.Horizontal, h);
                var stack = c as Stack;
                if (stack != null) stack.Arrange(first || stack is Card);
                y += h + c.Margin.Vertical; first = false;
            }
        }
    }

    /// <summary>A group of settings on a rounded background.</summary>
    class Card : Stack
    {
        public Card(Kit kit) : base(kit) { BackColor = kit.Theme.Card; Padding = new Padding(kit.S(2), kit.S(4), kit.S(2), kit.S(4)); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Kit.Theme.Back);
            Kit.Fill(e.Graphics, new RectangleF(0, 0, Width - 0.5f, Height - 0.5f), Kit.S(8), Kit.Theme.Card);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
    }

    /// <summary>Equal boxes next to each other, in as many lines as needed.</summary>
    class Boxes : Stack
    {
        readonly int across, high;
        public Boxes(Kit kit, int across, int high) : base(kit) { this.across = across; this.high = high; }
        int Lines { get { return (Parts.Count() + across - 1) / across; } }
        public override int HeightFor(int width) { return Lines == 0 ? 0 : Lines * high + (Lines - 1) * Kit.S(6); }
        public override void Arrange(bool first = true)
        {
            int gap = Kit.S(6), i = 0; float wide = (Width - gap * (across - 1)) / (float)across;
            foreach (var c in Parts.ToList())
            {
                int x = (int)Math.Round(i % across * (wide + gap));
                c.SetBounds(x, i / across * (high + gap), (int)Math.Round(i % across * (wide + gap) + wide) - x, high);
                i++;
            }
        }
    }

    // ---- What goes into the blocks ----

    abstract class Drawn : Control
    {
        protected readonly Kit Kit;
        protected Drawn(Kit kit)
        {
            Kit = kit; TabStop = false; Margin = Padding.Empty; Size = Size.Empty; Font = kit.Text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
        }
        protected Color Under { get { return Parent == null ? Kit.Theme.Back : Parent.BackColor; } }
    }

    /// <summary>Text that wraps. Takes no room while it is empty.</summary>
    class Words : Drawn, IBlock
    {
        Color color; readonly TextFormatFlags flags;
        public Words(Kit kit, string text, Font font, Color color, TextFormatFlags flags = Kit.Plain | TextFormatFlags.WordBreak) : base(kit) { this.color = color; this.flags = flags; Font = font; Text = text; AccessibleRole = AccessibleRole.StaticText; }
        public int HeightFor(int width) { return Kit.Measure(Text, Font, width).Height; }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); if (Parent is Stack) Kit.Changed(); }
        protected override void OnPaint(PaintEventArgs e) { e.Graphics.Clear(Under); TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, color, flags); }
    }

    /// <summary>One setting: its name on the left, its control on the right. Hovering shows the explanation.</summary>
    class Row : Drawn, IBlock, ILined
    {
        readonly Control box; string sub = "", hint; bool line;

        public Row(Kit kit, string title, Control box, string hint = null) : base(kit)
        {
            this.box = box; Text = title; Hint = hint; AccessibleRole = AccessibleRole.Grouping;
            if (box != null) { box.AccessibleName = title; Controls.Add(box); }
        }

        /// <summary>A second, quieter line for what the laptop reports.</summary>
        public string Sub { get { return sub; } set { if (sub == value) return; sub = value ?? ""; if (box != null) box.AccessibleDescription = (hint + " " + sub).Trim(); Invalidate(); Kit.Changed(); } }
        public string Hint { set { if (hint == value && value != null) return; hint = value ?? ""; Kit.Tip(this, hint); if (box != null) box.AccessibleDescription = (hint + " " + sub).Trim(); Invalidate(); } }
        public bool Line { set { if (line != value) { line = value; Invalidate(); } } }
        public Control Box { get { return box; } }

        int Pad { get { return Kit.S(10); } }
        int Room(int width) { return width - 2 * Pad - (box == null ? 0 : box.Width + Kit.S(10)) - (hint == "" ? 0 : Kit.S(20)); }

        public int HeightFor(int width)
        {
            int room = Room(width), text = Kit.Measure(Text, Font, room).Height + (sub == "" ? 0 : Kit.S(1) + Kit.Measure(sub, Kit.Small, room).Height);
            return Math.Max(Kit.S(42), Math.Max(text + Kit.S(18), box == null ? 0 : box.Height + Kit.S(10)));
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (box != null) box.Location = new Point(Width - Pad - box.Width, (Height - box.Height + 1) / 2); }

        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); if (hint != "" && e.X < Width - Pad - (box == null ? 0 : box.Width)) Kit.ShowTip(this, new Point(Pad, Height)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; int room = Room(Width);
            g.Clear(Under);
            if (line) using (var pen = new Pen(Kit.Theme.Line, Math.Max(1, (int)Kit.Scale))) g.DrawLine(pen, Pad, 0, Width - Pad, 0);
            var title = Kit.Measure(Text, Font, room); var more = Kit.Measure(sub, Kit.Small, room);
            int y = (Height - title.Height - (sub == "" ? 0 : more.Height + Kit.S(1))) / 2;
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Pad, y, room, title.Height), Kit.Theme.Text, Kit.Plain | TextFormatFlags.WordBreak);
            if (hint != "") TextRenderer.DrawText(g, Glyph.Info, Kit.SmallIcons, new Rectangle(Pad + title.Width + Kit.S(3), y + Kit.S(1), Kit.S(16), title.Height), Kit.Theme.Muted, Kit.OneLine | TextFormatFlags.VerticalCenter);
            if (sub != "") TextRenderer.DrawText(g, sub, Kit.Small, new Rectangle(Pad, y + title.Height + Kit.S(1), room, more.Height), Kit.Theme.Muted, Kit.Plain | TextFormatFlags.WordBreak);
        }
    }

    // ---- Controls ----

    /// <summary>A control that shows one of several values. It calls back only when the owner picks one.</summary>
    interface IPick<T> { void Put(T value, bool known = true); }

    /// <summary>The base of everything that is pressed. To the keyboard and to screen readers it is still a normal button.</summary>
    abstract class Pressable : Button
    {
        protected readonly Kit Kit; protected bool Over, Down;
        protected Pressable(Kit kit)
        {
            Kit = kit; Font = kit.Text; Margin = Padding.Empty; Size = Size.Empty; UseMnemonic = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
        protected override void OnMouseEnter(EventArgs e) { Over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Over = Down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected Color Under { get { return Parent == null ? Kit.Theme.Back : Parent.BackColor; } }
        protected Color Shade(Color c) { return Down ? Mix(c, Kit.Theme.Text, 0.18f) : Over ? Mix(c, Kit.Theme.Text, 0.09f) : c; }
        static Color Mix(Color a, Color b, float part) { return Color.FromArgb((int)(a.R + (b.R - a.R) * part), (int)(a.G + (b.G - a.G) * part), (int)(a.B + (b.B - a.B) * part)); }
        protected Color Ink { get { return Enabled ? Kit.Theme.Text : Kit.Theme.Muted; } }
        protected bool ShowsFocus { get { return Focused && ShowFocusCues; } }
    }

    /// <summary>A button that does something once.</summary>
    class PushButton : Pressable
    {
        public PushButton(Kit kit, string text, Action press) : base(kit) { Text = text; Size = new Size(Kit.Wide(text, Font) + kit.S(24), kit.S(28)); Click += (s, e) => press(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Under);
            Kit.Fill(e.Graphics, new RectangleF(0, 0, Width - 0.5f, Height - 0.5f), Kit.S(6), Shade(Kit.Theme.Control));
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Ink, Kit.Middle);
            if (ShowsFocus) Kit.Ring(e.Graphics, this, Kit.S(6));
        }
    }

    /// <summary>A whole row that can be clicked, for what opens somewhere else.</summary>
    class LinkRow : Pressable, IBlock, ILined
    {
        readonly string glyph; bool line;
        public LinkRow(Kit kit, string text, string glyph, Action press) : base(kit) { Text = text; this.glyph = glyph; Click += (s, e) => press(); }
        public bool Line { set { if (line != value) { line = value; Invalidate(); } } }
        public int HeightFor(int width) { return Kit.S(40); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; int pad = Kit.S(10);
            g.Clear(Under);
            if (Over || Down) Kit.Fill(g, new RectangleF(Kit.S(2), Kit.S(3), Width - Kit.S(4), Height - Kit.S(5)), Kit.S(6), Kit.Theme.Control);
            if (line) using (var pen = new Pen(Kit.Theme.Line, Math.Max(1, (int)Kit.Scale))) g.DrawLine(pen, pad, 0, Width - pad, 0);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(pad, 0, Width - 3 * pad - Kit.S(12), Height), Ink, Kit.OneLine | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, glyph, Kit.SmallIcons, new Rectangle(Width - pad - Kit.S(16), 0, Kit.S(16), Height), Kit.Theme.Muted, Kit.Middle);
            if (ShowsFocus) Kit.Ring(g, this, Kit.S(6));
        }
    }

    /// <summary>A page button: an icon with its name below.</summary>
    class NavButton : Pressable
    {
        readonly string glyph; bool lit;
        public NavButton(Kit kit, string text, string glyph, Action press) : base(kit) { Text = text; this.glyph = glyph; Click += (s, e) => press(); }
        public bool Lit { set { if (lit == value) return; lit = value; AccessibleDescription = value ? "Current page" : ""; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var t = Kit.Theme;
            g.Clear(Under);
            if (lit || Over || Down) Kit.Fill(g, new RectangleF(0, 0, Width - 0.5f, Height - 0.5f), Kit.S(6), lit ? Shade(t.Card) : t.Card);
            if (lit) Kit.Fill(g, new RectangleF(0, Height * 0.3f, Kit.S(3), Height * 0.4f), Kit.S(2), t.Accent);
            TextRenderer.DrawText(g, glyph, Kit.Icons, new Rectangle(0, Kit.S(7), Width, Kit.S(22)), lit ? t.Accent : t.Muted, Kit.Middle);
            TextRenderer.DrawText(g, Text, Kit.Small, new Rectangle(0, Kit.S(30), Width, Kit.S(17)), lit ? t.Text : t.Muted, Kit.Middle);
            if (ShowsFocus) Kit.Ring(g, this, Kit.S(6));
        }
    }

    class SegmentButton : Pressable
    {
        bool lit;
        public SegmentButton(Kit kit, string text) : base(kit) { Text = text; }
        /// <summary>Whether this is the current setting.</summary>
        public bool Lit { get { return lit; } set { if (lit == value) return; lit = value; AccessibleDescription = value ? "Current setting" : ""; Invalidate(); } }
        protected override void OnPaint(PaintEventArgs e)
        {
            var t = Kit.Theme;
            e.Graphics.Clear(t.Control);
            if (lit || Over || Down) Kit.Fill(e.Graphics, new RectangleF(0, 0, Width - 0.5f, Height - 0.5f), Kit.S(5), lit ? Enabled ? Shade(t.Accent) : t.Muted : Shade(t.Control));
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, lit ? t.OnAccent : Ink, Kit.Middle);
            if (ShowsFocus) Kit.Ring(e.Graphics, this, Kit.S(5));
        }
    }

    /// <summary>A few choices next to each other, of which one is the current setting.</summary>
    class Segments<T> : Panel, IPick<T>, IBlock
    {
        readonly Kit kit; readonly bool stretch; readonly int high;
        readonly List<KeyValuePair<T, SegmentButton>> buttons = new List<KeyValuePair<T, SegmentButton>>();

        /// <summary>Stretched, the choices share the whole width; otherwise each is as wide as its text.</summary>
        public Segments(Kit kit, string name, IEnumerable<KeyValuePair<T, string>> choices, Action<T> pick, bool stretch)
        {
            this.kit = kit; this.stretch = stretch; high = kit.S(stretch ? 36 : 28);
            DoubleBuffered = true; Margin = Padding.Empty; BackColor = kit.Theme.Control;
            foreach (var each in choices)
            {
                var c = each; var b = new SegmentButton(kit, c.Value) { AccessibleName = name + ": " + c.Value };
                b.Click += (s, e) => pick(c.Key);
                buttons.Add(new KeyValuePair<T, SegmentButton>(c.Key, b)); Controls.Add(b);
            }
            Size = new Size(Natural(kit, choices.Select(c => c.Value)), high);
        }

        public static int Natural(Kit kit, IEnumerable<string> texts) { return texts.Sum(t => Kit.Wide(t, kit.Text) + kit.S(18)) + kit.S(4); }
        public int HeightFor(int width) { return high; }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e); Invalidate();
            if (kit == null || buttons.Count == 0) return;
            int edge = kit.S(2), x = edge; float share = (Width - 2f * edge) / buttons.Count;
            for (int i = 0; i < buttons.Count; i++)
            {
                int next = stretch ? edge + (int)Math.Round(share * (i + 1)) : x + Kit.Wide(buttons[i].Value.Text, kit.Text) + kit.S(18);
                buttons[i].Value.SetBounds(x, edge, next - x, Height - 2 * edge);
                x = next;
            }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? kit.Theme.Card : Parent is Row ? kit.Theme.Card : Parent.BackColor);
            Kit.Fill(e.Graphics, new RectangleF(0, 0, Width - 0.5f, Height - 0.5f), kit.S(7), kit.Theme.Control);
        }

        public void Put(T value, bool known = true) { foreach (var b in buttons) b.Value.Lit = known && EqualityComparer<T>.Default.Equals(b.Key, value); }
    }

    /// <summary>The current setting on a button that opens a menu with the others.</summary>
    class Picker<T> : Pressable, IPick<T>
    {
        readonly List<KeyValuePair<T, string>> choices; readonly Action<T> pick; T now; bool known;

        public Picker(Kit kit, IEnumerable<KeyValuePair<T, string>> choices, Action<T> pick) : base(kit)
        {
            this.choices = choices.ToList(); this.pick = pick; Text = "\u2013";
            Size = new Size(Math.Max(kit.S(84), this.choices.Max(c => Kit.Wide(c.Value, Font)) + kit.S(38)), kit.S(28));
            Click += (s, e) => Open();
        }

        public void Put(T value, bool isKnown = true)
        {
            now = value; known = isKnown && choices.Any(c => Same(c.Key));
            Text = known ? choices.First(c => Same(c.Key)).Value : "\u2013";
            Invalidate();
        }

        bool Same(T other) { return EqualityComparer<T>.Default.Equals(other, now); }

        public ContextMenuStrip Open()
        {
            var menu = Kit.Menu();
            foreach (var each in choices)
            {
                var c = each;
                menu.Items.Add(new ToolStripMenuItem(c.Value, null, (s, e) => pick(c.Key)) { Checked = known && Same(c.Key) });
            }
            menu.Closed += (s, e) => { if (IsHandleCreated) BeginInvoke((Action)menu.Dispose); }; // after the click has been handled
            menu.Show(this, new Point(Width, Height + Kit.S(2)), ToolStripDropDownDirection.BelowLeft);
            return menu;
        }

        protected override bool IsInputKey(Keys k) { return k == Keys.Down || k == Keys.Up || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up) { e.Handled = true; Open(); } else base.OnKeyDown(e); }
        protected override AccessibleObject CreateAccessibilityInstance() { return new Spoken(this); }

        /// <summary>Says the setting as well as its name.</summary>
        class Spoken : ButtonBaseAccessibleObject
        {
            readonly Picker<T> owner;
            public Spoken(Picker<T> owner) : base(owner) { this.owner = owner; }
            public override string Name { get { return owner.AccessibleName + ": " + owner.Text; } }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Under);
            Kit.Fill(g, new RectangleF(0, 0, Width - 0.5f, Height - 0.5f), Kit.S(6), Shade(Kit.Theme.Control));
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Kit.S(10), 0, Width - Kit.S(34), Height), Ink, Kit.OneLine | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Glyph.Down, Kit.SmallIcons, new Rectangle(Width - Kit.S(24), 0, Kit.S(16), Height), Kit.Theme.Muted, Kit.Middle);
            if (ShowsFocus) Kit.Ring(g, this, Kit.S(6));
        }
    }

    /// <summary>On or off. To screen readers it is a check box.</summary>
    class Switch : CheckBox, IPick<bool>
    {
        readonly Kit kit; bool over;

        public Switch(Kit kit, Action<bool> set)
        {
            this.kit = kit; AutoCheck = false; Margin = Padding.Empty; Size = new Size(kit.S(40), kit.S(22));
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Click += (s, e) => { Checked = !Checked; set(Checked); }; // moves at once; what the laptop answers then has the last word
        }

        public void Put(bool value, bool known = true) { Checked = known && value; Enabled = known; Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var t = kit.Theme; float gap = kit.S(over ? 3 : 4), high = Height - 0.5f, wide = Width - 0.5f, knob = high - 2 * gap;
            g.Clear(Parent == null ? t.Card : Parent.Parent == null ? t.Card : Parent.Parent.BackColor);
            Kit.Fill(g, new RectangleF(0, 0, wide, high), high / 2, Checked ? t.Accent : t.Control);
            Kit.Fill(g, new RectangleF(Checked ? wide - gap - knob : gap, gap, knob, knob), knob / 2, Checked ? t.OnAccent : t.Muted);
            if (Focused && ShowFocusCues) kit.Ring(g, this, high / 2);
        }
    }

    /// <summary>A slider with its value next to it. Shows the value while it moves, and applies it once it is let go or the keys have been still for a moment.</summary>
    class Slider : Drawn
    {
        static readonly Keys[] Steps = { Keys.Left, Keys.Right, Keys.Up, Keys.Down, Keys.PageUp, Keys.PageDown, Keys.Home, Keys.End };
        readonly int min, max; readonly string unit; readonly Action<int> apply; readonly Timer still = new Timer { Interval = 600 };
        int value; bool dragging, over;

        public Slider(Kit kit, int min, int max, string unit, Action<int> apply) : base(kit)
        {
            this.min = min; this.max = max; this.unit = unit; this.apply = apply; value = min;
            SetStyle(ControlStyles.Selectable, true); TabStop = true; Size = new Size(kit.S(210), kit.S(28)); AccessibleRole = AccessibleRole.Slider;
            still.Tick += (s, e) => { still.Stop(); apply(value); };
        }

        public int Value { get { return value; } }

        /// <summary>What the laptop reports. Waits while the owner is moving it.</summary>
        public void Put(int now, bool usable = true)
        {
            Enabled = usable;
            if (dragging || still.Enabled) return;
            value = Math.Max(min, Math.Min(max, now)); Invalidate();
        }

        public void MoveTo(int to)
        {
            to = Math.Max(min, Math.Min(max, to));
            if (to == value) return;
            value = to; Invalidate(); AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
        }

        float Knob { get { return Kit.S(16); } }
        float Track { get { return Width - Kit.S(48) - Knob; } } // the rest is for the figure
        void Follow(int x) { MoveTo(min + (int)Math.Round((x - Knob / 2) / Track * (max - min))); }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button != MouseButtons.Left) return; Focus(); still.Stop(); dragging = true; Follow(e.X); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (dragging) Follow(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (!dragging || e.Button != MouseButtons.Left) return; dragging = false; Invalidate(); apply(value); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (dragging && !Capture) { dragging = false; still.Start(); } } // something else took the mouse
        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override bool IsInputKey(Keys k) { return Steps.Contains(k) || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!Steps.Contains(e.KeyCode)) return;
            var k = e.KeyCode;
            MoveTo(k == Keys.Home ? min : k == Keys.End ? max : value + (k == Keys.Left || k == Keys.Down ? -1 : k == Keys.PageDown ? -5 : k == Keys.PageUp ? 5 : 1));
            still.Stop(); still.Start(); e.Handled = true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var t = Kit.Theme; float r = Knob / 2, y = Height / 2f, at = r + Track * (value - min) / (max - min), thick = Kit.S(4);
            g.Clear(Parent == null || Parent.Parent == null ? t.Card : Parent.Parent.BackColor);
            var ink = Enabled ? t.Accent : t.Muted;
            Kit.Fill(g, new RectangleF(0, y - thick / 2, Track + Knob, thick), thick / 2, t.Control);
            if (at > r) Kit.Fill(g, new RectangleF(0, y - thick / 2, at, thick), thick / 2, ink);
            Kit.Fill(g, new RectangleF(at - r, y - r, Knob, Knob), r, t.Control);
            float dot = Knob * (dragging ? 0.4f : over ? 0.7f : 0.56f);
            Kit.Fill(g, new RectangleF(at - dot / 2, y - dot / 2, dot, dot), dot / 2, ink);
            if (Focused && ShowFocusCues) using (var pen = new Pen(t.Text, 1.5f * Kit.Scale)) g.DrawEllipse(pen, at - r, y - r, Knob - 0.5f, Knob - 0.5f);
            TextRenderer.DrawText(g, value + unit, Font, new Rectangle(Width - Kit.S(42), 0, Kit.S(42), Height), Enabled ? t.Text : t.Muted, Kit.OneLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new Spoken(this); }
        class Spoken : ControlAccessibleObject
        {
            readonly Slider owner;
            public Spoken(Slider owner) : base(owner) { this.owner = owner; }
            public override AccessibleRole Role { get { return AccessibleRole.Slider; } }
            public override string Value { get { return owner.value + owner.unit; } set { int v; if (int.TryParse(value.Replace("%", ""), NumberStyles.Integer, CultureInfo.CurrentCulture, out v)) { owner.MoveTo(v); owner.still.Start(); } } }
        }

        protected override void Dispose(bool disposing) { if (disposing) still.Dispose(); base.Dispose(disposing); }
    }

    // ---- Figures ----

    /// <summary>One figure with its name above and a detail below.</summary>
    class Stat : Drawn
    {
        string value = "\u2013", detail = "";
        public Stat(Kit kit, string title) : base(kit) { Text = title; AccessibleRole = AccessibleRole.StaticText; }
        public void Show(string value, string detail) { this.value = value ?? "\u2013"; this.detail = detail ?? ""; AccessibleName = Text + ": " + this.value + ". " + this.detail; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; int pad = Kit.S(10), wide = Width - 2 * pad;
            g.Clear(Under);
            Kit.Fill(g, new RectangleF(0, 0, Width - 0.5f, Height - 0.5f), Kit.S(8), Kit.Theme.Card);
            TextRenderer.DrawText(g, Text, Kit.Small, new Rectangle(pad, Kit.S(8), wide, Kit.S(16)), Kit.Theme.Muted, Kit.OneLine);
            TextRenderer.DrawText(g, value, Kit.Value, new Rectangle(pad, Kit.S(25), wide, Kit.S(21)), Kit.Theme.Text, Kit.OneLine);
            TextRenderer.DrawText(g, detail, Kit.Small, new Rectangle(pad, Kit.S(47), wide, Kit.S(16)), Kit.Theme.Muted, Kit.OneLine);
        }
    }

    /// <summary>One live figure with a graph of the last two minutes. The readings are kept in memory only.</summary>
    class Tile : Drawn
    {
        const int Keep = 60;
        readonly List<double> points = new List<double>();
        string value = "\u2013"; double top;

        /// <summary>Top is the reading that fills the graph; 0 fits it to the highest one shown.</summary>
        public Tile(Kit kit, string title, double top) : base(kit) { this.top = top; Text = title; AccessibleRole = AccessibleRole.StaticText; }

        public void Add(double? reading, string text, double? newTop = null)
        {
            if (newTop != null) top = newTop.Value;
            if (reading != null) { points.Add(reading.Value); if (points.Count > Keep) points.RemoveAt(0); }
            value = reading == null ? "\u2013" : text;
            AccessibleName = Text + " " + (reading == null ? "not available" : text);
            Invalidate();
        }

        public void Restart() { points.Clear(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var t = Kit.Theme; int pad = Kit.S(10);
            g.Clear(Under);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var box = new RectangleF(0, 0, Width - 0.5f, Height - 0.5f);
            using (var path = Theme.Round(box, Kit.S(8)))
            {
                using (var brush = new SolidBrush(t.Card)) g.FillPath(brush, path);
                if (points.Count > 1)
                {
                    double high = top > 0 ? top : Math.Max(1, points.Max() * 1.2);
                    float graph = Height * 0.36f, stepX = box.Width / (Keep - 1), x0 = box.Right - stepX * (points.Count - 1);
                    var line = points.Select((p, i) => new PointF(x0 + stepX * i, box.Bottom - 1 - (float)(Math.Max(0, Math.Min(1, p / high)) * graph))).ToList();
                    var area = line.Concat(new[] { new PointF(box.Right, box.Bottom), new PointF(x0, box.Bottom) }).ToArray();
                    g.SetClip(path);
                    using (var brush = new SolidBrush(Color.FromArgb(50, t.Accent))) g.FillPolygon(brush, area);
                    using (var pen = new Pen(t.Accent, 1.5f * Kit.Scale)) g.DrawLines(pen, line.ToArray());
                    g.ResetClip();
                }
            }
            TextRenderer.DrawText(g, Text, Kit.Small, new Rectangle(pad, Kit.S(7), Width - 2 * pad, Kit.S(16)), t.Muted, Kit.OneLine);
            TextRenderer.DrawText(g, value, Kit.Value, new Rectangle(pad, Kit.S(23), Width - 2 * pad, Kit.S(21)), t.Text, Kit.OneLine);
        }
    }

    /// <summary>One line of a list with bars. Second follows First in a quieter color.</summary>
    class BarLine { public string Label, Text; public double First, Second; }

    /// <summary>A label, a thin bar and the figure itself on each line, all to the same scale.</summary>
    class Bars : Drawn, IBlock
    {
        readonly float labels, figures;
        List<BarLine> lines = new List<BarLine>();

        /// <summary>Labels and figures are the parts of the width that the two columns of text take.</summary>
        public Bars(Kit kit, float labels, float figures) : base(kit) { this.labels = labels; this.figures = figures; AccessibleRole = AccessibleRole.StaticText; }

        int Line { get { return Kit.S(24); } }
        public int HeightFor(int width) { return Line * lines.Count; }

        public void Show(IEnumerable<BarLine> now)
        {
            lines = now.ToList();
            AccessibleName = string.Join("; ", lines.Select(l => l.Label + ": " + l.Text));
            Invalidate(); Kit.Changed();
        }

        /// <summary>Square where the bar starts, rounded where it ends.</summary>
        void Bar(Graphics g, Color color, float x, float y, float width, float height, bool end)
        {
            if (width <= 0) return;
            using (var brush = new SolidBrush(color))
            {
                float r = Math.Min(height / 2, width / 2);
                if (!end || width < 3 * Kit.Scale) { g.FillRectangle(brush, x, y, Math.Max(width, Kit.Scale), height); return; }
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
            var g = e.Graphics; var t = Kit.Theme;
            g.Clear(Under);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            const TextFormatFlags Flags = Kit.OneLine | TextFormatFlags.VerticalCenter;
            int left = (int)(Width * labels), right = (int)(Width * figures), gap = Kit.S(8);
            float room = Width - left - right - gap, high = Kit.S(8), space = Kit.S(2);
            double most = lines.Count == 0 ? 0 : lines.Max(l => l.First + l.Second);
            for (int i = 0; i < lines.Count; i++)
            {
                var l = lines[i]; int y = i * Line;
                TextRenderer.DrawText(g, l.Label, Font, new Rectangle(0, y, left - gap, Line), t.Text, Flags);
                TextRenderer.DrawText(g, l.Text, Font, new Rectangle(Width - right, y, right, Line), t.Muted, Flags | TextFormatFlags.Right);
                if (most <= 0) continue;
                float first = (float)(l.First / most * (room - space)), second = (float)(l.Second / most * (room - space)), top = y + (Line - high) / 2;
                Bar(g, t.Accent, left, top, first, high, second <= 0);
                Bar(g, t.Muted, left + (first > 0 ? first + space : 0), top, second, high, true);
            }
        }
    }

    // ---- Messages ----

    /// <summary>What a click did, at the bottom of the window for a few seconds. Problems stay longer; a click takes any of them away.</summary>
    class Toast : Drawn
    {
        readonly Timer timer = new Timer(); bool error, waiting; string next;

        public Toast(Kit kit) : base(kit)
        {
            Visible = false; Cursor = Cursors.Hand; AccessibleRole = AccessibleRole.Alert;
            timer.Tick += (s, e) => { timer.Stop(); if (waiting) Put(next, false, 60000); else Hide(); };
        }

        /// <summary>Only says so if it takes long enough to be noticed.</summary>
        public void Busy(string text) { waiting = true; next = text; timer.Stop(); timer.Interval = 350; timer.Start(); }
        public void Clear() { timer.Stop(); waiting = false; Hide(); }
        public void Say(string text, bool isError) { Put(text, isError, isError ? 12000 : 2600); }

        void Put(string text, bool isError, int stay)
        {
            waiting = false; error = isError; Text = text; AccessibleName = text;
            Place(); Visible = true; BringToFront(); Invalidate();
            timer.Stop(); timer.Interval = stay; timer.Start();
            AccessibilityNotifyClients(AccessibleEvents.SystemAlert, -1);
        }

        public Rectangle Within; // the part of the window it is centered in
        void Place()
        {
            var size = Kit.Measure(Text, Font, Within.Width - Kit.S(48));
            var box = new Size(size.Width + Kit.S(32), size.Height + Kit.S(20));
            Bounds = new Rectangle(Within.X + (Within.Width - box.Width) / 2, Within.Bottom - box.Height - Kit.S(12), box.Width, box.Height);
            using (var path = Theme.Round(new RectangleF(0, 0, Width, Height), Kit.S(10))) { var old = Region; Region = new Region(path); if (old != null) old.Dispose(); }
        }

        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); timer.Stop(); waiting = false; Hide(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; var t = Kit.Theme;
            g.Clear(t.Control);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Kit.S(10))) using (var pen = new Pen(error ? t.Error : t.Muted, 1)) g.DrawPath(pen, path);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Kit.S(16), Kit.S(10), Width - Kit.S(32) + 1, Height - Kit.S(18)), error ? t.Error : t.Text, Kit.Plain | TextFormatFlags.WordBreak);
        }

        protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
    }

    /// <summary>The short message near the bottom of the screen when a mode changes. It never takes the keyboard or a click.</summary>
    class Popup : Form
    {
        readonly Kit kit; readonly Timer timer = new Timer { Interval = 1800 };
        string title = "", note = "";

        public Popup(Kit kit)
        {
            this.kit = kit;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            BackColor = kit.Theme.Card; Opacity = 0.96; Text = "XPS Control message";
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
            int width = Math.Max(Kit.Wide(title, kit.Title), Kit.Wide(note, kit.Text)) + kit.S(48);
            var a = Screen.PrimaryScreen.WorkingArea;
            Size = new Size(Math.Min(width, a.Width - 40), kit.S(76));
            Location = new Point(a.Left + (a.Width - Width) / 2, a.Bottom - Height - kit.S(60));
            using (var path = Theme.Round(new RectangleF(0, 0, Width, Height), kit.S(12))) Region = new Region(path);
            timer.Stop(); timer.Start();
            if (!Visible) Show();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            const TextFormatFlags Flags = Kit.OneLine | TextFormatFlags.HorizontalCenter;
            e.Graphics.Clear(kit.Theme.Card);
            TextRenderer.DrawText(e.Graphics, title, kit.Title, new Rectangle(0, kit.S(14), Width, kit.S(26)), kit.Theme.Text, Flags);
            TextRenderer.DrawText(e.Graphics, note, kit.Text, new Rectangle(0, kit.S(43), Width, kit.S(22)), kit.Theme.Muted, Flags);
        }
    }
}
