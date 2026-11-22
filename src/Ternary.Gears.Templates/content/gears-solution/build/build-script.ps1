<#
.SYNOPSIS
  Builds GearsApp on its own: restores, builds, runs the node projects' tests, and publishes the
  API and the Worker.

.DESCRIPTION
  Gears owns this file: it's written again when the project's files are refreshed. `gears build`
  runs it, and so can a CI pipeline (Azure DevOps, GitHub Actions) or a developer. The Gears
  server's own Build does the same steps itself.

  The output, under -Output (artifacts by default):
    api/      the API host (src/GearsApp.Api), ready to run: dotnet GearsApp.Api.dll
    worker/   the Worker (src/GearsApp.Worker), with the node projects it references; start it
              with dotnet GearsApp.Worker.dll

  It needs the .NET SDK and the package feed in nuget.config. It works in Windows PowerShell 5.1
  and in PowerShell 7 (pwsh) on Windows, Linux and macOS.

.PARAMETER Configuration
  Release (the default) or Debug.

.PARAMETER Output
  Where the published API and Worker go, from the repository's root.

.PARAMETER NoTests
  Skip the node projects' tests (nodes/**/*.Tests.csproj).

.PARAMETER NoPublish
  Build and test only.

.PARAMETER MaxCpuCount
  The most MSBuild workers a step uses; 0 (the default) for one per processor.

.EXAMPLE
  ./build/build-script.ps1
.EXAMPLE
  ./build/build-script.ps1 -Configuration Debug -NoPublish
#>
param(
    [string]$Configuration = 'Release',
    [string]$Output = 'artifacts',
    [switch]$NoTests,
    [switch]$NoPublish,
    [int]$MaxCpuCount = 0
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    function Invoke-Step([string]$what, [string[]]$arguments) {
        Write-Host "==> $what" -ForegroundColor Cyan
        # No MSBuild workers stay behind after a step (CI agents and test runs).
        $arguments += '-nodeReuse:false'
        if ($MaxCpuCount -gt 0) { $arguments += "-maxCpuCount:$MaxCpuCount" }
        & dotnet @arguments
        if ($LASTEXITCODE -ne 0) { throw "$what failed (exit code $LASTEXITCODE)." }
    }

    Invoke-Step 'Restore' @('restore', 'GearsApp.slnx', '-nologo')
    Invoke-Step 'Build' @('build', 'GearsApp.slnx', '-c', $Configuration, '--no-restore', '-nologo')

    if (-not $NoTests) {
        $tests = @()
        if (Test-Path 'nodes') {
            $tests = @(Get-ChildItem 'nodes' -Recurse -Filter '*.Tests.csproj' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
        }
        if ($tests.Count -eq 0) { Write-Host '==> No node project tests (nodes/**/*.Tests.csproj).' -ForegroundColor Cyan }
        foreach ($test in $tests) {
            Invoke-Step "Test $($test.Name)" @('test', $test.FullName, '-c', $Configuration, '-nologo')
        }
    }

    if (-not $NoPublish) {
        $out = Join-Path $root $Output
        Invoke-Step 'Publish the API' @('publish', 'src/GearsApp.Api/GearsApp.Api.csproj', '-c', $Configuration, '--no-restore', '-nologo', '-o', (Join-Path $out 'api'))
        Invoke-Step 'Publish the Worker' @('publish', 'src/GearsApp.Worker/GearsApp.Worker.csproj', '-c', $Configuration, '--no-restore', '-nologo', '-o', (Join-Path $out 'worker'))
        Write-Host "Published to $out (api, worker)." -ForegroundColor Green
    }
    else {
        Write-Host 'Built.' -ForegroundColor Green
    }
}
finally {
    Pop-Location
}
