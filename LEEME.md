# Caja negra del PC

**¿Por qué se reinició o se apagó solo mi PC? ¿Qué programa puso la gráfica al 100 %? ¿Qué pasó antes del pantallazo azul?** La Caja negra lo graba todo para que puedas saberlo. Gratis y de código abierto.

[**⬇ Descargar la última versión**](../../releases/latest) · [English](README.md)

Un registrador para Windows que guarda **cada segundo** qué hace tu PC: temperaturas, uso de la gráfica, la CPU, la RAM y los discos, consumo, qué programas gastan más y cuáles se abren, y los eventos importantes de Windows (apagados, pantallazos azules, errores de hardware, cuelgues).

Si el PC se reinicia solo, se apaga, se cuelga o algo se pone al 100 % sin motivo, al volver a encenderlo tienes un **`resumen.md`** con cómo terminó la sesión, los máximos de cada componente, las alertas y los últimos 2 minutos segundo a segundo. Está pensado para leerlo tú o pegárselo a una IA.

> **Estado: experimental.** Reconoce CPU Intel y AMD, gráficas NVIDIA, AMD e Intel (también integradas y portátiles con dos gráficas), discos SSD, NVMe y HDD, y baterías. Pero solo se ha probado en un PC real (Ryzen 9 7900X3D, RTX 4070 SUPER, Windows 11): el resto se ha probado con datos simulados. Si lo usas en otro equipo, [cuéntanos cómo fue](../../issues). Está hecho con ayuda de IA (Claude). No es un antivirus.

**Requisitos:** Windows 10 1809 o posterior (probado solo en Windows 11), de 64 bits. En Windows ARM64 funciona emulado y sin PawnIO, sin probar.

## Instalación

1. Descarga `CajaNegra-X.Y.Z.zip` de [Releases](../../releases) y descomprímelo.
2. Abre PowerShell **como administrador** en esa carpeta y ejecuta:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\instalar.ps1
   ```
3. Elige **sin PawnIO** (recomendado) o **con PawnIO** (ver abajo). Para no tener que responder: `-SinPawnIO`, o `-ConPawnIO` si ya aceptas el riesgo. Al actualizar se conservan lo que elegiste y tu configuración.

El instalador y los informes salen en el idioma de Windows (español o inglés). Para elegirlo: `-Idioma es` o `-Idioma en`. Los detalles que se grabaron en un idioma (textos de eventos y alertas) siguen en ese idioma aunque luego cambies el del informe.

Se instala como servicio de Windows: arranca solo con el PC, no abre ventanas, usa unos 150 MB de RAM y muy poca CPU. El programa queda en `C:\Program Files\CajaNegra` y los registros en `C:\ProgramData\CajaNegra\sesiones`. Se borran solos a los 30 días o cuando pasan de 2 GB (primero los más antiguos), y la grabación se pausa si al disco le queda menos de 1 GB libre. En portátiles con batería se graba cada 5 segundos para gastar menos.

**Aviso de Windows:** el programa no tiene firma digital, así que SmartScreen puede mostrar "editor desconocido". El código está aquí para que lo revises o lo compiles tú mismo.

### ¿Con o sin PawnIO?

[PawnIO](https://github.com/namazso/PawnIO.Setup) es un controlador firmado que permite leer la CPU y la placa a bajo nivel.

| | Sin PawnIO | Con PawnIO |
| --- | --- | --- |
| Gráfica (temperatura, uso, consumo), RAM, discos, fuente*, procesos, eventos, programas que se abren | ✅ | ✅ |
| Carga de la CPU | ✅ | ✅ |
| Temperatura, consumo, frecuencia y voltaje de la CPU | ❌ | ✅ |
| Ventiladores y temperaturas de la placa | ❌ | ✅ |

\* Solo fuentes con lectura por USB, como las Corsair HXi.

⚠️ **PawnIO se ejecuta en el kernel. Si juegas a juegos con antitrampas (por ejemplo, Valorant), puede dar problemas:** que el juego no abra, que te expulse o incluso una sanción. FACEIT llegó a bloquearlo; su autor dice que se resolvió en la versión 2.1.0 ([caso en GitHub](https://github.com/namazso/PawnIO.Setup/issues/1)). No sabemos cómo lo trata cada juego. El instalador te avisa antes de instalarlo, lo descarga de su página oficial y comprueba su huella y su firma.

## Qué guarda cada sesión

Una carpeta por cada vez que arranca el PC (`yyyy-MM-dd_HHmmss`). También empieza una sesión nueva al volver de suspensión, de hibernación o del "inicio rápido" de Windows, y cada 24 horas si el PC no se apaga nunca:

| Archivo | Qué tiene |
| --- | --- |
| `sesion.txt` | Hardware detectado, versión, si hay PawnIO, inicio y fin. |
| `sensores.csv` | Una fila por segundo con todos los sensores. |
| `procesos.csv` | Una fila por segundo con los 5 procesos que más CPU, GPU y RAM usan. |
| `mapa_sensores.csv` | De qué hardware sale cada columna. |
| `eventos.csv` | Eventos de Windows, programas que arrancan (ruta, proceso padre, firma) y alertas. |
| `resumen.md` | Se crea cuando empieza la sesión siguiente (si la anterior terminó de golpe, unos 5 minutos después, para dar tiempo a Windows a anotar el pantallazo azul). Dice cómo terminó: apagado normal, suspensión, hibernación, inicio rápido, apagado inesperado, botón de encendido mantenido, pantallazo azul (con su código) o un hueco sin explicación, que puede ser un cuelgue. Solo dice "suspensión" si Windows lo anotó. |

**Privacidad:** los registros se quedan en tu PC y no se envían a ningún sitio (el programa no se conecta a internet). **No graba** teclas, pantallas, títulos de ventanas, líneas de comandos, el contenido de tus archivos ni tu tráfico de red. Sí incluyen los nombres y rutas de los programas que usas, y **cualquier usuario de este PC puede leerlos** (solo los administradores pueden cambiarlos). El `resumen.md` que se crea solo **no es anónimo**: antes de compartirlo, genera uno anonimizado (oculta tu usuario, tu equipo y tus rutas). En PowerShell **como administrador**:

```powershell
& "C:\Program Files\CajaNegra\CajaNegra.exe" resumen "C:\ProgramData\CajaNegra\sesiones\<carpeta>" --anonimizar
```

## Alertas

Se anotan en `eventos.csv` y salen en el resumen. Los límites de temperatura se ajustan solos a la marca, un poco por debajo de donde cada fabricante empieza a frenar el chip:

| Componente | Límite |
| --- | --- |
| CPU | 85 °C en Ryzen X3D, 95 °C en el resto de AMD e Intel (necesita PawnIO) |
| Gráfica (núcleo) | 83 °C NVIDIA, 95 °C AMD, 90 °C Intel |
| Gráfica (punto caliente) | 95 °C NVIDIA, 105 °C AMD, 100 °C Intel |
| Memoria de la gráfica | 100 °C |
| Discos | 70 °C SSD y NVMe, 55 °C HDD |

Además: RAM por encima del 90 %, disco al 100 % más de 10 s, y un programa **sin firma digital** que use más del 50 % de la CPU o la GPU durante un minuto.

**Programas que se abren:** cada programa se anota con su ruta, su proceso padre y su firma la primera vez que se abre en la sesión, y al cerrarla se apunta cuántas veces arrancó. Los que no tienen una firma digital válida se marcan; los firmados que arrancan desde Temp, Descargas o Acceso público solo se señalan. **Sin firma no quiere decir malicioso:** muchos juegos, mods y herramientas pequeñas no la llevan, así que pueden salir marcados y, si usan mucho la gráfica, dar una alerta. Los archivos de Windows firmados "por catálogo" se comprueban en los catálogos del sistema.

También se anotan, entre otros: pantallazos azules, errores de hardware (WHEA), reinicios y errores del driver de la gráfica, errores y bloques defectuosos de los discos, la CPU frenada por el firmware y la memoria casi agotada. Si un evento se repite mucho, se agrupa una vez por minuto.

Los límites se cambian en `C:\Program Files\CajaNegra\appsettings.json` (sección `Alertas`; `0` es automático); luego reinicia el servicio.

## Desinstalar

```powershell
powershell -ExecutionPolicy Bypass -File .\desinstalar.ps1
```

Quita el servicio y `C:\Program Files\CajaNegra` (también admite `-Idioma es|en`). Si la Caja negra instaló PawnIO, pregunta si quitarlo también. **Los registros se conservan** en `C:\ProgramData\CajaNegra`: bórralos a mano si no los quieres.

## Limitaciones

- En un corte de luz se pueden perder los últimos 1 o 2 segundos.
- Si un programa se cierra en milisegundos, a veces no se puede leer su ruta: se anota aparte como "sin datos" o "deducido".
- La grabación empieza unos 5 segundos después de que arranque el servicio. Si el servicio se cierra de golpe, se pierden los segundos hasta que Windows lo vuelve a abrir.
- La memoria de la gráfica en uso es la que informa el driver, y puede incluir memoria reservada (en NVIDIA sale unos cientos de MB por encima de `nvidia-smi`).
- El malware avanzado puede esconderse de cualquier programa de este tipo.

## Compilar

Con el SDK de .NET 8: `dotnet publish src/CajaNegra -c Release -o publicar` (genera un único `CajaNegra.exe` autocontenido para Windows x64).

## Licencia

MIT (ver [LICENSE](LICENSE)). Usa LibreHardwareMonitorLib (MPL 2.0) y otras bibliotecas: ver [TERCEROS.md](TERCEROS.md).
