using System;
using System.Collections.Generic;
using System.Linq;

namespace XpsControl
{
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
            Check("modes recognised", mode(PowerModes.Efficiency, false, 60, false) == "Quiet" && mode(PowerModes.Balanced, true, 100, false) == "Balanced" && mode(PowerModes.Performance, true, 120, false) == "Performance");
            Check("switching boost does not leave the mode", mode(PowerModes.Efficiency, true, 60, false) == "Quiet" && mode(PowerModes.Balanced, false, 100, false) == "Balanced" && mode(PowerModes.Performance, false, 120, false) == "Performance");
            Check("other mixes are no mode", mode(PowerModes.Performance, true, 60, false) == "none" && mode(PowerModes.Efficiency, true, 120, false) == "none");
            Check("shortcut order", Profile.After(null).Name == "Balanced" && Profile.After(Profile.Named("Balanced")).Name == "Performance" && Profile.After(Profile.Named("Performance")).Name == "Quiet");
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
            Check("auto refresh and missing boost do not block a mode", mode(PowerModes.Performance, true, 60, true) == "Performance" && mode(PowerModes.Efficiency, null, 60, false) == "Quiet");
            var quiet = Profile.Named("Quiet");
            var copy = Profile.Parse("Quiet", quiet.Save());
            Check("saved mode round trip", copy.Power == quiet.Power && copy.Boost == quiet.Boost && copy.Screen == ScreenRate.Everyday && copy.Note == "Efficiency power, boost off" && copy.NoteWith(true) == "Efficiency power, boost on" && copy.NoteWith(null) == "Efficiency power");
            var tied = Profile.Parse("Quiet", new Profile { Power = PowerModes.Efficiency, Boost = false }.Save());
            var free = Profile.Parse("Quiet", new Profile { Power = PowerModes.Efficiency }.Save());
            Check("a mode can set boost or leave it alone", free.Boost == null && free.Note == "Efficiency power" && tied.Boost == false && tied.Note == "Efficiency power, boost off" && Profile.Parse("Quiet", PowerModes.Efficiency + "|1|0").Boost == true && Profile.Parse("Quiet", PowerModes.Efficiency + "|x|0") == null);
            string guid = PowerModes.Balanced.ToString();
            Check("damaged saved mode ignored", new[] { null, "", "x|1|0", guid + "|2|0", guid + "|1|0|0", guid + "|1|9", Guid.NewGuid() + "|1|0" }.All(s => Profile.Parse("Quiet", s) == null));
            var owner = new DemoHardware(true);
            owner.SetOption("Mode Turbo", Profile.Named("Balanced").Save()); // two modes made alike, one under its name until 0.10
            Profile.Load(owner);
            var alike = new ModeState { Power = PowerModes.Balanced, Boost = true };
            string plain = Profile.Match(alike).Name;
            alike.Prefer = "Turbo";
            Check("the picked mode wins between two alike", plain == "Balanced" && Profile.Match(alike).Name == "Performance");
            owner.SetOption("Mode Turbo", null);
            Profile.Load(owner);
            Check("original mode comes back", Profile.Named("Turbo").Power == PowerModes.Performance && Profile.Named("Performance") == Profile.Named("Turbo") && Profile.Named(null) == null);
            var all3 = new ColorState { Mode = "Standard", Modes = new List<string> { "Standard", "Accurate", "HDR" } };
            Check("display profiles offered", Look.For(all3, null).Count == 4 && Look.For(null, new ScreenSaving { Max = 3 }).Count == 2 && Look.For(null, null).Count == 0);
            Check("display profile levels", Look.All[0].Level(3) == 1 && Look.All[3].Level(3) == 3 && Look.All[0].Level(1) == 1 && Look.All[1].Level(5) == 0);
            bool looks = true;
            foreach (var l in Look.All) { l.Apply(owner); looks &= Look.Match(owner.ReadColor(), owner.ReadScreenSaving(), owner.ReadRefresh()) == l; }
            Check("each display profile shows as itself once set", looks);
            var flow = new byte[32];
            Check("no battery, no watts", Readings.BatteryWatts(flow) == null && Readings.BatteryWatts(null) == null);
            flow[1] = 1; BitConverter.GetBytes(-7400).CopyTo(flow, 16);
            Check("battery watts", Readings.BatteryWatts(flow) == -7.4);
            BitConverter.GetBytes(int.MinValue).CopyTo(flow, 16);
            Check("unknown battery watts", Readings.BatteryWatts(flow) == null);
            Check("live figures as text", new LiveState { Cpu = 28, Watts = -7.4 }.ToString().StartsWith("CPU 28.0%; at none; graphics none; warmest none; battery -7.4 W"));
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
            var screenOff = PlanSetting.All.First(s => s.Title == "Screen off after");
            Check("power choices keep an unusual value", string.Join(" ", screenOff.Choices(240, 180).Select(c => c.Value)) == "1 min 3 min 4 min 5 min 10 min 15 min 30 min Never" && string.Join(" ", screenOff.Choices(7200, 90).Select(c => c.Value)) == "1 min 90 s 3 min 5 min 10 min 15 min 30 min 120 min Never" && PlanSetting.Cooling.Name(0) == "Slow down first" && PlanSetting.Cooling.Name(9) == "9");
            var sent = new UpdateList { Compared = 13 }; sent.Problems.Add("Dell did not\r\nanswer\tin time"); sent.Items.Add(new UpdateItem { Name = "BIOS", Installed = "1.6.0", Offered = "1.6.1", Date = new DateTime(2026, 7, 16) }); sent.Items.Add(new UpdateItem { Name = "Wi\u2011Fi", Offered = "2", Page = "https://www.dell.com/x?driverid=AB12C", Megabytes = 19 });
            var got = UpdateList.Parse(sent.Save());
            Check("update list survives the way from the helper", got.Compared == 13 && got.Problems.Single() == "Dell did not answer in time" && got.Items.Count == 2 && got.Items[0].Details() == sent.Items[0].Details() && got.Items[0].Page == null && got.Items[1].Name == "Wi\u2011Fi" && got.Items[1].Installed == null && got.Items[1].Page == sent.Items[1].Page && got.Items[1].Megabytes == 19 && got.Items[1].Date == null);
            Check("no answer from the helper is noticed", UpdateList.Parse("") == null && UpdateList.Parse(null) == null && UpdateList.Parse("Item\ta") == null && UpdateList.Parse(new UpdateList().Save()).Items.Count == 0);
            Check("power settings are all different", PlanSetting.All.Select(s => s.Id).Distinct().Count() == PlanSetting.All.Length);
            var pad = TouchpadState.Empty(); // as the DX13260 answers
            new uint[] { 1, 5, 0, 0x19, 0x1BF, 2, 10, 50, 50 }.SelectMany(BitConverter.GetBytes).ToArray().CopyTo(pad, 0);
            var touch = new TouchpadState((byte[])pad.Clone());
            Check("touchpad reading", touch.Tap && !touch.Reversed && touch.WithMouse && touch.Speed == 10);
            touch.Tap = false; touch.Reversed = true; touch.Speed = 99;
            bool rest = Enumerable.Range(0, 44).Where(i => i < 16 || (i > 19 && i < 24) || i > 27).All(i => pad[i] == touch.Raw[i]);
            Check("touchpad change leaves the rest alone", BitConverter.ToInt32(touch.Raw, 16) == 0x3BB && touch.Speed == 20 && rest);
            var kept = Enumerable.Range(0, Suggestions.Count).Select(i => i == 1 ? (int?)null : i % 2).ToList();
            Check("suggestions round trip", Suggestions.Parse(Suggestions.Write(kept)).SequenceEqual(kept) && Suggestions.Shown(kept) && Suggestions.Shown(new int?[] { 0, null }) && !Suggestions.Shown(new int?[] { 0, 0 }));
            Check("damaged suggestions ignored", Suggestions.Parse(null) == null && Suggestions.Parse("1|0") == null && Suggestions.Parse(string.Join("|", Enumerable.Repeat("x", Suggestions.Count))) == null);
            Check("frame limits", string.Join(" ", new GameState { Min = 30, Max = 300, Limit = 75 }.Limits()) == "0 30 60 75 90 120" && string.Join(" ", new GameState { Min = 40, Max = 100 }.Limits()) == "0 60 90");
            var smooth = new RefreshState { Current = 60, Dynamic = true, Rates = panel.Rates };
            Check("modes leave a dynamic refresh rate alone", Profile.Named("Turbo").RateFor(smooth) == null && Profile.Named("Quiet").RateFor(smooth) == null && Profile.Named("Turbo").RateFor(panel) == 120);
            var tune = new ColorTuning { Strength = 120, Contrast = 110, Midtones = 90 };
            var again = ColorTuning.Parse(tune.Save());
            Check("picture settings round trip", again.Strength == 120 && again.Contrast == 110 && again.Midtones == 90 && !again.Normal);
            Check("damaged picture settings ignored", new[] { null, "", "120|110", "120|110|999", "a|100|100", "-90|100|100" }.All(s => ColorTuning.Parse(s).Normal));
            var straight = new ColorTuning().Curve(); var bent = tune.Curve();
            Check("normal picture is a straight line", straight.Length == 2049 && straight[0] == 0 && straight[1024] == 0.5 && straight[2048] == 1);
            Check("picture curve only rises", bent[0] == 0 && bent[2048] == 1 && Enumerable.Range(1, 2048).Where(i => i != 1024 && i != 1025).All(i => bent[i] >= bent[i - 1]));
            Check("picture settings told apart", tune.Fits(bent) && !new ColorTuning().Fits(bent) && !tune.Fits(null) && !new ColorTuning { Strength = 120 }.Fits(straight) && new ColorTuning { Strength = 120 }.Fits(new ColorTuning { Strength = 90 }.Curve()));
            var mix = tune.Matrix();
            Check("grays stay gray at any color strength", Enumerable.Range(0, 3).All(r2 => Math.Abs(mix[r2 * 3] + mix[r2 * 3 + 1] + mix[r2 * 3 + 2] - 1) < 1e-9) && new ColorTuning().Matrix().SequenceEqual(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 }));
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            Check("only the group's own programs are ended", SoftwareGroup.Dell.Owns(programs + @"\Dell\TechHub\Dell.TechHub.exe") && !SoftwareGroup.Dell.Owns(programs + @"\DellFake\x.exe") && !SoftwareGroup.Dell.Owns(@"C:\Users\x\Dell\a.exe") && !SoftwareGroup.Dell.Owns(null) &&
                SoftwareGroup.Intel.Owns(programs + @"\WindowsApps\AppUp.IntelArcSoftware_1_x64__8j3eq9eme6ctt\a.exe") && !SoftwareGroup.Intel.Owns(programs + @"\Intel\a.exe"));
            Check("versions compared as numbers", Versions.Newer("1.10.0", "1.9.9") && Versions.Newer("03.04.1007.0", "3.4.1005.0") && !Versions.Newer("01.02", "1.2.0.0") && !Versions.Newer("1868.2621x", "1") && !Versions.Newer("2", null));
            Func<string, System.Xml.XmlDocument> xml = text => { var d = new System.Xml.XmlDocument(); d.LoadXml(text); return d; };
            var index = xml("<M xmlns='openmanage/cm/dm'><GroupManifest><Model systemID='0AAA'/><ManifestInformation path='A/1/a.cab'><Hash algorithm='SHA256'>11</Hash></ManifestInformation></GroupManifest>" +
                "<GroupManifest><Model systemID='0E53'/><ManifestInformation path='B/1/b_0E53.cab'><Hash algorithm='MD5'>00</Hash><Hash algorithm='SHA256'>22</Hash></ManifestInformation></GroupManifest><GroupManifest><Model systemID='0BAD'/><ManifestInformation path='//elsewhere.example/x.cab'><Hash algorithm='SHA256'>33</Hash></ManifestInformation></GroupManifest></M>");
            string where, sum;
            Check("model found in Dell's index", DellCatalog.Find(index, "0e53", out where, out sum) && where == "B/1/b_0E53.cab" && sum == "22" && !DellCatalog.Find(index, "", out where, out sum) && !DellCatalog.Find(index, "0BAD", out where, out sum));
            Func<string, string, string, string, string, string> package = (kind, id, day, version, devices) => "<SoftwareComponent releaseID='" + id + "' releaseDate='" + day + "' vendorVersion='" + version + "' size='2097152'><Name><Display>" + kind + " " + id + "</Display></Name><ComponentType value='" + kind + "'/><SupportedDCHDevices>" + devices + "</SupportedDCHDevices></SoftwareComponent>";
            var dell = xml("<M xmlns='openmanage/cm/dm'>" + package("BIOS", "BBBB1", "June 15, 2026", "1.6.0", "") + package("BIOS", "BBBB2", "July 28, 2026", "1.7.0", "") +
                package("DRVR", "WWWW1", "June 15, 2026", "2.0", "<Device version='2.0'><PCIInfo vendorID='8086' deviceID='4D40' subDeviceID='4314' subVendorID='8086'/></Device>") +
                package("DRVR", "WWWW2", "September 11, 2026", "3.0", "<Device version='3.0'><PCIInfo vendorID='8086' deviceID='4D40' subDeviceID='4314' subVendorID='8086'/></Device>") +
                package("DRVR", "CCCC1", "June 15, 2026", "9", @"<Device version='1.0'><Generic>ACPI\Same</Generic></Device><Device version='1.1'><Generic>ACPI\Same</Generic></Device>") +
                package("DRVR", "XXXX1", "June 15, 2026", "9.0", @"<Device version='9.0'><Generic>ACPI\Absent</Generic></Device>") + package("FRMW", "FFFF1", "June 15, 2026", "9.0", "") + "</M>");
            var have = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { { @"PCI\VEN_8086&DEV_4D40&SUBSYS_43148086", "1.0" }, { @"ACPI\SAME", "1.1" } };
            int counted;
            var offers = DellCatalog.Compare(dell, have, "1.6.0", out counted);
            Check("only newer packages, newest once", offers.Count == 2 && counted == 4 && offers[0].Offered == "3.0" && offers[0].Installed == "1.0" && offers[0].Page.EndsWith("?driverid=WWWW2") && offers[1].Offered == "1.7.0" && offers[1].Megabytes == 2);
            Check("nothing offered when up to date", DellCatalog.Compare(dell, new Dictionary<string, string>(), "1.7.0", out counted).Count == 0);
            Check("only Dell's signature counts", DellCatalog.IsDell("CN=Dell Technologies Inc., OU=DUP, O=Dell Technologies Inc., C=US") && !DellCatalog.IsDell("CN=Dell Technologies Inc., O=Somebody, C=US") && !DellCatalog.IsDell(null));
            var firmware = new UpdateItem { Name = "Dell,Inc. Firmware Driver Update (0.1.6.1)" }; var other = new UpdateItem { Name = "Apple, Inc. USBDevice Driver Update (552.0.0.0)" };
            WindowsUpdates.Describe(firmware, @"UEFI\RES_{X}", "0.1.6.0", "1.6.0"); WindowsUpdates.Describe(other, @"USB\X", null, "1.6.0");
            Check("BIOS recognised in Windows Update", firmware.Name == "BIOS" && firmware.Installed == "1.6.0" && firmware.Offered == "1.6.1" && other.Name == "Apple, Inc. USBDevice" && other.Offered == "552.0.0.0" && other.Installed == null);
            var appRules = AppRule.Parse("game.exe|Turbo\nGAME.EXE|Quiet\nx.exe|Nonsense\n|Quiet\nbad");
            Check("app rules round trip", appRules.Count == 1 && AppRule.For(appRules, "Game.exe").Mode == "Performance" && AppRule.For(appRules, "other.exe") == null && AppRule.Save(appRules) == "game.exe|Performance" && AppRule.Parse(null).Count == 0);
            var weak = new LowBattery();
            Check("low battery acts once per charge", !weak.Due(40, false, 30) && weak.Due(30, false, 30) && !weak.Due(29, false, 30) && !weak.Due(33, false, 30) && !weak.Due(28, false, 30) && !weak.Due(28, true, 30) && weak.Due(28, false, 30));
            var pretend = new DemoHardware(true); pretend.SetBoost(false); pretend.SetRefresh(48);
            var mine = Profile.Read(pretend);
            Profile.Named("Turbo").Apply(pretend); bool turbo = pretend.ReadRefresh().Current == 120 && pretend.ReadBoost() == true;
            Profile.Restore(pretend, mine);
            Check("own mix comes back after an app closes", turbo && Profile.Match(mine).Name == "Balanced" && pretend.ReadBoost() == false && pretend.ReadRefresh().Current == 48 && pretend.ReadPowerMode() == mine.Power);
            Check("menu readings, without what is missing", MainForm.LiveLine(new LiveState()) == "No live readings" && MainForm.LiveLine(new LiveState { Fan = 0 }) == "fan off" && MainForm.LiveLine(new LiveState { Cpu = 12, Fan = 2100 }).StartsWith("CPU 12%  "));
            Check("saved boost kept for each power source", SavedBoost.With("4|2", true, 1) == "1|2" && SavedBoost.With("4|2", false, 1) == "4|1" && SavedBoost.With(null, false, 4) == "2|4" && SavedBoost.Read("0|3").Equals(Tuple.Create(2u, 3u)) && SavedBoost.Read("x").Equals(Tuple.Create(2u, 2u)));
            var cable = new DemoHardware(true); Profile.Named("Quiet").Apply(cable); cable.Charger = true;
            Check("a mode counts for one power source", Profile.Read(cable).PluggedIn && cable.ReadBoost() == true && cable.ReadPowerMode() == PowerModes.Balanced);
            var skipped = StartupApps.Mark(false, new DateTime(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc));
            Check("startup switch as Windows writes it", skipped.Length == 12 && skipped[0] == 3 && !StartupApps.IsOn(skipped) && StartupApps.IsOn(StartupApps.Mark(true, DateTime.UtcNow)) && StartupApps.IsOn(null) && StartupApps.IsOn(new byte[] { 4, 0, 0 }) && DateTime.FromFileTimeUtc(BitConverter.ToInt64(skipped, 4)).Day == 28);
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Check("program found in a startup command", StartupApps.Program("\"C:\\A b\\c.exe\" /x") == @"C:\A b\c.exe" && StartupApps.Program(@"C:\A b\c.exe -q") == @"C:\A b\c.exe" && StartupApps.Program("%windir%\\y.exe") == windows + @"\y.exe" && StartupApps.Program("\"") == null && StartupApps.Program(null) == null);
            Check("store app names made readable", StartupApps.Readable("Microsoft.WindowsTerminal") == "Windows Terminal" && StartupApps.Readable("MSTeams") == "MSTeams");
            Check("Windows and driver helpers are not offered", StartupApps.IsWindows(windows + @"\System32\DriverStore\a.exe") && !StartupApps.IsWindows(windows + @"Apps\a.exe") && !StartupApps.IsWindows(null));
            var report = new System.Xml.XmlDocument();
            Func<string, string, string, double, int, string> entry = (day, power, kind, hours, mwh) => "<UsageEntry LocalTimestamp='" + day + "T10:00:00' Ac='" + power + "' EntryType='" + kind + "' Duration='" + (long)(hours * TimeSpan.TicksPerHour) + "' Discharge='" + mwh + "'/>";
            report.LoadXml("<BatteryReport xmlns='x'><Batteries><Battery><DesignCapacity>52000</DesignCapacity><FullChargeCapacity>50000</FullChargeCapacity><CycleCount>3</CycleCount></Battery></Batteries><RecentUsage>" +
                entry("2026-12-20", "0", "Active", 5, 9000) + entry("2026-12-27", "0", "Active", 2, 10000) + entry("2026-12-27", "0", "ConnectedStandby", 3, 1000) + entry("2026-12-27", "0", "Suspend", 7, 1500) + entry("2026-12-27", "1", "Active", 3, -9000) +
                entry("2026-12-28", "0", "Suspend", 1, -500) + entry("2026-12-28", "0", "Active", 0.5, 2500) + entry("2026-12-28", "0", "Suspend", 0.36, 15960) + "<UsageEntry LocalTimestamp='2026-12-28T11:00:00' Ac='0' EntryType='Active' Duration='18446744073709502579' Discharge='40'/>" + entry("2026-12-28", "0", "Active", 9, 0) + "<UsageEntry LocalTimestamp='2026-12-28T12:00:00' Ac='0' EntryType='ReportGenerated' Duration='18446744073709502579' Discharge='0'/></RecentUsage></BatteryReport>");
            var history = BatteryHistory.Parse(report, new DateTime(2026, 12, 28, 13, 0, 0), 7);
            Check("battery report, unfinished and charging entries left out", Math.Abs(history.Uncounted - 16) < 0.001 && history.Full == 50 && history.Cycles == 3 && history.Days.Count == 7 && history.Days[6].Used == 2.5 && history.Days[5].Used == 10 && history.Days[5].Asleep == 2.5 && Math.Abs(history.Watts.Value - 5) < 0.001 && Math.Abs(history.SleepLoss.Value - 0.5) < 0.001);
            report.LoadXml("<BatteryReport><Batteries/></BatteryReport>");
            Check("battery report without a battery or without use", BatteryHistory.Parse(report, DateTime.Now, 7) == null && new BatteryHistory().Watts == null && new BatteryHistory().SleepLoss == null);
            string energy = "AppId, TimeStamp, OnBattery, TotalEnergyConsumption\nUnknown, 2026-12-28T10:00:00.0000, TRUE, 3600000\nA, B, 2026-12-28T10:00:00.0000, TRUE, 7200000\na, b, 2026-12-22T10:00:00.0000, TRUE, 3600000\nA, B, 2026-12-28T10:00:00.0000, FALSE, 3600000\nshort, TRUE\n";
            var use = AppPowerList.Parse(new System.IO.StringReader(energy), new[] { new DateTime(2026, 12, 28, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc) }, n => n == "Unknown" ? null : n);
            Check("energy record per app and period", use[0].Total == 3 && use[0].Known == 2 && use[0].Apps.Count == 1 && use[1].Total == 4 && use[1].Apps.Count == 1 && use[1].Apps[0].Wh == 3);
            bool refused = false; try { AppPowerList.Parse(new System.IO.StringReader("Something else"), new[] { DateTime.UtcNow }, n => n); } catch (HardwareException) { refused = true; }
            Check("unknown energy record refused", refused);
            Check("names in the energy record", AppNames.For("Unknown") == null && AppNames.For("System Interrupts") == "Windows itself" && AppNames.For(@"\Device\HarddiskVolume3\Windows\System32\svchost.exe [netsvcs] [wuauserv]") == "Windows itself" &&
                AppNames.For("Microsoft.LockApp_10.0.1_neutral__cw5n1h2txyewy") == "Windows itself" && AppNames.For("Microsoft.WindowsTerminal_1.2.3_x64__8wekyb3d8bbwe") == "Windows Terminal" && AppNames.For(@"\Device\Nowhere9\Apps\some.tool.exe") == "some.tool" && AppNames.For(@"\Device\Nowhere9\Some-Tool-1.2.0.exe") == "Some-Tool");
            var readAt = new DateTime(2026, 12, 28, 8, 0, 0);
            Check("app list read again only when due", !BatteryRecords.Due(readAt, 24, readAt.AddHours(23.9)) && BatteryRecords.Due(readAt, 24, readAt.AddHours(24)) && BatteryRecords.Due(readAt, 1, readAt.AddHours(2)) && BatteryRecords.Due(readAt, 24, readAt.AddHours(-1)) && BatteryRecords.Due(DateTime.MinValue, 24, readAt));
            var gauge = new DrainMeter(); var noon = new DateTime(2026, 12, 28, 12, 0, 0);
            bool quietStart = gauge.Step(noon, 40000, "Quiet") == null; var minute = gauge.Step(noon.AddMinutes(1), 39900, "Quiet");
            Check("a minute on battery is counted", quietStart && minute != null && Math.Abs(minute.Wh - 0.1) < 0.0001 && Math.Abs(minute.Hours - 1 / 60.0) < 0.0001);
            Check("mode change, charger, sleep and jumps are not", gauge.Step(noon.AddMinutes(2), 39800, "Turbo") == null && gauge.Step(noon.AddMinutes(3), null, "Turbo") == null && gauge.Step(noon.AddMinutes(4), 39700, "Turbo") == null &&
                gauge.Step(noon.AddMinutes(30), 39000, "Turbo") == null && gauge.Step(noon.AddMinutes(31), 30000, "Turbo") == null && gauge.Step(noon.AddMinutes(32), 30100, "Turbo") == null && gauge.Step(noon.AddMinutes(33), 30000, null) == null);
            var drained = ModeDrain.Parse(new ModeDrain { Hours = 2.5, Wh = 12.5 }.Save());
            Check("measured modes round trip", drained.Lasts(50) == 10 && ModeDrain.Parse(null).Lasts(50) == null && ModeDrain.Parse("x|1").Hours == 0 && ModeDrain.Parse("-1|1").Hours == 0 && new ModeDrain { Hours = 0.2, Wh = 1 }.Lasts(50) == null);
            var state = new byte[32]; state[1] = 1; BitConverter.GetBytes(41000).CopyTo(state, 12);
            bool counts = Readings.BatteryLeft(state) == 41000; state[0] = 1;
            Check("battery left, only while on battery", counts && Readings.BatteryLeft(state) == null && Readings.BatteryLeft(null) == null);
            const string Releases = "https://github.com/eduardopy/xps-control/releases";
            Check("newest release from GitHub's address", AppRelease.Version(Releases + "/tag/v0.10.0") == "0.10.0" && AppRelease.Version(Releases) == null && AppRelease.Version(null) == null && AppRelease.Version("https://elsewhere.example/releases/tag/v9.0") == null && AppRelease.Version(Releases + "/tag/v1.0/more") == null && Versions.Newer("0.10.0", "0.9.0"));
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
            CheckNewFeatures(Check);
            return failed;
        }

        static void CheckNewFeatures(Action<string, bool> check)
        {
            check("ordinary sign-in task", Autostart.Xml("user", "x").Contains("<RunLevel>LeastPrivilege</RunLevel>"));
            var request = new[] { Admin.Switch, "firmware", "owner" };
            check("admin windows need same account and elevation", Admin.Allowed(request, "owner", true)
                && !Admin.Allowed(request, "other", true) && !Admin.Allowed(request, "owner", false));
            check("unknown actions and additional arguments refused", !Admin.Allowed(new[] { Admin.Switch, "write", "owner" }, "owner", true)
                && !Admin.Allowed(request.Concat(new[] { "--tray" }).ToArray(), "owner", true));

            var hw = new DemoHardware(true);
            check("clean machine has no defaults to push", Originals.Review(hw).Count == 0);
            Originals.Rate(hw, 120);
            Originals.Rate(hw, 75);
            Originals.Boost(hw, false);
            Originals.Power(hw, PowerModes.Efficiency);
            Originals.SetPlan(hw, PlanSetting.Cooling, true, 0);
            hw.SetOption(Profile.Slot(false), "Quiet");
            var saved = Originals.Review(hw);
            check("only changed settings appear", saved.Count == 4 && saved.All(x => x.Eligible));
            hw.Charger = true;
            check("power overlay waits for the original source", Originals.Review(hw).Count(x => x.Eligible) == 3);
            hw.Charger = false;
            hw.PlanId = Guid.NewGuid();
            check("do not write to another plan", Originals.Review(hw).Count == 1);
            hw.PlanId = Guid.Empty;
            hw.SetRefresh(100);
            check("external screen edit skipped in preview", Originals.Review(hw).Count(x => x.Eligible) == 3);
            Originals.Apply(saved);
            check("stale preview preserves external edit and restores other values", hw.ReadRefresh().Current == 100 &&
                hw.ReadBoost() == true && hw.ReadPowerMode() == PowerModes.Balanced && hw.ReadPlanSetting(PlanSetting.Cooling, true) == 1);
            check("restored mode will not reapply at sign-in", hw.GetOption(Profile.Slot(false)) == null);
            Originals.Rate(hw, 75);
            Originals.Rate(hw, 120);
            Originals.Apply(Originals.Review(hw));
            check("first original after external edit survives repeated writes", hw.ReadRefresh().Current == 100 && Originals.Review(hw).Count == 0);
            Originals.Rate(hw, 0);
            Originals.Apply(Originals.Review(hw));
            check("restoring manual rate clears Auto", !hw.ReadRefresh().Managed && hw.ReadRefresh().Current == 100);
            Originals.Boost(hw, false);
            hw.Charger = true;
            Originals.Boost(hw, false);
            Originals.Apply(Originals.Review(hw));
            check("restore boost for both power sources", hw.BoostLevel(true) == 2 && hw.BoostLevel(false) == 2);
            var value = "a";
            var setting = new Original(hw, "test", "test", () => value, s => { }, s => s);
            try { setting.Change(() => { throw new HardwareException("refused"); }); } catch (HardwareException) { }
            check("refused change leaves no new record", !setting.Inspect());
            setting.Change(() => value = "b");
            setting.Inspect();
            check("failed readback retains recovery data", Originals.Apply(new[] { setting }).Contains("Could not verify") && setting.Inspect());

            Func<int, string, string, int, int, string> interval = (hour, type, ac, duration, drain) =>
                "<UsageEntry LocalTimestamp='" + new DateTime(2026, 12, 27, 23, 0, 0).AddHours(hour).ToString("s") +
                "' EntryType='" + type + "' Ac='" + ac + "' Duration='" + duration * TimeSpan.TicksPerHour + "' Discharge='" + drain + "'/>";
            Func<string, BatteryHistory> read = xml =>
            {
                var doc = new System.Xml.XmlDocument();
                doc.LoadXml("<BatteryReport><Battery><FullChargeCapacity>50000</FullChargeCapacity></Battery>" + xml +
                    interval(19,"Active","0",1,0) + interval(20,"ReportGenerated","0",0,0) + "</BatteryReport>");
                return BatteryHistory.Parse(doc, new DateTime(2026,12,28), 7);
            };
            var night = read(interval(0,"ConnectedStandby","0",2,800) + interval(2,"Suspend","0",6,1200) + interval(8,"Active","0",1,2));
            var gap = night.LongGaps.Single();
            check("contiguous overnight sleep spans midnight", gap.Hours == 8 && gap.End.Hour == 7 && gap.Wh == 2 && night.SleepLoss == 0.5);
            check("AC and active time separate gaps", read(interval(0,"Suspend","0",2,200) + interval(2,"Suspend","1",1,0) +
                interval(3,"Suspend","0",2,200) + interval(5,"Active","0",1,1)).LongGaps.Count() == 2);
            check("unreliable gaps excluded", !read(interval(0,"Suspend","0",5,100) + interval(1,"Suspend","0",3,-20)
                + interval(4,"Suspend","0",4,80000) + interval(8,"Unknown","0",11,0)).LongGaps.Any());
            check("missing energy is not zero", !read(interval(0,"Suspend","0",19,0).Replace(" Discharge='0'", "")).LongGaps.Any());
            check("real zero retained", read(interval(0,"Suspend","0",19,0)).LongGaps.Single().Wh == 0);
        }
    }
}
