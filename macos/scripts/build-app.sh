#!/bin/bash
# Builds "JoyCon2 Connect.app" into macos/build/.
#
#   ./scripts/build-app.sh                 ad-hoc signature: everything works except the
#                                          system-wide virtual gamepad (DSU + mouse do)
#   TEAM_ID=ABCDE12345 ./scripts/build-app.sh
#                                          signs with your paid Apple Developer team and the
#                                          com.apple.developer.hid.virtual.device entitlement
#                                          (Xcode must be signed in to that team)
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT=$(pwd)
command -v xcodegen >/dev/null || { echo "xcodegen manquant : brew install xcodegen"; exit 1; }

(cd App && xcodegen generate --quiet)

ARGS=(-project App/JoyCon2Connect.xcodeproj -scheme JoyCon2Connect -configuration Release
      -derivedDataPath "$ROOT/DerivedData" -destination "generic/platform=macOS")
if [[ -n "${TEAM_ID:-}" ]]; then
  ARGS+=(-allowProvisioningUpdates DEVELOPMENT_TEAM="$TEAM_ID" CODE_SIGN_STYLE=Automatic
         CODE_SIGN_IDENTITY="Apple Development"
         CODE_SIGN_ENTITLEMENTS=JoyCon2Connect/Resources/JoyCon2Connect-VirtualHID.entitlements)
fi
xcodebuild "${ARGS[@]}" build -quiet

mkdir -p build
rm -rf "build/JoyCon2 Connect.app"
cp -R "DerivedData/Build/Products/Release/JoyCon2 Connect.app" build/
echo "→ $ROOT/build/JoyCon2 Connect.app"
