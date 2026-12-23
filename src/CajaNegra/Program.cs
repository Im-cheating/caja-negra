using System.Text;
using CajaNegra;

// Caja negra del PC, versión 0.9.
// - Sin argumentos: registra (como servicio de Windows o, abierto a mano como administrador, en una consola).
// - "resumen [carpeta] [--anonimizar]": genera resumen.md de una sesión y termina.
try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

if (args.Length > 0 && args[0].Equals("resumen", StringComparison.OrdinalIgnoreCase))
{
    bool anonimizar = args.Contains("--anonimizar", StringComparer.OrdinalIgnoreCase);
    var carpeta = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--"));
    if (carpeta is null)
    {
        var op = new Opciones();
        new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json", optional: true)
            .Build().GetSection("CajaNegra").Bind(op);
        var raiz = op.CarpetaSalida;
        carpeta = Directory.Exists(raiz)
            ? Directory.EnumerateDirectories(raiz).OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal).FirstOrDefault()
            : null;
    }
    if (carpeta is null || !Directory.Exists(carpeta))
    {
        Console.Error.WriteLine("No encontré ninguna sesión. Uso: CajaNegra.exe resumen [carpeta] [--anonimizar]");
        return 1;
    }
    var ruta = Path.Combine(carpeta, "resumen.md");
    File.WriteAllText(ruta, Resumen.Generar(carpeta, anonimizar), new UTF8Encoding(false));
    Console.WriteLine("Resumen guardado en " + ruta);
    return 0;
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Services.AddWindowsService(o => o.ServiceName = "CajaNegra");
builder.Services.Configure<Opciones>(builder.Configuration.GetSection("CajaNegra"));
builder.Services.AddSingleton<Sesion>();
builder.Services.AddSingleton<Bitacora>();
builder.Services.AddSingleton<LectorSensores>();
builder.Services.AddSingleton<LectorProcesos>();
builder.Services.AddSingleton<LectorEventos>();
builder.Services.AddSingleton<VigilanteArranques>();
builder.Services.AddSingleton<Alertas>();
builder.Services.AddHostedService<Registrador>();

builder.Build().Run();
return 0;
