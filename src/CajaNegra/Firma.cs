using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace CajaNegra;

/// <summary>
/// Comprueba la firma digital de un ejecutable y obtiene la ruta de un proceso por su PID.
/// Muchos archivos de Windows van firmados "por catálogo" (la firma está en un .cat del sistema, no dentro del
/// archivo): se busca su huella en los catálogos de Windows y se comprueba la firma del catálogo.
/// Solo si esa comprobación no está disponible en el sistema se usa la carpeta como pista, y nunca para
/// carpetas de Windows en las que cualquiera puede escribir (Temp, Tasks, Tracing…).
/// </summary>
public static class Firma
{
    public sealed record Resultado(bool Firmado, string Editor);

    // La caché va por ruta, fecha de modificación y tamaño: si el archivo cambia, se vuelve a comprobar.
    private static readonly ConcurrentDictionary<string, Resultado> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string CarpetaWindows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";
    private static readonly string[] CarpetasWindowsEscribibles = [@"temp\", @"tasks\", @"tracing\", @"debug\", @"serviceprofiles\", @"system32\tasks\", @"syswow64\tasks\", @"registration\crmlog\", @"system32\spool\", @"system32\com\dmp\"];

    /// <summary>El propio ejecutable de la Caja negra (no lleva firma: se reconoce por su ruta exacta).</summary>
    public static readonly string? EsteProgramaRuta = Environment.ProcessPath;

    public static Resultado Verificar(string? ruta)
    {
        if (string.IsNullOrEmpty(ruta) || !File.Exists(ruta)) return new Resultado(false, L.T("desconocido (no se pudo leer)", "unknown (could not read)"));
        string clave;
        try { var fi = new FileInfo(ruta); clave = $"{ruta}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}"; }
        catch { clave = ruta; }
        return Cache.GetOrAdd(clave, _ =>
        {
            var r = ruta;
            if (VerificarConfianza(r))
            {
                string editor;
                try
                {
                    var cert = X509Certificate.CreateFromSignedFile(r);
                    editor = new X509Certificate2(cert).GetNameInfo(X509NameType.SimpleName, false);
                }
                catch { editor = L.T("firmado", "signed"); }
                return new Resultado(true, editor);
            }
            var catalogo = VerificarCatalogo(r);
            if (catalogo == true) return new Resultado(true, L.T("Microsoft Windows (catálogo)", "Microsoft Windows (catalog)"));
            // Sin poder consultar los catálogos (catalogo == null), la carpeta de Windows sirve de pista, salvo sus carpetas escribibles.
            if (catalogo is null && EnCarpetaWindowsProtegida(r))
                return new Resultado(true, L.T("Windows (catálogo, sin comprobar)", "Windows (catalog, not verified)"));
            return new Resultado(false, L.T("sin firma", "unsigned"));
        });
    }

    public static bool EnCarpetaWindowsProtegida(string ruta) => EnCarpetaWindowsProtegida(ruta, CarpetaWindows);

    /// <summary>¿Dentro de la carpeta de Windows (con "\" final: no vale "C:\WindowsX") y fuera de sus carpetas escribibles?</summary>
    public static bool EnCarpetaWindowsProtegida(string ruta, string carpetaWindows)
    {
        carpetaWindows = carpetaWindows.TrimEnd('\\') + "\\";
        if (carpetaWindows.Length < 3 || !ruta.StartsWith(carpetaWindows, StringComparison.OrdinalIgnoreCase)) return false;
        var resto = ruta[carpetaWindows.Length..].ToLowerInvariant();
        return !CarpetasWindowsEscribibles.Any(c => resto.StartsWith(c, StringComparison.Ordinal));
    }

    /// <summary>
    /// true: la huella del archivo está en un catálogo de Windows con firma válida. false: no está o la firma no vale.
    /// null: no se pudo consultar (API no disponible o error del sistema).
    /// </summary>
    private static bool? VerificarCatalogo(string ruta)
    {
        try
        {
            using var fs = new FileStream(ruta, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bool consultado = false;
            // Los catálogos actuales usan SHA-256; los antiguos, SHA-1 (contexto sin algoritmo).
            foreach (var algoritmo in new[] { "SHA256", null })
            {
                IntPtr admin;
                bool ok = algoritmo is null
                    ? CryptCATAdminAcquireContext(out admin, IntPtr.Zero, 0)
                    : CryptCATAdminAcquireContext2(out admin, IntPtr.Zero, algoritmo, IntPtr.Zero, 0);
                if (!ok) continue;
                consultado = true;
                try
                {
                    uint tam = 0;
                    var h = fs.SafeFileHandle.DangerousGetHandle();
                    bool calc = algoritmo is null
                        ? CryptCATAdminCalcHashFromFileHandle(h, ref tam, null, 0)
                        : CryptCATAdminCalcHashFromFileHandle2(admin, h, ref tam, null, 0);
                    if (tam == 0) continue;
                    var huella = new byte[tam];
                    calc = algoritmo is null
                        ? CryptCATAdminCalcHashFromFileHandle(h, ref tam, huella, 0)
                        : CryptCATAdminCalcHashFromFileHandle2(admin, h, ref tam, huella, 0);
                    if (!calc) continue;
                    var info = CryptCATAdminEnumCatalogFromHash(admin, huella, tam, 0, IntPtr.Zero);
                    if (info == IntPtr.Zero) continue; // no está en ningún catálogo con este algoritmo
                    try
                    {
                        var cat = new CATALOG_INFO { cbStruct = (uint)Marshal.SizeOf<CATALOG_INFO>() };
                        if (!CryptCATCatalogInfoFromContext(info, ref cat, 0)) continue;
                        if (VerificarMiembroCatalogo(ruta, cat.wszCatalogFile, huella, admin)) return true;
                    }
                    finally { CryptCATAdminReleaseCatalogContext(admin, info, 0); }
                }
                finally { CryptCATAdminReleaseContext(admin, 0); }
            }
            return consultado ? false : null;
        }
        catch (EntryPointNotFoundException) { return null; }
        catch (DllNotFoundException) { return null; }
        catch { return false; }
    }

    private static bool VerificarMiembroCatalogo(string ruta, string catalogo, byte[] huella, IntPtr admin)
    {
        var etiqueta = Convert.ToHexString(huella);
        var pHuella = Marshal.AllocHGlobal(huella.Length);
        var pInfo = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_CATALOG_INFO>());
        try
        {
            Marshal.Copy(huella, 0, pHuella, huella.Length);
            var info = new WINTRUST_CATALOG_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_CATALOG_INFO>(),
                pcwszCatalogFilePath = catalogo,
                pcwszMemberTag = etiqueta,
                pcwszMemberFilePath = ruta,
                pbCalculatedFileHash = pHuella,
                cbCalculatedFileHash = (uint)huella.Length,
                hCatAdmin = admin,
            };
            Marshal.StructureToPtr(info, pInfo, false);
            var datos = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2,           // WTD_UI_NONE
                fdwRevocationChecks = 0,  // WTD_REVOKE_NONE: sin consultas a internet
                dwUnionChoice = 2,        // WTD_CHOICE_CATALOG
                pFile = pInfo,
                dwStateAction = 1,        // WTD_STATEACTION_VERIFY
                dwProvFlags = 0x00001000, // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            var accion = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            int r = WinVerifyTrust(IntPtr.Zero, ref accion, ref datos);
            datos.dwStateAction = 2; // WTD_STATEACTION_CLOSE
            WinVerifyTrust(IntPtr.Zero, ref accion, ref datos);
            Marshal.DestroyStructure<WINTRUST_CATALOG_INFO>(pInfo);
            return r == 0;
        }
        finally { Marshal.FreeHGlobal(pInfo); Marshal.FreeHGlobal(pHuella); }
    }

    /// <summary>
    /// Carpetas inusuales para un programa: Temp, Descargas y Acceso público siempre; AppData solo si el programa
    /// no tiene firma válida (muchas aplicaciones firmadas, como GitHub Desktop, Discord o WhatsApp, se instalan ahí).
    /// </summary>
    public static bool EsRutaSospechosa(string? ruta, bool firmado = false)
    {
        if (string.IsNullOrEmpty(ruta)) return false;
        var r = ruta.ToLowerInvariant();
        if (r.Contains(@"\temp\") || r.Contains(@"\tmp\")) return true;
        if (r.Contains(@"\downloads\") || r.Contains(@"\descargas\")) return true;
        if (r.Contains(@"\users\public\")) return true;
        if (!firmado && r.Contains(@"\appdata\") && !r.Contains(@"\appdata\local\programs\") && !r.Contains(@"\appdata\local\microsoft\")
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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_CATALOG_INFO
    {
        public uint cbStruct;
        public uint dwCatalogVersion;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszCatalogFilePath;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszMemberTag;
        [MarshalAs(UnmanagedType.LPWStr)] public string pcwszMemberFilePath;
        public IntPtr hMemberFile;
        public IntPtr pbCalculatedFileHash;
        public uint cbCalculatedFileHash;
        public IntPtr pcCatalogContext;
        public IntPtr hCatAdmin;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CATALOG_INFO
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string wszCatalogFile;
    }

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminAcquireContext(out IntPtr admin, IntPtr subsystem, uint flags);

    [DllImport("wintrust.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptCATAdminAcquireContext2(out IntPtr admin, IntPtr subsystem, string hashAlgorithm, IntPtr strongHashPolicy, uint flags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle(IntPtr file, ref uint hashSize, byte[]? hash, uint flags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern bool CryptCATAdminCalcHashFromFileHandle2(IntPtr admin, IntPtr file, ref uint hashSize, byte[]? hash, uint flags);

    [DllImport("wintrust.dll", SetLastError = true)]
    private static extern IntPtr CryptCATAdminEnumCatalogFromHash(IntPtr admin, byte[] hash, uint hashSize, uint flags, IntPtr prevCatInfo);

    [DllImport("wintrust.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptCATCatalogInfoFromContext(IntPtr catInfo, ref CATALOG_INFO info, uint flags);

    [DllImport("wintrust.dll")]
    private static extern bool CryptCATAdminReleaseCatalogContext(IntPtr admin, IntPtr catInfo, uint flags);

    [DllImport("wintrust.dll")]
    private static extern bool CryptCATAdminReleaseContext(IntPtr admin, uint flags);

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr h);
}
