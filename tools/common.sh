# Shared by the scripts here. s&box ships its own .NET runtime but no launcher for it,
# so borrow the system's `dotnet` launcher and point it at that runtime.
set -euo pipefail

project="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
sbox="${SBOX_DIR:-$HOME/.local/share/Steam/steamapps/common/sbox}"
game="${FALLOUT3_DIR:-/run/media/kipper/2tb/SteamLibrary/steamapps/common/Fallout 3 goty}"

[ -f "$sbox/bin/managed/ProjectBuild.dll" ] || { echo "s&box not found at $sbox (set SBOX_DIR)" >&2; exit 1; }
command -v dotnet >/dev/null || { echo "A system 'dotnet' is needed to launch s&box's build tool" >&2; exit 1; }

runtime="$(mktemp -d)"
trap 'rm -rf "$runtime"' EXIT
cp "$(readlink -f "$(command -v dotnet)")" "$runtime/dotnet"
ln -s "$sbox/bin/dotnet/host" "$runtime/host"
ln -s "$sbox/bin/dotnet/shared" "$runtime/shared"

sbox_dotnet() { DOTNET_ROOT="$runtime" "$runtime/dotnet" "$@"; }

# Compile the mount with s&box's own compiler (same rules the game applies) into the given folder.
build_mount() {
	local out="$1"
	mkdir -p "$out"
	rm -f "$out/package.local.fallout3.dll"
	(cd "$sbox" && sbox_dotnet bin/managed/ProjectBuild.dll --project "$project/.sbproj" --out "$out") 2>&1 \
		| grep -v -E "NullStaticReferences|Source2Shutdown|ShutdownSource2Logging" || true
	[ -f "$out/package.local.fallout3.dll" ] || { echo "Build failed" >&2; exit 1; }

	# Shaders compile next to their source, then the compiled ones are gathered beside the assembly
	find "$project/Assets" -name '*_c' -delete

	# One shader per blend mode, made from the main one: a define picks the mode
	for variant in "1 blend" "2 add" "3 multiply"; do
		set -- $variant
		sed "0,/#ifndef FALLOUT_BLEND/s//#define FALLOUT_BLEND $1\n#ifndef FALLOUT_BLEND/" "$project/Assets/shaders/fallout.shader" \
			> "$project/Assets/shaders/fallout_$2.shader"
	done
	(cd "$sbox" && sbox_dotnet bin/managed/ShaderCompiler.dll -slang -assets "$project/Assets") 2>&1 \
		| grep -v -E "NullStaticReferences|Source2Shutdown|ShutdownSource2Logging" || true
	rm -rf "$out/Assets"
	(cd "$project" && find Assets -name '*_c' -print0 | while IFS= read -r -d '' file; do
		mkdir -p "$out/$(dirname "$file")"
		cp "$file" "$out/$file"
	done)
	[ -f "$out/Assets/shaders/fallout.shader_c" ] || { echo "Shader build failed" >&2; exit 1; }
}
