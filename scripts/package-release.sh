#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

SKIP_TESTS=0
OUT_DIR="$REPO_ROOT/dist/release"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --skip-tests) SKIP_TESTS=1; shift ;;
    --out-dir) OUT_DIR="${2:-}"; shift 2 ;;
    *)
      echo "[package-release] Unknown argument: $1" >&2
      echo "Usage: $0 [--skip-tests] [--out-dir <path>]" >&2
      exit 2
      ;;
  esac
done

VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "$REPO_ROOT/Directory.Build.props" | head -n 1 | tr -d '[:space:]')"
if [[ -z "$VERSION" ]]; then
  echo "[package-release] ERROR: Could not parse <Version> from Directory.Build.props" >&2
  exit 1
fi

echo "[package-release] Packaging K-Lab Monocle v${VERSION} -> ${OUT_DIR}"

cd "$REPO_ROOT"

if [[ "$SKIP_TESTS" -eq 0 ]]; then
  echo "[package-release] Running dotnet test Monocle.sln -c Release..."
  dotnet test Monocle.sln -c Release --nologo
fi

rm -rf "$OUT_DIR"
STAGE_DIR="$OUT_DIR/stage-win-x64"
mkdir -p "$STAGE_DIR"

echo "[package-release] Publishing KLab.Monocle.App (win-x64)..."
dotnet publish src/KLab.Monocle.App/KLab.Monocle.App.csproj \
  -c Release -r win-x64 --self-contained false \
  -o "$STAGE_DIR" --nologo

cp "$REPO_ROOT/LICENSE" "$STAGE_DIR/LICENSE"
cp "$REPO_ROOT/THIRD_PARTY_NOTICES.md" "$STAGE_DIR/THIRD_PARTY_NOTICES.md"

echo "[package-release] Packing KLab.Monocle.Testing (${VERSION})..."
dotnet pack src/KLab.Monocle.Testing/KLab.Monocle.Testing.csproj \
  -c Release -o "$OUT_DIR" --nologo

ZIP_PATH="$OUT_DIR/monocle-win-x64.zip"
echo "[package-release] Creating ${ZIP_PATH}..."
if command -v zip >/dev/null 2>&1; then
  (cd "$STAGE_DIR" && zip -q -r "$ZIP_PATH" .)
elif command -v python3 >/dev/null 2>&1 && python3 -c "import zipfile" >/dev/null 2>&1; then
  python3 - "$STAGE_DIR" "$ZIP_PATH" <<'PY'
import os, sys, zipfile
src, dst = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(dst, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
    for root, _, files in os.walk(src):
        for fn in sorted(files):
            full = os.path.join(root, fn)
            rel = os.path.relpath(full, src).replace("\\", "/")
            zf.write(full, rel)
PY
else
  WIN_STAGE="$STAGE_DIR"
  WIN_ZIP="$ZIP_PATH"
  if command -v cygpath >/dev/null 2>&1; then
    WIN_STAGE="$(cygpath -w "$STAGE_DIR")"
    WIN_ZIP="$(cygpath -w "$ZIP_PATH")"
  fi
  powershell.exe -NoProfile -NonInteractive -Command "Compress-Archive -Path '${WIN_STAGE}\\*' -DestinationPath '${WIN_ZIP}' -Force"
fi

rm -rf "$STAGE_DIR"

SUMS_PATH="$OUT_DIR/SHA256SUMS.txt"
echo "[package-release] Writing ${SUMS_PATH}..."
(
  cd "$OUT_DIR"
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum monocle-win-x64.zip "KLab.Monocle.Testing.${VERSION}.nupkg" > "$SUMS_PATH"
  elif command -v shasum >/dev/null 2>&1; then
    shasum -a 256 monocle-win-x64.zip "KLab.Monocle.Testing.${VERSION}.nupkg" > "$SUMS_PATH"
  else
    powershell.exe -NoProfile -NonInteractive -Command "
      @('monocle-win-x64.zip', 'KLab.Monocle.Testing.${VERSION}.nupkg') | ForEach-Object {
        \$h = (Get-FileHash -Algorithm SHA256 \$_).Hash.ToLowerInvariant()
        \"\$h  \$_\"
      } | Set-Content -Path 'SHA256SUMS.txt' -Encoding ascii
    "
  fi
)

echo "[package-release] Done:"
ls -la "$OUT_DIR"
cat "$SUMS_PATH"
