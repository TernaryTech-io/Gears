# Starts the Gears server (API, port 5180) and the Studio's Vite dev server (port 5173), each in
# its own window, then opens the Studio. Close a window to stop its server.
#   .\start-gears.ps1            both, and open the browser
#   .\start-gears.ps1 -NoBrowser

param([switch]$NoBrowser)

$gears = $PSScriptRoot
$server = Join-Path $gears 'src\Server'
$studio = Join-Path $gears 'src\Studio'

if (-not (Test-Path (Join-Path $studio 'node_modules'))) {
    Write-Host 'Installing the Studio packages...'
    Push-Location $studio
    try { npm install } finally { Pop-Location }
}
Start-Process powershell -WorkingDirectory $server -ArgumentList '-NoExit', '-Command',
    "`$Host.UI.RawUI.WindowTitle = 'Gears Server'; dotnet run --launch-profile Gears.Server"
Start-Process powershell -WorkingDirectory $studio -ArgumentList '-NoExit', '-Command',
    "`$Host.UI.RawUI.WindowTitle = 'Gears Studio'; npm run dev"

if (-not $NoBrowser) {
    # Vite is up in a second or two; the server takes longer, so refresh if the first calls fail.
    Start-Sleep -Seconds 10
    Start-Process 'http://localhost:5173'
}
