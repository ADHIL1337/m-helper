# M-Helper

Control tool for the **MSI GL65 Leopard 9SDK**, forked from [G-Helper](https://github.com/seerge/g-helper) by seerge.

M-Helper is an unofficial, modified version. It is not affiliated with MSI, ASUS or the G-Helper project. Please report M-Helper problems here, not to G-Helper.

## Added for MSI

- CPU power limits (PL1 / PL2) and CPU / iGPU undervolt in the Fans + Power window
- CPU and GPU fan curves, and Cooler Boost
- Fan speed (RPM) in the main window
- Battery charge limit
- SteelSeries per-key RGB keyboard (USB `1038:1122`): single colour, per-key colours, SteelSeries effects, off

## Tested hardware

| Item | Value |
|---|---|
| Laptop | MSI GL65 Leopard 9SDK |
| CPU / GPU | i7-9750H / GTX 1660 Ti |
| EC firmware | 16U7EMS1 |

Fan curves require EC firmware starting with `16U7EMS`. Battery limit also accepts `16U5EMS1` (untested). Other models are not supported.

## Requirements

- Windows 10 or 11, x64
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- [PawnIO](https://pawnio.eu) driver
- Run as administrator for hardware control

## Warning

This writes to the embedded controller and CPU registers. Wrong values can cause crashes, overheating or hardware damage. No warranty. Use at your own risk.

**Undervolting:** Windows Virtualization-Based Security (VBS / Memory Integrity) blocks it. Turning VBS off lowers Windows security. All other features are independent of undervolting, so leave VBS on if you do not need it.

Do not run M-Helper together with other fan, EC or tuning tools (MSI Center, Dragon Center, ThrottleStop, G-Helper).

## Build

Needs the .NET 10 SDK.

```
dotnet publish app/GHelper.sln -c Release --runtime win-x64 -p:PublishSingleFile=true -p:DebugType=none --no-self-contained
```

Output: `app/bin/x64/Release/net10.0-windows/publish/MHelper.exe`

Internal namespaces and project file names still say `GHelper`, to keep merging from upstream simple.

## Changes from G-Helper

Forked from G-Helper 0.295 and modified in December 2026: MSI support listed above, renamed to M-Helper, separate settings folder (`%AppData%\MHelper`), upstream update checks disabled.

## Credits

- [G-Helper](https://github.com/seerge/g-helper): the application this is built on
- [MControlCenter](https://github.com/dmitry-s93/MControlCenter) and [msi-ec](https://github.com/BeardOverflow/msi-ec): MSI EC register information
- [msi-perkeyrgb](https://github.com/Askannz/msi-perkeyrgb): keyboard packet format (MIT)
- [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules): signed `.bin` modules in `app/Pawn`, under their own licence

## Licence

GPL-3.0, same as G-Helper. See [LICENSE](LICENSE).
