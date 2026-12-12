#!/usr/bin/env bash
#
# Packs a linux-x64 publish of rpm into a Flatpak (com.rpmrpmrpm.rpm), and writes the manifest for
# Flathub.
#
# Usage:
#   scripts/package-flatpak.sh <publish folder> <version> [<output folder>]
#
# The publish folder is the output of scripts/publish-linux.sh (publish-<version>).
#
# Needs flatpak and flatpak-builder (sudo apt install flatpak flatpak-builder). The GNOME runtime
# and SDK come from Flathub, which the script adds for this user if it is not there. See
# packaging/linux/flatpak/com.rpmrpmrpm.rpm.yml.
#
# In the output folder (artifacts/flatpak by default):
#   rpm-<version>-linux-x64.tar.gz   the archive the Flatpak is built from. For Flathub it must be
#                                    on the update host at ARCHIVE_URL (below) before the manifest
#                                    in flathub/ is used.
#   rpm-<version>-x86_64.flatpak     a bundle of the local build; install it with
#                                    flatpak install --user <file>
#   flathub/com.rpmrpmrpm.rpm.yml    the manifest for the flathub/com.rpmrpmrpm.rpm repository, with
#                                    the archive's address and SHA-256
#   repo/                            the Flatpak repository the bundle is made from
#   symbols/                         the native symbols, kept out of the package
# The work and build folders are made there too, not in /tmp: on some machines /tmp is held in
# memory, and these folders hold whole copies of the app.

set -euo pipefail

REPO_DIR="$(cd "$(dirname "$0")/.." && pwd)"
# shellcheck source=linux-common.sh
source "${REPO_DIR}/scripts/linux-common.sh"

PUBLISH="${1:-}"
VERSION="${2:-}"
OUT="${3:-${REPO_DIR}/artifacts/flatpak}"
FLATHUB="https://dl.flathub.org/repo/flathub.flatpakrepo"
# Where the archive is published. Flathub downloads it from here when it builds.
ARCHIVE_URL_BASE="${ARCHIVE_URL_BASE:-https://updates.rpmrpmrpm.com/linux}"

if [ -z "${PUBLISH}" ] || [ -z "${VERSION}" ]; then
    echo "Usage: scripts/package-flatpak.sh <publish folder> <version> [<output folder>]" >&2
    exit 2
fi
check_linux_publish "${PUBLISH}" "${VERSION}"
for tool in flatpak flatpak-builder; do
    if ! command -v "${tool}" >/dev/null; then
        echo "FATAL: ${tool} is not installed (sudo apt install flatpak flatpak-builder)." >&2
        exit 1
    fi
done
TEMPLATE="${LINUX_DIR}/flatpak/${APP_ID}.yml"

OUT="$(mkdir -p "${OUT}" && cd "${OUT}" && pwd)"
WORK="${OUT}/work"
rm -rf "${WORK}"
mkdir -p "${WORK}" "${OUT}/flathub"

echo "[1/5] collecting the files and making the archive..."
stage_linux_files "${PUBLISH}" "${VERSION}" "${WORK}" "${OUT}"
ARCHIVE="$(make_linux_archive "${VERSION}" "${WORK}" "${OUT}")"
SHA256="$(sha256sum "${ARCHIVE}" | cut -d' ' -f1)"
ARCHIVE_URL="${ARCHIVE_URL_BASE}/$(basename "${ARCHIVE}")"

# The template ends in the archive source with a SOURCE line. It becomes path: for the build here
# and url: with sha256: for Flathub.
write_manifest() {
    python3 -I - "${TEMPLATE}" "$1" "$2" <<'EOF'
import sys
template, target, source = sys.argv[1:4]
lines = open(template, encoding="utf-8").read().splitlines()
marker = [i for i, line in enumerate(lines) if line.strip().startswith("# SOURCE:")]
if len(marker) != 1:
    raise SystemExit(f"{template} must have one '# SOURCE:' line")
indent = lines[marker[0]][: len(lines[marker[0]]) - len(lines[marker[0]].lstrip())]
lines[marker[0]:marker[0] + 1] = [indent + part for part in source.split("\n")]
open(target, "w", encoding="utf-8").write("\n".join(lines) + "\n")
EOF
}
write_manifest "${WORK}/${APP_ID}.yml" "path: ${ARCHIVE}"
write_manifest "${OUT}/flathub/${APP_ID}.yml" "url: ${ARCHIVE_URL}
sha256: ${SHA256}"

echo "[2/5] building the Flatpak (flatpak-builder)..."
flatpak remote-add --user --if-not-exists flathub "${FLATHUB}"
# The state folder holds the downloads and the build cache of flatpak-builder. It is in the output
# folder so that it does not end up in the work folder, which is made again on each run.
# --mirror-screenshots-url does what Flathub's own build does: the screenshots named in the metainfo
# are downloaded and committed to the repository (screenshots/x86_64), so that the linter
# (flatpak-builder-lint repo) checks the same thing here as on Flathub. --disable-cache: a cached
# build skips that step. The build only copies files, so the cache saves little.
flatpak-builder --user --install-deps-from=flathub --force-clean --disable-rofiles-fuse --disable-cache \
    --state-dir="${OUT}/.flatpak-builder" \
    --default-branch=stable \
    --mirror-screenshots-url=https://dl.flathub.org/media/ \
    --repo="${OUT}/repo" \
    "${OUT}/build" "${WORK}/${APP_ID}.yml"

echo "[3/5] making the bundle..."
BUNDLE="${OUT}/rpm-${VERSION}-x86_64.flatpak"
rm -f "${BUNDLE}"
# --runtime-repo lets "flatpak install" fetch the GNOME runtime from Flathub when it is missing.
flatpak build-bundle --runtime-repo="${FLATHUB}" "${OUT}/repo" "${BUNDLE}" "${APP_ID}" stable

echo "[4/5] cleaning up..."
rm -rf "${OUT}/build" "${WORK}"

echo "[5/5] done"
echo "Bundle:   ${BUNDLE} ($(du -h "${BUNDLE}" | cut -f1))"
echo "Archive:  ${ARCHIVE} ($(du -h "${ARCHIVE}" | cut -f1)), sha256 ${SHA256}"
echo "          for Flathub it must be at ${ARCHIVE_URL}"
echo "Flathub:  ${OUT}/flathub/${APP_ID}.yml"
echo "Symbols:  ${OUT}/symbols/rpm-${VERSION}-linux-x64.dbg"
echo "Install it to test:  flatpak install --user ${BUNDLE}"
echo "Start it:            flatpak run ${APP_ID}"
