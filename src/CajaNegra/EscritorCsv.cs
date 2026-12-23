using System.Text;

namespace CajaNegra;

/// <summary>
/// Escribe un CSV fila a fila y fuerza cada fila al disco, para que un corte de energía
/// no se lleve más que la última muestra.
/// </summary>
public sealed class EscritorCsv : IDisposable
{
    private readonly FileStream _archivo;
    private readonly StreamWriter _escritor;

    public EscritorCsv(string ruta, IEnumerable<string> cabecera)
    {
        _archivo = new FileStream(ruta, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024);
        _escritor = new StreamWriter(_archivo, new UTF8Encoding(false)) { NewLine = "\n" };
        EscribirFila(cabecera);
    }

    public void EscribirFila(IEnumerable<string> celdas)
    {
        _escritor.WriteLine(string.Join(',', celdas.Select(Escapar)));
        _escritor.Flush();
        _archivo.Flush(flushToDisk: true);
    }

    private static string Escapar(string celda)
    {
        if (celda.IndexOfAny([',', '"', '\n', '\r']) < 0) return celda;
        return '"' + celda.Replace("\"", "\"\"") + '"';
    }

    public void Dispose()
    {
        _escritor.Dispose();
    }
}
