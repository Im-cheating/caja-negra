using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Options;

namespace CajaNegra;

/// <summary>
/// El bucle principal: cada segundo lee sensores y procesos y escribe una fila en cada CSV.
/// Cierra la sesión y abre otra si hubo un hueco largo sin muestras (suspensión, hibernación o
/// "inicio rápido" de Windows, que al apagar hiberna los servicios) y cada HorasMaxSesion.
/// </summary>
public sealed class Registrador(
    Sesion sesion,
    LectorSensores sensores,
    LectorProcesos procesos,
    LectorEventos eventos,
    VigilanteArranques arranques,
    Alertas alertas,
    Bitacora bitacora,
    IOptions<Opciones> opciones,
    ILogger<Registrador> log) : BackgroundService
{
    private const string FormatoHora = "yyyy-MM-dd HH:mm:ss";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private EscritorCsv? _csvSensores;
    private EscritorCsv? _csvProcesos;

    /// <summary>true si el servicio cayó por un error: Program.cs termina con código 1.</summary>
    public static bool Fallo { get; private set; }

    /// <summary>
    /// Reloj para medir huecos e intervalos. Environment.TickCount64 (GetTickCount64) no cambia con la hora
    /// local (cambio de horario, reloj adelantado o atrasado) y sí cuenta el tiempo en suspensión e hibernación.
    /// DateTime.Now se usa solo para lo que se escribe.
    /// </summary>
    private static long Reloj() => Environment.TickCount64;

    private long _inicioSesionMs;
    private bool _sinSesion;          // la sesión nueva no se pudo abrir: se reintenta
    private long _ultimoReintentoMs;

    protected override async Task ExecuteAsync(CancellationToken parar)
    {
        var op = opciones.Value;
        string claveFin = "ordenado";
        string motivoFin = L.T("el servicio se detuvo de forma ordenada", "the service stopped cleanly");
        try
        {
            sensores.Abrir();
            procesos.Medir(); // primera lectura: solo fija la referencia para calcular porcentajes
            // Primero la sesión ("Inicio de la sesión"), luego los vigilantes, que anotan en ella.
            AbrirArchivosSesion(primera: true);
            eventos.Iniciar();
            if (op.RegistrarArranques) arranques.Iniciar();
            _inicioSesionMs = Reloj();

            using var reloj = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(250, op.IntervaloMs)));
            long ultimaMs = Reloj();
            var ultimaHora = DateTime.Now;
            long ultimaComprobacionDiscoMs = long.MinValue / 2;
            bool sinEspacio = false;

            while (await reloj.WaitForNextTickAsync(parar))
            {
                long ahoraMs = Reloj();
                var ahora = DateTime.Now;

                if (_sinSesion)
                {
                    if (ahoraMs - _ultimoReintentoMs < 30_000) continue;
                    if (!AbrirSesionNueva(ahoraMs)) continue;
                    ultimaMs = ahoraMs; ultimaHora = ahora;
                }

                switch (Planificador.Decidir(ahoraMs, ultimaMs, _inicioSesionMs, ABateria(), op))
                {
                    case Planificador.Paso.Hueco:
                        // Hueco largo: el PC estuvo suspendido o hibernado (también el "apagado" con inicio rápido).
                        var segundos = (ahoraMs - ultimaMs) / 1000.0;
                        Rotar(ultimaHora, "hueco", L.T(
                            $"sin muestras durante {segundos.ToString("0", Inv)} s",
                            $"no samples for {segundos.ToString("0", Inv)} s"), ahoraMs);
                        ultimaMs = ahoraMs; ultimaHora = ahora;
                        continue;
                    case Planificador.Paso.Rotar:
                        Rotar(ahora, "rotacion", L.T($"la sesión llegó a {op.HorasMaxSesion} h", $"the session reached {op.HorasMaxSesion} h"), ahoraMs);
                        if (_sinSesion) continue;
                        break;
                    case Planificador.Paso.Saltar:
                        // Portátil a batería: menos muestras para gastar menos.
                        continue;
                }
                ultimaMs = ahoraMs; ultimaHora = ahora;

                // Poco espacio en disco: se deja de grabar hasta que vuelva a haber.
                if (ahoraMs - ultimaComprobacionDiscoMs >= 60_000)
                {
                    ultimaComprobacionDiscoMs = ahoraMs;
                    bool falta = EspacioLibreMB(op.CarpetaSalida) is long libre && op.MinLibreMB > 0 && libre < op.MinLibreMB;
                    if (falta != sinEspacio)
                    {
                        sinEspacio = falta;
                        bitacora.Anotar(ahora, falta ? "pausa" : "reanudacion", "CajaNegra", "", falta
                            ? L.T($"Grabación en pausa: queda menos de {op.MinLibreMB} MB libres", $"Recording paused: less than {op.MinLibreMB} MB free")
                            : L.T("Grabación reanudada: vuelve a haber espacio", "Recording resumed: free space is back"));
                    }
                }
                if (sinEspacio) continue;

                TomarMuestra(ahora, parar);
            }
        }
        catch (OperationCanceledException) when (parar.IsCancellationRequested)
        {
            // Parada normal del servicio.
        }
        catch (Exception e)
        {
            // Error que no se pudo absorber: se cierra la sesión y el proceso termina con código 1
            // para que Windows lo reinicie (acciones de recuperación del servicio).
            Fallo = true;
            claveFin = "error";
            motivoFin = L.T("el servicio se cerró por un error: ", "the service stopped because of an error: ") + e.Message;
            log.LogCritical(e, L.T("Error grave: la Caja negra se cierra para que Windows la reinicie", "Fatal error: Caja negra exits so Windows restarts it"));
        }
        finally
        {
            try { eventos.Dispose(); } catch { }
            try { arranques.Dispose(); } catch { }
            if (!_sinSesion) CerrarSesion(DateTime.Now, claveFin, motivoFin);
            try { bitacora.Dispose(); } catch { }
            try { sensores.Dispose(); } catch { }
        }
        if (Fallo)
        {
            Environment.ExitCode = 1;
            // Como servicio, terminar sin avisar al administrador de servicios hace que aplique "reiniciar a los 5 s".
            // En consola basta con el código de salida (lo devuelve Program.cs).
            if (Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService()) Environment.Exit(1);
        }
    }

    private void TomarMuestra(DateTime ahora, CancellationToken parar)
    {
        var cronometro = Stopwatch.StartNew();
        var hora = ahora.ToString(FormatoHora, Inv);
        try
        {
            // Sensores y procesos no dependen entre sí: se leen a la vez.
            double msSensores = 0;
            var tareaSensores = Task.Run(() => { var t = Stopwatch.StartNew(); sensores.Actualizar(); msSensores = t.Elapsed.TotalMilliseconds; }, parar);
            var tProcesos = Stopwatch.StartNew();
            var muestra = procesos.Medir();
            var msProcesos = tProcesos.Elapsed.TotalMilliseconds;
            tareaSensores.Wait(parar);

            var columnas = sensores.Columnas;
            var valores = columnas.Select(c => { try { return c.Leer(); } catch { return null; } }).ToArray();
            alertas.Evaluar(ahora, columnas, valores, muestra);
            var duracion = cronometro.Elapsed.TotalMilliseconds;
            int n = opciones.Value.TopProcesos;

            _csvSensores?.EscribirFila(new[] { hora }
                .Concat(valores.Select(LectorSensores.Formatear))
                .Append(duracion.ToString("0", Inv))
                .Append(msSensores.ToString("0", Inv))
                .Append(msProcesos.ToString("0", Inv)));

            _csvProcesos?.EscribirFila(new[] { hora }
                .Concat(Rellenar(muestra.Cpu, n, "%"))
                .Concat(Rellenar(muestra.Gpu, n, "%"))
                .Concat(Rellenar(muestra.Ram, n, "MB")));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            log.LogError(e, L.T("Fallo al tomar la muestra de las {Hora}", "Failed to take the sample at {Hora}"), hora);
        }
    }

    /// <summary>Cierra la sesión actual, abre otra y genera el resumen de la que se cerró. Nunca lanza.</summary>
    private void Rotar(DateTime fin, string clave, string motivo, long ahoraMs)
    {
        var anterior = sesion.Carpeta;
        try { arranques.VolcarCuentas(); } catch (Exception e) { log.LogWarning(e, "VolcarCuentas"); }
        CerrarSesion(fin, clave, motivo);
        GenerarResumenEnSegundoPlano(anterior);
        AbrirSesionNueva(ahoraMs);
    }

    /// <summary>
    /// Abre la carpeta y los archivos de una sesión nueva. Si falla (disco lleno, carpeta bloqueada…),
    /// no se para el servicio: se anota y se reintenta cada 30 s.
    /// </summary>
    private bool AbrirSesionNueva(long ahoraMs)
    {
        _ultimoReintentoMs = ahoraMs;
        var antes = sesion.Carpeta;
        try
        {
            sesion.Nueva();
            bitacora.Reabrir();
            try { sensores.ReintentarFallidos(); } catch (Exception e) { log.LogWarning(e, "ReintentarFallidos"); }
            AbrirArchivosSesion(primera: false);
            _inicioSesionMs = ahoraMs;
            if (_sinSesion) log.LogInformation(L.T("Sesión nueva abierta: {Carpeta}", "New session opened: {Carpeta}"), sesion.Carpeta);
            _sinSesion = false;
            return true;
        }
        catch (Exception e)
        {
            if (!_sinSesion) log.LogError(e, L.T("No se pudo abrir la sesión nueva; se reintenta cada 30 s", "Could not open the new session; retrying every 30 s"));
            try { _csvSensores?.Dispose(); } catch { }
            try { _csvProcesos?.Dispose(); } catch { }
            _csvSensores = null; _csvProcesos = null;
            // Se borra la carpeta a medio crear en este intento (solo esa: es nueva, nadie más la usa),
            // para no dejar una carpeta vacía cada 30 s con el disco lleno.
            if (!string.Equals(sesion.Carpeta, antes, StringComparison.OrdinalIgnoreCase))
                try { if (Directory.Exists(sesion.Carpeta)) Directory.Delete(sesion.Carpeta, recursive: true); } catch { }
            _sinSesion = true;
            return false;
        }
    }

    /// <summary>
    /// Escribe la línea "Fin:" de sesion.txt. La clave entre corchetes es fija (ordenado, hueco, rotacion)
    /// para que el resumen sepa cómo terminó sin depender del idioma.
    /// </summary>
    private void CerrarSesion(DateTime fin, string clave, string motivo)
    {
        try
        {
            if (clave == "ordenado")
                bitacora.Anotar(DateTime.Now, "sesion", "CajaNegra", "", L.T("Fin ordenado de la sesión de registro", "Clean end of the recording session"));
            _csvSensores?.Dispose(); _csvSensores = null;
            _csvProcesos?.Dispose(); _csvProcesos = null;
            File.AppendAllText(sesion.Ruta("sesion.txt"),
                "Tiempo de lectura por componente:\n" + string.Join('\n', sensores.TiemposPorHardware()) + "\n"
                + $"Fin: {fin.ToString(FormatoHora, Inv)} [{clave}] ({motivo})\n");
        }
        catch (Exception e)
        {
            log.LogWarning(e, L.T("No se pudo cerrar la sesión", "Could not close the session"));
        }
    }

    private void AbrirArchivosSesion(bool primera)
    {
        var op = opciones.Value;
        EscribirCabeceraSesion();
        EscribirMapaSensores();
        bitacora.Anotar(sesion.Inicio, "sesion", "CajaNegra", "", L.T("Inicio de la sesión de registro", "Recording session started"));
        if (!primera && op.RegistrarArranques) arranques.AnotarEstado();

        var columnas = sensores.Columnas;
        _csvSensores = new EscritorCsv(sesion.Ruta("sensores.csv"),
            new[] { "hora" }.Concat(columnas.Select(c => c.Nombre))
                .Append("CajaNegra · Sample time [ms]").Append("CajaNegra · Sensors time [ms]").Append("CajaNegra · Processes time [ms]"));
        int n = op.TopProcesos;
        _csvProcesos = new EscritorCsv(sesion.Ruta("procesos.csv"),
            new[] { "hora" }
                .Concat(Enumerable.Range(1, n).Select(i => $"cpu_{i} [%]"))
                .Concat(Enumerable.Range(1, n).Select(i => $"gpu_{i} [%]"))
                .Concat(Enumerable.Range(1, n).Select(i => $"ram_{i} [MB]")));
        File.AppendAllText(sesion.Ruta("sesion.txt"),
            $"Registro en marcha: {DateTime.Now.ToString(FormatoHora, Inv)}\n");

        // Al arrancar: resumen de las últimas sesiones que no lo tengan (la del apagado previo y alguna que se
        // quedara sin él porque el servicio se paró antes de hacerlo).
        if (primera && op.GenerarResumen)
        {
            var pendientes = Sesion.Sesiones(op.CarpetaSalida)
                .Where(d => !string.Equals(Path.GetFullPath(d), Path.GetFullPath(sesion.Carpeta), StringComparison.OrdinalIgnoreCase))
                .TakeLast(3)
                .Where(d => !File.Exists(Path.Combine(d, "resumen.md")))
                .ToList();
            foreach (var d in pendientes) GenerarResumenEnSegundoPlano(d);
        }
    }

    /// <summary>
    /// Si la sesión no llegó a cerrarse (apagón, cuelgue, pantallazo azul), Windows anota los eventos que lo explican
    /// al volver a arrancar, y el del pantallazo azul (1001) puede tardar unos minutos: se espera antes de resumirla.
    /// </summary>
    internal static readonly TimeSpan EsperaSesionSinCerrar = TimeSpan.FromMinutes(5);

    private void GenerarResumenEnSegundoPlano(string carpeta)
    {
        var op = opciones.Value;
        if (!op.GenerarResumen) return;
        _ = Task.Run(async () =>
        {
            try
            {
                bool cerrada = false;
                try { cerrada = File.ReadLines(Path.Combine(carpeta, "sesion.txt")).Any(l => l.StartsWith("Fin: ", StringComparison.Ordinal)); } catch { }
                if (!cerrada) await Task.Delay(EsperaSesionSinCerrar);
                var ruta = Resumen.GenerarSiFalta(carpeta, op.AnonimizarResumen);
                if (ruta != null) log.LogInformation(L.T("Resumen de la sesión anterior: {Ruta}", "Summary of the previous session: {Ruta}"), ruta);
            }
            catch (Exception e)
            {
                log.LogWarning(e, L.T("No se pudo generar el resumen de la sesión anterior", "Could not generate the previous session summary"));
            }
        });
    }

    private static IEnumerable<string> Rellenar(IReadOnlyList<LectorProcesos.Consumo> lista, int n, string unidad) =>
        Enumerable.Range(0, n).Select(i => i < lista.Count ? LectorProcesos.Formatear(lista[i], unidad) : "");

    /// <summary>sesion.txt usa claves fijas en español ("Inicio: ", "Fin: "…): son datos, el resumen las traduce.</summary>
    private void EscribirCabeceraSesion()
    {
        var lineas = new List<string>
        {
            "Caja negra del PC, versión " + typeof(Registrador).Assembly.GetName().Version?.ToString(3),
            "Inicio: " + sesion.Inicio.ToString(FormatoHora, Inv),
            "Windows: " + RuntimeInformation.OSDescription,
            "Núcleos lógicos: " + Environment.ProcessorCount,
            "Intervalo de muestreo: " + opciones.Value.IntervaloMs + " ms",
            "Hardware detectado:",
        };
        lineas.AddRange(sensores.DescribirHardware().Select(h => "  " + h));
        lineas.Add("Sensores registrados: " + sensores.Columnas.Count);
        lineas.Add(!sensores.HayPawnIO ? "PawnIO: no"
            : sensores.TieneTemperaturaCpu ? "PawnIO: sí"
            : "PawnIO: sí, sin lecturas");
        // Clave fija "No se pudo leer: " (el resumen la traduce); el motivo ya va sin rutas de dispositivo.
        foreach (var (nombre, motivo) in sensores.Fallidos) lineas.Add($"No se pudo leer: {nombre} ({motivo})");
        File.WriteAllText(sesion.Ruta("sesion.txt"), string.Join('\n', lineas) + "\n");
    }

    private void EscribirMapaSensores()
    {
        using var mapa = new EscritorCsv(sesion.Ruta("mapa_sensores.csv"), ["columna", "hardware", "identificador"]);
        foreach (var c in sensores.Columnas) mapa.EscribirFila([c.Nombre, c.Hardware, c.Identificador]);
    }

    private static long? EspacioLibreMB(string carpeta)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(carpeta))!).AvailableFreeSpace / (1024 * 1024); }
        catch { return null; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS estado);

    /// <summary>¿Funciona a batería? (ACLineStatus 0 = desenchufado). Un PC de sobremesa da 1 o 255.</summary>
    private static bool ABateria() => GetSystemPowerStatus(out var e) && e.ACLineStatus == 0;
}
