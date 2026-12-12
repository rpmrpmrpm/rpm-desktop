#!/usr/bin/env bash
#
# Packs a linux-x64 publish of rpm into an AppImage, a single file that runs without installing.
#
# Usage:
#   scripts/package-appimage.sh <publish folder> <version> [<output folder>]
#
# The publish folder is the output of scripts/publish-linux.sh (publish-<version>). That script
# links the app on Ubuntu 22.04, so the AppImage starts on systems with glibc 2.35 or newer.
#
# The AppImage holds the app as it is published. It takes everything else from the system it runs
# on: X11, OpenGL, ICU, fontconfig and PulseAudio or PipeWire. Every desktop Linux has these.
#
# appimagetool is downloaded into <output folder>/tools the first time, from the AppImage project's
# releases on GitHub. It runs with APPIMAGE_EXTRACT_AND_RUN=1, so the machine needs no FUSE.
#
# In the output folder (artifacts/appimage by default):
#   rpm-<version>-x86_64.AppImage   the AppImage
#   symbols/                        the native symbols, kept out of the AppImage
# The work folder is made there too, not in /tmp: on some machines /tmp is held in memory, and the
# work folder holds a whole copy of the app.

set -euo pipefail

REPO_DIR="$(cd "$(dirname "$0")/.." && pwd)"
# shellcheck source=linux-common.sh
source "${REPO_DIR}/scripts/linux-common.sh"

PUBLISH="${1:-}"
VERSION="${2:-}"
OUT="${3:-${REPO_DIR}/artifacts/appimage}"
APPIMAGETOOL_URL="https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage"

if [ -z "${PUBLISH}" ] || [ -z "${VERSION}" ]; then
    echo "Usage: scripts/package-appimage.sh <publish folder> <version> [<output folder>]" >&2
    exit 2
fi
check_linux_publish "${PUBLISH}" "${VERSION}"

OUT="$(mkdir -p "${OUT}" && cd "${OUT}" && pwd)"
WORK="${OUT}/work"
rm -rf "${WORK}"
mkdir -p "${WORK}"

echo "[1/4] collecting the files in ${WORK}..."
stage_linux_files "${PUBLISH}" "${VERSION}" "${WORK}" "${OUT}"

echo "[2/4] making the AppDir..."
# The layout appimagetool expects: AppRun, the desktop entry and its icon at the top, and the
# metainfo in usr/share/metainfo. The app goes in usr/lib/rpm, with its assets next to it.
APPDIR="${WORK}/AppDir"
mkdir -p "${APPDIR}/usr/lib" "${APPDIR}/usr/share/metainfo" \
    "${APPDIR}/usr/share/applications" "${APPDIR}/usr/share/icons/hicolor/512x512/apps"
mv "${WORK}/app" "${APPDIR}/usr/lib/rpm"
cp "${WORK}/linux/${APP_ID}.desktop" "${APPDIR}/"
cp "${WORK}/linux/${APP_ID}.desktop" "${APPDIR}/usr/share/applications/"
cp "${WORK}/linux/${APP_ID}.png" "${APPDIR}/"
cp "${WORK}/linux/${APP_ID}.png" "${APPDIR}/usr/share/icons/hicolor/512x512/apps/"
ln -s "${APP_ID}.png" "${APPDIR}/.DirIcon"
# appimagetool checks the metainfo when its name is <app id>.appdata.xml.
cp "${WORK}/linux/${APP_ID}.metainfo.xml" "${APPDIR}/usr/share/metainfo/${APP_ID}.appdata.xml"
cat > "${APPDIR}/AppRun" <<'EOF'
#!/bin/sh
# Starts rpm from the AppImage. APPDIR is set by the AppImage runtime. The fallback is for an
# AppImage that was extracted and is started from its folder.
HERE="${APPDIR:-$(dirname "$(readlink -f "$0")")}"
exec "${HERE}/usr/lib/rpm/rpm" "$@"
EOF
chmod 755 "${APPDIR}/AppRun"

echo "[3/4] packing the AppImage (appimagetool)..."
TOOL="${OUT}/tools/appimagetool-x86_64.AppImage"
if [ ! -x "${TOOL}" ]; then
    mkdir -p "${OUT}/tools"
    curl -fsSL -o "${TOOL}.part" "${APPIMAGETOOL_URL}"
    chmod 755 "${TOOL}.part"
    mv "${TOOL}.part" "${TOOL}"
fi
APPIMAGE="${OUT}/rpm-${VERSION}-x86_64.AppImage"
rm -f "${APPIMAGE}"
ARCH=x86_64 VERSION="${VERSION}" APPIMAGE_EXTRACT_AND_RUN=1 "${TOOL}" "${APPDIR}" "${APPIMAGE}"

rm -rf "${WORK}"
echo "[4/4] done: ${APPIMAGE} ($(du -h "${APPIMAGE}" | cut -f1))"
echo "Symbols: ${OUT}/symbols/rpm-${VERSION}-linux-x64.dbg"
echo "Start it to test:  ${APPIMAGE}"
