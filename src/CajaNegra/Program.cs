using System.Text;
using CajaNegra;

// Caja negra del PC, versión 0.10.
// - Sin argumentos: registra (como servicio de Windows o, abierto a mano como administrador, en una consola).
// - "resumen [carpeta] [--anonimizar]": genera resumen.md de una sesión y termina.
try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

if (args.Length > 0 && args[0].Equals("resumen", StringComparison.OrdinalIgnoreCase))
{
    bool anonimizar = args.Contains("--anonimizar", StringComparer.OrdinalIgnoreCase);
    var op = new Opciones();
    new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory).AddJsonFile("appsettings.json", optional: true)
        .Build().GetSection("CajaNegra").Bind(op);
    var idioma = args.SkipWhile(a => !a.Equals("--idioma", StringComparison.OrdinalIgnoreCase)).Skip(1).FirstOrDefault();
    L.Elegir(idioma ?? op.Idioma);
    var carpeta = args.Skip(1).Where((a, i) => !a.StartsWith("--") && !(i > 0 && args[i].Equals("--idioma", StringComparison.OrdinalIgnoreCase))).FirstOrDefault();
    if (carpeta is null)
    {
        var raiz = op.CarpetaSalida;
        carpeta = Directory.Exists(raiz) ? Sesion.Sesiones(raiz).LastOrDefault() : null;
    }
    if (carpeta is null || !Directory.Exists(carpeta))
    {
        Console.Error.WriteLine(L.T("No encontré ninguna sesión. Uso: CajaNegra.exe resumen [carpeta] [--anonimizar] [--idioma es|en]",
            "No session found. Usage: CajaNegra.exe resumen [folder] [--anonimizar] [--idioma es|en]"));
        return 1;
    }
    var ruta = Path.Combine(carpeta, "resumen.md");
    File.WriteAllText(ruta, Resumen.Generar(carpeta, anonimizar), new UTF8Encoding(false));
    Console.WriteLine(L.T("Resumen guardado en ", "Report saved to ") + ruta);
    return 0;
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});

builder.Services.AddWindowsService(o => o.ServiceName = "CajaNegra");
builder.Services.Configure<Opciones>(builder.Configuration.GetSection("CajaNegra"));
L.Elegir(builder.Configuration.GetSection("CajaNegra")["Idioma"]);
builder.Services.AddSingleton<Sesion>();
builder.Services.AddSingleton<Bitacora>();
builder.Services.AddSingleton<LectorSensores>();
builder.Services.AddSingleton<LectorProcesos>();
builder.Services.AddSingleton<LectorEventos>();
builder.Services.AddSingleton<VigilanteArranques>();
builder.Services.AddSingleton<Alertas>();
builder.Services.AddHostedService<Registrador>();

builder.Build().Run();
// Si el registro cayó por un error, código 1 (como servicio ya terminó antes con Environment.Exit(1)).
return Registrador.Fallo ? 1 : 0;
