using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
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
    }

    /// <summary>A row of buttons of which one is the current setting.</summary>
    class ChoiceRow<T>
    {
        public readonly TableLayoutPanel Panel;
        readonly Dictionary<T, Button> buttons = new Dictionary<T, Button>();
        readonly Theme theme;

        public ChoiceRow(Theme theme, int height, int gap, IEnumerable<KeyValuePair<T, string>> choices, Action<T> pick)
        {
            this.theme = theme;
            var list = choices.ToList();
            Panel = new TableLayoutPanel { Dock = DockStyle.Top, Height = height, ColumnCount = list.Count, RowCount = 1, Margin = Padding.Empty };
            foreach (var c in list)
            {
                Panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / list.Count));
                var b = new Button { Text = c.Value, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, gap, 0), UseVisualStyleBackColor = false };
                b.FlatAppearance.BorderSize = 0;
                b.Click += (s, e) => pick(c.Key);
                buttons[c.Key] = b;
                Panel.Controls.Add(b);
            }
            Select(default(T), false);
        }

        public void Select(T value, bool known = true)
        {
            foreach (var b in buttons)
            {
                bool on = known && EqualityComparer<T>.Default.Equals(b.Key, value);
                b.Value.BackColor = on ? theme.Accent : theme.Button;
                b.Value.ForeColor = on ? theme.OnAccent : theme.Text;
                b.Value.AccessibleDescription = on ? "Current setting" : "";
            }
        }
    }

    class MainForm : Form
    {
        readonly IHardware hw;
        readonly Theme theme = Theme.FromWindows();
        readonly float scale;
        readonly FlowLayoutPanel body;
        readonly FlowLayoutPanel[] pages = new FlowLayoutPanel[2], left = new FlowLayoutPanel[2], right = new FlowLayoutPanel[2]; // 0 Controls, 1 Laptop
        readonly ChoiceRow<int> pageRow;
        FlowLayoutPanel into; // where the next label or row goes
        readonly Label status, battery, live;
        bool polling;
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 3000 };
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1); // one hardware call at a time
        readonly System.Windows.Forms.Timer alertTimer = new System.Windows.Forms.Timer { Interval = 60000 }; // runs only if the owner turned the alert on
        readonly ChargeAlert alert = new ChargeAlert();
        bool exiting, started, startHidden;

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

            body = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(S(16), S(12), S(16), S(14)) };
            Controls.Add(body);
            into = body;
            battery = AddLabel(hw.Model, theme.Muted);
            live = AddLabel(" ", theme.Muted);
            pageRow = AddRow(new[] { Choice(0, "Controls"), Choice(1, "Laptop") }, ShowPage);
            pageRow.Panel.Margin = new Padding(0, S(8), 0, 0);
            for (int i = 0; i < 2; i++)
            {
                pages[i] = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = Padding.Empty, Visible = i == 0 };
                left[i] = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 0, S(20), 0) };
                right[i] = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
                pages[i].Controls.Add(left[i]); pages[i].Controls.Add(right[i]);
                body.Controls.Add(pages[i]);
            }
            pageRow.Select(0);
            status = AddLabel("Reading the laptop…", theme.Muted, 10);
            status.MaximumSize = new Size(2 * RowWidth + S(20), 0);

            tray = new NotifyIcon { Icon = Icon, Text = "XPS Control", Visible = true, ContextMenuStrip = new ContextMenuStrip() };
            tray.ContextMenuStrip.Items.Add("Open", null, (s, e) => Popup());
            tray.ContextMenuStrip.Items.Add("Exit", null, (s, e) => { exiting = true; Close(); });
            tray.MouseClick += (s, e) => { if (e.Button != MouseButtons.Left) return; if (Visible) Hide(); else Popup(); };
            timer.Tick += async (s, e) => await Poll();
            VisibleChanged += (s, e) => timer.Enabled = Visible; // nothing runs while the window is hidden
            alertTimer.Tick += (s, e) => CheckAlert();
            Load += (s, e) => Start();
        }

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

        void ShowPage(int page)
        {
            for (int i = 0; i < 2; i++) pages[i].Visible = i == page;
            pageRow.Select(page);
            Fit();
            if (started) UpdateWifi();
        }

        int RowWidth { get { return S(400); } }

        Label AddLabel(string text, Color color, int top = 0, bool bold = false)
        {
            var l = new Label { Text = text, ForeColor = color, AutoSize = true, MaximumSize = new Size(RowWidth, 0), Margin = new Padding(0, S(top), 0, S(4)) };
            if (bold) l.Font = new Font(Font, FontStyle.Bold);
            into.Controls.Add(l);
            return l;
        }

        void Heading(string text) { AddLabel(text, theme.Text, 12, true); }

        ChoiceRow<T> AddRow<T>(IEnumerable<KeyValuePair<T, string>> choices, Action<T> pick)
        {
            var row = new ChoiceRow<T>(theme, S(36), S(4), choices, pick);
            row.Panel.Dock = DockStyle.None; row.Panel.Width = RowWidth;
            into.Controls.Add(row.Panel);
            return row;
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
            Func<string, FlowLayoutPanel, Func<Task>, Task> Section = async (name, column, add) =>
            {
                into = column;
                try { await add(); } catch (Exception e) { problems.Add(name + ": " + e.Message); }
                Fit();
            };
            await Section("Modes", left[0], BuildModes);
            await Section("Thermal mode", left[0], BuildThermal);
            await Section("Screen power saving", right[0], BuildScreenSaving);
            await Section("Automatic brightness", right[0], BuildAutoBrightness);
            await Section("Color", right[0], BuildColor);
            await Section("Wi-Fi", left[1], BuildWifi);
            await Section("Battery", left[1], BuildCharge);
            await Section("Charge alert", left[1], BuildAlert);
            await Section("Dell software", right[1], BuildDellSoftware);
            await Section("This app", right[1], BuildApp);
            into = right[1];
            BuildShortcuts();
            into = left[1];
            var report = AddRow(new[] { Choice(0, "Copy report"), Choice(1, "Hide to tray") }, async i =>
            {
                if (i == 1) { Hide(); return; }
                Say("Writing the report…", false);
                try { Clipboard.SetText(await Run(hw.Report)); Say("Report copied. It has no serial numbers.", false); }
                catch (Exception e) { Say(e.Message, true); }
            });
            report.Panel.Margin = new Padding(0, S(16), 0, S(6));
            Say(problems.Count == 0 ? "Ready." : string.Join("\n", problems), problems.Count > 0);
            SystemEvents.PowerModeChanged += PowerChanged;
            FollowCharger();
            await Poll();
        }

        ChoiceRow<string> modeRow;
        ChoiceRow<Guid> powerRow;
        ChoiceRow<bool> boostRow;
        ChoiceRow<int> rateRow, limitRow;
        Label modeNote;

        /// <summary>The one-click modes, then each setting they are made of. Changing one updates how all of them show.</summary>
        async Task BuildModes()
        {
            var now = await Run(() => Profile.Read(hw));
            Heading("Mode");
            modeRow = AddRow(Profile.All.Select(p => Choice(p.Name, p.Name)), ApplyMode);
            modeNote = AddLabel("", theme.Muted, 4);
            await BuildAutoMode("Switch to this mode on battery", "BatteryMode", false);
            await BuildAutoMode("Switch to this mode when plugged in", "PluggedMode", true);

            Heading("Windows power mode");
            var names = new[] { Choice(PowerModes.Efficiency, "Efficiency"), Choice(PowerModes.Balanced, "Balanced"), Choice(PowerModes.Performance, "Performance") };
            powerRow = AddRow(names, m => Apply(names.First(n => n.Key == m).Value + " power mode", () => hw.SetPowerMode(m), RefreshModes));

            if (now.Boost != null)
            {
                Heading("CPU boost");
                boostRow = AddRow(new[] { Choice(true, "On (faster)"), Choice(false, "Off (cooler, quieter)") }, on => Apply(on ? "CPU boost on" : "CPU boost off", () => hw.SetBoost(on), RefreshModes));
            }
            if (now.Limit != null)
            {
                Heading("CPU speed limit");
                limitRow = AddRow(new[] { Choice(0, "None"), Choice(3000, "3 GHz"), Choice(2000, "2 GHz"), Choice(1500, "1.5 GHz") }, mhz => Apply(mhz == 0 ? "No CPU speed limit" : "CPU speed limit", () => hw.SetSpeedLimit(mhz), RefreshModes));
            }
            if (now.Screen != null)
            {
                into = right[0];
                Heading("Screen refresh rate");
                var rates = RefreshRules.Choices(now.Screen).Select(r => Choice(r, r + " Hz"));
                rateRow = AddRow(new[] { Choice(0, "Auto") }.Concat(rates), hz => Apply(hz == 0 ? "Auto refresh rate" : hz + " Hz", () => hw.SetRefresh(hz), RefreshModes));
                AddLabel("Higher is smoother, lower saves battery. Auto uses " + now.Screen.Rates.Max() + " Hz plugged in and " + RefreshRules.Everyday(now.Screen.Rates) + " Hz on battery, while this app is running.", theme.Muted, 4);
            }
            ShowModes(now);

            var menu = tray.ContextMenuStrip.Items;
            menu.Insert(1, new ToolStripSeparator());
            for (int i = 0; i < Profile.All.Length; i++)
            {
                string name = Profile.All[i].Name;
                menu.Insert(2 + i, new ToolStripMenuItem(name + " mode", null, (s, e) => ApplyMode(name)));
            }
            menu.Insert(2 + Profile.All.Length, new ToolStripSeparator());
        }

        void ApplyMode(string name) { Apply(name + " mode", () => Profile.Named(name).Apply(hw), RefreshModes); }

        /// <summary>A mode to switch to whenever the charger is plugged in or pulled out.</summary>
        async Task BuildAutoMode(string heading, string option, bool pluggedIn)
        {
            string now = await Run(() => hw.GetOption(option));
            Heading(heading);
            ChoiceRow<string> row = null;
            row = AddRow(new[] { Choice("", "Off") }.Concat(Profile.All.Select(p => Choice(p.Name, p.Name))), name => Apply("Saving", () =>
            {
                hw.SetOption(option, name == "" ? null : name);
                if (name != "" && hw.PluggedIn == pluggedIn) Profile.Named(name).Apply(hw);
            }, async () =>
            {
                row.Select((await Run(() => hw.GetOption(option))) ?? "");
                await RefreshModes();
            }, name == "" ? "Automatic switching is off." : name + (pluggedIn ? " mode will follow the charger being plugged in." : " mode will follow the charger being pulled out.")));
            row.Select(now ?? "");
        }

        /// <summary>The keyboard shortcut: the next mode, announced from the tray because the window may be hidden.</summary>
        async void NextMode()
        {
            string title, text;
            try
            {
                var next = Profile.After(Profile.Match(await Run(() => Profile.Read(hw))));
                title = next.Name + " mode"; text = next.Note + ".";
                await Run(() => { next.Apply(hw); return 0; });
            }
            catch (Exception e) { title = "XPS Control"; text = e.Message; }
            tray.ShowBalloonTip(3000, title, text, ToolTipIcon.None);
            try { await RefreshModes(); } catch (Exception e) { Say(e.Message, true); }
        }

        async Task RefreshModes() { ShowModes(await Run(() => Profile.Read(hw))); }

        void ShowModes(ModeState now)
        {
            var mode = Profile.Match(now);
            if (modeRow == null || powerRow == null) return; // still being built
            modeRow.Select(mode == null ? "" : mode.Name, mode != null);
            if (limitRow != null) limitRow.Select(now.Limit ?? 0, now.Limit != null);
            int? hz = mode == null ? null : mode.RateFor(now.Screen);
            modeNote.Text = mode == null ? "Your own mix of the settings below." : mode.Note + (hz == null ? "." : ", " + hz + " Hz.");
            powerRow.Select(now.Power);
            if (boostRow != null) boostRow.Select(now.Boost == true, now.Boost != null);
            if (rateRow != null && now.Screen != null) rateRow.Select(now.Screen.Auto ? 0 : now.Screen.Current);
        }

        bool? wasPluggedIn;

        /// <summary>Follows the charger. Only changes anything if the owner chose a mode for it, or Auto refresh rate.</summary>
        async void FollowCharger()
        {
            bool pluggedIn = hw.PluggedIn, changed = wasPluggedIn != pluggedIn; // Windows also calls this when only the charge changed
            wasPluggedIn = pluggedIn;
            string error = null;
            if (changed)
                try
                {
                    var mode = Profile.Named(await Run(() => hw.GetOption(pluggedIn ? "PluggedMode" : "BatteryMode")));
                    if (mode != null) await Run(() => { mode.Apply(hw); return 0; });
                }
                catch (Exception e) { error = e.Message; }
            try
            {
                await Run(() => { hw.ApplyAutoRefresh(); return 0; });
                await RefreshModes();
            }
            catch (Exception e) { error = error ?? e.Message; }
            if (error != null) Say(error, true);
            if (alertTimer.Enabled) CheckAlert();
        }

        void CheckAlert()
        {
            float level = SystemInformation.PowerStatus.BatteryLifePercent;
            if (level <= 1 && alert.Due((int)Math.Round(level * 100), hw.PluggedIn))
                tray.ShowBalloonTip(10000, "Battery at " + Math.Round(level * 100) + "%", "You can unplug now. Stopping near 80% is easier on the battery.", ToolTipIcon.Info);
        }

        /// <summary>An Off and On row with a note, for a setting that is simply on or off.</summary>
        void AddSwitch(string heading, string what, string note, bool now, Func<bool> read, Action<bool> set)
        {
            Heading(heading);
            ChoiceRow<bool> row = null;
            row = AddRow(new[] { Choice(false, "Off"), Choice(true, "On") }, on => Apply("Changing " + what, () => set(on), async () => row.Select(await Run(read)),
                char.ToUpper(what[0]) + what.Substring(1) + (on ? " is on." : " is off.")));
            if (note != null) AddLabel(note, theme.Muted, 4);
            row.Select(now);
        }

        async Task BuildAutoBrightness()
        {
            var now = await Run(hw.ReadAutoBrightness);
            if (now != null) AddSwitch("Automatic brightness", "automatic brightness", "Follows the light in the room.", now.Value, () => hw.ReadAutoBrightness() == true, hw.SetAutoBrightness);
        }

        async Task BuildColor()
        {
            var now = await Run(hw.ReadColor);
            if (now == null) return;
            Heading("Screen color");
            ChoiceRow<string> row = null; Label note = null;
            Action<ColorState> show = s =>
            {
                row.Select(s == null ? "" : s.Mode, s != null);
                note.Text = "Accurate shows colors as intended in every app. HDR is for HDR video and games." + (s != null && s.Limited ? " Windows is limiting this now, probably because you are on battery." : "");
            };
            row = AddRow(now.Modes.Select(m => Choice(m, m)), m => Apply(m + " color", () => hw.SetColor(m), async () => show(await Run(hw.ReadColor))));
            note = AddLabel("", theme.Muted, 4);
            show(now);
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
            AddLabel("Helps when your router uses one name for all bands. If 5 GHz has its own name, join that instead.", theme.Muted, 4);
            row.Select(now.Band, now.Band != null);
        }

        async void UpdateWifi()
        {
            if (wifiNote == null || !pages[1].Visible) return;
            try { var now = await Run(hw.ReadWifi); if (now != null) wifiNote.Text = WifiBands.Describe(now); }
            catch (Exception) { } // the last reading stays; the next one may work
        }

        async Task BuildAlert()
        {
            if (await Run(hw.ReadCharge) != null) return; // a real charge limit is better
            bool now = await Run(() => hw.GetOption("ChargeAlert")) != null;
            AddSwitch("Alert at " + ChargeAlert.Level + "% charge", "the charge alert", "Tells you when to unplug. It cannot stop the charging.", now, () => hw.GetOption("ChargeAlert") != null, on =>
            {
                hw.SetOption("ChargeAlert", on ? "1" : null);
                Invoke((Action)(() => alertTimer.Enabled = on));
            });
            alertTimer.Enabled = now;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr window, int id);

        /// <summary>Ctrl+Alt+P. Windows only accepts this from the window's own thread.</summary>
        void ListenForShortcut(bool on)
        {
            const uint Alt = 1, Ctrl = 2, NoRepeat = 0x4000;
            UnregisterHotKey(Handle, 1);
            if (on && !RegisterHotKey(Handle, 1, Alt | Ctrl | NoRepeat, (uint)Keys.P)) throw new HardwareException("Another program already uses Ctrl+Alt+P.");
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x312) NextMode(); // WM_HOTKEY
            base.WndProc(ref m);
        }

        async Task BuildApp()
        {
            bool auto = await Run(hw.ReadAutostart), keys = await Run(() => hw.GetOption("Shortcut")) != null;
            AddSwitch("Start with Windows", "starting with Windows", "Installs this version in Program Files and starts it in the tray. After an update, click On again.", auto, hw.ReadAutostart, hw.SetAutostart);
            AddSwitch("Ctrl+Alt+P switches mode", "the shortcut", null, keys, () => hw.GetOption("Shortcut") != null, on =>
            {
                Invoke((Action)(() => ListenForShortcut(on)));
                hw.SetOption("Shortcut", on ? "1" : null);
            });
            if (keys) ListenForShortcut(true);
        }

        void PowerChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != Microsoft.Win32.PowerModes.Suspend && IsHandleCreated) BeginInvoke((Action)FollowCharger);
        }

        async Task BuildScreenSaving()
        {
            var now = await Run(hw.ReadScreenSaving);
            if (now == null) return;
            Heading("Screen power saving on battery (Intel)");
            string[] words = now.Max == 3 ? new[] { "Off", "Low", "Medium", "High" } : null;
            var levels = Enumerable.Range(0, now.Max + 1).Select(i => Choice(i, words != null ? words[i] : i == 0 ? "Off" : i.ToString()));
            ChoiceRow<int> row = null;
            row = AddRow(levels, l => Apply(l == 0 ? "Screen power saving off" : "Screen power saving", () => hw.SetScreenSaving(l), async () =>
            {
                var after = await Run(hw.ReadScreenSaving);
                row.Select(after == null ? 0 : after.Level, after != null);
            }));
            AddLabel("Dims the backlight and adjusts contrast to match. Off gives the truest picture.", theme.Muted, 4);
            row.Select(now.Level);
        }

        /// <summary>Things this app leaves to the BIOS and to Windows, one click away.</summary>
        void BuildShortcuts()
        {
            Heading("Shortcuts");
            AddRow(new[] { Choice(0, "BIOS menu…"), Choice(1, "Windows updates"), Choice(2, "Uninstall apps") }, i =>
            {
                if (i == 0)
                {
                    if (MessageBox.Show(this, "Restart into the BIOS menu now?\n\nSave your work first. Changes you make in that menu can stop Windows from starting, so only touch settings you know.",
                        "XPS Control", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.OK)
                        Apply("Restarting into the BIOS menu", hw.RestartToBios, () => Task.FromResult(0), "Restarting into the BIOS menu.");
                    return;
                }
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(i == 1 ? "ms-settings:windowsupdate" : "ms-settings:appsfeatures") { UseShellExecute = true }); }
                catch (Exception e) { Say(e.Message, true); }
            });
        }

        async Task BuildDellSoftware()
        {
            var now = await Run(hw.ReadDellSoftware);
            if (now == null) return;
            Heading("Dell's background software");
            var caption = AddLabel("", theme.Muted);
            ChoiceRow<bool> row = null;
            Action<DellSoftware> show = d =>
            {
                string size = d.Megabytes >= 1000 ? (d.Megabytes / 1000.0).ToString("0.0") + " GB" : d.Megabytes + " MB";
                caption.Text = d.Programs + " programs, about " + size + " of memory" + (d.Paused ? " still running" : "");
                row.Select(d.Paused);
            };
            row = AddRow(new[] { Choice(false, "Running"), Choice(true, "Paused") }, pause =>
            {
                if (pause && MessageBox.Show(this, "Pause Dell's update and support services?\n\nYou will not get driver and BIOS updates from Dell, or SupportAssist, until you choose Running again. Do not pause while Dell is installing an update.",
                    "XPS Control", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                Apply(pause ? "Pausing Dell's software" : "Restoring Dell's software", pause ? (Action)hw.PauseDellSoftware : hw.RestoreDellSoftware,
                    async () => show(await Run(hw.ReadDellSoftware)), pause ? "Dell's software is paused." : "Dell's software is running again.");
            });
            show(now);
        }

        async Task BuildThermal()
        {
            var now = await Run(hw.ReadThermal);
            if (now == null) return; // the battery section says where to look instead
            Heading("Dell thermal mode");
            ChoiceRow<Thermal> row = null;
            var all = new[] { Choice(Thermal.Quiet, "Quiet"), Choice(Thermal.Cool, "Cool"), Choice(Thermal.Balanced, "Balanced"), Choice(Thermal.Performance, "Ultra") };
            var names = all.Where(c => (now.Supported & c.Key) != 0).ToList();
            row = AddRow(names, m => Apply(names.First(n => n.Key == m).Value + " thermal mode", () => hw.SetThermal(m),
                async () => row.Select((await Run(hw.ReadThermal)).Current)));
            row.Select(now.Current);
        }

        async Task BuildCharge()
        {
            var now = await Run(hw.ReadCharge);
            string health = null;
            try { health = await Run(hw.ReadBatteryHealth); } catch (Exception) { } // some batteries do not say
            Heading("Battery");
            if (health != null) AddLabel(health, theme.Muted);
            if (now == null) { AddLabel("This laptop does not let apps set a charge limit. Look in the BIOS menu.", theme.Muted); return; }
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
                slider = AddSlider("Charge limit", ChargeRules.MinStop, ChargeRules.MaxStop, 5, 1,
                    v => caption.Text = "Stop charging at " + v + "%",
                    v => Apply(v + "% charge limit", () => hw.SetChargeLimit(v), refresh));
            }
            show(now);
        }

        /// <summary>Previews while moving; applies once the mouse is released or the keys have been still for a moment.</summary>
        TrackBar AddSlider(string name, int min, int max, int large, int small, Action<int> preview, Action<int> apply)
        {
            var t = new TrackBar { AccessibleName = name, Minimum = min, Maximum = max, LargeChange = large, SmallChange = small, TickStyle = TickStyle.None, AutoSize = false, Width = RowWidth, Height = S(30), Margin = Padding.Empty, BackColor = theme.Back };
            var settle = new System.Windows.Forms.Timer { Interval = 700 };
            // Scroll can also fire when the program moves the slider, so it only updates the caption.
            // A firmware write needs real input: a released mouse button, a slider key or the wheel.
            Action settleSoon = () => { settle.Stop(); settle.Start(); };
            var keys = new[] { Keys.Left, Keys.Right, Keys.Up, Keys.Down, Keys.PageUp, Keys.PageDown, Keys.Home, Keys.End };
            t.Scroll += (s, e) => preview(t.Value);
            t.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) settleSoon(); };
            t.KeyUp += (s, e) => { if (keys.Contains(e.KeyCode)) settleSoon(); };
            t.MouseWheel += (s, e) => settleSoon();
            settle.Tick += (s, e) => { if (Control.MouseButtons != MouseButtons.None) return; settle.Stop(); preview(t.Value); apply(t.Value); };
            into.Controls.Add(t);
            return t;
        }

        async Task Poll()
        {
            try
            {
                var p = SystemInformation.PowerStatus;
                if (p.BatteryLifePercent >= 0 && p.BatteryLifePercent <= 1)
                    battery.Text = hw.Model + "  ·  " + Math.Round(p.BatteryLifePercent * 100) + "% " + (p.PowerLineStatus == PowerLineStatus.Online ? "plugged in" : "on battery");
            }
            catch (Exception) { } // the model name stays; a missing battery reading must not stop the others
            if (polling || !Visible) return;
            polling = true;
            try { live.Text = await Run(hw.ReadLive); }
            catch (Exception) { live.Text = "Readings are not available."; }
            finally { polling = false; }
        }

        void Fit()
        {
            var a = Screen.PrimaryScreen.WorkingArea;
            var want = body.PreferredSize;
            int room = a.Height - S(60); // title bar and margins; a taller window scrolls
            AutoScroll = want.Height > room;
            ClientSize = new Size(want.Width + (AutoScroll ? SystemInformation.VerticalScrollBarWidth : 0), Math.Min(want.Height, room));
            Location = new Point(a.Right - Width - S(10), a.Bottom - Height - S(10));
        }

        void Popup() { Show(); Fit(); Activate(); }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!exiting && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); return; }
            SystemEvents.PowerModeChanged -= PowerChanged;
            UnregisterHotKey(Handle, 1);
            alertTimer.Stop(); timer.Stop(); tray.Visible = false; tray.Dispose();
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
                float? scale = s == null ? (float?)null : float.Parse(s.Substring(8), System.Globalization.CultureInfo.InvariantCulture);
                Application.Run(new MainForm(demo ? new DemoHardware(args.Contains("--locked")) : (IHardware)new DellHardware(), scale, args.Contains("--tray")));
                return 0;
            }
        }
    }

    static class SelfTest
    {
        public static int Run()
        {
            int failed = 0;
            Action<string, bool> Check = (name, ok) => { Console.WriteLine((ok ? "ok   " : "FAIL ") + name); if (!ok) failed++; };
            var f = ThermalFrame.Build(4096, 17, 19, 1, 4);
            Check("frame header", BitConverter.ToString(f, 0, 12) == "11-00-13-00-01-00-00-00-04-00-00-00");
            Check("untouched frame is an error", ThermalFrame.Status(f) == -3);
            Check("missing or short reply is an error", ThermalFrame.Status(null) != 0 && ThermalFrame.Status(new byte[8]) != 0);
            var r = new byte[4096];
            r[24] = 0x0F; r[28] = 0x04; r[30] = 0x01;
            var t = ThermalFrame.Parse(r);
            Check("reply status", ThermalFrame.Status(r) == 0);
            Check("reply modes", t.Supported == (Thermal)15 && t.Current == Thermal.Quiet);
            Check("acoustic setting carried over", ThermalFrame.AcousticBits(r) == 0x100);
            Check("fan list", Sensors.Fans(new byte[] { 0, 0xC4, 0x09, 1, 0, 0, 0xFF, 9, 9 }) == "type 0=2500 rpm; type 1=0 rpm");
            Check("temperature list", Sensors.Temperatures(new byte[] { 3, 45, 0xFB, 100, 0, 0xFF }) == "type 3=45 C (-5 to 100)");
            Check("absent or cut-off sensor lists", Sensors.Fans(null) == "none" && Sensors.Fans(new byte[] { 0, 1 }) == "none" && Sensors.Temperatures(new byte[] { 0xFF }) == "none");
            var table = new List<byte> { 1, 6, 0, 0, 1, 2, 65, 66, 0, 67, 0, 0 };                       // a structure with strings
            table.AddRange(new byte[] { 0xDA, 23, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x43, 3, 0x20, 1, 5, 0, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0 });
            table.AddRange(new byte[] { 0xDA, 17, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x4A, 3, 0x30, 1, 0, 0, 0, 0, 127, 4, 0, 0, 0, 0 });
            var tokens = Tokens.Parse(table.ToArray());
            Check("token tables", tokens.Count == 2 && tokens[0x343].Item1 == 0x120 && tokens[0x343].Item2 == 5 && tokens[0x34A].Item1 == 0x130);
            Check("no or damaged token table", Tokens.Parse(null).Count == 0 && Tokens.Parse(new byte[] { 0xDA, 200, 0, 0, 0 }).Count == 0 && Tokens.Parse(new byte[8]).Count == 0);
            table.AddRange(new byte[] { 0xDA, 17, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x41, 3, 0xFF, 0xFF, 0, 0, 0, 0 });
            Check("unusable token ignored", !Tokens.Parse(table.ToArray()).ContainsKey(0x341));
            Check("XPS 13 reply is unsupported", ThermalFrame.Status(new byte[] { 17, 0, 19, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFE, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }) == -2);
            Check("XPS 13 temperatures", Readings.Warmest(new[] { 41, 41, 41, 0, 29, 46, 34, 0, 32, 35, 46, 0 }) == 46 && Readings.Warmest(new[] { 0, 0, 255 }) == null);
            Check("battery health", Readings.Health(50000, 45000, null) == "Battery health 90% (45.0 of 50.0 Wh)" && Readings.Health(0, 45000, 3) == null);
            Check("saved service round trip", SavedService.Read(SavedService.Write("Auto", "Running")).Equals(Tuple.Create("Automatic", true)) &&
                SavedService.Read(SavedService.Write("Manual", "Stopped")).Equals(Tuple.Create("Manual", false)));
            Check("damaged saved service ignored", SavedService.Read(null) == null && SavedService.Read("Boot|Running") == null && SavedService.Read("x") == null);
            Check("fan calls limited to reads", DiagRead.Allowed(0xfea3) && DiagRead.Allowed(0x02a3) && DiagRead.Allowed(0x10a3) &&
                !new uint[] { 0x01a3, 0x30a3, 0x31a3, 0x34a3, 0x35a3, 0 }.Any(DiagRead.Allowed));
            Check("fan answers", DiagRead.Failed(0xffff, 0x02a3) && DiagRead.Failed(0x02a3, 0x02a3) && !DiagRead.Failed(2600, 0x02a3));
            Check("token list text", Tokens.List(tokens) == "0343@0120=0005 034A@0130=0000" && Tokens.List(Tokens.Parse(null)) == "none");
            var panel = new RefreshState { Current = 60, Rates = new List<int> { 30, 48, 60, 75, 100, 120 } };
            Check("refresh choices", RefreshRules.Choices(panel).SequenceEqual(new[] { 60, 120 }) && RefreshRules.Everyday(new[] { 48, 59, 144 }) == 59);
            Check("auto refresh follows the charger", RefreshRules.AutoRate(panel.Rates, true) == 120 && RefreshRules.AutoRate(panel.Rates, false) == 60);
            Func<Guid, bool?, int, bool, string> mode = (p, b, hz, auto) =>
            {
                var m = Profile.Match(new ModeState { Power = p, Boost = b, Screen = new RefreshState { Current = hz, Auto = auto, Rates = panel.Rates } });
                return m == null ? "none" : m.Name;
            };
            Check("modes recognised", mode(PowerModes.Efficiency, false, 60, false) == "Quiet" && mode(PowerModes.Balanced, true, 100, false) == "Balanced" && mode(PowerModes.Performance, true, 120, false) == "Turbo");
            Check("other mixes are no mode", mode(PowerModes.Performance, true, 60, false) == "none" && mode(PowerModes.Efficiency, true, 60, false) == "none");
            Check("a speed limit must match the mode", Profile.Match(new ModeState { Power = PowerModes.Performance, Boost = true, Limit = 2000 }) == null && Profile.Match(new ModeState { Power = PowerModes.Efficiency, Boost = false, Limit = 2000 }) == Profile.Named("Quiet"));
            Check("shortcut order", Profile.After(null).Name == "Balanced" && Profile.After(Profile.Named("Balanced")).Name == "Turbo" && Profile.After(Profile.Named("Turbo")).Name == "Quiet");
            var alert = new ChargeAlert();
            Check("charge alert once per charge", !alert.Due(79, true) && alert.Due(80, true) && !alert.Due(81, true) && !alert.Due(78, true) && !alert.Due(80, true) && !alert.Due(80, false) && alert.Due(80, true));
            var bands = WifiBands.Choices(new[] { "1. No Preference", "2. Prefer 2.4GHz band", "3. Prefer 5GHz band", "4. Prefer 6GHz band", "5. Prefer 5GHz + 6GHz band" }, new[] { "0", "1", "2", "3", "4" }); // the DX13260's card
            Check("Wi-Fi bands", string.Join(" ", bands.Select(b => b.Key + "=" + b.Value)) == "0=Any band 2=5 GHz 4=5 + 6 GHz" && WifiBands.Choices(null, null).Count == 0 && WifiBands.Choices(new[] { "Prefer 5GHz" }, new[] { "2; calc" }).Count == 0);
            Check("Wi-Fi text", WifiBands.Describe(new WifiState { Down = 244, Up = 122 }).Contains("low") && !WifiBands.Describe(new WifiState { Down = 1201, Up = 1201 }).Contains("low") && WifiBands.Describe(new WifiState()) == "Not connected.");
            var seen = ScreenColor.Parse(0x59); // as the DX13260 answers on battery
            Check("color state", seen.Mode == "Standard" && seen.Limited && seen.Modes.Count == 3 && ScreenColor.Parse(0x71).Mode == "HDR" && ScreenColor.Parse(0xD1).Mode == "Accurate" && ScreenColor.Parse(1) == null);
            var task = new System.Xml.XmlDocument();
            task.LoadXml(Autostart.Xml("S-1-5-21-1", @"C:\Program Files\A & B\X.exe").Substring(41));
            Check("startup task", task.GetElementsByTagName("Command")[0].InnerText == @"C:\Program Files\A & B\X.exe" && task.GetElementsByTagName("DisallowStartIfOnBatteries")[0].InnerText == "false" && Autostart.Folder.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
            Check("auto refresh and missing boost do not block a mode", mode(PowerModes.Performance, true, 60, true) == "Turbo" && mode(PowerModes.Efficiency, null, 60, false) == "Quiet");
            var demo = new DemoHardware(true);
            bool each = true;
            foreach (var p in Profile.All) { p.Apply(demo); each &= Profile.Match(Profile.Read(demo)) == p; }
            Check("each mode shows as itself once set", each);
            var ask = IntelScreen.Ask();
            Check("Intel question", ask.Length == 44 && BitConverter.ToInt32(ask, 0) == 44 && ask[12] == 4 && ask[20] == 16 && ask[40] == 1);
            ask[16] = 1; ask[25] = 1; ask[26] = 3; ask[27] = 3; // as the DX13260 answers on battery
            var off = IntelScreen.Change(ask, 0); var low = IntelScreen.Change(ask, 1);
            Check("Intel answer and changes", IntelScreen.Parse(ask).Level == 3 && IntelScreen.Parse(ask).Max == 3 && IntelScreen.Parse(off).Level == 0 && IntelScreen.Parse(low).Level == 1 && ask[27] == 3 && IntelScreen.Parse(new byte[44]) == null);
            Check("Dell tool answers", DellAnswer.Read("0:\r\n   Name: Telemetry.State\r\n   Value: False\r\n   SupportedValues: [ True, False ]\r\n   IsReadOnly: False\r\n\r\nProgram exited with return code: 0") == "False [ True, False ]" &&
                DellAnswer.Read("An unexpected error occurred.\r\nAccess to internal settings property \"ThermalMode\" is denied\r\n\r\nProgram exited with return code: 1") == "An unexpected error occurred. Access to internal settings property \"ThermalMode\" is denied" && DellAnswer.Read(null) == "no answer");
            // Walk every limit to every other, checking each intermediate state Dell would see.
            bool legal = true;
            for (int from = 55; from <= 100; from++)
                for (int to = 55; to <= 100; to++)
                {
                    int start = ChargeRules.StartFor(from), stop = from, ns = ChargeRules.StartFor(to);
                    if (ChargeRules.StopFirst(ns, stop)) { stop = to; legal &= stop - start >= 5; start = ns; }
                    else { start = ns; legal &= stop - start >= 5; stop = to; }
                    legal &= start >= 50 && start <= 95 && stop - start >= 5;
                }
            Check("charge limits legal at every step", legal);
            return failed;
        }
    }
}
