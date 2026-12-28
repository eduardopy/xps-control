using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace XpsControl
{
    /// <summary>A setting of Windows' power plan, which has one value on battery and one plugged in.</summary>
    class PlanSetting
    {
        public string Title, Note; public Guid Group, Id;
        public bool BatteryOnly;
        Func<uint, string> name; uint[] usual;

        static readonly Guid Buttons = new Guid("4f971e89-eebd-4455-a8de-9e59040e7347");

        static string Minutes(uint seconds) { return seconds == 0 ? "Never" : seconds % 60 == 0 ? seconds / 60 + "" : seconds + " s"; }
        static string ButtonAction(uint v) { return Pick(v, "Nothing", "Sleep", "Hibernate", "Shut down", "Screen off"); }
        static string Pick(uint v, params string[] names) { return v < names.Length ? names[v] : v.ToString(CultureInfo.InvariantCulture); }

        public static readonly PlanSetting Cooling = new PlanSetting
        {
            Title = "When it gets warm", Note = "Fan first should be faster, slow down first quieter. Some laptops ignore this.",
            Group = new Guid("54533251-82be-4824-96c1-47b60b740d00"), Id = new Guid("94d3a615-a899-4ac5-ae2b-e4d8f634367f"), usual = new uint[] { 1, 0 }, name = v => Pick(v, "Slow down first", "Fan first")
        };

        public static readonly PlanSetting[] All =
        {
            Cooling,
            new PlanSetting { Title = "Wi-Fi power saving", Group = new Guid("19cbb8fa-5279-450e-9fac-8a3d5fedd0c1"), Id = new Guid("12bbebe6-58d6-4636-95bb-3217ef867c1a"), usual = new uint[] { 0, 1, 2, 3 }, name = v => Pick(v, "Off (fastest)", "Low", "Medium", "High") },
            new PlanSetting { Title = "Turn off the screen after (minutes)", Group = new Guid("7516b95f-f776-4464-8c53-06167f40cc99"), Id = new Guid("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e"), usual = new uint[] { 60, 180, 300, 600, 900, 1800, 0 }, name = Minutes },
            new PlanSetting { Title = "Sleep after (minutes)", Group = new Guid("238c9fa8-0aad-41ed-83f4-97be242c8f20"), Id = new Guid("29f6c1db-86da-48c5-9fdb-f2b67b1f44da"), usual = new uint[] { 180, 300, 600, 900, 1800, 3600, 0 }, name = Minutes },
            new PlanSetting { Title = "Closing the lid", Group = Buttons, Id = new Guid("5ca83367-6e45-459f-a27b-476b1d01c936"), usual = new uint[] { 0, 1, 2, 3 }, name = ButtonAction },
            new PlanSetting { Title = "Power button", Group = Buttons, Id = new Guid("7648efa3-dd9c-4e3e-b566-50f929386280"), usual = new uint[] { 0, 1, 2, 3 }, name = ButtonAction },
            new PlanSetting { Title = "Energy saver turns on below", BatteryOnly = true, Group = new Guid("de830923-a562-41af-a086-e3a2c6bad2da"), Id = new Guid("e69653ca-cf7f-4f05-aa73-cb833fa90ad4"), usual = new uint[] { 0, 20, 30, 50, 100 }, name = v => v == 0 ? "Never" : v == 100 ? "Always" : v + "%" }
        };

        public string Name(uint value) { return name(value); }

        /// <summary>The usual values, and any other value that is set now, so that the current one always has a button.</summary>
        public List<KeyValuePair<uint, string>> Choices(params uint?[] now)
        {
            var values = usual.ToList();
            foreach (uint v in now.Where(v => v != null).Select(v => v.Value).Where(v => !values.Contains(v)).Distinct())
            {
                int at = values.FindIndex(u => u > v);
                values.Insert(at >= 0 ? at : name == (Func<uint, string>)Minutes ? values.Count - 1 : values.Count, v); // "Never" stays last
            }
            return values.Select(v => new KeyValuePair<uint, string>(v, name(v))).ToList();
        }
    }

    /// <summary>Whether this app runs as the person who is signed in. As someone else, personal settings would go to the wrong account.</summary>
    static class Owner
    {
        [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)] static extern bool WTSQuerySessionInformationW(IntPtr server, int session, int what, out IntPtr text, out int bytes);
        [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr p);

        public static bool IsHere()
        {
            const int CurrentSession = -1, UserName = 5;
            IntPtr p; int n;
            if (!WTSQuerySessionInformationW(IntPtr.Zero, CurrentSession, UserName, out p, out n)) return false;
            try { return string.Equals(Marshal.PtrToStringUni(p), Environment.UserName, StringComparison.OrdinalIgnoreCase); } finally { WTSFreeMemory(p); }
        }
    }

    /// <summary>
    /// Windows' presence sensing, which notices whether someone sits at the laptop and looks at it. Windows does the work; this
    /// only turns its features on and off. Reached by name, because older Windows versions do not have these classes.
    /// </summary>
    class PresenceSwitch
    {
        public string Label, Supported, Enabled;

        public static readonly PresenceSwitch[] All =
        {
            new PresenceSwitch { Label = "Lock when I walk away", Supported = "IsLockOnLeaveSupported", Enabled = "IsLockOnLeaveEnabled" },
            new PresenceSwitch { Label = "Wake when I come back", Supported = "IsWakeOnApproachSupported", Enabled = "IsWakeOnApproachEnabled" },
            new PresenceSwitch { Label = "Dim when I look away", Supported = "IsAdaptiveDimmingSupported", Enabled = "IsAdaptiveDimmingEnabled" },
            new PresenceSwitch { Label = "Warn when someone looks over my shoulder", Supported = "IsOnlookerDetectionSupported", Enabled = "IsOnlookerDetectionEnabled" }
        };

        static Type Find(string name)
        {
            try { return Type.GetType("Windows.Devices.Sensors." + name + ", Windows.Devices.Sensors, ContentType=WindowsRuntime"); }
            catch (Exception) { return null; }
        }

        static object Call(Type type, string method, params object[] arguments)
        {
            try { return type.GetMethod(method, BindingFlags.Public | BindingFlags.Static).Invoke(null, arguments); }
            catch (TargetInvocationException e) { throw new HardwareException("Windows' presence sensing: " + e.InnerException.Message.Trim()); }
        }

        static bool IsOn(object o, string property)
        {
            var p = o == null ? null : o.GetType().GetProperty(property);
            return p != null && (bool)p.GetValue(o, null);
        }

        /// <summary>The features this laptop has and whether each is on; null without a presence sensor.</summary>
        public static List<KeyValuePair<PresenceSwitch, bool>> Read()
        {
            Type sensor = Find("HumanPresenceSensor"), settings = Find("HumanPresenceSettings");
            if (sensor == null || settings == null || !Owner.IsHere() || Call(sensor, "GetDefault") == null) return null;
            object now = Call(settings, "GetCurrentSettings");
            if (now == null) return null;
            object can = Call(settings, "GetSupportedFeaturesForSensorId", now.GetType().GetProperty("SensorId").GetValue(now, null));
            var found = All.Where(s => IsOn(can, s.Supported)).Select(s => new KeyValuePair<PresenceSwitch, bool>(s, IsOn(now, s.Enabled))).ToList();
            return found.Count == 0 ? null : found;
        }

        public void Set(bool on)
        {
            var settings = Find("HumanPresenceSettings");
            if (settings == null) throw new HardwareException("This Windows version has no presence sensing.");
            object now = Call(settings, "GetCurrentSettings");
            now.GetType().GetProperty(Enabled).SetValue(now, on, null);
            Call(settings, "UpdateSettings", now);
            if (IsOn(Call(settings, "GetCurrentSettings"), Enabled) != on) throw new HardwareException("Windows kept its old presence setting.");
        }
    }

    /// <summary>Windows' own touchpad settings. Raw is TOUCHPAD_PARAMETERS_V1, which Windows 11 24H2 introduced.</summary>
    class TouchpadState
    {
        const int Size = 44, Facts = 12, Choices = 16, SpeedAt = 24, TapBit = 2, ReversedBit = 9, WithMouseBit = 0;
        const uint GetParameters = 0xAE, SetParameters = 0xAF;
        [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint size, byte[] value, uint flags);

        public readonly byte[] Raw;
        public TouchpadState(byte[] raw) { Raw = raw; }

        bool Bit(int bit) { return (BitConverter.ToInt32(Raw, Choices) >> bit & 1) != 0; }
        void Bit(int bit, bool on) { int v = BitConverter.ToInt32(Raw, Choices); BitConverter.GetBytes(on ? v | 1 << bit : v & ~(1 << bit)).CopyTo(Raw, Choices); }

        public bool Tap { get { return Bit(TapBit); } set { Bit(TapBit, value); } }
        /// <summary>Off: content follows the fingers, as on a phone.</summary>
        public bool Reversed { get { return Bit(ReversedBit); } set { Bit(ReversedBit, value); } }
        public bool WithMouse { get { return Bit(WithMouseBit); } set { Bit(WithMouseBit, value); } }
        /// <summary>1 to 20.</summary>
        public int Speed { get { return BitConverter.ToInt32(Raw, SpeedAt); } set { BitConverter.GetBytes(Math.Max(1, Math.Min(20, value))).CopyTo(Raw, SpeedAt); } }

        public static byte[] Empty() { var b = new byte[Size]; b[0] = 1; return b; }

        /// <summary>Null without a precision touchpad, or on an older Windows.</summary>
        public static TouchpadState Read()
        {
            var b = Empty();
            return Owner.IsHere() && SystemParametersInfoW(GetParameters, Size, b, 0) && (b[Facts] & 1) != 0 ? new TouchpadState(b) : null;
        }

        /// <summary>Changes one thing and leaves the rest as Windows has it now.</summary>
        public static void Set(Action<TouchpadState> change)
        {
            const uint RememberAndTell = 3;
            var want = Read();
            if (want == null) throw new HardwareException("Windows found no touchpad it can set.");
            change(want);
            if (!SystemParametersInfoW(SetParameters, Size, want.Raw, RememberAndTell)) throw new HardwareException("Windows refused the touchpad setting.");
            var after = Read();
            if (after == null || after.Tap != want.Tap || after.Reversed != want.Reversed || after.WithMouse != want.WithMouse || after.Speed != want.Speed) throw new HardwareException("Windows kept its old touchpad setting.");
        }

        public override string ToString() { return "tap " + Tap + ", reversed " + Reversed + ", with mouse " + WithMouse + ", speed " + Speed; }
    }

    /// <summary>Tips, promoted apps and offers in Windows. Each value is one of Windows' own switches for this user; no value means on.</summary>
    static class Suggestions
    {
        const string Root = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\", Content = Root + "ContentDeliveryManager", Explorer = Root + @"Explorer\Advanced";

        static readonly KeyValuePair<string, string>[] Values = new[]
        {
            "SilentInstalledAppsEnabled", "PreInstalledAppsEnabled", "OemPreInstalledAppsEnabled", "SystemPaneSuggestionsEnabled", "SoftLandingEnabled",
            "SubscribedContent-310093Enabled", "SubscribedContent-338388Enabled", "SubscribedContent-338389Enabled",
            "SubscribedContent-338393Enabled", "SubscribedContent-353694Enabled", "SubscribedContent-353696Enabled"
        }.Select(n => new KeyValuePair<string, string>(Content, n)).Concat(new[]
        {
            new KeyValuePair<string, string>(Explorer, "ShowSyncProviderNotifications"), new KeyValuePair<string, string>(Explorer, "Start_IrisRecommendations"),
            new KeyValuePair<string, string>(Root + "UserProfileEngagement", "ScoobeSystemSettingEnabled")
        }).ToArray();

        public static int Count { get { return Values.Length; } }

        /// <summary>The values as text, in order; a dash stands for one that was never set.</summary>
        public static string Write(IEnumerable<int?> values) { return string.Join("|", values.Select(v => v == null ? "-" : v.Value.ToString(CultureInfo.InvariantCulture))); }

        /// <summary>Null when the text is not something Write made.</summary>
        public static List<int?> Parse(string saved)
        {
            var parts = (saved ?? "").Split('|');
            int n;
            if (parts.Length != Count || parts.Any(p => p != "-" && !int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out n))) return null;
            return parts.Select(p => p == "-" ? (int?)null : int.Parse(p, CultureInfo.InvariantCulture)).ToList();
        }

        public static List<int?> Now() { return Values.Select(v => Registry.GetValue(v.Key, v.Value, null) as int?).ToList(); }
        public static bool Shown(IEnumerable<int?> values) { return values.Any(v => v != 0); }

        public static void Set(IList<int?> values)
        {
            for (int i = 0; i < Count; i++)
                if (values[i] != null) Registry.SetValue(Values[i].Key, Values[i].Value, values[i].Value, RegistryValueKind.DWord);
                else using (var k = Registry.CurrentUser.OpenSubKey(Values[i].Key.Substring(Values[i].Key.IndexOf('\\') + 1), true)) if (k != null) k.DeleteValue(Values[i].Value, false);
        }
    }

    /// <summary>What Intel's driver offers for games. Limit is in frames per second, 0 when off. LowLatency is null when not offered.</summary>
    class GameState
    {
        public int Limit, Min, Max; public bool? LowLatency;
        public List<int> Limits() { return new[] { 0, 30, 60, 90, 120, Limit }.Where(l => l == 0 || (l >= Min && l <= Max)).Distinct().OrderBy(l => l).ToList(); }
    }

    /// <summary>An app that opens at sign-in. Place and Key say where Windows keeps its switch.</summary>
    class StartupApp { public string Name, Key; public StartupPlace Place; public bool On; }

    enum StartupPlace { User, Machine, Machine32, UserFolder, MachineFolder, Store }

    /// <summary>
    /// The same switches as Windows' own list of startup apps. An app stays installed and in the list, Windows just skips it.
    /// Scheduled tasks and services are not in that list, so not here either.
    /// </summary>
    static class StartupApps
    {
        const string Current = @"Software\Microsoft\Windows\CurrentVersion\", Approved = Current + @"Explorer\StartupApproved\", Classes = @"Software\Classes\Local Settings\" + Current + @"AppModel\";
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int SHLoadIndirectString(string source, System.Text.StringBuilder text, int size, IntPtr reserved);

        static RegistryKey Root(StartupPlace p) { return p == StartupPlace.User || p == StartupPlace.UserFolder || p == StartupPlace.Store ? Registry.CurrentUser : Registry.LocalMachine; }
        static string Switches(StartupPlace p) { return Approved + (p == StartupPlace.Machine32 ? "Run32" : p == StartupPlace.UserFolder || p == StartupPlace.MachineFolder ? "StartupFolder" : "Run"); }

        /// <summary>Windows marks a skipped app with an odd first byte. No mark means on.</summary>
        public static bool IsOn(byte[] mark) { return mark == null || mark.Length == 0 || mark[0] % 2 == 0; }

        /// <summary>The mark, with the time an app was turned off, as Windows writes it.</summary>
        public static byte[] Mark(bool on, DateTime now)
        {
            var b = new byte[12];
            b[0] = (byte)(on ? 2 : 3);
            if (!on) BitConverter.GetBytes(now.ToFileTimeUtc()).CopyTo(b, 4);
            return b;
        }

        /// <summary>The program in a command line, or null.</summary>
        public static string Program(string command)
        {
            string c = Environment.ExpandEnvironmentVariables(command ?? "").Trim();
            if (c.StartsWith("\"")) { int end = c.IndexOf('"', 1); return end < 2 ? null : c.Substring(1, end - 1); }
            int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe < 1 ? null : c.Substring(0, exe + 4);
        }

        /// <summary>Parts of Windows and of drivers, such as Windows Security and the sound helpers. Turning those off would only break something.</summary>
        public static bool IsWindows(string program) { return program != null && program.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\", StringComparison.OrdinalIgnoreCase); }

        public static string Title(string program, string otherwise)
        {
            try
            {
                string s = program == null ? null : System.Diagnostics.FileVersionInfo.GetVersionInfo(program).FileDescription;
                return string.IsNullOrWhiteSpace(s) ? otherwise : s.Trim();
            }
            catch (System.IO.IOException) { return otherwise; } // the program is gone
        }

        public static List<StartupApp> Read()
        {
            var found = new List<StartupApp>();
            foreach (var place in new[] { StartupPlace.User, StartupPlace.Machine, StartupPlace.Machine32 })
                using (var k = Root(place).OpenSubKey(place == StartupPlace.Machine32 ? @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run" : Current + "Run"))
                    foreach (string name in k == null ? new string[0] : k.GetValueNames().Where(n => n != ""))
                    {
                        string program = Program(k.GetValue(name) as string);
                        if (!IsWindows(program)) found.Add(new StartupApp { Name = Title(program, name), Key = name, Place = place });
                    }
            foreach (var place in new[] { StartupPlace.UserFolder, StartupPlace.MachineFolder })
            {
                string folder = Environment.GetFolderPath(place == StartupPlace.UserFolder ? Environment.SpecialFolder.Startup : Environment.SpecialFolder.CommonStartup);
                foreach (string file in System.IO.Directory.Exists(folder) ? System.IO.Directory.GetFiles(folder) : new string[0])
                    if (!file.EndsWith(@"\desktop.ini", StringComparison.OrdinalIgnoreCase)) found.Add(new StartupApp { Name = System.IO.Path.GetFileNameWithoutExtension(file), Key = System.IO.Path.GetFileName(file), Place = place });
            }
            foreach (var a in found)
                using (var k = Root(a.Place).OpenSubKey(Switches(a.Place))) a.On = IsOn(k == null ? null : k.GetValue(a.Key) as byte[]);
            found.AddRange(ReadStore());
            if (!Owner.IsHere()) found.RemoveAll(a => Root(a.Place) == Registry.CurrentUser); // somebody else's list
            return found.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Store apps have their own switch: 0 never on, 1 turned off by the owner, 2 on. Higher ones are set by an organization.</summary>
        static List<StartupApp> ReadStore()
        {
            var found = new List<StartupApp>();
            using (var root = Registry.CurrentUser.OpenSubKey(Classes + "SystemAppData"))
            using (var packages = Registry.CurrentUser.OpenSubKey(Classes + @"Repository\Packages"))
            {
                if (root == null || packages == null) return found;
                var installed = packages.GetSubKeyNames();
                foreach (string family in root.GetSubKeyNames())
                {
                    int cut = family.LastIndexOf('_');
                    string full = cut < 1 ? null : installed.FirstOrDefault(p => p.StartsWith(family.Substring(0, cut + 1), StringComparison.OrdinalIgnoreCase) && p.EndsWith(family.Substring(cut), StringComparison.OrdinalIgnoreCase));
                    if (full == null) continue; // left over from an app that is gone
                    using (var k = root.OpenSubKey(family))
                        foreach (string task in k.GetSubKeyNames())
                            using (var t = k.OpenSubKey(task))
                            {
                                var state = t.GetValue("State") as int?;
                                if (state >= 0 && state <= 2) found.Add(new StartupApp { Name = StoreName(packages, full, family.Substring(0, cut)), Key = family + @"\" + task, Place = StartupPlace.Store, On = state == 2 });
                            }
                }
            }
            return found;
        }

        static string StoreName(RegistryKey packages, string full, string package)
        {
            string name;
            using (var k = packages.OpenSubKey(full)) name = k.GetValue("DisplayName") as string;
            const string Resource = "ms-resource:";
            var tries = new List<string>();
            if (name != null && name.StartsWith("@")) tries.Add(name);
            else if (name != null && name.StartsWith(Resource, StringComparison.OrdinalIgnoreCase))
            {
                string rest = name.Substring(Resource.Length).TrimStart('/'); // apps write the same thing in several short ways
                foreach (string at in new[] { name, Resource + "//" + package + "/Resources/" + rest, Resource + "//" + package + "/" + rest }) tries.Add("@{" + full + "?" + at + "}");
            }
            else if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
            foreach (string source in tries)
            {
                var text = new System.Text.StringBuilder(256);
                if (SHLoadIndirectString(source, text, text.Capacity, IntPtr.Zero) == 0 && text.ToString().Trim() != "") return text.ToString().Trim();
            }
            return Readable(package);
        }

        /// <summary>Microsoft.WindowsTerminal becomes Windows Terminal.</summary>
        public static string Readable(string package) { return System.Text.RegularExpressions.Regex.Replace(package.Substring(package.LastIndexOf('.') + 1), "(?<=[a-z0-9])(?=[A-Z])", " "); }

        public static void Set(StartupApp a, bool on)
        {
            if (a.Place == StartupPlace.Store)
                using (var k = Registry.CurrentUser.OpenSubKey(Classes + @"SystemAppData\" + a.Key, true))
                {
                    if (k == null) throw new HardwareException(a.Name + " is no longer installed.");
                    if (on) k.SetValue("UserEnabledStartupOnce", 1, RegistryValueKind.DWord);
                    k.SetValue("State", on ? 2 : 1, RegistryValueKind.DWord);
                }
            else using (var k = Root(a.Place).CreateSubKey(Switches(a.Place))) k.SetValue(a.Key, Mark(on, DateTime.UtcNow), RegistryValueKind.Binary);
            var now = Read().FirstOrDefault(x => x.Place == a.Place && x.Key == a.Key);
            if (now == null || now.On != on) throw new HardwareException("Windows kept its old setting for " + a.Name + ".");
        }
    }
}
