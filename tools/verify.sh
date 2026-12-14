#!/usr/bin/env bash
# Run the mount's file readers over every disc image in the installed game, without starting s&box.
# Prints counts per disc; "bad" should be 0 everywhere. Needs Mono's csc to build the small test program.
source "$(dirname "$0")/common.sh"
command -v csc >/dev/null || { echo "csc (Mono) is needed to build the test program" >&2; exit 1; }

build_mount "$project/build"
work="$project/build/verify"
mkdir -p "$work"

lib="$(echo "$sbox"/bin/dotnet/shared/Microsoft.NETCore.App/*/ | awk '{print $1}')"
refs=()
for name in System.Runtime System.Private.CoreLib System.Collections System.Linq System.Console System.Runtime.Loader System.Memory System.Linq.Expressions System.Text.RegularExpressions; do
	refs+=("-r:${lib}${name}.dll")
done

csc -nologo -nostdlib -noconfig -langversion:9 -target:exe -out:"$work/verify.dll" "${refs[@]}" "$project/tools/verify/Program.cs" \
	| grep -v -E "warning CS170[12]" || true
echo '{ "runtimeOptions": { "tfm": "net11.0", "framework": { "name": "Microsoft.NETCore.App", "version": "11.0.0" } } }' > "$work/verify.runtimeconfig.json"

sbox_dotnet "$work/verify.dll" "$sbox/bin/managed" "$project/build/package.local.fallout3.dll" "$game" "$@"
