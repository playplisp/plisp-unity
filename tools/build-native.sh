#!/usr/bin/env bash
# Build the native library for this machine and put it where Unity loads it:
#   Packages/com.playplisp.plisp/Runtime/Plugins/<platform>/
# Needs Rust (https://rustup.rs). Close Unity first if it already loaded an older library: Unity never
# unloads a native plugin while the editor runs.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
cd "$root/native"
case "$(uname -s)" in
  Darwin)
    rustup target add aarch64-apple-darwin x86_64-apple-darwin >/dev/null
    cargo build --release --target aarch64-apple-darwin
    cargo build --release --target x86_64-apple-darwin
    out="$root/Packages/com.playplisp.plisp/Runtime/Plugins/macOS"
    mkdir -p "$out"
    lipo -create -output "$out/libplisp.dylib" \
      target/aarch64-apple-darwin/release/libplisp.dylib target/x86_64-apple-darwin/release/libplisp.dylib
    codesign --force --sign - "$out/libplisp.dylib"
    ;;
  Linux)
    cargo build --release
    out="$root/Packages/com.playplisp.plisp/Runtime/Plugins/Linux/x86_64"
    mkdir -p "$out"
    cp target/release/libplisp.so "$out/"
    ;;
  MINGW*|MSYS*|CYGWIN*)
    cargo build --release
    out="$root/Packages/com.playplisp.plisp/Runtime/Plugins/Windows/x86_64"
    mkdir -p "$out"
    cp target/release/plisp.dll "$out/"
    ;;
  *) echo "build-native: unknown system $(uname -s)"; exit 1 ;;
esac
echo "build-native: wrote $out"
