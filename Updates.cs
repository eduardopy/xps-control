using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Xml;

namespace XpsControl
{
    /// <summary>One newer version. Page: where Dell offers it; null when Windows Update does. Installed may be null.</summary>
    class UpdateItem
    {
        public string Name, Installed, Offered, Page; public DateTime? Date; public long Megabytes;

        public string Details()
        {
            var parts = new List<string>();
            if (Offered != null) parts.Add(Installed == null ? "version " + Offered : "you have " + Installed + ", new is " + Offered);
            if (Date != null) parts.Add(Date.Value.ToString("d MMM yyyy", CultureInfo.CurrentCulture));
            if (Megabytes > 0) parts.Add(Megabytes + " MB");
            return string.Join("  ·  ", parts);
        }
    }

    /// <summary>What a check found. Compared: how many of Dell's packages could be matched to this laptop.</summary>
    class UpdateList
    {
        public readonly List<UpdateItem> Items = new List<UpdateItem>(); public readonly List<string> Problems = new List<string>(); public int Compared;

        static string Clean(string s) { return Regex.Replace(s ?? "", @"[\t\r\n]+", " "); }

        /// <summary>One line for each thing found, for the way from the helper to the app.</summary>
        public string Save()
        {
            return "Compared\t" + Compared.ToString(CultureInfo.InvariantCulture) + "\n" + string.Concat(Problems.Select(p => "Problem\t" + Clean(p) + "\n")) + string.Concat(Items.Select(u => string.Join("\t", "Item", Clean(u.Name), Clean(u.Installed), Clean(u.Offered), Clean(u.Page),
                u.Date == null ? "" : u.Date.Value.Ticks.ToString(CultureInfo.InvariantCulture), u.Megabytes.ToString(CultureInfo.InvariantCulture)) + "\n"));
        }

        /// <summary>Null when the text is not a complete answer.</summary>
        public static UpdateList Parse(string text)
        {
            var list = new UpdateList(); bool complete = false;
            Func<string, string> some = s => s == "" ? null : s;
            foreach (string line in (text ?? "").Split('\n'))
            {
                var f = line.Split('\t'); long ticks = 0, size = 0;
                if (f[0] == "Compared" && f.Length == 2) complete = int.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out list.Compared);
                else if (f[0] == "Problem" && f.Length == 2) list.Problems.Add(f[1]);
                else if (f[0] == "Item" && f.Length == 7 && (f[5] == "" || long.TryParse(f[5], NumberStyles.None, CultureInfo.InvariantCulture, out ticks)) && long.TryParse(f[6], NumberStyles.None, CultureInfo.InvariantCulture, out size))
                    list.Items.Add(new UpdateItem { Name = f[1], Installed = some(f[2]), Offered = some(f[3]), Page = some(f[4]), Date = ticks == 0 ? (DateTime?)null : new DateTime(ticks), Megabytes = size });
            }
            return complete ? list : null;
        }
    }

    /// <summary>
    /// Runs the update check in a second copy of this app that ends with it. Windows' update parts would otherwise stay loaded,
    /// 10 to 20 MB of memory, until the app is closed.
    /// </summary>
    static class UpdateHelper
    {
        public const string Switch = "--check-updates";

        /// <summary>What the second copy does.</summary>
        public static int Run()
        {
            UpdateList found;
            try { found = new DellHardware().FindUpdates(); }
            catch (Exception e) { found = new UpdateList(); found.Problems.Add(e.Message); }
            using (var o = new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false))) o.Write(found.Save());
            return 0;
        }

        public static UpdateList Ask()
        {
            var how = new ProcessStartInfo(typeof(UpdateHelper).Assembly.Location, Switch) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            using (var p = Process.Start(how))
            {
                var answer = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(180000)) { try { p.Kill(); } catch (InvalidOperationException) { } throw new HardwareException("The update check took too long."); }
                var found = UpdateList.Parse(answer.Result);
                if (found == null) throw new HardwareException("The update check stopped without an answer (code " + p.ExitCode + ").");
                return found;
            }
        }
    }

    static class Versions
    {
        static int[] Parts(string v)
        {
            int n = 0;
            var f = (v ?? "").Trim().Split('.');
            return f.Any(x => !int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out n)) ? null : f.Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        }

        /// <summary>False as well when either one is not a plain dotted number, because then nobody can tell.</summary>
        public static bool Newer(string a, string b)
        {
            int[] x = Parts(a), y = Parts(b);
            if (x == null || y == null) return false;
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = i < x.Length ? x[i] : 0, q = i < y.Length ? y[i] : 0;
                if (p != q) return p > q;
            }
            return false;
        }
    }

    /// <summary>
    /// Dell's public list of BIOS and driver versions for each model, the one Dell Command | Update reads. The laptop is looked up
    /// in it here, so nothing about it is sent except which model's file is fetched. Nothing is downloaded but the two lists.
    /// </summary>
    static class DellCatalog
    {
        const string Site = "https://downloads.dell.com/";
        const int Limit = 30 * 1024 * 1024;

        public static List<UpdateItem> Check(string model, IDictionary<string, string> installed, string bios, out int compared)
        {
            string folder = PrivateFolder();
            try
            {
                string index = Path.Combine(folder, "index.cab"), list = Path.Combine(folder, "model.cab");
                Download("catalog/CatalogIndexPC.cab", index);
                CheckSigned(index);
                string path, hash;
                if (!Find(Unpack(index), model, out path, out hash)) throw new HardwareException("Dell's update list does not have this model.");
                Download(path, list);
                using (var sha = SHA256.Create())
                using (var f = File.OpenRead(list))
                    if (!string.Equals(BitConverter.ToString(sha.ComputeHash(f)).Replace("-", ""), hash, StringComparison.OrdinalIgnoreCase)) throw new HardwareException("Dell's list for this model arrived damaged. Try again later.");
                return Compare(Unpack(list), installed, bios, out compared);
            }
            finally { try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        /// <summary>A new folder that ordinary programs cannot write to, because this app runs as admin.</summary>
        public static string PrivateFolder()
        {
            var rights = new DirectorySecurity();
            rights.SetAccessRuleProtection(true, false);
            var who = new List<IdentityReference> { new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null) };
            using (var me = WindowsIdentity.GetCurrent()) if (!new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator)) who.Add(me.User); // only a test copy runs without admin rights
            foreach (var w in who) rights.AddAccessRule(new FileSystemAccessRule(w, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            string folder = Path.Combine(Path.GetTempPath(), "XpsControl-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder, rights);
            return folder;
        }

        static void Download(string path, string to)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var ask = (HttpWebRequest)WebRequest.Create(Site + path);
            ask.Timeout = ask.ReadWriteTimeout = 30000; ask.AllowAutoRedirect = false;
            try
            {
                using (var answer = (HttpWebResponse)ask.GetResponse())
                using (var from = answer.GetResponseStream())
                using (var file = File.Create(to))
                {
                    if (answer.StatusCode != HttpStatusCode.OK) throw new HardwareException("Dell's site did not give the update list (" + (int)answer.StatusCode + ").");
                    var b = new byte[65536]; int n; long all = 0;
                    while ((n = from.Read(b, 0, b.Length)) > 0)
                    {
                        if ((all += n) > Limit) throw new HardwareException("Dell's update list is larger than expected.");
                        file.Write(b, 0, n);
                    }
                }
            }
            catch (WebException e) { throw new HardwareException("Dell's site could not be reached: " + e.Message); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TrustFile { public uint Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr File, Subject; }

        [StructLayout(LayoutKind.Sequential)]
        struct TrustData { public uint Size; public IntPtr Policy, Sip; public uint Ui, Revocation, Choice; public IntPtr File; public uint Action; public IntPtr State, Url; public uint Flags, Context; public IntPtr Settings; }

        [DllImport("wintrust.dll")] static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

        /// <summary>Windows must trust the signature, and it must be Dell's.</summary>
        static void CheckSigned(string file)
        {
            var info = new TrustFile { Size = (uint)Marshal.SizeOf(typeof(TrustFile)), Path = file };
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TrustFile)));
            int code;
            Marshal.StructureToPtr(info, p, false);
            try
            {
                var data = new TrustData { Size = (uint)Marshal.SizeOf(typeof(TrustData)), Ui = 2, Choice = 1, File = p }; // no windows, check a file
                var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
                code = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            }
            finally { Marshal.DestroyStructure(p, typeof(TrustFile)); Marshal.FreeHGlobal(p); }
            if (code != 0 || !IsDell(X509Certificate.CreateFromSignedFile(file).Subject)) throw new HardwareException("The update list is not signed by Dell, so it was not used.");
        }

        public static bool IsDell(string subject) { return Regex.IsMatch(subject ?? "", "(^|, )O=\"?Dell (Technologies )?Inc\\.?\"?(,|$)"); }

        static XmlDocument Unpack(string cab)
        {
            string xml = Path.ChangeExtension(cab, ".xml");
            using (var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "expand.exe"), "\"" + cab + "\" \"" + xml + "\"") { UseShellExecute = false, CreateNoWindow = true }))
                if (!p.WaitForExit(30000) || p.ExitCode != 0) throw new HardwareException("Dell's update list could not be unpacked.");
            using (var r = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
            {
                var d = new XmlDocument { XmlResolver = null };
                d.Load(r);
                return d;
            }
        }

        static XmlElement Child(XmlNode n, string name) { return n == null ? null : n.ChildNodes.OfType<XmlElement>().FirstOrDefault(c => c.LocalName == name); }
        static string Value(XmlNode n, string attribute) { var e = n as XmlElement; return e == null ? "" : e.GetAttribute(attribute); }

        /// <summary>Where the list for one model is, by the four-character code Dell gives each model.</summary>
        public static bool Find(XmlDocument index, string model, out string path, out string sha256)
        {
            path = sha256 = null;
            var group = index.GetElementsByTagName("GroupManifest").OfType<XmlElement>().FirstOrDefault(g => g.GetElementsByTagName("Model").OfType<XmlElement>().Any(m => string.Equals(m.GetAttribute("systemID"), model, StringComparison.OrdinalIgnoreCase)));
            var info = Child(group, "ManifestInformation");
            var hash = info == null ? null : info.GetElementsByTagName("Hash").OfType<XmlElement>().FirstOrDefault(h => h.GetAttribute("algorithm") == "SHA256");
            if (hash == null || !Regex.IsMatch(Value(info, "path"), @"^[\w\-]+(/[\w\-]+)*\.cab$")) return false;
            path = Value(info, "path"); sha256 = hash.InnerText.Trim();
            return true;
        }

        /// <summary>The hardware IDs a device in the list stands for, spelled as Windows spells them.</summary>
        static IEnumerable<string> Ids(XmlElement device)
        {
            foreach (var c in device.ChildNodes.OfType<XmlElement>())
                if (c.LocalName == "Generic") yield return c.InnerText.Trim().ToUpperInvariant();
                else if (c.LocalName == "PCIInfo")
                {
                    string id = @"PCI\VEN_" + c.GetAttribute("vendorID") + "&DEV_" + c.GetAttribute("deviceID"), sub = c.GetAttribute("subDeviceID") + c.GetAttribute("subVendorID");
                    yield return (sub == "" ? id : id + "&SUBSYS_" + sub).ToUpperInvariant();
                }
        }

        /// <summary>
        /// The BIOS and drivers that are newer than the installed ones, newest package first and each only once. Dell lists several
        /// releases of the same driver. Firmware for drives and docks is left out: the list has no way to match it to a laptop.
        /// </summary>
        public static List<UpdateItem> Compare(XmlDocument list, IDictionary<string, string> installed, string bios, out int compared)
        {
            var found = new List<UpdateItem>(); var matched = new HashSet<string>(); var taken = new HashSet<string>();
            Func<XmlElement, DateTime?> date = c => { DateTime d; return DateTime.TryParse(c.GetAttribute("releaseDate"), CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : (DateTime?)null; };
            foreach (var c in list.GetElementsByTagName("SoftwareComponent").OfType<XmlElement>().OrderByDescending(c => date(c) ?? DateTime.MinValue))
            {
                string kind = Value(Child(c, "ComponentType"), "value");
                var offered = new Dictionary<string, string>();
                if (kind == "BIOS") offered["BIOS"] = c.GetAttribute("vendorVersion");
                if (kind == "DRVR")
                    foreach (var d in c.GetElementsByTagName("Device").OfType<XmlElement>().Where(d => d.GetAttribute("version") != ""))
                        foreach (string id in Ids(d).Where(installed.ContainsKey))
                            if (!offered.ContainsKey(id) || Versions.Newer(d.GetAttribute("version"), offered[id])) offered[id] = d.GetAttribute("version");
                if (offered.Count == 0) continue;
                var title = Child(Child(c, "Name"), "Display");
                string name = title == null ? "Unnamed" : title.InnerText.Trim(), page = c.GetAttribute("releaseID");
                matched.Add(kind == "BIOS" ? kind : name);
                var newer = offered.Where(o => Versions.Newer(o.Value, o.Key == "BIOS" ? bios : installed[o.Key])).ToList();
                if (newer.All(o => taken.Contains(o.Key))) continue;
                foreach (var o in newer) taken.Add(o.Key);
                long size; long.TryParse(c.GetAttribute("size"), NumberStyles.None, CultureInfo.InvariantCulture, out size);
                found.Add(new UpdateItem
                {
                    Name = name, Installed = newer[0].Key == "BIOS" ? bios : installed[newer[0].Key], Offered = newer[0].Value, Date = date(c), Megabytes = size / 1048576,
                    Page = "https://www.dell.com/support/home/drivers/driversdetails" + (Regex.IsMatch(page, "^[0-9A-Z]{4,8}$") ? "?driverid=" + page : "")
                });
            }
            compared = matched.Count;
            return found;
        }
    }

    /// <summary>Asks Windows Update what it would install. It searches only: Windows' own page does the installing.</summary>
    static class WindowsUpdates
    {
        public static List<UpdateItem> Search(IDictionary<string, string> installed, string bios)
        {
            var found = new List<UpdateItem>();
            dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", true));
            dynamic updates = session.CreateUpdateSearcher().Search("IsInstalled=0 and IsHidden=0").Updates;
            for (int i = 0; i < updates.Count; i++)
            {
                dynamic u = updates.Item(i);
                var item = new UpdateItem { Name = (string)u.Title };
                if ((int)u.Type == 2) // a driver
                {
                    string id = ((string)u.DriverHardwareID ?? "").ToUpperInvariant(), now;
                    installed.TryGetValue(id, out now);
                    item.Date = (DateTime)u.DriverVerDate;
                    Describe(item, id, now, bios);
                }
                found.Add(item);
            }
            return found;
        }

        /// <summary>Takes the version out of a driver's title. Windows writes BIOS 1.6.0 as 0.1.6.0, which tells the BIOS from other firmware.</summary>
        public static void Describe(UpdateItem item, string id, string now, string bios)
        {
            var title = Regex.Match(item.Name, @"^(.*?)\s*(?:Driver Update)?\s*\(([\d.]+)\)$");
            if (!title.Success) return;
            item.Name = title.Groups[1].Value; item.Offered = title.Groups[2].Value; item.Installed = now;
            if (id.StartsWith(@"UEFI\", StringComparison.Ordinal) && now != null && now == "0." + bios && item.Offered.StartsWith("0.", StringComparison.Ordinal))
            {
                item.Name = "BIOS"; item.Installed = bios; item.Offered = item.Offered.Substring(2);
            }
        }
    }
}
