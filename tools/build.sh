#!/usr/bin/env bash
# Compile the mount into ./build without installing it.
source "$(dirname "$0")/common.sh"
build_mount "$project/build"
echo "Built $project/build/package.local.fallout3.dll"
