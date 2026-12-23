using System.Globalization;
using System.Text;

namespace CajaNegra;

/// <summary>
/// Genera resumen.md de una sesión: cómo terminó, estadísticas por componente, momentos y alertas,
/// arranques sospechosos, procesos que más consumieron y los últimos minutos antes del final.
/// Está pensado para leerlo una persona o pegárselo a una IA.
/// </summary>
public static class Resumen
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string FormatoHora = "yyyy-MM-dd HH:mm:ss";

    /// <summary>
    /// Columnas clave para las tablas de "últimos minutos" y contexto de alertas. Se buscan por nombre
    /// porque cada PC llama distinto a sus sensores.
    /// </summary>
    private static readonly (string Etiqueta, Func<string, bool> Coincide)[] ColumnasClave =
    [
        ("CPU °C", n => n.StartsWith("CPU ·") && n.EndsWith("[°C]") && (n.Contains("Tctl") || n.Contains("Package") || n.Contains("Core (Tctl"))),
        ("CPU %", n => n == "CPU · CPU Total [%]"),
        ("CPU W", n => n.StartsWith("CPU ·") && n.Contains("Package") && n.EndsWith("[W]")),
        ("GPU °C", n => n.StartsWith("GPU") && n.Contains("GPU Core [°C]")),
        ("GPU hotspot °C", n => n.StartsWith("GPU") && n.Contains("Hot Spot") && n.EndsWith("[°C]")),
        ("GPU %", n => n.StartsWith("GPU") && n.Contains("GPU Core [%]")),
        ("GPU W", n => n.StartsWith("GPU") && n.EndsWith("[W]")),
        ("RAM %", n => n.StartsWith("RAM") && n.EndsWith("[%]")),
    ];

    public static string Generar(string carpeta, bool anonimizar)
    {
        var sb = new StringBuilder();
        var lineasSesion = File.Exists(Path.Combine(carpeta, "sesion.txt"))
            ? File.ReadAllLines(Path.Combine(carpeta, "sesion.txt")) : [];

        var sensores = Csv.Leer(Path.Combine(carpeta, "sensores.csv")).ToList();
        var procesos = Csv.Leer(Path.Combine(carpeta, "procesos.csv")).ToList();
        var eventos = Csv.Leer(Path.Combine(carpeta, "eventos.csv")).Skip(1).ToList();

        var cabecera = sensores.Count > 0 ? sensores[0] : [];
        var filas = sensores.Skip(1).Where(f => f.Length == cabecera.Length).ToList();

        DateTime? inicio = Fecha(lineasSesion.FirstOrDefault(l => l.StartsWith("Inicio: "))?["Inicio: ".Length..]);
        DateTime? ultimaMuestra = filas.Count > 0 ? Fecha(filas[^1][0]) : null;
        bool finOrdenado = lineasSesion.Any(l => l.StartsWith("Fin: "));

        // 1. Cabecera
        sb.AppendLine($"# Informe de la Caja negra: sesión {Path.GetFileName(carpeta)}");
        sb.AppendLine();
        foreach (var l in lineasSesion.Where(l => !l.StartsWith("Fin: "))) sb.AppendLine(l.StartsWith("  ") ? "- " + l.Trim() : l + "  ");
        if (inicio.HasValue && ultimaMuestra.HasValue)
            sb.AppendLine($"Última muestra: {ultimaMuestra.Value.ToString(FormatoHora, Inv)} (duración {Duracion(ultimaMuestra.Value - inicio.Value)})  ");
        sb.AppendLine();

        // 2. Cómo terminó
        sb.AppendLine("## Cómo terminó");
        sb.AppendLine();
        sb.AppendLine(ComoTermino(inicio, ultimaMuestra, finOrdenado, out var eventosCierre));
        if (eventosCierre.Count > 0)
        {
            sb.AppendLine();
            foreach (var e in eventosCierre)
                sb.AppendLine($"- {e.Hora.ToString(FormatoHora, Inv)} · {e.Tipo.Nombre} · {Recortar(e.Detalle, 220)}");
        }
        sb.AppendLine();

        // 3. Tabla por componente
        sb.AppendLine("## Sensores: mínimo, promedio y máximo");
        sb.AppendLine();
        if (filas.Count == 0) sb.AppendLine("No hay muestras de sensores en esta sesión.");
        else
        {
            sb.AppendLine("| Sensor | Mín | Prom | Máx |");
            sb.AppendLine("| --- | --- | --- | --- |");
            for (int c = 1; c < cabecera.Length; c++)
            {
                var vals = filas.Select(f => Numero(f[c])).Where(v => v.HasValue).Select(v => v!.Value).ToList();
                if (vals.Count == 0) continue;
                sb.AppendLine($"| {cabecera[c]} | {F(vals.Min())} | {F(vals.Average())} | {F(vals.Max())} |");
            }
        }
        sb.AppendLine();

        // 4. Momentos y alertas
        var momentos = eventos.Where(e => e.Length >= 5 && e[1] is "evento" or "alerta" or "alerta-fin" or "arranque-sospechoso").ToList();
        sb.AppendLine("## Momentos y alertas");
        sb.AppendLine();
        if (momentos.Count == 0) sb.AppendLine("Ningún evento relevante ni alerta durante la sesión.");
        foreach (var e in momentos.Take(80))
            sb.AppendLine($"- {e[0]} · {Etiqueta(e[1])} · {e[2]} · {Recortar(e[4], 220)}");
        if (momentos.Count > 80) sb.AppendLine($"- … y {momentos.Count - 80} más en eventos.csv");
        sb.AppendLine();

        // 5. Arranques sospechosos (resumen agrupado)
        var sospechosos = eventos.Where(e => e.Length >= 5 && e[1] == "arranque-sospechoso")
            .GroupBy(e => e[2]).Select(g => (Nombre: g.Key, Veces: g.Count(), Primero: g.First()[0], Detalle: g.First()[4])).ToList();
        sb.AppendLine("## Programas sin firma o desde carpetas inusuales");
        sb.AppendLine();
        var vigilado = eventos.Any(e => e.Length >= 5 && e[1] == "sesion" && e[4] == VigilanteArranques.MarcaActiva);
        var sinVigilar = eventos.FirstOrDefault(e => e.Length >= 5 && e[1] == "sesion" && e[4].StartsWith("Vigilancia de arranques NO", StringComparison.Ordinal));
        if (!vigilado)
            sb.AppendLine("**No se vigilaron los arranques de programas en esta sesión**, así que no se puede saber si se abrió algo sospechoso."
                + (sinVigilar != null ? " Motivo: " + Recortar(sinVigilar[4], 200) : ""));
        else if (sospechosos.Count == 0) sb.AppendLine("Ninguno.");
        else
        {
            sb.AppendLine("| Programa | Veces | Primera vez | Detalle |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var s in sospechosos) sb.AppendLine($"| {s.Nombre} | {s.Veces} | {s.Primero} | {Recortar(s.Detalle, 160)} |");
        }
        sb.AppendLine();

        var sinDatos = eventos.Where(e => e.Length >= 5 && e[1] == "arranque-sin-datos")
            .GroupBy(e => e[2]).Select(g => (Nombre: g.Key, Anotaciones: g.Count(), Total: g.Sum(VecesSinDatos), Primero: g.First()[0])).ToList();
        var deducidos = eventos.Where(e => e.Length >= 5 && e[1] == "arranque-deducido")
            .GroupBy(e => e[2]).Select(g => (Nombre: g.Key, Veces: Repeticiones(eventos, g.Key, "arranque-deducido", g.Count()), Primero: g.First()[0], Detalle: g.First()[4])).ToList();
        if (deducidos.Count > 0)
        {
            sb.AppendLine("### Programas breves identificados solo por su nombre");
            sb.AppendLine();
            sb.AppendLine("Se cerraron antes de leer su ruta; se supone cuál era por el nombre o por su proceso padre. Si el nombre imita a uno de Windows, la firma mostrada podría no ser la suya.");
            sb.AppendLine();
            sb.AppendLine("| Programa | Veces | Primera vez | Detalle |");
            sb.AppendLine("| --- | --- | --- | --- |");
            foreach (var d in deducidos) sb.AppendLine($"| {d.Nombre} | {d.Veces} | {d.Primero} | {Recortar(d.Detalle, 200)} |");
            sb.AppendLine();
        }

        if (sinDatos.Count > 0)
        {
            sb.AppendLine("### Programas que se cerraron antes de poder comprobarlos");
            sb.AppendLine();
            sb.AppendLine("No se pudo leer su ruta ni su firma. Casi siempre son ayudantes legítimos que duran milisegundos, pero un programa malicioso breve también saldría aquí.");
            sb.AppendLine();
            sb.AppendLine("| Programa | Arranques | Primera vez |");
            sb.AppendLine("| --- | --- | --- |");
            foreach (var d in sinDatos.OrderByDescending(d => d.Total)) sb.AppendLine($"| {d.Nombre} | {d.Total} | {d.Primero} |");
            sb.AppendLine();
        }

        // 6. Procesos que más consumieron
        sb.AppendLine("## Procesos que más consumieron");
        sb.AppendLine();
        sb.AppendLine(TablaProcesos(procesos));
        sb.AppendLine();

        // 7. Últimos minutos
        var clave = IndicesClave(cabecera, filas);
        sb.AppendLine("## Últimos 2 minutos antes del final");
        sb.AppendLine();
        sb.AppendLine("Últimos 30 s segundo a segundo; antes, cada 5 s.");
        sb.AppendLine();
        var ultimas = filas.Skip(Math.Max(0, filas.Count - 120)).ToList();
        var seleccion = ultimas.Select((f, i) => (f, i)).Where(x => x.i >= ultimas.Count - 30 || x.i % 5 == 0).Select(x => x.f).ToList();
        sb.AppendLine(TablaClave(seleccion, clave, procesos));
        sb.AppendLine();

        // 8. Contexto de alertas
        var alertas = eventos.Where(e => e.Length >= 5 && e[1] == "alerta").Take(5).ToList();
        if (alertas.Count > 0)
        {
            sb.AppendLine("## Contexto de las alertas (30 s antes y 30 s después, cada 5 s)");
            foreach (var a in alertas)
            {
                var t = Fecha(a[0]);
                if (!t.HasValue) continue;
                var ventana = filas.Where(f => Fecha(f[0]) is DateTime h && Math.Abs((h - t.Value).TotalSeconds) <= 30)
                    .Where((f, i) => i % 5 == 0).ToList();
                sb.AppendLine();
                sb.AppendLine($"### {a[0]} · {Recortar(a[4], 150)}");
                sb.AppendLine();
                sb.AppendLine(TablaClave(ventana, clave, procesos));
            }
            sb.AppendLine();
        }

        var texto = sb.ToString();
        return anonimizar ? Anonimizar(texto) : texto;
    }

    /// <summary>Busca la sesión anterior a la actual y le genera el resumen si aún no lo tiene.</summary>
    public static string? GenerarParaAnterior(string raiz, string carpetaActual, bool anonimizar)
    {
        var anterior = Directory.EnumerateDirectories(raiz)
            .Where(d => !string.Equals(Path.GetFullPath(d), Path.GetFullPath(carpetaActual), StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
            .FirstOrDefault();
        if (anterior is null || File.Exists(Path.Combine(anterior, "resumen.md"))) return null;
        var ruta = Path.Combine(anterior, "resumen.md");
        File.WriteAllText(ruta, Generar(anterior, anonimizar), new UTF8Encoding(false));
        return ruta;
    }

    private static string ComoTermino(DateTime? inicio, DateTime? ultima, bool finOrdenado,
        out List<(DateTime Hora, CatalogoEventos.Tipo Tipo, string Detalle)> relevantes)
    {
        relevantes = [];
        if (!inicio.HasValue) return "No se puede saber: falta sesion.txt.";

        // Los eventos de un apagado brusco (41, 6008, 1001) se escriben en el arranque siguiente,
        // por eso se busca desde el inicio de la sesión hasta unos minutos después del arranque actual.
        var arranqueActual = DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        var hasta = ultima.HasValue && ultima.Value > arranqueActual ? DateTime.Now : arranqueActual.AddMinutes(15);
        var todos = CatalogoEventos.Leer(inicio.Value, hasta);
        int[] idsCierre = [1074, 6006, 6008, 41, 1001, 13];
        relevantes = todos.Where(e => idsCierre.Contains(e.Tipo.Id) && (!ultima.HasValue || e.Hora >= ultima.Value.AddMinutes(-10))).ToList();

        var bsod = relevantes.FirstOrDefault(e => e.Tipo.Id == 1001);
        if (bsod.Tipo != null) return $"**Pantallazo azul.** {Recortar(bsod.Detalle, 300)}";
        if (relevantes.Any(e => e.Tipo.Id is 41 or 6008))
            return "**Apagado inesperado**: corte de energía, botón de encendido mantenido o el PC se colgó. Windows no pudo cerrarse bien.";
        var pedido = relevantes.LastOrDefault(e => e.Tipo.Id == 1074);
        if (pedido.Tipo != null) return $"**Apagado o reinicio normal**, solicitado así: {Recortar(pedido.Detalle, 300)}";
        if (finOrdenado) return "**El servicio se detuvo de forma ordenada** (apagado normal o detenido a mano).";
        return "**No se pudo determinar.** No hay eventos de cierre de Windows ni cierre ordenado del servicio; puede que Windows no haya registrado el apagado o que falten permisos para leer el registro.";
    }

    private static string TablaProcesos(List<string[]> procesos)
    {
        if (procesos.Count < 2) return "Sin datos de procesos.";
        var cab = procesos[0];
        var stats = new Dictionary<(string Recurso, string Nombre), (int Segundos, double Max)>();
        foreach (var fila in procesos.Skip(1))
        {
            for (int c = 1; c < Math.Min(cab.Length, fila.Length); c++)
            {
                if (string.IsNullOrEmpty(fila[c])) continue;
                var recurso = cab[c].Split('_')[0].ToUpperInvariant();
                var (nombre, valor) = ParsearProceso(fila[c]);
                if (nombre is null) continue;
                var k = (recurso, nombre);
                var s = stats.GetValueOrDefault(k);
                stats[k] = (s.Segundos + 1, Math.Max(s.Max, valor));
            }
        }
        var sb = new StringBuilder();
        sb.AppendLine("| Recurso | Proceso | Segundos en el top | Pico |");
        sb.AppendLine("| --- | --- | --- | --- |");
        foreach (var recurso in new[] { "CPU", "GPU", "RAM" })
        {
            var unidad = recurso == "RAM" ? " MB" : " %";
            foreach (var kv in stats.Where(kv => kv.Key.Recurso == recurso).OrderByDescending(kv => kv.Value.Segundos).ThenByDescending(kv => kv.Value.Max).Take(5))
                sb.AppendLine($"| {recurso} | {kv.Key.Nombre} | {kv.Value.Segundos} | {F(kv.Value.Max)}{unidad} |");
        }
        return sb.ToString().TrimEnd();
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

    private static List<(string Etiqueta, int Indice)> IndicesClave(string[] cabecera, List<string[]> filas)
    {
        // Con gráfica integrada y dedicada hay "GPU ·" y "GPU2 ·": la principal es la que más consume.
        var gpu = GpuPrincipal(cabecera, filas);
        var lista = new List<(string, int)>();
        foreach (var (etiqueta, coincide) in ColumnasClave)
        {
            var i = Array.FindIndex(cabecera, n => coincide(n) && (gpu is null || !n.StartsWith("GPU", StringComparison.Ordinal) || n.StartsWith(gpu + " ·", StringComparison.Ordinal)));
            if (i > 0) lista.Add((etiqueta, i));
        }
        return lista;
    }

    private static string? GpuPrincipal(string[] cabecera, List<string[]> filas)
    {
        var prefijos = cabecera.Where(n => n.StartsWith("GPU", StringComparison.Ordinal) && n.Contains(" ·"))
            .Select(n => n[..n.IndexOf(" ·", StringComparison.Ordinal)]).Distinct().ToList();
        if (prefijos.Count <= 1) return prefijos.FirstOrDefault();
        double Puntos(string p)
        {
            double max = -1;
            for (int c = 0; c < cabecera.Length; c++)
            {
                if (!cabecera[c].StartsWith(p + " ·", StringComparison.Ordinal)) continue;
                var peso = cabecera[c].EndsWith("[W]") ? 1000 : cabecera[c].Contains("GPU Core [°C]") ? 1 : 0;
                if (peso == 0) continue;
                foreach (var f in filas)
                    if (c < f.Length && Numero(f[c]) is double v) max = Math.Max(max, v * peso);
            }
            return max;
        }
        return prefijos.OrderByDescending(Puntos).First();
    }

    private static string TablaClave(List<string[]> filas, List<(string Etiqueta, int Indice)> clave, List<string[]> procesos)
    {
        if (filas.Count == 0) return "Sin muestras en este tramo.";
        // El proceso que más CPU y GPU usaba en cada segundo, para saber quién provocaba qué.
        var topPorHora = new Dictionary<string, (string Cpu, string Gpu)>();
        if (procesos.Count > 1)
        {
            var cab = procesos[0];
            int iCpu = Array.IndexOf(cab, "cpu_1 [%]"), iGpu = Array.IndexOf(cab, "gpu_1 [%]");
            foreach (var f in procesos.Skip(1))
                topPorHora[f[0]] = (iCpu > 0 && iCpu < f.Length ? f[iCpu] : "", iGpu > 0 && iGpu < f.Length ? f[iGpu] : "");
        }
        var sb = new StringBuilder();
        sb.AppendLine("| Hora | " + string.Join(" | ", clave.Select(c => c.Etiqueta)) + " | Top CPU | Top GPU |");
        sb.AppendLine("| --- | " + string.Join(" | ", clave.Select(_ => "---")) + " | --- | --- |");
        foreach (var f in filas)
        {
            var top = topPorHora.GetValueOrDefault(f[0]);
            var hora = f[0].Length >= 19 ? f[0][11..] : f[0];
            sb.AppendLine($"| {hora} | " + string.Join(" | ", clave.Select(c => f[c.Indice])) + $" | {top.Cpu} | {top.Gpu} |");
        }
        return sb.ToString().TrimEnd();
    }

    private static string Anonimizar(string texto)
    {
        var usuario = Environment.UserName;
        var equipo = Environment.MachineName;
        var perfil = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(perfil)) texto = texto.Replace(perfil, @"C:\Users\<usuario>", StringComparison.OrdinalIgnoreCase);
        texto = System.Text.RegularExpressions.Regex.Replace(texto, @"C:\\Users\\[^\\;|\r\n]+", @"C:\Users\<usuario>",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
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
        foreach (var e in eventos.Where(e => e.Length >= 5 && e[1] == "arranque-repeticiones" && e[2] == nombre && e[4].Contains("(" + tipo + ")")))
        {
            var m = System.Text.RegularExpressions.Regex.Match(e[4], @"^(\d+) arranques");
            if (m.Success) total += int.Parse(m.Groups[1].Value, Inv);
        }
        return total > 0 ? total : porDefecto;
    }

    private static int VecesSinDatos(string[] e)
    {
        var m = System.Text.RegularExpressions.Regex.Match(e[4], @"; (\d+) arranques así");
        return m.Success ? int.Parse(m.Groups[1].Value, Inv) : 1;
    }

    private static string Etiqueta(string tipo) => tipo switch
    {
        "evento" => "Windows",
        "alerta" => "ALERTA",
        "alerta-fin" => "fin de alerta",
        "arranque-sospechoso" => "ARRANQUE SOSPECHOSO",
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
