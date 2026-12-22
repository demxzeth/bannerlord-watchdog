# Deploy Bannerlord Watchdog to Game
param(
    [string]$GamePath = ""
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RootDir = Split-Path -Parent $ScriptDir
$DistDir = Join-Path $RootDir "dist"

# Build if dist doesn't exist
if (-not (Test-Path (Join-Path $DistDir "BannerlordWatchdog.exe"))) {
    Write-Host "[Deploy] Dist directory not found. Building..." -ForegroundColor Yellow
    & (Join-Path $ScriptDir "build.ps1")
}

# Auto-detect game if not provided
if (-not $GamePath) {
    $candidates = @(
        "Y:\SteamLibrary\steamapps\common\Mount & Blade II Bannerlord",
        "C:\Program Files (x86)\Steam\steamapps\common\Mount & Blade II Bannerlord",
        "D:\SteamLibrary\steamapps\common\Mount & Blade II Bannerlord"
    )
    foreach ($c in $candidates) {
        if (Test-Path (Join-Path $c "bin\Win64_Shipping_Client\Bannerlord.exe")) {
            $GamePath = $c
            break
        }
    }
}

if (-not $GamePath -or -not (Test-Path $GamePath)) {
    Write-Error "Could not detect Bannerlord directory. Specify: -GamePath '<path>'"
    exit 1
}

$ModulesDir = Join-Path $GamePath "Modules"
$TargetModuleDir = Join-Path $ModulesDir "BannerlordWatchdog"

Write-Host "====================================================================" -ForegroundColor Cyan
Write-Host "Deploying Bannerlord Watchdog to Game:" -ForegroundColor Green
Write-Host "  Game:   $GamePath" -ForegroundColor White
Write-Host "  Module: $TargetModuleDir" -ForegroundColor White
Write-Host "====================================================================" -ForegroundColor Cyan

# Copy module
$SourceModuleDir = Join-Path $DistDir "Modules\BannerlordWatchdog"
if (-not (Test-Path $SourceModuleDir)) {
    Write-Error "Source module directory not found in $SourceModuleDir"
    exit 1
}

if (Test-Path $TargetModuleDir) {
    Remove-Item -Recurse -Force $TargetModuleDir
}

Copy-Item -Recurse -Path $SourceModuleDir -Destination $TargetModuleDir -Force

Write-Host "`n[SUCCESS] Module deployed successfully to Modules/BannerlordWatchdog!" -ForegroundColor Green
Write-Host "You can now enable Bannerlord Watchdog in the launcher." -ForegroundColor Cyan
