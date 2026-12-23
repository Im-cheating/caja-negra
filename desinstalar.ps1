# Quita el servicio Caja negra. Los registros en C:\ProgramData\CajaNegra se conservan.
# Ejecutar en PowerShell como administrador: powershell -ExecutionPolicy Bypass -File .\desinstalar.ps1
$ErrorActionPreference = 'Stop'
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Abre PowerShell como administrador y vuelve a ejecutar este script.'
}
$estado = 'C:\ProgramData\CajaNegra\instalacion.json'

Stop-Service CajaNegra -ErrorAction SilentlyContinue
sc.exe delete CajaNegra | Out-Null
if ([System.Diagnostics.EventLog]::SourceExists('CajaNegra')) { [System.Diagnostics.EventLog]::DeleteEventSource('CajaNegra') }
Remove-Item (Join-Path $env:ProgramFiles 'CajaNegra') -Recurse -Force -ErrorAction SilentlyContinue

# PawnIO solo se ofrece quitar si lo instaló la Caja negra: otros programas (FanControl, LibreHardwareMonitor…) pueden usarlo.
$info = $null
if (Test-Path $estado) { try { $info = Get-Content $estado -Raw | ConvertFrom-Json } catch { } }
if ($info -and ($info.PawnIOInstaladoPorCajaNegra -eq $true) -and (Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO' -ErrorAction SilentlyContinue)) {
    $r = Read-Host 'La Caja negra instaló PawnIO. ¿Quitarlo también? Si otro programa lo usa, déjalo. (s/N)'
    if ($r -match '^[sS]') {
        # El desinstalador se busca en la entrada de "Aplicaciones" (en la 2.2.0 es C:\Program Files\PawnIO\uninstall.exe).
        $entrada = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -like 'PawnIO*' } | Select-Object -First 1
        $desinstalador = $null
        if ($entrada -and $entrada.UninstallString -match '^\s*"?([^"]+?\.exe)"?') { $desinstalador = $Matches[1] }
        if (-not $desinstalador) { $desinstalador = Join-Path $env:ProgramFiles 'PawnIO\uninstall.exe' }
        if (Test-Path $desinstalador) { Start-Process $desinstalador -ArgumentList '-uninstall', '-silent' -Wait }
        # Su desinstalador deja el paquete del controlador y el servicio: se buscan por nombre, nunca por un número oemXX fijo.
        $paquetes = (pnputil /enum-drivers) -join "`n" -split "`n\s*`n" | Where-Object { $_ -match 'pawnio\.inf' -and $_ -match 'namazso' }
        foreach ($p in $paquetes) {
            if ($p -match '(oem\d+\.inf)') { pnputil /delete-driver $Matches[1] /uninstall | Out-Null }
        }
        sc.exe delete PawnIO 2>$null | Out-Null
        Start-Sleep -Seconds 1
        if (Get-Item 'HKLM:\SYSTEM\CurrentControlSet\Services\PawnIO' -ErrorAction SilentlyContinue) {
            Write-Warning 'PawnIO no se quitó del todo. Desinstálalo desde Configuración > Aplicaciones y reinicia.'
        } else { Write-Host 'PawnIO quitado.' }
    }
}
Remove-Item $estado -Force -ErrorAction SilentlyContinue
Write-Host 'Servicio eliminado. Los registros siguen en C:\ProgramData\CajaNegra: bórralos a mano si ya no los quieres.'
