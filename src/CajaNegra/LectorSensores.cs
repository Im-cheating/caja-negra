using System.Globalization;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.Options;

namespace CajaNegra;

/// <summary>
/// Lee los sensores del equipo con LibreHardwareMonitor. Las temperaturas, voltajes y consumo de la CPU
/// y la placa necesitan el driver PawnIO instalado; sin él esos sensores no aparecen, pero el resto sí.
/// </summary>
public sealed class LectorSensores : IDisposable
{
    /// <summary>Una columna de sensores.csv: de dónde sale el valor y cómo se llama.</summary>
    public sealed record Columna(string Nombre, string Hardware, string Identificador, Func<float?> Leer);

    private readonly Computer _equipo;
    private readonly ILogger<LectorSensores> _log;
    private readonly bool _todo;

    /// <summary>
    /// Sin el driver PawnIO, LibreHardwareMonitor no puede leer la CPU a bajo nivel ni el chip de la placa:
    /// esos sensores salen vacíos o con valores falsos (0 W, 0 MHz, 1.6 V), así que no se registran.
    /// </summary>
    public bool HayPawnIO { get; } = HayDriverPawnIO();

    private static bool HayDriverPawnIO()
    {
        try
        {
            using var clave = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            return clave != null;
        }
        catch { return false; }
    }
    private readonly ActualizarVisitante _visitante = new();
    private LectorDiscos? _discos;

    public IReadOnlyList<Columna> Columnas { get; private set; } = [];

    public LectorSensores(IOptions<Opciones> opciones, ILogger<LectorSensores> log)
    {
        _log = log;
        _todo = string.Equals(opciones.Value.ModoSensores, "todo", StringComparison.OrdinalIgnoreCase);
        // Todo desactivado al abrir: cada grupo se activa después por separado (ver Abrir).
        // Los discos se leen con LectorDiscos: el módulo de LibreHardwareMonitor abre el disco en bruto
        // con permiso de escritura y Defender (acceso controlado a carpetas) lo bloquea.
        _equipo = new Computer();
    }

    /// <summary>Grupos que no se pudieron leer, con el motivo (se anotan en sesion.txt y se reintentan en cada sesión nueva).</summary>
    public IReadOnlyList<(string Nombre, string Motivo)> Fallidos { get; private set; } = [];

    private bool _abierto;

    private IEnumerable<Grupos.Grupo> GruposPendientes(IEnumerable<string>? solo = null)
    {
        // En LibreHardwareMonitor, activar un grupo con el equipo ya abierto lo añade; si su constructor lanza,
        // el grupo queda desactivado. El orden importa: la gráfica Intel necesita la CPU ya añadida.
        var todos = new List<Grupos.Grupo>
        {
            new("CPU", () => _equipo.IsCpuEnabled = true),
            new("RAM", () => _equipo.IsMemoryEnabled = true),
            new("GPU", () => _equipo.IsGpuEnabled = true),
            // La fuente por USB puede estar ocupada por otro programa (iCUE, HWiNFO…): varios intentos.
            new("PSU", () => _equipo.IsPsuEnabled = true, Intentos: 3),
            new("Battery", () => _equipo.IsBatteryEnabled = true),
        };
        if (HayPawnIO) todos.Add(new("Board", () => _equipo.IsMotherboardEnabled = true)); // la placa necesita PawnIO
        todos.Add(new("Disk", () => { _discos?.Dispose(); _discos = new LectorDiscos(_log); }));
        return solo is null ? todos : todos.Where(g => solo.Contains(g.Nombre));
    }

    public void Abrir()
    {
        try { _equipo.Open(); _abierto = true; }
        catch (Exception e) { _log.LogError(e, L.T("No se pudo abrir LibreHardwareMonitor", "Could not open LibreHardwareMonitor")); }
        var fallidos = _abierto ? Grupos.Activar(GruposPendientes()) : Grupos.Activar(GruposPendientes(["Disk"]));
        if (!_abierto) fallidos.Insert(0, ("LibreHardwareMonitor", L.T("no se pudo abrir", "could not be opened")));
        Fallidos = fallidos;
        foreach (var (nombre, motivo) in Fallidos) _log.LogWarning(L.T("No se pudo leer {Grupo}: {Motivo}", "Could not read {Grupo}: {Motivo}"), nombre, motivo);
        try { _equipo.Accept(_visitante); } catch (Exception e) { _log.LogWarning(e, "Accept"); }
        Columnas = ConstruirColumnas();
        _log.LogInformation(L.T("{N} sensores seleccionados", "{N} sensors selected"), Columnas.Count);
        if (!HayPawnIO)
            _log.LogInformation(L.T("PawnIO no está instalado: se registran la carga de la CPU, la gráfica, la RAM, los discos y la fuente, pero no la temperatura ni el consumo de la CPU ni los sensores de la placa.",
                "PawnIO is not installed: CPU load, GPU, RAM, disks and PSU are logged, but not CPU temperature/power or motherboard sensors."));
        else if (!TieneTemperaturaCpu)
            _log.LogWarning(L.T("No se detectó la temperatura de la CPU aunque PawnIO está instalado.", "CPU temperature not detected although PawnIO is installed."));
    }

    /// <summary>
    /// Al abrir una sesión nueva: vuelve a intentar los grupos que fallaron. Devuelve true si alguno se recuperó
    /// (entonces cambian las columnas, que solo pueden cambiar al empezar una sesión).
    /// </summary>
    public bool ReintentarFallidos()
    {
        if (!_abierto || Fallidos.Count == 0) return false;
        var antes = Fallidos.Select(f => f.Nombre).ToList();
        var siguen = Grupos.Activar(GruposPendientes(antes));
        if (siguen.Count == antes.Count) { Fallidos = siguen; return false; }
        Fallidos = siguen;
        try { _equipo.Accept(_visitante); } catch { }
        Columnas = ConstruirColumnas();
        return true;
    }

    public bool TieneTemperaturaCpu => Columnas.Any(c => c.Hardware.StartsWith("CPU", StringComparison.Ordinal) && c.Nombre.EndsWith("[°C]", StringComparison.Ordinal));

    public void Actualizar()
    {
        _equipo.Accept(_visitante);
        _discos?.Actualizar();
    }

    /// <summary>Descripción del hardware para la cabecera de la sesión.</summary>
    public IEnumerable<string> DescribirHardware() =>
        _equipo.Hardware.Select(h => $"{TipoLegible(h.HardwareType)}: {h.Name}")
            .Concat((_discos?.Discos ?? []).Select(HardwareDisco));

    /// <summary>"Disco0 C:" — el número es el de Windows (Administración de discos), con sus letras de unidad.</summary>
    private static string EtiquetaDisco(LectorDiscos.Disco d) =>
        $"Disk{d.Numero}" + (string.IsNullOrEmpty(d.Letras) ? "" : " " + d.Letras);

    /// <summary>"Disk0 (C:): Samsung 990 PRO [SSD]": el tipo sirve para elegir el límite de temperatura.</summary>
    private static string HardwareDisco(LectorDiscos.Disco d) =>
        $"Disk{d.Numero}" + (d.Letras.Length > 0 ? $" ({d.Letras})" : "") + $": {d.Nombre}" + (d.Tipo.Length > 0 ? $" [{d.Tipo}]" : "");

    private List<Columna> ConstruirColumnas()
    {
        var columnas = new List<Columna>();
        var contadores = new Dictionary<string, int>();

        foreach (var hw in _equipo.Hardware)
        {
            // LibreHardwareMonitor da dos "memorias": la física (/ram) y la virtual (/vram). Se distinguen por su identificador.
            var etiqueta = hw.HardwareType == HardwareType.Memory && hw.Identifier.ToString().Contains("vram", StringComparison.OrdinalIgnoreCase)
                ? "VirtualMemory"
                : EtiquetaHardware(hw.HardwareType, contadores);
            foreach (var sub in new[] { hw }.Concat(hw.SubHardware))
            {
                foreach (var s in sub.Sensors.OrderBy(s => s.SensorType).ThenBy(s => s.Index))
                {
                    if (!_todo && !EsEsencial(hw.HardwareType, sub != hw, s)) continue;
                    if (!HayPawnIO && hw.HardwareType == HardwareType.Cpu && s.SensorType != SensorType.Load) continue;
                    var sensor = s;
                    // Algunos sensores devuelven 0 °C de vez en cuando (lectura fallida): se deja la celda vacía.
                    Func<float?> leer = s.SensorType == SensorType.Temperature
                        ? () => sensor.Value is > 0 ? sensor.Value : null
                        : () => sensor.Value;
                    columnas.Add(new Columna(
                        $"{etiqueta} · {s.Name} [{Unidad(s.SensorType)}]",
                        $"{etiqueta}: {hw.Name}" + (sub != hw ? $" / {sub.Name}" : ""),
                        s.Identifier.ToString(),
                        leer));
                }
            }

            // Frecuencia de la CPU: promedio y máximo de los núcleos, en vez de una columna por núcleo.
            if (!_todo && HayPawnIO && hw.HardwareType == HardwareType.Cpu)
            {
                var nucleos = hw.Sensors
                    .Where(s => s.SensorType == SensorType.Clock && EsNucleo(s.Name))
                    .ToList();
                if (nucleos.Count > 0)
                {
                    columnas.Add(new Columna($"{etiqueta} · Clock average [MHz]", $"{etiqueta}: {hw.Name}", "calculado:promedio-nucleos",
                        () => Promedio(nucleos)));
                    columnas.Add(new Columna($"{etiqueta} · Clock max [MHz]", $"{etiqueta}: {hw.Name}", "calculado:max-nucleos",
                        () => Maximo(nucleos)));
                }
            }
        }

        foreach (var d in _discos?.Discos ?? [])
        {
            var etiqueta = EtiquetaDisco(d);
            var hardware = HardwareDisco(d);
            var disco = d.Numero;
            columnas.Add(new Columna($"{etiqueta} · Temperature [°C]", hardware, $"wmi:MSFT_StorageReliabilityCounter/{disco}",
                () => _discos!.Temperatura(disco)));
            if (_discos!.TieneActividad(disco))
                columnas.Add(new Columna($"{etiqueta} · Total Activity [%]", hardware, $"contador:PhysicalDisk/{disco}",
                    () => _discos.Actividad(disco)));
        }

        // Nombres repetidos (por ejemplo dos ventiladores "Fan #1" en placas distintas): se numeran.
        return columnas
            .GroupBy(c => c.Nombre)
            .SelectMany(g => g.Count() == 1 ? g : g.Select((c, i) => c with { Nombre = $"{c.Nombre} ({i + 1})" }))
            .ToList();
    }

    /// <summary>Núcleo individual: "Core #3" (AMD), "CPU Core #3", "P-Core #3" o "E-Core #3" (Intel).</summary>
    private static bool EsNucleo(string n) =>
        n.StartsWith("Core #", StringComparison.Ordinal) || n.StartsWith("CPU Core #", StringComparison.Ordinal)
        || n.StartsWith("P-Core #", StringComparison.Ordinal) || n.StartsWith("E-Core #", StringComparison.Ordinal);

    /// <summary>Qué sensores entran en el modo "esencial". Regla: lo que sirve para auditar, no cada núcleo.</summary>
    private static bool EsEsencial(HardwareType tipo, bool esSubHardware, ISensor s)
    {
        var n = s.Name;
        switch (tipo)
        {
            case HardwareType.Cpu:
                return s.SensorType switch
                {
                    // Sin cada núcleo (salvo los CCD de AMD) y sin "Distance to TjMax", que no es una temperatura
                    // sino cuánto falta para el límite: bajaría con el calor y daría alertas al revés.
                    SensorType.Temperature => (!EsNucleo(n) || n.Contains("CCD")) && !n.Contains("Distance to TjMax"),
                    SensorType.Load => n == "CPU Total" || n == "CPU Core Max",
                    SensorType.Power => n.Contains("Package") || n.Contains("Cores"),
                    SensorType.Voltage => n.Contains("Core") || n.Contains("SoC") || n.Contains("VID"),
                    _ => false,
                };

            case HardwareType.GpuNvidia:
            case HardwareType.GpuAmd:
            case HardwareType.GpuIntel:
                return s.SensorType switch
                {
                    SensorType.Temperature => true,
                    SensorType.Load => n is "GPU Core" or "GPU Memory Controller" or "D3D 3D" or "GPU Video Engine" or "GPU Memory",
                    SensorType.Clock => n is "GPU Core" or "GPU Memory",
                    SensorType.Power => n.Contains("Package") || n.Contains("Total") || n == "GPU Power",
                    SensorType.SmallData => n.Contains("Memory Used") || n.Contains("Memory Total"),
                    SensorType.Fan => true,
                    _ => false,
                };

            case HardwareType.Memory:
                return (s.SensorType == SensorType.Load && n.StartsWith("Memory", StringComparison.Ordinal))
                    || (s.SensorType == SensorType.Data && (n == "Memory Used" || n == "Memory Available"));

            case HardwareType.Storage:
                // Los NVMe llaman "Composite Temperature" a la principal; los umbrales (Warning/Critical) no son lecturas.
                return (s.SensorType == SensorType.Temperature && !n.Contains("Warning") && !n.Contains("Critical"))
                    || (s.SensorType == SensorType.Load && (n == "Total Activity" || n == "Used Space"));

            case HardwareType.Motherboard:
            case HardwareType.SuperIO:
                // Los voltajes de la placa dependen de una tabla de escalas por modelo y a menudo salen mal
                // (en la prueba, Vcore daba 2 V). Los voltajes de la CPU se toman de la propia CPU.
                return s.SensorType is SensorType.Fan or SensorType.Temperature;

            case HardwareType.Psu:
                return s.SensorType is SensorType.Power or SensorType.Temperature;

            case HardwareType.Battery:
                return s.SensorType is SensorType.Level or SensorType.Power;

            default:
                return esSubHardware && s.SensorType == SensorType.Temperature;
        }
    }

    private static string EtiquetaHardware(HardwareType tipo, Dictionary<string, int> contadores)
    {
        var baseNombre = TipoLegible(tipo);
        contadores[baseNombre] = contadores.GetValueOrDefault(baseNombre) + 1;
        var n = contadores[baseNombre];
        return n == 1 && tipo is not HardwareType.Storage ? baseNombre : $"{baseNombre}{n}";
    }

    private static string TipoLegible(HardwareType tipo) => tipo switch
    {
        HardwareType.Cpu => "CPU",
        HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel => "GPU",
        HardwareType.Memory => "RAM",
        HardwareType.Storage => "Disk",
        HardwareType.Motherboard or HardwareType.SuperIO => "Board",
        HardwareType.Psu => "PSU",
        HardwareType.Battery => "Battery",
        _ => tipo.ToString(),
    };

    private static string Unidad(SensorType tipo) => tipo switch
    {
        SensorType.Temperature => "°C",
        SensorType.Load or SensorType.Control or SensorType.Level => "%",
        SensorType.Clock => "MHz",
        SensorType.Power => "W",
        SensorType.Voltage => "V",
        SensorType.Current => "A",
        SensorType.Fan => "RPM",
        SensorType.Flow => "L/h",
        SensorType.Data => "GB",
        SensorType.SmallData => "MB",
        SensorType.Throughput => "B/s",
        SensorType.Frequency => "Hz",
        SensorType.Energy => "mWh",
        SensorType.TimeSpan => "s",
        _ => tipo.ToString(),
    };

    private static float? Promedio(List<ISensor> s)
    {
        var v = s.Where(x => x.Value.HasValue).Select(x => x.Value!.Value).ToList();
        return v.Count == 0 ? null : v.Average();
    }

    private static float? Maximo(List<ISensor> s)
    {
        var v = s.Where(x => x.Value.HasValue).Select(x => x.Value!.Value).ToList();
        return v.Count == 0 ? null : v.Max();
    }

    public static string Formatear(float? valor) =>
        valor.HasValue && float.IsFinite(valor.Value)
            ? valor.Value.ToString("0.#", CultureInfo.InvariantCulture)
            : "";

    public void Dispose()
    {
        _discos?.Dispose();
        _equipo.Close();
    }

    /// <summary>Tiempo medio que tarda cada componente en leerse, para saber qué hace lenta la muestra.</summary>
    public IEnumerable<string> TiemposPorHardware() =>
        _visitante.Tiempos.OrderByDescending(t => t.Value.Total).Select(t =>
            $"  {t.Key}: {(t.Value.Veces == 0 ? 0 : t.Value.Total / t.Value.Veces):0} ms de media");

    private sealed class ActualizarVisitante : IVisitor
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, (double Total, int Veces)> Tiempos = new();

        public void VisitComputer(IComputer computer) => computer.Traverse(this);

        private readonly Dictionary<string, DateTime> _ultimaLenta = [];

        public void VisitHardware(IHardware hardware)
        {
            // El controlador embebido de la placa tarda ~400 ms y solo da temperaturas de agua y un ventilador,
            // que cambian despacio: se lee cada 10 s para que la muestra no tarde casi un segundo.
            if (hardware.HardwareType == HardwareType.EmbeddedController)
            {
                var clave = hardware.Identifier.ToString();
                if (_ultimaLenta.TryGetValue(clave, out var ultima) && DateTime.UtcNow - ultima < TimeSpan.FromSeconds(10)) return;
                _ultimaLenta[clave] = DateTime.UtcNow;
            }

            var t = System.Diagnostics.Stopwatch.StartNew();
            // Un componente que falla no debe tumbar la muestra ni el servicio: sus columnas quedan vacías.
            try { hardware.Update(); } catch { }
            var ms = t.Elapsed.TotalMilliseconds;
            Tiempos.AddOrUpdate(hardware.Name, (ms, 1), (_, v) => (v.Total + ms, v.Veces + 1));
            foreach (var sub in hardware.SubHardware) { try { sub.Accept(this); } catch { } }
        }

        public void VisitSensor(ISensor sensor) { }

        public void VisitParameter(IParameter parameter) { }
    }
}
