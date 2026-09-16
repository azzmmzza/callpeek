#!/usr/bin/env bash
# Cross-builds the Windows CallPeek executable from Linux.
# Output: dist/CallPeek.exe  (self-contained, no .NET install needed on the PC)
set -euo pipefail

cd "$(dirname "$0")"

export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

RID="${1:-win-x64}"
OUT="dist/${RID}"

echo "==> Building CallPeek for ${RID}"
rm -rf "${OUT}"

dotnet publish src/CallPeek.Tray/CallPeek.Tray.csproj \
    -c Release \
    -r "${RID}" \
    --self-contained true \
    -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:EnableCompressionInSingleFile=true \
    -p:DebugType=none \
    -o "${OUT}" \
    --nologo

# The config travels next to the exe so each PC can set its own extension.
cp -f config/callpeek.example.json "${OUT}/callpeek.example.json"

echo
echo "==> Built:"
ls -lh "${OUT}"/*.exe "${OUT}"/*.json 2>/dev/null || true
echo
echo "Deploy: copy ${OUT}/CallPeek.exe and a filled-in callpeek.json into"
echo "        the same folder on the Windows PC, then run CallPeek.exe."
