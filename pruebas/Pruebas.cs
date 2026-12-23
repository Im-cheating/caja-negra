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
    // Aquí no hay registro de Windows: un hueco no se da por suspensión y el informe dice que no pudo leerlo.
    Prueba("Informe en inglés; hueco sin registro no se llama suspensión y lo avisa", en.Contains("## How it ended") && en.Contains("could not be read") && !en.Contains("went to sleep"));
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
    // ---- 5. Cómo terminó, con eventos simulados ----
    CatalogoEventos.Tipo T(string prov, int id) => CatalogoEventos.Todos.First(t => t.Proveedor.Contains(prov) && t.Id == id);
    var u = new DateTime(2026, 12, 23, 9, 0, 0);       // última muestra
    var sg = u.AddMinutes(30);                           // inicio de la sesión siguiente
    List<(DateTime, CatalogoEventos.Tipo, string)> Ev(params (DateTime, CatalogoEventos.Tipo, string)[] e) => e.ToList();
    string C(string? cierre, List<(DateTime, CatalogoEventos.Tipo, string)> todos, List<(DateTime, CatalogoEventos.Tipo, string)>? alrededor = null, bool leido = true)
        => Resumen.Conclusion(cierre, u, sg, leido, todos, alrededor ?? [], null, out _);
    L.Elegir("es");
    Prueba("Cierre: hueco con 42/107 = suspensión", C("hueco", [], Ev((u.AddSeconds(2), T("Kernel-Power", 42), ""), (sg, T("Kernel-Power", 107), ""))).Contains("se suspendió"));
    Prueba("Cierre: hueco con BootType=2 = hibernación", C("hueco", [], Ev((sg, T("Kernel-Boot", 27), "BootType=2 (x)"))).Contains("se hibernó"));
    Prueba("Cierre: hueco con BootType=1 = inicio rápido", C("hueco", [], Ev((sg, T("Kernel-Boot", 27), "BootType=1 (x)"))).Contains("inicio rápido"));
    Prueba("Cierre: hueco sin pruebas = posible cuelgue", C("hueco", []).Contains("pudo quedarse colgado"));
    Prueba("Cierre: 1001 = pantallazo azul", C(null, Ev((sg.AddMinutes(2), T("BugCheck", 1001), "0x0000009f"))).Contains("Pantallazo azul"));
    Prueba("Cierre: 41 con BugcheckCode = pantallazo con código", C(null, Ev((sg, T("Kernel-Power", 41), "BugcheckCode=0x9F; PowerButtonTimestamp=0"))).Contains("0x9F"));
    Prueba("Cierre: 41 con botón = apagado forzado", C(null, Ev((sg, T("Kernel-Power", 41), "BugcheckCode=0x0; PowerButtonTimestamp=133"))).Contains("botón de encendido"));
    Prueba("Cierre: 41 sin datos = apagado inesperado", C(null, Ev((sg, T("Kernel-Power", 41), "BugcheckCode=0x0; PowerButtonTimestamp=0"))).Contains("Apagado inesperado"));
    Prueba("Cierre: sin Fin, sin arranque de Windows = la Caja negra se cerró, el PC siguió", C(null, []).Contains("el PC siguió encendido"));
    Prueba("Cierre: sin Fin, con arranque (12) y sin más = no se pudo determinar", C(null, Ev((sg.AddSeconds(-40), T("Kernel-General", 12), ""))).Contains("No se pudo determinar"));
    Prueba("Cierre: sin Fin y sin poder leer el registro = no se pudo determinar", C(null, [], leido: false).Contains("No se pudo determinar"));
    Prueba("Cierre: ordenado con 1074 = apagado normal", C("ordenado", Ev((u, T("User32", 1074), "reinicio"))).Contains("Apagado o reinicio normal"));
    Prueba("Cierre: clave de una línea 0.9 = ordenado", Resumen.ClaveCierre("Fin: 2026-12-20 09:01:00 (el servicio se detuvo)") == "ordenado" && Resumen.ClaveCierre(null) is null);

    // ---- 6. Firmas: carpeta de Windows estricta ----
    Prueba("Firma: C:\\Windows\\System32 es carpeta protegida", Firma.EnCarpetaWindowsProtegida(@"C:\Windows\System32\cmd.exe", @"C:\Windows"));
    Prueba("Firma: C:\\Windows\\Temp no", !Firma.EnCarpetaWindowsProtegida(@"C:\Windows\Temp\x.exe", @"C:\Windows"));
    Prueba("Firma: C:\\WindowsX no", !Firma.EnCarpetaWindowsProtegida(@"C:\WindowsX\x.exe", @"C:\Windows"));
    Prueba("Firma: System32\\Tasks no", !Firma.EnCarpetaWindowsProtegida(@"C:\Windows\System32\Tasks\x.exe", @"C:\Windows"));
    Prueba("Carpeta inusual: AppData firmado no", !Firma.EsRutaSospechosa(@"C:\Users\a\AppData\Local\GitHubDesktop\GitHubDesktop.exe", firmado: true));
    Prueba("Carpeta inusual: AppData sin firma sí", Firma.EsRutaSospechosa(@"C:\Users\a\AppData\Local\x\x.exe", firmado: false));
    Prueba("Carpeta inusual: Temp firmado sí (se anota, no se marca)", Firma.EsRutaSospechosa(@"C:\Users\a\AppData\Local\Temp\x.exe", firmado: true));

    // ---- 7. Grupos de sensores: uno que falla no impide los demás ----
    var activados = new List<string>();
    int intentosPsu = 0, esperas = 0;
    var fallidos = Grupos.Activar(new Grupos.Grupo[]
    {
        new("CPU", () => activados.Add("CPU")),
        new("PSU", () => { intentosPsu++; throw new InvalidOperationException(@"Error communicating with the PSU controller at \\?\hid#vid_1b1c&pid_1c1e#7&abc&0&0000#{4d1e55b2}: Can't read vendor string"); }, Intentos: 3),
        new("GPU", () => activados.Add("GPU")),
    }, _ => esperas++);
    Prueba("Grupos: la fuente que falla no impide la CPU ni la gráfica", activados.SequenceEqual(["CPU", "GPU"]) && fallidos.Count == 1 && fallidos[0].Nombre == "PSU");
    Prueba("Grupos: la fuente se intenta 3 veces con 2 esperas", intentosPsu == 3 && esperas == 2);
    Prueba("Grupos: el motivo no lleva la ruta del dispositivo", !fallidos[0].Motivo.Contains("vid_1b1c") && fallidos[0].Motivo.Contains("<dispositivo>") && fallidos[0].Motivo.Contains("vendor string"));
    int segundaVez = 0;
    var recupera = Grupos.Activar(new Grupos.Grupo[] { new("PSU", () => { if (++segundaVez < 2) throw new Exception("ocupada"); }, Intentos: 3) }, _ => { });
    Prueba("Grupos: si al segundo intento responde, no cuenta como fallo", recupera.Count == 0);

    // ---- 8. Consultas al registro de eventos: Windows acepta como mucho 23 EventID por Select ----
    foreach (var reg in new[] { "System", "Application" })
    {
        var q = CatalogoEventos.Consulta(reg, DateTime.UtcNow.AddHours(-1), DateTime.UtcNow);
        var xml = System.Xml.Linq.XDocument.Parse(q);
        var sel = xml.Descendants("Select").ToList();
        var idsEnConsulta = sel.SelectMany(x => System.Text.RegularExpressions.Regex.Matches(x.Value, @"EventID=(\d+)").Select(m => int.Parse(m.Groups[1].Value))).ToHashSet();
        var esperados = CatalogoEventos.Todos.Where(t => t.Registro == reg).Select(t => t.Id).ToHashSet();
        Prueba($"Consulta {reg}: XML válido y ningún Select con más de 20 EventID", sel.Count > 0 && sel.All(x => System.Text.RegularExpressions.Regex.Matches(x.Value, "EventID=").Count <= 20));
        Prueba($"Consulta {reg}: están todos los EventID del catálogo", idsEnConsulta.SetEquals(esperados));
        Prueba($"Consulta {reg}: filtro de tiempo en cada Select", sel.All(x => x.Value.Contains("@SystemTime>=") && x.Value.Contains("@SystemTime<=")));
    }
    Prueba("Cierre: hueco sin poder leer el registro no afirma nada", C("hueco", [], leido: false).Contains("no se pudo leer el registro"));

    Prueba("Informe: GenerarSiFalta escribe resumen.md una vez", Resumen.GenerarSiFalta(portatil, false) != null && Resumen.GenerarSiFalta(portatil, false) is null);
}
finally
{
    try { Directory.Delete(raiz, recursive: true); } catch { }
}

Console.WriteLine(fallos == 0 ? "Todas las pruebas pasan." : $"{fallos} pruebas fallan.");
return fallos == 0 ? 0 : 1;
