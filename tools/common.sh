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
	for variant in "1 blend" "2 add" "3 multiply" "4 cutout" "5 refract"; do
		set -- $variant
		sed "0,/#ifndef FALLOUT_BLEND/s//#define FALLOUT_BLEND $1\n#ifndef FALLOUT_BLEND/" "$project/Assets/shaders/fallout.shader" \
			> "$project/Assets/shaders/fallout_$2.shader"
	done
	(cd "$sbox" && sbox_dotnet bin/managed/ShaderCompiler.dll -slang -assets "$project/Assets") 2>&1 \
		| grep -v -E "NullStaticReferences|Source2Shutdown|ShutdownSource2Logging" || true
	build_content
	rm -rf "$out/Assets"
	(cd "$project" && find Assets -name '*_c' -print0 | while IFS= read -r -d '' file; do
		mkdir -p "$out/$(dirname "$file")"
		cp "$file" "$out/$file"
	done)
	[ -f "$out/Assets/shaders/fallout.shader_c" ] || { echo "Shader build failed" >&2; exit 1; }
	[ -f "$out/Assets/shaders/fallout_land.shader_c" ] || { echo "Land shader build failed" >&2; exit 1; }
	# Effects drive their texture scroll, opacity and glow through per-object attributes the shader must declare
	# (grep -c reads everything: grep -q would stop early and fail the pipe under pipefail)
	[ "$(strings "$project/Assets/shaders/fallout_add.shader_c" | grep -c FalloutUv)" -gt 0 ] || { echo "Shader build failed: no FalloutUv attribute" >&2; exit 1; }
}

# Compile the template materials (materials/fallout/*.vmat) to .vmat_c. Only a material loaded from a compiled file gets
# the engine's "translucent" flag; one made with Material.Create never does, and is then drawn as if solid.
# The shipped content worker has no single-file mode that finds a project's shaders, so drive it the way s&box's own
# mount build does, through Sandbox.ContentBuild (tools/contentbuild).
build_content() {
	command -v csc >/dev/null || { echo "csc (Mono) is needed to build the content compiler" >&2; exit 1; }
	local lib refs=() name
	lib="$(echo "$sbox"/bin/dotnet/shared/Microsoft.NETCore.App/*/ | awk '{print $1}')"
	for name in System.Runtime System.Private.CoreLib System.Collections System.Linq System.Console System.Diagnostics.Process \
		System.ComponentModel.Primitives System.Threading System.Threading.Tasks System.Runtime.Loader; do
		refs+=("-r:${lib}${name}.dll")
	done
	csc -nologo -nostdlib -noconfig -langversion:9 -target:exe -out:"$runtime/contentbuild.dll" "${refs[@]}" \
		-r:"$sbox/bin/managed/Sandbox.ContentBuild.dll" "$project/tools/contentbuild/Program.cs" \
		| grep -v -E "warning CS170[12]" || true
	[ -f "$runtime/contentbuild.dll" ] || { echo "Content compiler build failed" >&2; exit 1; }
	echo '{ "runtimeOptions": { "tfm": "net11.0", "framework": { "name": "Microsoft.NETCore.App", "version": "11.0.0" } } }' \
		> "$runtime/contentbuild.runtimeconfig.json"

	# s&box ships contentworker.dll without a native launcher; the content builder starts this in its place
	cat > "$runtime/contentworker" <<-EOF
		#!/usr/bin/env bash
		cd "$sbox" && DOTNET_ROOT="$runtime" exec "$runtime/dotnet" "$sbox/bin/managed/contentworker.dll" "\$@"
	EOF
	chmod +x "$runtime/contentworker"

	(cd "$sbox" && sbox_dotnet "$runtime/contentbuild.dll" "$sbox" "$runtime/contentworker" "$project/Assets" mnt_fallout3) 2>&1 \
		| grep -v -E "NullStaticReferences|Source2Shutdown|ShutdownSource2Logging|compiled after an assembly cache miss" || true

	local mode file
	for mode in blend add multiply cutout refract; do
		file="$project/Assets/materials/fallout/fallout_$mode.vmat_c"
		[ -f "$file" ] || { echo "Material build failed: $file is missing" >&2; exit 1; }
		strings "$file" | grep -qx translucent || { echo "Material build failed: $file is not translucent" >&2; exit 1; }
	done

}
