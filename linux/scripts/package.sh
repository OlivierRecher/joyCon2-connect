#!/bin/sh
# Builds the release archive for one runtime: ./scripts/package.sh linux-x64 (or linux-arm64).
# Output: linux/publish/JoyCon2Connect-Linux-<arch>.tar.gz
set -eu
RID=${1:-linux-x64}
ARCH=${RID#linux-}
cd "$(dirname "$0")/.."
OUT="publish/$RID"
STAGE="publish/stage-$RID/joycon2-connect"
rm -rf "$OUT" "publish/stage-$RID"
dotnet publish src/JoyCon2Connect.Linux -c Release -r "$RID" --self-contained true \
    -p:PublishSingleFile=true -p:DebugType=none -o "$OUT"
mkdir -p "$STAGE"
cp "$OUT/joycon2-connect" "$STAGE/"
cp packaging/install.sh packaging/joycon2-connect.service packaging/60-joycon2-connect.rules "$STAGE/"
tar -C "publish/stage-$RID" -czf "publish/JoyCon2Connect-Linux-$ARCH.tar.gz" joycon2-connect
echo "publish/JoyCon2Connect-Linux-$ARCH.tar.gz"
