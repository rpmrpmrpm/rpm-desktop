# Shared by the scripts that pack a linux-x64 publish of rpm: package-snap.sh, package-flatpak.sh
# and package-appimage.sh. It is sourced, not run.
#
#   source "$(dirname "$0")/linux-common.sh"
#   check_linux_publish <publish folder> <version>
#   stage_linux_files <publish folder> <version> <work folder> <output folder>

APP_ID="com.rpmrpmrpm.rpm"
LINUX_REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
LINUX_DIR="${LINUX_REPO_DIR}/packaging/linux"

# Stops the script when the publish folder or the version is not usable.
check_linux_publish() {
    local publish="$1" version="$2"
    if [ ! -x "${publish}/rpm" ]; then
        echo "FATAL: ${publish}/rpm is not there. Give the folder of a linux-x64 publish (scripts/publish-linux.sh)." >&2
        exit 1
    fi
    if ! [[ "${version}" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
        echo "FATAL: the version must be three whole numbers, such as 1.2.0, not '${version}'." >&2
        exit 1
    fi
    local f
    for f in "${APP_ID}.desktop" "${APP_ID}.metainfo.xml"; do
        if [ ! -f "${LINUX_DIR}/${f}" ]; then
            echo "FATAL: ${LINUX_DIR}/${f} is missing. Run scripts/gen_linux_desktop.py in the rpm repo." >&2
            exit 1
        fi
    done
}

# Puts the files of every Linux package in the work folder:
#   <work>/app/      the publish, without symbols
#   <work>/linux/    the desktop entry, the metainfo with this version in <releases>, the 512 px
#                    icon (<app id>.png) and a file "version" that holds the version
# The native symbols go to <output>/symbols/rpm-<version>-linux-x64.dbg.
stage_linux_files() {
    local publish="$1" version="$2" work="$3" out="$4"
    mkdir -p "${work}/linux"
    cp -a "${publish}" "${work}/app"

    # The native symbols are kept, and kept out of the package, as the Windows release does with
    # rpm.pdb and release-mac.sh with rpm.dSYM. They turn the offsets in a native crash report back
    # into function names. Shipped, they would give every user the symbols. The .pdb files of the
    # managed libraries are not needed in an AOT build, so they are dropped.
    mkdir -p "${out}/symbols"
    if [ -f "${work}/app/rpm.dbg" ]; then
        mv "${work}/app/rpm.dbg" "${out}/symbols/rpm-${version}-linux-x64.dbg"
    elif [ ! -f "${out}/symbols/rpm-${version}-linux-x64.dbg" ]; then
        echo "WARNING: the publish has no rpm.dbg, so native crash reports from this package cannot be read." >&2
    fi
    find "${work}/app" -name '*.pdb' -delete

    # The files keep the modes they have in their NuGet packages, such as 744 or 764, and a build
    # in the container can give them others again. The package is installed for other users, so
    # every file gets the usual modes: 755 for folders and programs, 644 for the rest.
    find "${work}/app" -type d -exec chmod 755 {} +
    find "${work}/app" -type f -exec chmod 644 {} +
    find "${work}/app" -type f \( -name rpm -o -name ffmpeg -o -name fpcalc -o -name '*.so' \) \
        -exec chmod 755 {} +

    cp "${LINUX_DIR}/${APP_ID}.desktop" "${work}/linux/"
    echo "${version}" > "${work}/linux/version"

    # The metainfo from the rpm repo has no <releases>, because the version is only known here.
    # Software centres show the newest release, and Flathub needs one for each version.
    python3 -I - "${LINUX_DIR}/${APP_ID}.metainfo.xml" "${work}/linux/${APP_ID}.metainfo.xml" "${version}" <<'EOF'
import datetime, sys
source, target, version = sys.argv[1:4]
text = open(source, encoding="utf-8").read()
if "<releases>" not in text:
    today = datetime.date.today().isoformat()
    releases = f'  <releases>\n    <release version="{version}" date="{today}"/>\n  </releases>\n'
    text = text.replace("</component>", releases + "</component>")
open(target, "w", encoding="utf-8").write(text)
EOF

    # The menu icon: the 1024 px app icon at 512 px, the largest size in the hicolor theme.
    # -strip leaves out the times ImageMagick writes into the PNG, so the archive made from these
    # files has the same SHA-256 each time.
    local icon_src="${LINUX_REPO_DIR}/RPM.Desktop/Assets/Icons/icon.png"
    local icon_out="${work}/linux/${APP_ID}.png"
    if command -v magick >/dev/null; then
        magick "${icon_src}" -resize 512x512 -strip "${icon_out}"
    elif command -v convert >/dev/null; then
        convert "${icon_src}" -resize 512x512 -strip "${icon_out}"
    elif python3 -c "import PIL" 2>/dev/null; then
        python3 -I - "${icon_src}" "${icon_out}" <<'EOF'
import sys
from PIL import Image
Image.open(sys.argv[1]).resize((512, 512), Image.LANCZOS).save(sys.argv[2])
EOF
    else
        echo "FATAL: no ImageMagick and no Pillow, so the 512 px icon cannot be made." >&2
        exit 1
    fi
}

# Packs the work folder of stage_linux_files into <output>/rpm-<version>-linux-x64.tar.gz, with one
# folder at the top: rpm-<version>-linux-x64/ holding app/ and linux/. The Flatpak is built from
# this archive (Flathub downloads it by address and checks its SHA-256), and it is the plain download
# for systems that use none of the packages. Prints the path of the archive.
make_linux_archive() {
    local version="$1" work="$2" out="$3"
    local name="rpm-${version}-linux-x64"
    local archive="${out}/${name}.tar.gz"
    rm -f "${archive}"
    # --sort, --mtime, the owner options and gzip -n (no time in the gzip header) give the same bytes
    # for the same files, so the SHA-256 in the Flathub manifest stays right when the archive is made
    # again on the same day. The release date in the metainfo is the day it is made.
    tar --create --file - \
        --sort=name --mtime="@0" --owner=0 --group=0 --numeric-owner \
        --transform "s|^\./|${name}/|" \
        -C "${work}" ./app ./linux | gzip -n -6 > "${archive}"
    echo "${archive}"
}
