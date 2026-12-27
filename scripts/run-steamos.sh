#!/usr/bin/env bash
set -euo pipefail

# Bannerlord Watchdog — SteamOS / Steam Deck Launcher Helper
#
# Mode 1 (default): Run the native Linux CLI monitor (auto-detects SteamOS + SD card + Proton prefix 261550).
#   Reads Proton logs (rgl_log_*.txt), manages LauncherData.xml, opens reports via xdg-open.
#
# Mode 2 (--proton): Run BannerlordWatchdog.exe inside Bannerlord's Proton prefix (AppID 261550)
#   so Windows Named Pipe IPC (BannerlordWatchdogPipe_v1) connects live to the game.
#
# Usage:
#   ./run-steamos.sh [watchdog options...]
#   ./run-steamos.sh --proton [path/to/BannerlordWatchdog.exe]

APPID="261550"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

find_compatdata() {
    local candidates=(
        "$HOME/.steam/steam/steamapps/compatdata/$APPID"
        "$HOME/.local/share/Steam/steamapps/compatdata/$APPID"
        "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/compatdata/$APPID"
        "/run/media/mmcblk0p1/steamapps/compatdata/$APPID"
    )
    for c in "${candidates[@]}"; do
        if [[ -d "$c/pfx" ]]; then
            echo "$c"
            return 0
        fi
    done
    return 1
}

find_proton() {
    local steam_roots=(
        "$HOME/.steam/steam/steamapps/common"
        "$HOME/.local/share/Steam/steamapps/common"
        "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam/steamapps/common"
        "/run/media/mmcblk0p1/steamapps/common"
    )
    for root in "${steam_roots[@]}"; do
        [[ -d "$root" ]] || continue
        for p in "$root"/Proton*/proton; do
            if [[ -x "$p" ]]; then
                echo "$p"
                return 0
            fi
        done
    done
    return 1
}

if [[ "${1:-}" == "--proton" ]]; then
    shift
    EXE_PATH="${1:-$SCRIPT_DIR/BannerlordWatchdog.exe}"
    if [[ ! -f "$EXE_PATH" ]]; then
        echo "[ERROR] BannerlordWatchdog.exe not found at: $EXE_PATH"
        echo "Pass the path explicitly: ./run-steamos.sh --proton /path/to/BannerlordWatchdog.exe"
        exit 1
    fi

    COMPAT_DIR="$(find_compatdata || true)"
    if [[ -z "$COMPAT_DIR" ]]; then
        echo "[ERROR] Could not locate Bannerlord Proton prefix (compatdata/$APPID)."
        echo "Launch Bannerlord once from Steam first."
        exit 1
    fi

    PROTON_BIN="$(find_proton || true)"
    if [[ -z "$PROTON_BIN" ]]; then
        echo "[ERROR] Could not locate Proton binary under Steam steamapps/common/Proton*."
        exit 1
    fi

    echo "[SteamOS] Launching inside Proton prefix: $COMPAT_DIR"
    echo "[SteamOS] Proton: $PROTON_BIN"
    export STEAM_COMPAT_DATA_PATH="$COMPAT_DIR"
    export STEAM_COMPAT_CLIENT_INSTALL_PATH="$HOME/.steam/steam"
    exec "$PROTON_BIN" run "$EXE_PATH"
else
    if [[ -x "$SCRIPT_DIR/BannerlordWatchdog" ]]; then
        exec "$SCRIPT_DIR/BannerlordWatchdog" "$@"
    elif command -v dotnet >/dev/null 2>&1 && [[ -f "$SCRIPT_DIR/BannerlordWatchdog.dll" ]]; then
        exec dotnet "$SCRIPT_DIR/BannerlordWatchdog.dll" "$@"
    else
        echo "[ERROR] BannerlordWatchdog binary not found in $SCRIPT_DIR."
        echo "Run scripts/build-steamos.sh first."
        exit 1
    fi
fi
