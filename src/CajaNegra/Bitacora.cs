using System.Globalization;

namespace CajaNegra;

/// <summary>
/// eventos.csv: una fila por momento (evento de Windows, programa que arranca, alerta).
/// La usan varios hilos a la vez, por eso escribe con un candado.
/// </summary>
public sealed class Bitacora : IDisposable
{
    public const string FormatoHora = "yyyy-MM-dd HH:mm:ss";
    private readonly EscritorCsv _csv;
    private readonly object _candado = new();

    public Bitacora(Sesion sesion)
    {
        _csv = new EscritorCsv(sesion.Ruta("eventos.csv"), ["hora", "tipo", "origen", "id", "detalle"]);
    }

    public void Anotar(DateTime hora, string tipo, string origen, string id, string detalle)
    {
        var limpio = detalle.Replace("\r", " ").Replace("\n", " ").Trim();
        if (limpio.Length > 400) limpio = limpio[..400] + "…";
        lock (_candado)
        {
            _csv.EscribirFila([hora.ToString(FormatoHora, CultureInfo.InvariantCulture), tipo, origen, id, limpio]);
        }
    }

    public void Dispose()
    {
        lock (_candado) _csv.Dispose();
    }
}
