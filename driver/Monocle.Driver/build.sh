#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DIST_DIR="$SCRIPT_DIR/dist/monocle"
OUT_DLL="$DIST_DIR/bin/win64/driver_monocle.dll"
TMP_DIR="$(mktemp -d "${TMPDIR:-/tmp}/monocle_build.XXXXXX")"
TMP_OBJ="$TMP_DIR/driver_monocle.o"
trap 'rm -rf "$TMP_DIR"' EXIT

export PATH="/opt/homebrew/bin:/opt/homebrew/opt/llvm/bin:/usr/local/bin:$PATH"

ZIG_BIN="/opt/homebrew/bin/zig"
if [ ! -x "$ZIG_BIN" ]; then
    ZIG_BIN="$(command -v zig || true)"
fi
if [ -z "$ZIG_BIN" ]; then
    echo "ERROR: zig not found. Install via: brew install zig" >&2
    exit 1
fi

OBJDUMP_BIN="/opt/homebrew/opt/llvm/bin/llvm-objdump"
if [ ! -x "$OBJDUMP_BIN" ]; then
    OBJDUMP_BIN="$(command -v llvm-objdump || true)"
fi

rm -rf "$DIST_DIR"
mkdir -p "$DIST_DIR/bin/win64" "$DIST_DIR/resources/settings" "$DIST_DIR/resources/input"

echo "[build] Compiling driver_monocle.dll (x86_64-windows-gnu with explicit MSVC x64 C++ vtables)..."
"$ZIG_BIN" c++ \
    -target x86_64-windows-gnu \
    -std=c++17 \
    -O2 \
    -c \
    -I"$SCRIPT_DIR/include" \
    -Wall -Wextra -Wno-unused-parameter -Wno-missing-field-initializers \
    "$SCRIPT_DIR/src/driver_monocle.cpp" \
    -o "$TMP_OBJ"

"$ZIG_BIN" c++ \
    -target x86_64-windows-gnu \
    -O2 \
    -shared \
    "$TMP_OBJ" \
    -o "$OUT_DLL"

rm -f "$DIST_DIR/bin/win64/"*.lib "$DIST_DIR/bin/win64/"*.pdb

echo "[build] Staging driver package..."
cp "$SCRIPT_DIR/package/driver.vrdrivermanifest" "$DIST_DIR/driver.vrdrivermanifest"
cp "$SCRIPT_DIR/package/resources/driver.vrresources" "$DIST_DIR/resources/driver.vrresources"
cp "$SCRIPT_DIR/package/resources/chaperone_info.vrchap" "$DIST_DIR/resources/chaperone_info.vrchap"
cp "$SCRIPT_DIR/package/resources/settings/default.vrsettings" "$DIST_DIR/resources/settings/default.vrsettings"
cp "$SCRIPT_DIR/package/resources/input/"*.json "$DIST_DIR/resources/input/"

echo "[verify] Checking PE exports, DLL imports & MSVC x64 sret ABI..."
if [ -n "$OBJDUMP_BIN" ]; then
    PE_INFO="$("$OBJDUMP_BIN" -p "$OUT_DLL")"
    if ! printf '%s\n' "$PE_INFO" | grep -q "HmdDriverFactory"; then
        echo "ERROR: HmdDriverFactory export missing from $OUT_DLL" >&2
        exit 1
    fi
    printf '%s\n' "$PE_INFO" | grep -E "DLL Name:|Name:|HmdDriverFactory" | head -n 30 || true

    OBJ_DISASM="$("$OBJDUMP_BIN" -d --demangle "$TMP_OBJ")"
    DISTORT_ASM="$(printf '%s\n' "$OBJ_DISASM" | awk '/^[0-9a-f]+ <.*Display_ComputeDistortion/{flag=1} flag{print} /^$/{flag=0}')"
    GET_POSE_ASM="$(printf '%s\n' "$OBJ_DISASM" | awk '/^[0-9a-f]+ <.*Hmd_GetPose/{flag=1} flag{print} /^$/{flag=0}')"

    echo "--- Disassembly: Display_ComputeDistortion ---"
    printf '%s\n' "$DISTORT_ASM"
    echo "--- Disassembly: Hmd_GetPose ---"
    printf '%s\n' "$GET_POSE_ASM"

    if [ -z "$GET_POSE_ASM" ] || [ -z "$DISTORT_ASM" ]; then
        echo "ERROR: Expected sret symbols Hmd_GetPose / Display_ComputeDistortion not found in object disassembly" >&2
        exit 1
    fi

    # Verify MSVC x64 sret convention: hidden return pointer arrives in RDX and is returned in RAX.
    if ! printf '%s\n' "$DISTORT_ASM" | grep -qE "movq[[:space:]]+%rdx,[[:space:]]+%rax"; then
        echo "ERROR: Display_ComputeDistortion does not return RDX in RAX (MSVC x64 sret check failed)" >&2
        exit 1
    fi
    if ! printf '%s\n' "$GET_POSE_ASM" | grep -qE "movq[[:space:]]+%rdx,|%rdx"; then
        echo "ERROR: Hmd_GetPose does not use RDX as sret pointer (MSVC x64 sret check failed)" >&2
        exit 1
    fi
    echo "[verify] HmdDriverFactory export and MSVC x64 sret ABI verified."
else
    echo "WARNING: llvm-objdump not found; skipping disassembly verification." >&2
fi

echo "[done] Staged package at: $DIST_DIR"
ls -la "$OUT_DLL"
