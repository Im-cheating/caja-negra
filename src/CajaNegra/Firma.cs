using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace CajaNegra;

/// <summary>
/// Comprueba la firma digital de un ejecutable y obtiene la ruta de un proceso por su PID.
/// Limitación: muchos archivos de Windows van firmados "por catálogo" y no llevan la firma dentro;
/// a esos, si están en la carpeta de Windows, se les marca como "Windows (catálogo)" y no como sospechosos.
/// </summary>
public static class Firma
{
    public sealed record Resultado(bool Firmado, string Editor);

    private static readonly ConcurrentDictionary<string, Resultado> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string CarpetaWindows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    public static Resultado Verificar(string? ruta)
    {
        if (string.IsNullOrEmpty(ruta) || !File.Exists(ruta)) return new Resultado(false, L.T("desconocido (no se pudo leer)", "unknown (could not read)"));
        return Cache.GetOrAdd(ruta, r =>
        {
            if (VerificarConfianza(r))
            {
                string editor;
                try
                {
                    var cert = X509Certificate.CreateFromSignedFile(r);
                    editor = new X509Certificate2(cert).GetNameInfo(X509NameType.SimpleName, false);
                }
                catch { editor = "firmado"; }
                return new Resultado(true, editor);
            }
            if (r.StartsWith(CarpetaWindows, StringComparison.OrdinalIgnoreCase))
                return new Resultado(true, L.T("Windows (catálogo)", "Windows (catalog)"));
            return new Resultado(false, L.T("sin firma", "unsigned"));
        });
    }

    /// <summary>Carpetas desde donde no suele arrancar software legítimo instalado.</summary>
    public static bool EsRutaSospechosa(string? ruta)
    {
        if (string.IsNullOrEmpty(ruta)) return false;
        var r = ruta.ToLowerInvariant();
        if (r.Contains(@"\temp\") || r.Contains(@"\tmp\")) return true;
        if (r.Contains(@"\downloads\") || r.Contains(@"\descargas\")) return true;
        if (r.Contains(@"\users\public\")) return true;
        if (r.Contains(@"\appdata\") && !r.Contains(@"\appdata\local\programs\") && !r.Contains(@"\appdata\local\microsoft\")
            && !r.Contains(@"\appdata\roaming\microsoft\")) return true;
        return false;
    }

    public static string? RutaDeProceso(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int tam = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref tam) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    private static bool VerificarConfianza(string ruta)
    {
        var archivo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = ruta,
        };
        var pArchivo = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(archivo, pArchivo, false);
            var datos = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,           // WTD_UI_NONE
                fdwRevocationChecks = 0,  // WTD_REVOKE_NONE: sin consultas a internet
                dwUnionChoice = 1,        // WTD_CHOICE_FILE
                pFile = pArchivo,
                dwStateAction = 1,        // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00001000, // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            var accion = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            int r = WinVerifyTrust(IntPtr.Zero, ref accion, ref datos);
            datos.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, ref accion, ref datos);
            return r == 0;
        }
        catch { return false; }
        finally { Marshal.FreeHGlobal(pArchivo); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);
}
