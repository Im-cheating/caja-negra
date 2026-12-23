using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;

namespace CajaNegra;

/// <summary>
/// Mide qué procesos consumen CPU, GPU y RAM. La GPU por proceso sale de los contadores "GPU Engine",
/// los mismos que usa el Administrador de tareas.
/// </summary>
public sealed class LectorProcesos
{
    public sealed record Consumo(int Pid, string Nombre, double Valor);

    public sealed record Muestra(IReadOnlyList<Consumo> Cpu, IReadOnlyList<Consumo> Gpu, IReadOnlyList<Consumo> Ram);

    private readonly Opciones _op;
    private readonly ILogger<LectorProcesos> _log;
    private readonly int _nucleos = Environment.ProcessorCount;

    private readonly Dictionary<int, TimeSpan> _cpuAnterior = new();
    private long _relojAnterior;

    private PerformanceCounterCategory? _gpuMotores;
    private Dictionary<string, CounterSample> _gpuAnterior = new();

    public LectorProcesos(IOptions<Opciones> opciones, ILogger<LectorProcesos> log)
    {
        _op = opciones.Value;
        _log = log;
        try
        {
            if (PerformanceCounterCategory.Exists("GPU Engine")) _gpuMotores = new PerformanceCounterCategory("GPU Engine");
            else _log.LogWarning("Windows no expone los contadores \"GPU Engine\": no habrá GPU por proceso.");
        }
        catch (Exception e)
        {
            _log.LogWarning(e, "No se pudieron abrir los contadores de GPU.");
        }
    }

    public Muestra Medir()
    {
        var ahora = Stopwatch.GetTimestamp();
        var transcurrido = _relojAnterior == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_relojAnterior, ahora);
        _relojAnterior = ahora;

        var cpu = new List<Consumo>();
        var ram = new List<Consumo>();
        var nombres = new Dictionary<int, string>();
        var vivos = new HashSet<int>();

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == 0) continue; // Proceso inactivo del sistema
                // "System", "Registry" y "Memory Compression" son partes del núcleo, no programas: sin ".exe".
                var nombre = p.Id == 4 || p.ProcessName is "Registry" or "Memory Compression" or "Secure System" ? p.ProcessName : p.ProcessName + ".exe";
                nombres[p.Id] = nombre;
                vivos.Add(p.Id);
                try { ram.Add(new Consumo(p.Id, nombre, p.WorkingSet64 / 1048576.0)); } catch { }

                try
                {
                    var total = p.TotalProcessorTime;
                    if (_cpuAnterior.TryGetValue(p.Id, out var antes) && transcurrido > TimeSpan.Zero && total >= antes)
                    {
                        var pct = (total - antes).TotalMilliseconds / (transcurrido.TotalMilliseconds * _nucleos) * 100.0;
                        if (pct >= _op.UmbralCpuProcesoPct) cpu.Add(new Consumo(p.Id, nombre, Math.Min(pct, 100)));
                    }
                    _cpuAnterior[p.Id] = total;
                }
                catch
                {
                    // Procesos protegidos (antivirus, sistema): Windows no deja leer su tiempo de CPU.
                }
            }
        }

        foreach (var pid in _cpuAnterior.Keys.Where(k => !vivos.Contains(k)).ToList()) _cpuAnterior.Remove(pid);

        var gpu = MedirGpu(nombres);
        int n = _op.TopProcesos;
        return new Muestra(
            cpu.OrderByDescending(c => c.Valor).Take(n).ToList(),
            gpu.OrderByDescending(c => c.Valor).Take(n).ToList(),
            ram.OrderByDescending(c => c.Valor).Take(n).ToList());
    }

    /// <summary>
    /// Instancias tipo "pid_1234_luid_0x0_0x1_phys_0_eng_3_engtype_3D". Igual que el Administrador de tareas:
    /// se suma por tipo de motor y se toma el motor más cargado de cada proceso.
    /// </summary>
    private List<Consumo> MedirGpu(Dictionary<int, string> nombres)
    {
        var resultado = new List<Consumo>();
        if (_gpuMotores is null) return resultado;

        InstanceDataCollection datos;
        try
        {
            datos = _gpuMotores.ReadCategory()["Utilization Percentage"];
        }
        catch (Exception e)
        {
            _log.LogDebug(e, "Lectura de GPU Engine fallida");
            return resultado;
        }

        var actuales = new Dictionary<string, CounterSample>();
        var porProcesoYMotor = new Dictionary<(int, string), double>();

        foreach (InstanceData d in datos.Values)
        {
            actuales[d.InstanceName] = d.Sample;
            if (!_gpuAnterior.TryGetValue(d.InstanceName, out var antes)) continue;
            if (!IntentarPid(d.InstanceName, out var pid, out var motor)) continue;
            var valor = CounterSample.Calculate(antes, d.Sample);
            if (!float.IsFinite(valor) || valor <= 0) continue;
            porProcesoYMotor[(pid, motor)] = porProcesoYMotor.GetValueOrDefault((pid, motor)) + valor;
        }
        _gpuAnterior = actuales;

        foreach (var g in porProcesoYMotor.GroupBy(kv => kv.Key.Item1))
        {
            var pct = Math.Min(g.Max(kv => kv.Value), 100);
            if (pct < _op.UmbralGpuProcesoPct) continue;
            resultado.Add(new Consumo(g.Key, nombres.GetValueOrDefault(g.Key, "?"), pct));
        }
        return resultado;
    }

    private static bool IntentarPid(string instancia, out int pid, out string motor)
    {
        pid = 0;
        motor = "";
        if (!instancia.StartsWith("pid_", StringComparison.Ordinal)) return false;
        var fin = instancia.IndexOf('_', 4);
        if (fin < 0 || !int.TryParse(instancia.AsSpan(4, fin - 4), NumberStyles.None, CultureInfo.InvariantCulture, out pid)) return false;
        var i = instancia.LastIndexOf("engtype_", StringComparison.Ordinal);
        motor = i >= 0 ? instancia[(i + 8)..] : "";
        return true;
    }

    public static string Formatear(Consumo c, string unidad) =>
        $"{c.Nombre} ({c.Pid}) {c.Valor.ToString("0.#", CultureInfo.InvariantCulture)}{unidad}";
}
