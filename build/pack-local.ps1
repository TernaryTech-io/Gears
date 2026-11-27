<#
.SYNOPSIS
  Packs the libraries generated Gears projects depend on into a local NuGet feed: Ternary.Data's,
  Ternary.Gears.Core (the automation engine a project's Worker runs pipelines with), and the
  integrations shipped with Gears (Ternary.Gears.Integrations.S3).

.DESCRIPTION
  Generated projects reference Ternary.Data as packages, and Ternary.Data isn't on nuget.org
  yet. This packs it from the sibling repository into artifacts/packages with a fresh
  pre-release version, so NuGet never serves a stale cached build of the same version. The Gears
  server uses the newest version it finds in the feed (Gears:Packages:Feed).

.EXAMPLE
  ./build/pack-local.ps1
#>
param(
    [string]$Version = "1.0.0-dev.$(Get-Date -Format 'yyyyMMddHHmmss')",
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts\packages')
)
$ErrorActionPreference = 'Stop'
$data = Join-Path $PSScriptRoot '..\..\Ternary.Data\src'
$projects = 'Ternary.Data.Conversion', 'Ternary.Data.Core', 'Ternary.Data.Query', 'Ternary.Data.Api',
    'Ternary.Data.SqlLite', 'Ternary.Data.MsSql', 'Ternary.Data.PgSql',
    'Ternary.Data.MySql', 'Ternary.Data.MongoDb', 'Ternary.Data.LiteDb',
    # The Data Source node reads files with them, and Ternary.Gears.Core needs Ternary.Data.Code
    # and Ternary.Data.DuckDb (queries).
    'Ternary.Data.Csv', 'Ternary.Data.Spreadsheet', 'Ternary.Data.Code', 'Ternary.Data.DuckDb'

New-Item -ItemType Directory -Force $Output | Out-Null
foreach ($project in $projects) {
    Write-Host "Packing $project $Version"
    dotnet pack (Join-Path $data $project) -c Release -o $Output -p:Version=$Version --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Packing $project failed." }
}
# Ternary.Data.Code's code generation (Ternary.Code.Core), at the same version.
$code = Join-Path $PSScriptRoot '..\..\Ternary.Code\src\Ternary.Code.Core'
Write-Host "Packing Ternary.Code.Core $Version"
dotnet pack $code -c Release -o $Output -p:Version=$Version --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "Packing Ternary.Code.Core failed." }
# The automation engine a project's Worker runs pipelines with, at the same version.
$core = Join-Path $PSScriptRoot '..\src\Ternary.Gears.Core'
Write-Host "Packing Ternary.Gears.Core $Version"
dotnet pack $core -c Release -o $Output -p:Version=$Version --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "Packing Ternary.Gears.Core failed." }
# The integrations shipped with Gears, which a project's Worker references beside the engine.
$s3 = Join-Path $PSScriptRoot '..\src\Ternary.Gears.Integrations.S3'
Write-Host "Packing Ternary.Gears.Integrations.S3 $Version"
dotnet pack $s3 -c Release -o $Output -p:Version=$Version --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "Packing Ternary.Gears.Integrations.S3 failed." }
Write-Host "Packed $($projects.Count + 3) packages at $Version into $((Resolve-Path $Output).Path)"
