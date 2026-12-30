using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Security.Principal;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace XpsControl
{
    // Arguments choose a window only. All writes still require interaction inside that window.
    static class Admin
    {
        public const string Switch = "--admin-tools";
        public static readonly string[] Tools = { "firmware", "energy", "wifi", "services", "startup", "bios" };

        public static bool Allowed(string[] args, string sid, bool elevated)
        {
            return args.Length == 3 && args[0] == Switch && Tools.Contains(args[1]) && args[2] == sid && elevated;
        }

        public static bool Elevated
        {
            get { using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator); }
        }

        public static string User { get { using (var id = WindowsIdentity.GetCurrent()) return id.User.Value; } }

        public static void Open(string tool)
        {
            if (!Tools.Contains(tool)) throw new ArgumentException("Unknown administrator tool.");
            var info = new ProcessStartInfo(typeof(Admin).Assembly.Location, Switch + " " + tool + " " + User)
            {
                UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory
            };
            using (var child = Process.Start(info)) if (child != null) child.WaitForExit();
        }
    }

    partial class MainForm
    {
        readonly string tool;
        bool opening;
        bool Standard { get { return hw is DellHardware && tool == null && !Admin.Elevated; } }

        void AdminLink(string label, string key)
        {
            AddButton(label, "Open as admin", () => OpenTool(key), "Windows asks for permission. Close the separate window when you finish.");
        }

        async void OpenTool(string key)
        {
            if (opening) { Say("Close the other administrator window first.", true); return; }
            opening = true;
            try
            {
                await Task.Run(() => Admin.Open(key));
                if (!IsDisposed && Visible) ReadPage();
            }
            catch (Win32Exception e) { if (!IsDisposed) Say(e.NativeErrorCode == 1223 ? "Canceled. Nothing changed." : e.Message, e.NativeErrorCode != 1223); }
            catch (Exception e) { if (!IsDisposed) Say(e.Message, true); }
            finally { opening = false; }
        }

        async Task BuildTool()
        {
            on = pages[Page.Home];
            title.Text = "Admin tools";
            header.Text = "Close to end access";
            try
            {
                switch (tool)
                {
                    case "firmware":
                        Group("Dell firmware");
                        modeCard = into;
                        try { await BuildThermal(); } catch (Exception e) { AddNote(e.Message); }
                        if (modeCard.Controls.Count == 0) AddNote("No Dell thermal profiles were reported.");
                        await BuildCharge();
                        break;
                    case "energy":
                        BuildEnergy();
                        Fit();
                        appPower = await Task.Run((Func<AppPowerList[]>)hw.ReadAppPower);
                        appsRead = DateTime.Now;
                        ShowApps();
                        break;
                    case "wifi":
                        await BuildWifi();
                        if (on.Controls.Count == 0) { Group(); AddNote("No Wi-Fi adapter was found."); }
                        break;
                    case "services":
                        await BuildSoftware();
                        await BuildStartup();
                        break;
                    case "startup":
                        Group("Start with Windows");
                        await BuildSignIn();
                        AddNote("The startup task opens the normal tray app without administrator rights. Toggle it off and back on to replace an older copy.");
                        break;
                    case "bios":
                        Group("Firmware settings");
                        AddLink("Restart into the BIOS menu…", AskForBios, Glyph.Next);
                        break;
                }
                toast.Clear();
            }
            catch (Exception e) { Group(); AddNote(e.Message); toast.Clear(); }
            Fit();
        }
    }
}
