using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace XpsControl
{
    /// <summary>A mode to use while a program is open. Program is a file name such as game.exe, because folders change with updates.</summary>
    class AppRule
    {
        public string Program, Mode;

        public static string Save(IEnumerable<AppRule> rules) { return string.Join("\n", rules.Select(r => r.Program + "|" + r.Mode)); }

        /// <summary>Leaves out anything Save would not have written.</summary>
        public static List<AppRule> Parse(string saved)
        {
            return (saved ?? "").Split('\n').Select(line => line.Split('|')).Where(f => f.Length == 2 && f[0].Trim() != "" && Profile.Named(f[1]) != null)
                .GroupBy(f => f[0], StringComparer.OrdinalIgnoreCase).Select(g => new AppRule { Program = g.First()[0], Mode = Profile.Named(g.First()[1]).Name }).ToList();
        }

        public static AppRule For(IEnumerable<AppRule> rules, string program) { return rules.FirstOrDefault(r => string.Equals(r.Program, program, StringComparison.OrdinalIgnoreCase)); }
    }

    /// <summary>Says once when the battery runs low, and again only after it has been charged.</summary>
    class LowBattery
    {
        bool done;
        public bool Due(int level, bool pluggedIn, int limit)
        {
            if (pluggedIn || level > limit + 5) { done = false; return false; }
            if (done || level > limit) return false;
            return done = true;
        }
    }

    /// <summary>Tells when another program's window comes to the front. Windows calls this app, so nothing has to be polled.</summary>
    class FrontWindow : IDisposable
    {
        delegate void Handler(IntPtr hook, uint what, IntPtr window, int item, int child, uint thread, uint time);
        [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, Handler call, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int process);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder path, ref int length);

        readonly Handler keep; // or .NET would clean it up while Windows still calls it
        readonly IntPtr hook;

        /// <summary>Calls back with the program's file name and process number, on the thread that made this.</summary>
        public FrontWindow(Action<string, int> changed)
        {
            const uint Foreground = 3, SkipOwnProcess = 2;
            keep = (h, what, window, item, child, thread, time) =>
            {
                int id; GetWindowThreadProcessId(window, out id);
                string name = NameOf(id);
                if (name != null) changed(name, id);
            };
            hook = SetWinEventHook(Foreground, Foreground, IntPtr.Zero, keep, 0, 0, SkipOwnProcess);
        }

        static string NameOf(int process)
        {
            IntPtr p = OpenProcess(0x1000, false, process); // limited information only
            if (p == IntPtr.Zero) return null;
            try
            {
                var path = new StringBuilder(1024); int n = path.Capacity;
                return QueryFullProcessImageNameW(p, 0, path, ref n) ? System.IO.Path.GetFileName(path.ToString()) : null;
            }
            finally { CloseHandle(p); }
        }

        public void Dispose() { if (hook != IntPtr.Zero) UnhookWinEvent(hook); }
    }
}
