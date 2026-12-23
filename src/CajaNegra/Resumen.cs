using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CajaNegra;

/// <summary>
/// Genera resumen.md de una sesión: cómo terminó, estadísticas por componente, momentos y alertas,
/// arranques sospechosos, procesos que más consumieron y los últimos minutos antes del final.
/// Está pensado para leerlo una persona o pegárselo a una IA.
/// Lee los CSV en flujo (sin cargarlos enteros), así que sirve también para sesiones largas.
/// Entiende las sesiones de versiones anteriores (claves en español, columnas "Disco"/"Placa").
/// </summary>
public static class Resumen
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string FormatoHora = "yyyy-MM-dd HH:mm:ss";
    private const int FilasFinales = 120;

    /// <summary>
    /// Columnas clave para las tablas de "últimos minutos" y contexto de alertas, por orden de preferencia.
    /// Se buscan por nombre porque cada PC llama distinto a sus sensores (AMD, Intel, NVIDIA…).
    /// </summary>
    private static readonly (string Etiqueta, Func<string, bool>[] Coincide)[] ColumnasClave =
    [
        ("CPU °C", [
            n => n.StartsWith("CPU ·") && n.EndsWith("[°C]") && n.Contains("Tctl"),
            n => n.StartsWith("CPU ·") && n.EndsWith("[°C]") && n.Contains("Package"),
            n => n.StartsWith("CPU ·") && n.EndsWith("[°C]") && (n.Contains("Core Max") || n.Contains("Core Average")),
        ]),
        ("CPU %", [n => n == "CPU · CPU Total [%]"]),
        ("CPU W", [n => n.StartsWith("CPU ·") && n.Contains("Package") && n.EndsWith("[W]")]),
        ("GPU °C", [n => n.StartsWith("GPU") && n.Contains("GPU Core [°C]")]),
        ("GPU hotspot °C", [n => n.StartsWith("GPU") && n.Contains("Hot Spot") && n.EndsWith("[°C]")]),
        ("GPU %", [n => n.StartsWith("GPU") && n.Contains("GPU Core [%]"), n => n.StartsWith("GPU") && n.Contains("D3D 3D [%]")]),
        ("GPU W", [n => n.StartsWith("GPU") && n.EndsWith("[W]") && (n.Contains("Package") || n.Contains("GPU Power") || n.Contains("Total"))]),
        ("RAM %", [n => n.StartsWith("RAM") && n.Contains(" · ") && n.Contains("Memory") && n.EndsWith("[%]")]),
        ("Disk °C", [n => n.StartsWith("Disk") && n.EndsWith("[°C]")]),
        ("Battery %", [n => n.StartsWith("Battery") && n.Contains("Charge Level")]),
    ];

    /// <summary>Estadísticas de una columna, calculadas sobre la marcha.</summary>
    private sealed class Stat
    {
        public double Min = double.MaxValue, Max = double.MinValue, Suma;
        public long N;
        public void Add(double v) { if (v < Min) Min = v; if (v > Max) Max = v; Suma += v; N++; }
    }

    public static string Generar(string carpeta, bool anonimizar)
    {
        var sb = new StringBuilder();
        var lineasSesion = File.Exists(Path.Combine(carpeta, "sesion.txt"))
            ? File.ReadAllLines(Path.Combine(carpeta, "sesion.txt")) : [];
        var eventos = Csv.Leer(Path.Combine(carpeta, "eventos.csv")).Skip(1).Where(e => e.Length >= 5).ToList();

        DateTime? inicio = Fecha(lineasSesion.FirstOrDefault(l => l.StartsWith("Inicio: "))?["Inicio: ".Length..]);
        var lineaFin = lineasSesion.LastOrDefault(l => l.StartsWith("Fin: "));

        // Alertas de las que se mostrará el contexto (las 5 primeras).
        var alertas = eventos.Where(e => e[1] == "alerta").Take(5).Select(a => (Fila: a, Hora: Fecha(a[0]))).Where(a => a.Hora.HasValue).ToList();

        // ---- Paso único por sensores.csv ----
        string[] cabecera = [];
        var stats = new List<Stat>();
        var finales = new Queue<string[]>();
        var ventanas = alertas.Select(_ => new List<string[]>()).ToList();
        long filas = 0;
        foreach (var f in Csv.Leer(Path.Combine(carpeta, "sensores.csv")))
        {
            if (cabecera.Length == 0) { cabecera = f; stats = cabecera.Select(_ => new Stat()).ToList(); continue; }
            if (f.Length != cabecera.Length) continue;
            filas++;
            for (int c = 1; c < f.Length; c++) if (Numero(f[c]) is double v) stats[c].Add(v);
            finales.Enqueue(f);
            if (finales.Count > FilasFinales) finales.Dequeue();
            if (alertas.Count > 0 && Fecha(f[0]) is DateTime h)
                for (int i = 0; i < alertas.Count; i++)
                    if (Math.Abs((h - alertas[i].Hora!.Value).TotalSeconds) <= 30) ventanas[i].Add(f);
        }
        var ultimas = finales.ToList();
        DateTime? ultimaMuestra = ultimas.Count > 0 ? Fecha(ultimas[^1][0]) : null;

        // 1. Cabecera
        sb.AppendLine(L.T($"# Informe de la Caja negra: sesión {Path.GetFileName(carpeta)}", $"# Black box report: session {Path.GetFileName(carpeta)}"));
        sb.AppendLine();
        bool enLista = false;
        foreach (var l in lineasSesion.Where(l => !l.StartsWith("Fin: ") && !l.StartsWith("Tiempo de lectura") && !l.StartsWith("  ") || l.StartsWith("  ") && !l.Contains(" ms de media")))
        {
            bool item = l.StartsWith("  ");
            if (enLista && !item) sb.AppendLine(); // en Markdown, sin línea en blanco el texto se pega al último punto
            enLista = item;
            sb.AppendLine(item ? "- " + l.Trim() : TraducirLineaSesion(l) + "  ");
        }
        if (enLista) sb.AppendLine();
        if (inicio.HasValue && ultimaMuestra.HasValue)
            sb.AppendLine(L.T($"Última muestra: {ultimaMuestra.Value.ToString(FormatoHora, Inv)} (duración {Duracion(ultimaMuestra.Value - inicio.Value)})  ",
                $"Last sample: {ultimaMuestra.Value.ToString(FormatoHora, Inv)} (duration {Duracion(ultimaMuestra.Value - inicio.Value)})  "));
        sb.AppendLine();

        // 2. Cómo terminó
        sb.AppendLine(L.T("## Cómo terminó", "## How it ended"));
        sb.AppendLine();
        sb.AppendLine(ComoTermino(carpeta, inicio, ultimaMuestra, lineaFin, out var eventosCierre));
        if (eventosCierre.Count > 0)
        {
            sb.AppendLine();
            foreach (var e in eventosCierre)
                sb.AppendLine($"- {e.Hora.ToString(FormatoHora, Inv)} · {e.Tipo.Nombre} · {Recortar(e.Detalle, 220)}");
        }
        sb.AppendLine();

        // 3. Tabla por componente
        sb.AppendLine(L.T("## Sensores: mínimo, promedio y máximo", "## Sensors: minimum, average and maximum"));
        sb.AppendLine();
        if (filas == 0) sb.AppendLine(L.T("No hay muestras de sensores en esta sesión.", "No sensor samples in this session."));
        else
        {
            sb.AppendLine(L.T("| Sensor | Mín | Prom | Máx |", "| Sensor | Min | Avg | Max |"));
            sb.AppendLine("| --- | --- | --- | --- |");
            for (int c = 1; c < cabecera.Length; c++)
                if (stats[c].N > 0)
                    sb.AppendLine($"| {cabecera[c]} | {F(stats[c].Min)} | {F(stats[c].Suma / stats[c].N)} | {F(stats[c].Max)} |");
        }
        sb.AppendLine();

        // 4. Momentos y alertas
        var momentos = eventos.Where(e => e[1] is "evento" or "alerta" or "alerta-fin" or "arranque-sospechoso" or "pausa" or "reanudacion"
            || e[1] == "sesion" && e[4].StartsWith("Registro ", StringComparison.Ordinal) && e[4].Contains("NO disponible")).ToList();
        sb.AppendLine(L.T("## Momentos y alertas", "## Events and alerts"));
        sb.AppendLine();
        if (momentos.Count == 0) sb.AppendLine(L.T("Ningún evento relevante ni alerta durante la sesión.", "No relevant events or alerts during the session."));
        foreach (var e in momentos.Take(80))
            sb.AppendLine($"- {e[0]} · {Etiqueta(e[1])} · {e[2]} · {Recortar(e[4], 220)}");
        if (momentos.Count > 80) sb.AppendLine(L.T($"- … y {momentos.Count - 80} más en eventos.csv", $"- … and {momentos.Count - 80} more in eventos.csv"));
        sb.AppendLine();

        // 5. Arranques sospechosos, deducidos y sin datos
        SeccionArranques(sb, eventos);

        // 6. Procesos que más consumieron (segundo paso, en flujo, por procesos.csv)
        var horasNecesarias = new HashSet<string>();
        var seleccion = ultimas.Select((f, i) => (f, i)).Where(x => x.i >= ultimas.Count - 30 || x.i % 5 == 0).Select(x => x.f).ToList();
        var ventanasCada5 = ventanas.Select(v => v.Where((_, i) => i % 5 == 0).ToList()).ToList();
        foreach (var f in seleccion.Concat(ventanasCada5.SelectMany(v => v))) horasNecesarias.Add(f[0]);
        var (tablaProcesos, topPorHora) = LeerProcesos(Path.Combine(carpeta, "procesos.csv"), horasNecesarias);
        sb.AppendLine(L.T("## Procesos que más consumieron", "## Top resource consumers"));
        sb.AppendLine();
        sb.AppendLine(tablaProcesos);
        sb.AppendLine();

        // 7. Últimos minutos
        var clave = IndicesClave(cabecera, stats, LeerMapa(carpeta));
        sb.AppendLine(L.T("## Últimos 2 minutos antes del final", "## Last 2 minutes before the end"));
        sb.AppendLine();
        sb.AppendLine(L.T("Últimos 30 s segundo a segundo; antes, cada 5 s.", "Last 30 s every second; before that, every 5 s."));
        sb.AppendLine();
        sb.AppendLine(TablaClave(seleccion, clave, topPorHora));
        sb.AppendLine();

        // 8. Contexto de alertas
        if (alertas.Count > 0)
        {
            sb.AppendLine(L.T("## Contexto de las alertas (30 s antes y 30 s después, cada 5 s)", "## Alert context (30 s before and after, every 5 s)"));
            for (int i = 0; i < alertas.Count; i++)
            {
                sb.AppendLine();
                sb.AppendLine($"### {alertas[i].Fila[0]} · {Recortar(alertas[i].Fila[4], 150)}");
                sb.AppendLine();
                sb.AppendLine(TablaClave(ventanasCada5[i], clave, topPorHora));
            }
            sb.AppendLine();
        }

        var texto = sb.ToString();
        return anonimizar ? Anonimizar(texto) : texto;
    }

    /// <summary>Genera resumen.md de una carpeta de sesión si todavía no lo tiene. Nunca escribe en carpetas ajenas.</summary>
    public static string? GenerarSiFalta(string carpeta, bool anonimizar)
    {
        if (!Sesion.EsCarpetaSesion(carpeta, out _)) return null;
        var ruta = Path.Combine(carpeta, "resumen.md");
        if (File.Exists(ruta)) return null;
        File.WriteAllText(ruta, Generar(carpeta, anonimizar), new UTF8Encoding(false));
        return ruta;
    }

    private static void SeccionArranques(StringBuilder sb, List<string[]> eventos)
    {
        var sospechosos = eventos.Where(e => e[1] == "arranque-sospechoso")
            .GroupBy(e => e[2]).Select(g => (Nombre: g.Key, Veces: g.Count(), Primero: g.First()[0], Detalle: g.First()[4])).ToList();
        sb.AppendLine(L.T("## Programas sin firma digital válida", "## Programs without a valid digital signature"));
        sb.AppendLine();
        var vigilado = eventos.Any(e => e[1] == "sesion" && e[4] == VigilanteArranques.MarcaActiva);
        var sinVigilar = eventos.FirstOrDefault(e => e[1] == "sesion" && e[4].StartsWith("Vigilancia de arranques NO", StringComparison.Ordinal));
        if (!vigilado)
            sb.AppendLine(L.T("**No se vigilaron los arranques de programas en esta sesión**, así que no se puede saber si se abrió algo sospechoso.",
                    "**Program starts were not monitored in this session**, so it is unknown whether anything suspicious ran.")
                + (sinVigilar != null ? L.T(" Motivo: ", " Reason: ") + Recortar(sinVigilar[4], 200) : ""));
        else if (sospechosos.Count == 0) sb.AppendLine(L.T("Ninguno.", "None."));
        else
        {
            sb.AppendLine(L.T("| Programa | Veces | Primera vez | Detalle |", "| Program | Times | First seen | Details |"));
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var s in sospechosos) sb.AppendLine($"| {s.Nombre} | {s.Veces} | {s.Primero} | {Recortar(s.Detalle, 160)} |");
        }
        sb.AppendLine();

        if (vigilado && sospechosos.Count > 0)
        {
            sb.AppendLine(L.T("Sin firma no quiere decir malicioso: muchos juegos, mods y herramientas pequeñas no la llevan. Fíjate en los que no reconozcas.",
                "Unsigned does not mean malicious: many games, mods and small tools have no signature. Look at the ones you do not recognize."));
            sb.AppendLine();
        }

        // Firmados, pero desde Temp, Descargas o Acceso público: no son sospechosos, pero conviene saberlo.
        var inusuales = eventos.Where(e => e[1] == "arranque" && (e[4].Contains("carpeta inusual") || e[4].Contains("unusual folder")))
            .GroupBy(e => e[2]).Select(g => (Nombre: g.Key, Primero: g.First()[0], Detalle: g.First()[4])).ToList();
        if (inusuales.Count > 0)
        {
            sb.AppendLine(L.T("### Programas firmados que arrancaron desde carpetas inusuales (Temp, Descargas…)", "### Signed programs started from unusual folders (Temp, Downloads…)"));
            sb.AppendLine();
            sb.AppendLine(L.T("| Programa | Primera vez | Detalle |", "| Program | First seen | Details |"));
            sb.AppendLine("| --- | --- | --- |");
            foreach (var d in inusuales) sb.AppendLine($"| {d.Nombre} | {d.Primero} | {Recortar(d.Detalle, 200)} |");
            sb.AppendLine();
        }

        var deducidos = eventos.Where(e => e[1] == "arranque-deducido")
            .GroupBy(e => e[2]).Select(g => (Nombre: g.Key, Veces: Repeticiones(eventos, g.Key, "arranque-deducido", g.Count()), Primero: g.First()[0], Detalle: g.First()[4])).ToList();
        if (deducidos.Count > 0)
        {
            sb.AppendLine(L.T("### Programas breves identificados solo por su nombre", "### Short-lived programs identified only by name"));
            sb.AppendLine();
            sb.AppendLine(L.T("Se cerraron antes de leer su ruta; se supone cuál era por el nombre o por su proceso padre. Si el nombre imita a uno de Windows, la firma mostrada podría no ser la suya.",
                "They exited before their path could be read; the file is assumed from the name or parent process. If the name imitates a Windows program, the signature shown may not be its own."));
            sb.AppendLine();
            sb.AppendLine(L.T("| Programa | Veces | Primera vez | Detalle |", "| Program | Times | First seen | Details |"));
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var d in deducidos) sb.AppendLine($"| {d.Nombre} | {d.Veces} | {d.Primero} | {Recortar(d.Detalle, 200)} |");
            sb.AppendLine();
        }

        var sinDatos = eventos.Where(e => e[1] == "arranque-sin-datos")
            .GroupBy(e => e[2]).Select(g => (Nombre: g.Key, Total: g.Sum(VecesSinDatos), Primero: g.First()[0])).ToList();
        if (sinDatos.Count > 0)
        {
            sb.AppendLine(L.T("### Programas que se cerraron antes de poder comprobarlos", "### Programs that exited before they could be checked"));
            sb.AppendLine();
            sb.AppendLine(L.T("No se pudo leer su ruta ni su firma. Casi siempre son ayudantes legítimos que duran milisegundos, pero un programa malicioso breve también saldría aquí.",
                "Their path and signature could not be read. They are almost always legitimate helpers that last milliseconds, but a short-lived malicious program would also appear here."));
            sb.AppendLine();
            sb.AppendLine(L.T("| Programa | Arranques | Primera vez |", "| Program | Starts | First seen |"));
            sb.AppendLine("| --- | --- | --- |");
            foreach (var d in sinDatos.OrderByDescending(d => d.Total)) sb.AppendLine($"| {d.Nombre} | {d.Total} | {d.Primero} |");
            sb.AppendLine();
        }
    }

    /// <summary>Traduce las claves fijas de sesion.txt al idioma del informe.</summary>
    private static string TraducirLineaSesion(string l)
    {
        if (!L.En) return l switch
        {
            "PawnIO: no" => "PawnIO: no instalado (sin temperatura, consumo ni voltaje de la CPU ni sensores de la placa)",
            "PawnIO: sí" => "PawnIO: instalado",
            "PawnIO: sí, sin lecturas" => "PawnIO: instalado, pero no dio lecturas de la CPU",
            _ => l,
        };
        (string Es, string En)[] claves =
        [
            ("Caja negra del PC, versión ", "PC black box, version "),
            ("Inicio: ", "Start: "),
            ("Núcleos lógicos: ", "Logical cores: "),
            ("Intervalo de muestreo: ", "Sample interval: "),
            ("Hardware detectado:", "Detected hardware:"),
            ("Sensores registrados: ", "Sensors logged: "),
            ("Registro en marcha: ", "Recording since: "),
            ("No se pudo leer: ", "Could not read: "),
        ];
        if (l == "PawnIO: no" || l.StartsWith("PawnIO: no instalado")) return "PawnIO: not installed (no CPU temperature, power or voltage, no motherboard sensors)";
        if (l == "PawnIO: sí" || l.StartsWith("PawnIO: instalado")) return "PawnIO: installed";
        if (l == "PawnIO: sí, sin lecturas") return "PawnIO: installed, but gave no CPU readings";
        foreach (var (es, en) in claves) if (l.StartsWith(es, StringComparison.Ordinal)) return en + l[es.Length..];
        return l;
    }

    private static string ComoTermino(string carpeta, DateTime? inicio, DateTime? ultima, string? lineaFin,
        out List<(DateTime Hora, CatalogoEventos.Tipo Tipo, string Detalle)> relevantes)
    {
        relevantes = [];
        if (!inicio.HasValue) return L.T("No se puede saber: falta sesion.txt.", "Cannot tell: sesion.txt is missing.");
        var cierre = ClaveCierre(lineaFin);

        // Los eventos de un apagado brusco (41, 6008, 1001) se escriben en el arranque siguiente (ver VentanaHasta).
        var siguiente = SiguienteInicio(carpeta);
        var hasta = VentanaHasta(cierre, siguiente, DateTime.Now);
        var todos = CatalogoEventos.Leer(inicio.Value, hasta, out bool leido, out var error);
        // Para un hueco: las pruebas de suspensión están justo alrededor (al dormirse y al despertar).
        bool leidoAlrededor = true;
        var alrededor = cierre == "hueco" && ultima.HasValue && siguiente.HasValue
            ? CatalogoEventos.Leer(ultima.Value.AddMinutes(-2), siguiente.Value.AddMinutes(3), out leidoAlrededor, out var error2) : [];
        var texto = Conclusion(cierre, ultima, siguiente, leido && leidoAlrededor, todos, alrededor, lineaFin, out relevantes);
        if (!leido) texto += L.T($"\n\n**No se pudo leer el registro System de Windows**: {Recortar(error ?? "?", 200)}. Sin él no se pueden ver apagados, pantallazos azules ni suspensiones.",
            $"\n\n**The Windows System log could not be read**: {Recortar(error ?? "?", 200)}. Without it, shutdowns, blue screens and sleep cannot be seen.");
        return texto;
    }

    /// <summary>La clave de cierre de "Fin: … [clave] (motivo)". Sin clave (versiones anteriores a la 0.10) es "ordenado"; sin línea Fin, null.</summary>
    internal static string? ClaveCierre(string? lineaFin)
    {
        if (lineaFin is null) return null;
        var m = Regex.Match(lineaFin, @"\[(\w+)\]");
        return m.Success ? m.Groups[1].Value : "ordenado";
    }

    private static bool Es(CatalogoEventos.Tipo t, string proveedor, params int[] ids) =>
        t.Proveedor.Contains(proveedor, StringComparison.OrdinalIgnoreCase) && ids.Contains(t.Id);

    /// <summary>
    /// Decide cómo terminó la sesión. Es pura (recibe los eventos ya leídos) para poder probarla.
    /// Nunca afirma una suspensión sin pruebas: un hueco sin eventos de suspensión puede ser un cuelgue.
    /// </summary>
    internal static string Conclusion(string? cierre, DateTime? ultima, DateTime? siguiente, bool registroLeido,
        List<(DateTime Hora, CatalogoEventos.Tipo Tipo, string Detalle)> todos,
        List<(DateTime Hora, CatalogoEventos.Tipo Tipo, string Detalle)> alrededor,
        string? lineaFin,
        out List<(DateTime Hora, CatalogoEventos.Tipo Tipo, string Detalle)> relevantes)
    {
        static bool EsCierre(CatalogoEventos.Tipo t) =>
            Es(t, "Kernel-Power", 41, 42, 107) || Es(t, "Kernel-General", 12, 13) || Es(t, "Kernel-Boot", 27)
            || Es(t, "Power-Troubleshooter", 1) || t.Proveedor == "User32" && t.Id == 1074
            || t.Proveedor == "EventLog" && t.Id is 6006 or 6008
            || Es(t, "BugCheck", 1001) || t.Proveedor == "volmgr" && t.Id is 161 or 162;
        relevantes = todos.Concat(alrededor).Where(e => EsCierre(e.Tipo) && (!ultima.HasValue || e.Hora >= ultima.Value.AddMinutes(-10)))
            .DistinctBy(e => (e.Hora, e.Tipo.Id, e.Tipo.Proveedor)).OrderBy(e => e.Hora).ToList();
        var rel = relevantes;

        var bsod = rel.FirstOrDefault(e => Es(e.Tipo, "BugCheck", 1001));
        if (bsod.Tipo != null) return L.T($"**Pantallazo azul.** {Recortar(bsod.Detalle, 300)}", $"**Blue screen (BSOD).** {Recortar(bsod.Detalle, 300)}");

        var kp41 = rel.FirstOrDefault(e => Es(e.Tipo, "Kernel-Power", 41));
        if (kp41.Tipo != null)
        {
            var bug = Regex.Match(kp41.Detalle, @"BugcheckCode=0x([0-9A-Fa-f]+)");
            if (bug.Success && bug.Groups[1].Value.TrimStart('0').Length > 0)
                return L.T($"**Pantallazo azul** (código 0x{bug.Groups[1].Value}). Windows se reinició sin cerrarse bien.",
                    $"**Blue screen (BSOD)** (code 0x{bug.Groups[1].Value}). Windows restarted without shutting down cleanly.");
            var boton = Regex.Match(kp41.Detalle, @"PowerButtonTimestamp=(\d+)");
            if (boton.Success && boton.Groups[1].Value != "0")
                return L.T("**Apagado forzado con el botón de encendido** (mantenido pulsado). Windows no pudo cerrarse bien.",
                    "**Forced shutdown with the power button** (held down). Windows could not shut down cleanly.");
            return L.T("**Apagado inesperado**: corte de energía, la fuente se apagó o el PC se colgó del todo. Windows no pudo cerrarse bien ni dejar un pantallazo azul.",
                "**Unexpected shutdown**: power loss, the PSU shut off or the PC froze completely. Windows could not shut down cleanly or record a blue screen.");
        }
        if (rel.Any(e => e.Tipo.Proveedor == "EventLog" && e.Tipo.Id == 6008))
            return L.T("**Apagado inesperado**: Windows no pudo cerrarse bien.", "**Unexpected shutdown**: Windows could not shut down cleanly.");

        if (cierre == "hueco" && !registroLeido)
            return L.T("**Hubo un hueco sin muestras**, y no se pudo leer el registro de Windows para saber si fue una suspensión o un cuelgue.",
                "**There was a gap without samples**, and the Windows log could not be read to tell whether it was sleep or a freeze.");
        if (cierre == "hueco")
        {
            var segundos = ultima.HasValue && siguiente.HasValue ? (siguiente.Value - ultima.Value).TotalSeconds : 0;
            var hueco = segundos > 0 ? Duracion(TimeSpan.FromSeconds(segundos)) : "?";
            bool inicioRapido = alrededor.Any(e => Es(e.Tipo, "Kernel-Boot", 27) && e.Detalle.StartsWith("BootType=1", StringComparison.Ordinal));
            bool hibernacion = alrededor.Any(e => Es(e.Tipo, "Kernel-Boot", 27) && e.Detalle.StartsWith("BootType=2", StringComparison.Ordinal));
            bool suspension = alrededor.Any(e => Es(e.Tipo, "Kernel-Power", 42, 107) || Es(e.Tipo, "Power-Troubleshooter", 1));
            if (inicioRapido)
                return L.T($"**Apagado con el \"inicio rápido\" de Windows** ({hueco} apagado). La grabación siguió al volver a encenderlo.",
                    $"**Shut down with Windows Fast Startup** (off for {hueco}). Recording continued when it was turned on again.");
            if (hibernacion || suspension)
                return L.T($"**El PC se {(hibernacion ? "hibernó" : "suspendió")}** durante {hueco}. La grabación siguió al despertar.",
                    $"**The PC {(hibernacion ? "hibernated" : "went to sleep")}** for {hueco}. Recording continued when it woke up.");
            return L.T($"**Hubo {hueco} sin muestras y Windows no anotó ninguna suspensión**: el PC o la Caja negra pudo quedarse colgado y recuperarse. Revisa los últimos minutos y los eventos de abajo.",
                $"**There were {hueco} without samples and Windows logged no sleep**: the PC or Caja negra may have frozen and recovered. Check the last minutes and the events below.");
        }
        var pedido = rel.LastOrDefault(e => e.Tipo.Proveedor == "User32" && e.Tipo.Id == 1074);
        if (pedido.Tipo != null) return L.T($"**Apagado o reinicio normal**, solicitado así: {Recortar(pedido.Detalle, 300)}",
            $"**Normal shutdown or restart**, requested like this: {Recortar(pedido.Detalle, 300)}");
        if (cierre == "rotacion")
            return L.T("**El PC seguía encendido**: la sesión se cerró al cumplir su duración máxima y la grabación siguió en la siguiente.",
                "**The PC was still on**: the session was closed at its maximum length and recording continued in the next one.");
        if (cierre == "error")
            return L.T($"**La Caja negra se cerró por un error** y Windows la reinició. {Recortar(lineaFin ?? "", 300)}",
                $"**Caja negra stopped because of an error** and Windows restarted it. {Recortar(lineaFin ?? "", 300)}");
        if (cierre is not null) return L.T("**El servicio se detuvo de forma ordenada** (apagado normal o detenido a mano).",
            "**The service stopped cleanly** (normal shutdown or stopped manually).");

        // Sin "Fin" y sin eventos de apagado: si se pudo leer el registro y Windows no arrancó entre la última muestra
        // y la sesión siguiente, lo que se cerró de golpe fue la Caja negra, no el PC.
        if (registroLeido && ultima.HasValue && siguiente.HasValue
            && !todos.Any(e => (Es(e.Tipo, "Kernel-General", 12) || Es(e.Tipo, "Kernel-Boot", 27)) && e.Hora >= ultima.Value && e.Hora <= siguiente.Value.AddMinutes(1)))
            return L.T("**La Caja negra se cerró de golpe, pero el PC siguió encendido** (Windows no se reinició). Windows la volvió a abrir; mira los eventos de abajo por si se cerró por falta de memoria.",
                "**Caja negra was closed abruptly, but the PC stayed on** (Windows did not restart). Windows started it again; check the events below in case it ran out of memory.");
        return L.T("**No se pudo determinar.** No hay eventos de cierre de Windows ni cierre ordenado del servicio; puede que Windows no haya registrado el apagado o que falten permisos para leer el registro.",
            "**Could not be determined.** There are no Windows shutdown events and the service did not stop cleanly; Windows may not have logged the shutdown, or there is no permission to read the event log.");
    }

    /// <summary>
    /// Hasta cuándo buscar eventos de cierre. Solo si la sesión no llegó a cerrarse (cierre null: apagón, cuelgue,
    /// pantallazo azul) se mira 15 min después del arranque siguiente, porque Windows anota el 41, el 6008 y el 1001 al
    /// volver a arrancar. Si la Caja negra cerró la sesión (ordenado, hueco, rotacion, error), lo de después es de la
    /// sesión siguiente: un pantallazo azul justo tras actualizar el servicio no se atribuye a la anterior.
    /// </summary>
    internal static DateTime VentanaHasta(string? cierre, DateTime? siguiente, DateTime ahora)
    {
        if (!siguiente.HasValue) return ahora;
        var hasta = cierre is null ? siguiente.Value.AddMinutes(15) : siguiente.Value;
        return hasta > ahora ? ahora : hasta;
    }

    /// <summary>Hora de inicio de la sesión que sigue a esta (por el nombre de las carpetas hermanas).</summary>
    private static DateTime? SiguienteInicio(string carpeta)
    {
        try
        {
            var raiz = Path.GetDirectoryName(Path.GetFullPath(carpeta))!;
            var nombre = Path.GetFileName(carpeta);
            var sig = Sesion.Sesiones(raiz).Select(Path.GetFileName).FirstOrDefault(n => string.CompareOrdinal(n, nombre) > 0);
            return sig != null && DateTime.TryParseExact(sig, Sesion.FormatoCarpeta, Inv, DateTimeStyles.None, out var d) ? d : null;
        }
        catch { return null; }
    }

    /// <summary>Recorre procesos.csv una vez: acumula el top por recurso y guarda el proceso nº 1 de las horas pedidas.</summary>
    private static (string Tabla, Dictionary<string, (string Cpu, string Gpu)> Top) LeerProcesos(string ruta, HashSet<string> horas)
    {
        var top = new Dictionary<string, (string, string)>();
        var stats = new Dictionary<(string Recurso, string Nombre), (int Segundos, double Max)>();
        string[]? cab = null;
        int iCpu = -1, iGpu = -1;
        foreach (var fila in Csv.Leer(ruta))
        {
            if (cab is null) { cab = fila; iCpu = Array.IndexOf(cab, "cpu_1 [%]"); iGpu = Array.IndexOf(cab, "gpu_1 [%]"); continue; }
            if (horas.Contains(fila[0]))
                top[fila[0]] = (iCpu > 0 && iCpu < fila.Length ? fila[iCpu] : "", iGpu > 0 && iGpu < fila.Length ? fila[iGpu] : "");
            // Un programa con varios procesos (chrome.exe) puede ocupar varios puestos del top: cuenta una vez por muestra.
            var vistos = new HashSet<(string, string)>();
            for (int c = 1; c < Math.Min(cab.Length, fila.Length); c++)
            {
                if (string.IsNullOrEmpty(fila[c])) continue;
                var recurso = cab[c].Split('_')[0].ToUpperInvariant();
                var (nombre, valor) = ParsearProceso(fila[c]);
                if (nombre is null) continue;
                var k = (recurso, nombre);
                var s = stats.GetValueOrDefault(k);
                stats[k] = (s.Segundos + (vistos.Add(k) ? 1 : 0), Math.Max(s.Max, valor));
            }
        }
        if (stats.Count == 0) return (L.T("Sin datos de procesos.", "No process data."), top);
        var sb = new StringBuilder();
        sb.AppendLine(L.T("| Recurso | Proceso | Muestras en el top | Pico |", "| Resource | Process | Samples in top | Peak |"));
        sb.AppendLine("| --- | --- | --- | --- |");
        foreach (var recurso in new[] { "CPU", "GPU", "RAM" })
        {
            var unidad = recurso == "RAM" ? " MB" : " %";
            foreach (var kv in stats.Where(kv => kv.Key.Recurso == recurso).OrderByDescending(kv => kv.Value.Segundos).ThenByDescending(kv => kv.Value.Max).Take(5))
                sb.AppendLine($"| {recurso} | {kv.Key.Nombre} | {kv.Value.Segundos} | {F(kv.Value.Max)}{unidad} |");
        }
        return (sb.ToString().TrimEnd(), top);
    }

    /// <summary>"chrome.exe (1234) 12.5%" → ("chrome.exe", 12.5)</summary>
    private static (string? Nombre, double Valor) ParsearProceso(string celda)
    {
        var p = celda.LastIndexOf(") ", StringComparison.Ordinal);
        var a = celda.LastIndexOf(" (", StringComparison.Ordinal);
        if (p < 0 || a < 0 || a > p) return (null, 0);
        var nombre = celda[..a];
        var num = new string(celda[(p + 2)..].TakeWhile(ch => char.IsDigit(ch) || ch == '.').ToArray());
        return (nombre, double.TryParse(num, NumberStyles.Float, Inv, out var v) ? v : 0);
    }

    /// <summary>Columna → identificador de LibreHardwareMonitor, de mapa_sensores.csv (vacío si no está).</summary>
    private static Dictionary<string, string> LeerMapa(string carpeta)
    {
        var mapa = new Dictionary<string, string>();
        try
        {
            foreach (var f in Csv.Leer(Path.Combine(carpeta, "mapa_sensores.csv")).Skip(1))
                if (f.Length >= 3) mapa[f[0]] = f[2];
        }
        catch { }
        return mapa;
    }

    private static List<(string Etiqueta, int[] Indices)> IndicesClave(string[] cabecera, List<Stat> stats, Dictionary<string, string> mapa)
    {
        // Con gráfica integrada y dedicada hay "GPU ·" y "GPU2 ·": la principal es la que más trabaja.
        var gpu = GpuPrincipal(cabecera, stats);
        bool Valida(string n) => gpu is null || !n.StartsWith("GPU", StringComparison.Ordinal) || n.StartsWith(gpu + " ·", StringComparison.Ordinal);
        var lista = new List<(string, int[])>();
        foreach (var (etiqueta, opciones) in ColumnasClave)
        {
            foreach (var coincide in opciones)
            {
                var todas = Enumerable.Range(1, Math.Max(0, cabecera.Length - 1)).Where(i => coincide(cabecera[i]) && Valida(cabecera[i])).ToArray();
                if (todas.Length == 0) continue;
                int[] elegidas = etiqueta switch
                {
                    // Discos: todas las columnas, y la tabla muestra la más caliente.
                    "Disk °C" => todas,
                    // RAM física: identificador /ram/ (en la 0.9 la virtual también se llamaba "RAM"; la física era "RAM2").
                    "RAM %" => [todas.FirstOrDefault(i => mapa.TryGetValue(cabecera[i], out var id) && id.StartsWith("/ram/", StringComparison.Ordinal),
                                todas.FirstOrDefault(i => cabecera[i].StartsWith("RAM ·", StringComparison.Ordinal), todas[0]))],
                    _ => [todas[0]],
                };
                lista.Add((etiqueta, elegidas));
                break;
            }
        }
        return lista;
    }

    /// <summary>El valor de una celda de la tabla: si hay varias columnas (discos), el máximo.</summary>
    private static string Celda(string[] f, int[] indices)
    {
        if (indices.Length == 1) return f[indices[0]];
        double? max = null;
        foreach (var i in indices) if (Numero(f[i]) is double v && (max is null || v > max)) max = v;
        return max is double m ? F(m) : "";
    }

    /// <summary>La gráfica principal: la de más consumo máximo (W); si ninguna da vatios, la de más carga.</summary>
    private static string? GpuPrincipal(string[] cabecera, List<Stat> stats)
    {
        var prefijos = cabecera.Where(n => n.StartsWith("GPU", StringComparison.Ordinal) && n.Contains(" ·"))
            .Select(n => n[..n.IndexOf(" ·", StringComparison.Ordinal)]).Distinct().ToList();
        if (prefijos.Count <= 1) return prefijos.FirstOrDefault();
        double Max(string p, Func<string, bool> col)
        {
            double m = -1;
            for (int c = 1; c < cabecera.Length; c++)
                if (cabecera[c].StartsWith(p + " ·", StringComparison.Ordinal) && col(cabecera[c]) && stats[c].N > 0) m = Math.Max(m, stats[c].Max);
            return m;
        }
        return prefijos
            .OrderByDescending(p => Max(p, n => n.EndsWith("[W]")))
            .ThenByDescending(p => Max(p, n => n.EndsWith("[%]") && (n.Contains("GPU Core") || n.Contains("D3D 3D"))))
            .First();
    }

    private static string TablaClave(List<string[]> filas, List<(string Etiqueta, int[] Indices)> clave, Dictionary<string, (string Cpu, string Gpu)> top)
    {
        if (filas.Count == 0) return L.T("Sin muestras en este tramo.", "No samples in this period.");
        var sb = new StringBuilder();
        sb.AppendLine(L.T("| Hora | ", "| Time | ") + string.Join(" | ", clave.Select(c => EtiquetaClave(c.Etiqueta))) + " | Top CPU | Top GPU |");
        sb.AppendLine("| --- | " + string.Join(" | ", clave.Select(_ => "---")) + " | --- | --- |");
        foreach (var f in filas)
        {
            var t = top.GetValueOrDefault(f[0]);
            var hora = f[0].Length >= 19 ? f[0][11..] : f[0];
            sb.AppendLine($"| {hora} | " + string.Join(" | ", clave.Select(c => Celda(f, c.Indices))) + $" | {t.Cpu} | {t.Gpu} |");
        }
        return sb.ToString().TrimEnd();
    }

    private static string EtiquetaClave(string e) => L.En ? e : e switch
    {
        "GPU hotspot °C" => "GPU punto caliente °C",
        "Disk °C" => "Disco °C",
        "Battery %" => "Batería %",
        _ => e,
    };

    private static string Anonimizar(string texto)
    {
        var usuario = Environment.UserName;
        var equipo = Environment.MachineName;
        var perfil = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(perfil)) texto = texto.Replace(perfil, @"C:\Users\<usuario>", StringComparison.OrdinalIgnoreCase);
        texto = Regex.Replace(texto, @"C:\\Users\\[^\\;|\r\n]+", @"C:\Users\<usuario>", RegexOptions.IgnoreCase);
        // Como servicio, el usuario es SYSTEM: reemplazarlo estropearía "System" y "System32".
        var cuentasDelSistema = new[] { "SYSTEM", "LOCAL SERVICE", "NETWORK SERVICE" };
        bool esSistema = cuentasDelSistema.Contains(usuario, StringComparer.OrdinalIgnoreCase) || usuario.EndsWith('$');
        if (!esSistema && usuario.Length > 2) texto = texto.Replace(usuario, "<usuario>", StringComparison.OrdinalIgnoreCase);
        if (equipo.Length > 2) texto = texto.Replace(equipo, "<equipo>", StringComparison.OrdinalIgnoreCase);
        return texto;
    }

    /// <summary>Total de arranques según la fila "arranque-repeticiones" del cierre, o las filas contadas si no la hay.</summary>
    private static int Repeticiones(List<string[]> eventos, string nombre, string tipo, int porDefecto)
    {
        int total = 0;
        foreach (var e in eventos.Where(e => e[1] == "arranque-repeticiones" && e[2] == nombre && e[4].Contains("(" + tipo + ")")))
        {
            var m = Regex.Match(e[4], @"^(\d+) (arranques|starts)");
            if (m.Success) total += int.Parse(m.Groups[1].Value, Inv);
        }
        return total > 0 ? total : porDefecto;
    }

    private static int VecesSinDatos(string[] e)
    {
        var m = Regex.Match(e[4], @"; (\d+) (arranques así|starts like this)");
        return m.Success ? int.Parse(m.Groups[1].Value, Inv) : 1;
    }

    private static string Etiqueta(string tipo) => tipo switch
    {
        "evento" => "Windows",
        "alerta" => L.T("ALERTA", "ALERT"),
        "alerta-fin" => L.T("fin de alerta", "alert ended"),
        "arranque-sospechoso" => L.T("SIN FIRMA", "UNSIGNED"),
        "pausa" => L.T("GRABACIÓN EN PAUSA", "RECORDING PAUSED"),
        "reanudacion" => L.T("grabación reanudada", "recording resumed"),
        _ => tipo,
    };

    private static DateTime? Fecha(string? s) =>
        DateTime.TryParseExact(s?.Trim(), FormatoHora, Inv, DateTimeStyles.AssumeLocal, out var d) ? d : null;

    private static double? Numero(string s) =>
        double.TryParse(s, NumberStyles.Float, Inv, out var v) ? v : null;

    private static string F(double v) => v.ToString("0.#", Inv);

    private static string Duracion(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{t.Minutes} min {t.Seconds} s";

    private static string Recortar(string s, int max)
    {
        s = s.Replace("|", "/").Replace("\r", " ").Replace("\n", " ").Trim();
        return s.Length <= max ? s : s[..max] + "…";
    }
}
