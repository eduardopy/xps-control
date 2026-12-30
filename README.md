# XPS Control

Switch power modes, tune CPU boost and refresh rate, and see which apps use your battery from the Windows tray. A single portable executable for Dell laptops, with no installer or extra service.

[**Preview all six screens**](#the-window) · [**Download v0.13.0**](https://github.com/eduardopy/xps-control/releases/download/v0.13.0/XpsControl.exe) · [Release notes and SHA-256](https://github.com/eduardopy/xps-control/releases/tag/v0.13.0)

**Windows 11 x64 · 366 KiB · MIT**. Uses .NET Framework 4.8, included with Windows 11.

> **Experimental and unsigned.** Launch normally or with `--demo` without requesting administrator privileges. Choose **Open as admin** for a task that requires them. Only run builds you trust. The app can change persistent settings. One laptop has been tested so far. This independent project comes without warranty or endorsement from Dell, Intel or Microsoft.

[![XPS Control home screen with simulated readings](docs/assets/preview.png)](#the-window)

## Getting started

- [Browse the screenshots](#the-window) without running anything, or run `.\XpsControl.exe --demo` in PowerShell to explore a simulated laptop.
- For live controls, open `XpsControl.exe`. Note your original settings before you change them. The 80% charge alert is a notification. Fan speed is read-only.
- Under **Settings**, you can turn off **Follow the charger** to stop switching between your last battery and AC modes. **Stay open** keeps the window visible when you click elsewhere.
- **Upgrading from an earlier release?** If you use Start with Windows, turn it off in the old version, exit from the tray, then enable it in the new version. Otherwise Windows can keep launching the older elevated copy.
- To remove, disable automatic modes, Auto refresh rate and **Start with Windows**. Restore your settings on both battery and AC power. Set any software you paused back to **Running**. Right-click the tray icon, choose **Exit** and delete the executable and any startup copy in `C:\Program Files\XPS Control`. Deleting the app alone does not undo changes.

While hidden, the app checks battery and mode once a minute only if the charge alert, Quiet at low battery or mode comparison needs them. Live graphs stay in memory. The app goes online when you request an update check.

## What can I undo?

Go to **Settings → Restore settings → Review** to preview and confirm. From v0.13 onward the app remembers the original Windows power mode, exact CPU boost level, main display refresh rate and settings under **Screen, sleep and lid**. This covers changes made through profiles, shortcuts and automation too. Changes made before upgrading cannot be recovered.

- Review uses the current power plan and display. It skips values that no longer match the app's last change. Check both AC and battery for Windows power modes. Restoring mode controls clears the remembered charger choice for that source.
- Turn off app and low-battery rules if you don't want them to change the settings again. Firmware, software, audio, brightness and other controls outside this list still need manual reversal.
- Preferences and restore records are local to your Windows account. Earlier machine-wide preferences are read until you replace them.

## Administrator tools

The tray, demo and battery history run with the permissions you started with. **Open as admin** opens a separate task window for Dell thermal and charging controls, energy use by app, Wi-Fi band selection, services and machine startup apps, starting at sign-in, or restarting to BIOS. Approve as the same account. Close the window or press Esc to end that session. No privileged background service is installed.

## Tested laptops

The table summarizes earlier hardware checks. The new restore and elevation flows still need testing on an XPS. The screenshots use simulated hardware.

| Laptop | Windows | What works | Not offered by the laptop |
|---|---|---|---|
| XPS 13 DX13260 (2026, Intel Core 5 320, BIOS 1.6.0) | 11, 25H2 and 26H2 | Power modes, CPU boost, refresh rate, display, sleep, presence, touchpad, sound, Intel settings and pausing software | Dell thermal modes, charge limit |

Wi-Fi band, starting with Windows and following the charger have only been tested on a simulated laptop.

The app looks for each feature instead of the model, so other Dell laptops may work, and what is missing is hidden. **Dell thermal modes and charge
limits have not yet run on a laptop that offers them.** AMD, Snapdragon and NVIDIA models are untested, and graphics cards cannot be switched.

Have another model? [Share which controls appear](https://github.com/eduardopy/xps-control/issues/new?template=compatibility.yml) without changing anything, or [report a bug](https://github.com/eduardopy/xps-control/issues/new?template=bug.yml). **Copy a report** in Settings is for local review. It can include startup apps and error details. Keep full reports, service tags and other identifying details private.

## Without Dell's software

The basic controls work without Dell apps. Fan speed needs a compatible Dell diagnostics driver and permission to read it. Otherwise Home shows download speed. Intel display controls depend on the graphics driver.

## The window

Always the same size, with six pages on the left. Hover over a setting, or click its name, for an explanation. Esc closes the window to the tray.

| Page | Screenshots | Controls and readings |
|---|---|---|
| Home | [Light](docs/assets/light-home.png) · [Dark](docs/assets/dark-home.png) | Live readings, mode, CPU boost, refresh rate, brightness, volume, microphone |
| Battery | [Light](docs/assets/light-battery.png) · [Dark](docs/assets/dark-battery.png) | Battery life, overnight drain, charging, screen, sleep and lid, what used the battery, comparing the modes |
| Display | [Light](docs/assets/light-display.png) · [Dark](docs/assets/dark-display.png) | Display profiles, brightness, color, picture, Intel's power saving and game settings |
| Devices | [Light](docs/assets/light-devices.png) · [Dark](docs/assets/dark-devices.png) | Sound, touchpad, Wi-Fi band, presence sensing |
| Apps | [Light](docs/assets/light-apps.png) · [Dark](docs/assets/dark-apps.png) | Dell's and Intel's background software, updates, startup apps, Windows' tips |
| Settings | [Light](docs/assets/light-settings.png) · [Dark](docs/assets/dark-settings.png) | Restore settings, mode editor, automatic modes, startup, keyboard shortcuts, BIOS menu, report |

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
  In the normal tray app, open **Energy use by app** as admin when you want this information.
- **Sleep and overnight drain** shows the latest three completed unplugged sleep or off periods of at least one hour in the last seven days. It compares recorded energy loss with full charge capacity. Records with missing data, inconsistent clocks or implausible readings are skipped. Windows can combine sleep and power-off time. These figures do not establish what woke the laptop.
- **Which mode lasts longest** is off until you turn it on. The app then notes once a minute how much the battery lost in the mode in use, and shows a
  figure after half an hour. Time asleep or plugged in does not count. Only the totals for each mode are kept, in `HKCU\SOFTWARE\XpsControl`.

The battery page keeps energy usage by app local. The separate laptop report can list startup apps.

## Build

Extract the zip, then double-click `build.cmd`. It uses the C# compiler that Windows already includes, so the
source stays within C# 5. With the .NET SDK, `dotnet build -c Release` works too.

To reproduce [v0.13.0](https://github.com/eduardopy/xps-control/tree/v0.13.0), use a clean copy of that tag on Windows with .NET SDK 10.0.303. Other compilers, including the one used by `build.cmd`, can produce different bytes.

```powershell
dotnet build -c Release -p:ContinuousIntegrationBuild=true --artifacts-path ..\xps-build
Get-FileHash ..\xps-build\bin\XpsControl\release\XpsControl.exe -Algorithm SHA256
```

Compare with the [release checksum](https://github.com/eduardopy/xps-control/releases/download/v0.13.0/SHA256SUMS.txt). A matching hash confirms file integrity but does not establish the publisher's identity.

## How it talks to the laptop

- Thermal mode: Dell's SMBIOS call (class 17, select 19) through `root\wmi` `BFn.DoBFn`, or the
  `ThermalManagement` BIOS attribute where the laptop has that instead.
- Charging: BIOS attributes `PrimaryBattChargeCfg`, `CustomChargeStart` and `CustomChargeStop` in
  `root\dcim\sysman\biosattributes`.
- Power mode: `powrprof.dll` overlay calls, which Microsoft does not document.
- CPU boost: `PERFBOOSTMODE` in the active power plan. The old values are kept in `HKCU\SOFTWARE\XpsControl`.
- Refresh rate: Windows' `ChangeDisplaySettingsEx`, on the main screen. The Auto choice is kept in `HKCU\SOFTWARE\XpsControl`.
- Screen power saving: Intel's Graphics Control Library, `ControlLib.dll`, which comes with the graphics driver.
- Automatic brightness: `ADAPTBRIGHT` in the active power plan. Brightness: `WmiMonitorBrightnessMethods` in `root\wmi`.
- Screen color: Windows' `DisplayConfigSetDeviceInfo`, for HDR and automatic color management (Windows 11 24H2 or later).
- Screen, sleep and lid: the active power plan, through `powrprof.dll`. Each power source has its own value.
- Presence: Windows' `HumanPresenceSettings`. Touchpad: `SystemParametersInfo` (Windows 11 24H2 or later).
- Contrast in bright light, frame limit and low latency: the same Intel library as screen power saving.
- Suggestions: Windows' own switches for this user. The old values are kept in `HKCU\SOFTWARE\XpsControl`.
- Fan speed: a read-only call to Dell's diagnostics (`LegacyDiags`).
- Wi-Fi band: the card's own Preferred Band setting, through Windows' `Set-NetAdapterAdvancedProperty`.
- Start with Windows: a copy in `C:\Program Files\XPS Control` and a scheduled task named XPS Control.
- Updates: Dell's public list for the model from `downloads.dell.com`, checked for Dell's signature, and a Windows Update search. Nothing is installed
  and no service tag is sent.
- Battery page: `powercfg /batteryreport` and `powercfg /srumutil`. Their files go to a private temporary folder and are deleted at once.
- New versions of this app: the address that GitHub's "latest release" page leads to. Nothing is downloaded.
- Startup apps: the switches of Windows' own list, under `StartupApproved` and `SystemAppData` in the registry.
- Automatic modes: Windows tells the app which program's window came to the front. Your list is kept in `HKCU\SOFTWARE\XpsControl`.
- BIOS menu: `shutdown /r /fw`. It changes no BIOS setting.
- Dynamic refresh rate: Windows' `SetDisplayConfig` (Windows 11). Sound: Windows' Core Audio.
- Dell's software: four services are stopped and disabled, and the programs they left running are ended. Their old settings are kept in
  `HKLM\SOFTWARE\XpsControl\DellServices`. Intel's graphics apps work the same way, under `IntelServices`.

Interface facts came from the Linux kernel's Dell drivers, Dell's libsmbios token list, Intel's public API header and
the notes in github.com/pinboxltd/xps-helper. No code was copied from any of them.

## License

MIT, see `LICENSE`.
