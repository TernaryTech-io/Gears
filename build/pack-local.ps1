<#
.SYNOPSIS
  Packs Gears.Framework, Gears.Core and the connectors from their repositories on this machine into
  a local NuGet feed (artifacts/packages), so generated projects can use changes that aren't released.

.DESCRIPTION
  Not needed otherwise: generated projects restore the released packages.

  The repositories are expected beside this one, as cloned: Gears.Framework, Gears.Core, and
  Gears.Connectors with one folder per connector. build/package-feed.txt lists the packages, in the
  order they're built. All of them get one version, VersionPrefix in src/Server/Directory.Build.props with
  -local (0.1.0-local), which no release has, and each is built against the others at that version.
  Then build/check-feed.cs checks that every listed package, and every Gears.* dependency of one, is
  in the feed. (This machine's NuGet cache can hide a gap.)

  The version stays the same from run to run, so its packages are first taken out of NuGet's global
  packages folder, which would go on serving the last run's.

.PARAMETER Source
  The folder the repositories are in. The one this repository is in by default.

.PARAMETER Output
  The feed's folder.

.EXAMPLE
  ./build/pack-local.ps1
#>
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\..'),
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts\packages')
)
$ErrorActionPreference = 'Stop'
$Source = (Resolve-Path $Source).Path
New-Item -ItemType Directory -Force $Output | Out-Null
$Output = (Resolve-Path $Output).Path

$prefix = ([xml](Get-Content -Raw (Join-Path $PSScriptRoot '..\src\Server\Directory.Build.props'))).SelectSingleNode('//VersionPrefix').InnerText
if (-not $prefix) { throw 'src\Server\Directory.Build.props has no VersionPrefix.' }
$version = "$prefix-local"

$list = Join-Path $PSScriptRoot 'package-feed.txt'
$packages = @(Get-Content $list | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') } |
    ForEach-Object { ($_ -split '\s+', 2)[1] })

# Each package's project, by its file name. All are found before anything is packed.
$projects = @{}
foreach ($folder in 'Gears.Framework\src', 'Gears.Core', 'Gears.Connectors') {
    $path = Join-Path $Source $folder
    if (-not (Test-Path $path)) { throw "There's no $path. Clone the Gears repositories beside this one, or say where they are with -Source." }
    # Two folders down at most: a repository's own projects, not its tests' or templates'.
    Get-ChildItem $path -Recurse -Depth 2 -Filter '*.csproj' | ForEach-Object { $projects[$_.BaseName] = $_.FullName }
}
$missing = @($packages | Where-Object { -not $projects[$_] })
if ($missing) { throw "No project in $Source for: $($missing -join ', ')." }

$globalPackages = ("$(dotnet nuget locals global-packages --list)" -replace '^.*global-packages:\s*', '').Trim()
foreach ($id in $packages) {
    $cached = Join-Path $globalPackages "$($id.ToLowerInvariant())\$version"
    if (Test-Path $cached) { Remove-Item -Recurse -Force $cached }
}

foreach ($id in $packages) {
    Write-Host "Packing $id $version"
    $properties = @("-p:Version=$version", '-p:IncludeSymbols=false', "-p:RestoreAdditionalProjectSources=$Output")
    # The framework's own projects reference each other. The rest take it, and Gears.Core, as packages.
    if (-not $projects[$id].StartsWith((Join-Path $Source 'Gears.Framework\'))) {
        $properties += "-p:GearsFrameworkVersion=$version", "-p:GearsCoreVersion=$version"
    }
    dotnet pack $projects[$id] -c Release -o $Output --nologo -v quiet @properties
    if ($LASTEXITCODE -ne 0) { throw "Packing $id failed." }
}
Write-Host "Packed $($packages.Count) packages at $version into $Output"

# Run away from this repository's Directory.*.props.
$check = Join-Path ([System.IO.Path]::GetTempPath()) "gears-check-feed-$([guid]::NewGuid().ToString('n'))"
New-Item -ItemType Directory -Force $check | Out-Null
try {
    Copy-Item (Join-Path $PSScriptRoot 'check-feed.cs') $check
    Push-Location $check
    dotnet run check-feed.cs -- $Output $list $version
    if ($LASTEXITCODE -ne 0) { throw 'The feed is missing packages (above).' }
}
finally {
    Pop-Location
    Remove-Item -Recurse -Force $check -ErrorAction SilentlyContinue
}

Write-Host @"

To have the server give projects these packages, start it from a window with:
  `$env:Gears__Workspaces__PackageFeed = '$Output'
  `$env:Gears__Workspaces__GearsDataVersion = '$version'
  .\start-gears.ps1
"@
