# Bannerlord.Watchdog Automated Build Script
param(
    [string]$Configuration = "Release",
    [switch]$SelfContained = $false
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RootDir = Split-Path -Parent $ScriptDir
$DistDir = Join-Path $RootDir "dist"

Write-Host "====================================================================" -ForegroundColor Cyan
Write-Host "      BANNERLORD WATCHDOG - BUILD & PACKAGING SCRIPT" -ForegroundColor Cyan
Write-Host "====================================================================" -ForegroundColor Cyan

# Locate dotnet
$dotnet = "dotnet"
if (Test-Path "C:\dn\dotnet.exe") {
    $dotnet = "C:\dn\dotnet.exe"
}

Write-Host "[1/4] Building solution ($Configuration)..." -ForegroundColor Yellow
& $dotnet build (Join-Path $RootDir "Bannerlord.Watchdog.sln") -c $Configuration
if ($LASTEXITCODE -ne 0) {
    Write-Error "Solution build failed!"
    exit 1
}

# Clean / Prepare dist
if (Test-Path $DistDir) {
    Remove-Item -Recurse -Force $DistDir
}
New-Item -ItemType Directory -Path $DistDir | Out-Null

$ModuleDistDir = Join-Path $DistDir "Modules\BannerlordWatchdog"
$ModuleBinDistDir = Join-Path $ModuleDistDir "bin\Win64_Shipping_Client"
New-Item -ItemType Directory -Path $ModuleBinDistDir -Force | Out-Null

Write-Host "[2/4] Publishing CLI monitor (.exe)..." -ForegroundColor Yellow
$CliProject = Join-Path $RootDir "src\Bannerlord.Watchdog.Cli\Bannerlord.Watchdog.Cli.csproj"

if ($SelfContained) {
    & $dotnet publish $CliProject -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=true -o $DistDir
} else {
    & $dotnet publish $CliProject -c $Configuration -r win-x64 --self-contained false -o $DistDir
}

if ($LASTEXITCODE -ne 0) {
    Write-Error "CLI publish failed!"
    exit 1
}

Write-Host "[3/4] Packaging SubModule..." -ForegroundColor Yellow
$SubModuleBuildDir = Join-Path $RootDir "src\Bannerlord.Watchdog.SubModule\bin\$Configuration\netstandard2.0"
$SubModuleSrcDir = Join-Path $RootDir "src\Bannerlord.Watchdog.SubModule"

# Copy SubModule.xml
Copy-Item (Join-Path $SubModuleSrcDir "SubModule.xml") (Join-Path $ModuleDistDir "SubModule.xml") -Force

# Copy SubModule and Shared DLLs
$dlls = @("Bannerlord.Watchdog.SubModule.dll", "Bannerlord.Watchdog.Shared.dll")
foreach ($dll in $dlls) {
    $source = Join-Path $SubModuleBuildDir $dll
    if (Test-Path $source) {
        Copy-Item $source (Join-Path $ModuleBinDistDir $dll) -Force
    }
}

# Also embed ModulePackage inside Dist so the .exe can auto-deploy if needed
$EmbeddedPackageDir = Join-Path $DistDir "ModulePackage"
New-Item -ItemType Directory -Path $EmbeddedPackageDir -Force | Out-Null
Copy-Item (Join-Path $SubModuleSrcDir "SubModule.xml") (Join-Path $EmbeddedPackageDir "SubModule.xml") -Force
foreach ($dll in $dlls) {
    Copy-Item (Join-Path $SubModuleBuildDir $dll) (Join-Path $EmbeddedPackageDir $dll) -Force
}

Write-Host "[4/4] Build finished successfully!" -ForegroundColor Green
Write-Host "Output directory: $DistDir" -ForegroundColor Green
Write-Host "  * CLI Monitor:  $DistDir\BannerlordWatchdog.exe" -ForegroundColor White
Write-Host "  * Mod Package:  $DistDir\Modules\BannerlordWatchdog" -ForegroundColor White
Write-Host "====================================================================" -ForegroundColor Cyan
