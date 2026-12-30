using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

// Some tools run as admin, so no DLL may ever load from the app's own folder, where any program could have put it.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly: System.Reflection.AssemblyTitle("XPS Control")] // the name Windows shows for the program
[assembly: System.Reflection.AssemblyProduct("XPS Control")]
[assembly: System.Reflection.AssemblyVersion(XpsControl.App.Version)]

namespace XpsControl
{
    static class App { public const string Version = "0.13.0"; }

    /// <summary>A failure whose message is fit to show to the user.</summary>
    class HardwareException : Exception { public HardwareException(string m) : base(m) { } }

    [Flags] enum Thermal { None = 0, Balanced = 1, Cool = 2, Quiet = 4, Performance = 8 }

    class ThermalState { public Thermal Supported, Current; }

    class ChargeState
    {
        public string Mode;                 // firmware token
        public List<string> Supported = new List<string>();
        public int? Start, Stop;            // only meaningful for "Custom"
    }

    /// <summary>One group of background programs. Paused: this app holds the settings needed to restore them.</summary>
    class SoftwareState { public int Services, Running, Programs; public long Megabytes; public bool Paused; }

    /// <summary>Refresh rates the main screen offers at its current size. Auto: this app follows the charger. Dynamic: Windows speeds up while scrolling.</summary>
    class RefreshState { public const int Dynamically = -1; public int Current; public bool Auto, Dynamic, CanBeDynamic; public bool Managed { get { return Auto || Dynamic; } } public List<int> Rates = new List<int>(); }

    /// <summary>Intel's power saving for the built-in screen while on battery. Level 0 is off.</summary>
    class ScreenSaving { public int Level, Max; }

    /// <summary>How Windows treats color on the built-in screen. Limited: Windows is holding the choice back for now.</summary>
    class ColorState { public string Mode; public bool Limited; public List<string> Modes = new List<string>(); }

    /// <summary>Down and Up are link speeds in Mbps, 0 when not connected. Bands: the driver's value, then its label.</summary>
    class WifiState { public int Index, Down, Up; public string Band; public List<KeyValuePair<string, string>> Bands = new List<KeyValuePair<string, string>>(); }

    /// <summary>One set of live figures; null where the laptop does not say. Watts are below 0 while the battery drains.</summary>
    class LiveState
    {
        public double? Cpu, Ghz, Gpu, Temperature, Watts, Memory, MemoryTotal, Mbps, Fan;

        public override string ToString()
        {
            Func<string, double?, string, string> f = (name, v, unit) => name + " " + (v == null ? "none" : v.Value.ToString("0.0", CultureInfo.InvariantCulture) + unit);
            return string.Join("; ", f("CPU", Cpu, "%"), f("at", Ghz, " GHz"), f("graphics", Gpu, "%"), f("warmest", Temperature, " C"), f("battery", Watts, " W"),
                f("memory", Memory, " GB"), f("of", MemoryTotal, " GB"), f("network", Mbps, " Mbps"), f("fan", Fan, " rpm"));
        }
    }

    interface IHardware
    {
        int? ReadBrightness();              // percent; null: no built-in screen
        void SetBrightness(int percent);
        bool PluggedIn { get; }
        bool? ReadAutoBrightness();         // null: no light sensor
        void SetAutoBrightness(bool on);
        ColorState ReadColor();             // null: the screen or this Windows version offers no choice
        void SetColor(string mode);
        WifiState ReadWifi();               // null: no Wi-Fi card
        void SetWifiBand(string value);
        bool ReadAutostart();
        void SetAutostart(bool on);
        string GetOption(string name);      // this app's own choices; null: not set
        void SetOption(string name, string value);
        RefreshState ReadRefresh();         // null: the screen has only one rate
        void SetRefresh(int hz);            // 0 turns on Auto, RefreshState.Dynamically Windows' own dynamic rate
        void ApplyAutoRefresh();            // does nothing unless Auto is on
        ScreenSaving ReadScreenSaving();    // null: no Intel driver, or the screen has no such control
        void SetScreenSaving(int level);
        void RestartToBios();
        uint? ReadPlanSetting(PlanSetting s, bool pluggedIn); // null: Windows does not have the setting
        void SetPlanSetting(PlanSetting s, bool pluggedIn, uint value);
        List<KeyValuePair<PresenceSwitch, bool>> ReadPresence(); // null: no presence sensor
        void SetPresence(PresenceSwitch s, bool on);
        TouchpadState ReadTouchpad();       // null: no precision touchpad
        void SetTouchpad(Action<TouchpadState> change);
        bool? ReadSuggestions();            // null: the app runs as somebody else
        void SetSuggestions(bool shown);
        bool? ReadContrast();               // null: no Intel driver, or the screen has no such control
        void SetContrast(bool on);
        GameState ReadGames();              // null: Intel's driver offers nothing for games
        void SetFrameLimit(int fps);        // 0 turns it off
        void SetLowLatency(bool on);
        string Model { get; }
        ThermalState ReadThermal();         // null: the laptop has no such control
        void SetThermal(Thermal mode);
        ChargeState ReadCharge();           // null: the laptop has no such control
        void SetChargeMode(string token);
        void SetChargeLimit(int stop);
        Guid PlanId { get; }
        string ScreenId { get; }
        uint? BoostLevel(bool ac);
        void SetBoostLevel(bool ac, uint level);
        Guid ReadPowerMode();
        void SetPowerMode(Guid mode);
        bool? ReadBoost();                  // null: Windows does not offer the setting. Like the power mode, for the power source in use
        void SetBoost(bool on);
        LiveState ReadLive();               // cheap enough to repeat every few seconds
        string ReadBatteryHealth();         // null: the battery does not say
        int? ReadBatteryLeft();             // mWh; null: plugged in, or no battery
        BatteryHistory ReadBatteryHistory(); // null: no battery. Takes a second or two, like the next one
        AppPowerList[] ReadAppPower();      // the last day, then the last week. Windows gives it to admins only
        string LatestRelease();             // goes online, so only when the owner asks. null: nothing released yet
        ColorTuning ReadTuning();           // null: no Intel driver with these controls
        void SetTuning(ColorTuning t);
        SoundState ReadSound();             // null: no sound device
        void SetVolume(bool microphone, int percent);
        void SetMute(bool microphone, bool mute);
        SoftwareState ReadSoftware(SoftwareGroup g); // null: none installed
        void PauseSoftware(SoftwareGroup g);
        void RestoreSoftware(SoftwareGroup g);
        List<StartupApp> ReadStartupApps(); // only what is not part of Windows or a driver
        void SetStartupApp(StartupApp a, bool on);
        UpdateList CheckUpdates();          // goes online, so only when the owner asks
        string Report();
    }

    /// <summary>Byte layout of Dell's SMBIOS calling interface, and of its thermal modes (class 17, select 19).</summary>
    static class ThermalFrame
    {
        public static byte[] Build(int size, ushort cls, ushort select, uint arg1, uint arg2)
        {
            var b = new byte[size];
            BitConverter.GetBytes(cls).CopyTo(b, 0);
            BitConverter.GetBytes(select).CopyTo(b, 2);
            BitConverter.GetBytes(arg1).CopyTo(b, 4);
            BitConverter.GetBytes(arg2).CopyTo(b, 8);
            // Pre-filled status: firmware that ignores the call leaves it as an error.
            BitConverter.GetBytes(-3).CopyTo(b, 20);
            return b;
        }

        public static int Status(byte[] b) { return b != null && b.Length >= 36 ? BitConverter.ToInt32(b, 20) : -3; }

        public static ThermalState Parse(byte[] b)
        {
            var supported = (Thermal)(BitConverter.ToInt32(b, 24) & 0xF);
            int current = BitConverter.ToInt32(b, 28) & 0xF;
            foreach (Thermal t in new[] { Thermal.Balanced, Thermal.Cool, Thermal.Quiet, Thermal.Performance })
                if ((current & (int)t) != 0) return new ThermalState { Supported = supported, Current = t };
            return new ThermalState { Supported = supported };
        }

        /// <summary>The acoustic-controller setting, carried over so that a mode change leaves it alone.</summary>
        public static uint AcousticBits(byte[] b) { return (uint)((BitConverter.ToInt32(b, 28) >> 16) & 0xF) << 8; }
    }

    /// <summary>Decoders for the sensor lists of Dell's DDV interface. Each list ends with 0xFF.</summary>
    static class Sensors
    {
        public static string Fans(byte[] b)
        {
            var found = new List<string>();
            for (int i = 0; b != null && i + 3 <= b.Length && b[i] != 0xFF; i += 3)
                found.Add("type " + b[i] + "=" + BitConverter.ToUInt16(b, i + 1) + " rpm");
            return found.Count == 0 ? "none" : string.Join("; ", found);
        }

        public static string Temperatures(byte[] b)
        {
            var found = new List<string>();
            for (int i = 0; b != null && i + 5 <= b.Length && b[i] != 0xFF; i += 5)
                found.Add("type " + b[i] + "=" + (sbyte)b[i + 1] + " C (" + (sbyte)b[i + 2] + " to " + (sbyte)b[i + 3] + ")");
            return found.Count == 0 ? "none" : string.Join("; ", found);
        }
    }

    /// <summary>Finds Dell's settings tokens in the SMBIOS tables (type 0xDA).</summary>
    static class Tokens
    {
        public static readonly Dictionary<int, string> Charging = new Dictionary<int, string>
        {
            { 0x341, "PrimAC" }, { 0x342, "Adaptive" }, { 0x343, "Custom" }, { 0x346, "Standard" },
            { 0x347, "Express" }, { 0x349, "Start" }, { 0x34A, "Stop" }
        };

        /// <summary>Token id to (location, value). The location is what the firmware call takes.</summary>
        public static Dictionary<int, Tuple<int, int>> Parse(byte[] t)
        {
            var found = new Dictionary<int, Tuple<int, int>>();
            for (int i = 0; t != null && i + 4 <= t.Length && t[i + 1] >= 4;)
            {
                int end = Math.Min(t.Length, i + t[i + 1]);
                if (t[i] == 0xDA)
                    for (int k = i + 11; k + 6 <= end; k += 6)
                    {
                        int id = BitConverter.ToUInt16(t, k);
                        if (id == 0xFFFF) break;
                        if (BitConverter.ToUInt16(t, k + 2) == 0xFFFF) continue; // listed, but not usable on this laptop
                        found[id] = Tuple.Create((int)BitConverter.ToUInt16(t, k + 2), (int)BitConverter.ToUInt16(t, k + 4));
                    }
                // Skip the strings that follow each structure; a double zero ends them.
                for (i = end; i + 1 < t.Length && (t[i] != 0 || t[i + 1] != 0); i++) { }
                i += 2;
            }
            return found;
        }

        public static string List(Dictionary<int, Tuple<int, int>> tokens)
        {
            return tokens.Count == 0 ? "none" : string.Join(" ", tokens.OrderBy(t => t.Key).Select(t => t.Key.ToString("X4") + "@" + t.Value.Item1.ToString("X4") + "=" + t.Value.Item2.ToString("X4")));
        }
    }

    static class ChargeRules
    {
        public const int MinStop = 55, MaxStop = 100;
        /// <summary>Dell needs start 50-95, stop 55-100 and 5 points between; 10 avoids constant topping up.</summary>
        public static int StartFor(int stop) { return Math.Min(95, Math.Max(50, stop - 10)); }
        /// <summary>Stop goes first when raising, so start never overtakes the stored stop.</summary>
        public static bool StopFirst(int newStart, int? oldStop) { return oldStop == null || newStart > oldStop - 5; }
    }

    /// <summary>Saved form of a service's settings, such as "Auto|Running".</summary>
    static class SavedService
    {
        public static string Write(string startMode, string state) { return startMode + "|" + (state == "Running" ? "Running" : "Stopped"); }

        /// <summary>Start mode in the words ChangeStartMode takes; null when the saved text is not one this app wrote.</summary>
        public static Tuple<string, bool> Read(string saved)
        {
            var f = (saved ?? "").Split('|');
            if (f.Length != 2 || (f[0] != "Auto" && f[0] != "Manual" && f[0] != "Disabled")) return null;
            return Tuple.Create(f[0] == "Auto" ? "Automatic" : f[0], f[1] == "Running");
        }
    }

    static class Readings
    {
        /// <summary>The warmest believable sensor. Unused Intel zones report 0.</summary>
        public static int? Warmest(IEnumerable<int> zones)
        {
            var real = zones.Where(z => z > 0 && z < 125).ToList();
            return real.Count == 0 ? (int?)null : real.Max();
        }

        /// <summary>Battery flow in watts from Windows' SYSTEM_BATTERY_STATE, below 0 while draining; null without a battery.</summary>
        public static double? BatteryWatts(byte[] b)
        {
            if (b == null || b.Length < 32 || b[1] == 0) return null;
            int rate = BitConverter.ToInt32(b, 16);
            return rate == int.MinValue ? (double?)null : rate / 1000.0;
        }

        /// <summary>What is left in the battery, in mWh, from the same state; null while plugged in or without a battery.</summary>
        public static int? BatteryLeft(byte[] b)
        {
            if (b == null || b.Length < 32 || b[0] != 0 || b[1] == 0) return null;
            int left = BitConverter.ToInt32(b, 12);
            return left <= 0 ? (int?)null : left;
        }

        public static string Health(double design, double full, int? cycles)
        {
            if (design <= 0 || full <= 0) return null;
            return "Battery health " + Math.Min(100, Math.Round(100 * full / design)) + "% (" + (full / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " of " +
                (design / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " Wh)" + (cycles > 0 ? ", " + cycles + " cycles" : "");
        }
    }

    /// <summary>Dell's diagnostics calls. Neighbouring codes change fan control, so only these reads may ever be sent.</summary>
    static class DiagRead
    {
        public const uint Signature = 0xfea3, FanSpeed = 0x02a3, Temperature = 0x10a3;
        public static bool Allowed(uint code) { return code == Signature || code == FanSpeed || code == Temperature; }
        public static bool Failed(uint eax, uint code) { return (eax & 0xFFFF) == 0xFFFF || eax == code; }
    }

    static class PowerModes
    {
        public static readonly Guid Efficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
        public static readonly Guid Balanced = Guid.Empty;
        public static readonly Guid Performance = new Guid("ded574b5-45a0-4f42-8737-46345c09c238");
    }

    static class RefreshRules
    {
        /// <summary>60 Hz, or the nearest rate the screen has.</summary>
        public static int Everyday(IEnumerable<int> rates) { return rates.OrderBy(r => Math.Abs(r - 60)).ThenByDescending(r => r).First(); }
        public static int AutoRate(IEnumerable<int> rates, bool pluggedIn) { return pluggedIn ? rates.Max() : Everyday(rates); }
        /// <summary>The rates worth a button: everyday, highest, and whatever is set now.</summary>
        public static List<int> Choices(RefreshState s) { return new[] { Everyday(s.Rates), s.Rates.Max(), s.Current }.Distinct().OrderBy(r => r).ToList(); }
    }

    enum ScreenRate { Keep, Everyday, Highest }

    /// <summary>Prefer: the mode the owner last picked for this power source, which settles it when two modes are alike.</summary>
    class ModeState { public bool PluggedIn; public Guid Power; public bool? Boost; public RefreshState Screen; public string Prefer; }

    /// <summary>The boost modes a power plan had before this app turned boost off: plugged in, then on battery.</summary>
    static class SavedBoost
    {
        /// <summary>2 is Windows' usual "aggressive" mode, used where nothing was saved.</summary>
        public static Tuple<uint, uint> Read(string saved)
        {
            uint ac, dc;
            var f = (saved ?? "").Split('|');
            if (f.Length != 2 || !uint.TryParse(f[0], out ac) || !uint.TryParse(f[1], out dc)) ac = dc = 2;
            return Tuple.Create(ac == 0 ? 2 : ac, dc == 0 ? 2 : dc);
        }

        /// <summary>Changes one side and keeps the other.</summary>
        public static string With(string saved, bool pluggedIn, uint mode) { var old = Read(saved); return pluggedIn ? mode + "|" + old.Item2 : old.Item1 + "|" + mode; }
    }

    /// <summary>One-click modes: a power mode, a refresh rate and CPU boost. Boost can be switched afterwards without leaving the mode; null leaves it alone.</summary>
    class Profile
    {
        public string Name; public Guid Power; public bool? Boost; public ScreenRate Screen;

        public static Profile[] Defaults()
        {
            return new[]
            {
                new Profile { Name = "Quiet", Power = PowerModes.Efficiency, Boost = false, Screen = ScreenRate.Everyday },
                new Profile { Name = "Balanced", Power = PowerModes.Balanced, Boost = true, Screen = ScreenRate.Keep },
                new Profile { Name = "Performance", Power = PowerModes.Performance, Boost = true, Screen = ScreenRate.Highest }
            };
        }

        public static Profile[] All = Defaults();

        public string Note { get { return NoteWith(Boost); } }

        /// <summary>What the mode is, with boost as it is now.</summary>
        public string NoteWith(bool? boost)
        {
            string power = Power == PowerModes.Efficiency ? "Efficiency" : Power == PowerModes.Performance ? "Performance" : "Balanced";
            return power + " power" + (boost == null ? "" : boost.Value ? ", boost on" : ", boost off");
        }

        /// <summary>The owner's own version of a mode, as text for the registry.</summary>
        public string Save() { return Power + "|" + (Boost == null ? "-" : Boost.Value ? "1" : "0") + "|" + (int)Screen; }

        /// <summary>Null when the text is not something Save wrote.</summary>
        public static Profile Parse(string name, string saved)
        {
            var f = (saved ?? "").Split('|');
            Guid power; int screen;
            if (f.Length != 3 || !Guid.TryParse(f[0], out power) || (f[1] != "0" && f[1] != "1" && f[1] != "-") || !int.TryParse(f[2], out screen)) return null;
            if (power != PowerModes.Efficiency && power != PowerModes.Balanced && power != PowerModes.Performance) return null;
            if (!Enum.IsDefined(typeof(ScreenRate), screen)) return null;
            return new Profile { Name = name, Power = power, Boost = f[1] == "-" ? (bool?)null : f[1] == "1", Screen = (ScreenRate)screen };
        }

        /// <summary>Where the choice of mode for each power source is kept.</summary>
        public static string Slot(bool pluggedIn) { return pluggedIn ? "PluggedMode" : "BatteryMode"; }

        const string Renamed = "Performance", Before = "Turbo"; // until 0.10

        /// <summary>The names under which a mode may have been saved, today's first.</summary>
        public static string[] SavedAs(string name) { return name == Renamed ? new[] { Renamed, Before } : new[] { name }; }

        public static void Load(IHardware hw) { All = Defaults().Select(d => SavedAs(d.Name).Select(n => Parse(d.Name, hw.GetOption("Mode " + n))).FirstOrDefault(p => p != null) ?? d).ToArray(); }

        public static Profile Named(string name) { return All.FirstOrDefault(p => p.Name == (name == Before ? Renamed : name)); }

        /// <summary>The next mode for the keyboard shortcut. Any other mix of settings goes to Balanced first.</summary>
        public static Profile After(Profile now) { return now == null ? Named("Balanced") : All[(Array.IndexOf(All, now) + 1) % All.Length]; }

        /// <summary>The rate this mode sets; null when it leaves the screen alone. Auto and Dynamic always win.</summary>
        public int? RateFor(RefreshState s)
        {
            if (s == null || s.Managed || Screen == ScreenRate.Keep) return null;
            return Screen == ScreenRate.Highest ? s.Rates.Max() : RefreshRules.Everyday(s.Rates);
        }

        public static ModeState Read(IHardware hw) { return new ModeState { PluggedIn = hw.PluggedIn, Power = hw.ReadPowerMode(), Boost = hw.ReadBoost(), Screen = hw.ReadRefresh(), Prefer = hw.GetOption(Slot(hw.PluggedIn)) }; }

        /// <summary>The mode the laptop is in now; null for any other mix of settings. Boost only settles it between two that are otherwise alike.</summary>
        public static Profile Match(ModeState s)
        {
            var fits = All.Where(p => p.Power == s.Power && (p.RateFor(s.Screen) == null || p.RateFor(s.Screen) == s.Screen.Current)).ToList();
            return fits.FirstOrDefault(p => p == Named(s.Prefer)) ?? fits.FirstOrDefault(p => p.Boost == s.Boost) ?? fits.FirstOrDefault();
        }

        /// <summary>Tries every part, so that one refusal does not stop the others, then names what failed.</summary>
        public void Apply(IHardware hw)
        {
            var problems = new List<string>();
            Action<Action> Try = step => { try { step(); } catch (Exception e) { problems.Add(e.Message); } };
            Try(() => Originals.Power(hw, Power));
            Try(() => { if (Boost != null && hw.ReadBoost() != null) Originals.Boost(hw, Boost.Value); });
            Try(() => { int? hz = RateFor(hw.ReadRefresh()); if (hz != null) Originals.Rate(hw, hz.Value); });
            if (problems.Count > 0) throw new HardwareException(Name + " mode is only partly set. " + string.Join(" ", problems));
        }

        /// <summary>Puts back settings read earlier, also when they were the owner's own mix.</summary>
        public static void Restore(IHardware hw, ModeState s)
        {
            new Profile { Name = "The earlier", Power = s.Power, Boost = s.Boost, Screen = ScreenRate.Keep }.Apply(hw);
            var now = hw.ReadRefresh();
            if (now != null && !now.Managed && s.Screen != null && !s.Screen.Managed && now.Current != s.Screen.Current) Originals.Rate(hw, s.Screen.Current);
        }
    }

    /// <summary>One-click display profiles: a color mode and Intel's screen power saving that belong together.</summary>
    class Look
    {
        public string Name, Note, Color; public bool Saver; public int Saving; // of 3; other scales are matched by Level

        public static readonly Look[] All =
        {
            new Look { Name = "Everyday", Color = ScreenColor.Standard, Saving = 1, Note = "Standard color, light power saving on battery." },
            new Look { Name = "True color", Color = ScreenColor.Accurate, Saving = 0, Note = "Colors as intended in every app, no power saving." },
            new Look { Name = "Movie", Color = ScreenColor.Hdr, Saving = 0, Note = "HDR on, no power saving. Uses more battery." },
            new Look { Name = "Saver", Color = ScreenColor.Standard, Saving = 3, Saver = true, Note = "Standard color, strongest power saving on battery, 60 Hz." }
        };

        /// <summary>The profiles this screen can show. Without a choice of color or power saving there is nothing to combine.</summary>
        public static List<Look> For(ColorState color, ScreenSaving saving)
        {
            if (color == null && saving == null) return new List<Look>();
            return All.Where(l => color == null ? l.Color == ScreenColor.Standard : color.Modes.Contains(l.Color)).ToList();
        }

        public int Level(int max) { return (int)Math.Ceiling(Saving * max / 3.0); }

        public static Look Match(ColorState color, ScreenSaving saving, RefreshState screen)
        {
            return For(color, saving).FirstOrDefault(l => (color == null || color.Mode == l.Color) && (saving == null || saving.Level == l.Level(saving.Max)) &&
                (!l.Saver || screen == null || screen.Managed || screen.Current == RefreshRules.Everyday(screen.Rates)));
        }

        /// <summary>Tries every part, then names what failed. Only Saver touches the refresh rate, and Auto wins over it.</summary>
        public void Apply(IHardware hw)
        {
            var problems = new List<string>();
            Action<Action> Try = step => { try { step(); } catch (Exception e) { problems.Add(e.Message); } };
            Try(() => { var c = hw.ReadColor(); if (c != null && c.Mode != Color) hw.SetColor(Color); });
            Try(() => { var s = hw.ReadScreenSaving(); if (s != null && s.Level != Level(s.Max)) hw.SetScreenSaving(Level(s.Max)); });
            if (Saver) Try(() => { var r = hw.ReadRefresh(); if (r != null && !r.Managed && r.Current != RefreshRules.Everyday(r.Rates)) Originals.Rate(hw, RefreshRules.Everyday(r.Rates)); });
            if (problems.Count > 0) throw new HardwareException(Name + " is only partly set. " + string.Join(" ", problems));
        }
    }

    /// <summary>Live figures from Windows' own performance counters. One query stays open, so repeating it is cheap.</summary>
    class Counters
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr items);

        readonly IntPtr query;
        readonly Dictionary<string, IntPtr> counters = new Dictionary<string, IntPtr>();

        public Counters(params string[] paths)
        {
            if (PdhOpenQueryW(null, IntPtr.Zero, out query) != 0) return;
            foreach (string path in paths)
            {
                IntPtr c;
                if (PdhAddEnglishCounterW(query, path, IntPtr.Zero, out c) == 0) counters[path] = c; // a counter this laptop lacks is left out
            }
            Collect();
        }

        public void Collect() { if (counters.Count > 0) PdhCollectQueryData(query); }

        /// <summary>The value of every instance behind the path; empty when there is none yet.</summary>
        public List<double> Read(string path)
        {
            const uint AsDouble = 0x200, NoCap = 0x8000, MoreData = 0x800007D2;
            const int ItemSize = 24, Status = 8, Value = 16; // PDH_FMT_COUNTERVALUE_ITEM on 64-bit Windows
            var values = new List<double>();
            IntPtr c; uint size = 0, n;
            if (!counters.TryGetValue(path, out c) || PdhGetFormattedCounterArrayW(c, AsDouble | NoCap, ref size, out n, IntPtr.Zero) != MoreData) return values;
            IntPtr items = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(c, AsDouble | NoCap, ref size, out n, items) != 0) return values;
                for (int i = 0; i < n; i++)
                    if ((uint)Marshal.ReadInt32(items, i * ItemSize + Status) <= 1) values.Add(BitConverter.Int64BitsToDouble(Marshal.ReadInt64(items, i * ItemSize + Value)));
                return values;
            }
            finally { Marshal.FreeHGlobal(items); }
        }
    }

    /// <summary>Tells the owner once per charge that the battery has reached the level.</summary>
    class ChargeAlert
    {
        public const int Level = 80;
        bool told;
        public bool Due(int percent, bool pluggedIn)
        {
            if (!pluggedIn || percent < Level - 5) { told = false; return false; }
            if (percent < Level || told) return false;
            told = true;
            return true;
        }
    }

    static class WifiBands
    {
        /// <summary>The driver's choices worth a button. Preferring 2.4 GHz, or 6 GHz alone, is left out.</summary>
        public static List<KeyValuePair<string, string>> Choices(string[] names, string[] values)
        {
            var found = new List<KeyValuePair<string, string>>();
            for (int i = 0; names != null && values != null && i < Math.Min(names.Length, values.Length); i++)
            {
                string n = names[i].Replace(" ", "");
                string label = n.IndexOf("NoPreference", StringComparison.OrdinalIgnoreCase) >= 0 ? "Any band"
                    : n.Contains("2.4GHz") || !n.Contains("5GHz") ? null : n.Contains("6GHz") ? "5 + 6 GHz" : "5 GHz";
                if (label != null && values[i].Length > 0 && values[i].All(char.IsDigit)) found.Add(new KeyValuePair<string, string>(values[i], label));
            }
            return found;
        }

        public static string Describe(WifiState s)
        {
            if (s.Down == 0) return "Not connected.";
            return "Linked at " + s.Down + " Mbps down, " + s.Up + " up." + (s.Down < 300 ? " That is low, and usually means the 2.4 GHz band." : "");
        }
    }

    /// <summary>
    /// Starting with Windows. The app runs as admin, so only a copy in Program Files is ever started this way: a copy in
    /// Downloads could be swapped by any program, which would then gain admin rights.
    /// </summary>
    static class Autostart
    {
        public const string Task = "XPS Control";
        public static string Folder { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Task); } }

        /// <summary>Windows' own default would skip the task on battery and stop it after three days.</summary>
        public static string Xml(string user, string exe)
        {
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + user + "</UserId></LogonTrigger></Triggers>" +
                "<Principals><Principal id=\"Owner\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy><DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries><ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Enabled>true</Enabled></Settings>" +
                "<Actions Context=\"Owner\"><Exec><Command>" + System.Security.SecurityElement.Escape(exe) + "</Command><Arguments>--tray</Arguments></Exec></Actions></Task>";
        }
    }

    /// <summary>
    /// Color handling of the built-in screen, through DisplayConfigGetDeviceInfo. The numbers 15, 16 and 17 are Windows 11
    /// 24H2's requests for reading the state, switching HDR, and switching automatic color management.
    /// </summary>
    static class ScreenColor
    {
        public const string Standard = "Standard", Accurate = "Accurate", Hdr = "HDR";
        const int Read2 = 15, SetHdr = 16, SetManaged = 17;

        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] path, ref uint modes, byte[] mode, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] request);
        [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(byte[] request);

        /// <summary>Bits of the reply: 0 supported, 3 limited, 4 HDR supported, 5 HDR on, 6 color management supported, 7 on.</summary>
        public static ColorState Parse(uint v)
        {
            Func<int, bool> bit = i => (v >> i & 1) != 0;
            if (!bit(4) && !bit(6)) return null;
            var s = new ColorState { Limited = bit(3), Mode = bit(5) ? Hdr : bit(7) ? Accurate : Standard };
            s.Modes.Add(Standard);
            if (bit(6)) s.Modes.Add(Accurate);
            if (bit(4)) s.Modes.Add(Hdr);
            return s;
        }

        /// <summary>A request about the built-in screen; null when no built-in screen is on.</summary>
        static byte[] Request(int type, int size)
        {
            const int PathSize = 72, ModeSize = 64, Target = 20, Technology = 36;
            uint paths, modes;
            if (GetDisplayConfigBufferSizes(2, out paths, out modes) != 0) return null;
            var path = new byte[paths * PathSize]; var mode = new byte[modes * ModeSize];
            if (QueryDisplayConfig(2, ref paths, path, ref modes, mode, IntPtr.Zero) != 0) return null;
            for (int i = 0; i < paths; i++)
            {
                uint wire = BitConverter.ToUInt32(path, i * PathSize + Technology);
                if (wire != 0x80000000 && wire != 11 && wire != 6) continue; // internal, embedded DisplayPort, LVDS
                var b = new byte[size];
                BitConverter.GetBytes(type).CopyTo(b, 0); BitConverter.GetBytes(size).CopyTo(b, 4);
                Array.Copy(path, i * PathSize + Target, b, 8, 12);
                return b;
            }
            return null;
        }

        public static ColorState Read()
        {
            var b = Request(Read2, 36);
            return b == null || DisplayConfigGetDeviceInfo(b) != 0 ? null : Parse(BitConverter.ToUInt32(b, 20));
        }

        static void Switch(int type, bool on)
        {
            var b = Request(type, 24);
            if (b == null) throw new HardwareException("The built-in screen is off.");
            b[20] = (byte)(on ? 1 : 0);
            int e = DisplayConfigSetDeviceInfo(b);
            if (e != 0) throw new HardwareException("Windows refused the color mode (code " + e + ").");
        }

        public static void Set(string mode)
        {
            var now = Read();
            if (now == null || !now.Modes.Contains(mode)) throw new HardwareException("This screen does not offer that color mode.");
            if (now.Modes.Contains(Hdr)) Switch(SetHdr, mode == Hdr);
            if (now.Modes.Contains(Accurate) && mode != Hdr) Switch(SetManaged, mode == Accurate);
        }
    }

    /// <summary>Asks Windows' sensor service whether the laptop can measure room light.</summary>
    static class LightSensor
    {
        [ComImport, Guid("BD77DB67-45A8-42DC-8D00-6DCF15F8377A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISensorManager
        {
            [PreserveSig] int GetSensorsByCategory(ref Guid category, out IntPtr sensors);
            [PreserveSig] int GetSensorsByType(ref Guid type, out IntPtr sensors);
        }
        [ComImport, Guid("77A1C827-FCD2-4689-8915-9D613CC5FA3E")] class SensorManager { }

        public static bool Present()
        {
            try
            {
                var light = new Guid("97F115C8-599A-4153-8894-D2D12899918A");
                IntPtr sensors;
                int e = ((ISensorManager)new SensorManager()).GetSensorsByType(ref light, out sensors);
                if (sensors != IntPtr.Zero) Marshal.Release(sensors);
                return e == 0;
            }
            catch (COMException) { return false; } // Windows without the sensor service
        }
    }

    /// <summary>Reads what Dell Optimizer's command-line tool prints for one setting.</summary>
    static class DellAnswer
    {
        public static string Read(string text)
        {
            var lines = (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("Program exited")).ToList();
            Func<string, string> field = n => lines.Where(l => l.StartsWith(n + ":")).Select(l => l.Substring(n.Length + 1).Trim()).FirstOrDefault();
            if (field("Value") == null) return lines.Count == 0 ? "no answer" : string.Join(" ", lines);
            return field("Value") + " " + (field("SupportedValues") ?? "") + (field("IsReadOnly") == "True" ? ", read only" : "");
        }
    }

    /// <summary>
    /// Intel's Graphics Control Library, which comes with the graphics driver. Used for the panel power saving on battery,
    /// the contrast boost in bright light, and two settings for games. The byte offsets follow Intel's public header, igcl_api.h.
    /// </summary>
    static class IntelScreen
    {
        const string Dll = "ControlLib.dll";
        const CallingConvention C = CallingConvention.Cdecl;
        const DllImportSearchPath System32 = DllImportSearchPath.System32; // never load a DLL from the app folder
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlInit(byte[] args, out IntPtr api);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlClose(IntPtr api);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlEnumerateDevices(IntPtr api, ref uint count, IntPtr[] devices);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlEnumerateDisplayOutputs(IntPtr device, ref uint count, IntPtr[] outputs);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlGetPowerOptimizationCaps(IntPtr output, byte[] caps);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlGetPowerOptimizationSetting(IntPtr output, byte[] settings);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlSetPowerOptimizationSetting(IntPtr output, byte[] settings);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlGetLACEConfig(IntPtr output, byte[] config);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlSetLACEConfig(IntPtr output, byte[] config);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlPixelTransformationGetConfig(IntPtr output, byte[] config);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlPixelTransformationSetConfig(IntPtr output, byte[] config);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlGetSupported3DCapabilities(IntPtr device, byte[] caps);
        [DefaultDllImportSearchPaths(System32)] [DllImport(Dll, CallingConvention = C)] static extern int ctlGetSet3DFeature(IntPtr device, byte[] feature);

        const int Size = 44, Feature = 12, Enabled = 16, Detail = 20, DetailSize = 16, Highest = 26, Level = 27, Method = 32, Source = 40;
        const int PowerSaving = 4, Contrast = 16, Backlight = 1, OnBattery = 1;

        static void Put(byte[] b, int at, int value) { BitConverter.GetBytes(value).CopyTo(b, at); }

        /// <summary>An empty question about panel power saving on battery.</summary>
        public static byte[] Ask()
        {
            var b = new byte[Size];
            Put(b, 0, Size); b[4] = 1; Put(b, Feature, PowerSaving); Put(b, Detail, DetailSize); Put(b, Source, OnBattery);
            return b;
        }

        public static ScreenSaving Parse(byte[] b) { return b[Highest] == 0 ? null : new ScreenSaving { Level = b[Enabled] == 0 ? 0 : b[Level], Max = b[Highest] }; }

        /// <summary>Turns a reading into the change to send. Everything else in it stays as the driver gave it.</summary>
        public static byte[] Change(byte[] reading, int level)
        {
            var b = (byte[])reading.Clone();
            b[Enabled] = (byte)(level > 0 ? 1 : 0);
            if (level > 0) b[Level] = (byte)level;
            Put(b, Method, Backlight);
            return b;
        }

        /// <summary>Runs on the first screen that has the feature; gives null when there is none.</summary>
        static T OnPanel<T>(int feature, Func<IntPtr, T> use) where T : class
        {
            return Each((device, output) =>
            {
                var caps = new byte[12];
                Put(caps, 0, caps.Length); caps[4] = 1;
                return ctlGetPowerOptimizationCaps(output, caps) == 0 && (BitConverter.ToInt32(caps, 8) & feature) != 0 ? use(output) : null;
            });
        }

        /// <summary>Tries every graphics device and screen until one gives an answer.</summary>
        static T Each<T>(Func<IntPtr, IntPtr, T> use) where T : class
        {
            IntPtr api;
            var init = new byte[36];
            Put(init, 0, init.Length); Put(init, 8, 0x10001);
            try { if (ctlInit(init, out api) != 0) return null; }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
            try
            {
                uint n = 0;
                if (ctlEnumerateDevices(api, ref n, null) != 0 || n == 0) return null;
                var devices = new IntPtr[n];
                if (ctlEnumerateDevices(api, ref n, devices) != 0) return null;
                foreach (var device in devices)
                {
                    uint m = 0;
                    if (ctlEnumerateDisplayOutputs(device, ref m, null) != 0 || m == 0) continue;
                    var outputs = new IntPtr[m];
                    if (ctlEnumerateDisplayOutputs(device, ref m, outputs) != 0) continue;
                    foreach (var output in outputs)
                    {
                        T answer = use(device, output);
                        if (answer != null) return answer;
                    }
                }
                return null;
            }
            finally { ctlClose(api); }
        }

        public static ScreenSaving Read() { return OnPanel(PowerSaving, o => { var b = Ask(); return ctlGetPowerOptimizationSetting(o, b) == 0 ? Parse(b) : null; }); }

        public static void Set(int level)
        {
            string refusal = OnPanel(PowerSaving, o =>
            {
                var b = Ask();
                int code = ctlGetPowerOptimizationSetting(o, b);
                if (code == 0) code = ctlSetPowerOptimizationSetting(o, Change(b, level));
                return code == 0 ? "" : "Intel's driver refused the change (code " + code.ToString("X") + ").";
            });
            Check(refusal, "screen power saving");
        }

        /// <summary>An empty refusal means the change was made; null means that no screen took it.</summary>
        static void Check(string refusal, string what) { if (refusal != "") throw new HardwareException(refusal ?? "The Intel driver offers no " + what + "."); }

        // ---- Contrast in bright light (Intel calls it LACE) ----

        const int LaceEnabled = 5, LaceRead = 8, LaceWrite = 12, LaceTrigger = 16, LaceMost = 24, LaceCount = 28, LaceTable = 32;
        const int Current = 1, Capability = 4, Custom = 1, RoomLight = 1;

        static byte[] Lace(int read, IntPtr table, int entries)
        {
            var b = new byte[40];
            Put(b, 0, b.Length); b[4] = 1; Put(b, LaceRead, read); Put(b, LaceTrigger, RoomLight); Put(b, LaceMost, entries); Put(b, LaceCount, entries);
            BitConverter.GetBytes(table.ToInt64()).CopyTo(b, LaceTable);
            return b;
        }

        /// <summary>Reads the setting together with its table of light levels, which the driver writes into memory given to it.</summary>
        static string WithLace(IntPtr output, Func<byte[], string> use)
        {
            const int EntrySize = 8;
            var most = Lace(Capability, IntPtr.Zero, 0);
            if (ctlGetLACEConfig(output, most) != 0) return null;
            int entries = BitConverter.ToInt32(most, LaceMost);
            if (entries < 1 || entries > 4096) return null;
            IntPtr table = Marshal.AllocHGlobal(entries * EntrySize);
            try
            {
                Marshal.Copy(new byte[entries * EntrySize], 0, table, entries * EntrySize);
                var b = Lace(Current, table, entries);
                return ctlGetLACEConfig(output, b) == 0 ? use(b) : null;
            }
            finally { Marshal.FreeHGlobal(table); }
        }

        public static bool? ReadContrast()
        {
            string now = OnPanel(Contrast, o => WithLace(o, b => b[LaceEnabled] != 0 ? "on" : "off"));
            return now == null ? (bool?)null : now == "on";
        }

        public static void SetContrast(bool on)
        {
            Check(OnPanel(Contrast, o => WithLace(o, b =>
            {
                b[LaceEnabled] = (byte)(on ? 1 : 0); Put(b, LaceWrite, Custom); // the light levels stay as they were
                int code = ctlSetLACEConfig(o, b);
                return code == 0 ? "" : "Intel's driver refused the change (code " + code.ToString("X") + ").";
            })), "contrast control");
        }

        // ---- Contrast, mid-tones and color strength ----

        const int BlockSize = 144, BlockType = 12, BlockData = 16, CurveCount = 28, CurveChannels = 32, CurveValues = 40, MatrixValues = 72, CurveBlock = 1, MatrixBlock = 3;

        /// <summary>The steps the driver takes each pixel through. The last curve and the plain matrix are the ones to adjust.</summary>
        static List<byte[]> ColorBlocks(IntPtr output)
        {
            var found = new List<byte[]>();
            var ask = Pipe(0, IntPtr.Zero, 0);
            if (ctlPixelTransformationGetConfig(output, ask) != 0) return found;
            int n = BitConverter.ToInt32(ask, 256);
            if (n < 1 || n > 64) return found;
            Pinned(new byte[n * BlockSize], (all, at) =>
            {
                if (ctlPixelTransformationGetConfig(output, Pipe(0, at, n)) == 0) for (int i = 0; i < n; i++) found.Add(all.Skip(i * BlockSize).Take(BlockSize).ToArray());
                return 0;
            });
            foreach (var b in found) Put(b, 0, BlockSize);
            return found;
        }

        static byte[] Pipe(int query, IntPtr blocks, int count)
        {
            var b = new byte[272];
            Put(b, 0, b.Length); Put(b, 8, query); Put(b, 16, 120); Put(b, 136, 120); Put(b, 256, count);
            BitConverter.GetBytes(blocks.ToInt64()).CopyTo(b, 264);
            return b;
        }

        /// <summary>Holds an array still while the driver has its address.</summary>
        static int Pinned<T>(T[] array, Func<T[], IntPtr, int> use) where T : struct
        {
            var h = GCHandle.Alloc(array, GCHandleType.Pinned);
            try { return use(array, h.AddrOfPinnedObject()); } finally { h.Free(); }
        }

        static int SendColor(IntPtr output, int operation, byte[] blocks)
        {
            return Pinned(blocks, (all, at) =>
            {
                var b = new byte[32];
                Put(b, 0, b.Length); Put(b, 8, operation); Put(b, 16, all.Length / BlockSize); BitConverter.GetBytes(at.ToInt64()).CopyTo(b, 24);
                return ctlPixelTransformationSetConfig(output, b);
            });
        }

        static byte[] FindBlock(List<byte[]> blocks, int type)
        {
            return blocks.LastOrDefault(b => BitConverter.ToInt32(b, BlockType) == type && (type != CurveBlock ||
                (BitConverter.ToInt32(b, CurveCount) == ColorTuning.Samples && BitConverter.ToInt32(b, CurveChannels) == 3)));
        }

        /// <summary>The curve in use now; null when the driver has no such control.</summary>
        public static double[] ReadCurve()
        {
            return Each((device, output) =>
            {
                var blocks = ColorBlocks(output); var block = FindBlock(blocks, CurveBlock);
                if (block == null || FindBlock(blocks, MatrixBlock) == null) return null;
                var values = new double[ColorTuning.Samples * 3];
                int code = Pinned(values, (v, at) =>
                {
                    BitConverter.GetBytes(at.ToInt64()).CopyTo(block, CurveValues);
                    return Pinned(block, (b, where) => ctlPixelTransformationGetConfig(output, Pipe(1, where, 1)));
                });
                return code == 0 ? values.Take(ColorTuning.Samples).ToArray() : null;
            });
        }

        public static void SetTuning(ColorTuning t)
        {
            const int Restore = 1, Change = 2;
            Check(Each((device, output) =>
            {
                var blocks = ColorBlocks(output); byte[] curve = FindBlock(blocks, CurveBlock), matrix = FindBlock(blocks, MatrixBlock);
                if (curve == null || matrix == null) return null;
                int code = SendColor(output, Restore, blocks.SelectMany(b => b).ToArray()); // start from the normal picture
                if (code == 0 && !t.Normal)
                {
                    var m = t.Matrix();
                    for (int i = 0; i < 9; i++) BitConverter.GetBytes(m[i]).CopyTo(matrix, MatrixValues + i * 8);
                    var one = t.Curve();
                    if (t.Strength != 100) code = SendColor(output, Change, matrix);
                    if (code == 0) code = Pinned(one.Concat(one).Concat(one).ToArray(), (v, at) => { BitConverter.GetBytes(at.ToInt64()).CopyTo(curve, CurveValues); return SendColor(output, Change, curve); });
                }
                return code == 0 ? "" : "Intel's driver refused the change (code " + code.ToString("X") + ").";
            }), "color controls");
        }

        // ---- Games ----

        const int FrameLimit = 2, LowLatency = 16, IntegerType = 2, ChoiceType = 4;

        /// <summary>One game feature, for all programs. Value is the 8 bytes of the driver's on/off flag and number.</summary>
        static int Game(IntPtr device, int feature, int type, bool set, byte[] value)
        {
            IntPtr everyProgram = Marshal.AllocHGlobal(8); // an empty name
            try
            {
                Marshal.WriteInt64(everyProgram, 0);
                var b = new byte[56];
                Put(b, 0, b.Length); Put(b, 8, feature); BitConverter.GetBytes(everyProgram.ToInt64()).CopyTo(b, 16);
                b[25] = (byte)(set ? 1 : 0); Put(b, 28, type); value.CopyTo(b, 32);
                int code = ctlGetSet3DFeature(device, b);
                Array.Copy(b, 32, value, 0, value.Length);
                return code;
            }
            finally { Marshal.FreeHGlobal(everyProgram); }
        }

        /// <summary>The driver's list of game features, 72 bytes each.</summary>
        static List<byte[]> GameFeatures(IntPtr device)
        {
            const int EntrySize = 72;
            var found = new List<byte[]>();
            var caps = new byte[24];
            Put(caps, 0, caps.Length);
            if (ctlGetSupported3DCapabilities(device, caps) != 0) return found;
            int n = BitConverter.ToInt32(caps, 8);
            if (n < 1 || n > 256) return found;
            IntPtr list = Marshal.AllocHGlobal(n * EntrySize);
            try
            {
                var all = new byte[n * EntrySize];
                Marshal.Copy(all, 0, list, all.Length);
                BitConverter.GetBytes(list.ToInt64()).CopyTo(caps, 16);
                if (ctlGetSupported3DCapabilities(device, caps) != 0) return found;
                Marshal.Copy(list, all, 0, all.Length);
                for (int i = 0; i < n; i++) found.Add(all.Skip(i * EntrySize).Take(EntrySize).ToArray());
                return found;
            }
            finally { Marshal.FreeHGlobal(list); }
        }

        public static GameState ReadGames()
        {
            return Each((device, output) =>
            {
                var features = GameFeatures(device);
                var limit = features.FirstOrDefault(f => BitConverter.ToInt32(f, 0) == FrameLimit && BitConverter.ToInt32(f, 4) == IntegerType);
                var latency = features.FirstOrDefault(f => BitConverter.ToInt32(f, 0) == LowLatency && BitConverter.ToInt32(f, 4) == ChoiceType && (f[8] & 2) != 0);
                var value = new byte[8];
                var s = new GameState();
                if (limit != null && Game(device, FrameLimit, IntegerType, false, value) == 0)
                {
                    s.Min = BitConverter.ToInt32(limit, 12); s.Max = BitConverter.ToInt32(limit, 16);
                    s.Limit = value[0] == 0 ? 0 : BitConverter.ToInt32(value, 4);
                }
                if (latency != null) // the driver answers "not found" until it is first set, which means off
                {
                    value = new byte[8];
                    s.LowLatency = Game(device, LowLatency, ChoiceType, false, value) == 0 && BitConverter.ToInt32(value, 0) != 0;
                }
                return s.Max == 0 && s.LowLatency == null ? null : s;
            });
        }

        static void SetGame(int feature, int type, byte[] value, string what)
        {
            Check(Each((device, output) =>
            {
                if (!GameFeatures(device).Any(f => BitConverter.ToInt32(f, 0) == feature)) return null;
                int code = Game(device, feature, type, true, value);
                return code == 0 ? "" : "Intel's driver refused the change (code " + code.ToString("X") + ").";
            }), what);
        }

        public static void SetFrameLimit(int fps)
        {
            var value = new byte[8];
            value[0] = (byte)(fps > 0 ? 1 : 0); Put(value, 4, fps > 0 ? fps : 60); // 60 is the driver's own default while off
            SetGame(FrameLimit, IntegerType, value, "frame limit");
        }

        public static void SetLowLatency(bool on) { var value = new byte[8]; value[0] = (byte)(on ? 1 : 0); SetGame(LowLatency, ChoiceType, value, "low latency setting"); }
    }

    class DellHardware : IHardware
    {
        const string Wmi = @"root\wmi", Attributes = @"root\dcim\sysman\biosattributes";

        [DllImport("powrprof.dll")] static extern uint PowerSetActiveOverlayScheme(Guid scheme);
        [DllImport("powrprof.dll")] static extern uint PowerGetActualOverlayScheme(out Guid scheme);

        readonly bool isDell;
        bool thermalViaAttribute;

        public string Model { get; private set; }

        public DellHardware()
        {
            var cs = Query(@"root\cimv2", "SELECT Manufacturer, Model FROM Win32_ComputerSystem").FirstOrDefault();
            string maker = Get(cs, "Manufacturer") as string ?? "";
            isDell = maker.StartsWith("Dell", StringComparison.OrdinalIgnoreCase);
            Model = ((isDell ? "Dell " : maker + " ") + (Get(cs, "Model") as string ?? "unknown model")).Trim();
        }

        static List<ManagementObject> Query(string scope, string wql)
        {
            using (var s = new ManagementObjectSearcher(scope, wql))
            using (var r = s.Get()) return r.Cast<ManagementObject>().ToList();
        }

        /// <summary>Same as Query, but a class or namespace this laptop does not have gives an empty list.</summary>
        static List<ManagementObject> QueryIfPresent(string scope, string wql)
        {
            try { return Query(scope, wql); }
            catch (ManagementException e)
            {
                var absent = new[] { ManagementStatus.InvalidClass, ManagementStatus.InvalidNamespace, ManagementStatus.NotFound, ManagementStatus.NotSupported };
                if (!absent.Contains(e.ErrorCode)) throw;
                return new List<ManagementObject>();
            }
        }

        static object Get(ManagementBaseObject o, string property) { return o == null ? null : o[property]; }

        // ---- Thermal mode ----

        static byte[] SmbiosCall(uint arg1, uint arg2) { return SmbiosCall(17, 19, arg1, arg2); }

        static byte[] SmbiosCall(ushort cls, ushort select, uint arg1, uint arg2)
        {
            var bfn = QueryIfPresent(Wmi, "SELECT * FROM BFn").FirstOrDefault();
            if (bfn == null) return null;
            using (bfn)
            using (var dataClass = new ManagementClass(Wmi, "BDat", null))
            {
                int size = 32768;
                foreach (QualifierData q in dataClass.Properties["Bytes"].Qualifiers)
                    if (q.Name.Equals("MAX", StringComparison.OrdinalIgnoreCase)) size = Convert.ToInt32(q.Value);
                using (var data = dataClass.CreateInstance())
                using (var input = bfn.GetMethodParameters("DoBFn"))
                {
                    data["Bytes"] = ThermalFrame.Build(size, cls, select, arg1, arg2);
                    input["Data"] = data;
                    using (var output = bfn.InvokeMethod("DoBFn", input, null))
                        return Get(Get(output, "Data") as ManagementBaseObject, "Bytes") as byte[];
                }
            }
        }

        static readonly Dictionary<Thermal, string> ThermalTokens = new Dictionary<Thermal, string>
        {
            { Thermal.Balanced, "Optimized" }, { Thermal.Cool, "Cool" },
            { Thermal.Quiet, "Quiet" }, { Thermal.Performance, "UltraPerformance" }
        };

        public ThermalState ReadThermal()
        {
            if (!isDell) return null;
            var reply = SmbiosCall(0, 0);
            if (ThermalFrame.Status(reply) == 0)
            {
                var s = ThermalFrame.Parse(reply);
                if (s.Supported != Thermal.None) { thermalViaAttribute = false; return s; }
            }
            var a = ReadEnum("ThermalManagement");
            if (a == null) return null;
            thermalViaAttribute = true;
            var state = new ThermalState();
            foreach (var t in ThermalTokens)
            {
                if (a.Item2.Contains(t.Value)) state.Supported |= t.Key;
                if (a.Item1 == t.Value) state.Current = t.Key;
            }
            return state;
        }

        public void SetThermal(Thermal mode)
        {
            if (thermalViaAttribute) SetAttribute("ThermalManagement", ThermalTokens[mode]);
            else
            {
                var before = SmbiosCall(0, 0);
                if (ThermalFrame.Status(before) != 0) throw new HardwareException("The laptop did not answer.");
                int status = ThermalFrame.Status(SmbiosCall(1, (uint)mode | ThermalFrame.AcousticBits(before)));
                if (status != 0) throw new HardwareException("The laptop refused the thermal mode (code " + status + ").");
            }
            var after = ReadThermal();
            if (after == null || after.Current != mode) throw new HardwareException("The laptop kept its old thermal mode.");
        }

        // ---- BIOS attributes: battery charging ----

        static Tuple<string, List<string>> ReadEnum(string name)
        {
            var o = QueryIfPresent(Attributes, "SELECT * FROM EnumerationAttribute WHERE AttributeName='" + name + "'").FirstOrDefault();
            if (o == null) return null;
            var allowed = new List<string>();
            foreach (PropertyData p in o.Properties)
                if (p.Name.StartsWith("PossibleValue", StringComparison.OrdinalIgnoreCase) && !p.Name.EndsWith("Count", StringComparison.OrdinalIgnoreCase))
                    if (p.Value is string[]) allowed.AddRange((string[])p.Value);
                    else if (p.Value is string) allowed.AddRange(((string)p.Value).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()));
            return Tuple.Create(o["CurrentValue"] as string, allowed);
        }

        static int? ReadInt(string name)
        {
            var o = QueryIfPresent(Attributes, "SELECT * FROM IntegerAttribute WHERE AttributeName='" + name + "'").FirstOrDefault();
            object v = Get(o, "CurrentValue");
            return v == null ? (int?)null : Convert.ToInt32(v, CultureInfo.InvariantCulture);
        }

        static void SetAttribute(string name, string value)
        {
            var i = QueryIfPresent(Attributes, "SELECT * FROM BIOSAttributeInterface").FirstOrDefault();
            if (i == null) throw new HardwareException("This laptop has no interface for changing BIOS settings.");
            using (i)
            using (var p = i.GetMethodParameters("SetAttribute"))
            {
                p["SecType"] = 0; p["SecHndCount"] = 0; p["SecHandle"] = new byte[] { 0 };
                p["AttributeName"] = name; p["AttributeValue"] = value;
                using (var r = i.InvokeMethod("SetAttribute", p, null))
                {
                    int status = Convert.ToInt32(r["Status"], CultureInfo.InvariantCulture);
                    if (status == 3) throw new HardwareException("Access denied. A BIOS admin password may be set.");
                    if (status != 0) throw new HardwareException("The laptop refused " + name + " = " + value + " (code " + status + ").");
                }
            }
        }

        public ChargeState ReadCharge()
        {
            if (!isDell) return null;
            var a = ReadEnum("PrimaryBattChargeCfg");
            if (a == null) return null;
            return new ChargeState { Mode = a.Item1, Supported = a.Item2, Start = ReadInt("CustomChargeStart"), Stop = ReadInt("CustomChargeStop") };
        }

        public void SetChargeMode(string token)
        {
            SetAttribute("PrimaryBattChargeCfg", token);
            var after = ReadEnum("PrimaryBattChargeCfg");
            if (after == null || after.Item1 != token) throw new HardwareException("The laptop kept its old charging mode.");
        }

        public void SetChargeLimit(int stop)
        {
            if (stop < ChargeRules.MinStop || stop > ChargeRules.MaxStop) throw new ArgumentOutOfRangeException("stop");
            int start = ChargeRules.StartFor(stop);
            bool stopFirst = ChargeRules.StopFirst(start, ReadInt("CustomChargeStop"));
            if (stopFirst) SetAttribute("CustomChargeStop", stop.ToString(CultureInfo.InvariantCulture));
            SetAttribute("CustomChargeStart", start.ToString(CultureInfo.InvariantCulture));
            if (!stopFirst) SetAttribute("CustomChargeStop", stop.ToString(CultureInfo.InvariantCulture));
            if (ReadInt("CustomChargeStop") != stop) throw new HardwareException("The laptop kept its old charge limit.");
            SetChargeMode("Custom");
        }

        // ---- Windows power mode ----

        public Guid ReadPowerMode()
        {
            Guid g;
            uint e = PowerGetActualOverlayScheme(out g);
            if (e != 0) throw new HardwareException("Windows did not report its power mode (code " + e + ").");
            return g;
        }

        public void SetPowerMode(Guid mode)
        {
            uint e = PowerSetActiveOverlayScheme(mode);
            if (e != 0) throw new HardwareException("Windows refused the power mode (code " + e + ").");
            if (ReadPowerMode() != mode) throw new HardwareException("Windows kept its old power mode. It needs the Balanced power plan.");
        }

        // ---- CPU boost (Windows power plan setting) ----

        static readonly Guid Processor = new Guid("54533251-82be-4824-96c1-47b60b740d00"), BoostMode = new Guid("be337238-0d82-4146-a960-4f3749d470c7");
        const string Saved = @"SOFTWARE\XpsControl", StartupTasks = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";

        [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
        [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
        [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
        [DllImport("powrprof.dll")] static extern uint PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
        [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

        static Guid ActiveScheme()
        {
            IntPtr p;
            uint e = PowerGetActiveScheme(IntPtr.Zero, out p);
            if (e != 0) throw new HardwareException("Windows did not report its power plan (code " + e + ").");
            try { return (Guid)Marshal.PtrToStructure(p, typeof(Guid)); } finally { LocalFree(p); }
        }

        /// <summary>Boost modes for plugged in and on battery; null when Windows does not have the setting. 0 is off.</summary>
        static Tuple<uint, uint> BoostModes(Guid scheme)
        {
            return ReadPlan(scheme, Processor, BoostMode);
        }

        /// <summary>A power plan setting, plugged in and on battery; null when Windows does not have it.</summary>
        static Tuple<uint, uint> ReadPlan(Guid scheme, Guid group, Guid setting)
        {
            uint ac, dc;
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, out ac) != 0 || PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, out dc) != 0) return null;
            return Tuple.Create(ac, dc);
        }

        /// <summary>The value in use now, which depends on the charger.</summary>
        uint? PlanValue(Guid group, Guid setting)
        {
            var v = ReadPlan(ActiveScheme(), group, setting);
            return v == null ? (uint?)null : PluggedIn ? v.Item1 : v.Item2;
        }

        /// <summary>Writes one value for both plugged in and battery.</summary>
        static void WritePlan(Guid group, Guid setting, uint value, string what)
        {
            Guid scheme = ActiveScheme();
            uint e = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, value);
            if (e == 0) e = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref setting, value);
            if (e == 0) e = PowerSetActiveScheme(IntPtr.Zero, ref scheme); // makes Windows use the new value now
            if (e != 0) throw new HardwareException("Windows refused the " + what + " (code " + e + ").");
        }

        public bool PluggedIn { get { return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online; } }

        // ---- Automatic brightness ----

        static readonly Guid Display = new Guid("7516b95f-f776-4464-8c53-06167f40cc99"), AdaptiveBrightness = new Guid("fbd9aa66-9553-4097-ba44-ed6e9d65eab8");
        readonly Lazy<bool> lightSensor = new Lazy<bool>(LightSensor.Present);

        public bool? ReadAutoBrightness()
        {
            uint? v = lightSensor.Value ? PlanValue(Display, AdaptiveBrightness) : null;
            return v == null ? (bool?)null : v != 0;
        }

        public void SetAutoBrightness(bool on)
        {
            WritePlan(Display, AdaptiveBrightness, on ? 1u : 0u, "brightness setting");
            if (ReadAutoBrightness() != on) throw new HardwareException("Windows kept its old brightness setting.");
        }

        // ---- Color ----

        public ColorState ReadColor() { return ScreenColor.Read(); }

        const string Tuning = "Tuning";

        public ColorTuning ReadTuning()
        {
            var curve = IntelScreen.ReadCurve();
            if (curve == null) return null;
            var color = ReadColor(); var saved = ColorTuning.Parse(GetOption(Tuning));
            var t = saved.Fits(curve) ? saved : new ColorTuning(); // after a reset by the driver, the normal picture is shown
            t.Usable = color == null || color.Mode == ScreenColor.Standard;
            return t;
        }

        public void SetTuning(ColorTuning t)
        {
            var color = ReadColor();
            if (!t.Normal && color != null && color.Mode != ScreenColor.Standard) throw new HardwareException("Choose Standard color first. The other color modes need the normal picture.");
            IntelScreen.SetTuning(t);
            SetOption(Tuning, t.Normal ? null : t.Save());
            if (!t.Fits(IntelScreen.ReadCurve())) throw new HardwareException("Intel's driver kept its old picture settings.");
        }

        public void SetColor(string mode)
        {
            if (mode != ScreenColor.Standard) { var t = ReadTuning(); if (t != null && !t.Normal) SetTuning(new ColorTuning()); } // the sliders would spoil accurate color and HDR
            ScreenColor.Set(mode);
            System.Threading.Thread.Sleep(1000); // the screen blanks briefly while Windows switches
            var after = ScreenColor.Read();
            if (after == null || after.Mode != mode) throw new HardwareException("Windows kept its old color mode." + (after != null && after.Limited ? " It may only allow this while plugged in." : ""));
        }

        // ---- Wi-Fi ----

        const string Net = @"root\StandardCimv2";

        public WifiState ReadWifi()
        {
            Func<ManagementObject, int> link = c => Convert.ToInt32(c["MediaConnectState"]); // 1 connected, 2 not, 0 unknown
            var card = QueryIfPresent(Net, "SELECT InterfaceIndex, Name, MediaConnectState, ReceiveLinkSpeed, TransmitLinkSpeed FROM MSFT_NetAdapter WHERE NdisPhysicalMedium=9 AND Hidden=FALSE")
                .OrderBy(c => link(c) == 0 ? 3 : link(c)).FirstOrDefault();
            if (card == null) return null;
            var s = new WifiState { Index = Convert.ToInt32(card["InterfaceIndex"]) };
            if (link(card) == 1) { s.Down = (int)(Convert.ToUInt64(card["ReceiveLinkSpeed"]) / 1000000); s.Up = (int)(Convert.ToUInt64(card["TransmitLinkSpeed"]) / 1000000); }
            var band = QueryIfPresent(Net, "SELECT Name, RegistryValue, ValidDisplayValues, ValidRegistryValues FROM MSFT_NetAdapterAdvancedPropertySettingData WHERE RegistryKeyword='RoamingPreferredBandType'")
                .FirstOrDefault(p => (string)p["Name"] == (string)card["Name"]);
            if (band == null) return s;
            s.Band = ((string[])band["RegistryValue"] ?? new string[0]).FirstOrDefault();
            s.Bands = WifiBands.Choices((string[])band["ValidDisplayValues"], (string[])band["ValidRegistryValues"]);
            return s;
        }

        public void SetWifiBand(string value)
        {
            var before = ReadWifi();
            if (before == null || !before.Bands.Any(b => b.Key == value)) throw new HardwareException("This Wi-Fi card does not offer that band.");
            string said; // the index and value are numbers, so nothing here needs quoting
            int e = Tool(@"WindowsPowerShell\v1.0\powershell.exe", "-NoProfile -NonInteractive -Command \"$ErrorActionPreference='Stop'; $n=(Get-NetAdapter -InterfaceIndex " + before.Index +
                ").Name; Set-NetAdapterAdvancedProperty -Name $n -RegistryKeyword RoamingPreferredBandType -RegistryValue " + value + "\"", out said);
            if (e != 0) throw new HardwareException("Windows refused the Wi-Fi band. " + said);
            WifiState after = null; // changing the band restarts the card
            for (int i = 0; i < 20 && (after == null || after.Band != value || (before.Down > 0 && after.Down == 0)); i++) { System.Threading.Thread.Sleep(1000); after = ReadWifi(); }
            if (after == null || after.Band != value) throw new HardwareException("The Wi-Fi card kept its old band.");
            if (before.Down > 0 && after.Down == 0) throw new HardwareException("The band is set, but Wi-Fi has not reconnected yet.");
        }

        // ---- This app's own choices, and starting with Windows ----

        // An empty per-user value clears a preference inherited from pre-0.13 installs.
        public string GetOption(string name)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Saved))
            {
                var own = k == null ? null : k.GetValue(name) as string;
                if (own != null) return own == "" ? null : own;
            }
            if (name.StartsWith("Undo ", StringComparison.Ordinal)) return null;
            using (var k = Registry.LocalMachine.OpenSubKey(Saved))
            {
                if (k == null) return null;
                if (name == "AutoRefresh") return k.GetValue(name) as int? == 1 ? "1" : null;
                return k.GetValue(name) as string;
            }
        }

        public void SetOption(string name, string value)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Saved))
            {
                if (value == null && name.StartsWith("Undo ", StringComparison.Ordinal)) k.DeleteValue(name, false);
                else k.SetValue(name, value ?? "");
            }
        }

        public bool ReadAutostart() { string said; return Tool("schtasks.exe", "/query /tn \"" + Autostart.Task + "\"", out said) == 0; }

        public void SetAutostart(bool on)
        {
            string said;
            if (!on)
            {
                if (ReadAutostart() && Tool("schtasks.exe", "/delete /f /tn \"" + Autostart.Task + "\"", out said) != 0) throw new HardwareException("Windows refused to remove the startup task. " + said);
                return;
            }
            string me = System.Reflection.Assembly.GetEntryAssembly().Location, exe = System.IO.Path.Combine(Autostart.Folder, "XpsControl.exe"), xml = System.IO.Path.Combine(Autostart.Folder, "task.xml");
            System.IO.Directory.CreateDirectory(Autostart.Folder);
            if (!string.Equals(me, exe, StringComparison.OrdinalIgnoreCase)) System.IO.File.Copy(me, exe, true);
            // Written here rather than in a temp folder, so that no other program can change it before Windows reads it.
            System.IO.File.WriteAllText(xml, Autostart.Xml(System.Security.Principal.WindowsIdentity.GetCurrent().User.Value, exe), Encoding.Unicode);
            int e = Tool("schtasks.exe", "/create /f /tn \"" + Autostart.Task + "\" /xml \"" + xml + "\"", out said);
            System.IO.File.Delete(xml);
            if (e != 0 || !ReadAutostart()) throw new HardwareException("Windows refused the startup task. " + said);
        }

        /// <summary>Runs one of Windows' own tools, always from System32, and collects what it says.</summary>
        static int Tool(string file, string arguments, out string said)
        {
            var start = new System.Diagnostics.ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, file), arguments)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            start.EnvironmentVariables["PSModulePath"] = System.IO.Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\Modules"); // Windows' own modules only
            using (var p = System.Diagnostics.Process.Start(start))
            {
                var text = p.StandardOutput.ReadToEndAsync();
                string error = p.StandardError.ReadToEnd();
                p.WaitForExit();
                said = (error.Trim() + " " + text.Result.Trim()).Trim();
                return p.ExitCode;
            }
        }

        public Guid PlanId { get { return ActiveScheme(); } }

        public uint? BoostLevel(bool ac)
        {
            var pair = BoostModes(ActiveScheme());
            return pair == null ? (uint?)null : ac ? pair.Item1 : pair.Item2;
        }

        public bool? ReadBoost()
        {
            var m = BoostModes(ActiveScheme());
            return m == null ? (bool?)null : (PluggedIn ? m.Item1 : m.Item2) != 0;
        }

        /// <summary>Only for the power source in use, as Windows does with the power mode. Otherwise Quiet on battery would slow the laptop when plugged in.</summary>
        public void SetBoost(bool on)
        {
            Guid scheme = ActiveScheme();
            bool ac = PluggedIn;
            uint? current = BoostLevel(ac);
            if (!current.HasValue) throw new HardwareException("Windows does not offer the CPU boost setting.");
            string name = "Boost " + scheme;
            string saved = GetOption(name);
            if (!on && current.Value != 0) SetOption(name, SavedBoost.With(saved, ac, current.Value));
            var old = SavedBoost.Read(saved);
            if (scheme != ActiveScheme() || ac != PluggedIn) throw new HardwareException("Power source or plan changed. Try again.");
            SetBoostLevel(ac, !on ? 0 : current.Value != 0 ? current.Value : ac ? old.Item1 : old.Item2);
        }

        public void SetBoostLevel(bool pluggedIn, uint value)
        {
            Guid scheme = ActiveScheme(), g = Processor, b = BoostMode;
            uint e = pluggedIn ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref g, ref b, value) : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref g, ref b, value);
            if (e == 0) e = PowerSetActiveScheme(IntPtr.Zero, ref scheme); // makes Windows use the new values now
            if (e != 0) throw new HardwareException("Windows refused the CPU boost setting (code " + e + ").");
            var now = BoostModes(scheme);
            if (now == null || (pluggedIn ? now.Item1 : now.Item2) != value) throw new HardwareException("Windows kept its old CPU boost setting.");
        }

        // ---- Screen ----

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct DisplayMode // Windows' DEVMODEW, as used for screens
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
            public ushort SpecVersion, DriverVersion, Size, Extra; public uint Fields; public int X, Y; public uint Orientation, FixedOutput;
            public short Color, Duplex, YResolution, TTOption, Collate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
            public ushort LogPixels; public uint Bits, Width, Height, Flags, Hz, IcmMethod, IcmIntent, Media, Dither, Reserved1, Reserved2, PanningWidth, PanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int mode, ref DisplayMode m);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsExW(string device, ref DisplayMode m, IntPtr window, uint flags, IntPtr extra);

        static DisplayMode EmptyMode() { return new DisplayMode { Size = (ushort)Marshal.SizeOf(typeof(DisplayMode)) }; }

        static DisplayMode CurrentMode()
        {
            var m = EmptyMode();
            if (!EnumDisplaySettingsW(null, -1, ref m)) throw new HardwareException("Windows did not report the screen's settings.");
            return m;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MonitorInfo
        {
            public int Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
            public int Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool EnumDisplayDevices(string device, uint index, ref MonitorInfo info, uint flags);

        public string ScreenId
        {
            get
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
                string device = System.Windows.Forms.Screen.PrimaryScreen.DeviceName;
                return EnumDisplayDevices(device, 0, ref info, 1) && !string.IsNullOrEmpty(info.Id) ? info.Id : null;
            }
        }

        public RefreshState ReadRefresh()
        {
            var now = CurrentMode();
            var s = new RefreshState { Current = (int)now.Hz };
            var m = EmptyMode();
            for (int i = 0; EnumDisplaySettingsW(null, i, ref m); i++) // bit 2 of Flags is interlaced; 0 and 1 Hz mean "default"
                if (m.Width == now.Width && m.Height == now.Height && m.Bits == now.Bits && (m.Flags & 2) == 0 && m.Hz > 1 && !s.Rates.Contains((int)m.Hz)) s.Rates.Add((int)m.Hz);
            s.Auto = GetOption("AutoRefresh") == "1";
            if (s.Rates.Count < 2) return null;
            bool? dynamic = DynamicRefresh.Read();
            s.CanBeDynamic = dynamic != null && s.Rates.Max() >= 120 && RefreshRules.Everyday(s.Rates) < s.Rates.Max();
            s.Dynamic = dynamic == true;
            return s;
        }

        public void SetRefresh(int hz)
        {
            if (hz == 0)
            {
                var rates = ReadRefresh();
                if (rates == null) throw new HardwareException("No refresh rate choices on this screen.");
                SetRate(RefreshRules.AutoRate(rates.Rates, PluggedIn));
            }
            else if (hz != RefreshState.Dynamically) SetRate(hz);
            else
            {
                var s = ReadRefresh();
                if (s == null || !s.CanBeDynamic) throw new HardwareException("This screen offers no dynamic refresh rate.");
                if (s.Current != RefreshRules.Everyday(s.Rates)) SetRate(RefreshRules.Everyday(s.Rates));
                DynamicRefresh.TurnOn();
                if (DynamicRefresh.Read() != true) throw new HardwareException("Windows left the dynamic refresh rate off.");
            }
            SetOption("AutoRefresh", hz == 0 ? "1" : "0");
        }

        public void ApplyAutoRefresh()
        {
            var s = ReadRefresh();
            if (s == null || !s.Auto) return;
            int want = RefreshRules.AutoRate(s.Rates, PluggedIn);
            if (want != s.Current || s.Dynamic) SetRate(want);
        }

        static void SetRate(int hz)
        {
            const uint Test = 2, Remember = 1;
            var m = CurrentMode();
            m.Hz = (uint)hz;
            m.Fields = 0x80000 | 0x100000 | 0x400000; // width, height, refresh rate
            int e = ChangeDisplaySettingsExW(null, ref m, IntPtr.Zero, Test, IntPtr.Zero);
            if (e == 0) e = ChangeDisplaySettingsExW(null, ref m, IntPtr.Zero, Remember, IntPtr.Zero);
            if (e != 0) throw new HardwareException("Windows refused " + hz + " Hz (code " + e + ").");
            if (CurrentMode().Hz != hz || DynamicRefresh.Read() == true) throw new HardwareException("The screen kept its old refresh rate.");
        }

        public ScreenSaving ReadScreenSaving() { return IntelScreen.Read(); }

        public void SetScreenSaving(int level)
        {
            IntelScreen.Set(level);
            var after = IntelScreen.Read();
            if (after == null || after.Level != level) throw new HardwareException("Intel's driver kept its old screen power saving.");
        }

        public bool? ReadContrast() { return IntelScreen.ReadContrast(); }

        public void SetContrast(bool on)
        {
            IntelScreen.SetContrast(on);
            if (IntelScreen.ReadContrast() != on) throw new HardwareException("Intel's driver kept its old contrast setting.");
        }

        // ---- Games (Intel) ----

        public GameState ReadGames() { return IntelScreen.ReadGames(); }

        public void SetFrameLimit(int fps)
        {
            var now = IntelScreen.ReadGames();
            if (now == null || !now.Limits().Contains(fps)) throw new HardwareException("Intel's driver does not offer that frame limit.");
            IntelScreen.SetFrameLimit(fps);
            var after = IntelScreen.ReadGames();
            if (after == null || after.Limit != fps) throw new HardwareException("Intel's driver kept its old frame limit.");
        }

        public void SetLowLatency(bool on)
        {
            IntelScreen.SetLowLatency(on);
            var after = IntelScreen.ReadGames();
            if (after == null || after.LowLatency != on) throw new HardwareException("Intel's driver kept its old low latency setting.");
        }

        // ---- Power plan settings, presence, touchpad and suggestions ----

        public uint? ReadPlanSetting(PlanSetting s, bool pluggedIn)
        {
            var v = ReadPlan(ActiveScheme(), s.Group, s.Id);
            return v == null ? (uint?)null : pluggedIn ? v.Item1 : v.Item2;
        }

        public void SetPlanSetting(PlanSetting s, bool pluggedIn, uint value)
        {
            Guid scheme = ActiveScheme(), group = s.Group, id = s.Id;
            uint e = pluggedIn ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref group, ref id, value) : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref id, value);
            if (e == 0) e = PowerSetActiveScheme(IntPtr.Zero, ref scheme); // makes Windows use the new value now
            if (e != 0) throw new HardwareException("Windows refused the power setting (code " + e + ").");
            if (ReadPlanSetting(s, pluggedIn) != value) throw new HardwareException("Windows kept its old power setting.");
        }

        public List<KeyValuePair<PresenceSwitch, bool>> ReadPresence() { return PresenceSwitch.Read(); }
        public void SetPresence(PresenceSwitch s, bool on) { s.Set(on); }
        public TouchpadState ReadTouchpad() { return TouchpadState.Read(); }
        public void SetTouchpad(Action<TouchpadState> change) { TouchpadState.Set(change); }
        public bool? ReadSuggestions() { return Owner.IsHere() ? Suggestions.Shown(Suggestions.Now()) : (bool?)null; }

        public void SetSuggestions(bool shown)
        {
            const string Kept = "Suggestions";
            if (shown) // back to what was there before; without that, no values at all, which is Windows' own default
            {
                var old = Suggestions.Parse(GetOption(Kept));
                Suggestions.Set(old != null && Suggestions.Shown(old) ? old : Enumerable.Repeat((int?)null, Suggestions.Count).ToList());
                SetOption(Kept, null);
            }
            else
            {
                if (ReadSuggestions() == true) SetOption(Kept, Suggestions.Write(Suggestions.Now()));
                Suggestions.Set(Enumerable.Repeat((int?)0, Suggestions.Count).ToList());
            }
            if (ReadSuggestions() != shown) throw new HardwareException("Windows kept its old suggestion settings.");
        }

        // ---- BIOS menu ----

        /// <summary>Restarts straight into the firmware menu. It changes no BIOS setting.</summary>
        public void RestartToBios()
        {
            string said;
            if (Tool("shutdown.exe", "/r /fw /t 3", out said) != 0) throw new HardwareException("Windows could not open the BIOS menu. " + said);
        }

        // ---- Dell Optimizer's own command-line tool (reads only) ----

        static string DellTool(string setting)
        {
            string exe = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Dell\DellOptimizer\do-cli.exe");
            if (!System.IO.File.Exists(exe)) return "not installed";
            var start = new System.Diagnostics.ProcessStartInfo(exe, "/get -name=" + setting) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var p = System.Diagnostics.Process.Start(start))
            {
                var text = p.StandardOutput.ReadToEndAsync();
                if (text.Wait(20000)) return DellAnswer.Read(text.Result);
                p.Kill();
                return "no answer in 20 seconds";
            }
        }

        // ---- Readings ----

        const string CpuUse = @"\Processor Information(_Total)\% Processor Utility", CpuSpeed = @"\Processor Information(_Total)\% Processor Performance",
            CpuBase = @"\Processor Information(_Total)\Processor Frequency", GpuUse = @"\GPU Engine(*engtype_3D)\Utilization Percentage", Network = @"\Network Interface(*)\Bytes Received/sec";
        Counters counters;
        ManagementObject diagnostics; bool noDiagnostics;

        /// <summary>The first fan's speed from Dell's diagnostics; null when this laptop does not offer them.</summary>
        double? FanSpeed()
        {
            if (noDiagnostics) return null;
            try
            {
                if (diagnostics == null)
                {
                    diagnostics = isDell ? QueryIfPresent(@"root\dcim\sysman\diagnostics", "SELECT * FROM LegacyDiags").FirstOrDefault() : null;
                    if (diagnostics == null || !IsDellDiagnostics(Diag(diagnostics, DiagRead.Signature, 0))) { noDiagnostics = true; return null; }
                }
                uint r = Diag(diagnostics, DiagRead.FanSpeed, 0).Item1;
                return DiagRead.Failed(r, DiagRead.FanSpeed) ? (double?)null : r & 0xFFFF;
            }
            catch (UnauthorizedAccessException) { noDiagnostics = true; return null; }
            catch (ManagementException) { noDiagnostics = true; return null; } // the other figures still count
        }

        static bool IsDellDiagnostics(Tuple<uint, uint> signature) { return signature.Item1 == 0x44494147 && signature.Item2 == 0x44454c4c; }

        [DllImport("powrprof.dll")] static extern uint CallNtPowerInformation(int level, IntPtr input, uint inputSize, byte[] output, uint outputSize);
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(byte[] status);

        public LiveState ReadLive()
        {
            if (counters == null)
            {
                counters = new Counters(CpuUse, CpuSpeed, CpuBase, GpuUse, Network);
                System.Threading.Thread.Sleep(300); // a rate needs two samples
            }
            counters.Collect();
            Func<string, double?> highest = path => { var v = counters.Read(path); return v.Count == 0 ? (double?)null : v.Max(); };
            var s = new LiveState();
            double? use = highest(CpuUse), gpu = counters.Read(GpuUse).Select(v => (double?)v).Sum(); // each program has its own share of the graphics
            s.Cpu = use == null ? null : (double?)Math.Min(100, use.Value); // Windows counts boost as more than 100
            s.Ghz = highest(CpuSpeed) * highest(CpuBase) / 100000;
            s.Gpu = gpu == null || counters.Read(GpuUse).Count == 0 ? null : (double?)Math.Min(100, gpu.Value);
            s.Mbps = highest(Network) * 8 / 1000000;
            try { s.Temperature = Readings.Warmest(QueryIfPresent(Wmi, "SELECT Temperature FROM EsifDeviceInformation").Select(z => { using (z) return Convert.ToInt32(z["Temperature"]); }).ToList()); }
            catch (ManagementException) { } // the other figures still count
            catch (UnauthorizedAccessException) { }
            s.Fan = FanSpeed();
            var battery = new byte[32];
            if (CallNtPowerInformation(5, IntPtr.Zero, 0, battery, 32) == 0) s.Watts = Readings.BatteryWatts(battery);
            var memory = new byte[64];
            memory[0] = 64;
            if (GlobalMemoryStatusEx(memory))
            {
                const double GB = 1073741824;
                s.MemoryTotal = BitConverter.ToUInt64(memory, 8) / GB;
                s.Memory = s.MemoryTotal - BitConverter.ToUInt64(memory, 16) / GB;
            }
            return s;
        }

        // ---- Brightness ----

        public int? ReadBrightness()
        {
            object v = Get(QueryIfPresent(Wmi, "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active=TRUE").FirstOrDefault(), "CurrentBrightness");
            return v == null ? (int?)null : Convert.ToInt32(v);
        }

        public void SetBrightness(int percent)
        {
            int? before = ReadBrightness();
            var screen = QueryIfPresent(Wmi, "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active=TRUE").FirstOrDefault();
            if (screen == null || before == null) throw new HardwareException("This screen's brightness cannot be set from here.");
            using (screen)
            using (var p = screen.GetMethodParameters("WmiSetBrightness"))
            {
                p["Timeout"] = 0u; p["Brightness"] = (byte)Math.Max(0, Math.Min(100, percent));
                screen.InvokeMethod("WmiSetBrightness", p, null);
            }
            System.Threading.Thread.Sleep(150);
            // Some screens only have certain steps, so any move away from the old level counts.
            if (before != percent && ReadBrightness() == before && Math.Abs(before.Value - percent) > 5) throw new HardwareException(ReadAutoBrightness() == true ? "Automatic brightness is in charge right now. Choose Manual first." : "The screen kept its old brightness.");
        }

        public string ReadBatteryHealth()
        {
            object design = Get(QueryIfPresent(Wmi, "SELECT DesignedCapacity FROM BatteryStaticData").FirstOrDefault(), "DesignedCapacity");
            object full = Get(QueryIfPresent(Wmi, "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity").FirstOrDefault(), "FullChargedCapacity");
            object cycles = Get(QueryIfPresent(Wmi, "SELECT CycleCount FROM BatteryCycleCount").FirstOrDefault(), "CycleCount");
            return Readings.Health(Convert.ToDouble(design), Convert.ToDouble(full), cycles == null ? (int?)null : Convert.ToInt32(cycles));
        }

        public int? ReadBatteryLeft()
        {
            var b = new byte[32];
            return CallNtPowerInformation(5, IntPtr.Zero, 0, b, 32) == 0 ? Readings.BatteryLeft(b) : null;
        }

        public BatteryHistory ReadBatteryHistory() { return BatteryRecords.History(7); }
        public AppPowerList[] ReadAppPower() { return BatteryRecords.Apps(TimeSpan.FromDays(1), TimeSpan.FromDays(7)); }
        public string LatestRelease() { return AppRelease.Latest(); }

        // ---- Sound ----

        public SoundState ReadSound() { return Sound.Read(); }
        public void SetVolume(bool microphone, int percent) { Sound.SetLevel(microphone, percent); }
        public void SetMute(bool microphone, bool mute) { Sound.SetMute(microphone, mute); }

        // ---- Background software ----

        static List<ManagementObject> Services(SoftwareGroup g)
        {
            return Query(@"root\cimv2", "SELECT * FROM Win32_Service WHERE " + string.Join(" OR ", g.Services.Select(n => "Name='" + n + "'")));
        }

        static List<ManagementObject> Programs(SoftwareGroup g)
        {
            return Query(@"root\cimv2", "SELECT ProcessId, ExecutablePath, WorkingSetSize FROM Win32_Process").Where(p => g.Owns(p["ExecutablePath"] as string)).ToList();
        }

        /// <summary>Windows' own list of store apps that start at sign-in, limited to this group. State 2 is on, 1 is turned off by the owner.</summary>
        static List<string> Startups(SoftwareGroup g)
        {
            var found = new List<string>();
            if (g.Packages.Length == 0 || !Owner.IsHere()) return found;
            using (var root = Registry.CurrentUser.OpenSubKey(StartupTasks))
                foreach (string package in root == null ? new string[0] : root.GetSubKeyNames().Where(n => g.Packages.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase))))
                    using (var k = root.OpenSubKey(package))
                        foreach (string task in k.GetSubKeyNames())
                            using (var t = k.OpenSubKey(task)) if (t.GetValue("State") is int) found.Add(package + @"\" + task);
            return found;
        }

        static void SetStartup(string task, int from, int to)
        {
            using (var k = Registry.CurrentUser.OpenSubKey(StartupTasks + @"\" + task, true))
                if (k != null && k.GetValue("State") as int? == from) k.SetValue("State", to, RegistryValueKind.DWord);
        }

        public SoftwareState ReadSoftware(SoftwareGroup g)
        {
            var services = Services(g);
            if (services.Count == 0) return null;
            var programs = Programs(g);
            using (var k = Registry.LocalMachine.OpenSubKey(Saved + @"\" + g.Saved))
                return new SoftwareState
                {
                    Services = services.Count, Running = services.Count(x => (string)x["State"] == "Running"), Programs = programs.Count,
                    Megabytes = programs.Sum(x => Convert.ToInt64(x["WorkingSetSize"])) / 1048576, Paused = k != null && k.ValueCount > 0
                };
        }

        static uint Call(ManagementObject service, string method, string argument = null)
        {
            using (var p = argument == null ? null : service.GetMethodParameters(method))
            {
                if (p != null) p["StartMode"] = argument;
                using (var r = service.InvokeMethod(method, p, null)) return Convert.ToUInt32(r["ReturnValue"]);
            }
        }

        const string StartupMark = "Startup ";

        public void PauseSoftware(SoftwareGroup g)
        {
            var problems = new List<string>();
            var services = Services(g);
            // Save every setting before changing the first one.
            using (var k = Registry.LocalMachine.CreateSubKey(Saved + @"\" + g.Saved))
            {
                foreach (var x in services)
                    if (k.GetValue((string)x["Name"]) == null) k.SetValue((string)x["Name"], SavedService.Write((string)x["StartMode"], (string)x["State"]));
                foreach (string task in Startups(g))
                    using (var t = Registry.CurrentUser.OpenSubKey(StartupTasks + @"\" + task)) if (t.GetValue("State") as int? == 2) k.SetValue(StartupMark + task, "2");
            }
            foreach (string task in Startups(g)) SetStartup(task, 2, 1);
            // Disable them all first, so that none starts another again.
            // Windows refuses this (code 2) for the service of a store app, which can only be stopped until the next restart.
            foreach (var x in services) { uint c = Call(x, "ChangeStartMode", "Disabled"); if (c != 0 && !(c == 2 && g.Packages.Length > 0)) problems.Add(x["Name"] + " (code " + c + ")"); }
            foreach (var x in services.Where(x => (string)x["State"] == "Running")) { uint c = Call(x, "StopService"); if (c != 0 && c != 5) problems.Add(x["Name"] + " would not stop (code " + c + ")"); }
            for (int i = 0; i < 20 && Services(g).Any(x => (string)x["State"] != "Stopped"); i++) System.Threading.Thread.Sleep(1000);
            problems.AddRange(Services(g).Where(x => (string)x["State"] != "Stopped").Select(x => x["Name"] + " is still running"));
            // The services leave their helper programs behind. Without a service they do nothing but hold memory.
            if (problems.Count == 0)
                for (int i = 0; i < 5; i++)
                {
                    var left = Programs(g);
                    if (left.Count == 0) break;
                    foreach (var x in left)
                        try { using (var p = System.Diagnostics.Process.GetProcessById(Convert.ToInt32(x["ProcessId"]))) if (g.Owns(p.MainModule.FileName)) p.Kill(); }
                        catch (Exception) { } // already gone, or counted below
                    System.Threading.Thread.Sleep(600);
                    if (i == 4 && Programs(g).Count > 0) problems.Add(Programs(g).Count + " programs would not close; a restart ends them");
                }
            if (problems.Count > 0) throw new HardwareException("Not everything paused: " + string.Join("; ", problems.Distinct()) + ". Running puts everything back.");
        }

        public void RestoreSoftware(SoftwareGroup g)
        {
            var problems = new List<string>();
            using (var k = Registry.LocalMachine.CreateSubKey(Saved + @"\" + g.Saved))
            {
                var services = Services(g).Where(x => SavedService.Read(k.GetValue((string)x["Name"]) as string) != null).ToList();
                foreach (var x in services.Where(x => SavedService.Write((string)x["StartMode"], "") != SavedService.Write(((string)k.GetValue((string)x["Name"])).Split('|')[0], ""))) { uint c = Call(x, "ChangeStartMode", SavedService.Read((string)k.GetValue((string)x["Name"])).Item1); if (c != 0) problems.Add(x["Name"] + " (code " + c + ")"); }
                if (problems.Count > 0) throw new HardwareException("Not everything was restored: " + string.Join("; ", problems) + ". Try again.");
                foreach (string task in Startups(g).Where(t => k.GetValue(StartupMark + t) != null)) SetStartup(task, 1, 2);
                foreach (var x in services)
                {
                    uint c = SavedService.Read((string)k.GetValue((string)x["Name"])).Item2 ? Call(x, "StartService") : 0;
                    if (c != 0 && c != 10) problems.Add(x["Name"] + " (code " + c + ")"); // 10: already running
                }
                foreach (string n in k.GetValueNames()) k.DeleteValue(n);
            }
            if (problems.Count > 0) throw new HardwareException("Restored, but these start only after a restart: " + string.Join("; ", problems));
        }

        // ---- Startup apps ----

        public List<StartupApp> ReadStartupApps() { return StartupApps.Read(); }
        public void SetStartupApp(StartupApp a, bool on) { StartupApps.Set(a, on); }

        // ---- Updates ----

        /// <summary>Hardware ID to driver version, for every device that is present. The lowest version where several share an ID.</summary>
        static Dictionary<string, string> InstalledDrivers()
        {
            var versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in Query(@"root\cimv2", "SELECT DeviceID, DriverVersion FROM Win32_PnPSignedDriver"))
                if (d["DeviceID"] is string && d["DriverVersion"] is string) versions[(string)d["DeviceID"]] = (string)d["DriverVersion"];
            var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in Query(@"root\cimv2", "SELECT DeviceID, HardwareID, CompatibleID FROM Win32_PnPEntity"))
            {
                string v;
                if (!(d["DeviceID"] is string) || !versions.TryGetValue((string)d["DeviceID"], out v)) continue;
                foreach (string id in (d["HardwareID"] as string[] ?? new string[0]).Concat(d["CompatibleID"] as string[] ?? new string[0]).Where(id => id != null))
                    if (!found.ContainsKey(id) || Versions.Newer(found[id], v)) found[id] = v;
            }
            return found;
        }

        public UpdateList CheckUpdates() { return UpdateHelper.Ask(); }

        /// <summary>The check itself. It runs in the helper.</summary>
        public UpdateList FindUpdates()
        {
            var all = new UpdateList();
            var installed = InstalledDrivers();
            string bios = (Query(@"root\cimv2", "SELECT SMBIOSBIOSVersion FROM Win32_BIOS")[0]["SMBIOSBIOSVersion"] as string ?? "").Trim();
            var windows = System.Threading.Tasks.Task.Run(() => WindowsUpdates.Search(installed, bios));
            if (isDell)
                try
                {
                    string model = Get(Query(@"root\cimv2", "SELECT SystemSKUNumber FROM Win32_ComputerSystem").FirstOrDefault(), "SystemSKUNumber") as string ?? "";
                    all.Items.AddRange(DellCatalog.Check(model.Trim(), installed, bios, out all.Compared));
                }
                catch (Exception e) { all.Problems.Add("Dell: " + e.Message); }
            try { all.Items.AddRange(windows.Result); }
            catch (AggregateException e) { all.Problems.Add("Windows Update: " + e.GetBaseException().Message.Trim()); }
            return all;
        }

        // ---- Report (reads only) ----

        public string Report()
        {
            var sb = new StringBuilder("XPS Control " + App.Version + " report (no serial numbers)\r\n");
            Action<string, Func<string>> Try = (title, read) =>
            {
                string v;
                try { v = read(); } catch (Exception e) { v = "ERROR " + e.GetType().Name + ": " + e.Message; }
                sb.Append(title).Append(": ").Append(v).Append("\r\n");
            };
            Try("Model", () => Model);
            Try("BIOS", () => Query(@"root\cimv2", "SELECT SMBIOSBIOSVersion FROM Win32_BIOS")[0]["SMBIOSBIOSVersion"] as string);
            Try("Windows", () => Query(@"root\cimv2", "SELECT Version FROM Win32_OperatingSystem")[0]["Version"] as string);
            Try("CPU", () => Query(@"root\cimv2", "SELECT Name FROM Win32_Processor")[0]["Name"] as string);
            Try("Graphics", () => string.Join("; ", Query(@"root\cimv2", "SELECT Name, DriverVersion FROM Win32_VideoController").Select(g => g["Name"] + " " + g["DriverVersion"])));
            Try("Thermal, SMBIOS call", () =>
            {
                var b = SmbiosCall(0, 0);
                return Frame(b);
            });
            Try("Thermal, BIOS attribute", () => Describe(ReadEnum("ThermalManagement")));
            Try("Charging", () => Describe(ReadEnum("PrimaryBattChargeCfg")));
            Try("Charge start/stop", () => Number(ReadInt("CustomChargeStart")) + " / " + Number(ReadInt("CustomChargeStop")));
            Try("Windows power mode", () => ReadPowerMode().ToString());
            Try("CPU boost modes, plugged in/battery", () => { var m = BoostModes(ActiveScheme()); return m == null ? "not present" : m.Item1 + " / " + m.Item2; });
            Try("Live readings", () => ReadLive().ToString());
            Try("Brightness", () => Number(ReadBrightness()));
            Try("Modes", () => string.Join("; ", Profile.All.Select(p => p.Name + ": " + p.Note)));
            Try("Battery", () => ReadBatteryHealth() ?? "not reported");
            Try("Battery report, 7 days", () =>
            {
                var h = ReadBatteryHistory();
                Func<double, string> n = v => v.ToString("0.0", CultureInfo.InvariantCulture);
                return h == null ? "no battery" : n(h.Full) + " of " + n(h.Design) + " Wh, in use " + n(h.Used) + " Wh in " + n(h.UsedHours) + " h, asleep or off " + n(h.Asleep) + " Wh in " + n(h.AsleepHours) + " h, around restarts " + n(h.Uncounted) + " Wh";
            });
            // Only totals: which apps the owner uses is nobody else's business.
            Try("Energy record, 1 and 7 days", () => string.Join("; ", ReadAppPower().Select(p => p.Apps.Count + " apps, " + p.Known.ToString("0.0", CultureInfo.InvariantCulture) + " of " + p.Total.ToString("0.0", CultureInfo.InvariantCulture) + " Wh")));
            Try("Temperature zone names", () => string.Join("; ", QueryIfPresent(Wmi, "SELECT InstanceName, Temperature FROM EsifDeviceInformation").Select(z => z["InstanceName"] + "=" + z["Temperature"])));
            Try("Temperature zones", () => string.Join("; ", QueryIfPresent(Wmi, "SELECT * FROM EsifDeviceInformation").Select(z => z["Temperature"] + "")));
            foreach (string name in new[] { "KeyboardIllumination", "KbdBacklightTimeoutAc", "KbdBacklightTimeoutBatt", "FnLock" })
                Try(name, () => Describe(ReadEnum(name)));
            Try("Keyboard light, features", () => Frame(SmbiosCall(4, 11, 0, 0)));
            Try("Keyboard light, state", () => Frame(SmbiosCall(4, 11, 1, 0)));
            Try("Charging tokens", () =>
            {
                var tokens = Tokens.Parse(Get(QueryIfPresent(Wmi, "SELECT * FROM MSSmBios_RawSMBiosTables").FirstOrDefault(), "SMBiosData") as byte[]);
                var lines = Tokens.Charging.Where(c => tokens.ContainsKey(c.Key)).Select(c =>
                {
                    var t = tokens[c.Key];
                    var reply = SmbiosCall(0, 0, (uint)t.Item1, 0); // class 0 reads; class 1 would write
                    string now = ThermalFrame.Status(reply) == 0 ? BitConverter.ToInt32(reply, 24).ToString() : "unreadable";
                    return c.Value + " at 0x" + t.Item1.ToString("X") + ", value " + t.Item2 + ", now " + now;
                });
                return tokens.Count + " tokens in total; " + string.Join("; ", lines);
            });
            // The values are what each setting would be compared with, not what is set now.
            Try("All usable tokens, id@location=value", () => Tokens.List(Tokens.Parse(Get(QueryIfPresent(Wmi, "SELECT * FROM MSSmBios_RawSMBiosTables").FirstOrDefault(), "SMBiosData") as byte[])));
            Try("Screen refresh rate", () => { var s = ReadRefresh(); return s == null ? "one rate only" : s.Current + " Hz of " + string.Join(", ", s.Rates.OrderBy(r => r)) + (s.Auto ? ", auto" : "") + (s.Dynamic ? ", dynamic" : s.CanBeDynamic ? ", can be dynamic" : ""); });
            Try("Picture settings (Intel)", () => { var p = ReadTuning(); return p == null ? "not present" : "strength " + p.Strength + ", contrast " + p.Contrast + ", mid-tones " + p.Midtones + (p.Usable ? "" : ", not in this color mode"); });
            Try("Sound", () => { var a = ReadSound(); return a == null ? "no device" : "speakers " + Number(a.Speakers) + (a.SpeakersMuted ? " muted" : "") + ", microphone " + Number(a.Microphone) + (a.MicrophoneMuted ? " muted" : ""); });
            Try("Startup apps", () => string.Join("; ", ReadStartupApps().Select(a => a.Name + (a.On ? " on" : " off"))));
            foreach (var g in SoftwareGroup.All)
                Try(g.Title, () => { var a = ReadSoftware(g); return a == null ? "not installed" : a.Programs + " programs, " + a.Megabytes + " MB, " + a.Running + " of " + a.Services + " services running" + (a.Paused ? ", paused" : ""); });
            Try("Intel screen power saving on battery", () => { var s = ReadScreenSaving(); return s == null ? "not present" : "level " + s.Level + " of " + s.Max; });
            Try("Automatic brightness", () => { var v = ReadAutoBrightness(); return v == null ? "no light sensor" : v.Value ? "on" : "off"; });
            Try("Color", () => { var s = ReadColor(); return s == null ? "no choice" : s.Mode + " of " + string.Join(", ", s.Modes) + (s.Limited ? ", limited by Windows now" : ""); });
            Try("Wi-Fi", () => { var s = ReadWifi(); return s == null ? "no card" : s.Down + " down, " + s.Up + " up; band setting " + (s.Band ?? "none") + " of " + string.Join(", ", s.Bands.Select(b => b.Key + "=" + b.Value)); });
            Try("Intel contrast in bright light", () => { var v = ReadContrast(); return v == null ? "not present" : v.Value ? "on" : "off"; });
            Try("Intel settings for games", () => { var g = ReadGames(); return g == null ? "not present" : "frame limit " + g.Limit + " (" + g.Min + " to " + g.Max + "), low latency " + (g.LowLatency == null ? "not offered" : g.LowLatency.ToString()); });
            foreach (var s in PlanSetting.All)
                Try(s.Title + ", plugged in / battery", () => { uint? ac = ReadPlanSetting(s, true), dc = ReadPlanSetting(s, false); return ac == null ? "not present" : s.Name(ac.Value) + " / " + s.Name(dc.Value); });
            Try("Presence sensing", () => { var p = ReadPresence(); return p == null ? "not present" : string.Join("; ", p.Select(x => x.Key.Label + ": " + (x.Value ? "on" : "off"))); });
            Try("Touchpad", () => { var p = ReadTouchpad(); return p == null ? "not present" : p.ToString(); });
            Try("Windows suggestions", () => ReadSuggestions() + "");
            foreach (string name in new[] { "ThermalMode", "ChargingMode" })
                Try("Dell Optimizer, " + name, () => DellTool("SystemPowerConfiguration." + name));
            foreach (string name in new[] { "BFn", "DDVWmiMethodFunction", "AWCCWmiMethodFunction" })
                Try("Class " + name, () => QueryIfPresent(Wmi, "SELECT * FROM " + name).Count + " instance(s)");
            Try("BIOS settings", () => QueryIfPresent(Attributes, "SELECT AttributeName FROM EnumerationAttribute").Count + " list settings, " +
                QueryIfPresent(Attributes, "SELECT AttributeName FROM IntegerAttribute").Count + " number settings");
            Try("Sensor interface version", () => Ddv("ReturnVersion", 0, "argr") + "");
            Try("Fans", () => Sensors.Fans(Ddv("FanSensorInformation", 0, "RawData") as byte[]));
            Try("Temperatures", () => Sensors.Temperatures(Ddv("ThermalSensorInformation", 0, "RawData") as byte[]));
            foreach (string name in new[] { "BatteryCycleCount", "BatteryDesignCapacity", "BatteryFullChargeCapacity" })
                Try(name, () => Ddv(name, 1, "argr") + "");
            Try("Diagnostics interface", Diagnostics);
            Try("SupportAssist Remediation version", () =>
            {
                string path = Get(Query(@"root\cimv2", "SELECT PathName FROM Win32_Service WHERE Name='Dell SupportAssist Remediation'").FirstOrDefault(), "PathName") as string;
                if (path == null) return "not installed";
                path = path.StartsWith("\"") ? path.Substring(1, path.IndexOf('"', 1) - 1) : path;
                return System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileVersion;
            });
            Try("Dell services", () => string.Join("; ", Query(@"root\cimv2", "SELECT Name, State, StartMode FROM Win32_Service WHERE Name LIKE 'Dell%' OR Name LIKE 'SupportAssist%' OR DisplayName LIKE 'Dell%'")
                .Select(x => x["Name"] + " (" + x["State"] + ", " + x["StartMode"] + ")")));
            Try("Dell programs running", () => string.Join("; ", Query(@"root\cimv2", "SELECT Name, WorkingSetSize FROM Win32_Process WHERE Name LIKE 'Dell%' OR Name LIKE 'SupportAssist%'")
                .Select(x => x["Name"] + " " + Convert.ToInt64(x["WorkingSetSize"]) / 1048576 + " MB")));
            return sb.ToString();
        }

        /// <summary>Returns eax and edx.</summary>
        static Tuple<uint, uint> Diag(ManagementObject d, uint code, uint argument)
        {
            if (!DiagRead.Allowed(code)) throw new ArgumentOutOfRangeException("code");
            using (var p = d.GetMethodParameters("Execute"))
            {
                var values = new Dictionary<string, uint> { { "Eax", code }, { "Ebx", argument }, { "Ecx", 0 }, { "Edx", 0 } };
                foreach (var v in values) { p[v.Key + "Len"] = 4; p[v.Key + "Val"] = BitConverter.GetBytes(v.Value); }
                using (var o = d.InvokeMethod("Execute", p, null))
                    return Tuple.Create(BitConverter.ToUInt32((byte[])o["EaxVal"], 0), BitConverter.ToUInt32((byte[])o["EdxVal"], 0));
            }
        }

        static string Diagnostics()
        {
            var d = QueryIfPresent(@"root\dcim\sysman\diagnostics", "SELECT * FROM LegacyDiags").FirstOrDefault();
            if (d == null) return "not present";
            using (d)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var sig = Diag(d, DiagRead.Signature, 0);
                if (!IsDellDiagnostics(sig)) return "present, wrong signature " + sig.Item1.ToString("X") + " " + sig.Item2.ToString("X");
                var parts = new List<string> { "answers in " + clock.ElapsedMilliseconds + " ms" };
                for (uint i = 0; i < 2; i++)
                {
                    uint r = Diag(d, DiagRead.FanSpeed, i).Item1;
                    parts.Add("fan " + i + "=" + (DiagRead.Failed(r, DiagRead.FanSpeed) ? "no answer" : (r & 0xFFFF) + " rpm"));
                }
                for (uint i = 0; i < 10; i++)
                {
                    uint r = Diag(d, DiagRead.Temperature, i).Item1;
                    if (!DiagRead.Failed(r, DiagRead.Temperature) && (r & 0xFF) <= 127) parts.Add("sensor " + i + "=" + (r & 0xFF) + " C");
                }
                return string.Join("; ", parts) + "; total " + clock.ElapsedMilliseconds + " ms";
            }
        }

        /// <summary>Calls one of the read methods of Dell's DDV sensor interface; null when the laptop lacks it.</summary>
        static object Ddv(string method, uint arg, string result)
        {
            var d = QueryIfPresent(Wmi, "SELECT * FROM DDVWmiMethodFunction").FirstOrDefault();
            if (d == null) return null;
            using (d)
            using (var p = d.GetMethodParameters(method))
            {
                p["arg2"] = arg;
                using (var o = d.InvokeMethod(method, p, null)) return Get(o, result);
            }
        }

        static string Number(int? n) { return n == null ? "none" : n.ToString(); }

        static string Frame(byte[] b)
        {
            return b == null ? "interface not present" : b.Length + " bytes, " + BitConverter.ToString(b, 0, Math.Min(44, b.Length));
        }

        static string Describe(Tuple<string, List<string>> a) { return a == null ? "not present" : a.Item1 + " (allowed: " + string.Join(", ", a.Item2) + ")"; }
    }

    /// <summary>Pretend laptop for looking at the window on any PC. Touches nothing.</summary>
    class DemoHardware : IHardware
    {
        readonly ThermalState thermal = new ThermalState { Supported = (Thermal)15, Current = Thermal.Balanced };
        readonly ChargeState charge = new ChargeState { Mode = "Adaptive", Start = 50, Stop = 80, Supported = new List<string> { "Adaptive", "Standard", "Express", "PrimAcUse", "Custom" } };
        public bool Charger; // tests plug it in
        readonly Guid[] power = { PowerModes.Balanced, PowerModes.Balanced }; readonly bool[] boost = { true, true }; // on battery, plugged in
        int Source { get { return Charger ? 1 : 0; } }
        static void Wait() { System.Threading.Thread.Sleep(300); }
        readonly bool locked; // like the XPS 13 DX13260, which offers neither thermal modes nor charging control
        public DemoHardware(bool locked) { this.locked = locked; }
        public string Model { get { return "Demo laptop"; } }
        public ThermalState ReadThermal() { return locked ? null : new ThermalState { Supported = thermal.Supported, Current = thermal.Current }; }
        public void SetThermal(Thermal m)
        {
            Wait();
            if (m == Thermal.Cool) throw new HardwareException("The laptop kept its old thermal mode. (demo of a refusal)");
            thermal.Current = m;
        }
        public ChargeState ReadCharge() { return locked ? null : new ChargeState { Mode = charge.Mode, Start = charge.Start, Stop = charge.Stop, Supported = charge.Supported }; }
        public void SetChargeMode(string t) { Wait(); charge.Mode = t; }
        public void SetChargeLimit(int stop) { Wait(); charge.Mode = "Custom"; charge.Stop = stop; charge.Start = ChargeRules.StartFor(stop); }
        public Guid PlanId { get; set; }
        public string ScreenId { get { return "Demo screen"; } }
        public uint? BoostLevel(bool ac) { return boost[ac ? 1 : 0] ? 2u : 0u; }
        public void SetBoostLevel(bool ac, uint value) { boost[ac ? 1 : 0] = value != 0; }
        public Guid ReadPowerMode() { return power[Source]; }
        public void SetPowerMode(Guid m) { Wait(); power[Source] = m; }
        public bool? ReadBoost() { return boost[Source]; }
        public void SetBoost(bool on) { Wait(); boost[Source] = on; }
        readonly List<StartupApp> startup = new List<StartupApp> { new StartupApp { Name = "Microsoft Edge", On = true }, new StartupApp { Name = "Microsoft Teams", On = true }, new StartupApp { Name = "Demo Launcher" } };
        public List<StartupApp> ReadStartupApps() { return startup; }
        public void SetStartupApp(StartupApp a, bool on) { Wait(); a.On = on; }
        int step, brightness = 46;
        public LiveState ReadLive()
        {
            Func<double, double, double, double> wave = (middle, swing, pace) => middle + swing * Math.Sin(step / pace) + swing / 3 * Math.Sin(step / 1.3);
            step++;
            return new LiveState { Cpu = wave(28, 16, 4), Ghz = boost[Source] ? 3.4 : 1.8, Gpu = wave(12, 7, 6), Temperature = Math.Round(wave(46, 4, 9)), Watts = -wave(7.4, 2, 5), Memory = wave(9.1, 0.3, 8), MemoryTotal = 15.6, Mbps = wave(40, 28, 3), Fan = locked ? (double?)Math.Round(Math.Max(0, wave(1800, 2200, 5))) : null };
        }
        public UpdateList CheckUpdates()
        {
            Wait();
            var all = new UpdateList { Compared = 9 };
            all.Items.Add(new UpdateItem { Name = "Demo Wi-Fi Driver", Installed = "24.50.0.4", Offered = "24.70.0.3", Date = new DateTime(2026, 9, 11), Megabytes = 19, Page = "https://www.dell.com/support/home/drivers/driversdetails" });
            all.Items.Add(new UpdateItem { Name = "BIOS", Installed = "1.6.0", Offered = "1.6.1", Date = new DateTime(2026, 7, 16) });
            return all;
        }
        public int? ReadBrightness() { return brightness; }
        public void SetBrightness(int percent) { Wait(); brightness = percent; }
        public string ReadBatteryHealth() { return Readings.Health(52000, 50400, 31); }
        public int? Left = 40000; // tests drain it
        public int? ReadBatteryLeft() { return Charger ? null : Left; }
        public BatteryHistory ReadBatteryHistory()
        {
            Wait();
            var h = new BatteryHistory { Design = 52, Full = 50.4, Cycles = 31, Used = 71.5, UsedHours = 10.4, Asleep = 9.8, AsleepHours = 61 };
            double[] used = { 11.2, 6.1, 0, 14.8, 9.3, 18.6, 11.5 }, asleep = { 1.9, 1.2, 0, 1.6, 0.9, 2.4, 1.8 };
            for (int i = 0; i < 3; i++)
                h.Gaps.Add(new SleepGap { Start = DateTime.Today.AddDays(-1 - i).AddHours(23), Hours = 8 - 0.5 * i, Wh = asleep[6 - i] });
            for (int i = 0; i < 7; i++) h.Days.Add(new BatteryDay { Day = DateTime.Today.AddDays(i - 6), Used = used[i], Asleep = asleep[i] });
            return h;
        }
        public AppPowerList[] ReadAppPower()
        {
            Wait();
            Func<double, AppPowerList> list = part => new AppPowerList { Total = 21 * part, Apps = new[] { "Microsoft Edge", "Windows itself", "Demo Studio with a rather long name", "Teams", "Demo Player", "Demo Mail", "Demo Notes", "Demo Sync", "Demo Chat" }.Select((n, i) => new AppPower { Name = n, Wh = 5.2 * part / (i + 1) }).ToList() };
            return new[] { list(1), list(4.2) };
        }
        public string LatestRelease() { Wait(); return "0.99.0"; }
        readonly HashSet<SoftwareGroup> asleep = new HashSet<SoftwareGroup>();
        public SoftwareState ReadSoftware(SoftwareGroup g) { bool p = asleep.Contains(g), dell = g == SoftwareGroup.Dell; return new SoftwareState { Services = dell ? 4 : 1, Running = p ? 0 : dell ? 4 : 1, Programs = p ? 0 : dell ? 17 : 4, Megabytes = p ? 0 : dell ? 1145 : 270, Paused = p }; }
        public void PauseSoftware(SoftwareGroup g) { Wait(); asleep.Add(g); }
        public void RestoreSoftware(SoftwareGroup g) { Wait(); asleep.Remove(g); }
        ColorTuning tuning = new ColorTuning();
        readonly SoundState sound = new SoundState { Speakers = 60, Microphone = 91 };
        public ColorTuning ReadTuning() { var t = ColorTuning.Parse(tuning.Save()); t.Usable = color == ScreenColor.Standard; return t; }
        public void SetTuning(ColorTuning t) { Wait(); tuning = t; }
        public SoundState ReadSound() { return sound; }
        public void SetVolume(bool microphone, int percent) { Wait(); if (microphone) sound.Microphone = percent; else sound.Speakers = percent; }
        public void SetMute(bool microphone, bool mute) { Wait(); if (microphone) sound.MicrophoneMuted = mute; else sound.SpeakersMuted = mute; }
        readonly RefreshState screen = new RefreshState { Current = 60, Rates = new List<int> { 30, 48, 60, 75, 100, 120 } };
        int saving = 3;
        public RefreshState ReadRefresh() { return new RefreshState { Current = screen.Current, Auto = screen.Auto, Dynamic = screen.Dynamic, CanBeDynamic = true, Rates = screen.Rates }; }
        public void SetRefresh(int hz) { Wait(); screen.Auto = hz == 0; screen.Dynamic = hz == RefreshState.Dynamically; if (hz == 0) ApplyAutoRefresh(); else screen.Current = screen.Dynamic ? 60 : hz; }
        public void ApplyAutoRefresh() { if (screen.Auto) screen.Current = RefreshRules.AutoRate(screen.Rates, PluggedIn); }
        bool autoBrightness = true, autostart; string color = ScreenColor.Standard, band = "0";
        readonly Dictionary<string, string> options = new Dictionary<string, string>();
        public bool PluggedIn { get { return Charger; } }
        public bool? ReadAutoBrightness() { return autoBrightness; }
        public void SetAutoBrightness(bool on) { Wait(); autoBrightness = on; }
        public ColorState ReadColor() { return new ColorState { Mode = color, Limited = true, Modes = new List<string> { ScreenColor.Standard, ScreenColor.Accurate, ScreenColor.Hdr } }; }
        public void SetColor(string mode) { Wait(); color = mode; if (mode != ScreenColor.Standard) tuning = new ColorTuning(); }
        public WifiState ReadWifi() { return new WifiState { Down = band == "0" ? 244 : 1201, Up = band == "0" ? 122 : 1081, Band = band, Bands = WifiBands.Choices(new[] { "1. No Preference", "3. Prefer 5GHz band", "5. Prefer 5GHz + 6GHz band" }, new[] { "0", "2", "4" }) }; }
        public void SetWifiBand(string value) { Wait(); band = value; }
        public bool ReadAutostart() { return autostart; }
        public void SetAutostart(bool on) { Wait(); autostart = on; }
        public string GetOption(string name) { string v; return options.TryGetValue(name, out v) ? v : null; }
        public void SetOption(string name, string value) { if (value == null) options.Remove(name); else options[name] = value; }
        public ScreenSaving ReadScreenSaving() { return new ScreenSaving { Level = saving, Max = 3 }; }
        public void SetScreenSaving(int level) { Wait(); saving = level; }
        readonly Dictionary<string, uint> plan = new Dictionary<string, uint>();
        public uint? ReadPlanSetting(PlanSetting s, bool pluggedIn)
        {
            uint v;
            if (plan.TryGetValue(s.Title + pluggedIn, out v)) return v;
            v = s == PlanSetting.Cooling ? (pluggedIn ? 1u : 0u) : s.BatteryOnly ? 30u : s.Title.EndsWith("after") ? (pluggedIn ? 600u : 180u) : s.Title.StartsWith("Wi-Fi") ? (pluggedIn ? 0u : 2u) : 1u; // as the DX13260 came
            return v;
        }
        public void SetPlanSetting(PlanSetting s, bool pluggedIn, uint value) { Wait(); plan[s.Title + pluggedIn] = value; }
        readonly HashSet<PresenceSwitch> presence = new HashSet<PresenceSwitch>();
        public List<KeyValuePair<PresenceSwitch, bool>> ReadPresence() { return PresenceSwitch.All.Select(s => new KeyValuePair<PresenceSwitch, bool>(s, presence.Contains(s))).ToList(); }
        public void SetPresence(PresenceSwitch s, bool on) { Wait(); if (on) presence.Add(s); else presence.Remove(s); }
        TouchpadState touchpad = new TouchpadState(TouchpadState.Empty()) { Tap = true, WithMouse = true, Speed = 10 };
        public TouchpadState ReadTouchpad() { return touchpad; }
        public void SetTouchpad(Action<TouchpadState> change) { Wait(); change(touchpad); }
        bool suggestions = true, contrast = true, latency; int limit;
        public bool? ReadSuggestions() { return suggestions; }
        public void SetSuggestions(bool shown) { Wait(); suggestions = shown; }
        public bool? ReadContrast() { return contrast; }
        public void SetContrast(bool on) { Wait(); contrast = on; }
        public GameState ReadGames() { return new GameState { Min = 30, Max = 300, Limit = limit, LowLatency = latency }; }
        public void SetFrameLimit(int fps) { Wait(); limit = fps; }
        public void SetLowLatency(bool on) { Wait(); latency = on; }
        public void RestartToBios() { throw new HardwareException("Demo mode: nothing was restarted."); }
        public string Report() { return "Demo mode: no hardware was read.\r\n"; }
    }
}
