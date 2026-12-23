# Caja negra — a black box (flight recorder) for your Windows PC

**Why did my PC restart by itself? What was using the GPU at 100 %? What crashed before the blue screen?**
Caja negra ("black box" in Spanish) is a free, open-source Windows service that records what your PC is doing **every second** and, after a crash, BSOD, freeze or unexpected shutdown, gives you a plain summary of the last minutes.

[**⬇ Download the latest release**](../../releases/latest) · Windows 11 x64 (Windows 10 untested) · MIT license · [Documentación en español](LEEME.md)

> Note: the installer messages, the CSV column names and the `resumen.md` report are in Spanish. The data (numbers, process names, event IDs) is the same in any language, and AI assistants read it fine.

## What it records

- **Sensors every second:** GPU temperature, hotspot, load and power (NVIDIA / AMD / Intel), CPU load, RAM, NVMe/SSD temperature and activity, PSU power (Corsair HXi and other USB PSUs). With the optional PawnIO driver: CPU temperature, power, clocks and voltages, motherboard fans and temperatures.
- **Top processes every second** by CPU, **per-process GPU usage** and RAM — see exactly which program maxed out your graphics card.
- **Every program that starts:** path, parent process and **digital signature**. Unsigned programs and programs started from Temp/Downloads are flagged as suspicious (useful against crypto-miners and other malware).
- **Windows events that explain shutdowns:** Kernel-Power 41 (unexpected shutdown), BugCheck / BSOD 1001, EventLog 6008, WHEA hardware errors, display driver resets (TDR 4101), application crashes and hangs, normal shutdowns and restarts (1074).
- **Alerts:** CPU/GPU/disk overheating, RAM full, disk stuck at 100 %, an unsigned program using more than 50 % CPU or GPU for a minute.

## The summary (`resumen.md`)

When the next session starts, it writes a Markdown report of the previous one: **how it ended** (normal shutdown, unexpected power loss, BSOD…), min/avg/max for every sensor, alerts, suspicious programs, top processes and the **last 2 minutes second by second**. It is small and easy to read for a person or to paste into an AI assistant (ChatGPT, Claude, etc.) to diagnose the problem. An `--anonimizar` option hides your username, computer name and paths before sharing.

## Install

1. Download `CajaNegra-X.Y.Z.zip` from [Releases](../../releases/latest) and unzip it.
2. Open PowerShell **as administrator** in that folder: `powershell -ExecutionPolicy Bypass -File .\instalar.ps1`
3. Choose **without PawnIO** (recommended) or **with PawnIO**.

It runs as a Windows service (starts with the PC, no windows, ~150 MB RAM, ~0.2 % CPU). Logs are CSV files in `C:\ProgramData\CajaNegra\sesiones`, kept for 30 days, never sent anywhere. Uninstall with `desinstalar.ps1`.

> ⚠️ **PawnIO** is a signed kernel driver needed for CPU temperature and motherboard sensors. **It may cause problems with anti-cheat games** (Valorant, FACEIT, Easy Anti-Cheat…). The installer warns you before installing it. The "with PawnIO" install path has not been tested end to end yet.

> The executable is not code-signed, so Windows SmartScreen may show "unknown publisher". The full source is here: review it or build it yourself with `dotnet publish src/CajaNegra -c Release`.

## Status

Experimental (0.9): tested on one PC (Ryzen 9 7900X3D, RTX 4070 SUPER, Windows 11). Built with AI assistance (Claude). Not an antivirus. Bug reports and results from other hardware are welcome in [Issues](../../issues).

Built on [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL 2.0). See [TERCEROS.md](TERCEROS.md).

## FAQ

**Why did my PC restart or shut down by itself?** Common causes are overheating, an unstable overclock or undervolt, a failing PSU, a driver crash or a BSOD. Windows only logs "Kernel-Power 41"; Caja negra also shows temperatures, power draw and what was running in the seconds before.

**Which program is using my GPU at 100 %?** Task Manager only shows the present. Caja negra keeps per-process GPU usage for every second, so you can see it after the fact, including programs that hide when you open Task Manager.

**Can it detect a crypto-miner or malware?** It flags unsigned programs, programs started from unusual folders and unsigned programs using lots of CPU or GPU. It is a diagnostic aid, not an antivirus.
