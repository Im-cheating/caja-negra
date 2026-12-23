using System.Diagnostics.Eventing.Reader;

namespace CajaNegra;

/// <summary>Qué eventos de Windows importan y cómo se llaman en el informe.</summary>
public static class CatalogoEventos
{
    /// <summary>Un tipo de evento. Proveedor admite alternativas separadas por "|" (el nombre cambia entre versiones de Windows).</summary>
    public sealed record Tipo(string Registro, string Proveedor, int Id, string Es, string En)
    {
        public string Nombre => L.T(Es, En);
    }

    public static readonly Tipo[] Todos =
    [
        new("System", "Microsoft-Windows-Kernel-General", 12, "Windows arrancó", "Windows started"),
        new("System", "Microsoft-Windows-Kernel-General", 13, "Windows se apagó", "Windows shut down"),
        new("System", "User32", 1074, "Apagado o reinicio solicitado", "Shutdown or restart requested"),
        new("System", "EventLog", 6006, "Apagado limpio (registro detenido)", "Clean shutdown (event log stopped)"),
        new("System", "EventLog", 6008, "El apagado anterior fue inesperado", "The previous shutdown was unexpected"),
        new("System", "Microsoft-Windows-Kernel-Power", 41, "Reinicio sin apagado limpio", "Restart without a clean shutdown"),
        new("System", "Microsoft-Windows-Kernel-Power", 42, "Entrando en suspensión", "Entering sleep"),
        new("System", "Microsoft-Windows-Kernel-Power", 107, "Reanudación desde suspensión", "Resumed from sleep"),
        new("System", "Microsoft-Windows-Power-Troubleshooter", 1, "Salió de suspensión", "Woke from sleep"),
        new("System", "Microsoft-Windows-Kernel-Boot", 27, "Tipo de arranque", "Boot type"),
        new("System", "Microsoft-Windows-WER-SystemErrorReporting|BugCheck", 1001, "Pantallazo azul", "Blue screen (BSOD)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 1, "Error de hardware (WHEA)", "Hardware error (WHEA)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 17, "Error de hardware corregido (WHEA)", "Corrected hardware error (WHEA)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 18, "Error de hardware grave (WHEA)", "Fatal hardware error (WHEA)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 19, "Error de hardware corregido (WHEA)", "Corrected hardware error (WHEA)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 20, "Error de hardware grave (WHEA)", "Fatal hardware error (WHEA)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 46, "Error de hardware grave (WHEA)", "Fatal hardware error (WHEA)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 47, "Error de hardware corregido (WHEA)", "Corrected hardware error (WHEA)"),
        new("System", "Display", 4101, "Reinicio del driver de la GPU", "GPU driver reset (TDR)"),
        new("System", "nvlddmkm", 13, "Error del driver de NVIDIA", "NVIDIA driver error"),
        new("System", "nvlddmkm", 14, "Error del driver de NVIDIA", "NVIDIA driver error"),
        new("System", "nvlddmkm", 153, "La GPU NVIDIA dejó de responder y se reinició", "NVIDIA GPU stopped responding and was reset"),
        new("System", "disk", 7, "Bloque defectuoso en un disco", "Bad block on a disk"),
        new("System", "disk", 11, "Error del controlador de disco", "Disk controller error"),
        new("System", "disk", 51, "Error de paginación en un disco", "Paging error on a disk"),
        new("System", "disk", 153, "Operación de disco reintentada", "Disk I/O operation retried"),
        new("System", "stornvme|storahci", 11, "Error del controlador de almacenamiento", "Storage controller error"),
        new("System", "stornvme|storahci", 129, "El disco dejó de responder y se reinició", "Disk stopped responding and was reset"),
        new("System", "Ntfs|Microsoft-Windows-Ntfs", 55, "Sistema de archivos dañado", "File system corruption"),
        new("System", "volmgr", 161, "No se pudo crear el volcado de memoria", "Crash dump could not be created"),
        new("System", "volmgr", 162, "Volcado de memoria creado", "Crash dump created"),
        new("System", "Microsoft-Windows-Kernel-Processor-Power", 37, "La CPU va más lenta por límite del firmware (calor o energía)", "CPU slowed down by firmware limit (heat or power)"),
        new("System", "Microsoft-Windows-Resource-Exhaustion-Detector", 2004, "Memoria casi agotada", "Low virtual memory"),
        new("Application", "Application Error", 1000, "Programa se cerró con error", "Program crashed"),
        new("Application", "Application Hang", 1002, "Programa colgado", "Program hung"),
        new("Application", ".NET Runtime", 1025, "Programa .NET cerrado por un error", ".NET program crashed"),
        new("Application", ".NET Runtime", 1026, "Programa .NET cerrado por un error no controlado", ".NET program crashed (unhandled exception)"),
    ];

    public static Tipo? Buscar(string registro, string? proveedor, int id) =>
        Todos.FirstOrDefault(t => t.Registro == registro && t.Id == id
            && t.Proveedor.Split('|').Any(p => string.Equals(p, proveedor, StringComparison.OrdinalIgnoreCase)));

    /// <summary>XPath para un registro, opcionalmente limitado a un rango de tiempo (UTC).</summary>
    /// <summary>Windows acepta como mucho 23 "EventID=" por Select: se agrupan de 10 en 10 en una consulta estructurada.</summary>
    public const int IdsPorSelect = 10;

    /// <summary>
    /// Consulta estructurada (QueryList) para EventLogQuery con ruta null. Cada Select lleva como mucho
    /// IdsPorSelect identificadores; los proveedores se filtran después con Buscar.
    /// </summary>
    public static string Consulta(string registro, DateTime? desdeUtc = null, DateTime? hastaUtc = null)
    {
        var tiempo = "";
        if (desdeUtc.HasValue)
            tiempo += $" and TimeCreated[@SystemTime&gt;='{desdeUtc.Value:yyyy-MM-ddTHH:mm:ss.fffZ}']";
        if (hastaUtc.HasValue)
            tiempo += $" and TimeCreated[@SystemTime&lt;='{hastaUtc.Value:yyyy-MM-ddTHH:mm:ss.fffZ}']";
        var ids = Todos.Where(t => t.Registro == registro).Select(t => t.Id).Distinct().Order().ToList();
        var selects = ids.Chunk(IdsPorSelect).Select(g =>
            $"<Select Path=\"{registro}\">*[System[({string.Join(" or ", g.Select(i => $"EventID={i}"))}){tiempo}]]</Select>");
        return $"<QueryList><Query Id=\"0\" Path=\"{registro}\">{string.Concat(selects)}</Query></QueryList>";
    }

    public static string Describir(EventRecord r)
    {
        // Kernel-Power 41: el texto de Windows es genérico; los datos dicen la causa probable.
        if (r.Id == 41 && string.Equals(r.ProviderName, "Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase))
        {
            var d = Datos(r);
            var bug = ConvertirNumero(d.GetValueOrDefault("BugcheckCode"));
            var boton = ConvertirNumero(d.GetValueOrDefault("PowerButtonTimestamp"));
            var dormido = d.GetValueOrDefault("SleepInProgress");
            return $"BugcheckCode=0x{bug:X}; PowerButtonTimestamp={boton}; SleepInProgress={dormido ?? "?"}";
        }
        // Kernel-Boot 27: BootType 0 = arranque en frío, 1 = "inicio rápido" (híbrido), 2 = vuelta de hibernación.
        if (r.Id == 27 && string.Equals(r.ProviderName, "Microsoft-Windows-Kernel-Boot", StringComparison.OrdinalIgnoreCase))
        {
            var tipo = ConvertirNumero(Datos(r).GetValueOrDefault("BootType"));
            return $"BootType={tipo} ("
                + (tipo switch { 0 => L.T("arranque en frío", "cold boot"), 1 => L.T("inicio rápido", "Fast Startup"), 2 => L.T("vuelta de hibernación", "resume from hibernation"), _ => "?" })
                + ")";
        }
        try
        {
            var texto = r.FormatDescription();
            if (!string.IsNullOrWhiteSpace(texto)) return texto;
        }
        catch { }
        try
        {
            return string.Join(" | ", r.Properties.Select(p => p.Value?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        catch { return ""; }
    }

    /// <summary>Los campos con nombre del evento (EventData/Data Name=…).</summary>
    public static Dictionary<string, string> Datos(EventRecord r)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var xml = System.Xml.Linq.XDocument.Parse(r.ToXml());
            foreach (var e in xml.Descendants().Where(e => e.Name.LocalName == "Data"))
                if (e.Attribute("Name")?.Value is string n) d[n] = e.Value;
        }
        catch { }
        return d;
    }

    public static ulong ConvertirNumero(string? s) =>
        s is null ? 0 : s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? (ulong.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out var h) ? h : 0)
            : (ulong.TryParse(s, out var v) ? v : 0);

    /// <summary>Lee los eventos ya guardados entre dos instantes (para saber cómo terminó una sesión).</summary>
    public static List<(DateTime Hora, Tipo Tipo, string Detalle)> Leer(DateTime desdeLocal, DateTime hastaLocal) => Leer(desdeLocal, hastaLocal, out _, out _);

    /// <param name="leido">true si se pudo leer el registro System (aunque no haya eventos).</param>
    /// <param name="error">Si no se pudo leer System, el motivo.</param>
    public static List<(DateTime Hora, Tipo Tipo, string Detalle)> Leer(DateTime desdeLocal, DateTime hastaLocal, out bool leido, out string? error)
    {
        leido = false;
        error = null;
        var lista = new List<(DateTime, Tipo, string)>();
        foreach (var registro in new[] { "System", "Application" })
        {
            try
            {
                var consulta = new EventLogQuery(null, PathType.LogName,
                    Consulta(registro, desdeLocal.ToUniversalTime(), hastaLocal.ToUniversalTime()));
                using var lector = new EventLogReader(consulta);
                if (registro == "System") leido = true;
                for (var r = lector.ReadEvent(); r != null; r = lector.ReadEvent())
                {
                    using (r)
                    {
                        var tipo = Buscar(registro, r.ProviderName, r.Id);
                        if (tipo is null || r.TimeCreated is null) continue;
                        lista.Add((r.TimeCreated.Value, tipo, Describir(r)));
                    }
                }
            }
            catch (Exception e) { if (registro == "System") error = e.Message; /* sin permisos, registro no disponible o consulta rechazada */ }
        }
        return lista.OrderBy(e => e.Item1).ToList();
    }
}
