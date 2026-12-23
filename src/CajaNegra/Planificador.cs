namespace CajaNegra;

/// <summary>
/// Decide qué hace el registrador en cada tic, con tiempos de un reloj monótono en milisegundos
/// (Environment.TickCount64): así un cambio de hora no parece una suspensión ni detiene las muestras.
/// </summary>
public static class Planificador
{
    public enum Paso { Muestra, Hueco, Rotar, Saltar }

    public static Paso Decidir(long ahoraMs, long ultimaMs, long inicioSesionMs, bool aBateria, Opciones op)
    {
        long desde = ahoraMs - ultimaMs;
        if (op.HuecoNuevaSesionSegundos > 0 && desde > op.HuecoNuevaSesionSegundos * 1000L) return Paso.Hueco;
        if (op.HorasMaxSesion > 0 && ahoraMs - inicioSesionMs > op.HorasMaxSesion * 3_600_000L) return Paso.Rotar;
        if (aBateria && op.IntervaloBateriaMs > op.IntervaloMs && desde < op.IntervaloBateriaMs - 100) return Paso.Saltar;
        return Paso.Muestra;
    }
}
