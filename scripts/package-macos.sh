#!/usr/bin/env bash
# Builds unp4k.app: the explorer GUI as a macOS application, self-contained (no .NET install
# needed), for this Mac's processor (or the one given: arm64 or x64).
#
#   scripts/package-macos.sh            # → artifacts/macos/unp4k.app
#   scripts/package-macos.sh x64        # an Intel build
#   scripts/package-macos.sh arm64 5.0.7  # with a version (default: git describe)
#
# It opens .p4k and .dcb files Finder sends it (Open With, a file dropped on its Dock icon).
# The app is signed ad hoc (Apple Silicon will not run unsigned code). It is not notarised: on
# another Mac, right-click it and choose Open the first time, or clear the quarantine flag with
#   xattr -dr com.apple.quarantine unp4k.app
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${1:-$(uname -m)}"
case "$arch" in
	arm64|aarch64) rid=osx-arm64 ;;
	x86_64|x64) rid=osx-x64 ;;
	*) echo "Unknown architecture: $arch (use arm64 or x64)" >&2; exit 1 ;;
esac

out="$root/artifacts/macos"
publish="$out/publish-$rid"
app="$out/unp4k.app"
version="${2:-$(git -C "$root" describe --tags --always --dirty 2>/dev/null || echo dev)}"

echo "Publishing for ${rid}…"
rm -rf "$publish"
dotnet publish "$root/src/unp4k.gui/unp4k.gui.csproj" -c Release -r "$rid" --self-contained true \
	-p:PublishSingleFile=false -p:DebugType=None -o "$publish" -nologo -v quiet

echo "Making ${app}…"
rm -rf "$app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp -R "$publish/." "$app/Contents/MacOS/"
cp "$root/src/unp4k.gui/Assets/Icons/unp4k.icns" "$app/Contents/Resources/unp4k.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>CFBundleName</key><string>unp4k</string>
	<key>CFBundleDisplayName</key><string>unp4k</string>
	<key>CFBundleIdentifier</key><string>io.github.unp4k</string>
	<key>CFBundleExecutable</key><string>unp4k.gui</string>
	<key>CFBundleIconFile</key><string>unp4k.icns</string>
	<key>CFBundlePackageType</key><string>APPL</string>
	<key>CFBundleShortVersionString</key><string>${version}</string>
	<key>CFBundleVersion</key><string>${version}</string>
	<key>LSMinimumSystemVersion</key><string>12.0</string>
	<key>NSHighResolutionCapable</key><true/>
	<key>NSPrincipalClass</key><string>NSApplication</string>
	<key>LSApplicationCategoryType</key><string>public.app-category.developer-tools</string>
	<!-- Star Citizen's archives (.p4k) and game databases (.dcb): Open With, drop on the Dock icon -->
	<key>CFBundleDocumentTypes</key>
	<array>
		<dict>
			<key>CFBundleTypeName</key><string>Star Citizen archive</string>
			<key>CFBundleTypeRole</key><string>Viewer</string>
			<key>LSHandlerRank</key><string>Default</string>
			<key>LSItemContentTypes</key><array><string>io.github.unp4k.p4k</string></array>
			<key>CFBundleTypeExtensions</key><array><string>p4k</string></array>
		</dict>
		<dict>
			<key>CFBundleTypeName</key><string>Star Citizen game database</string>
			<key>CFBundleTypeRole</key><string>Viewer</string>
			<key>LSHandlerRank</key><string>Default</string>
			<key>LSItemContentTypes</key><array><string>io.github.unp4k.dcb</string></array>
			<key>CFBundleTypeExtensions</key><array><string>dcb</string></array>
		</dict>
	</array>
	<key>UTImportedTypeDeclarations</key>
	<array>
		<dict>
			<key>UTTypeIdentifier</key><string>io.github.unp4k.p4k</string>
			<key>UTTypeDescription</key><string>Star Citizen archive</string>
			<key>UTTypeConformsTo</key><array><string>public.data</string><string>public.archive</string></array>
			<key>UTTypeTagSpecification</key><dict><key>public.filename-extension</key><array><string>p4k</string></array></dict>
		</dict>
		<dict>
			<key>UTTypeIdentifier</key><string>io.github.unp4k.dcb</string>
			<key>UTTypeDescription</key><string>Star Citizen game database</string>
			<key>UTTypeConformsTo</key><array><string>public.data</string></array>
			<key>UTTypeTagSpecification</key><dict><key>public.filename-extension</key><array><string>dcb</string></array></dict>
		</dict>
	</array>
</dict>
</plist>
PLIST

echo "Signing (ad hoc)…"
codesign --force --deep --sign - "$app" >/dev/null 2>&1
codesign --verify --deep "$app"

rm -rf "$publish"
echo "Done: $app ($(du -sh "$app" | cut -f1))"
echo "Open it with:  open \"$app\"   (or drag it to /Applications)"
