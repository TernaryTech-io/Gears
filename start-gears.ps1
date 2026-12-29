# Starts the Gears server (API, port 5180) and the Studio's Vite dev server (port 5173), each in
# its own window, then opens the Studio. Close a window to stop its server.
#   .\start-gears.ps1            both, and open the browser
#   .\start-gears.ps1 -NoBrowser
#   .\start-gears.ps1 -EnvFile other.env
#
# The server takes its settings from .env, the one Docker Compose reads (.env.example lists them; the
# README says which count here). Without a .env it runs as Development does: SQLite in src\Server\data.

param([switch]$NoBrowser, [string]$EnvFile)

$gears = $PSScriptRoot
$server = Join-Path $gears 'src\Server'
$studio = Join-Path $gears 'src\Studio'

# The settings in an .env file, read as Docker Compose does: # comments, and quotes around a value.
# (Compose also fills in ${OTHER} in a value; this doesn't.)
function Read-EnvFile([string]$Path) {
    $values = @{}
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        if ($line -notmatch '^\s*(?:export\s+)?([A-Za-z_][A-Za-z0-9_]*)\s*=\s*(.*?)\s*$') { continue }
        $name = $Matches[1]
        $value = $Matches[2]
        if ($value -match "^'([^']*)'" -or $value -match '^"([^"]*)"') { $value = $Matches[1] }
        else { $value = $value -replace '(^|\s+)#.*$', '' }
        $values[$name] = $value
    }
    $values
}

# What the GEARS_* settings are to the server: the same ones the compose files in docker/ give it.
function Get-ServerSettings([hashtable]$File) {
    # As in Compose, a variable of the shell wins over the file, and an empty one counts as unset.
    function Get-Setting([string]$Name, [string]$Default) {
        $value = [Environment]::GetEnvironmentVariable($Name)
        if (-not $value) { $value = $File[$Name] }
        if ($value) { $value } else { $Default }
    }
    $settings = @{}

    $data = Get-Setting 'GEARS_DATA_PATH'
    if ($data) {
        $data = [IO.Path]::GetFullPath([IO.Path]::Combine($gears, $data))
        $settings['Gears__DataPath'] = $data
        $settings['Gears__Licensing__DevKeyPath'] = Join-Path $data 'dev-license-key.pem'
    }

    $publicHost = Get-Setting 'GEARS_HOST'
    if ($publicHost) { $settings['Gears__PublicUrl'] = "$(Get-Setting 'GEARS_SCHEME' 'https')://$publicHost" }

    $mode = Get-Setting 'GEARS_LICENSING_MODE'
    if ($mode) { $settings['Gears__Licensing__Mode'] = $mode }
    $edition = Get-Setting 'GEARS_DEV_EDITION'
    if ($edition) { $settings['Gears__Licensing__DevEdition'] = $edition }

    # Without a provider, the database stays appsettings.json's.
    $provider = Get-Setting 'GEARS_DB_PROVIDER'
    if ($provider) {
        $name = Get-Setting 'GEARS_DB_NAME' 'gears'
        # Not localhost for SQL Server: its client tries ::1 first, and times out there when the
        # server is a container, whose port is on 127.0.0.1.
        $server = Get-Setting 'GEARS_DB_HOST' $(if ($provider -eq 'MsSql') { '127.0.0.1' } else { 'localhost' })
        $parts = switch ($provider) {
            'PgSql' { [ordered]@{ 'Host' = $server; 'Database' = $name; 'Username' = (Get-Setting 'GEARS_DB_USER' 'gears'); 'Password' = (Get-Setting 'GEARS_DB_PASSWORD' 'change-me') } }
            'MySql' { [ordered]@{ 'Server' = $server; 'Database' = $name; 'User Id' = (Get-Setting 'GEARS_DB_USER' 'gears'); 'Password' = (Get-Setting 'GEARS_DB_PASSWORD' 'change-me') } }
            'MsSql' { [ordered]@{ 'Server' = $server; 'Database' = $name; 'User Id' = (Get-Setting 'GEARS_DB_USER' 'sa'); 'Password' = (Get-Setting 'GEARS_DB_PASSWORD' 'Change-me-1') } }
            'Sqlite' {
                # A relative folder is the repository's, as GEARS_DATA_PATH is.
                $folder = Get-Setting 'GEARS_DB_HOST' $(if ($data) { $data } else { 'src\Server\data' })
                [ordered]@{ 'Data Source' = (Join-Path ([IO.Path]::GetFullPath([IO.Path]::Combine($gears, $folder))) "$name.db") }
            }
            default { throw "GEARS_DB_PROVIDER is $provider. Use PgSql, MsSql, MySql or Sqlite." }
        }
        # Quotes what needs it (a password with a ;).
        $connection = New-Object System.Data.Common.DbConnectionStringBuilder
        foreach ($part in $parts.GetEnumerator()) { $connection.Add($part.Key, $part.Value) }
        $more = Get-Setting 'DB_ARGS' $(if ($provider -eq 'MsSql') { 'TrustServerCertificate=True' })
        $settings['TernaryData__DataSources__Gears__Provider'] = $provider
        $settings['TernaryData__DataSources__Gears__ConnectionString'] = "$($connection.ToString());$more"
    }
    $settings
}

if ($EnvFile -and -not (Test-Path $EnvFile)) { throw "There's no $EnvFile." }
if (-not $EnvFile) { $EnvFile = Join-Path $gears '.env' }
$settings = @{}
if (Test-Path $EnvFile) {
    $settings = Get-ServerSettings (Read-EnvFile (Resolve-Path $EnvFile).Path)
    Write-Host "Settings from ${EnvFile}: $(($settings.Keys | Sort-Object) -join ', ')"
}

if (-not (Test-Path (Join-Path $studio 'node_modules'))) {
    Write-Host 'Installing the Studio packages...'
    Push-Location $studio
    try { npm install } finally { Pop-Location }
}
# The server's window gets the settings as environment variables; this one's are put back after.
$before = @{}
try {
    foreach ($name in $settings.Keys) {
        $before[$name] = [Environment]::GetEnvironmentVariable($name)
        [Environment]::SetEnvironmentVariable($name, $settings[$name])
    }
    Start-Process powershell -WorkingDirectory $server -ArgumentList '-NoExit', '-Command',
        "`$Host.UI.RawUI.WindowTitle = 'Gears Server'; dotnet run --launch-profile Gears.Server"
}
finally {
    foreach ($name in $before.Keys) {
        if ($null -eq $before[$name]) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($name, $before[$name]) }
    }
}
Start-Process powershell -WorkingDirectory $studio -ArgumentList '-NoExit', '-Command',
    "`$Host.UI.RawUI.WindowTitle = 'Gears Studio'; npm run dev"

if (-not $NoBrowser) {
    # Vite is up in a second or two; the server takes longer, so refresh if the first calls fail.
    Start-Sleep -Seconds 10
    Start-Process 'http://localhost:5180'
}
