#!/usr/bin/env bash
set -euo pipefail

# Builds Unity UI Toolkit asset bundles without requiring PowerShell.
# Usage: build-assets.sh [--platforms current|all|windows-x64,linux-x64,macos]
#                        [--unity /path/to/Unity] [--force]
ROOT_DIR="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
OUTPUT="$(CDPATH= cd -- "$ROOT_DIR/.." && pwd)/OrbitRender/bin/Release/ui"
LOG="$ROOT_DIR/build-ui-assets.log"
UNITY_ARG=""
PLATFORMS_IN=""
FORCE=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --platforms|-p)
      [[ $# -ge 2 ]] || { echo "Missing value for $1" >&2; exit 2; }
      PLATFORMS_IN="$2"
      shift 2
      ;;
    --platforms=*)
      PLATFORMS_IN="${1#*=}"
      shift
      ;;
    --unity)
      [[ $# -ge 2 ]] || { echo "Missing value for $1" >&2; exit 2; }
      UNITY_ARG="$2"
      shift 2
      ;;
    --unity=*)
      UNITY_ARG="${1#*=}"
      shift
      ;;
    --force|-f)
      FORCE=1
      shift
      ;;
    --help|-h)
      sed -n '2,6p' "$0"
      exit 0
      ;;
    *)
      echo "Unknown argument: $1" >&2
      exit 2
      ;;
  esac
done

UNAME_S="$(uname -s)"
case "$UNAME_S" in
  Darwin*) HOST_PLATFORM="macos" ;;
  MINGW*|MSYS*|CYGWIN*) HOST_PLATFORM="windows-x64" ;;
  *) HOST_PLATFORM="linux-x64" ;;
esac

if [[ -z "$PLATFORMS_IN" ]]; then
  PLATFORMS_IN="${ORBIT_UI_TOOLKIT_PLATFORMS:-current}"
fi
case "$PLATFORMS_IN" in
  current) PLATFORMS_IN="$HOST_PLATFORM" ;;
  all) PLATFORMS_IN="windows-x64 linux-x64 macos" ;;
esac

ALLOWED=" windows-x64 linux-x64 macos "
PLATFORMS=""
PLATFORMS_IN="${PLATFORMS_IN//,/ }"
PLATFORMS_IN="${PLATFORMS_IN//;/ }"
for raw in $PLATFORMS_IN; do
  platform="$raw"
  case "$ALLOWED" in
    *" $platform "*) ;;
    *) echo "Unsupported UI Toolkit platform: $platform (expected windows-x64, linux-x64, macos, current, or all)" >&2; exit 2 ;;
  esac
  case " $PLATFORMS " in
    *" $platform "*) ;;
    *) PLATFORMS="$PLATFORMS $platform" ;;
  esac
done
PLATFORMS="${PLATFORMS# }"
if [[ -z "$PLATFORMS" ]]; then
  echo "No UI Toolkit platforms were selected." >&2
  exit 2
fi

resolve_unity_editor() {
  local candidates=()
  if [[ -n "$UNITY_ARG" ]]; then
    candidates+=("$UNITY_ARG")
  else
    if [[ -n "${UNITY_EDITOR:-}" ]]; then
      candidates+=("$UNITY_EDITOR")
    fi

    # Prefer the Hub editor matching this project before PATH: a `unity` command on
    # PATH can be the standalone Unity CLI wrapper, which rejects editor flags such as
    # -batchmode.
    local version=""
    if [[ -f "$ROOT_DIR/ProjectSettings/ProjectVersion.txt" ]]; then
      version="$(sed -n 's/^[[:space:]]*m_EditorVersion:[[:space:]]*\([^[:space:]]*\).*/\1/p' "$ROOT_DIR/ProjectSettings/ProjectVersion.txt" | head -n 1)"
    fi
    if [[ -n "$version" ]]; then
      case "$UNAME_S" in
        Darwin*)
          candidates+=("/Applications/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity")
          [[ -n "${HOME:-}" ]] && candidates+=("$HOME/Unity/Hub/Editor/$version/Unity.app/Contents/MacOS/Unity")
          ;;
        MINGW*|MSYS*|CYGWIN*)
          if [[ -n "${PROGRAMFILES:-}" ]]; then
            candidates+=("$PROGRAMFILES/Unity/Hub/Editor/$version/Editor/Unity.exe")
          fi
          ;;
        *)
          [[ -n "${HOME:-}" ]] && candidates+=("$HOME/Unity/Hub/Editor/$version/Editor/Unity")
          candidates+=("/opt/Unity/Hub/Editor/$version/Editor/Unity")
          candidates+=("/opt/Unity/Editor/Unity" "/opt/unity/Editor/Unity")
          ;;
      esac
    fi

    local name command_path
    for name in Unity unity-editor Unity.exe; do
      if command_path="$(command -v "$name" 2>/dev/null)"; then
        candidates+=("$command_path")
      fi
    done
  fi

  local candidate
  for candidate in "${candidates[@]}"; do
    if [[ -f "$candidate" && -x "$candidate" ]]; then
      printf '%s\n' "$candidate"
      return 0
    fi
  done

  echo "Unity Editor not found. Set UNITY_EDITOR, pass --unity, or add Unity to PATH. Tried: ${candidates[*]:-<none>}" >&2
  return 1
}

TO_BUILD=""
for platform in $PLATFORMS; do
  bundle="$OUTPUT/$platform/ui.bundle"
  if [[ $FORCE -eq 1 || ! -f "$bundle" ]]; then
    TO_BUILD="$TO_BUILD $platform"
    continue
  fi
  if [[ -n "$(find "$ROOT_DIR/Assets" "$ROOT_DIR/Packages" "$ROOT_DIR/ProjectSettings" -type f -newer "$bundle" -print -quit 2>/dev/null)" ]]; then
    TO_BUILD="$TO_BUILD $platform"
  fi
done
TO_BUILD="$(echo $TO_BUILD)"

if [[ -z "$TO_BUILD" ]]; then
  echo "UI Toolkit bundles are up to date: $PLATFORMS"
  exit 0
fi

UNITY_EDITOR_PATH="$(resolve_unity_editor)"

TEMP_ROOT="${TMPDIR:-/tmp}"
PROJECT="$(mktemp -d "${TEMP_ROOT%/}/OrbitRenderUiAssets.XXXXXX")"
cleanup() {
  rm -rf "$PROJECT"
}
trap cleanup EXIT

mkdir -p "$OUTPUT"
cp -R "$ROOT_DIR/Assets" "$ROOT_DIR/Packages" "$ROOT_DIR/ProjectSettings" "$PROJECT/"

echo "Building UI Toolkit bundles: $TO_BUILD"
if ! ORBIT_UI_TOOLKIT_ASSET_OUTPUT="$OUTPUT" \
     ORBIT_UI_TOOLKIT_PLATFORMS="${TO_BUILD// /,}" \
     "$UNITY_EDITOR_PATH" -batchmode -nographics -quit \
       -projectPath "$PROJECT" \
       -executeMethod BuildUiAssets.Build \
       -logFile "$LOG"; then
  echo "Unity asset build failed. See $LOG" >&2
  exit 1
fi

for platform in $PLATFORMS; do
  if [[ ! -f "$OUTPUT/$platform/ui.bundle" ]]; then
    echo "Missing ui.bundle for $platform. See $LOG" >&2
    exit 1
  fi
done
echo "UI Toolkit bundles ready: $PLATFORMS"
