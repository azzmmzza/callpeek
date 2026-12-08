#!/usr/bin/env bash
# Cross-builds the Windows CallPeek executable from Linux.
# Output: dist/win-x64/CallPeek.exe  (self-contained, no .NET install needed on the PC)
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

echo
echo "==> Built:"
ls -lh "${OUT}"/*.exe
echo
echo "Deploy: copy ${OUT}/CallPeek.exe to the Windows PC and run it."
