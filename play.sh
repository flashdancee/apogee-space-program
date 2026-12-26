#!/usr/bin/env bash
# ==============================================================================
# Apogee Space Program — One-Click Linux Launcher
# Double-click play.sh (or run ./play.sh) to automatically bootstrap .NET 10 and
# Godot 4.8 (.NET) on first run, build any updated C# code, and launch the game!
#
# Optional flags:
#   ./play.sh --rebuild    Force a clean C# rebuild & Godot asset re-import
#   ./play.sh --opengl3    Launch using the OpenGL3 compatibility renderer
#   ./play.sh --test       Run the SimCore xUnit suite + Godot headless smoke test
# ==============================================================================
set -euo pipefail

SCRIPT_PATH="$(readlink -f "$0")"
REPO_DIR="$(dirname "$SCRIPT_PATH")"
cd "$REPO_DIR"

TOOLS_DIR="$REPO_DIR/.tools"
LOG_FILE="$REPO_DIR/play.log"
GODOT_VERSION="4.8-stable"
GODOT_DIR_NAME="Godot_v${GODOT_VERSION}_mono_linux_x86_64"
GODOT_BIN_NAME="$GODOT_DIR_NAME"
GODOT_ZIP_URL="https://github.com/godotengine/godot/releases/download/${GODOT_VERSION}/${GODOT_DIR_NAME}.zip"

# ------------------------------------------------------------------------------
# If double-clicked from a desktop file manager (no TTY attached), re-launch
# inside a terminal window so download/build progress & any errors are visible.
# ------------------------------------------------------------------------------
if [[ ! -t 1 && -z "${APOGEE_IN_TERM:-}" && -z "${APOGEE_NO_TERM:-}" ]]; then
    export APOGEE_IN_TERM=1
    WRAPPER='"$@"; status=$?; if [ "$status" -ne 0 ]; then echo; echo "Apogee exited with error code $status (see play.log)"; read -rp "Press Enter to close..."; fi'
    if command -v gnome-terminal >/dev/null 2>&1; then
        exec gnome-terminal --title="Apogee Space Program" -- bash -c "$WRAPPER" _ "$SCRIPT_PATH" "$@"
    elif command -v konsole >/dev/null 2>&1; then
        exec konsole --title "Apogee Space Program" -e bash -c "$WRAPPER" _ "$SCRIPT_PATH" "$@"
    elif command -v xfce4-terminal >/dev/null 2>&1; then
        exec xfce4-terminal --title="Apogee Space Program" -x bash -c "$WRAPPER" _ "$SCRIPT_PATH" "$@"
    elif command -v mate-terminal >/dev/null 2>&1; then
        exec mate-terminal --title="Apogee Space Program" -x bash -c "$WRAPPER" _ "$SCRIPT_PATH" "$@"
    elif command -v kitty >/dev/null 2>&1; then
        exec kitty --title "Apogee Space Program" bash -c "$WRAPPER" _ "$SCRIPT_PATH" "$@"
    elif command -v alacritty >/dev/null 2>&1; then
        exec alacritty --title "Apogee Space Program" -e bash -c "$WRAPPER" _ "$SCRIPT_PATH" "$@"
    elif command -v x-terminal-emulator >/dev/null 2>&1; then
        exec x-terminal-emulator -e bash -c "$WRAPPER" _ "$SCRIPT_PATH" "$@"
    elif command -v xterm >/dev/null 2>&1; then
        exec xterm -T "Apogee Space Program" -e bash -c "$WRAPPER" _ "$SCRIPT_PATH" "$@"
    fi
fi

# Mirror output to play.log for easy troubleshooting
exec > >(tee "$LOG_FILE") 2>&1

FORCE_REBUILD=0
RUN_TESTS=0
EXTRA_GODOT_ARGS=()
for arg in "$@"; do
    case "$arg" in
        --rebuild) FORCE_REBUILD=1 ;;
        --test) RUN_TESTS=1 ;;
        --opengl3) EXTRA_GODOT_ARGS+=(--rendering-driver opengl3) ;;
        *) EXTRA_GODOT_ARGS+=("$arg") ;;
    esac
done

echo "========================================================"
echo "  APOGEE SPACE PROGRAM — Launching..."
echo "========================================================"

download_file() {
    local url="$1"
    local dest="$2"
    if command -v curl >/dev/null 2>&1; then
        curl -fL --progress-bar "$url" -o "$dest"
    elif command -v wget >/dev/null 2>&1; then
        wget -q --show-progress "$url" -O "$dest"
    else
        echo "ERROR: Neither 'curl' nor 'wget' is installed. Please install curl and re-run."
        exit 1
    fi
}

# ------------------------------------------------------------------------------
# 1. Ensure .NET 10 SDK is available (auto-installs to .tools/dotnet if missing)
# ------------------------------------------------------------------------------
has_dotnet10() {
    local bin="$1"
    [[ -x "$bin" ]] && "$bin" --list-sdks 2>/dev/null | grep -qE '^10\.'
}

find_dotnet10() {
    local candidates=(
        "$(command -v dotnet 2>/dev/null || true)"
        "$TOOLS_DIR/dotnet/dotnet"
        "$HOME/.dotnet/dotnet"
        "/usr/bin/dotnet"
        "/usr/local/bin/dotnet"
        "/usr/share/dotnet/dotnet"
    )
    for c in "${candidates[@]}"; do
        if [[ -n "$c" ]] && has_dotnet10 "$c"; then
            echo "$c"
            return 0
        fi
    done
    return 1
}

DOTNET_BIN="$(find_dotnet10 || true)"
if [[ -z "$DOTNET_BIN" ]]; then
    echo "[1/3] .NET 10 SDK not found — downloading Microsoft .NET 10 into .tools/dotnet (one-time setup)..."
    mkdir -p "$TOOLS_DIR/dotnet"
    INSTALLER="$TOOLS_DIR/dotnet-install.sh"
    download_file "https://dot.net/v1/dotnet-install.sh" "$INSTALLER"
    chmod +x "$INSTALLER"
    "$INSTALLER" --channel 10.0 --install-dir "$TOOLS_DIR/dotnet" --no-path
    rm -f "$INSTALLER"
    DOTNET_BIN="$TOOLS_DIR/dotnet/dotnet"
fi

DOTNET_DIR="$(dirname "$(readlink -f "$DOTNET_BIN")")"
export DOTNET_ROOT="$DOTNET_DIR"
export PATH="$DOTNET_DIR:$PATH"
echo "[1/3] .NET SDK OK: $("$DOTNET_BIN" --version) ($DOTNET_BIN)"

# ------------------------------------------------------------------------------
# 2. Ensure Godot 4.8 (.NET / Mono) is available (auto-downloads to .tools/godot)
# ------------------------------------------------------------------------------
is_godot48_mono() {
    local bin="$1"
    if [[ ! -x "$bin" ]]; then
        return 1
    fi
    local ver
    ver="$("$bin" --version 2>/dev/null || true)"
    [[ "$ver" == 4.8*mono* ]]
}

find_godot48() {
    local candidates=(
        "${GODOT_BIN:-}"
        "$TOOLS_DIR/godot/$GODOT_DIR_NAME/$GODOT_BIN_NAME"
        "$HOME/.local/bin/godot"
        "$HOME/.local/godot/$GODOT_DIR_NAME/$GODOT_BIN_NAME"
        "$(command -v godot 2>/dev/null || true)"
        "$(command -v godot4 2>/dev/null || true)"
        "$(command -v godot-mono 2>/dev/null || true)"
    )
    for c in "${candidates[@]}"; do
        if [[ -n "$c" ]] && is_godot48_mono "$c"; then
            echo "$c"
            return 0
        fi
    done
    return 1
}

GODOT_EXE="$(find_godot48 || true)"
if [[ -z "$GODOT_EXE" ]]; then
    ARCH="$(uname -m)"
    if [[ "$ARCH" != "x86_64" ]]; then
        echo "ERROR: Auto-download supports x86_64 Linux (detected: $ARCH). Install Godot 4.8 (.NET) manually and set GODOT_BIN."
        exit 1
    fi
    echo "[2/3] Godot 4.8 (.NET) not found — downloading official release into .tools/godot (one-time setup)..."
    mkdir -p "$TOOLS_DIR/godot"
    ZIP_PATH="$TOOLS_DIR/godot/${GODOT_DIR_NAME}.zip"
    download_file "$GODOT_ZIP_URL" "$ZIP_PATH"
    if command -v unzip >/dev/null 2>&1; then
        unzip -qo "$ZIP_PATH" -d "$TOOLS_DIR/godot"
    elif command -v python3 >/dev/null 2>&1; then
        python3 -m zipfile -e "$ZIP_PATH" "$TOOLS_DIR/godot"
    else
        echo "ERROR: Please install 'unzip' (or python3) to extract Godot."
        exit 1
    fi
    rm -f "$ZIP_PATH"
    GODOT_EXE="$TOOLS_DIR/godot/$GODOT_DIR_NAME/$GODOT_BIN_NAME"
    chmod +x "$GODOT_EXE"
fi
echo "[2/3] Godot 4.8 (.NET) OK: $("$GODOT_EXE" --version)"

# ------------------------------------------------------------------------------
# 3. Incremental C# Build & First-Run Godot Resource Import
# ------------------------------------------------------------------------------
GAME_DLL="$REPO_DIR/src/Game/.godot/mono/temp/bin/Debug/ApogeeGame.dll"
NEED_BUILD="$FORCE_REBUILD"
if [[ ! -f "$GAME_DLL" ]]; then
    NEED_BUILD=1
elif [[ -n "$(find "$REPO_DIR/src" -type f \( -name '*.cs' -o -name '*.csproj' \) -newer "$GAME_DLL" -print -quit)" ]]; then
    NEED_BUILD=1
fi

if [[ "$NEED_BUILD" -eq 1 ]]; then
    echo "[3/3] Building Apogee Space Program C# assemblies..."
    "$DOTNET_BIN" build "$REPO_DIR/src/Game/ApogeeGame.csproj" --configuration Debug --nologo -v minimal
else
    echo "[3/3] Build is up to date — skipping compile!"
fi

if [[ "$FORCE_REBUILD" -eq 1 || ! -f "$REPO_DIR/src/Game/.godot/global_script_class_cache.cfg" ]]; then
    echo "      Importing Godot project resources (one-time)..."
    "$GODOT_EXE" --headless --path "$REPO_DIR/src/Game" --import --quit >/dev/null 2>&1 || true
fi

# ------------------------------------------------------------------------------
# Optional --test mode (SimCore xUnit + Godot headless smoke test)
# ------------------------------------------------------------------------------
if [[ "$RUN_TESTS" -eq 1 ]]; then
    echo "Running SimCore automated unit tests..."
    "$DOTNET_BIN" test "$REPO_DIR/tests/SimCore.Tests/SimCore.Tests.csproj" --configuration Release --nologo
    echo "Running Godot 4.8 headless smoke test..."
    "$GODOT_EXE" --headless --path "$REPO_DIR/src/Game" res://scenes/HeadlessSmokeTest.tscn
    exit 0
fi

# ------------------------------------------------------------------------------
# Launch Apogee Space Program!
# ------------------------------------------------------------------------------
echo "Starting Apogee Space Program..."
exec "$GODOT_EXE" --path "$REPO_DIR/src/Game" ${EXTRA_GODOT_ARGS[@]+"${EXTRA_GODOT_ARGS[@]}"}
