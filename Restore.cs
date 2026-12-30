using System;
using System.Collections.Generic;
using System.Linq;

namespace XpsControl
{
    // Only known settings have writers. No commands, registry paths or programs come from a saved record.
    sealed class Original
    {
        readonly IHardware hw;
        readonly string key;
        readonly Func<string> read;
        readonly Action<string> write;
        readonly Func<string, string> describe;
        readonly string chargerSlot;
        public readonly string Name;

        public Original(IHardware hw, string key, string name, Func<string> read, Action<string> write, Func<string, string> describe, string chargerSlot = null)
        {
            this.hw = hw; this.key = "Undo " + key; Name = name;
            this.read = read; this.write = write; this.describe = describe; this.chargerSlot = chargerSlot;
        }

        // Keep the first original across edits. A change made elsewhere starts a new baseline.
        public void Change(Action change)
        {
            string before = read();
            if (string.IsNullOrEmpty(before)) throw new HardwareException(Name + " is unavailable.");
            string saved = hw.GetOption(key);
            string[] pair = (saved ?? "").Split('|');
            string original = pair.Length == 2 && pair[1] == before ? pair[0] : before;
            hw.SetOption(key, original + "|pending");
            try { change(); }
            catch { hw.SetOption(key, saved); throw; }
            string after = read();
            if (string.IsNullOrEmpty(after)) throw new HardwareException("Could not confirm " + Name + ".");
            hw.SetOption(key, after == original ? null : original + "|" + after);
        }

        string snapshot;
        public string Preview;
        public bool Eligible;

        public bool Inspect()
        {
            Eligible = false;
            snapshot = hw.GetOption(key);
            if (snapshot == null) return false;
            var pair = snapshot.Split('|');
            string current = read();
            if (pair.Length != 2 || string.IsNullOrEmpty(current) || current != pair[1])
            {
                Preview = Name + " (skipped, unavailable or changed elsewhere)";
                return true;
            }
            try { Preview = Name + "   " + describe(current) + " → " + describe(pair[0]); }
            catch (Exception) { Preview = Name + " (skipped, unrecognized value)"; return true; }
            Eligible = true;
            return true;
        }

        public void Apply()
        {
            if (!Eligible || snapshot != hw.GetOption(key)) throw new HardwareException(Name + " changed since preview.");
            var pair = snapshot.Split('|');
            if (read() != pair[1]) throw new HardwareException(Name + " changed since preview.");
            write(pair[0]);
            if (read() != pair[0]) throw new HardwareException("Could not verify " + Name + ".");
            // Otherwise Follow the charger could undo the restore at the next launch.
            if (chargerSlot != null) hw.SetOption(chargerSlot, null);
            hw.SetOption(key, null);
        }
    }

    static class Originals
    {
        static string Side(bool ac) { return ac ? " (AC)" : " (battery)"; }

        static string Mode(string value)
        {
            var mode = Guid.Parse(value);
            if (mode == PowerModes.Balanced) return "Balanced";
            if (mode == PowerModes.Performance) return "Performance";
            if (mode == PowerModes.Efficiency) return "Efficiency";
            throw new HardwareException("Unrecognized power mode.");
        }

        static Original Overlay(IHardware hw, bool ac)
        {
            Guid plan = hw.PlanId;
            return new Original(hw, "Mode " + plan + ac, "Power" + Side(ac),
                () => hw.PlanId == plan && hw.PluggedIn == ac ? hw.ReadPowerMode().ToString() : null,
                s => { Mode(s); hw.SetPowerMode(Guid.Parse(s)); }, Mode, Profile.Slot(ac));
        }

        static Original Cpu(IHardware hw, bool ac)
        {
            Guid plan = hw.PlanId;
            return new Original(hw, "Boost " + plan + ac, "Boost" + Side(ac),
                () => hw.PlanId == plan ? hw.BoostLevel(ac).ToString() : null,
                s => { uint level = uint.Parse(s); if (level > 6) throw new HardwareException("Unknown boost level."); hw.SetBoostLevel(ac, level); },
                s => s == "0" ? "Off" : "On (" + s + ")", Profile.Slot(ac));
        }

        static string RateText(string s) { return s == "0" ? "Auto" : s == "-1" ? "Dynamic" : s + " Hz"; }

        static Original Screen(IHardware hw)
        {
            string id = hw.ScreenId;
            return new Original(hw, "Rate " + id, "Refresh rate", () =>
            {
                var screen = hw.ReadRefresh();
                if (id == null || hw.ScreenId != id || screen == null) return null;
                return screen.Auto ? "0" : screen.Dynamic ? "-1" : screen.Current.ToString();
            }, s =>
            {
                int rate = int.Parse(s);
                var screen = hw.ReadRefresh();
                if (screen == null || !(rate == 0 || (rate == -1 && screen.CanBeDynamic) || screen.Rates.Contains(rate)))
                    throw new HardwareException("Original refresh rate no longer offered.");
                hw.SetRefresh(rate);
            }, RateText, Profile.Slot(hw.PluggedIn));
        }

        static Original Plan(IHardware hw, PlanSetting setting, bool ac)
        {
            Guid plan = hw.PlanId;
            return new Original(hw, plan + " " + setting.Id + ac, setting.Title + Side(ac),
                () => hw.PlanId == plan ? hw.ReadPlanSetting(setting, ac).ToString() : null,
                s => hw.SetPlanSetting(setting, ac, uint.Parse(s)), s => setting.Name(uint.Parse(s)));
        }

        public static void Power(IHardware hw, Guid mode) { Overlay(hw, hw.PluggedIn).Change(() => hw.SetPowerMode(mode)); }
        public static void Boost(IHardware hw, bool on) { Cpu(hw, hw.PluggedIn).Change(() => hw.SetBoost(on)); }
        public static void Rate(IHardware hw, int hz) { Screen(hw).Change(() => hw.SetRefresh(hz)); }
        public static void SetPlan(IHardware hw, PlanSetting setting, bool ac, uint value)
        {
            Plan(hw, setting, ac).Change(() => hw.SetPlanSetting(setting, ac, value));
        }

        public static List<Original> Review(IHardware hw)
        {
            var result = new List<Original>();
            foreach (bool ac in new[] { false, true })
            {
                var options = new List<Original> { Overlay(hw, ac), Cpu(hw, ac) };
                options.AddRange(PlanSetting.All.Where(s => !ac || !s.BatteryOnly).Select(s => Plan(hw, s, ac)));
                foreach (var item in options) if (item.Inspect()) result.Add(item);
            }
            var screen = Screen(hw);
            if (screen.Inspect()) result.Add(screen);
            return result;
        }

        public static string Apply(IEnumerable<Original> items)
        {
            var problems = new List<string>();
            int count = 0;
            foreach (var item in items.Where(x => x.Eligible))
            {
                try { item.Apply(); count++; }
                catch (Exception e) { problems.Add(item.Name + " — " + e.Message); }
            }
            return "Restored " + count + " setting" + (count == 1 ? "." : "s.") +
                (problems.Count == 0 ? "" : "\n" + string.Join("\n", problems));
        }
    }
}
