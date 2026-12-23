using System.Globalization;
using Microsoft.Extensions.Options;

namespace CajaNegra;

/// <summary>
/// Una sesión va de un arranque del servicio al apagado, a una suspensión o a 24 horas, lo que llegue antes.
/// Cada una tiene su carpeta yyyy-MM-dd_HHmmss.
/// </summary>
public sealed class Sesion
{
    public const string FormatoCarpeta = "yyyy-MM-dd_HHmmss";

    private readonly Opciones _op;
    private readonly ILogger<Sesion> _log;

    public DateTime Inicio { get; private set; }
    public string Carpeta { get; private set; } = "";

    public Sesion(IOptions<Opciones> opciones, ILogger<Sesion> log)
    {
        _op = opciones.Value;
        _log = log;
        Nueva();
    }

    /// <summary>Abre una carpeta de sesión nueva (y limpia las antiguas).</summary>
    public void Nueva()
    {
        var raiz = _op.CarpetaSalida;
        Directory.CreateDirectory(raiz);
        LimpiarAntiguas(raiz, _op.DiasRetencion, _op.MaxMB, _log);

        Inicio = DateTime.Now;
        var nombre = Inicio.ToString(FormatoCarpeta, CultureInfo.InvariantCulture);
        Carpeta = Path.Combine(raiz, nombre);
        // Dos sesiones en el mismo segundo (rotación justo tras arrancar): se espera al siguiente.
        while (Directory.Exists(Carpeta))
        {
            Thread.Sleep(1000);
            Inicio = DateTime.Now;
            Carpeta = Path.Combine(raiz, Inicio.ToString(FormatoCarpeta, CultureInfo.InvariantCulture));
        }
        Directory.CreateDirectory(Carpeta);
        _log.LogInformation(L.T("Sesión en {Carpeta}", "Session in {Carpeta}"), Carpeta);
    }

    public string Ruta(string archivo) => Path.Combine(Carpeta, archivo);

    /// <summary>
    /// ¿Es una carpeta de sesión de la Caja negra? Nombre exacto yyyy-MM-dd_HHmmss, con sesion.txt dentro
    /// y que no sea un enlace. Así, si alguien elige como carpeta de salida una suya (Documentos, por ejemplo),
    /// sus otras carpetas nunca se tocan: ni para borrarlas ni para escribirles un resumen.
    /// </summary>
    public static bool EsCarpetaSesion(string dir, out DateTime fecha)
    {
        fecha = default;
        try
        {
            var info = new DirectoryInfo(dir);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
            if (!DateTime.TryParseExact(info.Name, FormatoCarpeta, CultureInfo.InvariantCulture, DateTimeStyles.None, out fecha)) return false;
            return File.Exists(Path.Combine(dir, "sesion.txt"));
        }
        catch { return false; }
    }

    public static IEnumerable<string> Sesiones(string raiz) =>
        Directory.Exists(raiz)
            ? Directory.EnumerateDirectories(raiz).Where(d => EsCarpetaSesion(d, out _)).OrderBy(d => Path.GetFileName(d), StringComparer.Ordinal)
            : [];

    private static void LimpiarAntiguas(string raiz, int dias, int maxMB, ILogger log)
    {
        var sesiones = Sesiones(raiz).ToList();
        void Borrar(string dir)
        {
            try { new DirectoryInfo(dir).Delete(recursive: true); }
            catch (Exception e) { log.LogWarning(e, L.T("No se pudo borrar la sesión antigua {Dir}", "Could not delete old session {Dir}"), dir); }
        }

        if (dias > 0)
        {
            var limite = DateTime.Now.AddDays(-dias);
            foreach (var dir in sesiones.ToList())
                if (EsCarpetaSesion(dir, out var fecha) && fecha < limite) { Borrar(dir); sesiones.Remove(dir); }
        }

        // Tope de espacio: se borran las más antiguas hasta quedar por debajo.
        if (maxMB > 0)
        {
            long Tam(string d) { try { return new DirectoryInfo(d).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); } catch { return 0; } }
            var tamanos = sesiones.ToDictionary(d => d, Tam);
            long total = tamanos.Values.Sum();
            long tope = maxMB * 1024L * 1024L;
            foreach (var dir in sesiones)
            {
                if (total <= tope) break;
                Borrar(dir);
                total -= tamanos[dir];
            }
        }
    }
}
