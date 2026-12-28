# XPS Control 0.4.0

A small tray app for Dell laptops that puts the useful controls in one window: one-click Quiet, Balanced and Turbo
modes, a mode for battery and one for plugged in, CPU boost and speed limit, refresh rate, screen color and power
saving, Wi-Fi band, an 80% charge alert, live readings and pausing Dell's background software. Dell thermal modes and charge limits appear on laptops that offer them.
One exe of about 130 KB. It uses .NET Framework 4.8, which Windows 11 already includes. No service, no updater,
no network access, and no polling while the window is hidden.

**Status:** the readings were checked on an XPS 13 DX13260. The buttons that change something were tested only with a
simulated laptop.

- `XpsControl.exe` asks for administrator rights, because Dell's firmware refuses its calls without them.
- `XpsControl.exe --demo` shows the window with a pretend laptop and changes nothing.
- **Copy report** copies what this laptop supports. It only reads, and leaves out serial numbers.

Starting the app only reads, unless you turned on Auto refresh rate or chose a mode for battery or plugged in. Those
follow the charger while the app runs.
Every change is read back from the laptop, and a refusal is shown. Settings stay after you close or delete the app.
Before deleting it, choose Balanced, set Dell's software to Running and turn Start with Windows off. Then delete
`C:\Program Files\XPS Control` as well.

## Modes

| Mode | Windows power mode | CPU boost | CPU speed limit | Refresh rate |
|---|---|---|---|---|
| Quiet | Efficiency | Off | 2 GHz | 60 Hz |
| Balanced | Balanced | On | None | Left as it is |
| Turbo | Performance | On | None | Highest |

With Auto refresh rate on, the modes leave the refresh rate alone.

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
- CPU speed limit and automatic brightness: `PROCFREQMAX` and `ADAPTBRIGHT` in the active power plan.
- Screen color: Windows' `DisplayConfigSetDeviceInfo`, for HDR and automatic color management (Windows 11 24H2 or later).
- Wi-Fi band: the card's own Preferred Band setting, through Windows' `Set-NetAdapterAdvancedProperty`.
- Start with Windows: a copy in `C:\Program Files\XPS Control` and a scheduled task named XPS Control.
- BIOS menu: `shutdown /r /fw`. It changes no BIOS setting.
- Dell's software: four services are stopped and disabled. Their old settings are kept in `HKLM\SOFTWARE\XpsControl\DellServices`.

Interface facts came from the Linux kernel's Dell drivers, Dell's libsmbios token list, Intel's public API header and
the notes in github.com/pinboxltd/xps-helper. No code was copied from any of them.
