# XPS Control 0.2.0

A small tray app for Dell laptops: Windows power mode, CPU boost, live readings, pausing Dell's background
software, and Dell thermal modes and charge limits on laptops that offer them.
One exe under 100 KB. It uses .NET Framework 4.8, which Windows 11 already includes. No service, no updater,
no network access, and no polling while the window is hidden.

**Status:** 0.1.2 ran its report on an XPS 13 DX13260. What is new in 0.2.0 was tested only with a simulated
laptop.

- `XpsControl.exe` asks for administrator rights, because Dell's firmware refuses changes without them.
- `XpsControl.exe --demo` shows the window with a pretend laptop and changes nothing.
- **Copy report** copies what this laptop supports. It only reads, and leaves out serial numbers.

Starting the app only reads. Every change is read back from the laptop, and a refusal is shown.
Settings stay after you close or delete the app. Before deleting it, turn CPU boost on and set Dell's software to Running.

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
- Dell's software: four services are stopped and disabled. Their old settings are kept in `HKLM\SOFTWARE\XpsControl\DellServices`.

Interface facts came from the Linux kernel's Dell drivers and the notes in github.com/pinboxltd/xps-helper.
No code was copied from either.
