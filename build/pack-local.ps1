<#
.SYNOPSIS
  Packs the libraries generated Gears projects depend on into a local NuGet feed: Ternary.Data's,
  and Ternary.Gears.Runtime (the Worker's pipeline engine).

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
    # The Worker's Data Source node reads files with them (through Ternary.Gears.Runtime).
    'Ternary.Data.Csv', 'Ternary.Data.Spreadsheet'

New-Item -ItemType Directory -Force $Output | Out-Null
foreach ($project in $projects) {
    Write-Host "Packing $project $Version"
    dotnet pack (Join-Path $data $project) -c Release -o $Output -p:Version=$Version --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Packing $project failed." }
}
# The pipeline engine a project's Worker uses, at the same version: it depends on Ternary.Data.Core.
$runtime = Join-Path $PSScriptRoot '..\src\Ternary.Gears.Runtime'
Write-Host "Packing Ternary.Gears.Runtime $Version"
dotnet pack $runtime -c Release -o $Output -p:Version=$Version --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw "Packing Ternary.Gears.Runtime failed." }
Write-Host "Packed $($projects.Count + 1) packages at $Version into $((Resolve-Path $Output).Path)"
