<#
.SYNOPSIS
    Compile et installe MacSkin pour l'utilisateur courant.

.DESCRIPTION
    - publie un MacSkin.exe autonome (précompilé ReadyToRun) ;
    - l'installe dans %LOCALAPPDATA%\Programs\MacSkin ;
    - crée les raccourcis Bureau + menu Démarrer ;
    - active le lancement à l'ouverture de session (sauf -NoAutostart) ;
    - lance MacSkin.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\install.ps1
#>
param([switch]$NoAutostart, [switch]$NoDesktopShortcut)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $env:LOCALAPPDATA 'Programs\MacSkin'
$exe  = Join-Path $dest 'MacSkin.exe'

Write-Host '› Compilation…' -ForegroundColor Cyan
dotnet publish (Join-Path $root 'MacSkin.csproj') -c Release -o (Join-Path $root 'publish') | Out-Null

Write-Host '› Installation dans' $dest -ForegroundColor Cyan
$running = Get-Process MacSkin -ErrorAction SilentlyContinue
$running | Stop-Process -Force
$running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue  # the exe stays locked until the process is gone
New-Item -ItemType Directory -Force $dest | Out-Null
# the old exe can stay locked a moment after its process exits (antivirus scan): retry
for ($i = 1; ; $i++) {
    try { Copy-Item (Join-Path $root 'publish\MacSkin.exe') $dest -Force -ErrorAction Stop; break }
    catch { if ($i -ge 20) { throw }; Start-Sleep -Milliseconds 500 }
}
Copy-Item (Join-Path $root 'Fonts\Inter-LICENSE.txt') $dest -Force
Copy-Item (Join-Path $PSScriptRoot 'Restaurer Windows.cmd') $dest -Force

$ws = New-Object -ComObject WScript.Shell
$links = @("$env:APPDATA\Microsoft\Windows\Start Menu\Programs\MacSkin.lnk")
if (-not $NoDesktopShortcut) { $links += Join-Path ([Environment]::GetFolderPath('Desktop')) 'MacSkin.lnk' }
foreach ($l in $links) {
    $s = $ws.CreateShortcut($l)
    $s.TargetPath = $exe; $s.WorkingDirectory = $dest; $s.IconLocation = "$exe,0"
    $s.Description = 'MacSkin — le look macOS pour Windows'
    $s.Save()
}

if (-not $NoAutostart) {
    Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name MacSkin -Value "`"$exe`""
}

Write-Host '› Lancement de MacSkin' -ForegroundColor Green
Start-Process $exe
