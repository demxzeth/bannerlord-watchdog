#!/usr/bin/env bash
set -euo pipefail

# Bannerlord Watchdog — SteamOS / Linux Build & Packaging Script
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT_DIR="$(cd "$SCRIPT_DIR/.." && pwd)"
DIST_DIR="$ROOT_DIR/dist-linux"
CONFIG="${1:-Release}"

echo "===================================================================="
echo "   BANNERLORD WATCHDOG - STEAMOS / LINUX BUILD ($CONFIG)"
echo "===================================================================="

if ! command -v dotnet >/dev/null 2>&1; then
    echo "[ERROR] .NET 8 SDK not found. Install it via https://dot.net/v1/dotnet-install.sh"
    exit 1
fi

rm -rf "$DIST_DIR"
mkdir -p "$DIST_DIR/Modules/BannerlordWatchdog/bin/Win64_Shipping_Client"
mkdir -p "$DIST_DIR/ModulePackage"

echo "[1/3] Publishing native linux-x64 CLI monitor..."
dotnet publish "$ROOT_DIR/src/Bannerlord.Watchdog.Cli/Bannerlord.Watchdog.Cli.csproj" \
    -c "$CONFIG" \
    -r linux-x64 \
    --self-contained false \
    -o "$DIST_DIR"

echo "[2/3] Packaging SubModule (if TaleWorlds DLLs are available)..."
SUBMODULE_CSPROJ="$ROOT_DIR/src/Bannerlord.Watchdog.SubModule/Bannerlord.Watchdog.SubModule.csproj"
if dotnet build "$SUBMODULE_CSPROJ" -c "$CONFIG" 2>/dev/null; then
    SUB_BIN="$ROOT_DIR/src/Bannerlord.Watchdog.SubModule/bin/$CONFIG/netstandard2.0"
    cp -f "$ROOT_DIR/src/Bannerlord.Watchdog.SubModule/SubModule.xml" "$DIST_DIR/Modules/BannerlordWatchdog/"
    cp -f "$SUB_BIN/Bannerlord.Watchdog.SubModule.dll" "$DIST_DIR/Modules/BannerlordWatchdog/bin/Win64_Shipping_Client/"
    cp -f "$SUB_BIN/Bannerlord.Watchdog.Shared.dll" "$DIST_DIR/Modules/BannerlordWatchdog/bin/Win64_Shipping_Client/"
    cp -f "$ROOT_DIR/src/Bannerlord.Watchdog.SubModule/SubModule.xml" "$DIST_DIR/ModulePackage/"
    cp -f "$SUB_BIN/Bannerlord.Watchdog.SubModule.dll" "$DIST_DIR/ModulePackage/"
    cp -f "$SUB_BIN/Bannerlord.Watchdog.Shared.dll" "$DIST_DIR/ModulePackage/"
else
    echo "[NOTE] SubModule build skipped (copy Modules/BannerlordWatchdog from the Windows release zip)."
fi

cp -f "$SCRIPT_DIR/run-steamos.sh" "$DIST_DIR/run-steamos.sh"
chmod +x "$DIST_DIR/run-steamos.sh" "$DIST_DIR/BannerlordWatchdog"

echo "[3/3] Done!"
echo "  * Output: $DIST_DIR"
echo "  * Run:    $DIST_DIR/run-steamos.sh"
echo "===================================================================="
