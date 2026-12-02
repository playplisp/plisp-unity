#!/usr/bin/env bash
# Build p'lisp's C library (the plisp-capi crate of https://github.com/playplisp/plisp, at the revision in
# tools/PLISP_REV) for this machine, and put it where Unity loads it:
#   Packages/com.playplisp.plisp/Runtime/Plugins/<platform>/
# Needs Rust (https://rustup.rs) and git. Close Unity first if it already loaded an older library: Unity never
# unloads a native plugin while the editor runs. Set PLISP_SRC to build from your own p'lisp checkout instead.
# Release builds come from .github/workflows/release.yml; you only need this to work on the package itself.
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
rev="$(tr -d '[:space:]' < "$root/tools/PLISP_REV")"
src="${PLISP_SRC:-$root/.plisp-src}"
if [ -z "${PLISP_SRC:-}" ]; then
  if [ ! -d "$src/.git" ]; then
    git init -q "$src"
    git -C "$src" remote add origin https://github.com/playplisp/plisp
  fi
  if [ "$(git -C "$src" rev-parse -q --verify HEAD 2>/dev/null)" != "$rev" ]; then
    git -C "$src" fetch -q --depth 1 origin "$rev"
    git -C "$src" checkout -q --detach FETCH_HEAD
  fi
fi
cd "$src"
plugins="$root/Packages/com.playplisp.plisp/Runtime/Plugins"
case "$(uname -s)" in
  Darwin)
    rustup target add aarch64-apple-darwin x86_64-apple-darwin >/dev/null
    cargo build --release -p plisp-capi --target aarch64-apple-darwin
    cargo build --release -p plisp-capi --target x86_64-apple-darwin
    out="$plugins/macOS"
    mkdir -p "$out"
    lipo -create -output "$out/libplisp_capi.dylib" \
      target/aarch64-apple-darwin/release/libplisp_capi.dylib target/x86_64-apple-darwin/release/libplisp_capi.dylib
    install_name_tool -id @rpath/libplisp_capi.dylib "$out/libplisp_capi.dylib"
    codesign --force --sign - "$out/libplisp_capi.dylib"
    ;;
  Linux)
    cargo build --release -p plisp-capi
    out="$plugins/Linux/x86_64"
    mkdir -p "$out"
    cp target/release/libplisp_capi.so "$out/"
    ;;
  MINGW*|MSYS*|CYGWIN*)
    cargo build --release -p plisp-capi
    out="$plugins/Windows/x86_64"
    mkdir -p "$out"
    cp target/release/plisp_capi.dll "$out/"
    ;;
  *) echo "build-native: unknown system $(uname -s)"; exit 1 ;;
esac
python3 "$root/tools/plugin_metas.py" || true
echo "build-native: wrote $out (p'lisp $rev)"
