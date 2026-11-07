# Publishes Gears UI (web/gears.ui, its own repository) to npm as @ternarytech-io/gears-ui, at the
# version in its package.json.
#
#   .\publish-gears-ui.ps1               type-check, then publish
#   .\publish-gears-ui.ps1 -DryRun       show what would be published, without publishing
#   .\publish-gears-ui.ps1 -Otp 123456   with a one-time password, for a token that needs 2FA
#
# The npm token is never in this script or the repository. It's read from, in order:
#   1. -Token
#   2. the NPM_TOKEN environment variable
#   3. .npm-token beside this script (git-ignored): copy .npm-token.example and put the token in it.
# A granular access token with publish rights to @ternarytech-io, and "bypass two-factor
# authentication" on, publishes without -Otp. The token is written to a temporary npm config for
# the publish only, then deleted; your own ~/.npmrc isn't changed.

param(
    [string]$Token,
    [string]$Otp,
    [switch]$DryRun,
    # Publish even though Gears UI has uncommitted changes (what's published wouldn't be in git).
    [switch]$AllowUncommitted
)

# npm writes notices to stderr, which Windows PowerShell would treat as errors: exit codes decide.
$ErrorActionPreference = 'Continue'
$root = $PSScriptRoot
$package = Join-Path $root 'web\gears.ui'
$placeholder = 'PASTE-YOUR-NPM-TOKEN-HERE'

function Fail([string]$message) {
    Write-Host $message -ForegroundColor Red
    exit 1
}

# ---- The token ----
if (-not $Token) { $Token = $env:NPM_TOKEN }
if (-not $Token) {
    $file = Join-Path $root '.npm-token'
    if (Test-Path $file) {
        $Token = Get-Content $file | ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') } | Select-Object -First 1
    }
}
if (-not $Token -and -not $DryRun) {
    Fail "No npm token. Copy .npm-token.example to .npm-token and put the token in it, set NPM_TOKEN, or pass -Token."
}
if ($Token -eq $placeholder) {
    Fail ".npm-token still has the placeholder. Put your npm token in it."
}

# ---- Gears UI: committed, and a version that isn't published yet ----
if (-not (Test-Path (Join-Path $package 'package.json'))) {
    Fail "Gears UI isn't checked out at web\gears.ui."
}
Push-Location $package
$config = $null
try {
    $changes = git status --porcelain
    if ($changes -and -not $AllowUncommitted -and -not $DryRun) {
        Write-Host 'Gears UI has uncommitted changes:' -ForegroundColor Yellow
        $changes | ForEach-Object { Write-Host "  $_" }
        Fail 'Commit them first (what is published should be in git), or pass -AllowUncommitted.'
    }

    $manifest = Get-Content 'package.json' -Raw | ConvertFrom-Json
    $name = $manifest.name
    $version = $manifest.version
    $published = cmd /c "npm view $name@$version version 2>nul"
    if ($published -eq $version) {
        Fail "$name $version is already on npm. Raise the version in web\gears.ui\package.json first."
    }

    if (-not (Test-Path 'node_modules')) {
        Write-Host 'Installing packages...'
        npm ci
        if ($LASTEXITCODE -ne 0) { Fail 'npm ci failed.' }
    }

    Write-Host "Type-checking $name $version..."
    npm run typecheck
    if ($LASTEXITCODE -ne 0) { Fail 'The type check failed; nothing was published.' }

    # ---- Publish, with the token in a temporary npm config ----
    $arguments = @('publish', '--access', 'public')
    if ($DryRun) { $arguments += '--dry-run' }
    if ($Otp) { $arguments += @('--otp', $Otp) }
    if ($Token) {
        $config = Join-Path ([System.IO.Path]::GetTempPath()) "gears-ui-npmrc-$([guid]::NewGuid().ToString('N'))"
        Set-Content -Path $config -Value @(
            'registry=https://registry.npmjs.org/'
            "//registry.npmjs.org/:_authToken=$Token"
        ) -Encoding ascii
        $arguments += @('--userconfig', $config)
    }

    Write-Host ($(if ($DryRun) { "Dry run: $name $version" } else { "Publishing $name $version..." }))
    & npm @arguments
    if ($LASTEXITCODE -ne 0) { Fail 'npm publish failed. If it asked for a one-time password, run again with -Otp.' }

    if (-not $DryRun) {
        Write-Host "Published $name $version." -ForegroundColor Green
        Write-Host "The Studio uses it after: cd web\studio; npm install $name@^$version"
    }
}
finally {
    if ($config -and (Test-Path $config)) { Remove-Item $config -Force }
    Pop-Location
}
