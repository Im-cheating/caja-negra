namespace CajaNegra;

public sealed class Opciones
{
    /// <summary>Carpeta donde se crea una subcarpeta por sesión.</summary>
    public string CarpetaSalida { get; set; } = @"C:\ProgramData\CajaNegra\sesiones";

    /// <summary>Cada cuánto se toma una muestra, en milisegundos.</summary>
    public int IntervaloMs { get; set; } = 1000;

    /// <summary>Cuántos procesos se guardan por recurso (CPU, GPU, RAM) en cada muestra.</summary>
    public int TopProcesos { get; set; } = 5;

    /// <summary>Por debajo de este uso de CPU (%) un proceso no entra en el top.</summary>
    public double UmbralCpuProcesoPct { get; set; } = 0.5;

    /// <summary>Por debajo de este uso de GPU (%) un proceso no entra en el top.</summary>
    public double UmbralGpuProcesoPct { get; set; } = 0.5;

    /// <summary>"esencial" guarda unos 40 sensores clave; "todo" guarda cada sensor que se detecte.</summary>
    public string ModoSensores { get; set; } = "esencial";

    /// <summary>Las sesiones más antiguas que esto se borran al arrancar. 0 = nunca.</summary>
    public int DiasRetencion { get; set; } = 30;

    /// <summary>Registrar cada programa que arranca (ruta, proceso padre, firma).</summary>
    public bool RegistrarArranques { get; set; } = true;

    /// <summary>Generar resumen.md de la sesión anterior al arrancar.</summary>
    public bool GenerarResumen { get; set; } = true;

    /// <summary>Ocultar usuario, nombre del equipo y rutas personales en el resumen.</summary>
    public bool AnonimizarResumen { get; set; } = false;

    public UmbralesAlerta Alertas { get; set; } = new();
}

/// <summary>
/// Límites para las alertas. Son configurables porque cada hardware tiene los suyos:
/// por ejemplo un Ryzen X3D se frena hacia 89 °C y un Intel moderno hacia 100 °C.
/// </summary>
public sealed class UmbralesAlerta
{
    public double CpuTemperaturaC { get; set; } = 85;
    public double GpuTemperaturaC { get; set; } = 83;
    public double GpuHotspotC { get; set; } = 95;
    public double DiscoTemperaturaC { get; set; } = 70;
    public double RamUsoPct { get; set; } = 90;
    public double DiscoActividadPct { get; set; } = 99;
    public int DiscoActividadSegundos { get; set; } = 10;
    public double ProcesoSinFirmaPct { get; set; } = 50;
    public int ProcesoSinFirmaSegundos { get; set; } = 60;
}
