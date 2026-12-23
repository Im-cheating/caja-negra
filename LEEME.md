# Caja negra del PC

**¿Por qué se reinició o se apagó solo mi PC? ¿Qué programa puso la gráfica al 100 %? ¿Qué pasó antes del pantallazo azul?** La Caja negra lo graba todo para que puedas saberlo. Gratis y de código abierto.

[**⬇ Descargar la última versión**](../../releases/latest) · [English](README.md)

Un registrador para Windows que guarda **cada segundo** qué hace tu PC: temperaturas, uso de la gráfica, la CPU, la RAM y los discos, consumo, qué programas gastan más y cuáles se abren, y los eventos importantes de Windows (apagados, pantallazos azules, errores de hardware, cuelgues).

Si el PC se reinicia solo, se apaga, se cuelga o algo se pone al 100 % sin motivo, al volver a encenderlo tienes un **`resumen.md`** con cómo terminó la sesión, los máximos de cada componente, las alertas y los últimos 2 minutos segundo a segundo. Está pensado para leerlo tú o pegárselo a una IA.

> **Estado: experimental.** Solo se ha probado en un PC (Ryzen 9 7900X3D, RTX 4070 SUPER, Windows 11). Está hecho con ayuda de IA (Claude). No es un antivirus.

## Instalación

1. Descarga `CajaNegra-X.Y.zip` de [Releases](../../releases) y descomprímelo.
2. Abre PowerShell **como administrador** en esa carpeta y ejecuta:
   ```powershell
   powershell -ExecutionPolicy Bypass -File .\instalar.ps1
   ```
3. Elige **sin PawnIO** (recomendado) o **con PawnIO** (ver abajo). Para no tener que responder: `-SinPawnIO`, o `-ConPawnIO` si ya aceptas el riesgo. Al actualizar se conserva lo que elegiste.

Se instala como servicio de Windows: arranca solo con el PC, no abre ventanas, usa unos 150 MB de RAM y muy poca CPU. El programa queda en `C:\Program Files\CajaNegra` y los registros en `C:\ProgramData\CajaNegra\sesiones` (se borran solos a los 30 días).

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

Una carpeta por cada vez que arranca el PC (`yyyy-MM-dd_HHmmss`):

| Archivo | Qué tiene |
| --- | --- |
| `sesion.txt` | Hardware detectado, versión, si hay PawnIO, inicio y fin. |
| `sensores.csv` | Una fila por segundo con todos los sensores. |
| `procesos.csv` | Una fila por segundo con los 5 procesos que más CPU, GPU y RAM usan. |
| `mapa_sensores.csv` | De qué hardware sale cada columna. |
| `eventos.csv` | Eventos de Windows, programas que arrancan (ruta, proceso padre, firma) y alertas. |
| `resumen.md` | Se crea cuando empieza la sesión siguiente (al encender el PC o al reiniciar el servicio). |

**Privacidad:** los registros se quedan en tu PC y no se envían a ningún sitio. Incluyen los nombres y rutas de los programas que usas: antes de compartir un resumen, genéralo anonimizado (oculta tu usuario, tu equipo y tus rutas). En PowerShell **como administrador**:

```powershell
& "C:\Program Files\CajaNegra\CajaNegra.exe" resumen "C:\ProgramData\CajaNegra\sesiones\<carpeta>" --anonimizar
```

## Alertas

Se anotan en `eventos.csv` y salen en el resumen: CPU a más de 85 °C, GPU a más de 83 °C (punto caliente 95 °C), discos a más de 70 °C, RAM por encima del 90 %, disco al 100 % más de 10 s, y un programa **sin firma digital** que use más del 50 % de la CPU o la GPU durante un minuto. Los programas sin firma o que arrancan desde carpetas raras (Temp, Descargas…) se marcan como sospechosos.

Los límites se cambian en `C:\Program Files\CajaNegra\appsettings.json` (sección `Alertas`); luego reinicia el servicio. Ajústalos a tu hardware: un Ryzen X3D se frena hacia 89 °C, un Intel moderno hacia 100 °C.

## Desinstalar

```powershell
powershell -ExecutionPolicy Bypass -File .\desinstalar.ps1
```

Quita el servicio y `C:\Program Files\CajaNegra`. Si la Caja negra instaló PawnIO, pregunta si quitarlo también. **Los registros se conservan** en `C:\ProgramData\CajaNegra`: bórralos a mano si no los quieres.

## Limitaciones

- En un corte de luz se pueden perder los últimos 1 o 2 segundos.
- Si un programa se cierra en milisegundos, a veces no se puede leer su ruta: se anota aparte como "sin datos" o "deducido".
- Los archivos de Windows firmados "por catálogo" dentro de `C:\Windows` se dan por buenos sin comprobar el catálogo.
- El malware avanzado puede esconderse de cualquier programa de este tipo.

## Compilar

Con el SDK de .NET 8: `dotnet publish src/CajaNegra -c Release -o publicar` (genera un único `CajaNegra.exe` autocontenido para Windows x64).

## Licencia

MIT (ver [LICENSE](LICENSE)). Usa LibreHardwareMonitorLib (MPL 2.0) y otras bibliotecas: ver [TERCEROS.md](TERCEROS.md).
