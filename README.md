# XPS Control 0.12.0

> **Unofficial and experimental.** Not made, endorsed or supported by Dell, Intel or Microsoft; their names belong to them. It changes real
> laptop settings and comes without warranty. So far it has been tested on one laptop.

A small tray app for Dell laptops that puts the useful controls in one compact window: Quiet, Balanced and Performance modes
that you can edit, CPU boost, what uses the battery, refresh rate, display profiles, brightness, live graphs and fan speed, sleep and lid settings, presence sensing,
touchpad, sound, picture settings, Wi-Fi band, an 80% charge alert, automatic modes, an update check, startup apps, Windows' suggestions and pausing Dell's and Intel's background software. Dell thermal modes and charge limits appear on laptops that offer them.
One exe of about 350 KB. It uses .NET Framework 4.8, which Windows 11 already includes. No service, and no
network access unless you click Check for updates or Look for a newer version. While the window is hidden it checks only the battery and the mode in use, once a minute, and only if you turned on the charge alert, Quiet at low battery or the comparison of modes. The live graphs stay in memory and are never sent anywhere.

**Status:** modes, refresh rate, display, power, presence, touchpad, sound and Intel settings, and pausing software, were tested on an XPS 13
DX13260. The Wi-Fi band, starting with Windows and following the charger were tested only with a simulated laptop.

- `XpsControl.exe` asks for administrator rights, because Dell's firmware refuses its calls without them.
- `XpsControl.exe --demo` shows the window with a pretend laptop and changes nothing.
- **Copy report** copies what this laptop supports. It only reads, and leaves out serial numbers.

Starting the app only reads, until you turn on Auto refresh rate or pick a mode. The mode you last picked on battery, or
plugged in, comes back when the charger changes. Turn that off under Settings, Follow the charger.
The window closes to the tray when you click somewhere else, unless you turn on Stay open on the Settings page.
Every change is read back from the laptop, and a refusal is shown. Settings stay after you close or delete the app.
Before deleting it, choose Balanced and turn CPU boost on, both on battery and plugged in, set Dell's software to Running and turn Start with Windows off. Then delete
`C:\Program Files\XPS Control` as well.

## Tested laptops

| Laptop | Windows | What works | Not offered by the laptop |
|---|---|---|---|
| XPS 13 DX13260 (2026, Intel Core 5 320, BIOS 1.6.0) | 11, 25H2 and 26H2 | Everything on this page, except as said under Status | Dell thermal modes, charge limit |

The app looks for each feature instead of the model, so other Dell laptops may work, and what is missing is hidden. **Dell thermal modes and charge
limits have not yet run on a laptop that offers them.** AMD, Snapdragon and NVIDIA models are untested, and graphics cards cannot be switched.

To add a laptop, open the Settings page, click **Copy a report** and paste it into an issue with what worked and what did not. It has no serial numbers.

## Without Dell's software

None of Dell's apps are needed. On a clean Windows 11 with the normal drivers from Windows Update, only the fan speed is missing: it is read through a
driver that comes with Dell's apps, and Home then shows the download speed instead. The Intel settings come with Intel's graphics driver.

## The window

Always the same size, with six pages on the left. Hover over a setting, or click its name, for an explanation. Esc closes the window to the tray.

| Page | What is there |
|---|---|
| Home | Live readings, mode, CPU boost, refresh rate, brightness, volume, microphone |
| Battery | How long it lasts, charging, screen, sleep and lid, what used the battery, comparing the modes |
| Display | Display profiles, brightness, color, picture, Intel's power saving and game settings |
| Devices | Sound, touchpad, Wi-Fi band, presence sensing |
| Apps | Dell's and Intel's background software, updates, startup apps, Windows' tips |
| Settings | What each mode does, automatic modes, this app, keyboard shortcuts, BIOS menu, report |

## Modes

| Mode | Windows power mode | CPU boost | Refresh rate |
|---|---|---|---|
| Quiet | Efficiency | Off | 60 Hz |
| Balanced | Balanced | On | Left as it is |
| Performance | Performance | On | Highest |

Picking a mode sets **CPU boost** too. Its switch on Home and in the tray menu changes it afterwards without leaving the mode, until a mode is picked
again. On the tested laptop, boost off holds the CPU at 1.4 GHz under full load instead of about 3 GHz. Performance was called Turbo until 0.10.

The power mode is the one in Windows' own settings, and like there, it and the boost count for one power source: on battery or plugged in.
These are the originals. Change any of them on the Settings page. With Auto refresh rate on, the modes leave the refresh rate alone.

## Tray menu

Right-click the icon for the CPU, temperature, fan and battery at this moment, the modes, CPU boost, the refresh rate and the microphone. The readings are
taken only while the menu is open.

## Display profiles

| Profile | Color | Intel screen power saving on battery |
|---|---|---|
| Everyday | Standard | Low |
| True color | Accurate | Off |
| Movie | HDR | Off |
| Saver | Standard | High, and 60 Hz |

## What the Battery page shows

- **How long it lasts** and the last 7 days come from Windows' own battery report.
- **What used it** comes from Windows' energy record, for the last day or week. It covers use on battery only. Part of it belongs to no app, and the page says how much.
  Windows takes a few seconds to write it out, so it is read only when you open the page, and at most once a day unless you choose more often or click Read it now.
- **Which mode lasts longest** is off until you turn it on. The app then notes once a minute how much the battery lost in the mode in use, and shows a
  figure after half an hour. Time asleep or plugged in does not count. Only the totals for each mode are kept, in `HKLM\SOFTWARE\XpsControl`.

The names of your apps stay on the page: they are not saved, sent or put in the report.

## Build

Extract the zip, then double-click `build.cmd`. It uses the C# compiler that Windows already includes, so the
source stays within C# 5. With the .NET SDK, `dotnet build -c Release` works too.

## How it talks to the laptop

- Thermal mode: Dell's SMBIOS call (class 17, select 19) through `root\wmi` `BFn.DoBFn`, or the
  `ThermalManagement` BIOS attribute where the laptop has that instead.
- Charging: BIOS attributes `PrimaryBattChargeCfg`, `CustomChargeStart` and `CustomChargeStop` in
  `root\dcim\sysman\biosattributes`.
- Power mode: `powrprof.dll` overlay calls, which Microsoft does not document.
- CPU boost: `PERFBOOSTMODE` in the active power plan. The old values are kept in `HKLM\SOFTWARE\XpsControl`.
- Refresh rate: Windows' `ChangeDisplaySettingsEx`, on the main screen. The Auto choice is kept in `HKLM\SOFTWARE\XpsControl`.
- Screen power saving: Intel's Graphics Control Library, `ControlLib.dll`, which comes with the graphics driver.
- Automatic brightness: `ADAPTBRIGHT` in the active power plan. Brightness: `WmiMonitorBrightnessMethods` in `root\wmi`.
- Screen color: Windows' `DisplayConfigSetDeviceInfo`, for HDR and automatic color management (Windows 11 24H2 or later).
- Screen, sleep and lid: the active power plan, through `powrprof.dll`. Each power source has its own value.
- Presence: Windows' `HumanPresenceSettings`. Touchpad: `SystemParametersInfo` (Windows 11 24H2 or later).
- Contrast in bright light, frame limit and low latency: the same Intel library as screen power saving.
- Suggestions: Windows' own switches for this user. The old values are kept in `HKLM\SOFTWARE\XpsControl`.
- Fan speed: a read-only call to Dell's diagnostics (`LegacyDiags`).
- Wi-Fi band: the card's own Preferred Band setting, through Windows' `Set-NetAdapterAdvancedProperty`.
- Start with Windows: a copy in `C:\Program Files\XPS Control` and a scheduled task named XPS Control.
- Updates: Dell's public list for the model from `downloads.dell.com`, checked for Dell's signature, and a Windows Update search. Nothing is installed
  and no service tag is sent.
- Battery page: `powercfg /batteryreport` and `powercfg /srumutil`. Their files go to a private temporary folder and are deleted at once.
- New versions of this app: the address that GitHub's "latest release" page leads to. Nothing is downloaded.
- Startup apps: the switches of Windows' own list, under `StartupApproved` and `SystemAppData` in the registry.
- Automatic modes: Windows tells the app which program's window came to the front. Your list is kept in `HKLM\SOFTWARE\XpsControl`.
- BIOS menu: `shutdown /r /fw`. It changes no BIOS setting.
- Dynamic refresh rate: Windows' `SetDisplayConfig` (Windows 11). Sound: Windows' Core Audio.
- Dell's software: four services are stopped and disabled, and the programs they left running are ended. Their old settings are kept in
  `HKLM\SOFTWARE\XpsControl\DellServices`. Intel's graphics apps work the same way, under `IntelServices`.

Interface facts came from the Linux kernel's Dell drivers, Dell's libsmbios token list, Intel's public API header and
the notes in github.com/pinboxltd/xps-helper. No code was copied from any of them.

## License

MIT, see `LICENSE`.
