using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace XpsControl
{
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

    /// <summary>Dell's background programs on this laptop. Paused: this app holds the settings needed to restore them.</summary>
    class DellSoftware { public int Services, Running, Programs; public long Megabytes; public bool Paused; }

    interface IHardware
    {
        string Model { get; }
        ThermalState ReadThermal();         // null: the laptop has no such control
        void SetThermal(Thermal mode);
        ChargeState ReadCharge();           // null: the laptop has no such control
        void SetChargeMode(string token);
        void SetChargeLimit(int stop);
        Guid ReadPowerMode();
        void SetPowerMode(Guid mode);
        bool? ReadBoost();                  // null: Windows does not offer the setting
        void SetBoost(bool on);
        string ReadLive();                  // cheap enough to repeat every few seconds
        string ReadBatteryHealth();         // null: the battery does not say
        DellSoftware ReadDellSoftware();    // null: none installed
        void PauseDellSoftware();
        void RestoreDellSoftware();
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
        const string Saved = @"SOFTWARE\XpsControl", SavedServices = Saved + @"\DellServices";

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
            Guid g = Processor, b = BoostMode; uint ac, dc;
            if (PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref g, ref b, out ac) != 0 || PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref g, ref b, out dc) != 0) return null;
            return Tuple.Create(ac, dc);
        }

        public bool? ReadBoost()
        {
            var m = BoostModes(ActiveScheme());
            return m == null ? (bool?)null : m.Item1 != 0 || m.Item2 != 0;
        }

        public void SetBoost(bool on)
        {
            Guid scheme = ActiveScheme(), g = Processor, b = BoostMode;
            var now = BoostModes(scheme);
            if (now == null) throw new HardwareException("Windows does not offer the CPU boost setting.");
            uint ac = 0, dc = 0;
            string name = "Boost " + scheme;
            using (var k = Registry.LocalMachine.CreateSubKey(Saved))
            {
                if (on)
                {
                    // Put back what this plan had. 2 is Windows' usual "aggressive" mode, used only if nothing was saved.
                    var old = (k.GetValue(name) as string ?? "2|2").Split('|');
                    if (old.Length != 2 || !uint.TryParse(old[0], out ac) || !uint.TryParse(old[1], out dc) || (ac == 0 && dc == 0)) ac = dc = 2;
                }
                else if (now.Item1 != 0 || now.Item2 != 0) k.SetValue(name, now.Item1 + "|" + now.Item2);
            }
            uint e = PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref g, ref b, ac);
            if (e == 0) e = PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref g, ref b, dc);
            if (e == 0) e = PowerSetActiveScheme(IntPtr.Zero, ref scheme); // makes Windows use the new values now
            if (e != 0) throw new HardwareException("Windows refused the CPU boost setting (code " + e + ").");
            if (ReadBoost() != on) throw new HardwareException("Windows kept its old CPU boost setting.");
        }

        // ---- Readings ----

        public string ReadLive()
        {
            var parts = new List<string>();
            var cpu = QueryIfPresent(@"root\cimv2", "SELECT PercentProcessorPerformance, ProcessorFrequency FROM Win32_PerfFormattedData_Counters_ProcessorInformation WHERE Name='_Total'").FirstOrDefault();
            if (cpu != null) parts.Add("CPU " + (Convert.ToDouble(cpu["PercentProcessorPerformance"]) * Convert.ToDouble(cpu["ProcessorFrequency"]) / 100000).ToString("0.0", CultureInfo.InvariantCulture) + " GHz");
            int? hot = Readings.Warmest(QueryIfPresent(Wmi, "SELECT Temperature FROM EsifDeviceInformation").Select(z => Convert.ToInt32(z["Temperature"])));
            if (hot != null) parts.Add("warmest sensor " + hot + " °C");
            var bat = QueryIfPresent(Wmi, "SELECT ChargeRate, DischargeRate, Charging, Discharging FROM BatteryStatus").FirstOrDefault();
            if (bat != null)
            {
                if ((bool)bat["Discharging"]) parts.Add("using " + Watts(bat["DischargeRate"]));
                else if ((bool)bat["Charging"]) parts.Add("charging at " + Watts(bat["ChargeRate"]));
            }
            return string.Join("  ·  ", parts);
        }

        static string Watts(object milliwatts) { return (Convert.ToDouble(milliwatts) / 1000).ToString("0.0", CultureInfo.InvariantCulture) + " W"; }

        public string ReadBatteryHealth()
        {
            object design = Get(QueryIfPresent(Wmi, "SELECT DesignedCapacity FROM BatteryStaticData").FirstOrDefault(), "DesignedCapacity");
            object full = Get(QueryIfPresent(Wmi, "SELECT FullChargedCapacity FROM BatteryFullChargedCapacity").FirstOrDefault(), "FullChargedCapacity");
            object cycles = Get(QueryIfPresent(Wmi, "SELECT CycleCount FROM BatteryCycleCount").FirstOrDefault(), "CycleCount");
            return Readings.Health(Convert.ToDouble(design), Convert.ToDouble(full), cycles == null ? (int?)null : Convert.ToInt32(cycles));
        }

        // ---- Dell's background software ----

        /// <summary>Only these are ever touched. Drivers and hardware services from Dell are left alone.</summary>
        static readonly string[] ServiceNames = { "DellTechHub", "DellClientManagementService", "SupportAssistAgent", "Dell SupportAssist Remediation" };

        static List<ManagementObject> DellServices()
        {
            return Query(@"root\cimv2", "SELECT * FROM Win32_Service WHERE " + string.Join(" OR ", ServiceNames.Select(n => "Name='" + n + "'")));
        }

        public DellSoftware ReadDellSoftware()
        {
            var services = DellServices();
            if (services.Count == 0) return null;
            var programs = Query(@"root\cimv2", "SELECT WorkingSetSize FROM Win32_Process WHERE Name LIKE 'Dell%' OR Name LIKE 'SupportAssist%'");
            using (var k = Registry.LocalMachine.OpenSubKey(SavedServices))
                return new DellSoftware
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

        public void PauseDellSoftware()
        {
            var problems = new List<string>();
            var services = DellServices();
            // Save every setting before changing the first one.
            using (var k = Registry.LocalMachine.CreateSubKey(SavedServices))
                foreach (var x in services)
                    if (k.GetValue((string)x["Name"]) == null) k.SetValue((string)x["Name"], SavedService.Write((string)x["StartMode"], (string)x["State"]));
            // Disable them all first, so that none starts another again.
            foreach (var x in services) { uint c = Call(x, "ChangeStartMode", "Disabled"); if (c != 0) problems.Add(x["Name"] + " (code " + c + ")"); }
            foreach (var x in services.Where(x => (string)x["State"] == "Running")) { uint c = Call(x, "StopService"); if (c != 0 && c != 5) problems.Add(x["Name"] + " would not stop (code " + c + ")"); }
            for (int i = 0; i < 20 && DellServices().Any(x => (string)x["State"] != "Stopped"); i++) System.Threading.Thread.Sleep(1000);
            problems.AddRange(DellServices().Where(x => (string)x["State"] != "Stopped").Select(x => x["Name"] + " is still running"));
            if (problems.Count > 0) throw new HardwareException("Not everything paused: " + string.Join("; ", problems.Distinct()) + ". Restore puts everything back.");
        }

        public void RestoreDellSoftware()
        {
            var problems = new List<string>();
            using (var k = Registry.LocalMachine.CreateSubKey(SavedServices))
            {
                var services = DellServices().Where(x => SavedService.Read(k.GetValue((string)x["Name"]) as string) != null).ToList();
                foreach (var x in services) { uint c = Call(x, "ChangeStartMode", SavedService.Read((string)k.GetValue((string)x["Name"])).Item1); if (c != 0) problems.Add(x["Name"] + " (code " + c + ")"); }
                if (problems.Count > 0) throw new HardwareException("Not everything was restored: " + string.Join("; ", problems) + ". Try again.");
                foreach (var x in services)
                {
                    uint c = SavedService.Read((string)k.GetValue((string)x["Name"])).Item2 ? Call(x, "StartService") : 0;
                    if (c != 0 && c != 10) problems.Add(x["Name"] + " (code " + c + ")"); // 10: already running
                }
                foreach (string n in k.GetValueNames()) k.DeleteValue(n);
            }
            if (problems.Count > 0) throw new HardwareException("Restored, but these start only after a restart: " + string.Join("; ", problems));
        }

        // ---- Report (reads only) ----

        public string Report()
        {
            var sb = new StringBuilder("XPS Control 0.2.0 report (no serial numbers)\r\n");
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
            Try("Live readings", ReadLive);
            Try("Battery", () => ReadBatteryHealth() ?? "not reported");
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
                if (sig.Item1 != 0x44494147 || sig.Item2 != 0x44454c4c) return "present, wrong signature " + sig.Item1.ToString("X") + " " + sig.Item2.ToString("X");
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
        Guid power = PowerModes.Balanced;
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
        public Guid ReadPowerMode() { return power; }
        public void SetPowerMode(Guid m) { Wait(); power = m; }
        bool boost = true, paused;
        public bool? ReadBoost() { return boost; }
        public void SetBoost(bool on) { Wait(); boost = on; }
        public string ReadLive() { return "CPU " + (boost ? "3.4" : "1.8") + " GHz  ·  warmest sensor 46 °C  ·  using 7.4 W"; }
        public string ReadBatteryHealth() { return Readings.Health(52000, 50400, 31); }
        public DellSoftware ReadDellSoftware() { return new DellSoftware { Services = 4, Running = paused ? 0 : 4, Programs = paused ? 3 : 17, Megabytes = paused ? 402 : 2251, Paused = paused }; }
        public void PauseDellSoftware() { Wait(); paused = true; }
        public void RestoreDellSoftware() { Wait(); paused = false; }
        public string Report() { return "Demo mode: no hardware was read.\r\n"; }
    }
}
