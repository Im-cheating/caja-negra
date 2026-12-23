# Caja negra del PC (PC black box)

A Windows service that records, every second, your PC's sensors (GPU, CPU load, RAM, disks, PSU), the top processes by CPU/GPU/RAM, which programs start (path, parent, digital signature) and key Windows events (unexpected shutdowns, BSODs, WHEA hardware errors, hangs). When the next session starts (next boot or service restart) it writes a `resumen.md` summary of how the previous session ended, easy to read or paste into an AI.

Optional [PawnIO](https://github.com/namazso/PawnIO.Setup) driver adds CPU temperature/power and motherboard sensors. **Warning:** PawnIO is a kernel driver and may cause problems with anti-cheat games.

Experimental, tested on one PC, built with AI help (Claude). Documentation is in Spanish: see [LEEME.md](LEEME.md). License: MIT.
