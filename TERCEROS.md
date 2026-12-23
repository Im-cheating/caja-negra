# Componentes de terceros

`CajaNegra.exe` es un ejecutable autocontenido: lleva dentro el runtime de .NET y estas bibliotecas, cada una con su licencia.

| Componente | Licencia | Código |
| --- | --- | --- |
| LibreHardwareMonitorLib 0.9.6 | MPL 2.0 | https://github.com/LibreHardwareMonitor/LibreHardwareMonitor |
| HidSharp (dependencia de LibreHardwareMonitorLib) | Apache 2.0 | https://www.zer7.com/software/hidsharp |
| .NET 8 y Microsoft.Extensions.* (Hosting, WindowsServices) | MIT | https://github.com/dotnet/runtime |
| System.Diagnostics.PerformanceCounter, System.Diagnostics.EventLog, System.Management | MIT | https://github.com/dotnet/runtime |

LibreHardwareMonitorLib se usa sin modificar; su código fuente está en el enlace de arriba, como pide la MPL 2.0.

**PawnIO** (opcional) no va incluido: si lo eliges, el instalador lo descarga de https://github.com/namazso/PawnIO.Setup/releases (versión 2.2.0, huella y firma comprobadas). Tiene su propia licencia.
