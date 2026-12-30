using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace XpsControl
{
    /// <summary>What the battery gave on one day, in Wh. Asleep also covers the time the laptop was off.</summary>
    class BatteryDay { public DateTime Day; public double Used, Asleep; }

    class SleepGap
    {
        public DateTime Start;
        public double Hours, Wh;
        public DateTime End { get { return Start.AddHours(Hours); } }
    }

    /// <summary>Windows' own battery report: the last days, how fast the battery drains, and its health.</summary>
    class BatteryHistory
    {
        public double Design, Full; // Wh
        public int Cycles;
        public double Used, UsedHours, Asleep, AsleepHours;
        public double Uncounted; // Wh that went around restarts, with times that cannot be right
        public readonly List<SleepGap> Gaps = new List<SleepGap>();
        public IEnumerable<SleepGap> LongGaps { get { return Gaps.Where(g => g.Hours >= 1).OrderByDescending(g => g.Start); } }

        // Join adjacent idle states only. Active time, plug events, missing data and clock jumps break a run.
        bool AddGap(XmlElement e, XmlElement next, DateTime start, double hours, double wh, bool adjacent)
        {
            DateTime end;
            double discharge;
            if (hours <= 0 || hours > 168 || !double.TryParse(e.GetAttribute("Discharge"), out discharge)
                || double.IsNaN(discharge) || double.IsInfinity(discharge) || (Full > 0 && wh > Full)
                || !DateTime.TryParse(next.GetAttribute("LocalTimestamp"), CultureInfo.InvariantCulture, DateTimeStyles.None, out end)
                || end <= start || Math.Abs((end - start).TotalHours - hours) > 1.0 / 60) return false;
            var last = Gaps.LastOrDefault();
            if (adjacent && last != null && Math.Abs((start - last.End).TotalSeconds) <= 60)
            {
                if (Full > 0 && last.Wh + wh > Full) return false;
                last.Wh += wh;
                last.Hours += hours;
            }
            else Gaps.Add(new SleepGap { Start = start, Hours = hours, Wh = wh });
            return true;
        }

        public readonly List<BatteryDay> Days = new List<BatteryDay>();

        /// <summary>Average draw in use; null until half an hour on battery makes it worth showing.</summary>
        public double? Watts { get { return UsedHours >= 0.5 && Used > 0 ? Used / UsedHours : (double?)null; } }
        /// <summary>Percent of a full battery lost per hour asleep or off.</summary>
        public double? SleepLoss { get { return AsleepHours >= 1 && Full > 0 ? 100 * Asleep / AsleepHours / Full : (double?)null; } }

        static double Number(XmlElement e, string name) { double v; return double.TryParse(e.GetAttribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0; }

        static double Child(XmlElement e, string name) { double v; var c = e.ChildNodes.OfType<XmlElement>().FirstOrDefault(x => x.LocalName == name); return c != null && double.TryParse(c.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0; }

        /// <summary>Null when the report has no battery. Today is the last of the days.</summary>
        public static BatteryHistory Parse(XmlDocument report, DateTime today, int days)
        {
            var battery = report.GetElementsByTagName("Battery").OfType<XmlElement>().FirstOrDefault();
            if (battery == null) return null;
            var h = new BatteryHistory { Design = Child(battery, "DesignCapacity") / 1000, Full = Child(battery, "FullChargeCapacity") / 1000, Cycles = (int)Child(battery, "CycleCount") };
            for (int i = days - 1; i >= 0; i--) h.Days.Add(new BatteryDay { Day = today.Date.AddDays(-i) });
            var entries = report.GetElementsByTagName("UsageEntry").OfType<XmlElement>().ToList();
            int lastIdle = -2;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i]; string kind = e.GetAttribute("EntryType");
                // The entry before the end mark is still going on, and Windows has not filled in its drain yet.
                if (i + 1 >= entries.Count || entries[i + 1].GetAttribute("EntryType") == "ReportGenerated" || kind == "ReportGenerated") continue;
                DateTime when;
                if (e.GetAttribute("Ac") != "0" || !DateTime.TryParse(e.GetAttribute("LocalTimestamp"), CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) continue;
                var day = h.Days.FirstOrDefault(d => d.Day == when.Date);
                double wh = Number(e, "Discharge") / 1000, hours = Number(e, "Duration") / TimeSpan.TicksPerHour;
                if (double.IsNaN(wh) || double.IsInfinity(wh) || double.IsNaN(hours) || hours < 0) continue;
                if (day == null || wh < 0) continue; // below 0: it was charged meanwhile
                // Around a restart or a change of the clock, Windows writes absurd times, or a "sleep" that takes more than full use does.
                if (hours > 24 * days || (kind != "Active" && hours > 1 / 12.0 && wh / hours > 15)) { h.Uncounted += wh; continue; }
                if (kind == "Active") { day.Used += wh; h.Used += wh; h.UsedHours += hours; }
                else
                {
                    day.Asleep += wh; h.Asleep += wh; h.AsleepHours += hours;
                    if (kind == "Suspend" || kind == "ConnectedStandby" || kind == "ModernStandby" || kind == "Hibernate")
                    {
                        if (h.AddGap(e, entries[i + 1], when, hours, wh, lastIdle == i - 1)) lastIdle = i;
                    }
                }
            }
            return h;
        }
    }

    class AppPower { public string Name; public double Wh; }

    /// <summary>What each app took from the battery, most first. Total also has what Windows could not tie to an app.</summary>
    class AppPowerList
    {
        public List<AppPower> Apps = new List<AppPower>(); public double Total;
        public double Known { get { return Apps.Sum(a => a.Wh); } }

        const double MillijoulesPerWh = 3600000;

        /// <summary>Reads Windows' energy record once for several periods. Name gives null for what belongs to no app.</summary>
        public static AppPowerList[] Parse(TextReader csv, DateTime[] since, Func<string, string> name)
        {
            var head = (csv.ReadLine() ?? "").Split(',').Select(h => h.Trim()).ToList();
            int app = head.IndexOf("AppId"), time = head.IndexOf("TimeStamp"), battery = head.IndexOf("OnBattery"), energy = head.IndexOf("TotalEnergyConsumption");
            if (app != 0 || time < 0 || battery < 0 || energy < 0) throw new HardwareException("Windows' energy record has a form this app does not know.");
            var sums = since.Select(s => new Dictionary<string, double>(StringComparer.CurrentCultureIgnoreCase)).ToArray();
            var lists = since.Select(s => new AppPowerList()).ToArray();
            var names = new Dictionary<string, string>();
            string line;
            while ((line = csv.ReadLine()) != null)
            {
                var f = line.Split(',');
                int extra = f.Length - head.Count; // commas inside the app's own name
                DateTime when; double mj;
                if (extra < 0 || !string.Equals(f[battery + extra].Trim(), "TRUE", StringComparison.OrdinalIgnoreCase)) continue;
                if (!DateTime.TryParse(f[time + extra].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out when)) continue;
                if (!double.TryParse(f[energy + extra].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out mj) || mj <= 0) continue;
                string id = string.Join(",", f.Take(extra + 1)).Trim().Trim('"'), title;
                if (!names.TryGetValue(id, out title)) names[id] = title = name(id);
                for (int i = 0; i < since.Length; i++)
                {
                    if (when < since[i]) continue;
                    lists[i].Total += mj / MillijoulesPerWh;
                    if (title == null) continue;
                    double old; sums[i].TryGetValue(title, out old);
                    sums[i][title] = old + mj / MillijoulesPerWh;
                }
            }
            for (int i = 0; i < since.Length; i++) lists[i].Apps = sums[i].Select(s => new AppPower { Name = s.Key, Wh = s.Value }).OrderByDescending(a => a.Wh).ToList();
            return lists;
        }
    }

    /// <summary>Turns the names in Windows' energy record into ones people know.</summary>
    static class AppNames
    {
        const string Windows = "Windows itself";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern uint QueryDosDevice(string drive, StringBuilder target, int size);

        /// <summary>A path that starts with a device, such as \Device\HarddiskVolume3, with its drive letter instead.</summary>
        static string WithDrive(string path)
        {
            foreach (string drive in Directory.GetLogicalDrives().Select(d => d.TrimEnd('\\')))
            {
                var b = new StringBuilder(1024);
                if (QueryDosDevice(drive, b, b.Capacity) != 0 && path.StartsWith(b + @"\", StringComparison.OrdinalIgnoreCase)) return drive + path.Substring(b.Length);
            }
            return null;
        }

        public static string For(string id)
        {
            if (id == "" || id == "Unknown") return null;
            if (id.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            {
                if (Regex.IsMatch(id, @"^\\Device\\[^\\]+\\Windows\\", RegexOptions.IgnoreCase)) return Windows;
                string path = Regex.Replace(id, @"( \[[^\]]*\])+$", ""), file = path.Substring(path.LastIndexOf('\\') + 1); // a service has its group after the path
                return StartupApps.Title(WithDrive(path), Regex.Replace(file, @"(-\d+(\.\d+)+)?\.exe$", "", RegexOptions.IgnoreCase)); // a program that is gone still has its file name
            }
            var package = id.Split('_'); // name_version_processor_resource_publisher
            if (package.Length < 5) return Windows; // System, System Interrupts and the like
            return package[package.Length - 1] == "cw5n1h2txyewy" ? Windows : StartupApps.Readable(package[0]);
        }
    }

    /// <summary>Asks Windows' powercfg for its records. Both only read; the files go to a folder of this app's own and are deleted at once.</summary>
    static class BatteryRecords
    {
        /// <summary>Whether something read then should be read again. A clock that was set back counts as well.</summary>
        public static bool Due(DateTime read, int hours, DateTime now) { return now < read || (now - read).TotalHours >= hours; }

        static T Ask<T>(string arguments, string file, Func<string, T> read)
        {
            string folder = DellCatalog.PrivateFolder();
            try
            {
                string path = Path.Combine(folder, file);
                using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), arguments + " /output \"" + path + "\"") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    if (!p.WaitForExit(60000)) { p.Kill(); throw new HardwareException("Windows took too long to give its battery record."); }
                    if (p.ExitCode != 0 || !File.Exists(path)) throw new HardwareException("Windows would not give its battery record (code " + p.ExitCode + ").");
                }
                return read(path);
            }
            finally { try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        public static BatteryHistory History(int days)
        {
            return Ask("/batteryreport /xml /duration " + days, "battery.xml", path =>
            {
                using (var r = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                {
                    var d = new XmlDocument { XmlResolver = null };
                    d.Load(r);
                    return BatteryHistory.Parse(d, DateTime.Now, days);
                }
            });
        }

        public static AppPowerList[] Apps(params TimeSpan[] periods)
        {
            return Ask("/srumutil /csv", "energy.csv", path => { using (var r = new StreamReader(path)) return AppPowerList.Parse(r, periods.Select(p => DateTime.UtcNow - p).ToArray(), AppNames.For); });
        }
    }

    /// <summary>How long a mode has run on battery and what it took, saved as "hours|Wh".</summary>
    class ModeDrain
    {
        public double Hours, Wh;
        public string Save() { return Hours.ToString("R", CultureInfo.InvariantCulture) + "|" + Wh.ToString("R", CultureInfo.InvariantCulture); }

        public static ModeDrain Parse(string saved)
        {
            var f = (saved ?? "").Split('|'); double h, w;
            return f.Length == 2 && double.TryParse(f[0], NumberStyles.Float, CultureInfo.InvariantCulture, out h) && double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out w) && h >= 0 && w >= 0 ? new ModeDrain { Hours = h, Wh = w } : new ModeDrain();
        }

        /// <summary>Hours a full battery lasts at this rate; null until half an hour has been measured.</summary>
        public double? Lasts(double fullWh) { return Hours >= 0.5 && Wh > 0 && fullWh > 0 ? fullWh * Hours / Wh : (double?)null; }
    }

    /// <summary>Compares the battery with a minute ago. Skips anything that is not plain use on battery in one mode.</summary>
    class DrainMeter
    {
        DateTime when; int left; string mode;

        /// <summary>What to add to this mode, or null. Left is in mWh, null while plugged in or without a battery.</summary>
        public ModeDrain Step(DateTime now, int? mwhLeft, string current)
        {
            string before = mode; int had = left; double hours = (now - when).TotalHours;
            when = now; left = mwhLeft ?? 0; mode = mwhLeft == null ? null : current;
            double wh = (had - left) / 1000.0;
            // Longer than two minutes means that the laptop slept. More than 150 W is a gauge that corrected itself.
            if (mode == null || mode != before || hours <= 0 || hours > 2 / 60.0 || wh < 0 || wh / hours > 150) return null;
            return new ModeDrain { Hours = hours, Wh = wh };
        }
    }

    /// <summary>Looks up the newest release of this app on GitHub. It downloads nothing and sends nothing about the laptop.</summary>
    static class AppRelease
    {
        const string Site = "https://github.com/eduardopy/xps-control/releases/";
        public const string Page = Site + "latest";

        /// <summary>The version in the address that GitHub sends "latest" on to; null when there is no release yet.</summary>
        public static string Version(string address)
        {
            var m = Regex.Match(address ?? "", "^" + Regex.Escape(Site) + @"tag/v?(\d{1,5}(\.\d{1,5}){1,3})$");
            return m.Success ? m.Groups[1].Value : null;
        }

        public static string Latest()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var ask = (HttpWebRequest)WebRequest.Create(Page);
            ask.Method = "HEAD"; ask.Timeout = 20000; ask.AllowAutoRedirect = false; ask.UserAgent = "XpsControl";
            try { using (var answer = (HttpWebResponse)ask.GetResponse()) return Version(answer.Headers["Location"]); }
            catch (WebException e) { throw new HardwareException("GitHub could not be reached: " + e.Message); }
        }
    }
}
