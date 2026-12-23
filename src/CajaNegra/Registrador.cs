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

    protected override async Task ExecuteAsync(CancellationToken parar)
    {
        var op = opciones.Value;
        sensores.Abrir();
        eventos.Iniciar();
        if (op.RegistrarArranques) arranques.Iniciar();
        procesos.Medir(); // primera lectura: solo fija la referencia para calcular porcentajes
        AbrirArchivosSesion(primera: true);

        using var reloj = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(250, op.IntervaloMs)));
        var ultimaMuestra = DateTime.Now;
        var ultimaComprobacionDisco = DateTime.MinValue;
        bool sinEspacio = false;
        string motivoFin = L.T("el servicio se detuvo de forma ordenada", "the service stopped cleanly");
        try
        {
            while (await reloj.WaitForNextTickAsync(parar))
            {
                var ahora = DateTime.Now;

                // Hueco largo: el PC estuvo suspendido o hibernado (también el "apagado" con inicio rápido).
                var hueco = (ahora - ultimaMuestra).TotalSeconds;
                if (op.HuecoNuevaSesionSegundos > 0 && hueco > op.HuecoNuevaSesionSegundos)
                {
                    Rotar(ultimaMuestra, "hueco", L.T(
                        $"sin muestras durante {hueco:0} s: suspensión, hibernación o apagado con inicio rápido",
                        $"no samples for {hueco:0} s: sleep, hibernation or shutdown with Fast Startup"));
                    ultimaMuestra = DateTime.Now;
                    continue;
                }
                if (op.HorasMaxSesion > 0 && ahora - sesion.Inicio > TimeSpan.FromHours(op.HorasMaxSesion))
                    Rotar(ahora, "rotacion", L.T($"la sesión llegó a {op.HorasMaxSesion} h", $"the session reached {op.HorasMaxSesion} h"));

                // Portátil a batería: menos muestras para gastar menos.
                if (op.IntervaloBateriaMs > op.IntervaloMs && ABateria() && (ahora - ultimaMuestra).TotalMilliseconds < op.IntervaloBateriaMs - 100)
                    continue;
                ultimaMuestra = ahora;

                // Poco espacio en disco: se deja de grabar hasta que vuelva a haber.
                if ((ahora - ultimaComprobacionDisco).TotalSeconds >= 60)
                {
                    ultimaComprobacionDisco = ahora;
                    bool falta = EspacioLibreMB(op.CarpetaSalida) is long libre && op.MinLibreMB > 0 && libre < op.MinLibreMB;
                    if (falta != sinEspacio)
                    {
                        sinEspacio = falta;
                        bitacora.Anotar(ahora, "sesion", "CajaNegra", "", falta
                            ? L.T($"Grabación en pausa: queda menos de {op.MinLibreMB} MB libres", $"Recording paused: less than {op.MinLibreMB} MB free")
                            : L.T("Grabación reanudada: vuelve a haber espacio", "Recording resumed: free space is back"));
                    }
                }
                if (sinEspacio) continue;

                TomarMuestra(ahora, parar);
            }
        }
        catch (OperationCanceledException)
        {
            // Parada normal del servicio.
        }
        finally
        {
            eventos.Dispose();
            arranques.Dispose();
            CerrarSesion(DateTime.Now, "ordenado", motivoFin);
            bitacora.Dispose();
            sensores.Dispose();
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

    /// <summary>Cierra la sesión actual, abre otra y genera el resumen de la que se cerró.</summary>
    private void Rotar(DateTime fin, string clave, string motivo)
    {
        var anterior = sesion.Carpeta;
        arranques.VolcarCuentas();
        CerrarSesion(fin, clave, motivo);
        sesion.Nueva();
        bitacora.Reabrir();
        AbrirArchivosSesion(primera: false);
        GenerarResumenEnSegundoPlano(anterior);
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

        // El resumen de la sesión anterior (la del apagado previo) se genera al arrancar.
        if (primera && op.GenerarResumen)
        {
            var anterior = Sesion.Sesiones(op.CarpetaSalida)
                .Where(d => !string.Equals(Path.GetFullPath(d), Path.GetFullPath(sesion.Carpeta), StringComparison.OrdinalIgnoreCase))
                .LastOrDefault();
            if (anterior != null) GenerarResumenEnSegundoPlano(anterior);
        }
    }

    private void GenerarResumenEnSegundoPlano(string carpeta)
    {
        var op = opciones.Value;
        if (!op.GenerarResumen) return;
        _ = Task.Run(() =>
        {
            try
            {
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
