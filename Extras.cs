using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace XpsControl
{
    /// <summary>
    /// Windows 11's dynamic refresh rate on the built-in screen: the everyday rate most of the time, the highest while
    /// scrolling or drawing. In Windows' terms the path has a low virtual rate and the "boost" flag.
    /// </summary>
    static class DynamicRefresh
    {
        const int PathSize = 72, ModeSize = 64, Technology = 36, Flags = 68;
        const uint Ask = 0x2 | 0x10 | 0x40;                         // active paths, virtual modes, virtual refresh rates
        const uint Apply = 0x80 | 0x20 | 0x200 | 0x8000 | 0x20000;  // apply this configuration and remember it, with the same two
        const uint Boost = 0x10;
        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] path, ref uint modes, byte[] mode, IntPtr topology);
        [DllImport("user32.dll")] static extern int SetDisplayConfig(uint paths, byte[] path, uint modes, byte[] mode, uint flags);

        /// <summary>Gives the built-in screen's place in the list, or -1. Windows before 11 refuses the question.</summary>
        static int Find(out uint paths, out byte[] path, out uint modes, out byte[] mode)
        {
            path = mode = null; modes = 0;
            if (GetDisplayConfigBufferSizes(Ask, out paths, out modes) != 0) return -1;
            path = new byte[paths * PathSize]; mode = new byte[modes * ModeSize];
            if (QueryDisplayConfig(Ask, ref paths, path, ref modes, mode, IntPtr.Zero) != 0) return -1;
            for (int i = 0; i < paths; i++)
            {
                uint wire = BitConverter.ToUInt32(path, i * PathSize + Technology);
                if (wire == 0x80000000 || wire == 11 || wire == 6) return i; // internal, embedded DisplayPort, LVDS
            }
            return -1;
        }

        /// <summary>Null when there is no built-in screen or Windows is too old.</summary>
        public static bool? Read()
        {
            uint p, m; byte[] path, mode;
            int i = Find(out p, out path, out m, out mode);
            return i < 0 ? (bool?)null : (BitConverter.ToUInt32(path, i * PathSize + Flags) & Boost) != 0;
        }

        /// <summary>Call this at the everyday rate: Windows refuses it at the highest.</summary>
        public static void TurnOn()
        {
            uint p, m; byte[] path, mode;
            int i = Find(out p, out path, out m, out mode);
            if (i < 0) throw new HardwareException("Windows offers no dynamic refresh rate here.");
            BitConverter.GetBytes(BitConverter.ToUInt32(path, i * PathSize + Flags) | Boost).CopyTo(path, i * PathSize + Flags);
            int e = SetDisplayConfig(p, path, m, mode, Apply);
            if (e != 0) throw new HardwareException("Windows refused the dynamic refresh rate (code " + e + ").");
        }
    }

    /// <summary>Percent for each, 100 being the normal picture. Usable: false in the color modes where these would only distort.</summary>
    class ColorTuning
    {
        public const int Min = 75, Max = 125, Samples = 2049, Marked = 1024;
        const double Mark = 0.004;
        public int Strength = 100, Contrast = 100, Midtones = 100; public bool Usable = true;

        public bool Normal { get { return Strength == 100 && Contrast == 100 && Midtones == 100; } }
        public string Save() { return Strength + "|" + Contrast + "|" + Midtones; }

        /// <summary>The normal picture when the text is not something Save wrote.</summary>
        public static ColorTuning Parse(string saved)
        {
            int n = 0;
            var f = (saved ?? "").Split('|');
            if (f.Length != 3 || f.Any(x => !int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < Min || n > Max)) return new ColorTuning();
            return new ColorTuning { Strength = int.Parse(f[0], CultureInfo.InvariantCulture), Contrast = int.Parse(f[1], CultureInfo.InvariantCulture), Midtones = int.Parse(f[2], CultureInfo.InvariantCulture) };
        }

        /// <summary>
        /// Output for each input level. The driver can report this curve but not the color strength, so the sample exactly
        /// halfway, which no 8-bit color uses, is raised a little to show that this app's strength was sent with it.
        /// </summary>
        public double[] Curve()
        {
            var y = new double[Samples];
            for (int i = 0; i < Samples; i++) y[i] = Math.Pow(Math.Max(0, Math.Min(1, ((double)i / (Samples - 1) - 0.5) * Contrast / 100 + 0.5)), 100.0 / Midtones);
            if (Strength != 100) y[Marked] += Mark;
            return y;
        }

        public bool Fits(double[] curve)
        {
            var mine = Curve();
            return curve != null && curve.Length == Samples && Enumerable.Range(0, 33).All(i => Math.Abs(curve[i * 64] - mine[i * 64]) < Mark / 4);
        }

        /// <summary>Moves each color away from its own gray (Rec. 709 weights), or toward it below 100.</summary>
        public double[] Matrix()
        {
            double s = Strength / 100.0; var gray = new[] { 0.2126, 0.7152, 0.0722 };
            return Enumerable.Range(0, 9).Select(i => gray[i % 3] * (1 - s) + (i / 3 == i % 3 ? s : 0)).ToArray();
        }
    }

    /// <summary>Levels in percent; null where there is no such device.</summary>
    class SoundState { public int? Speakers, Microphone; public bool SpeakersMuted, MicrophoneMuted; }

    /// <summary>Volume and mute of the speakers and microphone in use, through Windows' Core Audio.</summary>
    static class Sound
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceList { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDeviceList { [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices); [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice device); }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IDevice { [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result); }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IVolume // in the order Windows defines; the unused ones keep the others in place
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr p); [PreserveSig] int UnregisterControlChangeNotify(IntPtr p); [PreserveSig] int GetChannelCount(out uint n);
            [PreserveSig] int SetMasterVolumeLevel(float level, ref Guid context); [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
            [PreserveSig] int GetMasterVolumeLevel(out float level); [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, ref Guid context); [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level); [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute(int mute, ref Guid context); [PreserveSig] int GetMute(out int mute);
        }

        /// <summary>Null when no such device is connected.</summary>
        static IVolume Open(bool microphone)
        {
            IDevice device; object volume; var iid = typeof(IVolume).GUID;
            if (((IDeviceList)new DeviceList()).GetDefaultAudioEndpoint(microphone ? 1 : 0, 0, out device) != 0) return null;
            return device.Activate(ref iid, 23, IntPtr.Zero, out volume) == 0 ? (IVolume)volume : null;
        }

        static int? Level(IVolume v) { float level; return v == null || v.GetMasterVolumeLevelScalar(out level) != 0 ? (int?)null : (int)Math.Round(level * 100); }
        static bool Muted(IVolume v) { int mute; return v != null && v.GetMute(out mute) == 0 && mute != 0; }

        public static SoundState Read()
        {
            IVolume speakers = Open(false), microphone = Open(true);
            return speakers == null && microphone == null ? null : new SoundState { Speakers = Level(speakers), SpeakersMuted = Muted(speakers), Microphone = Level(microphone), MicrophoneMuted = Muted(microphone) };
        }

        static IVolume Need(bool microphone)
        {
            var v = Open(microphone);
            if (v == null) throw new HardwareException(microphone ? "Windows found no microphone." : "Windows found no speakers.");
            return v;
        }

        public static void SetLevel(bool microphone, int percent)
        {
            var v = Need(microphone); var none = Guid.Empty;
            int e = v.SetMasterVolumeLevelScalar(Math.Max(0, Math.Min(100, percent)) / 100f, ref none);
            if (e != 0 || Math.Abs((Level(v) ?? -9) - percent) > 1) throw new HardwareException("Windows kept its old volume.");
        }

        public static void SetMute(bool microphone, bool mute)
        {
            var v = Need(microphone); var none = Guid.Empty;
            if (v.SetMute(mute ? 1 : 0, ref none) < 0 || Muted(v) != mute) throw new HardwareException("Windows refused to change the mute.");
        }
    }

    /// <summary>Background programs that belong together and can be paused: their services stop, and so do the programs left over.</summary>
    class SoftwareGroup
    {
        public string Title, Name, Saved, Warning; public string[] Services, Folders, Packages;

        public static readonly SoftwareGroup Dell = new SoftwareGroup
        {
            Title = "Dell's background software", Name = "Dell's software", Saved = "DellServices", Packages = new string[0],
            Services = new[] { "DellTechHub", "DellClientManagementService", "SupportAssistAgent", "Dell SupportAssist Remediation" }, // drivers and hardware services from Dell are left alone
            Folders = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }.Select(f => Environment.GetFolderPath(f) + @"\Dell\").ToArray(),
            Warning = "Pause Dell's update and support services, and end the programs they started?\n\nUntil you choose Running again, you will not get driver and BIOS updates from Dell, or SupportAssist, and Dell Optimizer may stop looking after charging. Do not pause while Dell is installing an update."
        };

        public static readonly SoftwareGroup Intel = new SoftwareGroup
        {
            Title = "Intel's graphics apps", Name = "Intel's graphics apps", Saved = "IntelServices", Services = new[] { "IntelGraphicsSoftwareService" },
            Packages = new[] { "AppUp.IntelArcSoftware_", "AppUp.IntelGraphicsCommandCenterBeta_", "AppUp.IntelGraphicsExperience_" },
            Folders = new[] { "AppUp.IntelArcSoftware_", "AppUp.IntelGraphicsCommandCenterBeta_", "AppUp.IntelGraphicsExperience_" }.Select(p => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\WindowsApps\" + p).ToArray(),
            Warning = "Pause Intel's graphics apps, and keep them from starting with Windows?\n\nTheir overlay, recording and driver news stop until you choose Running again. The graphics driver and this app's Intel settings do not need them.\n\nWindows still starts one small Intel service after each restart. To be rid of that too, uninstall the apps."
        };

        public static readonly SoftwareGroup[] All = { Dell, Intel };

        /// <summary>Whether a program file belongs to this group. Only its full path counts, never its name.</summary>
        public bool Owns(string path) { return path != null && Folders.Any(f => path.StartsWith(f, StringComparison.OrdinalIgnoreCase)); }
    }
}
