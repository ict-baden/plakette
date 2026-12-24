#!/bin/bash
# SPDX-License-Identifier: MIT
# Linux-Pakete aus einer Veröffentlichung (dotnet publish -r linux-<arch> --self-contained):
#   package.sh <publish-ordner> <arch: x64|arm64> <version> <ausgabe-ordner> [<dateisuffix>]
# Ergebnis: Plakette<suffix>-linux-<arch>.tar.gz, für x64 zusätzlich das .deb (dpkg-deb):
#   ohne Suffix (main) plakette_amd64.deb – fester Link auf „latest“, mit Suffix (Tag) plakette_<version>_amd64.deb;
#   der Paketname darin ist ictbaden-plakette (wie alle ICT-Baden-Pakete), der Dateiname bleibt wegen der festen Links
# Beide bringen die Dateizuordnung .plakette mit: Menüeintrag mit MimeType und die MIME-Beschreibung
# application/x-plakette+json (shared-mime-info, Endung *.plakette, Symbol „plakette“), dazu plakette-link.desktop für die
# Verweise plakette: der Setzerei (x-scheme-handler).
set -euo pipefail
pub=$1; arch=$2; version=$3; out=$4; suffix=${5:-}
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../.." && pwd)
mkdir -p "$out"
out=$(cd "$out" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

# tar.gz: Ordner plakette/ mit Programm, Menüeintrag, MIME-Beschreibung, Symbol und Einrichtung
mkdir -p "$work/tar/plakette"
cp -R "$pub"/. "$work/tar/plakette/"
cp "$here/plakette.desktop" "$here/plakette-link.desktop" "$here/plakette-mime.xml" "$here/install.sh" "$here/README.txt" "$here/LIESMICH.txt" "$work/tar/plakette/"
cp "$repo/src/Plakette/Assets/plakette.png" "$work/tar/plakette/plakette.png"
# Beispiele für Vorgaben und Richtlinien des Rechners (/etc/plakette/defaults.json, policies.json)
mkdir -p "$work/tar/plakette/policies"
cp "$repo/packaging/policies/defaults.example.json" "$repo/packaging/policies/policies.example.json" "$work/tar/plakette/policies/"
chmod 755 "$work/tar/plakette/Plakette" "$work/tar/plakette/install.sh"
tar -C "$work/tar" --owner=0 --group=0 -czf "$out/Plakette$suffix-linux-$arch.tar.gz" plakette
echo "Gebaut: $out/Plakette$suffix-linux-$arch.tar.gz"

[ "$arch" = "x64" ] || exit 0

# .deb: /opt/plakette, /usr/bin/plakette, Menüeintrag, MIME-Beschreibung und Symbol. Kein postinst nötig: Die Trigger
# von shared-mime-info und desktop-file-utils aktualisieren MIME-Datenbank und Menü-Zwischenspeicher selbst.
deb="$work/deb"
mkdir -p "$deb/DEBIAN" "$deb/opt/plakette" "$deb/usr/bin" "$deb/usr/share/applications" "$deb/usr/share/mime/packages" \
         "$deb/usr/share/icons/hicolor/256x256/apps" "$deb/usr/share/doc/ictbaden-plakette"
cp -R "$pub"/. "$deb/opt/plakette/"
chmod -R u=rwX,go=rX "$deb/opt/plakette"
chmod 755 "$deb/opt/plakette/Plakette"
ln -s /opt/plakette/Plakette "$deb/usr/bin/plakette"
install -m 644 "$here/plakette.desktop" "$deb/usr/share/applications/plakette.desktop"
install -m 644 "$here/plakette-link.desktop" "$deb/usr/share/applications/plakette-link.desktop"
install -m 644 "$here/plakette-mime.xml" "$deb/usr/share/mime/packages/plakette.xml"
install -m 644 "$repo/src/Plakette/Assets/plakette.png" "$deb/usr/share/icons/hicolor/256x256/apps/plakette.png"
install -m 644 "$repo/THIRD-PARTY-NOTICES.txt" "$deb/usr/share/doc/ictbaden-plakette/THIRD-PARTY-NOTICES.txt"
# Beispiele für /etc/plakette/defaults.json und /etc/plakette/policies.json (Vorgaben und Richtlinien des Rechners)
install -m 644 "$repo/packaging/policies/defaults.example.json" "$deb/usr/share/doc/ictbaden-plakette/defaults.example.json"
install -m 644 "$repo/packaging/policies/policies.example.json" "$deb/usr/share/doc/ictbaden-plakette/policies.example.json"
# copyright nach der Debian-Richtlinie (maschinenlesbares Format): Plakettes MIT-Lizenz, Verweis auf die Drittanbieter
{
    echo "Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/"
    echo "Upstream-Name: Plakette"
    echo "Source: https://github.com/ict-baden/plakette"
    echo
    echo "Files: *"
    echo "Copyright: $(sed -n 's/^Copyright (c) //p' "$repo/LICENSE" | head -n 1)"
    echo "License: MIT"
    echo "Comment: The bundled third-party libraries and their licences are listed in"
    echo " /usr/share/doc/ictbaden-plakette/THIRD-PARTY-NOTICES.txt"
    echo
    echo "License: MIT"
    sed -e '1,/^Copyright/d' "$repo/LICENSE" | sed -e '/./,$!d' -e 's/^$/./' -e 's/^/ /'
} > "$deb/usr/share/doc/ictbaden-plakette/copyright"
chmod 644 "$deb/usr/share/doc/ictbaden-plakette/copyright"
# „0.1.0-ci.12“: der Bindestrich wäre eine Debian-Revision – „0.1.0~ci.12“ sortiert vor 0.1.0
debversion=${version//-/\~}
size=$(du -sk "$deb" | cut -f1)
# Mindest-glibc aus den mitgelieferten Bibliotheken (wie dpkg-shlibdeps): ein zu altes System lehnt das Paket ab,
# statt dass Plakette dort nicht startet oder keine Barcodes erzeugt. libstdc++/libgcc braucht die .NET-Laufzeit und zxing-cpp.
glibc=$(find "$deb/opt/plakette" -type f \( -name '*.so' -o -name Plakette -o -name createdump \) -exec objdump -T {} \; 2>/dev/null \
    | grep -o 'GLIBC_[0-9.]*' | sed 's/GLIBC_//' | sort -t. -k1,1n -k2,2n -k3,3n | tail -n 1)
[ -n "$glibc" ] || { echo "glibc-Version der Bibliotheken nicht ermittelt (objdump fehlt?)" >&2; exit 1; }
{
    # Paketname ictbaden-<name>, einheitlich für alle ICT-Baden-Pakete
    echo "Package: ictbaden-plakette"
    echo "Version: $debversion"
    echo "Architecture: amd64"
    echo "Provides: plakette"
    echo "Conflicts: plakette"
    echo "Replaces: plakette"
    # Eine eigene Adresse statt der von GitHub; eine echte Kontaktadresse für Pakete steht noch aus
    echo "Maintainer: ICT Baden GmbH <noreply@ict-baden.de>"
    echo "Installed-Size: $size"
    # Avalonia (X11) lädt libX11, libXrandr, libXi, libXcursor, libXext, libXfixes, libICE und libSM; SkiaSharp fontconfig;
    # .NET ICU. Drucken über eine System-Warteschlange braucht die CUPS-Befehle lp/lpstat (Netzwerk und Datei nicht).
    echo "Depends: libc6 (>= $glibc), libstdc++6, libgcc-s1 | libgcc1, libx11-6, libxrandr2, libxi6, libxcursor1, libxext6, libxfixes3, libice6, libsm6, libfontconfig1, libssl3 | libssl3t64, libicu78 | libicu76 | libicu74 | libicu72 | libicu71 | libicu70 | libicu67 | libicu66"
    echo "Recommends: cups-client"
    echo "Section: utils"
    echo "Priority: optional"
    echo "Homepage: https://github.com/ict-baden/plakette"
    echo "Description: Design and print labels on label printers"
    echo " Designs labels with text, barcodes, lines, shapes and images and prints them"
    echo " in the printer's language (ZPL, EPL2, CPCL, TSPL, DPL, SBPL, cab JScript, Brother QL raster, Brother P-touch raster)"
    echo " through a CUPS raw queue, over the network (TCP 9100) or to a file."
} > "$deb/DEBIAN/control"
find "$deb" -type d -exec chmod 755 {} +
debname=plakette_amd64.deb
[ -n "$suffix" ] && debname="plakette_${version}_amd64.deb"
dpkg-deb --root-owner-group -Zxz --build "$deb" "$out/$debname" >/dev/null
echo "Gebaut: $out/$debname"
