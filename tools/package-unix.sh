#!/bin/sh
# Neutraled cross-platform packaging entry point (Linux / macOS)
#
#   ⚠ Not verified on real machines: written on Windows, has not actually been run on Linux/macOS yet.
#
# The real packager is release-pack/make-release.mjs (a zero-dependency Node script, Node 18+);
# This file is only a thin wrapper: locate the packager, supply cross-platform defaults, and forward arguments as-is.
#
# Usage:
#   tools/package-unix.sh                    # defaults to linux-x64 / macOS picks the rid automatically; produces an installer package
#   tools/package-unix.sh --version 1.0.0
#   tools/package-unix.sh --layout full      # full package with embedded sources (for offline install)
#   NTL_PACKAGER=/path/to/make-release.mjs tools/package-unix.sh
#
# Packager locations (searched in order):
#   1) $NTL_PACKAGER
#   2) <repo>/release-pack/make-release.mjs          (when release-pack is vendored into the repository)
#   3) <repo>/tools/release-pack/make-release.mjs
#   4) when release-pack is not in this clone: set NTL_PACKAGER to point at it
set -eu

HERE=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
ROOT=$(CDPATH= cd -- "$HERE/.." && pwd)

PKG=""
if [ -n "${NTL_PACKAGER:-}" ]; then
  if [ ! -f "$NTL_PACKAGER" ]; then
    echo "NTL_PACKAGER points at a file that does not exist: $NTL_PACKAGER" >&2
    exit 1
  fi
  PKG="$NTL_PACKAGER"
else
  for c in "$ROOT/release-pack/make-release.mjs" "$HERE/release-pack/make-release.mjs" "$ROOT/tools/release-pack/make-release.mjs"; do
    if [ -f "$c" ]; then PKG="$c"; break; fi
  done
fi
if [ -z "$PKG" ]; then
  echo "cannot find make-release.mjs. Tell this script where it lives:" >&2
  echo "  NTL_PACKAGER=/path/to/release-pack/make-release.mjs $0 \"$@\"" >&2
  echo "(release-pack/ is not in the repository at the moment; either vendor it into <repo>/release-pack/ or use the env var above)" >&2
  exit 1
fi

if ! command -v node >/dev/null 2>&1; then
  echo "cannot find node (the packager is a zero-dependency Node script, just install Node 18+)" >&2
  exit 1
fi

# Infer from this machine when --rid is not specified
RID=""
case "$(uname -s)" in
  Linux)  case "$(uname -m)" in aarch64|arm64) RID=linux-arm64 ;; *) RID=linux-x64 ;; esac ;;
  Darwin) case "$(uname -m)" in arm64) RID=osx-arm64 ;; *) RID=osx-x64 ;; esac ;;
esac

has_arg() { for a in "$@"; do [ "$a" = "$1" ] && return 0; done; return 1; }

ARGS=""
if [ -n "$RID" ] && ! has_arg --rid "$@"; then ARGS="$ARGS --rid $RID"; fi
if ! has_arg --out "$@" && [ -n "${NTL_OUT:-}" ]; then ARGS="$ARGS --out $NTL_OUT"; fi

echo "packager: $PKG"
echo "repo    : $ROOT"
[ -n "$RID" ] && echo "RID    : $RID"

# shellcheck disable=SC2086
exec node "$PKG" --project "$ROOT" $ARGS "$@"
