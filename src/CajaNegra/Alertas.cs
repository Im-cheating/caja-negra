using System.Globalization;
using Microsoft.Extensions.Options;

namespace CajaNegra;

/// <summary>
/// Revisa cada muestra y anota en eventos.csv cuándo empieza y cuándo termina una alerta.
/// Una alerta abierta no se repite cada segundo: se anota al empezar y al terminar, con su pico y duración.
/// </summary>
public sealed class Alertas(Bitacora bitacora, IOptions<Opciones> opciones)
{
    private sealed class Estado
    {
        public DateTime Inicio;
        public double Pico;
        public int SegundosSeguidos;
        public bool Abierta;
        public string Descripcion = "";
    }

    private readonly UmbralesAlerta _u = opciones.Value.Alertas;
    private readonly Dictionary<string, Estado> _estados = new();
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public void Evaluar(DateTime hora, IReadOnlyList<LectorSensores.Columna> columnas, float?[] valores, LectorProcesos.Muestra procesos)
    {
        var activas = new HashSet<string>();

        for (int i = 0; i < columnas.Count; i++)
        {
            var v = valores[i];
            if (v is null) continue;
            var col = columnas[i];
            var n = col.Nombre;
            double valor = v.Value;

            if (n.StartsWith("CPU ·", StringComparison.Ordinal) && n.EndsWith("[°C]", StringComparison.Ordinal))
            {
                var lim = Limite(_u.CpuTemperaturaC, "cpu", col.Hardware);
                Comprobar(activas, hora, "cpu-temp:" + n, valor >= lim, valor, 1, L.T($"{n} por encima de {lim} °C", $"{n} above {lim} °C"));
            }
            else if (n.StartsWith("GPU", StringComparison.Ordinal) && n.EndsWith("[°C]", StringComparison.Ordinal))
            {
                bool hotspot = n.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase);
                bool memoria = n.Contains("Memory", StringComparison.OrdinalIgnoreCase);
                bool nucleo = n.Contains("GPU Core", StringComparison.OrdinalIgnoreCase);
                // Otras temperaturas de la gráfica (reguladores "GPU VR…", SoC, PCB) no tienen un límite común: no alertan.
                if (!hotspot && !memoria && !nucleo) continue;
                var lim = memoria ? Limite(_u.GpuMemoriaC, "gpu-mem", col.Hardware)
                    : hotspot ? Limite(_u.GpuHotspotC, "gpu-hot", col.Hardware)
                    : Limite(_u.GpuTemperaturaC, "gpu", col.Hardware);
                Comprobar(activas, hora, "gpu-temp:" + n, valor >= lim, valor, 1, L.T($"{n} por encima de {lim} °C", $"{n} above {lim} °C"));
            }
            else if (n.StartsWith("Disk", StringComparison.Ordinal) && n.EndsWith("[°C]", StringComparison.Ordinal))
            {
                var lim = Limite(_u.DiscoTemperaturaC, "disco", col.Hardware);
                Comprobar(activas, hora, "disco-temp:" + n, valor >= lim, valor, 1, L.T($"{n} por encima de {lim} °C", $"{n} above {lim} °C"));
            }
            // Solo la RAM física ("RAM ·"), no la memoria virtual ("VirtualMemory ·").
            else if (n.StartsWith("RAM ·", StringComparison.Ordinal) && n.EndsWith("[%]", StringComparison.Ordinal) && n.Contains("Memory"))
                Comprobar(activas, hora, "ram", valor >= _u.RamUsoPct, valor, 1, L.T($"RAM por encima del {_u.RamUsoPct} %", $"RAM above {_u.RamUsoPct} %"));
            else if (n.StartsWith("Disk", StringComparison.Ordinal) && n.Contains("Total Activity"))
                Comprobar(activas, hora, "disco-act:" + n, valor >= _u.DiscoActividadPct, valor, _u.DiscoActividadSegundos,
                    L.T($"{n} al 100 % durante más de {_u.DiscoActividadSegundos} s", $"{n} at 100 % for more than {_u.DiscoActividadSegundos} s"));
        }

        // Procesos sin firma que acaparan CPU o GPU.
        foreach (var (lista, recurso) in new[] { (procesos.Cpu, "CPU"), (procesos.Gpu, "GPU") })
        {
            foreach (var p in lista.Where(p => p.Valor >= _u.ProcesoSinFirmaPct))
            {
                var ruta = Firma.RutaDeProceso(p.Pid);
                // Sin ruta no se puede comprobar la firma: no es lo mismo que "sin firma", y no se alerta.
                if (ruta is null) continue;
                if (Firma.EsteProgramaRuta is string yo && string.Equals(ruta, yo, StringComparison.OrdinalIgnoreCase)) continue;
                var firma = Firma.Verificar(ruta);
                if (firma.Firmado) continue;
                Comprobar(activas, hora, $"sinfirma-{recurso}:{p.Pid}", true, p.Valor, _u.ProcesoSinFirmaSegundos,
                    L.T($"{p.Nombre} ({p.Pid}) sin firma usa {recurso} por encima del {_u.ProcesoSinFirmaPct} %; ruta={ruta}",
                        $"{p.Nombre} ({p.Pid}) unsigned, using {recurso} above {_u.ProcesoSinFirmaPct} %; path={ruta}"));
            }
        }

        // Cerrar las alertas cuya condición ya no se cumple.
        foreach (var (clave, e) in _estados.Where(kv => !activas.Contains(kv.Key)).ToList())
        {
            if (e.Abierta)
            {
                var dur = (hora - e.Inicio).TotalSeconds;
                bitacora.Anotar(hora, "alerta-fin", clave.Split(':')[0], "",
                    L.T($"{e.Descripcion}; duró {dur.ToString("0", Inv)} s; pico {e.Pico.ToString("0.#", Inv)}",
                        $"{e.Descripcion}; lasted {dur.ToString("0", Inv)} s; peak {e.Pico.ToString("0.#", Inv)}"));
            }
            _estados.Remove(clave);
        }
    }

    /// <summary>El límite configurado, o el automático si vale 0.</summary>
    private static double Limite(double configurado, string clase, string hardware) =>
        configurado > 0 ? configurado : LimiteAuto(clase, hardware);

    /// <summary>
    /// Límites automáticos, algo por debajo de donde cada fabricante empieza a frenar el chip:
    /// - CPU: Ryzen X3D 85 °C (frena a 89); resto de Ryzen e Intel 95 °C (frenan a 95–100).
    /// - GPU núcleo: NVIDIA 83, AMD 95, Intel 90. Punto caliente: NVIDIA 95, AMD 105, Intel 100.
    ///   Memoria (GDDR6X llega a 105): 100.
    /// - Discos: HDD 55 °C, SSD/NVMe 70 °C.
    /// </summary>
    public static double LimiteAuto(string clase, string hardware)
    {
        bool Tiene(string t) => hardware.Contains(t, StringComparison.OrdinalIgnoreCase);
        bool amdGpu = Tiene("Radeon") || Tiene("AMD");
        bool intelGpu = Tiene("Intel") || Tiene("Arc");
        return clase switch
        {
            "cpu" => Tiene("X3D") ? 85 : 95,
            "gpu" => amdGpu ? 95 : intelGpu ? 90 : 83,
            "gpu-hot" => amdGpu ? 105 : intelGpu ? 100 : 95,
            "gpu-mem" => 100,
            "disco" => Tiene("[HDD]") ? 55 : 70,
            _ => 90,
        };
    }

    private void Comprobar(HashSet<string> activas, DateTime hora, string clave, bool condicion, double valor, int segundosMinimos, string descripcion)
    {
        if (!condicion) return;
        activas.Add(clave);
        if (!_estados.TryGetValue(clave, out var e))
        {
            e = new Estado { Inicio = hora, Descripcion = descripcion };
            _estados[clave] = e;
        }
        e.SegundosSeguidos++;
        e.Pico = Math.Max(e.Pico, valor);
        if (!e.Abierta && e.SegundosSeguidos >= segundosMinimos)
        {
            e.Abierta = true;
            bitacora.Anotar(e.Inicio, "alerta", clave.Split(':')[0], "", L.T($"{descripcion}; valor {valor.ToString("0.#", Inv)}", $"{descripcion}; value {valor.ToString("0.#", Inv)}"));
        }
    }
}
