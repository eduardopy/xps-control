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
            Check("modes recognised", mode(PowerModes.Efficiency, false, 60, false) == "Quiet" && mode(PowerModes.Balanced, true, 100, false) == "Balanced" && mode(PowerModes.Performance, true, 120, false) == "Turbo");
            Check("other mixes are no mode", mode(PowerModes.Performance, true, 60, false) == "none" && mode(PowerModes.Efficiency, true, 60, false) == "none");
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
            var quiet = Profile.Named("Quiet");
            var copy = Profile.Parse("Quiet", quiet.Save());
            Check("saved mode round trip", copy.Power == quiet.Power && copy.Boost == quiet.Boost && copy.Screen == ScreenRate.Everyday && copy.Note == "Efficiency power, boost off");
            string guid = PowerModes.Balanced.ToString();
            Check("damaged saved mode ignored", new[] { null, "", "x|1|0", guid + "|2|0", guid + "|1|0|0", guid + "|1|9", Guid.NewGuid() + "|1|0" }.All(s => Profile.Parse("Quiet", s) == null));
            var owner = new DemoHardware(true);
            owner.SetOption("Mode Turbo", Profile.Named("Balanced").Save()); // two modes made alike
            Profile.Load(owner);
            var alike = new ModeState { Power = PowerModes.Balanced, Boost = true };
            string plain = Profile.Match(alike).Name;
            alike.Prefer = "Turbo";
            Check("the picked mode wins between two alike", plain == "Balanced" && Profile.Match(alike).Name == "Turbo");
            owner.SetOption("Mode Turbo", null);
            Profile.Load(owner);
            Check("original mode comes back", Profile.Named("Turbo").Power == PowerModes.Performance);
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
            var screenOff = PlanSetting.All.First(s => s.Title.StartsWith("Turn off"));
            Check("power choices keep an unusual value", string.Join(" ", screenOff.Choices(240, 180).Select(c => c.Value)) == "1 3 4 5 10 15 30 Never" && string.Join(" ", screenOff.Choices(7200, 90).Select(c => c.Value)) == "1 90 s 3 5 10 15 30 120 Never" && PlanSetting.Cooling.Name(0) == "Slow down first" && PlanSetting.Cooling.Name(9) == "9");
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
