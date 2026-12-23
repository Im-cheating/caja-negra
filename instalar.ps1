# Instala Caja negra como servicio de Windows. Ejecutar en PowerShell como administrador:
#   powershell -ExecutionPolicy Bypass -File .\instalar.ps1
# Installs Caja negra (PC black box) as a Windows service. Run in PowerShell as administrator.
# Opciones sin preguntas / unattended options:
#   -SinPawnIO o -ConPawnIO (este último acepta el riesgo de PawnIO sin mostrar el aviso / accepts the PawnIO risk without the warning)
#   -Idioma es|en  (por defecto, el de Windows o el de la instalación anterior / default: previous install, else Windows language)
# Al actualizar se conserva la elección anterior y tu configuración; si era "con PawnIO" y ya no está instalado, se vuelve a avisar.
param([switch]$SinPawnIO, [switch]$ConPawnIO, [ValidateSet('es', 'en')][string]$Idioma)
$ErrorActionPreference = 'Stop'

# Rutas de 64 bits aunque se abra la PowerShell de 32 bits.
$programas = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$destino = Join-Path $programas 'CajaNegra'
$origen  = $PSScriptRoot
$datos   = Join-Path $env:ProgramData 'CajaNegra'
$estado  = Join-Path $datos 'instalacion.json'
$config  = Join-Path $destino 'appsettings.json'

function Read-Json($ruta) {
    if (Test-Path $ruta) { try { return Get-Content $ruta -Raw -Encoding UTF8 | ConvertFrom-Json } catch { } }
    return $null
}

# Idioma: parámetro, el de la instalación anterior o el de Windows. Ojo: ninguna variable puede llamarse como un parámetro.
$configAnterior = Read-Json $config
$lang = $Idioma
if (-not $lang -and $configAnterior -and $configAnterior.CajaNegra.Idioma -in @('es', 'en')) { $lang = $configAnterior.CajaNegra.Idioma }
if (-not $lang) { $lang = if ((Get-UICulture).TwoLetterISOLanguageName -eq 'es') { 'es' } else { 'en' } }
function T([string]$es, [string]$en) { if ($lang -eq 'en') { $en } else { $es } }

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw (T 'Abre PowerShell como administrador y vuelve a ejecutar este script.' 'Open PowerShell as administrator and run this script again.')
}

# Arquitectura y versión de Windows. El programa es de x64: en ARM64 corre emulado y sin PawnIO.
$arq = $null
try { $arq = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString() } catch { }
if (-not $arq) { $arq = if ($env:PROCESSOR_ARCHITEW6432) { $env:PROCESSOR_ARCHITEW6432 } else { $env:PROCESSOR_ARCHITECTURE } }
$arm = $arq -match '^(Arm64|ARM64)$'
if (-not $arm -and $arq -notmatch '^(X64|AMD64)$') {
    throw (T "La Caja negra necesita Windows de 64 bits (x64). Este equipo es $arq." "Caja negra needs 64-bit Windows (x64). This PC is $arq.")
}
$build = [int](Get-CimInstance Win32_OperatingSystem).BuildNumber
if ($build -lt 17763) {
    throw (T "La Caja negra necesita Windows 10 versión 1809 o posterior (compilación 17763). Este equipo tiene la $build." `
             "Caja negra needs Windows 10 version 1809 or later (build 17763). This PC has build $build.")
}
if ($build -lt 22000) { Write-Warning (T 'Windows 10: debería funcionar, pero solo se ha probado en Windows 11.' 'Windows 10: it should work, but it has only been tested on Windows 11.') }
if ($arm) { Write-Warning (T 'Windows ARM64: el programa corre emulado como x64 y sin PawnIO. No se ha probado.' 'Windows on ARM64: the program runs under x64 emulation and without PawnIO. Untested.') }

New-Item -ItemType Directory -Force -Path $datos | Out-Null

# PawnIO: versión fija y comprobada. Si algo no coincide, se sigue sin él.
$PawnIOVersion = '2.2.0'
$PawnIOUrl     = "https://github.com/namazso/PawnIO.Setup/releases/download/$PawnIOVersion/PawnIO_setup.exe"
$PawnIOSha256  = '1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032'

function Test-PawnIO { [bool](Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO' -ErrorAction SilentlyContinue) }

function Confirm-PawnIO {
    Add-Type -AssemblyName System.Windows.Forms
    $texto = T ("PawnIO es un controlador que se ejecuta en el kernel, la parte más protegida de Windows.`n`n" +
                "Si tienes juegos con anticheat (por ejemplo, Valorant), puede causar problemas: que el juego no abra, " +
                "que te expulse o incluso una sanción. No sabemos cómo lo trata cada juego.`n`n" +
                "¿Quieres instalarlo de todas formas?") `
               ("PawnIO is a driver that runs in the kernel, the most protected part of Windows.`n`n" +
                "If you play games with anti-cheat (for example, Valorant), it can cause problems: the game may not start, " +
                "may kick you or even ban you. We do not know how each game treats it.`n`n" +
                "Do you want to install it anyway?")
    $r = [System.Windows.Forms.MessageBox]::Show($texto, (T 'Caja negra: aviso sobre PawnIO' 'Caja negra: PawnIO warning'),
        [System.Windows.Forms.MessageBoxButtons]::YesNo, [System.Windows.Forms.MessageBoxIcon]::Warning,
        [System.Windows.Forms.MessageBoxDefaultButton]::Button2)
    return $r -eq [System.Windows.Forms.DialogResult]::Yes
}

function Install-PawnIO {
    # Se descarga en una carpeta en la que solo pueden escribir SYSTEM y los administradores,
    # para que nadie pueda cambiar el archivo entre la comprobación y la ejecución.
    $carpeta = Join-Path $datos 'descargas'
    New-Item -ItemType Directory -Force -Path $carpeta | Out-Null
    icacls $carpeta /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' *> $null
    $archivo = Join-Path $carpeta "PawnIO_setup_$PawnIOVersion.exe"
    try {
        Write-Host (T "Descargando PawnIO $PawnIOVersion desde su página oficial..." "Downloading PawnIO $PawnIOVersion from its official page...")
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $PawnIOUrl -OutFile $archivo -UseBasicParsing
        $hash = (Get-FileHash $archivo -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($hash -ne $PawnIOSha256) { Write-Warning (T "La huella de PawnIO no coincide ($hash). No se instala." "PawnIO's hash does not match ($hash). Not installing."); return $false }
        $firma = Get-AuthenticodeSignature $archivo
        if ($firma.Status -ne 'Valid' -or $firma.SignerCertificate.Subject -notmatch 'namazso') {
            Write-Warning (T 'La firma de PawnIO no es válida o no es de namazso. No se instala.' "PawnIO's signature is not valid or not from namazso. Not installing."); return $false
        }
        $p = Start-Process $archivo -ArgumentList '-install', '-silent' -Wait -PassThru
        # 3010 = instalado, pero Windows pide reiniciar.
        if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) { Write-Warning (T "El instalador de PawnIO terminó con el código $($p.ExitCode)." "The PawnIO installer exited with code $($p.ExitCode)."); return $false }
        if ($p.ExitCode -eq 3010) { Write-Host (T 'PawnIO pide reiniciar el PC para funcionar.' 'PawnIO needs a restart to work.') }
        return (Test-PawnIO)
    }
    catch { Write-Warning ((T 'No se pudo instalar PawnIO: ' 'Could not install PawnIO: ') + $_.Exception.Message); return $false }
    finally { Remove-Item $archivo -Force -ErrorAction SilentlyContinue }
}

# Elegir PawnIO: parámetro, elección anterior o pregunta (sin PawnIO por defecto).
$anterior = Read-Json $estado
# Si PawnIO ya no está (lo quitó el usuario), deja de contar como nuestro: así no se ofrece quitar uno que instale otro programa.
$instaladoPorNosotros = ($null -ne $anterior) -and ($anterior.PawnIOInstaladoPorCajaNegra -eq $true) -and (Test-PawnIO)
$aceptado = $ConPawnIO.IsPresent
if ($arm) { $quiere = $false }
elseif ($SinPawnIO) { $quiere = $false }
elseif ($ConPawnIO) { $quiere = $true }
elseif ($null -ne $anterior) {
    $quiere = ($anterior.ConPawnIO -eq $true)
    Write-Host (T "Se conserva la elección anterior: $(if ($quiere) {'con'} else {'sin'}) PawnIO." "Keeping the previous choice: $(if ($quiere) {'with'} else {'without'}) PawnIO.")
}
else {
    $opciones = [System.Management.Automation.Host.ChoiceDescription[]]@(
        (New-Object System.Management.Automation.Host.ChoiceDescription (T '&Sin PawnIO (recomendado)' '&Without PawnIO (recommended)'),
            (T 'Registra la gráfica, la RAM, los discos, la fuente, los procesos y los eventos, pero no la temperatura ni el consumo de la CPU.' 'Logs the GPU, RAM, disks, PSU, processes and events, but not CPU temperature or power.')),
        (New-Object System.Management.Automation.Host.ChoiceDescription (T '&Con PawnIO' 'With &PawnIO'),
            (T 'Además lee la temperatura, el consumo y el voltaje de la CPU y los sensores de la placa. Instala un controlador de kernel.' 'Also reads CPU temperature, power and voltage and motherboard sensors. Installs a kernel driver.')))
    $quiere = $Host.UI.PromptForChoice('PawnIO', (T '¿Cómo quieres instalar la Caja negra?' 'How do you want to install Caja negra?'), $opciones, 0) -eq 1
}

$pawnActivo = $false
if ($quiere) {
    if (Test-PawnIO) { Write-Host (T 'PawnIO ya está instalado.' 'PawnIO is already installed.'); $pawnActivo = $true }
    # Nunca se instala PawnIO sin el aviso, salvo con -ConPawnIO explícito; tampoco al actualizar.
    elseif ($aceptado -or (Confirm-PawnIO)) {
        $pawnActivo = Install-PawnIO
        if ($pawnActivo) { $instaladoPorNosotros = $true; Write-Host (T 'PawnIO instalado.' 'PawnIO installed.') }
        else { Write-Host (T 'Se sigue sin PawnIO.' 'Continuing without PawnIO.') }
    }
    else { Write-Host (T 'Se sigue sin PawnIO.' 'Continuing without PawnIO.') }
}

if (Get-Service -Name CajaNegra -ErrorAction SilentlyContinue) {
    Write-Host (T 'Deteniendo la versión anterior...' 'Stopping the previous version...')
    Stop-Service CajaNegra -ErrorAction SilentlyContinue
    sc.exe delete CajaNegra | Out-Null
    Start-Sleep -Seconds 2
}

New-Item -ItemType Directory -Force -Path $destino | Out-Null
Copy-Item (Join-Path $origen 'CajaNegra.exe') $destino -Force

# Configuración: la nueva plantilla con los valores que tenías. Los límites de temperatura que seguían en los
# valores fijos de la 0.9 pasan a automáticos (0), que se ajustan a la marca de cada CPU, gráfica y disco.
$nueva = Get-Content (Join-Path $origen 'appsettings.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($configAnterior -and $configAnterior.CajaNegra) {
    $fijos09 = @{ CpuTemperaturaC = 85; GpuTemperaturaC = 83; GpuHotspotC = 95; DiscoTemperaturaC = 70 }
    foreach ($p in $configAnterior.CajaNegra.PSObject.Properties) {
        if ($p.Name -eq 'Alertas') {
            foreach ($a in $p.Value.PSObject.Properties) {
                if ($fijos09.ContainsKey($a.Name) -and $a.Value -eq $fijos09[$a.Name]) { continue }
                if ($nueva.CajaNegra.Alertas.PSObject.Properties[$a.Name]) { $nueva.CajaNegra.Alertas.($a.Name) = $a.Value }
            }
        }
        elseif ($nueva.CajaNegra.PSObject.Properties[$p.Name]) { $nueva.CajaNegra.($p.Name) = $p.Value }
    }
    if ($configAnterior.Logging) { $nueva.Logging = $configAnterior.Logging }
}
$nueva.CajaNegra.Idioma = $lang
[IO.File]::WriteAllText($config, ($nueva | ConvertTo-Json -Depth 10), (New-Object Text.UTF8Encoding($false)))

$exe = Join-Path $destino 'CajaNegra.exe'
New-Service -Name CajaNegra -BinaryPathName "`"$exe`"" -DisplayName (T 'Caja negra del PC' 'PC black box (Caja negra)') `
    -Description (T 'Registra sensores y procesos cada segundo para auditar el PC.' 'Logs sensors and processes every second to audit the PC.') -StartupType Automatic | Out-Null

# Si el servicio falla, Windows lo reinicia a los 5 segundos.
sc.exe failure CajaNegra reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

# Solo SYSTEM y los administradores pueden escribir en los registros; los usuarios del equipo pueden leerlos (para abrir resumen.md sin permisos de administrador).
icacls $datos /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' *> $null

[pscustomobject]@{ ConPawnIO = [bool]$pawnActivo; PawnIOInstaladoPorCajaNegra = [bool]$instaladoPorNosotros } |
    ConvertTo-Json | Set-Content $estado -Encoding UTF8

Start-Service CajaNegra
$sesiones = Join-Path $datos 'sesiones'
Write-Host (T "Listo$(if ($pawnActivo) {' (con PawnIO)'} else {' (sin PawnIO)'}). Los registros se guardan en $sesiones" `
              "Done$(if ($pawnActivo) {' (with PawnIO)'} else {' (without PawnIO)'}). Recordings are saved in $sesiones")
