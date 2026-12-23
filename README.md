# Caja negra — a black box (flight recorder) for your Windows PC

**Why did my PC restart by itself? What was using the GPU at 100 %? What crashed before the blue screen?**
Caja negra ("black box" in Spanish) is a free, open-source Windows service that records what your PC is doing **every second** and, after a crash, BSOD, freeze or unexpected shutdown, gives you a plain summary of the last minutes.

[**⬇ Download the latest release**](../../releases/latest) · Windows 10 1809+ / 11, x64 (tested on Windows 11 only) · MIT license · [Documentación en español](LEEME.md)

> **English and Spanish.** The installer and the `resumen.md` report follow your Windows language; choose with `-Idioma en` or `-Idioma es`. CSV column names are the same in both languages (sensor names from LibreHardwareMonitor). Details recorded while the program ran in one language (event and alert texts) stay in that language in later reports.

## What it records

- **Sensors every second:** GPU temperature, hotspot, memory temperature, load and power (NVIDIA / AMD / Intel, dedicated or integrated, laptops with two GPUs), CPU load, RAM, NVMe/SSD/HDD temperature and activity, laptop battery, PSU power (Corsair HXi and other USB PSUs). With the optional PawnIO driver: CPU temperature, power, clocks and voltages (Intel P-cores and E-cores, AMD), motherboard fans and temperatures.
- **Top processes every second** by CPU, **per-process GPU usage** and RAM — see exactly which program maxed out your graphics card.
- **Programs that start:** path, parent process and **digital signature**, detailed the first time each program starts in a session, with a start count when the session closes. Programs without a valid signature are flagged; signed programs started from Temp/Downloads are only noted. Catalog-signed Windows files are verified against the system catalogs. *Unsigned is not the same as malicious*: many games, mods and small tools are unsigned, so they may be flagged and trigger a GPU alert.
- **Windows events that explain shutdowns:** Kernel-Power 41 (with the BSOD stop code and power-button detection), BugCheck / BSOD 1001, EventLog 6008, WHEA hardware errors, display driver resets (TDR 4101) and NVIDIA driver errors, disk and NVMe controller errors, bad blocks, NTFS corruption, crash dumps, CPU firmware throttling, low virtual memory, application crashes and hangs, normal shutdowns and restarts (1074). Repeated events are grouped once per minute.
- **Alerts:** CPU/GPU/disk overheating with **automatic limits per brand** (e.g. Ryzen X3D 85 °C, other CPUs 95 °C — CPU temperature needs PawnIO; NVIDIA GPU 83 °C, AMD 95 °C, Intel 90 °C; HDD 55 °C, SSD 70 °C), RAM full, disk stuck at 100 %, an unsigned program using more than 50 % CPU or GPU for a minute.

## The summary (`resumen.md`)

When the next session starts, it writes a Markdown report of the previous one: **how it ended** (normal shutdown, sleep, hibernation or Fast Startup only when Windows logged it, unexpected power loss, power button held, BSOD with its stop code, or an unexplained gap that may be a freeze), min/avg/max for every sensor, alerts, suspicious programs, top processes and the **last 2 minutes second by second**. It is small and easy to read for a person or to paste into an AI assistant (ChatGPT, Claude, etc.) to diagnose the problem. An `--anonimizar` option hides your username, computer name and paths before sharing.

### Example

An excerpt of a real report (anonymized with `--anonimizar`; this PC runs Windows in Spanish, so the report is in Spanish — in English it reads "How it ended", "Normal shutdown or restart"…). The full report also lists alerts, programs without a valid signature, top processes and the context of each alert.

```markdown
# Informe de la Caja negra: sesión 2026-12-23_132330
Caja negra del PC, versión 0.10.4
CPU: AMD Ryzen 9 7900X3D · GPU: NVIDIA GeForce RTX 4070 SUPER
Sensores registrados: 47 · Duración: 5 min 16 s

## Cómo terminó
**Apagado o reinicio normal**, solicitado así: El proceso …\StartMenuExperienceHost.exe (<equipo>) inició el Reinicio del equipo <equipo> en nombre del usuario <equipo>\<usuario>…
- 13:28:43 · Apagado o reinicio solicitado
- 13:28:46 · Apagado limpio (registro detenido)
- 13:28:48 · Windows se apagó
- 13:29:30 · Windows arrancó
- 13:29:30 · Tipo de arranque · BootType=0 (arranque en frío)

## Sensores: mínimo, promedio y máximo
| Sensor | Mín | Prom | Máx |
| --- | --- | --- | --- |
| CPU · CPU Total [%] | 0.1 | 2.8 | 37.2 |
| RAM · Memory [%] | 14.9 | 38.3 | 45.5 |
| GPU2 · GPU Core [°C] | 56 | 56.7 | 59 |
| GPU2 · GPU Hot Spot [°C] | 66.9 | 68.1 | 69.5 |
| GPU2 · GPU Package [W] | 11.6 | 12.9 | 37.2 |
| PSU · Total watts [W] | 94 | 103.2 | 184 |
| Disk0 C: · Temperature [°C] | 56 | 56 | 57 |

## Últimos 2 minutos antes del final
| Hora | CPU % | GPU °C | GPU % | GPU W | RAM % | Disco °C |
| --- | --- | --- | --- | --- | --- | --- |
| 13:28:43 | 14.5 | 56 | 31 | 12.9 | 45.5 | 61 |
| 13:28:44 | 30.7 | 58 | 3 | 25.7 | 21.2 | 61 |
| 13:28:45 | 9.6 | 58 | 3 | 35.8 | 16.2 | 61 |
| 13:28:46 | 3.8 | 57 | 6 | 33.8 | 14.9 | 61 |
```

## Install

1. Download `CajaNegra-X.Y.Z.zip` from [Releases](../../releases/latest) and unzip it.
2. Open PowerShell **as administrator** in that folder: `powershell -ExecutionPolicy Bypass -File .\instalar.ps1`
3. Choose **without PawnIO** (recommended) or **with PawnIO**.

It runs as a Windows service (starts with the PC, no windows, ~150 MB RAM, ~0.2 % CPU). Logs are CSV files in `C:\ProgramData\CajaNegra\sesiones`, kept for 30 days or up to 2 GB (oldest first), paused if the disk has less than 1 GB free, never sent anywhere (the program makes no network connections). It does **not** record keystrokes, screenshots, window titles, command lines, file contents or network traffic. **Any user of the PC can read the logs** (only administrators can change them), and the automatic `resumen.md` is not anonymized: use `--anonimizar` before sharing. On battery it samples every 5 s. Updating keeps your settings. Uninstall with `desinstalar.ps1`.

> ⚠️ **PawnIO** is a signed kernel driver needed for CPU temperature and motherboard sensors. **It may cause problems with anti-cheat games** (Valorant, FACEIT, Easy Anti-Cheat…). The installer warns you before installing it. The "with PawnIO" install path has not been tested end to end yet.

> The executable is not code-signed, so Windows SmartScreen may show "unknown publisher". The full source is here: review it or build it yourself with `dotnet publish src/CajaNegra -c Release`.

## Status

Experimental (0.10): tested on one real PC (Ryzen 9 7900X3D, RTX 4070 SUPER, Windows 11). Intel CPUs, integrated and laptop GPUs, HDDs and batteries are supported but so far only tested with simulated data. On Windows ARM64 it runs under x64 emulation without PawnIO (untested). Built with AI assistance (Claude). Not an antivirus. Bug reports and results from other hardware are welcome in [Issues](../../issues).

Built on [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (MPL 2.0). See [TERCEROS.md](TERCEROS.md).

## FAQ

**Why did my PC restart or shut down by itself?** Common causes are overheating, an unstable overclock or undervolt, a failing PSU, a driver crash or a BSOD. Windows only logs "Kernel-Power 41"; Caja negra also shows temperatures, power draw and what was running in the seconds before.

**Which program is using my GPU at 100 %?** Task Manager only shows the present. Caja negra keeps per-process GPU usage for every second, so you can see it after the fact, including programs that hide when you open Task Manager.

**Why is a Microsoft Store app shown as unsigned?** Store apps (in `C:\Program Files\WindowsApps`) are signed as a package, not inside each `.exe`, and Caja negra does not check package signatures yet. The same can happen with some Store games.

**Can it detect a crypto-miner or malware?** It flags unsigned programs, programs started from unusual folders and unsigned programs using lots of CPU or GPU. It is a diagnostic aid, not an antivirus.
