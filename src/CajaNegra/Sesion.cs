using System.Globalization;
using Microsoft.Extensions.Options;

namespace CajaNegra;

/// <summary>Una sesión va de un arranque del servicio al siguiente apagado. Cada una tiene su carpeta.</summary>
public sealed class Sesion
{
    public DateTime Inicio { get; } = DateTime.Now;
    public string Carpeta { get; }

    public Sesion(IOptions<Opciones> opciones, ILogger<Sesion> log)
    {
        var raiz = opciones.Value.CarpetaSalida;
        Directory.CreateDirectory(raiz);
        LimpiarAntiguas(raiz, opciones.Value.DiasRetencion, log);

        Carpeta = Path.Combine(raiz, Inicio.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(Carpeta);
        log.LogInformation("Sesión en {Carpeta}", Carpeta);
    }

    public string Ruta(string archivo) => Path.Combine(Carpeta, archivo);

    private static void LimpiarAntiguas(string raiz, int dias, ILogger log)
    {
        if (dias <= 0) return;
        var limite = DateTime.Now.AddDays(-dias);
        foreach (var dir in Directory.EnumerateDirectories(raiz))
        {
            try
            {
                // Solo se borran carpetas que son sesiones de la Caja negra: nombre exacto yyyy-MM-dd_HHmmss,
                // con sesion.txt dentro, y que no sean enlaces. Si alguien elige como carpeta de salida una suya
                // (Documentos, por ejemplo), sus otras carpetas no se tocan.
                var info = new DirectoryInfo(dir);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (!DateTime.TryParseExact(info.Name, "yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fecha)) continue;
                if (!File.Exists(Path.Combine(dir, "sesion.txt"))) continue;
                if (fecha < limite) info.Delete(recursive: true);
            }
            catch (Exception e)
            {
                log.LogWarning(e, "No se pudo borrar la sesión antigua {Dir}", dir);
            }
        }
    }
}
