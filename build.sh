#!/usr/bin/env bash
set -euo pipefail

# Cross-platform build entry point. The game DLLs must come from the local
# ADOFAI installation; no game binaries or FFmpeg binaries are redistributed.
ROOT_DIR="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
GAME_DIR="${GAME_DIR:-}"
MSBUILD_PATH="${MSBUILD_PATH:-}"
UI_PLATFORMS="${UI_PLATFORMS:-all}"
COPY_TO_GAME=0
case "$(uname -s)" in
  Darwin*) HOST_OS="macos"; HOST_UI_PLATFORM="macos" ;;
  MINGW*|MSYS*|CYGWIN*) HOST_OS="windows"; HOST_UI_PLATFORM="windows-x64" ;;
  *) HOST_OS="linux"; HOST_UI_PLATFORM="linux-x64" ;;
esac

usage() {
  cat >&2 <<'USAGE'
Usage: bash ./build.sh [--for-this-machine] [--copy]

Environment:
  GAME_DIR      ADOFAI installation directory (required)
  MSBUILD_PATH  Optional path to msbuild or dotnet
  UI_PLATFORMS  UI Toolkit bundle platforms (default: all)

Options:
  --for-this-machine  Include only the UI Toolkit bundle for this
                      machine's OS instead of all platforms.
  --copy, -copy       Stop ADOFAI, copy the built mod into
                      "$GAME_DIR/Mods/OrbitRender" and relaunch the game.
  -h, --help          Show this help.
USAGE
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --for-this-machine)
      UI_PLATFORMS="current"
      shift
      ;;
    --copy|-copy)
      COPY_TO_GAME=1
      shift
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "Unknown argument: $1" >&2
      usage
      exit 2
      ;;
  esac
done

if [[ -z "$GAME_DIR" ]]; then
  echo "Set GAME_DIR to the ADOFAI installation directory." >&2
  echo "Example: GAME_DIR=\"$HOME/.steam/steam/steamapps/common/A Dance of Fire and Ice\" bash ./build.sh" >&2
  exit 2
fi

if [[ -d "$GAME_DIR/A Dance of Fire and Ice_Data/Managed" ]]; then
  MANAGED_DIR="$GAME_DIR/A Dance of Fire and Ice_Data/Managed"
elif [[ -d "$GAME_DIR/ADanceOfFireAndIce_Data/Managed" ]]; then
  # Linux builds use the executable name without spaces for the Unity data
  # directory, unlike the Windows build.
  MANAGED_DIR="$GAME_DIR/ADanceOfFireAndIce_Data/Managed"
else
  MANAGED_DIR="$GAME_DIR/A Dance of Fire and Ice_Data/Managed"
fi
if [[ ! -f "$MANAGED_DIR/Assembly-CSharp.dll" ]]; then
  echo "ADOFAI managed assemblies were not found: $MANAGED_DIR" >&2
  exit 2
fi

if [[ -n "$MSBUILD_PATH" ]]; then
  if ! command -v "$MSBUILD_PATH" >/dev/null 2>&1 && [[ ! -x "$MSBUILD_PATH" ]]; then
    echo "The configured MSBUILD_PATH was not found: $MSBUILD_PATH" >&2
    exit 2
  fi
  case "$(basename "$MSBUILD_PATH")" in
    dotnet|dotnet.exe) MSBUILD_COMMAND=("$MSBUILD_PATH" msbuild) ;;
    *) MSBUILD_COMMAND=("$MSBUILD_PATH") ;;
  esac
elif command -v msbuild >/dev/null 2>&1; then
  MSBUILD_COMMAND=(msbuild)
elif command -v dotnet >/dev/null 2>&1; then
  MSBUILD_COMMAND=(dotnet msbuild)
else
  echo "No MSBuild toolchain was found. Install msbuild or the .NET SDK, or set MSBUILD_PATH." >&2
  exit 2
fi

# The .NET SDK does not include .NET Framework reference assemblies. Use a
# local Mono targeting pack when the repository's net48 pack is absent.
FRAMEWORK_BUILD_OPTIONS=()
if [[ ! -f "$ROOT_DIR/packages/net48/build/.NETFramework/v4.8/mscorlib.dll" ]]; then
  MONO_REFERENCE_ROOTS=(
    /usr/lib/mono
    /usr/local/lib/mono
    /Library/Frameworks/Mono.framework/Versions/Current/lib/mono
    /nix/var/nix/profiles/default/lib/mono
    /run/current-system/sw/lib/mono
    /nix/store/*-mono-*/lib/mono
  )
  for mono_reference_root in "${MONO_REFERENCE_ROOTS[@]}"; do
    if [[ -f "$mono_reference_root/4.8-api/mscorlib.dll" &&
          -d "$mono_reference_root/xbuild-frameworks/.NETFramework/v4.8" ]]; then
      FRAMEWORK_BUILD_OPTIONS=(
        "/p:FrameworkPathOverride=$mono_reference_root/4.8-api"
        "/p:TargetFrameworkRootPath=$mono_reference_root/xbuild-frameworks"
      )
      echo "Using .NET Framework 4.8 references: $mono_reference_root/4.8-api"
      break
    fi
  done
fi

# Builds missing or stale Unity UI Toolkit bundles. Existing bundles are
# reused, so a downloaded CI artifact lets C# be built without Unity.
bash "$ROOT_DIR/UiToolkitRuntime/build-assets.sh" --platforms "$UI_PLATFORMS"

cd "$ROOT_DIR"
"${MSBUILD_COMMAND[@]}" OrbitRender.sln \
  /restore \
  /t:Rebuild \
  /p:Configuration=Release \
  "/p:GameDir=$GAME_DIR" \
  "/p:ManagedDir=$MANAGED_DIR" \
  "/p:UiToolkitPlatform=$HOST_UI_PLATFORM" \
  "/p:UiToolkitPlatforms=$UI_PLATFORMS" \
  "${FRAMEWORK_BUILD_OPTIONS[@]}" \
  /v:minimal

# Remove FFmpeg artifacts produced by older versions of this build script.
# The exact Release/FFmpeg directory is generated output, not user data.
RELEASE_ROOT="$ROOT_DIR/OrbitRender/bin/Release"
if [[ -d "$RELEASE_ROOT/FFmpeg" ]]; then
  rm -rf "$RELEASE_ROOT/FFmpeg"
fi
for stale_name in ffmpeg ffmpeg.exe ffprobe ffprobe.exe FFmpeg-LICENSE.txt FFmpeg-README.txt; do
  if [[ -f "$RELEASE_ROOT/$stale_name" ]]; then
    rm -f "$RELEASE_ROOT/$stale_name"
  fi
done

echo "Mod output: $RELEASE_ROOT"
echo "FFmpeg will be downloaded by the mod after first-launch consent."

if [[ "$COPY_TO_GAME" -ne 1 ]]; then
  echo "Install the output folder under the game's Mods directory."
  exit 0
fi

MOD_DIRECTORY="$GAME_DIR/Mods/OrbitRender"

# Stop ADOFAI before replacing mod files.
echo 'Stopping ADOFAI...'

# The game process is named after its executable: "A Dance of Fire and Ice"
# on Windows and macOS, "ADanceOfFireAndIce" on Linux.
GAME_PROCESS_PATTERN='A Dance of Fire and Ice|ADanceOfFireAndIce'
pids="$(pgrep -f "$GAME_PROCESS_PATTERN" || true)"
if [[ -z "$pids" ]]; then
  echo 'ADOFAI is not running.'
else
  kill $pids 2>/dev/null || true

  # Wait until the processes are fully terminated so DLLs are unlocked.
  for _ in $(seq 1 50); do
    pids="$(pgrep -f "$GAME_PROCESS_PATTERN" || true)"
    [[ -z "$pids" ]] && break
    sleep 0.2
  done

  if [[ -n "$pids" ]]; then
    kill -KILL $pids 2>/dev/null || true
    sleep 0.5
  fi

  echo 'ADOFAI stopped.'
fi

echo "Copying OrbitRender to: $MOD_DIRECTORY"

mkdir -p "$MOD_DIRECTORY"
# Mirror the PowerShell script's Copy-Item -Recurse -Force behavior: overwrite
# everything below the mod directory without deleting files left behind.
cp -a "$RELEASE_ROOT/." "$MOD_DIRECTORY/"

echo 'OrbitRender copied successfully.'

echo 'Launching ADOFAI...'
case "$HOST_OS" in
  macos)
    open 'steam://rungameid/977950'
    ;;
  windows)
    cmd //c start "" 'steam://rungameid/977950'
    ;;
  *)
    # Not every session has a desktop opener; a failure here must not
    # mask the successful build and copy.
    xdg-open 'steam://rungameid/977950' \
      || echo 'Could not launch Steam. Start ADOFAI manually.' >&2
    ;;
esac
