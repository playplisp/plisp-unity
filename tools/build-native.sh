#!/usr/bin/env bash
# Build the native library for this machine and put it where Unity loads it:
#   Packages/com.playplisp.plisp/Runtime/Plugins/<platform>/
# Needs Rust (https://rustup.rs). Close Unity first if it already loaded an older library: Unity never
# unloads a native plugin while the editor runs.
#
# By default it builds native/ (plisp.h over calc-core, no nREPL). With PLISP_SRC set to a p'lisp checkout
# that has the plisp-capi crate, it builds that C library instead (same plisp.h, plus plisp_nrepl.h for
# live eval from CIDER or Calva) and installs it under the same name.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
if [ -n "${PLISP_SRC:-}" ]; then
  cd "$PLISP_SRC"; pkg=(-p plisp-capi); lib=plisp_capi
else
  cd "$root/native"; pkg=(); lib=plisp
fi
case "$(uname -s)" in
  Darwin)
    rustup target add aarch64-apple-darwin x86_64-apple-darwin >/dev/null
    cargo build --release "${pkg[@]}" --target aarch64-apple-darwin
    cargo build --release "${pkg[@]}" --target x86_64-apple-darwin
    out="$root/Packages/com.playplisp.plisp/Runtime/Plugins/macOS"
    mkdir -p "$out"
    lipo -create -output "$out/libplisp.dylib" \
      "target/aarch64-apple-darwin/release/lib$lib.dylib" "target/x86_64-apple-darwin/release/lib$lib.dylib"
    install_name_tool -id @rpath/libplisp.dylib "$out/libplisp.dylib"
    codesign --force --sign - "$out/libplisp.dylib"
    ;;
  Linux)
    cargo build --release "${pkg[@]}"
    out="$root/Packages/com.playplisp.plisp/Runtime/Plugins/Linux/x86_64"
    mkdir -p "$out"
    cp "target/release/lib$lib.so" "$out/libplisp.so"
    ;;
  MINGW*|MSYS*|CYGWIN*)
    cargo build --release "${pkg[@]}"
    out="$root/Packages/com.playplisp.plisp/Runtime/Plugins/Windows/x86_64"
    mkdir -p "$out"
    cp "target/release/$lib.dll" "$out/plisp.dll"
    ;;
  *) echo "build-native: unknown system $(uname -s)"; exit 1 ;;
esac
echo "build-native: wrote $out ($lib)"
