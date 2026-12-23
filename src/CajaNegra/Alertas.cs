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
            var n = columnas[i].Nombre;
            double valor = v.Value;

            if (n.StartsWith("CPU ·", StringComparison.Ordinal) && n.EndsWith("[°C]", StringComparison.Ordinal))
                Comprobar(activas, hora, "cpu-temp:" + n, valor >= _u.CpuTemperaturaC, valor, 1, $"{n} por encima de {_u.CpuTemperaturaC} °C");
            else if (n.StartsWith("GPU", StringComparison.Ordinal) && n.EndsWith("[°C]", StringComparison.Ordinal))
            {
                bool hotspot = n.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase);
                var limite = hotspot ? _u.GpuHotspotC : _u.GpuTemperaturaC;
                if (n.Contains("Memory", StringComparison.OrdinalIgnoreCase)) limite = _u.GpuHotspotC;
                Comprobar(activas, hora, "gpu-temp:" + n, valor >= limite, valor, 1, $"{n} por encima de {limite} °C");
            }
            else if (n.StartsWith("Disco", StringComparison.Ordinal) && n.EndsWith("[°C]", StringComparison.Ordinal))
                Comprobar(activas, hora, "disco-temp:" + n, valor >= _u.DiscoTemperaturaC, valor, 1, $"{n} por encima de {_u.DiscoTemperaturaC} °C");
            else if (n.StartsWith("RAM", StringComparison.Ordinal) && n.EndsWith("[%]", StringComparison.Ordinal) && n.Contains("Memory"))
                Comprobar(activas, hora, "ram", valor >= _u.RamUsoPct, valor, 1, $"RAM por encima del {_u.RamUsoPct} %");
            else if (n.StartsWith("Disco", StringComparison.Ordinal) && n.Contains("Total Activity"))
                Comprobar(activas, hora, "disco-act:" + n, valor >= _u.DiscoActividadPct, valor, _u.DiscoActividadSegundos,
                    $"{n} al 100 % durante más de {_u.DiscoActividadSegundos} s");
        }

        // Procesos sin firma que acaparan CPU o GPU.
        foreach (var (lista, recurso) in new[] { (procesos.Cpu, "CPU"), (procesos.Gpu, "GPU") })
        {
            foreach (var p in lista.Where(p => p.Valor >= _u.ProcesoSinFirmaPct))
            {
                var ruta = Firma.RutaDeProceso(p.Pid);
                var firma = Firma.Verificar(ruta);
                if (firma.Firmado) continue;
                Comprobar(activas, hora, $"sinfirma-{recurso}:{p.Pid}", true, p.Valor, _u.ProcesoSinFirmaSegundos,
                    $"{p.Nombre} ({p.Pid}) sin firma usa {recurso} por encima del {_u.ProcesoSinFirmaPct} %; ruta={ruta ?? "desconocida"}");
            }
        }

        // Cerrar las alertas cuya condición ya no se cumple.
        foreach (var (clave, e) in _estados.Where(kv => !activas.Contains(kv.Key)).ToList())
        {
            if (e.Abierta)
            {
                var dur = (hora - e.Inicio).TotalSeconds;
                bitacora.Anotar(hora, "alerta-fin", clave.Split(':')[0], "",
                    $"{e.Descripcion}; duró {dur.ToString("0", Inv)} s; pico {e.Pico.ToString("0.#", Inv)}");
            }
            _estados.Remove(clave);
        }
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
            bitacora.Anotar(e.Inicio, "alerta", clave.Split(':')[0], "", $"{descripcion}; valor {valor.ToString("0.#", Inv)}");
        }
    }
}
