#!/usr/bin/env bash
# Packages the unp4k tools for one platform: each tool on its own, and the whole suite.
#
#   scripts/package.sh <rid> [version]
#
#   rid      win-x64, win-x86, linux-x64, linux-arm64, osx-arm64 or osx-x64
#   version  used in the file names (default: git describe)
#
# Writes artifacts/<rid>/:
#   unp4k-<rid>-v<version>.zip         the extractor (command line)
#   unforge-<rid>-v<version>.zip       the CryXML / DataForge converter (command line)
#   unp4k.gui-<rid>-v<version>.zip     the explorer (unp4k.app on macOS)
#   unp4k.fs-<rid>-v<version>.zip      the virtual drive (Windows with Dokan, macOS with FUSE-T or macFUSE)
#   unp4k-suite-<rid>-v<version>.zip   all of the above, in one folder
#
# Every tool is self-contained (no .NET install needed): a single executable, or on macOS the
# command-line tools as single executables and the explorer as an app (ad hoc signed; macOS only,
# for codesign). Runs on macOS, Linux and Windows (Git Bash).
set -euo pipefail

root="$(cd "$(dirname "$0")/.." && pwd)"
rid="${1:?usage: scripts/package.sh <rid> [version]}"
version="${2:-$(git -C "$root" describe --tags --always 2>/dev/null || echo dev)}"
framework=net10.0

case "$rid" in
	win-x64|win-x86|linux-x64|linux-arm64|osx-arm64|osx-x64) ;;
	*) echo "Unknown platform: $rid" >&2; exit 1 ;;
esac

out="$root/artifacts/$rid"
work="$out/work"
suite="$work/unp4k-suite"
rm -rf "$out"
mkdir -p "$work" "$suite"

# Zips a folder's contents (or, with a trailing name, the folder itself) portably
zip_dir() {
	local source="$1" target="$2"
	rm -f "$target"

	# Windows tools (7-Zip, PowerShell) want Windows paths, not Git Bash's /d/a/...
	local native="$target"
	if command -v cygpath >/dev/null; then native="$(cygpath -w "$target")"; fi

	if [[ "$rid" == osx-* ]] && command -v ditto >/dev/null; then
		# ditto keeps an app's symlinks and signature intact
		(cd "$source" && ditto -c -k --sequesterRsrc . "$target")
	elif command -v zip >/dev/null; then
		(cd "$source" && zip -qr -9 "$target" .)
	elif command -v 7z >/dev/null; then
		(cd "$source" && 7z a -tzip -mx=9 "$native" . >/dev/null)
	else
		(cd "$source" && pwsh -NoProfile -Command "Compress-Archive -Path * -DestinationPath '$native'")
	fi
}

# Publishes a command-line tool as one self-contained executable
publish_tool() {
	local project="$1" target="$2"
	dotnet publish "$root/src/$project/$project.csproj" -c Release -r "$rid" -f "$framework" \
		--self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
		-p:DebugType=None -p:GenerateDocumentationFile=false -o "$target" -nologo -v quiet
	find "$target" \( -name '*.pdb' -o -name '*.xml' \) -delete
}

package() {
	local name="$1" folder="$2"
	zip_dir "$folder" "$out/$name-$rid-v$version.zip"
	cp -R "$folder/." "$suite/"
	echo "  $name-$rid-v$version.zip"
}

echo "Packaging unp4k $version for ${rid}…"

publish_tool unp4k "$work/unp4k"
package unp4k "$work/unp4k"

publish_tool unforge.cli "$work/unforge"
package unforge "$work/unforge"

if [[ "$rid" == osx-* ]]; then
	# The explorer as an app (built and signed by package-macos.sh)
	"$root/scripts/package-macos.sh" "${rid#osx-}" "$version" >/dev/null
	mkdir -p "$work/gui"
	ditto "$root/artifacts/macos/unp4k.app" "$work/gui/unp4k.app"
	package unp4k.gui "$work/gui"
else
	publish_tool unp4k.gui "$work/gui"
	package unp4k.gui "$work/gui"
fi

# The virtual drive: Dokan on Windows, FUSE (FUSE-T or macFUSE) on macOS; not Linux yet
if [[ "$rid" == win-* || "$rid" == osx-* ]]; then
	publish_tool unp4k.fs "$work/unp4k.fs"
	package unp4k.fs "$work/unp4k.fs"
fi

cp "$root/README.md" "$root/LICENSE.txt" "$suite/"
zip_dir "$suite" "$out/unp4k-suite-$rid-v$version.zip"
echo "  unp4k-suite-$rid-v$version.zip"

rm -rf "$work"
echo "Done: $out"
