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

    /// <summary>Idioma de los textos para personas: "es" o "en". Lo pone el instalador.</summary>
    public string Idioma { get; set; } = "es";

    /// <summary>Tope de espacio para todas las sesiones, en MB. Al pasarlo se borran las más antiguas. 0 = sin tope.</summary>
    public int MaxMB { get; set; } = 2048;

    /// <summary>Si queda menos espacio libre que esto (MB) en el disco de los registros, se deja de grabar hasta que haya.</summary>
    public int MinLibreMB { get; set; } = 1024;

    /// <summary>Con el portátil a batería, una muestra cada tantos milisegundos (gasta menos). 0 = igual que enchufado.</summary>
    public int IntervaloBateriaMs { get; set; } = 5000;

    /// <summary>Si pasa más que esto sin muestras (suspensión, hibernación, inicio rápido), se cierra la sesión y se abre otra.</summary>
    public int HuecoNuevaSesionSegundos { get; set; } = 60;

    /// <summary>Una sesión que dura más que esto se cierra y se abre otra, para que cada informe cubra como mucho un día.</summary>
    public int HorasMaxSesion { get; set; } = 24;

    public UmbralesAlerta Alertas { get; set; } = new();
}

/// <summary>
/// Límites para las alertas. 0 = automático según el hardware detectado (ver Alertas.LimiteAuto);
/// cualquier otro valor se usa tal cual. Ejemplo: un Ryzen X3D se frena hacia 89 °C y un Intel moderno hacia 100 °C.
/// </summary>
public sealed class UmbralesAlerta
{
    public double CpuTemperaturaC { get; set; }
    public double GpuTemperaturaC { get; set; }
    public double GpuHotspotC { get; set; }
    public double GpuMemoriaC { get; set; }
    public double DiscoTemperaturaC { get; set; }
    public double RamUsoPct { get; set; } = 90;
    public double DiscoActividadPct { get; set; } = 99;
    public int DiscoActividadSegundos { get; set; } = 10;
    public double ProcesoSinFirmaPct { get; set; } = 50;
    public int ProcesoSinFirmaSegundos { get; set; } = 60;
}
