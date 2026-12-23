global using Microsoft.Extensions.Logging;
using System.Text;
using CajaNegra;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

// Pruebas sin dependencias: cada Prueba(...) imprime OK o FALLA, y el programa termina con 1 si alguna falla.
int fallos = 0;
void Prueba(string nombre, bool ok) { Console.WriteLine((ok ? "OK    " : "FALLA ") + nombre); if (!ok) fallos++; }

var raiz = Path.Combine(Path.GetTempPath(), "cajanegra-pruebas-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(raiz);
try
{
    // ---- 1. Planificador: el reloj es monótono (TickCount64), así que un cambio de hora no mueve nada ----
    var op = new Opciones { IntervaloMs = 1000, IntervaloBateriaMs = 5000, HuecoNuevaSesionSegundos = 60, HorasMaxSesion = 24 };
    long t0 = 1_000_000;
    Prueba("Planificador: 1 s después toca muestra", Planificador.Decidir(t0 + 1000, t0, t0, false, op) == Planificador.Paso.Muestra);
    // Cambio de hora de primavera u otoño: la hora local salta ±1 h, pero el reloj monótono solo avanza 1 s.
    Prueba("Planificador: cambio de hora (+1 s monótono) no es un hueco", Planificador.Decidir(t0 + 1000, t0, t0 - 3_600_000, false, op) == Planificador.Paso.Muestra);
    Prueba("Planificador: con batería y 1 s, se salta", Planificador.Decidir(t0 + 1000, t0, t0, true, op) == Planificador.Paso.Saltar);
    Prueba("Planificador: con batería y 5 s, muestra", Planificador.Decidir(t0 + 5000, t0, t0, true, op) == Planificador.Paso.Muestra);
    Prueba("Planificador: 61 s sin tics (suspensión) es hueco", Planificador.Decidir(t0 + 61_000, t0, t0, false, op) == Planificador.Paso.Hueco);
    Prueba("Planificador: 24 h + 1 s de sesión rota", Planificador.Decidir(t0 + 86_401_000, t0 + 86_400_000, t0, false, op) == Planificador.Paso.Rotar);
    Prueba("Planificador: HorasMaxSesion = 0 no rota nunca", Planificador.Decidir(t0 + 900_000_000, t0 + 899_999_000, t0, false, new Opciones { HorasMaxSesion = 0, HuecoNuevaSesionSegundos = 60 }) == Planificador.Paso.Muestra);

    // ---- 2. Ventana de eventos de cierre ----
    var sig = new DateTime(2026, 12, 23, 10, 0, 0);
    var ahora = sig.AddHours(2);
    Prueba("Ventana: sesión sin cerrar (apagón) mira 15 min tras el arranque", Resumen.VentanaHasta(null, sig, ahora) == sig.AddMinutes(15));
    foreach (var clave in new[] { "ordenado", "hueco", "rotacion", "error" })
        Prueba($"Ventana: [{clave}] se corta al inicio de la siguiente", Resumen.VentanaHasta(clave, sig, ahora) == sig);
    Prueba("Ventana: sin sesión siguiente, hasta ahora", Resumen.VentanaHasta(null, null, ahora) == ahora);
    Prueba("Ventana: nunca en el futuro", Resumen.VentanaHasta(null, sig, sig.AddMinutes(5)) == sig.AddMinutes(5));

    // ---- 3. Carpetas de sesión: solo se tocan las propias ----
    var ajena = Path.Combine(raiz, "Fotos");
    Directory.CreateDirectory(ajena);
    File.WriteAllText(Path.Combine(ajena, "sesion.txt"), "no es mía");
    var sinTxt = Path.Combine(raiz, "2020-01-01_000000");
    Directory.CreateDirectory(sinTxt);
    var vieja = Path.Combine(raiz, "2020-01-02_000000");
    Directory.CreateDirectory(vieja);
    File.WriteAllText(Path.Combine(vieja, "sesion.txt"), "Inicio: 2020-01-02 00:00:00\n");
    Prueba("Sesión: carpeta con otro nombre no cuenta", !Sesion.EsCarpetaSesion(ajena, out _));
    Prueba("Sesión: carpeta sin sesion.txt no cuenta", !Sesion.EsCarpetaSesion(sinTxt, out _));
    Prueba("Resumen: no escribe en carpetas ajenas", Resumen.GenerarSiFalta(ajena, false) is null && !File.Exists(Path.Combine(ajena, "resumen.md")));
    var s = new Sesion(Options.Create(new Opciones { CarpetaSalida = raiz, DiasRetencion = 30, MaxMB = 2048 }), NullLogger<Sesion>.Instance);
    Prueba("Limpieza: borra la sesión de hace más de 30 días", !Directory.Exists(vieja));
    Prueba("Limpieza: no borra carpetas ajenas", Directory.Exists(ajena) && Directory.Exists(sinTxt));
    Prueba("Sesión: crea su carpeta", Directory.Exists(s.Carpeta) && Sesion.EsCarpetaSesion(s.Carpeta, out _) == false /* aún sin sesion.txt */);
    // Si la carpeta de salida no se puede crear (aquí es un archivo), Nueva() lanza: el registrador lo captura y reintenta.
    var archivo = Path.Combine(raiz, "soy-un-archivo");
    File.WriteAllText(archivo, "");
    bool lanzo = false;
    try { new Sesion(Options.Create(new Opciones { CarpetaSalida = archivo }), NullLogger<Sesion>.Instance); } catch (IOException) { lanzo = true; }
    Prueba("Sesión: con la carpeta de salida imposible, Nueva() lanza IOException (el registrador la captura)", lanzo);

    // ---- 4. Informe: gráfica principal, idioma, cómo terminó ----
    string CrearSesion(string nombre, string fin, string[] cab, Func<int, string[]> fila, int n)
    {
        var d = Path.Combine(raiz, nombre);
        Directory.CreateDirectory(d);
        var t = DateTime.ParseExact(nombre, Sesion.FormatoCarpeta, null);
        File.WriteAllText(Path.Combine(d, "sesion.txt"), $"Caja negra del PC, versión 0.10.0\nInicio: {t:yyyy-MM-dd HH:mm:ss}\nPawnIO: no\n{fin}");
        var sb = new StringBuilder("hora," + string.Join(',', cab.Select(c => "\"" + c + "\"")) + "\n");
        for (int i = 0; i < n; i++) sb.Append($"{t.AddSeconds(i):yyyy-MM-dd HH:mm:ss}," + string.Join(',', fila(i)) + "\n");
        File.WriteAllText(Path.Combine(d, "sensores.csv"), sb.ToString());
        File.WriteAllText(Path.Combine(d, "eventos.csv"), "hora,tipo,fuente,id,detalle\n");
        File.WriteAllText(Path.Combine(d, "procesos.csv"), "hora,cpu_1 [%],gpu_1 [%],ram_1 [MB]\n");
        return d;
    }
    var portatil = CrearSesion("2026-12-20_080000", "Fin: 2026-12-20 08:10:00 [hueco] (x)\n",
        ["CPU · CPU Total [%]", "GPU · D3D 3D [%]", "GPU2 · GPU Core [°C]", "GPU2 · GPU Core [%]", "GPU2 · GPU Power [W]", "Battery · Charge Level [%]"],
        i => ["20", "60", "70", "90", "80", "50"], 120);
    L.Elegir("en");
    var en = Resumen.Generar(portatil, false);
    Prueba("Informe en inglés", en.Contains("## How it ended") && en.Contains("went to sleep"));
    Prueba("Informe: con dos gráficas usa la dedicada (la que da vatios)", en.Contains("| GPU W |") && !en.Contains("| 60 | 80 |"));
    L.Elegir("es");
    var es = Resumen.Generar(portatil, false);
    Prueba("Informe en español", es.Contains("## Cómo terminó") && es.Contains("Batería %"));
    var vieja09 = CrearSesion("2026-12-20_090000", "Fin: 2026-12-20 09:01:00 (el servicio se detuvo de forma ordenada)\n", ["CPU · CPU Total [%]"], i => ["5"], 30);
    Prueba("Informe: sesión de la 0.9 sin clave = cierre ordenado", Resumen.Generar(vieja09, false).Contains("se detuvo de forma ordenada"));
    var errorSesion = CrearSesion("2026-12-20_100000", "Fin: 2026-12-20 10:01:00 [error] (disco)\n", ["CPU · CPU Total [%]"], i => ["5"], 30);
    Prueba("Informe: cierre [error]", Resumen.Generar(errorSesion, false).Contains("se cerró por un error"));
    // 0.10.1: procesos contados una vez por muestra, disco más caliente, línea en blanco tras la lista, RAM física en sesiones 0.9.
    var det = CrearSesion("2026-12-20_110000", "Fin: 2026-12-20 11:01:00 [ordenado] (x)\n",
        ["RAM · Memory [%]", "RAM2 · Memory [%]", "Disk0 C: · Temperature [°C]", "Disk1 D: · Temperature [°C]"], i => ["80", "40", "55", "60"], 24);
    File.WriteAllText(Path.Combine(det, "mapa_sensores.csv"),
        "columna,hardware,identificador\n\"RAM · Memory [%]\",RAM,/vram/load/0\n\"RAM2 · Memory [%]\",RAM2,/ram/load/0\n");
    var proc = new StringBuilder("hora,cpu_1 [%],cpu_2 [%],cpu_3 [%]\n");
    for (int i = 0; i < 24; i++) proc.Append($"2026-12-20 11:00:{i:00},chrome.exe (1) 5.0%,chrome.exe (2) 4.0%,chrome.exe (3) 3.0%\n");
    File.WriteAllText(Path.Combine(det, "procesos.csv"), proc.ToString());
    File.AppendAllText(Path.Combine(det, "sesion.txt"), "");
    File.WriteAllText(Path.Combine(det, "sesion.txt"), "Inicio: 2026-12-20 11:00:00\nHardware detectado:\n  CPU: X\nSensores registrados: 4\nFin: 2026-12-20 11:01:00 [ordenado] (x)\n");
    var rd = Resumen.Generar(det, false);
    Prueba("Informe: chrome.exe con 3 procesos cuenta 24 muestras, no 72", rd.Contains("| CPU | chrome.exe | 24 |"));
    Prueba("Informe: la tabla final usa el disco más caliente (60)", rd.Contains("| 40 | 60 |"));
    Prueba("Informe: línea en blanco tras la lista de hardware", rd.Contains("- CPU: X\n\nSensores registrados") || rd.Contains("- CPU: X\r\n\r\nSensores registrados"));
    Prueba("Informe: en sesiones 0.9 la RAM es la física (RAM2, /ram/)", rd.Contains("| 40 | 60 |") && !rd.Contains("| 80 | 60 |"));
    Prueba("Informe: GenerarSiFalta escribe resumen.md una vez", Resumen.GenerarSiFalta(portatil, false) != null && Resumen.GenerarSiFalta(portatil, false) is null);
}
finally
{
    try { Directory.Delete(raiz, recursive: true); } catch { }
}

Console.WriteLine(fallos == 0 ? "Todas las pruebas pasan." : $"{fallos} pruebas fallan.");
return fallos == 0 ? 0 : 1;
