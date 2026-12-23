using System.Text;

namespace CajaNegra;

/// <summary>Lector mínimo de CSV (comas y comillas dobles), suficiente para los archivos que escribe el propio programa.</summary>
public static class Csv
{
    public static IEnumerable<string[]> Leer(string ruta)
    {
        if (!File.Exists(ruta)) yield break;
        using var fs = new FileStream(ruta, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var lector = new StreamReader(fs, Encoding.UTF8);
        string? linea;
        while ((linea = lector.ReadLine()) != null)
        {
            if (linea.Length == 0) continue;
            yield return Partir(linea);
        }
    }

    public static string[] Partir(string linea)
    {
        var celdas = new List<string>();
        var sb = new StringBuilder();
        bool entreComillas = false;
        for (int i = 0; i < linea.Length; i++)
        {
            char c = linea[i];
            if (entreComillas)
            {
                if (c == '"' && i + 1 < linea.Length && linea[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') entreComillas = false;
                else sb.Append(c);
            }
            else if (c == '"') entreComillas = true;
            else if (c == ',') { celdas.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(c);
        }
        celdas.Add(sb.ToString());
        return celdas.ToArray();
    }
}
