# Instala Caja negra como servicio de Windows. Ejecutar en PowerShell como administrador:
#   powershell -ExecutionPolicy Bypass -File .\instalar.ps1
# Opciones sin preguntas: -SinPawnIO o -ConPawnIO (este último acepta el riesgo de PawnIO sin mostrar el aviso).
# Al actualizar se conserva la elección anterior; si era "con PawnIO" y ya no está instalado, se vuelve a avisar.
param([switch]$SinPawnIO, [switch]$ConPawnIO)
$ErrorActionPreference = 'Stop'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Abre PowerShell como administrador y vuelve a ejecutar este script.'
}

$destino = Join-Path $env:ProgramFiles 'CajaNegra'
$origen  = $PSScriptRoot
$datos   = 'C:\ProgramData\CajaNegra'
$estado  = Join-Path $datos 'instalacion.json'
New-Item -ItemType Directory -Force -Path $datos | Out-Null

# PawnIO: versión fija y comprobada. Si algo no coincide, se sigue sin él.
$PawnIOVersion = '2.2.0'
$PawnIOUrl     = "https://github.com/namazso/PawnIO.Setup/releases/download/$PawnIOVersion/PawnIO_setup.exe"
$PawnIOSha256  = '1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032'

function Test-PawnIO { [bool](Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO' -ErrorAction SilentlyContinue) }

function Read-Estado {
    if (Test-Path $estado) { try { return Get-Content $estado -Raw | ConvertFrom-Json } catch { } }
    return $null
}

function Confirm-PawnIO {
    Add-Type -AssemblyName System.Windows.Forms
    $texto = "PawnIO es un controlador que se ejecuta en el kernel, la parte más protegida de Windows.`n`n" +
             "Si tienes juegos con anticheat (por ejemplo, Valorant), puede causar problemas: que el juego no abra, " +
             "que te expulse o incluso una sanción. No sabemos cómo lo trata cada juego.`n`n" +
             "¿Quieres instalarlo de todas formas?"
    $r = [System.Windows.Forms.MessageBox]::Show($texto, 'Caja negra: aviso sobre PawnIO',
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
        Write-Host "Descargando PawnIO $PawnIOVersion desde su página oficial..."
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        Invoke-WebRequest -Uri $PawnIOUrl -OutFile $archivo -UseBasicParsing
        $hash = (Get-FileHash $archivo -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($hash -ne $PawnIOSha256) { Write-Warning "La huella de PawnIO no coincide ($hash). No se instala."; return $false }
        $firma = Get-AuthenticodeSignature $archivo
        if ($firma.Status -ne 'Valid' -or $firma.SignerCertificate.Subject -notmatch 'namazso') {
            Write-Warning "La firma de PawnIO no es válida o no es de namazso. No se instala."; return $false
        }
        $p = Start-Process $archivo -ArgumentList '-install', '-silent' -Wait -PassThru
        # 3010 = instalado, pero Windows pide reiniciar.
        if ($p.ExitCode -ne 0 -and $p.ExitCode -ne 3010) { Write-Warning "El instalador de PawnIO terminó con el código $($p.ExitCode)."; return $false }
        if ($p.ExitCode -eq 3010) { Write-Host 'PawnIO pide reiniciar el PC para funcionar.' }
        return (Test-PawnIO)
    }
    catch { Write-Warning "No se pudo instalar PawnIO: $($_.Exception.Message)"; return $false }
    finally { Remove-Item $archivo -Force -ErrorAction SilentlyContinue }
}

# Elegir PawnIO: parámetro, elección anterior o pregunta (sin PawnIO por defecto).
$anterior = Read-Estado
# Ojo: PowerShell no distingue mayúsculas, así que ninguna variable puede llamarse como los parámetros.
# Si PawnIO ya no está (lo quitó el usuario), deja de contar como nuestro: así no se ofrece quitar uno que instale otro programa.
$instaladoPorNosotros = ($null -ne $anterior) -and ($anterior.PawnIOInstaladoPorCajaNegra -eq $true) -and (Test-PawnIO)
$aceptado = $ConPawnIO.IsPresent
if ($SinPawnIO) { $quiere = $false }
elseif ($ConPawnIO) { $quiere = $true }
elseif ($null -ne $anterior) { $quiere = ($anterior.ConPawnIO -eq $true); Write-Host "Se conserva la elección anterior: $(if ($quiere) {'con'} else {'sin'}) PawnIO." }
else {
    $opciones = [System.Management.Automation.Host.ChoiceDescription[]]@(
        (New-Object System.Management.Automation.Host.ChoiceDescription '&Sin PawnIO (recomendado)', 'Registra la gráfica, la RAM, los discos, la fuente, los procesos y los eventos, pero no la temperatura ni el consumo de la CPU.'),
        (New-Object System.Management.Automation.Host.ChoiceDescription '&Con PawnIO', 'Además lee la temperatura, el consumo y el voltaje de la CPU y los sensores de la placa. Instala un controlador de kernel.'))
    $quiere = $Host.UI.PromptForChoice('PawnIO', '¿Cómo quieres instalar la Caja negra?', $opciones, 0) -eq 1
}

$pawnActivo = $false
if ($quiere) {
    if (Test-PawnIO) { Write-Host 'PawnIO ya está instalado.'; $pawnActivo = $true }
    # Nunca se instala PawnIO sin el aviso, salvo con -ConPawnIO explícito; tampoco al actualizar.
    elseif ($aceptado -or (Confirm-PawnIO)) {
        $pawnActivo = Install-PawnIO
        if ($pawnActivo) { $instaladoPorNosotros = $true; Write-Host 'PawnIO instalado.' }
        else { Write-Host 'Se sigue sin PawnIO.' }
    }
    else { Write-Host 'Se sigue sin PawnIO.' }
}

if (Get-Service -Name CajaNegra -ErrorAction SilentlyContinue) {
    Write-Host 'Deteniendo la versión anterior...'
    Stop-Service CajaNegra -ErrorAction SilentlyContinue
    sc.exe delete CajaNegra | Out-Null
    Start-Sleep -Seconds 2
}

New-Item -ItemType Directory -Force -Path $destino | Out-Null
Copy-Item (Join-Path $origen 'CajaNegra.exe') $destino -Force
if (-not (Test-Path (Join-Path $destino 'appsettings.json'))) {
    Copy-Item (Join-Path $origen 'appsettings.json') $destino
}

$exe = Join-Path $destino 'CajaNegra.exe'
New-Service -Name CajaNegra -BinaryPathName "`"$exe`"" -DisplayName 'Caja negra del PC' `
    -Description 'Registra sensores y procesos cada segundo para auditar el PC.' -StartupType Automatic | Out-Null

# Si el servicio falla, Windows lo reinicia a los 5 segundos.
sc.exe failure CajaNegra reset= 86400 actions= restart/5000/restart/5000/restart/5000 | Out-Null

# Solo SYSTEM y los administradores pueden escribir en los registros; los usuarios del equipo pueden leerlos (para abrir resumen.md sin permisos de administrador).
New-Item -ItemType Directory -Force -Path $datos | Out-Null
icacls $datos /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-32-545:(OI)(CI)RX' *> $null

[pscustomobject]@{ ConPawnIO = [bool]$pawnActivo; PawnIOInstaladoPorCajaNegra = [bool]$instaladoPorNosotros } |
    ConvertTo-Json | Set-Content $estado -Encoding UTF8

Start-Service CajaNegra
Write-Host "Listo$(if ($pawnActivo) {' (con PawnIO)'} else {' (sin PawnIO)'}). Los registros se guardan en $datos\sesiones"
