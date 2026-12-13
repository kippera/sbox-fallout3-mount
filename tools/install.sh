#!/usr/bin/env bash
# Compile the mount and put it where the s&box client loads mounts from.
# Remove it again with: rm -r "<s&box>/mounts/Fallout3"
source "$(dirname "$0")/common.sh"
build_mount "$project/build"
mkdir -p "$sbox/mounts/Fallout3"
cp "$project/build/package.local.fallout3.dll" "$sbox/mounts/Fallout3/"
rm -rf "$sbox/mounts/Fallout3/Assets"
cp -r "$project/build/Assets" "$sbox/mounts/Fallout3/Assets"
echo "Installed to $sbox/mounts/Fallout3 - restart s&box to pick it up"
