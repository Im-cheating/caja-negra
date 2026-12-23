using System.Diagnostics;
using System.Globalization;
using System.Management;

namespace CajaNegra;

/// <summary>
/// Temperatura y actividad de los discos por las vías de Windows, sin abrir el disco en bruto.
/// El módulo de discos de LibreHardwareMonitor abre \\.\PhysicalDriveN con permiso de escritura y el
/// "Acceso controlado a carpetas" de Defender lo bloquea; esto solo lee:
/// - Temperatura: MSFT_PhysicalDisk y su MSFT_StorageReliabilityCounter (lo mismo que
///   Get-PhysicalDisk | Get-StorageReliabilityCounter). Tarda ~60 ms, así que se lee cada 15 s en segundo plano.
/// - Actividad: contador "PhysicalDisk \ % Idle Time" (actividad = 100 − inactividad).
/// </summary>
public sealed class LectorDiscos : IDisposable
{
    public sealed record Disco(int Numero, string Nombre)
    {
        public string Letras { get; set; } = "";
        /// <summary>"SSD", "HDD" o vacío si Windows no lo sabe.</summary>
        public string Tipo { get; set; } = "";
    }

    private readonly ILogger _log;
    private readonly Dictionary<int, float?> _temperaturas = [];
    private readonly Dictionary<int, PerformanceCounter> _inactividad = [];
    private readonly Dictionary<int, float?> _actividad = [];
    private readonly Timer? _reloj;
    private readonly object _cerrojo = new();

    public IReadOnlyList<Disco> Discos { get; }

    public LectorDiscos(ILogger log)
    {
        _log = log;
        var discos = new List<Disco>();
        try
        {
            using var buscador = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                "SELECT DeviceId, FriendlyName, MediaType FROM MSFT_PhysicalDisk");
            foreach (ManagementObject d in buscador.Get())
                using (d)
                    if (int.TryParse(d["DeviceId"]?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    {
                        // MediaType: 3 = HDD, 4 = SSD, 0 = sin especificar.
                        var tipo = Convert.ToInt32(d["MediaType"] ?? 0, CultureInfo.InvariantCulture) switch { 3 => "HDD", 4 => "SSD", _ => "" };
                        discos.Add(new Disco(n, d["FriendlyName"]?.ToString() ?? $"Disk {n}") { Tipo = tipo });
                    }
        }
        catch (Exception e)
        {
            _log.LogWarning(e, "No se pudo enumerar los discos");
        }
        Discos = discos.OrderBy(d => d.Numero).ToList();

        try
        {
            // Las instancias del contador se llaman "0 C:", "1 D:"…: empiezan por el número de disco.
            var categoria = new PerformanceCounterCategory("PhysicalDisk");
            foreach (var instancia in categoria.GetInstanceNames())
            {
                var numero = instancia.Split(' ')[0];
                if (int.TryParse(numero, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && Discos.Any(d => d.Numero == n))
                {
                    Discos.First(d => d.Numero == n).Letras = string.Join(' ', instancia.Split(' ').Skip(1));
                    var c = new PerformanceCounter("PhysicalDisk", "% Idle Time", instancia, readOnly: true);
                    c.NextValue();
                    _inactividad[n] = c;
                }
            }
        }
        catch (Exception e)
        {
            _log.LogWarning(e, "No se pudo leer la actividad de los discos");
        }

        if (Discos.Count > 0)
        {
            LeerTemperaturas();
            _reloj = new Timer(_ => LeerTemperaturas(), null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
        }
    }

    public void Actualizar()
    {
        foreach (var (n, c) in _inactividad)
        {
            float? v;
            try { v = Math.Clamp(100f - c.NextValue(), 0f, 100f); } catch { v = null; }
            lock (_cerrojo) _actividad[n] = v;
        }
    }

    public float? Temperatura(int disco) { lock (_cerrojo) return _temperaturas.GetValueOrDefault(disco); }

    public float? Actividad(int disco) { lock (_cerrojo) return _actividad.GetValueOrDefault(disco); }

    public bool TieneActividad(int disco) => _inactividad.ContainsKey(disco);

    private void LeerTemperaturas()
    {
        try
        {
            using var buscador = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage", "SELECT * FROM MSFT_PhysicalDisk");
            foreach (ManagementObject d in buscador.Get())
            {
                using (d)
                {
                    if (!int.TryParse(d["DeviceId"]?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) continue;
                    float? t = null;
                    foreach (ManagementObject r in d.GetRelated("MSFT_StorageReliabilityCounter"))
                        using (r)
                            if (r["Temperature"] is object v && Convert.ToSingle(v, CultureInfo.InvariantCulture) is float f && f > 0)
                                t = f;
                    lock (_cerrojo) _temperaturas[n] = t;
                }
            }
        }
        catch (Exception e)
        {
            _log.LogDebug(e, "No se pudo leer la temperatura de los discos");
        }
    }

    public void Dispose()
    {
        _reloj?.Dispose();
        foreach (var c in _inactividad.Values) c.Dispose();
    }
}
