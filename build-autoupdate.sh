#!/usr/bin/env bash
# Builds BedrockLauncher with auto-update, plus the standalone updater,
# and assembles a ready-to-extract folder under dist/.
#
# Usage: ./build-autoupdate.sh
# Set DOTNET=/path/to/dotnet if dotnet is not on PATH.
# On Linux, PostSharp weaving needs POSTSHARP_SEARCH_PATH pointing at a
# reference-assembly folder with ReferenceAssemblyAttribute stripped
# (see README-AUTOUPDATE.md). On Windows it is not needed.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DOTNET="${DOTNET:-dotnet}"

if ! command -v "$DOTNET" >/dev/null 2>&1; then
    echo "dotnet not found. Set DOTNET=/path/to/dotnet and retry." >&2
    exit 1
fi
# PostSharp and other build tasks invoke plain `dotnet`, so it must be on PATH.
export PATH="$(dirname "$(command -v "$DOTNET")"):$PATH"
export DOTNET_ROOT="${DOTNET_ROOT:-$(dirname "$(command -v "$DOTNET")")}"
EXTRA_PROPS=()
if [ -n "${POSTSHARP_SEARCH_PATH:-}" ]; then
    EXTRA_PROPS+=("-p:PostSharpSearchPath=$POSTSHARP_SEARCH_PATH")
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1

DIST_DIR="$REPO_ROOT/dist/BedrockLauncher"
rm -rf "$REPO_ROOT/dist"
mkdir -p "$DIST_DIR/autoupdate"

# Run from a neutral directory so the repo global.json (SDK 10 pin) does not
# block building with a newer installed SDK.
BUILD_CWD="$(mktemp -d)"
trap 'rm -rf "$BUILD_CWD"' EXIT
cd "$BUILD_CWD"

echo "==> Publishing BedrockLauncher (win-x64, framework-dependent)"
"$DOTNET" publish "$REPO_ROOT/BedrockLauncher/BedrockLauncher.csproj" \
    -c Release -r win-x64 --self-contained false \
    -p:Platform=x64 -p:EnableWindowsTargeting=true \
    "${EXTRA_PROPS[@]}" -p:UseSharedCompilation=false --disable-build-servers \
    -o "$DIST_DIR" --nologo

echo "==> Publishing BedrockLauncher.AutoUpdater (win-x64, framework-dependent)"
"$DOTNET" publish "$REPO_ROOT/modules/BedrockLauncher.AutoUpdater/BedrockLauncher.AutoUpdater.csproj" \
    -c Release -r win-x64 --self-contained false \
    -p:EnableWindowsTargeting=true \
    -p:UseSharedCompilation=false --disable-build-servers \
    -o "$DIST_DIR/autoupdate" --nologo

# Debug symbols are not needed in the shipped folder.
find "$DIST_DIR" -name '*.pdb' -delete

VERSION="$(grep -o 'AssemblyVersion("[^"]*")' "$REPO_ROOT/BedrockLauncher/Properties/AssemblyInfo.cs" | head -1 | sed 's/.*"\([^"]*\)".*/\1/')"
ZIP_PATH="$REPO_ROOT/dist/BedrockLauncher-${VERSION}-autoupdate.zip"
echo "==> Creating $ZIP_PATH"
(cd "$REPO_ROOT/dist" && zip -qr "$ZIP_PATH" BedrockLauncher)

echo "Done:"
echo "  Folder: $DIST_DIR"
echo "  Zip:    $ZIP_PATH"
