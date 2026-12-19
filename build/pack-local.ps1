<#
.SYNOPSIS
  Makes the local NuGet feed generated Gears projects restore Ternary.* packages from
  (artifacts/packages, Gears:Workspaces:PackageFeed in appsettings.Development.json), as the
  Docker image makes /app/packages.

.DESCRIPTION
  The packages are listed in build/package-feed.txt, shared with the Dockerfile. Everything is at
  one version: TernaryDataVersion in Gears' Directory.Packages.props, the Ternary.Data version
  Gears builds with and writes into the projects it generates.
   - "pack": Ternary.Gears.Core (the automation engine a project's Worker runs pipelines with),
     the connectors shipped with Gears and the ones admins install, packed from this repository.
   - "download": the Ternary.Data packages, from nuget.org.
  Then build/check-feed.cs checks that every listed package, and every Ternary.* dependency of
  one, is in the feed. (This machine's NuGet cache can hide a gap; the Docker image's can't.)
  Packing Gears' own packages again at the same version would leave NuGet serving its cached
  copy, so this also takes them out of the global packages folder. Restores skip NuGet's HTTP
  cache: it keeps a feed's version list for 30 minutes, so a version pushed just before this
  runs would otherwise not be found.

.EXAMPLE
  ./build/pack-local.ps1
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\artifacts\packages')
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$core = Join-Path $root 'src/Ternary.Gears.Core'

$version = (dotnet msbuild $core -getProperty:TernaryDataVersion -nologo).Trim()
if ($LASTEXITCODE -ne 0 -or -not $version) { throw 'TernaryDataVersion could not be read from Directory.Packages.props.' }
Write-Host "Ternary.Data $version"
New-Item -ItemType Directory -Force $Output | Out-Null

$list = Join-Path $PSScriptRoot 'package-feed.txt'
$entries = Get-Content $list | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') } |
    ForEach-Object { $kind, $id = $_ -split '\s+', 2; [pscustomobject]@{ Kind = $kind; Id = $id } }

# Gears' own packages, at the Ternary.Data version.
$gearsPackages = @($entries | Where-Object Kind -eq 'pack' | ForEach-Object Id)
$globalPackages = ((dotnet nuget locals global-packages --list) -replace '^global-packages:\s*', '').Trim()
foreach ($id in $gearsPackages) {
    Write-Host "Packing $id $version"
    dotnet pack (Join-Path $root "src/$id") -c Release -o $Output -p:Version=$version -p:RestoreNoHttpCache=true --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Packing $id failed." }
    $cached = Join-Path $globalPackages "$($id.ToLowerInvariant())/$version"
    if (Test-Path $cached) { Remove-Item -Recurse -Force $cached }
}

# Ternary.Data's packages, from nuget.org: projects take every Ternary.* package from this feed.
$dataPackages = @($entries | Where-Object Kind -eq 'download' | ForEach-Object Id)
$download = Join-Path ([System.IO.Path]::GetTempPath()) "gears-pack-$([guid]::NewGuid().ToString('n'))"
New-Item -ItemType Directory -Force $download | Out-Null
try {
    $items = ($dataPackages | ForEach-Object { "    <PackageDownload Include=`"$_`" Version=`"[$version]`" />" }) -join "`n"
    Set-Content (Join-Path $download 'download.csproj') @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup>
  <ItemGroup>
$items
  </ItemGroup>
</Project>
"@
    Write-Host "Downloading $($dataPackages.Count) Ternary.Data packages $version"
    dotnet restore (Join-Path $download 'download.csproj') --packages (Join-Path $download 'packages') --configfile (Join-Path $root 'nuget.config') --no-http-cache -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Downloading the Ternary.Data packages $version failed." }
    Get-ChildItem (Join-Path $download 'packages') -Recurse -Filter '*.nupkg' | Copy-Item -Destination $Output -Force
}
finally {
    Remove-Item -Recurse -Force $download -ErrorAction SilentlyContinue
}
Write-Host "Packed $($gearsPackages.Count) and downloaded $($dataPackages.Count) packages at $version into $((Resolve-Path $Output).Path)"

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
