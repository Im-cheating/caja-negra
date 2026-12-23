using System.Diagnostics.Eventing.Reader;

namespace CajaNegra;

/// <summary>Escucha en vivo los registros System y Application y anota los eventos que importan.</summary>
public sealed class LectorEventos(Bitacora bitacora, ILogger<LectorEventos> log) : IDisposable
{
    private readonly List<EventLogWatcher> _vigilantes = [];

    public void Iniciar()
    {
        foreach (var registro in new[] { "System", "Application" })
        {
            try
            {
                var w = new EventLogWatcher(new EventLogQuery(registro, PathType.LogName, CatalogoEventos.Consulta(registro)));
                w.EventRecordWritten += (_, e) => Procesar(registro, e);
                w.Enabled = true;
                _vigilantes.Add(w);
            }
            catch (Exception e)
            {
                log.LogWarning(e, "No se pudo vigilar el registro {Registro}", registro);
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
            bitacora.Anotar(r.TimeCreated ?? DateTime.Now, "evento", tipo.Nombre, $"{r.ProviderName} {r.Id}", CatalogoEventos.Describir(r));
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
