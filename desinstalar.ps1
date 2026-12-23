# Quita el servicio Caja negra. Los registros en C:\ProgramData\CajaNegra se conservan.
# Removes the Caja negra service. Recordings in C:\ProgramData\CajaNegra are kept.
# Ejecutar en PowerShell como administrador / run as administrator: powershell -ExecutionPolicy Bypass -File .\desinstalar.ps1
param([ValidateSet('es', 'en')][string]$Idioma)
$ErrorActionPreference = 'Stop'
$programas = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
$destino = Join-Path $programas 'CajaNegra'
$datos = Join-Path $env:ProgramData 'CajaNegra'
$estado = Join-Path $datos 'instalacion.json'

$lang = $Idioma
if (-not $lang) { try { $lang = (Get-Content (Join-Path $destino 'appsettings.json') -Raw -Encoding UTF8 | ConvertFrom-Json).CajaNegra.Idioma } catch { } }
if ($lang -notin @('es', 'en')) { $lang = if ((Get-UICulture).TwoLetterISOLanguageName -eq 'es') { 'es' } else { 'en' } }
function T([string]$es, [string]$en) { if ($lang -eq 'en') { $en } else { $es } }

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw (T 'Abre PowerShell como administrador y vuelve a ejecutar este script.' 'Open PowerShell as administrator and run this script again.')
}

Stop-Service CajaNegra -ErrorAction SilentlyContinue
sc.exe delete CajaNegra | Out-Null
if ([System.Diagnostics.EventLog]::SourceExists('CajaNegra')) { [System.Diagnostics.EventLog]::DeleteEventSource('CajaNegra') }
Remove-Item $destino -Recurse -Force -ErrorAction SilentlyContinue

# PawnIO solo se ofrece quitar si lo instaló la Caja negra: otros programas (FanControl, LibreHardwareMonitor…) pueden usarlo.
$info = $null
if (Test-Path $estado) { try { $info = Get-Content $estado -Raw | ConvertFrom-Json } catch { } }
if ($info -and ($info.PawnIOInstaladoPorCajaNegra -eq $true) -and (Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO' -ErrorAction SilentlyContinue)) {
    $r = Read-Host (T 'La Caja negra instaló PawnIO. ¿Quitarlo también? Si otro programa lo usa, déjalo. (s/N)' 'Caja negra installed PawnIO. Remove it too? If another program uses it, keep it. (y/N)')
    if ($r -match '^[sSyY]') {
        # El desinstalador se busca en la entrada de "Aplicaciones" (en la 2.2.0 es C:\Program Files\PawnIO\uninstall.exe).
        $entrada = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -like 'PawnIO*' } | Select-Object -First 1
        $desinstalador = $null
        if ($entrada -and $entrada.UninstallString -match '^\s*"?([^"]+?\.exe)"?') { $desinstalador = $Matches[1] }
        if (-not $desinstalador) { $desinstalador = Join-Path $programas 'PawnIO\uninstall.exe' }
        if (Test-Path $desinstalador) { Start-Process $desinstalador -ArgumentList '-uninstall', '-silent' -Wait }
        # Su desinstalador deja el paquete del controlador y el servicio: se buscan por nombre, nunca por un número oemXX fijo.
        $paquetes = (pnputil /enum-drivers) -join "`n" -split "`n\s*`n" | Where-Object { $_ -match 'pawnio\.inf' -and $_ -match 'namazso' }
        foreach ($p in $paquetes) {
            if ($p -match '(oem\d+\.inf)') { pnputil /delete-driver $Matches[1] /uninstall | Out-Null }
        }
        sc.exe delete PawnIO 2>$null | Out-Null
        Start-Sleep -Seconds 1
        if (Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO' -ErrorAction SilentlyContinue) {
            Write-Warning (T 'PawnIO no se quitó del todo. Desinstálalo desde Configuración > Aplicaciones y reinicia.' 'PawnIO was not fully removed. Uninstall it from Settings > Apps and restart.')
        } else { Write-Host (T 'PawnIO quitado.' 'PawnIO removed.') }
    }
}
Remove-Item $estado -Force -ErrorAction SilentlyContinue
Write-Host (T "Servicio eliminado. Los registros siguen en ${datos}: bórralos a mano si ya no los quieres." "Service removed. Recordings are still in ${datos}: delete them by hand if you no longer want them.")
