namespace CajaNegra;

/// <summary>
/// Idioma de los textos para personas (resumen.md, alertas, detalles de eventos y consola).
/// Los archivos de datos usan claves fijas que no cambian con el idioma: los tipos de eventos.csv
/// ("evento", "alerta", "arranque"…), las claves de sesion.txt ("Inicio: ", "Fin: "…) y los nombres
/// de columna (CPU, GPU, RAM, Disk0…). Así el resumen puede leer sesiones de cualquier idioma y versión.
/// El programa se compila con InvariantGlobalization y no puede detectar el idioma de Windows:
/// lo elige el instalador y lo guarda en appsettings.json ("Idioma": "es" o "en").
/// </summary>
public static class L
{
    public static bool En { get; private set; }

    public static void Elegir(string? idioma) =>
        En = string.Equals(idioma?.Trim(), "en", StringComparison.OrdinalIgnoreCase);

    /// <summary>El texto en el idioma elegido.</summary>
    public static string T(string es, string en) => En ? en : es;
}
