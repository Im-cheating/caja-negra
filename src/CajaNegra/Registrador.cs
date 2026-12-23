using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Options;

namespace CajaNegra;

/// <summary>El bucle principal: cada segundo lee sensores y procesos y escribe una fila en cada CSV.</summary>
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

    protected override async Task ExecuteAsync(CancellationToken parar)
    {
        var op = opciones.Value;
        sensores.Abrir();
        EscribirCabeceraSesion();
        EscribirMapaSensores();

        bitacora.Anotar(sesion.Inicio, "sesion", "CajaNegra", "", "Inicio de la sesión de registro");
        eventos.Iniciar();
        if (op.RegistrarArranques) arranques.Iniciar();

        if (op.GenerarResumen)
        {
            // El resumen de la sesión anterior se genera en segundo plano para no retrasar el registro.
            _ = Task.Run(() =>
            {
                try
                {
                    var ruta = Resumen.GenerarParaAnterior(op.CarpetaSalida, sesion.Carpeta, op.AnonimizarResumen);
                    if (ruta != null) log.LogInformation("Resumen de la sesión anterior: {Ruta}", ruta);
                }
                catch (Exception e)
                {
                    log.LogWarning(e, "No se pudo generar el resumen de la sesión anterior");
                }
            }, parar);
        }

        var columnasSensores = sensores.Columnas;
        using var csvSensores = new EscritorCsv(sesion.Ruta("sensores.csv"),
            new[] { "hora" }.Concat(columnasSensores.Select(c => c.Nombre)).Append("CajaNegra · Duración muestra [ms]")
                .Append("CajaNegra · Duración sensores [ms]").Append("CajaNegra · Duración procesos [ms]"));

        int n = op.TopProcesos;
        using var csvProcesos = new EscritorCsv(sesion.Ruta("procesos.csv"),
            new[] { "hora" }
                .Concat(Enumerable.Range(1, n).Select(i => $"cpu_{i} [%]"))
                .Concat(Enumerable.Range(1, n).Select(i => $"gpu_{i} [%]"))
                .Concat(Enumerable.Range(1, n).Select(i => $"ram_{i} [MB]")));

        procesos.Medir(); // primera lectura: solo fija la referencia para calcular porcentajes
        File.AppendAllText(sesion.Ruta("sesion.txt"),
            $"Registro en marcha: {DateTime.Now.ToString(FormatoHora, Inv)} (preparar sensores y contadores tardó {(DateTime.Now - sesion.Inicio).TotalSeconds:0} s)\n");

        using var reloj = new PeriodicTimer(TimeSpan.FromMilliseconds(Math.Max(250, op.IntervaloMs)));
        try
        {
            while (await reloj.WaitForNextTickAsync(parar))
            {
                var cronometro = Stopwatch.StartNew();
                var hora = DateTime.Now.ToString(FormatoHora, Inv);
                try
                {
                    var ahora = DateTime.Now;
                    // Sensores y procesos no dependen entre sí: se leen a la vez para que la muestra tarde menos.
                    double msSensores = 0;
                    var tareaSensores = Task.Run(() => { var t = Stopwatch.StartNew(); sensores.Actualizar(); msSensores = t.Elapsed.TotalMilliseconds; }, parar);
                    var tProcesos = Stopwatch.StartNew();
                    var muestra = procesos.Medir();
                    var msProcesos = tProcesos.Elapsed.TotalMilliseconds;
                    await tareaSensores;
                    var valores = columnasSensores.Select(c => c.Leer()).ToArray();
                    alertas.Evaluar(ahora, columnasSensores, valores, muestra);
                    var duracion = cronometro.Elapsed.TotalMilliseconds;

                    csvSensores.EscribirFila(new[] { hora }
                        .Concat(valores.Select(LectorSensores.Formatear))
                        .Append(duracion.ToString("0", Inv))
                        .Append(msSensores.ToString("0", Inv))
                        .Append(msProcesos.ToString("0", Inv)));

                    csvProcesos.EscribirFila(new[] { hora }
                        .Concat(Rellenar(muestra.Cpu, n, "%"))
                        .Concat(Rellenar(muestra.Gpu, n, "%"))
                        .Concat(Rellenar(muestra.Ram, n, "MB")));
                }
                catch (Exception e)
                {
                    log.LogError(e, "Fallo al tomar la muestra de las {Hora}", hora);
                }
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
            bitacora.Anotar(DateTime.Now, "sesion", "CajaNegra", "", "Fin ordenado de la sesión de registro");
            bitacora.Dispose();
            File.AppendAllText(sesion.Ruta("sesion.txt"),
                "Tiempo de lectura por componente:\n" + string.Join('\n', sensores.TiemposPorHardware()) + "\n"
                + $"Fin: {DateTime.Now.ToString(FormatoHora, Inv)} (el servicio se detuvo de forma ordenada)\n");
            sensores.Dispose();
        }
    }

    private static IEnumerable<string> Rellenar(IReadOnlyList<LectorProcesos.Consumo> lista, int n, string unidad) =>
        Enumerable.Range(0, n).Select(i => i < lista.Count ? LectorProcesos.Formatear(lista[i], unidad) : "");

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
        lineas.Add(sensores.HayPawnIO
            ? "PawnIO: instalado (temperatura, consumo y voltaje de la CPU y sensores de la placa)"
            : "PawnIO: no instalado (sin temperatura, consumo ni voltaje de la CPU ni sensores de la placa)");
        File.WriteAllText(sesion.Ruta("sesion.txt"), string.Join('\n', lineas) + "\n");
    }

    private void EscribirMapaSensores()
    {
        using var mapa = new EscritorCsv(sesion.Ruta("mapa_sensores.csv"), ["columna", "hardware", "identificador"]);
        foreach (var c in sensores.Columnas) mapa.EscribirFila([c.Nombre, c.Hardware, c.Identificador]);
    }
}
