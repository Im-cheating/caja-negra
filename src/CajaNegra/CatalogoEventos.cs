using System.Diagnostics.Eventing.Reader;

namespace CajaNegra;

/// <summary>Qué eventos de Windows importan y cómo se llaman en el informe.</summary>
public static class CatalogoEventos
{
    public sealed record Tipo(string Registro, string Proveedor, int Id, string Nombre);

    public static readonly Tipo[] Todos =
    [
        new("System", "Microsoft-Windows-Kernel-General", 12, "Windows arrancó"),
        new("System", "Microsoft-Windows-Kernel-General", 13, "Windows se apagó"),
        new("System", "User32", 1074, "Apagado o reinicio solicitado"),
        new("System", "EventLog", 6006, "Apagado limpio (registro detenido)"),
        new("System", "EventLog", 6008, "El apagado anterior fue inesperado"),
        new("System", "Microsoft-Windows-Kernel-Power", 41, "Reinicio sin apagado limpio (corte de energía o cuelgue)"),
        new("System", "Microsoft-Windows-Kernel-Power", 42, "Entrando en suspensión"),
        new("System", "Microsoft-Windows-Kernel-Power", 107, "Reanudación desde suspensión"),
        new("System", "Microsoft-Windows-Power-Troubleshooter", 1, "Salió de suspensión"),
        new("System", "Microsoft-Windows-WER-SystemErrorReporting", 1001, "Pantallazo azul"),
        new("System", "Microsoft-Windows-WHEA-Logger", 17, "Error de hardware corregido (WHEA)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 18, "Error de hardware grave (WHEA)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 19, "Error de hardware corregido (WHEA)"),
        new("System", "Microsoft-Windows-WHEA-Logger", 47, "Error de hardware corregido (WHEA)"),
        new("System", "Display", 4101, "Reinicio del driver de la GPU"),
        new("Application", "Application Error", 1000, "Programa se cerró con error"),
        new("Application", "Application Hang", 1002, "Programa colgado"),
    ];

    public static Tipo? Buscar(string registro, string? proveedor, int id) =>
        Todos.FirstOrDefault(t => t.Registro == registro && t.Id == id
            && string.Equals(t.Proveedor, proveedor, StringComparison.OrdinalIgnoreCase));

    /// <summary>XPath para un registro, opcionalmente limitado a un rango de tiempo (UTC).</summary>
    public static string Consulta(string registro, DateTime? desdeUtc = null, DateTime? hastaUtc = null)
    {
        var ids = string.Join(" or ", Todos.Where(t => t.Registro == registro).Select(t => t.Id).Distinct().Select(i => $"EventID={i}"));
        var tiempo = "";
        if (desdeUtc.HasValue)
            tiempo += $" and TimeCreated[@SystemTime>='{desdeUtc.Value:yyyy-MM-ddTHH:mm:ss.fffZ}']";
        if (hastaUtc.HasValue)
            tiempo += $" and TimeCreated[@SystemTime<='{hastaUtc.Value:yyyy-MM-ddTHH:mm:ss.fffZ}']";
        return $"*[System[({ids}){tiempo}]]";
    }

    public static string Describir(EventRecord r)
    {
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

    /// <summary>Lee los eventos ya guardados entre dos instantes (para saber cómo terminó una sesión).</summary>
    public static List<(DateTime Hora, Tipo Tipo, string Detalle)> Leer(DateTime desdeLocal, DateTime hastaLocal)
    {
        var lista = new List<(DateTime, Tipo, string)>();
        foreach (var registro in new[] { "System", "Application" })
        {
            try
            {
                var consulta = new EventLogQuery(registro, PathType.LogName,
                    Consulta(registro, desdeLocal.ToUniversalTime(), hastaLocal.ToUniversalTime()));
                using var lector = new EventLogReader(consulta);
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
            catch { /* sin permisos o registro no disponible */ }
        }
        return lista.OrderBy(e => e.Item1).ToList();
    }
}
