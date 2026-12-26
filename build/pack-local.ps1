<#
.SYNOPSIS
  Makes the local NuGet feed generated Gears projects restore Gears.* packages from
  (artifacts/packages, Gears:Workspaces:PackageFeed in appsettings.Development.json), as the
  Docker image makes /app/packages.

.DESCRIPTION
  The packages are listed in build/package-feed.txt, shared with the Dockerfile. All of them are
  built from this repository and its submodules, at one version: GearsDataVersion, which is
  VersionPrefix in Directory.Build.props, the version Gears writes into the projects it generates.
  Then build/check-feed.cs checks that every listed package, and every Gears.* dependency of
  one, is in the feed. (This machine's NuGet cache can hide a gap; the Docker image's can't.)
  Packing the packages again at the same version would leave NuGet serving its cached copy, so
  this also takes them out of the global packages folder.

.EXAMPLE
  ./build/pack-local.ps1
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts\packages')
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$src = Join-Path $root 'src'

$version = "$(dotnet msbuild (Join-Path $src 'Core') -getProperty:GearsDataVersion -nologo)".Trim()
if ($LASTEXITCODE -ne 0 -or -not $version) { throw 'GearsDataVersion could not be read from Directory.Packages.props.' }
Write-Host "Gears $version"
New-Item -ItemType Directory -Force $Output | Out-Null

$list = Join-Path $PSScriptRoot 'package-feed.txt'
$packages = @(Get-Content $list | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') } |
    ForEach-Object { ($_ -split '\s+', 2)[1] })

# Each package's project, by its file name: src/Core, src/Connectors/*, src/Framework/src/**.
$projects = @{}
foreach ($folder in 'Core', 'Connectors', 'Framework') {
    Get-ChildItem (Join-Path $src $folder) -Recurse -Filter '*.csproj' | ForEach-Object { $projects[$_.BaseName] = $_.FullName }
}

$globalPackages = ("$(dotnet nuget locals global-packages --list)" -replace '^.*global-packages:\s*', '').Trim()
foreach ($id in $packages) {
    if (-not $projects[$id]) { throw "$id has no project under src. Are the submodules checked out? (git submodule update --init --recursive)" }
    Write-Host "Packing $id $version"
    dotnet pack $projects[$id] -c Release -o $Output -p:Version=$version --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Packing $id failed." }
    $cached = Join-Path $globalPackages "$($id.ToLowerInvariant())/$version"
    if (Test-Path $cached) { Remove-Item -Recurse -Force $cached }
}
Write-Host "Packed $($packages.Count) packages at $version into $((Resolve-Path $Output).Path)"

# The same check the Docker image's build runs, away from this repository's Directory.*.props.
$check = Join-Path ([System.IO.Path]::GetTempPath()) "gears-check-feed-$([guid]::NewGuid().ToString('n'))"
New-Item -ItemType Directory -Force $check | Out-Null
try {
    Copy-Item (Join-Path $PSScriptRoot 'check-feed.cs') $check
    Push-Location $check
    dotnet run check-feed.cs -- (Resolve-Path $Output).Path $list $version
    if ($LASTEXITCODE -ne 0) { throw 'The feed is missing packages (above).' }
}
finally {
    Pop-Location
    Remove-Item -Recurse -Force $check -ErrorAction SilentlyContinue
}
