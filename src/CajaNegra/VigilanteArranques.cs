using System.Collections.Concurrent;
using System.Diagnostics;
using System.Management;

namespace CajaNegra;

/// <summary>
/// Anota los programas que arrancan: ruta, proceso padre y firma digital.
/// Para no llenar el archivo, cada ejecutable se anota una sola vez por sesión (con el recuento al cerrarla);
/// los que no tienen firma válida se marcan como sospechosos y se vuelven a anotar cada 10 minutos si se repiten. Los que se cierran
/// antes de poder leerlos se anotan como "arranque-sin-datos", agrupados cada 30 minutos.
/// </summary>
public sealed class VigilanteArranques(Bitacora bitacora, ILogger<VigilanteArranques> log) : IDisposable
{
    /// <summary>Texto que se escribe en eventos.csv cuando la vigilancia funciona; el resumen lo busca.</summary>
    public const string MarcaActiva = "Vigilancia de arranques activa";

    private ManagementEventWatcher? _vigilante;
    private bool _activa;
    private string? _error;

    /// <summary>Escribe en eventos.csv si la vigilancia funciona (al empezar cada sesión). El texto es una marca fija.</summary>
    public void AnotarEstado() =>
        bitacora.Anotar(DateTime.Now, "sesion", "CajaNegra", "", _activa ? MarcaActiva : "Vigilancia de arranques NO disponible: " + (_error ?? "?"));
    private readonly ConcurrentDictionary<string, byte> _vistos = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _rutasPorNombre = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTime> _ultimaRepeticion = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime Ultima, int Veces)> _sinDatos = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string Nombre, string Tipo, int Veces, DateTime Primera, DateTime Ultima)> _cuenta = new(StringComparer.OrdinalIgnoreCase);

    public void Iniciar()
    {
        try
        {
            _vigilante = new ManagementEventWatcher(new EventQuery("WQL", "SELECT * FROM Win32_ProcessStartTrace"));
            _vigilante.EventArrived += (_, e) =>
            {
                var hora = DateTime.Now;
                int pid = Convert.ToInt32(e.NewEvent["ProcessID"]);
                int padre = Convert.ToInt32(e.NewEvent["ParentProcessID"]);
                var nombre = e.NewEvent["ProcessName"]?.ToString() ?? "?";
                // La ruta hay que leerla ya, antes de que el proceso termine; la firma se comprueba aparte.
                var ruta = Firma.RutaDeProceso(pid);
                var rutaPadre = Firma.RutaDeProceso(padre);
                ThreadPool.QueueUserWorkItem(_ => Anotar(hora, pid, padre, nombre, ruta, rutaPadre));
            };
            _vigilante.Start();
            _activa = true;
            AnotarEstado();
        }
        catch (Exception e)
        {
            log.LogWarning(e, L.T("No se pudo vigilar el arranque de programas (¿falta ejecutar como administrador?)", "Could not watch program starts (not running as administrator?)"));
            _error = e.Message;
            AnotarEstado();
        }
    }

    private void Anotar(DateTime hora, int pid, int padre, string nombre, string? ruta, string? rutaPadre)
    {
        try
        {
            bool deducida = false;
            if (ruta is null)
            {
                ruta = DeducirRuta(nombre, rutaPadre);
                deducida = ruta is not null;
            }
            else
            {
                _rutasPorNombre[nombre] = ruta;
            }

            string nombrePadre = rutaPadre is null ? "?" : Path.GetFileName(rutaPadre);
            if (nombrePadre == "?")
                try { using var p = Process.GetProcessById(padre); nombrePadre = p.ProcessName + ".exe"; } catch { }

            if (ruta is null)
            {
                // El programa se cerró antes de poder leerlo. No se sabe si es bueno o malo: se anota aparte,
                // sin llamarlo sospechoso, y agrupado para que uno que se repite cada pocos segundos no llene el archivo.
                AnotarSinDatos(hora, nombre, pid, L.T($"padre={nombrePadre} ({padre})", $"parent={nombrePadre} ({padre})"));
                return;
            }

            // La propia Caja negra no lleva firma: se reconoce por su ruta exacta y no se marca.
            bool propia = Firma.EsteProgramaRuta is string yo && string.Equals(ruta, yo, StringComparison.OrdinalIgnoreCase);
            var firma = propia ? new Firma.Resultado(true, L.T("Caja negra (este programa)", "Caja negra (this program)")) : Firma.Verificar(ruta);
            bool rara = !propia && Firma.EsRutaSospechosa(ruta, firma.Firmado);
            // Sospechoso = sin firma válida. Con firma válida, una carpeta inusual (Temp, Descargas) solo se anota.
            bool sospechoso = !firma.Firmado;
            var clave = (deducida ? "deducida:" : "") + ruta;
            var tipo = sospechoso ? "arranque-sospechoso" : deducida ? "arranque-deducido" : "arranque";
            _cuenta.AddOrUpdate(clave, (nombre, tipo, 1, hora, hora), (_, c) => (c.Nombre, c.Tipo, c.Veces + 1, c.Primera, hora));
            if (!_vistos.TryAdd(clave, 0) && !(sospechoso && DebeRepetir(clave, hora))) return;

            if (deducida)
            {
                // No se sabe si el proceso era de verdad ese archivo: un programa malo breve podría llamarse "svchost.exe".
                // Se anota aparte y la firma se da como la del archivo supuesto, no como comprobada.
                bitacora.Anotar(hora, sospechoso ? "arranque-sospechoso" : "arranque-deducido", nombre, pid.ToString(),
                    L.T($"se cerró antes de leer su ruta; ruta supuesta={ruta}; padre={nombrePadre} ({padre}); "
                        + $"firma del archivo supuesto={firma.Editor} (no comprobado que fuera ese archivo)" + (rara ? "; carpeta inusual" : ""),
                        $"exited before its path could be read; assumed path={ruta}; parent={nombrePadre} ({padre}); "
                        + $"signature of the assumed file={firma.Editor} (not verified to be that file)" + (rara ? "; unusual folder" : "")));
                return;
            }

            bitacora.Anotar(hora, sospechoso ? "arranque-sospechoso" : "arranque", nombre, pid.ToString(),
                L.T($"ruta={ruta}; padre={nombrePadre} ({padre}); firma={firma.Editor}" + (rara ? "; carpeta inusual" : ""),
                    $"path={ruta}; parent={nombrePadre} ({padre}); signature={firma.Editor}" + (rara ? "; unusual folder" : "")));
        }
        catch (Exception e)
        {
            log.LogDebug(e, "Arranque no anotado");
        }
    }

    /// <summary>Si el proceso ya terminó: la ruta del padre si es el mismo programa, una vista antes o uno vivo con el mismo nombre.</summary>
    private string? DeducirRuta(string nombre, string? rutaPadre)
    {
        if (rutaPadre != null && string.Equals(Path.GetFileName(rutaPadre), nombre, StringComparison.OrdinalIgnoreCase))
            return rutaPadre;
        if (_rutasPorNombre.TryGetValue(nombre, out var vista)) return vista;
        try
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(nombre)))
                using (p)
                    if (Firma.RutaDeProceso(p.Id) is string r) { _rutasPorNombre[nombre] = r; return r; }
        }
        catch { }
        return null;
    }

    /// <summary>Un programa sospechoso que se repite se vuelve a anotar como mucho cada 10 minutos.</summary>
    private bool DebeRepetir(string clave, DateTime hora)
    {
        var ultima = _ultimaRepeticion.GetValueOrDefault(clave);
        if (hora - ultima < TimeSpan.FromMinutes(10)) return false;
        _ultimaRepeticion[clave] = hora;
        return true;
    }

    private void AnotarSinDatos(DateTime hora, string nombre, int pid, string detalle)
    {
        int veces;
        lock (_sinDatos)
        {
            var (ultima, acumuladas) = _sinDatos.GetValueOrDefault(nombre);
            acumuladas++;
            if (ultima != default && hora - ultima < TimeSpan.FromMinutes(30))
            {
                _sinDatos[nombre] = (ultima, acumuladas);
                return;
            }
            _sinDatos[nombre] = (hora, 0);
            veces = acumuladas;
        }
        bitacora.Anotar(hora, "arranque-sin-datos", nombre, pid.ToString(),
            L.T($"se cerró antes de poder leer su ruta y su firma; {detalle}", $"exited before its path and signature could be read; {detalle}")
            + (veces > 1 ? L.T($"; {veces} arranques así desde la anotación anterior", $"; {veces} starts like this since the previous entry") : ""));
    }

    public void Dispose()
    {
        try { _vigilante?.Stop(); _vigilante?.Dispose(); } catch { }
        VolcarCuentas();
    }

    /// <summary>
    /// Al cerrar una sesión: escribe cuántas veces arrancó cada programa y empieza a contar de cero,
    /// para que la sesión siguiente vuelva a anotar cada programa la primera vez que arranque.
    /// </summary>
    public void VolcarCuentas()
    {
        try
        {
            foreach (var (clave, c) in _cuenta.Where(kv => kv.Value.Veces > 1))
                bitacora.Anotar(DateTime.Now, "arranque-repeticiones", c.Nombre, "",
                    L.T($"{c.Veces} arranques ({c.Tipo}); primera {c.Primera:yyyy-MM-dd HH:mm:ss}; última {c.Ultima:yyyy-MM-dd HH:mm:ss}; {clave}",
                        $"{c.Veces} starts ({c.Tipo}); first {c.Primera:yyyy-MM-dd HH:mm:ss}; last {c.Ultima:yyyy-MM-dd HH:mm:ss}; {clave}"));
            lock (_sinDatos)
                foreach (var (nombre, s) in _sinDatos.Where(kv => kv.Value.Veces > 0))
                    bitacora.Anotar(DateTime.Now, "arranque-sin-datos", nombre, "", L.T($"cierre de sesión; {s.Veces} arranques así desde la anotación anterior", $"session closed; {s.Veces} starts like this since the previous entry"));
        }
        catch { }
        _cuenta.Clear();
        _vistos.Clear();
        _ultimaRepeticion.Clear();
        lock (_sinDatos) _sinDatos.Clear();
    }
}
