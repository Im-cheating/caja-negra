using System.Diagnostics.Eventing.Reader;

namespace CajaNegra;

/// <summary>Escucha en vivo los registros System y Application y anota los eventos que importan.</summary>
public sealed class LectorEventos(Bitacora bitacora, ILogger<LectorEventos> log) : IDisposable
{
    private readonly List<EventLogWatcher> _vigilantes = [];
    private readonly Dictionary<string, (DateTime Ultimo, int Callados)> _repetidos = [];

    public void Iniciar()
    {
        foreach (var registro in new[] { "System", "Application" })
        {
            try
            {
                var w = new EventLogWatcher(new EventLogQuery(null, PathType.LogName, CatalogoEventos.Consulta(registro)));
                w.EventRecordWritten += (_, e) => Procesar(registro, e);
                w.Enabled = true;
                _vigilantes.Add(w);
            }
            catch (Exception e)
            {
                log.LogWarning(e, L.T("No se pudo vigilar el registro {Registro}", "Could not watch the {Registro} log"), registro);
                // También en eventos.csv, para que el informe diga que faltan esos eventos (clave fija + motivo).
                bitacora.Anotar(DateTime.Now, "sesion", "CajaNegra", "", $"Registro {registro} NO disponible: {e.Message}");
            }
        }
    }

    private void Procesar(string registro, EventRecordWrittenEventArgs e)
    {
        try
        {
            using var r = e.EventRecord;
            if (r is null) return;
            var tipo = CatalogoEventos.Buscar(registro, r.ProviderName, r.Id);
            if (tipo is null) return;
            var hora = r.TimeCreated ?? DateTime.Now;
            var clave = $"{r.ProviderName} {r.Id}";
            // El mismo evento repetido (un disco que falla, un WHEA corregido) se anota como mucho una vez por minuto.
            int callados;
            lock (_repetidos)
            {
                var (ultimo, c) = _repetidos.GetValueOrDefault(clave);
                if (ultimo != default && (hora - ultimo).TotalSeconds < 60) { _repetidos[clave] = (ultimo, c + 1); return; }
                _repetidos[clave] = (hora, 0);
                callados = c;
            }
            var detalle = CatalogoEventos.Describir(r);
            if (callados > 0) detalle = L.T($"(+{callados} repeticiones en el minuto anterior) ", $"(+{callados} repeats in the previous minute) ") + detalle;
            bitacora.Anotar(hora, "evento", tipo.Nombre, clave, detalle);
        }
        catch (Exception ex)
        {
            log.LogDebug(ex, "Evento no procesado");
        }
    }

    public void Dispose()
    {
        foreach (var w in _vigilantes)
        {
            try { w.Enabled = false; w.Dispose(); } catch { }
        }
    }
}
