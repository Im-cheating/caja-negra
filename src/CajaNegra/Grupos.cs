using System.Text.RegularExpressions;

namespace CajaNegra;

/// <summary>
/// Activa por separado cada grupo de sensores (CPU, gráfica, RAM, fuente, batería, placa, discos):
/// si uno falla (por ejemplo, la fuente no responde porque otro programa la está usando), se sigue con los demás.
/// Es independiente de LibreHardwareMonitor para poder probarlo.
/// </summary>
public static class Grupos
{
    public sealed record Grupo(string Nombre, Action Activar, int Intentos = 1);

    /// <summary>Activa los grupos en orden. Devuelve los que fallaron, con el motivo ya limpio.</summary>
    public static List<(string Nombre, string Motivo)> Activar(IEnumerable<Grupo> grupos, Action<int>? esperarMs = null)
    {
        esperarMs ??= Thread.Sleep;
        var fallidos = new List<(string, string)>();
        foreach (var g in grupos)
        {
            string? motivo = null;
            for (int intento = 1; intento <= Math.Max(1, g.Intentos); intento++)
            {
                try { g.Activar(); motivo = null; break; }
                catch (Exception e)
                {
                    motivo = LimpiarMotivo(e.Message);
                    if (intento < g.Intentos) esperarMs(1000);
                }
            }
            if (motivo != null) fallidos.Add((g.Nombre, motivo));
        }
        return fallidos;
    }

    /// <summary>Quita rutas de dispositivo (\\?\hid#vid_…) que identifican el equipo, y acorta.</summary>
    public static string LimpiarMotivo(string mensaje)
    {
        var m = Regex.Replace(mensaje ?? "", @"\\\\[?.]\\[^\s:;,]+", "<dispositivo>");
        m = m.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return m.Length <= 160 ? m : m[..160] + "…";
    }
}
