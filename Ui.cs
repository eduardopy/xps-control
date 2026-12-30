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
    enum Page { Home, Battery, Display, Devices, Apps, Settings }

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

    partial class MainForm : Form
    {
        readonly IHardware hw;
        readonly Kit kit;
        readonly Theme theme;
        readonly Panel rail, view; // the page buttons, and the part that scrolls
        readonly Dictionary<Page, Stack> pages = new Dictionary<Page, Stack>();
        readonly Dictionary<Page, NavButton> nav = new Dictionary<Page, NavButton>();
        readonly Dictionary<Page, string> titles = new Dictionary<Page, string>
        {
            { Page.Home, "Home" }, { Page.Battery, "Battery and sleep" }, { Page.Display, "Display" }, { Page.Devices, "Sound and devices" }, { Page.Apps, "Apps and updates" }, { Page.Settings, "Settings" }
        };
        readonly Words title, header;
        readonly Toast toast;
        readonly Popup popup;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 2000 };
        readonly System.Windows.Forms.Timer alertTimer = new System.Windows.Forms.Timer { Interval = 60000 }; // runs only if the owner turned on the alert, Quiet at low battery or the comparison of modes
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1); // one hardware call at a time
        readonly ChargeAlert alert = new ChargeAlert();
        Stack on, into; // the page being built, and where the next row goes
        Page page = Page.Home;
        bool exiting, started, ready, startHidden, polling;

        int S(int px) { return kit.S(px); }

        public MainForm(IHardware hw, float? forcedScale, bool startHidden) : this(hw, forcedScale, startHidden, null) { }

        public MainForm(IHardware hw, float? forcedScale, bool startHidden, string tool)
        {
            this.tool = tool;
            this.hw = hw; this.startHidden = startHidden;
            float scale;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = forcedScale ?? g.DpiX / 96f;
            theme = Theme.FromWindows(); kit = new Kit(theme, scale);
            Font = kit.Text; Text = "XPS Control"; BackColor = theme.Back; ForeColor = theme.Text;
            FormBorderStyle = FormBorderStyle.FixedSingle; MaximizeBox = false; MinimizeBox = false;
            ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None;
            Icon = MakeIcon();
            popup = new Popup(kit);

            rail = new Panel { BackColor = theme.Rail };
            title = new Words(kit, titles[page], kit.Title, theme.Text, Kit.OneLine | TextFormatFlags.VerticalCenter);
            header = new Words(kit, "", kit.Small, theme.Muted, Kit.OneLine | TextFormatFlags.VerticalCenter | TextFormatFlags.Right);
            view = new Panel { AutoScroll = true, BackColor = theme.Back };
            view.HandleCreated += (s, e) => { if (theme == Theme.Dark) SetWindowTheme(view.Handle, "DarkMode_Explorer", null); }; // a dark scroll bar
            toast = new Toast(kit);
            Controls.Add(toast); Controls.Add(rail); Controls.Add(title); Controls.Add(header); Controls.Add(view);
            var names = new[] { "Home", "Battery", "Display", "Devices", "Apps", "Settings" };
            var glyphs = new[] { Glyph.Home, Glyph.Battery, Glyph.Display, Glyph.Devices, Glyph.Apps, Glyph.Settings };
            foreach (Page each in Enum.GetValues(typeof(Page)))
            {
                var p = each;
                nav[p] = new NavButton(kit, names[(int)p], glyphs[(int)p], () => ShowPage(p));
                rail.Controls.Add(nav[p]);
                pages[p] = new Stack(kit) { Visible = p == Page.Home, Padding = new Padding(0, 0, 0, S(16)) };
                view.Controls.Add(pages[p]);
            }
            nav[Page.Home].Lit = true;
            kit.Changed = Fit;
            toast.Busy("Reading the laptop\u2026");

            if (tool != null)
            {
                ShowInTaskbar = true;
                rail.Visible = false;
                Text = "XPS Control — Administrator";
                exiting = true;
            }
            tray = new NotifyIcon { Icon = Icon, Text = "XPS Control", Visible = tool == null, ContextMenuStrip = kit.Menu() };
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
            VisibleChanged += (s, e) => { timer.Enabled = Visible && tool == null; foreach (var t in tiles) t.Restart(); if (!Visible && ready) Tidy(); }; // nothing is read while the window is hidden
            alertTimer.Tick += (s, e) => { CheckBattery(); Measure(); };
            Load += (s, e) => Start();
            Place();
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

        async void Start()
        {
            if (started) return;
            started = true;
            if (tool == null) await Build(); else await BuildTool();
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
            int dark = theme == Theme.Dark ? 1 : 0, bar = ColorTranslator.ToWin32(theme.Rail);
            DwmSetWindowAttribute(Handle, 20, ref dark, 4); // a title bar to match; older Windows versions just refuse
            DwmSetWindowAttribute(Handle, 35, ref bar, 4);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys key)
        {
            if (key == Keys.Escape) { if (tool == null) Hide(); else Close(); return true; }
            return base.ProcessCmdKey(ref msg, key);
        }

        // ---- The window: always the same size, with the page buttons on the left ----

        int Wide { get { return S(404); } }

        void Place()
        {
            int side = S(16), edge = Math.Max(S(18), SystemInformation.VerticalScrollBarWidth + 2), left = tool == null ? S(68) : 0; // the scroll bar fits beside the page, so nothing moves when it appears
            var a = Screen.PrimaryScreen.WorkingArea;
            ClientSize = new Size(left + side + Wide + edge, Math.Min(S(620), a.Height - S(60)));
            Location = new Point(a.Right - Width - S(10), a.Bottom - Height - S(10));
            int high = ClientSize.Height, top = S(50);
            rail.SetBounds(0, 0, left, high);
            foreach (var n in nav) n.Value.SetBounds(S(6), n.Key == Page.Settings ? high - S(60) : S(8) + (int)n.Key * S(56), S(56), S(52));
            title.SetBounds(left + side, S(10), S(170), S(32));
            header.SetBounds(left + side + S(170), S(12), Wide - S(170), S(32));
            view.SetBounds(left + side, top, Wide + edge, high - top);
            toast.Within = new Rectangle(left, 0, ClientSize.Width - left, high);
            Fit();
        }

        /// <summary>Lays out the page that is showing. The others wait until they are opened.</summary>
        void Fit()
        {
            var p = pages[page];
            var size = new Size(Wide, p.HeightFor(Wide));
            if (p.Size != size) p.Size = size;
            p.Arrange();
        }

        void ShowPage(Page next)
        {
            if (next != page)
            {
                view.SuspendLayout();
                view.AutoScrollPosition = Point.Empty;
                nav[page].Lit = false; nav[next].Lit = true;
                var old = pages[page];
                page = next;
                Fit();
                pages[next].Location = Point.Empty; pages[next].Visible = true; old.Visible = false;
                title.Text = titles[next];
                view.ResumeLayout(true);
            }
            ReadPage();
        }

        /// <summary>Reads again what the page shows, because Windows, a key or another app may have changed it.</summary>
        async void ReadPage()
        {
            if (!ready) return;
            try
            {
                if (page == Page.Home) { await Poll(); await RefreshModes(); await RefreshQuick(); }
                else if (page == Page.Battery) { await RefreshPower(); await RefreshBattery(); }
                else if (page == Page.Display) await RefreshDisplay();
                else if (page == Page.Devices) { await RefreshSound(); await RefreshDevices(); await RefreshWifi(); }
                else if (page == Page.Apps) { await RefreshSoftware(); await RefreshStartup(); }
                else await RefreshModes();
            }
            catch (Exception e) { Say(e.Message, true); }
        }

        // ---- Building blocks ----

        /// <summary>Starts a new group. The next rows go into it.</summary>
        void Group(string caption = null)
        {
            if (caption != null) on.Controls.Add(new Words(kit, caption, kit.Strong, theme.Text) { Margin = new Padding(S(2), on.Controls.Count == 0 ? S(2) : S(16), 0, S(7)) });
            into = new Card(kit) { Margin = new Padding(0, caption == null && on.Controls.Count > 0 ? S(8) : 0, 0, 0) };
            on.Controls.Add(into);
        }

        Row AddRow(string name, Control box, string hint = null) { var r = new Row(kit, name, box, hint); into.Controls.Add(r); return r; }

        Words AddNote(string text, int below = 8)
        {
            var w = new Words(kit, text, kit.Small, theme.Muted) { Margin = new Padding(S(10), S(4), S(10), S(below)) };
            into.Controls.Add(w);
            return w;
        }

        /// <summary>The main choice of a group, over its whole width.</summary>
        IPick<T> AddBig<T>(string name, IEnumerable<KeyValuePair<T, string>> choices, Action<T> pick)
        {
            var s = new Segments<T>(kit, name, choices, pick, true) { Margin = new Padding(S(8), S(6), S(8), S(6)) };
            into.Controls.Add(s);
            return s;
        }

        /// <summary>A row with a few short choices next to each other, or with a menu when they would not fit.</summary>
        IPick<T> AddChoice<T>(string name, IEnumerable<KeyValuePair<T, string>> choices, Action<T> pick, string hint = null, bool menu = false)
        {
            var all = choices.ToList();
            int room = Wide - S(4) - S(20) - S(12) - Kit.Wide(name, kit.Text) - (hint == null ? 0 : S(20));
            bool fits = !menu && all.Count <= 4 && Segments<T>.Natural(kit, all.Select(c => c.Value)) <= room;
            Control box = fits ? (Control)new Segments<T>(kit, name, all, pick, false) : new Picker<T>(kit, all, pick);
            AddRow(name, box, hint);
            return (IPick<T>)box;
        }

        Switch AddSwitch(string name, Action<bool> set, Func<Task> refresh, string hint = null)
        {
            var s = new Switch(kit, v => Apply(name, () => set(v), refresh, name + (v ? " is on." : " is off."))) { Text = name };
            AddRow(name, s, hint);
            return s;
        }

        /// <summary>A switch that is read and written on its own.</summary>
        async Task<Switch> AddOption(string name, Func<bool> read, Action<bool> set, string hint = null)
        {
            Switch s = null;
            bool now = await Run(read);
            s = AddSwitch(name, set, async () => s.Put(await Run(read)), hint);
            s.Put(now);
            return s;
        }

        Slider AddSlider(string name, int min, int max, string unit, Action<int> apply, string hint = null)
        {
            var s = new Slider(kit, min, max, unit, apply);
            AddRow(name, s, hint);
            return s;
        }

        Row AddButton(string name, string button, Action press, string hint = null)
        {
            var b = new PushButton(kit, button, press);
            var r = AddRow(name, b, hint);
            b.AccessibleName = name + ": " + button;
            return r;
        }

        void AddLink(string name, Action press, string glyph = Glyph.Outside) { into.Controls.Add(new LinkRow(kit, name, glyph, press)); }
        void AddWindows(string name, string target) { AddLink(name, () => OpenWindows(target)); }

        Stack AddList() { var s = new Stack(kit) { BackColor = into.BackColor }; into.Controls.Add(s); return s; }

        /// <summary>Replaces what a list shows.</summary>
        void Fill(Stack list, Action add)
        {
            var before = into;
            foreach (var c in list.Controls.Cast<Control>().ToList()) c.Dispose();
            into = list;
            try { add(); } finally { into = before; Fit(); }
        }

        static KeyValuePair<T, string> Choice<T>(T k, string v) { return new KeyValuePair<T, string>(k, v); }

        async Task<T> Run<T>(Func<T> work)
        {
            await gate.WaitAsync();
            try { return await Task.Run(work); } finally { gate.Release(); }
        }

        /// <summary>Applies a change, then shows what the laptop now reports, whether or not the change worked.</summary>
        async void Apply(string what, Action change, Func<Task> refresh, string done = null)
        {
            toast.Busy(what + "\u2026");
            string error = null;
            try { await Run(() => { change(); return 0; }); }
            catch (Exception e) { error = e.Message; }
            try { await refresh(); } catch (Exception e) { error = error ?? e.Message; }
            Say(error ?? done ?? what + " is set.", error != null);
        }

        /// <summary>Gives back what a big reading or the window left behind. .NET would keep it until it needs the room.</summary>
        static void Tidy() { Task.Run(() => { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }); }

        void Say(string text, bool error) { toast.Say(text, error); }

        async Task Build()
        {
            var problems = new List<string>();
            Func<string, Page, Func<Task>, Task> Section = async (name, where, add) =>
            {
                on = pages[where];
                try { await add(); } catch (Exception e) { problems.Add(name + ": " + e.Message); }
                Fit();
            };
            on = pages[Page.Home];
            BuildTiles(); Fit();
            await Section("Modes", Page.Home, BuildModes);
            await Section("Dell thermal mode", Page.Home, BuildThermal);
            await Section("Brightness and sound", Page.Home, BuildQuick);
            await Section("Battery records", Page.Battery, BuildBattery);
            await Section("Charging", Page.Battery, BuildCharge);
            await Section("Power", Page.Battery, BuildPower);
            await Section("Battery use", Page.Battery, BuildUse);
            await Section("Display", Page.Display, async () => problems.AddRange(await BuildDisplay()));
            await Section("Sound", Page.Devices, BuildSound);
            await Section("Touchpad", Page.Devices, BuildTouchpad);
            await Section("Wi-Fi", Page.Devices, BuildWifi);
            await Section("Presence", Page.Devices, BuildPresence);
            await Section("Background software", Page.Apps, BuildSoftware);
            await Section("Updates", Page.Apps, BuildUpdates);
            await Section("Startup apps", Page.Apps, BuildStartup);
            await Section("Windows suggestions", Page.Apps, BuildSuggestions);
            on = pages[Page.Settings];
            Group("Restore settings");
            AddButton("Original power settings", "Review", ReviewOriginals, "Check changes before restoring. Later edits outside this app are skipped.");
            await Section("Mode editor", Page.Settings, BuildEditor);
            await Section("Automatic modes", Page.Settings, BuildAutomatic);
            await Section("This app", Page.Settings, BuildApp);
            ready = true;
            Tidy();
            if (problems.Count == 0) toast.Clear(); else Say(string.Join("\n", problems), true);
            SystemEvents.PowerModeChanged += PowerChanged;
            FollowCharger();
            ReadPage();
        }

        // ---- Home: live figures ----

        readonly List<Tile> tiles = new List<Tile>();
        bool hasFan;

        void BuildTiles()
        {
            var grid = new Boxes(kit, 3, S(78));
            foreach (var t in new[] { Tuple.Create("CPU", 100), Tuple.Create("Warmest sensor", 100), Tuple.Create("Battery", 0), Tuple.Create("Graphics", 100), Tuple.Create("Memory", 0), Tuple.Create("Download", 0) })
            {
                var tile = new Tile(kit, t.Item1, t.Item2);
                tiles.Add(tile); grid.Controls.Add(tile);
            }
            on.Controls.Add(grid);
        }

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

        void ShowHeader() { header.Text = BatteryLine() ?? hw.Model; }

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
                    rateItem.DropDownItems.Add(new ToolStripMenuItem(name, null, (s, e) => FromKeyboard(() => { Originals.Rate(hw, hz); return Choice(name, "Screen refresh rate"); }, RefreshModes)) { Tag = hz });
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
                Originals.Boost(hw, on);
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

        IPick<string> modeRow;
        readonly List<IPick<int>> rateRows = new List<IPick<int>>(); // on Home and on the Display page
        Switch homeBoost;
        Words modeNote;
        Stack modeCard, quickCard;
        readonly List<ToolStripMenuItem> modeItems = new List<ToolStripMenuItem>();

        async Task BuildModes()
        {
            var now = await Run(() => { Profile.Load(hw); return Profile.Read(hw); });
            Group();
            var row = AddBig("Mode", Profile.All.Select(p => Choice(p.Name, p.Name)), ApplyMode);
            modeNote = AddNote("");
            modeCard = into;
            Group(); quickCard = into;
            if (now.Boost != null) homeBoost = AddSwitch("CPU boost", on => Originals.Boost(hw, on), RefreshModes, " ");
            AddRates(now.Screen, RefreshModes);
            BuildMenu(now);
            modeRow = row;
            ShowModes(now);
        }

        void AddRates(RefreshState screen, Func<Task> refresh)
        {
            if (screen == null) return;
            int everyday = RefreshRules.Everyday(screen.Rates);
            var first = new List<KeyValuePair<int, string>> { Choice(0, "Auto") };
            if (screen.CanBeDynamic) first.Add(Choice(RefreshState.Dynamically, "Dynamic"));
            rateRows.Add(AddChoice("Refresh rate", first.Concat(RefreshRules.Choices(screen).Select(r => Choice(r, r + " Hz"))),
                hz => Apply(hz == 0 ? "Auto refresh rate" : hz < 0 ? "Dynamic refresh rate" : hz + " Hz", () => Originals.Rate(hw, hz), refresh),
                "Auto: " + screen.Rates.Max() + " Hz plugged in, " + everyday + " Hz on battery." + (screen.CanBeDynamic ? "\nDynamic: " + everyday + " Hz, faster while you scroll or draw." : "")));
        }

        async Task BuildThermal()
        {
            if (Standard) return;
            var now = await Run(hw.ReadThermal);
            if (now == null || modeCard == null) return;
            into = modeCard;
            var all = new[] { Choice(Thermal.Quiet, "Quiet"), Choice(Thermal.Cool, "Cool"), Choice(Thermal.Balanced, "Balanced"), Choice(Thermal.Performance, "Ultra") };
            var names = all.Where(c => (now.Supported & c.Key) != 0).ToList();
            IPick<Thermal> row = null;
            row = AddChoice("Dell thermal mode", names, m => Apply(names.First(n => n.Key == m).Value + " thermal mode", () => hw.SetThermal(m), async () => row.Put((await Run(hw.ReadThermal)).Current)), "How Dell's firmware runs the fan. Separate from the mode above.");
            row.Put(now.Current);
        }

        // ---- Home: brightness and sound, the same settings as on their own pages ----

        readonly List<Slider> brightnessBars = new List<Slider>(), volumeBars = new List<Slider>();
        readonly List<Switch> microphoneMutes = new List<Switch>();

        async Task BuildQuick()
        {
            if (quickCard == null) Group(); else into = quickCard;
            if (await Run(hw.ReadBrightness) != null) AddBrightness(RefreshQuick);
            var sound = await Run(hw.ReadSound);
            if (sound != null && sound.Speakers != null) AddVolume();
            if (sound != null && sound.Microphone != null) AddMicrophoneMute();
            await RefreshQuick();
        }

        void AddBrightness(Func<Task> refresh) { brightnessBars.Add(AddSlider("Brightness", 0, 100, "%", v => Apply(v + "% brightness", () => hw.SetBrightness(v), refresh))); }
        void AddVolume() { volumeBars.Add(AddSlider("Volume", 0, 100, "%", v => Apply("Volume " + v + "%", () => hw.SetVolume(false, v), RefreshSound))); }
        void AddMicrophoneMute() { microphoneMutes.Add(AddSwitch("Mute microphone", on => hw.SetMute(true, on), RefreshSound)); }

        void ShowBrightness(int? now) { foreach (var b in brightnessBars) b.Put(now ?? 0, now != null); }

        async Task RefreshQuick()
        {
            if (brightnessBars.Count > 0) ShowBrightness(await Run(hw.ReadBrightness));
            await RefreshSound();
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
            modeRow.Put(mode == null ? "" : mode.Name, mode != null);
            int? hz = mode == null ? null : mode.RateFor(now.Screen);
            modeNote.Text = mode == null ? "Your own mix of settings. Pick a mode to replace it." : mode.NoteWith(now.Boost) + (hz == null ? "." : ", " + hz + " Hz.");
            int set = now.Screen == null ? 0 : now.Screen.Auto ? 0 : now.Screen.Dynamic ? RefreshState.Dynamically : now.Screen.Current;
            if (now.Screen != null) foreach (var r in rateRows) r.Put(set);
            foreach (var item in modeItems) item.Checked = mode != null && (string)item.Tag == mode.Name;
            if (homeBoost != null)
            {
                homeBoost.Put(now.Boost == true, now.Boost != null);
                ((Row)homeBoost.Parent).Hint = "Lets the CPU run faster when it is needed. Off is cooler and quieter, but much slower.\n\nPicking a mode also sets this: " +
                    string.Join(", ", Profile.All.Select(p => p.Name + (p.Boost == null ? " leaves it" : p.Boost.Value ? " on" : " off"))) + ". You can switch it here afterwards.";
            }
            if (boostItem != null) { boostItem.Checked = now.Boost == true; boostItem.Text = "CPU boost: " + (now.Boost == true ? "on" : "off"); }
            if (rateItem != null && now.Screen != null)
            {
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
            if (e.Mode == Microsoft.Win32.PowerModes.Suspend || !IsHandleCreated) return;
            BeginInvoke((Action)(() =>
            {
                FollowCharger();
                if (e.Mode == Microsoft.Win32.PowerModes.Resume && Visible && page == Page.Battery) ReadPage();
            }));
        }

        // ---- Battery page: how long it lasts ----

        /// <summary>Where a mode's measurements are kept: as the mode is, then with boost switched on or off afterwards, which makes a big difference.</summary>
        static string[] DrainSlots(string mode) { return new[] { Drain + mode, Drain + mode + BoostOn, Drain + mode + BoostOff }; }

        const string BoostOn = ", boost on", BoostOff = ", boost off", Drain = "Drain ", Measuring = "Compare modes", AppHours = "App list hours";
        Stat lastsStat, healthStat, asleepStat;
        Words lifeNote, appNote, sleepNote;
        Bars sleepBars;
        Bars dayBars, appBars, modeBars;
        IPick<int> periodRow;
        Row readRow;
        AppPowerList[] appPower;
        double fullWh;
        int period; // 0: the last day, 1: the last week
        bool measuring, readingBattery;
        DateTime appsRead; int appHours = 24;
        readonly DrainMeter meter = new DrainMeter();

        Bars AddBars(float labels, float figures)
        {
            var b = new Bars(kit, labels, figures) { Margin = new Padding(S(10), S(4), S(10), S(4)) };
            into.Controls.Add(b);
            return b;
        }

        static string Time(double hours) { int m = (int)Math.Round(hours * 60); return m >= 60 ? m / 60 + " h" + (m % 60 == 0 ? "" : " " + m % 60 + " min") : m + " min"; }

        static string Wh(double v) { return Number(v, "0.0") + " Wh"; }

        Task BuildBattery()
        {
            var grid = new Boxes(kit, 3, S(72));
            lastsStat = new Stat(kit, "Full battery lasts"); healthStat = new Stat(kit, "Health"); asleepStat = new Stat(kit, "Asleep or off");
            grid.Controls.Add(lastsStat); grid.Controls.Add(healthStat); grid.Controls.Add(asleepStat);
            on.Controls.Add(grid);
            lifeNote = new Words(kit, "", kit.Small, theme.Muted) { Margin = new Padding(S(2), S(8), 0, 0) };
            on.Controls.Add(lifeNote);
            Group("Sleep and overnight drain");
            sleepNote = AddNote("");
            sleepBars = AddBars(0.36f, 0.34f);
            return Task.FromResult(0);
        }

        void BuildEnergy()
        {
            Group("What used the battery");
            periodRow = AddBig("Show", new[] { Choice(0, "Last 24 hours"), Choice(1, "Last 7 days") }, v => { period = v; ShowApps(); });
            appBars = AddBars(0.4f, 0.3f);
            appNote = AddNote("");
            if (tool != null) { readRow = AddRow("App list", new Label { Text = "", Width = 1 }); readRow.Sub = "Reading…"; return; }
            readRow = AddButton("App list", "Read now", async () => { try { await RefreshBattery(true); } catch (Exception e) { Say(e.Message, true); } }, "Reading it is the slowest thing the app does, a few seconds. An app in front also counts the screen.");
        }

        async Task BuildUse()
        {
            if (Standard)
            {
                Group("What used the battery");
                AdminLink("Energy use by app", "energy");
            }
            else
            {
                BuildEnergy();
                await BuildSchedule();
            }
            BuildDays();
            await BuildComparison();
        }

        async Task BuildSchedule()
        {
            int.TryParse(await Run(() => hw.GetOption(AppHours)), out appHours);
            if (appHours != 1 && appHours != 12) appHours = 24;
            IPick<int> often = null;
            often = AddChoice("Read the list", new[] { Choice(24, "Once a day"), Choice(12, "Twice a day"), Choice(1, "Every hour") }, v => Apply("Saving", () => hw.SetOption(AppHours, v == 24 ? null : v.ToString(CultureInfo.InvariantCulture)), () => { appHours = v; often.Put(v); return Task.FromResult(0); }, "Saved."), "At most this often, and only when you open this page.", true);
            often.Put(appHours);
        }

        void BuildDays()
        {
            Group("Last 7 days on battery");
            AddNote("In use, then asleep or off in gray.", 2);
            dayBars = AddBars(0.25f, 0.3f);
        }

        async Task BuildComparison()
        {
            Group("Which mode lasts longest");
            measuring = await Run(() => hw.GetOption(Measuring)) != null;
            await AddOption("Compare the modes", () => hw.GetOption(Measuring) != null, on =>
            {
                hw.SetOption(Measuring, on ? "1" : null);
                BeginInvoke((Action)(() => { measuring = on; WatchBattery(); Measure(); }));
            }, "While this is on, the app checks the battery once a minute as you work on battery. It depends on what you do, so give each mode a few hours.");
            WatchBattery();
            modeBars = AddBars(0.42f, 0.42f);
            AddButton("Forget what was measured", "Start over", () => Apply("Starting over", () => { foreach (string slot in Profile.All.SelectMany(p => DrainSlots(p.Name))) hw.SetOption(slot, null); }, ShowMeasured, "The comparison starts over."));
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
            bool apps = appsToo || appPower == null || BatteryRecords.Due(appsRead, appHours, DateTime.Now);
            if (apps && !Standard)
            {
                readRow.Sub = "Reading\u2026";
                try { appPower = await Task.Run((Func<AppPowerList[]>)hw.ReadAppPower); appsRead = DateTime.Now; } catch (Exception e) { problem = problem ?? e.Message; }
                Tidy();
            }
            readingBattery = false;
            ShowApps();
            try { await ShowMeasured(); } catch (Exception e) { problem = problem ?? e.Message; }
            if (problem != null) Say(problem, true);
        }

        void ShowHistory(BatteryHistory h)
        {
            ShowSleep(h);
            if (h == null)
            {
                fullWh = 0;
                lifeNote.Text = "Windows found no battery.";
                lastsStat.Show(null, ""); asleepStat.Show(null, ""); healthStat.Show(null, "");
                dayBars.Show(new BarLine[0]);
                return;
            }
            fullWh = h.Full;
            if (h.Watts == null) lastsStat.Show(null, "not enough use yet"); else lastsStat.Show(Time(h.Full / h.Watts.Value), "at " + Number(h.Watts, "0.0") + " W on average");
            if (h.Design > 0 && h.Full > 0) healthStat.Show(Math.Min(100, Math.Round(100 * h.Full / h.Design)) + "%", h.Cycles > 0 ? h.Cycles + (h.Cycles == 1 ? " cycle" : " cycles") : ""); else healthStat.Show(null, "");
            kit.Tip(healthStat, h.Design > 0 ? "Holds " + Number(h.Full, "0.0") + " of the " + Number(h.Design, "0.0") + " Wh it was made for." : "");
            if (h.SleepLoss == null) asleepStat.Show(null, "not enough time yet"); else asleepStat.Show("\u2212" + Number(h.SleepLoss, "0.0") + "%", "an hour");
            lifeNote.Text = h.Uncounted >= 1 ? "Another " + Wh(h.Uncounted) + " went around restarts, where Windows did not keep proper time." : "";
            dayBars.Show(h.Days.Select(d => new BarLine { Label = d.Day.ToString("ddd d MMM", CultureInfo.CurrentCulture), First = d.Used, Second = d.Asleep, Text = d.Used + d.Asleep < 0.05 ? "none" : Number(d.Used, "0.0") + " + " + Wh(d.Asleep) }));
        }

        void ShowSleep(BatteryHistory h)
        {
            var gaps = h == null ? new List<SleepGap>() : h.LongGaps.Take(3).ToList();
            if (gaps.Count == 0)
            {
                sleepNote.Text = "No completed sleep or off periods of at least an hour on battery in the last seven days.";
                sleepBars.Show(new BarLine[0]);
                return;
            }

            var last = gaps[0];
            Func<double, string> loss = wh => h.Full > 0 ? Number(100 * wh / h.Full, "0.0") + "%" : Wh(wh);
            sleepNote.Text = "Last break, " + last.Start.ToString("ddd HH:mm") + " to " + last.End.ToString("ddd HH:mm") +
                ". Lost " + loss(last.Wh) + " over " + Time(last.Hours) + " (" + loss(last.Wh / last.Hours) +
                " per hour). Windows can include time powered off.";
            sleepBars.Show(gaps.Select(g => new BarLine { Label = g.Start.ToString("ddd d MMM"), First = g.Wh,
                Text = Number(g.Hours, "0.0") + " h" + Dot + loss(g.Wh) }));
        }

        string ReadAt() { return "Read " + (appsRead.Date == DateTime.Today ? "today" : appsRead.ToString("ddd d MMM", CultureInfo.CurrentCulture)) + " at " + appsRead.ToString("t", CultureInfo.CurrentCulture) + "."; }

        void ShowApps()
        {
            if (periodRow == null) return;
            const int Shown = 7;
            periodRow.Put(period);
            var now = appPower == null ? null : appPower[period];
            readRow.Sub = now == null ? "Not read yet." : ReadAt();
            if (now == null || now.Total <= 0) { appBars.Show(new BarLine[0]); appNote.Text = now == null ? "" : "Windows has no use on battery on record for this time."; return; }
            Func<string, double, BarLine> line = (name, wh) => new BarLine { Label = name, First = wh, Text = Wh(wh) + ", " + Number(100 * wh / now.Total) + "%" };
            var lines = now.Apps.Take(Shown).Select(a => line(a.Name, a.Wh)).ToList();
            var rest = now.Apps.Skip(Shown).ToList();
            if (rest.Count > 0) lines.Add(line(rest.Count + (rest.Count == 1 ? " other" : " others"), rest.Sum(a => a.Wh)));
            appBars.Show(lines);
            appNote.Text = "Windows could not tie the other " + Number(100 * (1 - now.Known / now.Total)) + "% to any app.";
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

        // ---- Battery page: charging ----

        async Task BuildCharge()
        {
            if (Standard)
            {
                Group("Charging");
                await BuildAlert();
                AdminLink("Dell charging and thermals", "firmware");
                return;
            }
            var now = await Run(hw.ReadCharge);
            Group("Charging");
            if (now == null) { if (tool == null) await BuildAlert(); else AddNote("No charging controls were reported."); return; }
            var all = new[] { Choice("Adaptive", "Adaptive"), Choice("Standard", "Standard"), Choice("Express", "Fast"), Choice("PrimAcUse", "Plugged in"), Choice("Custom", "Limit") };
            bool limit = now.Stop != null && (now.Supported.Count == 0 || now.Supported.Contains("Custom"));
            var names = all.Where(c => c.Key == "Custom" ? limit : now.Supported.Count == 0 || now.Supported.Contains(c.Key)).ToList();
            IPick<string> row = null; Slider slider = null;
            Action<ChargeState> show = s =>
            {
                row.Put(s.Mode);
                if (slider == null) return;
                if (s.Stop != null) slider.Put(s.Stop.Value);
                ((Row)slider.Parent).Sub = s.Mode == "Custom" ? "On. Charges again below " + s.Start + "%." : "Off. Drag to set one.";
            };
            Func<Task> refresh = async () => show(await Run(hw.ReadCharge));
            row = AddChoice("How it charges", names, t => { if (t == "Custom") Apply(slider.Value + "% charge limit", () => hw.SetChargeLimit(slider.Value), refresh); else Apply(names.First(n => n.Key == t).Value + " charging", () => hw.SetChargeMode(t), refresh); },
                "Adaptive follows your habits. Fast fills up sooner but wears the battery more. Plugged in is for a laptop that rarely leaves its charger.", true);
            if (limit) slider = AddSlider("Charge limit", ChargeRules.MinStop, ChargeRules.MaxStop, "%", v => Apply(v + "% charge limit", () => hw.SetChargeLimit(v), refresh));
            show(now);
        }

        async Task BuildAlert()
        {
            bool now = await Run(() => hw.GetOption("ChargeAlert")) != null;
            await AddOption("Tell me at " + ChargeAlert.Level + "%", () => hw.GetOption("ChargeAlert") != null, on =>
            {
                hw.SetOption("ChargeAlert", on ? "1" : null);
                BeginInvoke((Action)(() => { alertOn = on; WatchBattery(); }));
            }, "Unplugging near 80% is easier on the battery. Apps cannot set a charge limit on this laptop, but its BIOS menu may have one: see Settings.");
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

        // ---- Battery page: screen, sleep and lid ----

        class PlanRow { public PlanSetting Setting; public IPick<uint> Pick; public Row Line; }
        readonly List<PlanRow> planRows = new List<PlanRow>();
        IPick<bool> sourceRow;
        bool showPlugged;

        async Task BuildPower()
        {
            showPlugged = hw.PluggedIn;
            Group("Screen, sleep and lid");
            sourceRow = AddBig("Settings for", new[] { Choice(false, "On battery"), Choice(true, "Plugged in") }, async plugged => { showPlugged = plugged; try { await RefreshPower(); } catch (Exception e) { Say(e.Message, true); } });
            foreach (var each in PlanSetting.All)
            {
                var s = each;
                var now = await Run(() => new[] { hw.ReadPlanSetting(s, false), hw.ReadPlanSetting(s, true) });
                if (now[0] == null) continue;
                var pick = AddChoice(s.Title, s.BatteryOnly ? s.Choices(now[0]) : s.Choices(now), v =>
                {
                    bool plugged = showPlugged;
                    Apply("Changing it", () => Originals.SetPlan(hw, s, plugged, v), RefreshPower, s.Title + ": " + s.Name(v) + (plugged ? ", plugged in." : ", on battery."));
                }, s.Note, true);
                planRows.Add(new PlanRow { Setting = s, Pick = pick, Line = (Row)((Control)pick).Parent });
            }
            await RefreshPower();
        }

        async Task RefreshPower()
        {
            if (sourceRow == null) return;
            bool plugged = showPlugged;
            var now = await Run(() => planRows.Select(r => hw.ReadPlanSetting(r.Setting, plugged)).ToList());
            sourceRow.Put(plugged);
            for (int i = 0; i < now.Count; i++)
            {
                planRows[i].Pick.Put(now[i] ?? 0, now[i] != null);
                ((Stack)planRows[i].Line.Parent).Show(planRows[i].Line, !(plugged && planRows[i].Setting.BatteryOnly));
            }
            Fit();
        }

        // ---- Display page ----

        IPick<string> lookRow, colorRow;
        IPick<int> savingRow, limitRow;
        Switch autoSwitch, contrastSwitch, latencySwitch;
        Slider strengthBar, contrastBar, midtoneBar;
        Row pictureReset;
        Words lookNote;

        async Task<List<string>> BuildDisplay()
        {
            var now = await Run(() => DisplayState.Read(hw));
            var looks = Look.For(now.Color, now.Saving);
            if (looks.Count > 1)
            {
                Group();
                lookRow = AddBig("Display profile", looks.Select(l => Choice(l.Name, l.Name)), name => Apply(name, () => Look.All.First(l => l.Name == name).Apply(hw), RefreshDisplay));
                lookNote = AddNote("");
            }
            Group();
            if (now.Brightness != null) AddBrightness(RefreshDisplay);
            if (now.Auto != null) autoSwitch = AddSwitch("Follow the room's light", hw.SetAutoBrightness, RefreshDisplay, "Windows adjusts the brightness with the light sensor.");
            AddRates(now.Screen, RefreshDisplay);
            if (now.Color != null || now.Tuning != null) Group("Color");
            if (now.Color != null)
                colorRow = AddChoice("Color mode", now.Color.Modes.Select(m => Choice(m, m)), m => Apply(m + " color", () => hw.SetColor(m), RefreshDisplay), "Accurate shows colors as intended in every app. HDR is for HDR video and games.");
            if (now.Tuning != null)
            {
                const string Judge = "Works in Standard color. Judge it by eye: Intel's driver cannot report it back.";
                strengthBar = AddSlider("Color strength", ColorTuning.Min, ColorTuning.Max, "%", v => Tune(t => t.Strength = v), Judge);
                contrastBar = AddSlider("Contrast", ColorTuning.Min, ColorTuning.Max, "%", v => Tune(t => t.Contrast = v));
                midtoneBar = AddSlider("Mid-tones", ColorTuning.Min, ColorTuning.Max, "%", v => Tune(t => t.Midtones = v));
                pictureReset = AddButton("Normal picture", "Reset", () => Apply("The normal picture", () => hw.SetTuning(new ColorTuning()), RefreshDisplay));
            }
            if (now.Saving != null || now.Contrast != null || now.Games != null) Group("Intel graphics");
            if (now.Saving != null)
            {
                string[] words = now.Saving.Max == 3 ? new[] { "Off", "Low", "Medium", "High" } : null;
                savingRow = AddChoice("Screen power saving", Enumerable.Range(0, now.Saving.Max + 1).Select(i => Choice(i, words != null ? words[i] : i == 0 ? "Off" : i.ToString())),
                    l => Apply(l == 0 ? "Screen power saving off" : "Screen power saving", () => hw.SetScreenSaving(l), RefreshDisplay), "On battery, dims the backlight and shifts contrast to hide it. Off gives the truest picture.", true);
            }
            if (now.Contrast != null) contrastSwitch = AddSwitch("More contrast in bright light", hw.SetContrast, RefreshDisplay);
            if (now.Games != null)
            {
                if (now.Games.Max > 0) limitRow = AddChoice("Frame limit in games", now.Games.Limits().Select(l => Choice(l, l == 0 ? "No limit" : l + " fps")), l => Apply(l == 0 ? "No frame limit" : l + " fps limit", () => hw.SetFrameLimit(l), RefreshDisplay), "A frame limit saves battery and heat.", true);
                if (now.Games.LowLatency != null) latencySwitch = AddSwitch("Low latency in games", hw.SetLowLatency, RefreshDisplay);
            }
            Group("More in Windows");
            AddWindows("Night light", "ms-settings:nightlight");
            AddWindows("Color profiles", "colorcpl.exe");
            AddWindows("All display settings", "ms-settings:display");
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
                lookRow.Put(look == null ? "" : look.Name, look != null);
                lookNote.Text = look == null ? "Your own mix of the settings below." : look.Note;
            }
            ShowBrightness(now.Brightness);
            if (autoSwitch != null) autoSwitch.Put(now.Auto == true, now.Auto != null);
            if (colorRow != null) colorRow.Put(now.Color == null ? "" : now.Color.Mode, now.Color != null);
            if (savingRow != null) savingRow.Put(now.Saving == null ? 0 : now.Saving.Level, now.Saving != null);
            if (strengthBar != null)
            {
                bool usable = now.Tuning != null && now.Tuning.Usable;
                var tune = now.Tuning ?? new ColorTuning();
                strengthBar.Put(tune.Strength, usable); contrastBar.Put(tune.Contrast, usable); midtoneBar.Put(tune.Midtones, usable);
                pictureReset.Box.Enabled = usable;
            }
            if (contrastSwitch != null) contrastSwitch.Put(now.Contrast == true, now.Contrast != null);
            if (limitRow != null) limitRow.Put(now.Games == null ? 0 : now.Games.Limit, now.Games != null);
            if (latencySwitch != null) latencySwitch.Put(now.Games != null && now.Games.LowLatency == true, now.Games != null);
        }

        // ---- Sound and devices page ----

        Switch speakerMute; Slider microphoneBar;

        async Task BuildSound()
        {
            var now = await Run(hw.ReadSound);
            Group();
            if (now == null) AddNote("Windows found no sound device.");
            if (now != null && now.Speakers != null)
            {
                AddVolume();
                speakerMute = AddSwitch("Mute", on => hw.SetMute(false, on), RefreshSound);
            }
            if (now != null && now.Microphone != null)
            {
                microphoneBar = AddSlider("Microphone", 0, 100, "%", v => Apply("Microphone " + v + "%", () => hw.SetVolume(true, v), RefreshSound));
                AddMicrophoneMute();
            }
            AddWindows("Bass, noise removal and devices", "ms-settings:sound");
            AddWindows("Volume per app", "ms-settings:apps-volume");
            AddWindows("Camera effects", "ms-settings:camera");
            ShowSound(now);
        }

        void ShowSound(SoundState now)
        {
            foreach (var b in volumeBars) b.Put(now == null ? 0 : now.Speakers ?? 0, now != null && now.Speakers != null);
            if (speakerMute != null) speakerMute.Put(now != null && now.SpeakersMuted, now != null);
            if (microphoneBar != null) microphoneBar.Put(now == null ? 0 : now.Microphone ?? 0, now != null && now.Microphone != null);
            foreach (var m in microphoneMutes) m.Put(now != null && now.MicrophoneMuted, now != null && now.Microphone != null);
        }

        async Task RefreshSound() { ShowSound(await Run(hw.ReadSound)); }

        readonly Dictionary<PresenceSwitch, Switch> presence = new Dictionary<PresenceSwitch, Switch>();
        Switch tapSwitch, scrollSwitch, mouseSwitch;
        Slider speedBar;

        async Task BuildPresence()
        {
            var now = await Run(hw.ReadPresence);
            if (now == null) return;
            Group("When you step away");
            foreach (var p in now) { var s = p.Key; presence[s] = AddSwitch(s.Label, on => hw.SetPresence(s, on), RefreshDevices, "Windows does this with the camera's presence sensor."); }
            AddWindows("Distance and timing", "ms-settings:presence");
            ShowPresence(now);
        }

        void ShowPresence(List<KeyValuePair<PresenceSwitch, bool>> now)
        {
            foreach (var row in presence) row.Value.Put(now != null && now.Any(p => p.Key == row.Key && p.Value), now != null);
        }

        async Task BuildTouchpad()
        {
            var now = await Run(hw.ReadTouchpad);
            if (now == null) return;
            Group("Touchpad");
            speedBar = AddSlider("Pointer speed", 1, 20, "", v => Apply("Pointer speed " + v, () => hw.SetTouchpad(t => t.Speed = v), RefreshDevices));
            tapSwitch = AddSwitch("Tap to click", on => hw.SetTouchpad(t => t.Tap = on), RefreshDevices);
            scrollSwitch = AddSwitch("Reverse scrolling", on => hw.SetTouchpad(t => t.Reversed = on), RefreshDevices);
            mouseSwitch = AddSwitch("Stay on with a mouse plugged in", on => hw.SetTouchpad(t => t.WithMouse = on), RefreshDevices);
            ShowTouchpad(now);
        }

        void ShowTouchpad(TouchpadState now)
        {
            if (tapSwitch == null) return;
            tapSwitch.Put(now != null && now.Tap, now != null); scrollSwitch.Put(now != null && now.Reversed, now != null); mouseSwitch.Put(now != null && now.WithMouse, now != null);
            speedBar.Put(now == null ? 0 : now.Speed, now != null);
        }

        async Task RefreshDevices()
        {
            if (presence.Count > 0) ShowPresence(await Run(hw.ReadPresence));
            if (tapSwitch != null) ShowTouchpad(await Run(hw.ReadTouchpad));
        }

        Action<WifiState> showWifi;

        async Task BuildWifi()
        {
            WifiState now;
            try { now = await Run(hw.ReadWifi); }
            catch (Exception)
            {
                if (!Standard) throw;
                Group("Wi-Fi");
                AdminLink("Preferred band", "wifi");
                return;
            }
            if (now == null) return;
            Group("Wi-Fi");
            if (Standard && now.Bands.Count >= 2) AdminLink("Preferred band", "wifi");
            if (Standard || now.Bands.Count < 2) { var says = AddNote(""); showWifi = w => { if (w != null) says.Text = WifiBands.Describe(w); }; }
            else
            {
                var row = AddChoice("Band", now.Bands, v => Apply("Changing the band, Wi-Fi drops for a few seconds", () => hw.SetWifiBand(v), RefreshWifi, "Wi-Fi now prefers: " + now.Bands.First(b => b.Key == v).Value + "."),
                    "Helps when your router uses one name for all bands. If 5 GHz has its own name, join that instead.");
                var says = AddNote("");
                showWifi = w => { row.Put(w == null ? "" : w.Band, w != null && w.Band != null); if (w != null) says.Text = WifiBands.Describe(w); };
            }
            showWifi(now);
        }

        async Task RefreshWifi() { if (showWifi != null) showWifi(await Run(hw.ReadWifi)); }

        // ---- Apps and updates page ----

        readonly Dictionary<SoftwareGroup, Action<SoftwareState>> softwareRows = new Dictionary<SoftwareGroup, Action<SoftwareState>>();

        async Task BuildSoftware()
        {
            Group();
            if (Standard)
            {
                AdminLink("Services and startup apps", "services");
                AddWindows("Uninstall apps", "ms-settings:appsfeatures");
                return;
            }
            foreach (var each in SoftwareGroup.All)
            {
                var g = each;
                var now = await Run(() => hw.ReadSoftware(g));
                if (now == null) continue;
                var pick = AddChoice(g.Title, new[] { Choice(false, "Running"), Choice(true, "Paused") }, pause =>
                {
                    if (pause && MessageBox.Show(this, g.Warning, "XPS Control", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                    Apply(pause ? "Pausing " + g.Name : "Restoring " + g.Name, () => { if (pause) hw.PauseSoftware(g); else hw.RestoreSoftware(g); }, RefreshSoftware,
                        pause ? "Paused: " + g.Name + "." : g.Name + " can run again. Some of it starts at the next sign-in.");
                });
                var row = (Row)((Control)pick).Parent;
                softwareRows[g] = d =>
                {
                    if (d == null) { row.Sub = "Not installed."; return; }
                    string size = d.Megabytes >= 1000 ? (d.Megabytes / 1000.0).ToString("0.0") + " GB" : d.Megabytes + " MB";
                    row.Sub = d.Programs == 0 ? "Not running" : d.Programs + (d.Programs == 1 ? " program, " : " programs, ") + size + (d.Paused ? ". Click Paused again to end them." : " of memory");
                    pick.Put(d.Paused);
                };
                softwareRows[g](now);
            }
            if (tool == null) AddWindows("Uninstall apps", "ms-settings:appsfeatures");
        }

        async Task RefreshSoftware() { foreach (var row in softwareRows) { var g = row.Key; row.Value(await Run(() => hw.ReadSoftware(g))); } }

        Stack updateList, startupList, releaseList;
        Row updateRow;
        bool checking;

        Task BuildUpdates()
        {
            Group("Updates");
            updateRow = AddButton("Dell drivers, BIOS and Windows", "Check", CheckUpdates, "Looks in Dell's list for this model and in Windows Update. It goes online only when you click, and installs nothing.");
            updateList = AddList();
            AddWindows("Windows Update", "ms-settings:windowsupdate");
            return Task.FromResult(0);
        }

        async void CheckUpdates()
        {
            if (checking) return;
            checking = true;
            updateRow.Sub = "Asking Dell and Windows Update. This can take a minute\u2026";
            try
            {
                var found = await Task.Run((Func<UpdateList>)hw.CheckUpdates); // not through the gate: it is slow, and the other controls should keep working
                Fill(updateList, () =>
                {
                    foreach (var each in found.Items)
                    {
                        var u = each;
                        Control open = u.Page == null ? null : new PushButton(kit, "Dell's page", () => OpenSite(u.Page));
                        AddRow(u.Name, open).Sub = u.Details();
                        if (open != null) open.AccessibleName = "Open Dell's page for " + u.Name;
                    }
                });
                int n = found.Items.Count;
                updateRow.Sub = (n > 0 ? n + (n == 1 ? " update" : " updates") + " available." : found.Problems.Count > 0 ? "" : "Everything found is up to date.") + (found.Compared > 0 ? " Compared " + found.Compared + " of Dell's packages." : "");
                if (found.Problems.Count > 0) Say(string.Join("\n", found.Problems), true);
            }
            catch (Exception e) { updateRow.Sub = ""; Say(e.Message, true); }
            finally { checking = false; Tidy(); }
        }

        async Task BuildStartup()
        {
            Group("Apps that open with Windows");
            startupList = AddList();
            await RefreshStartup();
        }

        async Task RefreshStartup()
        {
            if (startupList == null) return;
            var now = await Run(hw.ReadStartupApps);
            if (Standard || tool == "services")
                now = now.Where(a => (a.Place == StartupPlace.Machine || a.Place == StartupPlace.Machine32 || a.Place == StartupPlace.MachineFolder) == (tool == "services")).ToList();
            Fill(startupList, () =>
            {
                if (now.Count == 0) AddNote("None besides parts of Windows and drivers.");
                foreach (var each in now) { var a = each; AddSwitch(a.Name, on => hw.SetStartupApp(a, on), RefreshStartup, "Off keeps the app installed, but it no longer opens by itself. Counts from the next sign-in.").Put(a.On); }
            });
        }

        async Task BuildSuggestions()
        {
            if (await Run(hw.ReadSuggestions) == null) return;
            Group("Windows");
            await AddOption("Tips, promoted apps and offers", () => hw.ReadSuggestions() == true, hw.SetSuggestions, "In Start, Settings, File Explorer and notifications. Some of it changes at the next sign-in.");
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

        // ---- Settings page: what each mode does ----

        string editing = "Balanced";
        IPick<string> editRow;
        IPick<Guid> powerRow;
        IPick<int> boostRow; // -1: leave it alone
        IPick<ScreenRate> screenRow;

        bool reviewing;
        async void ReviewOriginals()
        {
            if (reviewing) return;
            reviewing = true;
            try
            {
                var items = await Run(() => Originals.Review(hw));
                string message = "Power mode, CPU boost, display rate and power plan changes since 0.13. Other controls stay as they are.\n\n";
                message += items.Count == 0 ? "No changes saved for this plan and screen." : string.Join("\n", items.Select(i => i.Preview));
                message += "\n\nRestoring mode controls clears their remembered charger choice. Switch power sources for the other Windows mode. App and low battery rules still apply.";
                if (!items.Any(i => i.Eligible)) { MessageBox.Show(this, message, "Original settings"); return; }
                if (MessageBox.Show(this, message + "\n\nRestore the listed changes now?", "Original settings",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                string result = await Run(() => Originals.Apply(items));
                MessageBox.Show(this, result, "Restore settings");
                await RefreshModes();
                await RefreshPower();
            }
            catch (Exception e) { Say(e.Message, true); }
            finally { reviewing = false; }
        }

        async Task BuildEditor()
        {
            var now = await Run(() => Profile.Read(hw));
            var mode = Profile.Match(now);
            if (mode != null) editing = mode.Name;
            Group("What each mode does");
            editRow = AddBig("Mode to edit", Profile.All.Select(p => Choice(p.Name, p.Name)), name => { editing = name; ShowEditor(); });
            powerRow = AddChoice("Windows power mode", new[] { Choice(PowerModes.Efficiency, "Efficiency"), Choice(PowerModes.Balanced, "Balanced"), Choice(PowerModes.Performance, "Performance") }, v => Edit(p => { p.Power = v; return p; }), null, true);
            if (now.Boost != null) boostRow = AddChoice("CPU boost", new[] { Choice(-1, "Leave as it is"), Choice(0, "Off"), Choice(1, "On") }, v => Edit(p => { p.Boost = v < 0 ? (bool?)null : v == 1; return p; }), null, true);
            if (now.Screen != null)
                screenRow = AddChoice("Refresh rate", new[] { Choice(ScreenRate.Keep, "Leave as it is"), Choice(ScreenRate.Everyday, RefreshRules.Everyday(now.Screen.Rates) + " Hz"), Choice(ScreenRate.Highest, now.Screen.Rates.Max() + " Hz") }, v => Edit(p => { p.Screen = v; return p; }), "Auto refresh rate wins over this.", true);
            AddButton("Original settings for this mode", "Reset", () => Edit(p => null));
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
            editRow.Put(editing);
            powerRow.Put(p.Power);
            if (boostRow != null) boostRow.Put(p.Boost == null ? -1 : p.Boost.Value ? 1 : 0);
            if (screenRow != null) screenRow.Put(p.Screen);
        }

        // ---- Settings page: automatic modes ----

        List<AppRule> rules = new List<AppRule>();
        Stack ruleList;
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
            Group("Automatic modes");
            await AddOption("Follow the charger", () => hw.GetOption("FollowCharger") != "0", on => hw.SetOption("FollowCharger", on ? null : "0"), "Brings back the mode you last picked on battery, or plugged in.");
            int.TryParse(saved[1], out lowLimit);
            if (lowLimit < 0 || lowLimit > 95) lowLimit = 0;
            IPick<int> row = null;
            row = AddChoice("Quiet when the battery is low", new[] { Choice(0, "Off"), Choice(20, "At 20%"), Choice(30, "At 30%"), Choice(50, "At 50%") }, v => Apply("Saving", () => hw.SetOption("LowBattery", v == 0 ? null : v.ToString(CultureInfo.InvariantCulture)), () =>
            {
                lowLimit = v; row.Put(v); WatchBattery();
                if (v > 0) CheckBattery();
                return Task.FromResult(0);
            }, v == 0 ? "Quiet at low battery is off." : "Quiet starts at " + v + "%."), null, true);
            row.Put(lowLimit);
            WatchBattery();
            AddButton("A mode while an app is open", "Add an app\u2026", ChooseApp, "Switches when the app's window comes to the front, and back when the app closes.");
            ruleList = AddList();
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
                    AddChoice(r.Program, Profile.All.Select(p => Choice(p.Name, p.Name)).Concat(new[] { Choice("", "Remove") }), mode => SaveRules(mode == "" ? rules.Where(x => x != r).ToList() : rules.Select(x => x == r ? new AppRule { Program = r.Program, Mode = mode } : x).ToList()), null, true).Put(r.Mode);
                }
            });
        }

        void SaveRules(List<AppRule> now)
        {
            Apply("Saving", () => hw.SetOption("AppModes", now.Count == 0 ? null : AppRule.Save(now)), () => { UseRules(now); return Task.FromResult(0); }, "Automatic modes are saved.");
        }

        /// <summary>A menu of the apps with a window now, and a way to pick any other.</summary>
        void ChooseApp()
        {
            var menu = kit.Menu();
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

        // ---- Settings page: this app and the laptop ----

        Row versionRow;

        async Task BuildSignIn()
        {
            await AddOption("Start with Windows", hw.ReadAutostart, hw.SetAutostart, "Installs this version in Program Files and starts it in the tray. After an update, turn this off and on again.");
        }

        async Task BuildApp()
        {
            Group("This app");
            if (Standard) AdminLink("Start with Windows", "startup"); else await BuildSignIn();
            stayOpen = KeepOpen || await Run(() => hw.GetOption("Stay open")) != null;
            await AddOption("Stay open when I click elsewhere", () => hw.GetOption("Stay open") != null, on =>
            {
                hw.SetOption("Stay open", on ? "1" : null);
                BeginInvoke((Action)(() => stayOpen = KeepOpen || on));
            }, "Off closes the window to the tray, where the app reads nothing.");
            versionRow = AddButton("XPS Control " + App.Version, "Check", CheckRelease, "Looking for a newer version goes online to GitHub, only when you click, and installs nothing.");
            releaseList = AddList();

            Group("Keyboard shortcuts");
            hotkeys = new List<Hotkey>
            {
                new Hotkey { Id = 1, Option = "Shortcut", Label = "Next mode", Key = Keys.P, Do = () => SwitchFromOutside(() => Profile.After(Profile.Match(Profile.Read(hw)))) },
                new Hotkey { Id = 2, Option = "Shortcut rate", Label = "Refresh rate", Key = Keys.R, Do = NextRate },
                new Hotkey { Id = 3, Option = "Shortcut microphone", Label = "Microphone on or off", Key = Keys.M, Do = SwitchMicrophone },
                new Hotkey { Id = 4, Option = "Shortcut window", Label = "Open or hide this window", Key = Keys.X, Do = () => { if (Visible) Hide(); else Open(); } }
            };
            var problems = new List<string>();
            foreach (var each in hotkeys)
            {
                var h = each;
                var s = await AddOption(h.Label + Dot + "Ctrl+Alt+" + h.Key, () => hw.GetOption(h.Option) != null, on => { Invoke((Action)(() => Listen(h, on))); hw.SetOption(h.Option, on ? "1" : null); });
                if (s.Checked) try { Listen(h, true); } catch (HardwareException e) { problems.Add(e.Message); }
            }

            Group("This laptop");
            if (Standard) AdminLink("Restart into BIOS", "bios"); else AddLink("Restart into the BIOS menu\u2026", AskForBios, Glyph.Next);
            AddLink("Copy a report of what it supports", CopyReport, Glyph.Copy);
            if (problems.Count > 0) throw new HardwareException(string.Join(" ", problems));
        }

        async void CheckRelease()
        {
            versionRow.Sub = "Asking GitHub\u2026";
            try
            {
                string latest = await Task.Run((Func<string>)hw.LatestRelease);
                bool newer = Versions.Newer(latest, App.Version);
                Fill(releaseList, () => { if (newer) AddLink("Open the page for " + latest, () => OpenSite(AppRelease.Page)); });
                versionRow.Sub = latest == null ? "Nothing has been released on GitHub yet." : newer ? "Version " + latest + " is out." : "You have the newest version.";
            }
            catch (Exception e) { versionRow.Sub = ""; Say(e.Message, true); }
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
                Originals.Rate(hw, hz);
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

        void AskForBios()
        {
            if (MessageBox.Show(this, "Restart into the BIOS menu now?\n\nSave your work first. Changes you make in that menu can stop Windows from starting, so only touch settings you know. A charge limit is usually called Battery Charge Configuration.",
                "XPS Control", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                Apply("Restarting into the BIOS menu", hw.RestartToBios, () => Task.FromResult(0), "Restarting into the BIOS menu.");
        }

        async void CopyReport()
        {
            toast.Busy("Writing the report…");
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

        void Open()
        {
            Place(); Show(); Activate();
            ReadPage();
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
            if (args.Contains(UpdateHelper.Switch)) return UpdateHelper.Run();
            string tool = null;
            if (args.Contains(Admin.Switch))
            {
                if (!Admin.Allowed(args, Admin.User, Admin.Elevated))
                {
                    MessageBox.Show("Approve the request using the same Windows account.", "XPS Control");
                    return 2;
                }
                tool = args[1];
            }
            bool demo = args.Contains("--demo");
            bool first;
            using (new System.IO.FileStream(typeof(Program).Assembly.Location, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.Read)) // nobody can swap this file while the app, which runs as admin, may start it again
            using (var one = new Mutex(true, tool != null ? "XpsControl.Tools" : demo ? "XpsControl.Demo" : "XpsControl.SingleInstance", out first))
            {
                if (!first) { MessageBox.Show(tool == null ? "XPS Control is already running. Look for it in the tray." : "Close the other administrator window first.", "XPS Control"); return 1; }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                string s = args.FirstOrDefault(a => a.StartsWith("--scale="));
                float? scale = s == null ? (float?)null : float.Parse(s.Substring(8), CultureInfo.InvariantCulture);
                Application.Run(new MainForm(demo ? new DemoHardware(args.Contains("--locked")) : (IHardware)new DellHardware(), scale, args.Contains("--tray"), tool) { KeepOpen = args.Contains("--stay") });
                return 0;
            }
        }
    }
}
