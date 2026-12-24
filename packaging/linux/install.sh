#!/bin/sh
# SPDX-License-Identifier: MIT
# Plakette für den aktuellen Benutzer einrichten (ohne root): Programm nach ~/.local/opt/plakette,
# Befehl „plakette“ in ~/.local/bin, Eintrag im Anwendungsmenü und Dateizuordnung .plakette (MIME-Typ
# application/x-plakette+json) und Verweise plakette: der Setzerei. Entfernen: ./install.sh --remove (oder --entfernen).
# Meldungen englisch, deutsch bei deutscher Systemsprache.
set -e
src=$(cd "$(dirname "$0")" && pwd)
dest="${XDG_DATA_HOME:-$HOME/.local/share}"
opt="$HOME/.local/opt/plakette"
bin="$HOME/.local/bin"
case "${LC_ALL:-${LC_MESSAGES:-${LANG:-}}}" in
    de*) german=1 ;;
    *) german= ;;
esac

case "${1:-}" in
    ""|--remove|--entfernen) ;;
    *)
        if [ -n "$german" ]; then echo "Unbekannte Angabe „$1“. Aufruf: install.sh [--entfernen]" >&2
        else echo "Unknown argument \"$1\". Usage: install.sh [--remove]" >&2; fi
        exit 2 ;;
esac

# Menü- und MIME-Zwischenspeicher nachziehen, soweit die Werkzeuge da sind (sonst merkt es der Desktop beim nächsten Anmelden)
refresh() {
    if command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database "$dest/applications" >/dev/null 2>&1 || true; fi
    if command -v update-mime-database >/dev/null 2>&1; then update-mime-database "$dest/mime" >/dev/null 2>&1 || true; fi
}

if [ "${1:-}" = "--remove" ] || [ "${1:-}" = "--entfernen" ]; then
    rm -rf "$opt" "$bin/plakette" "$dest/applications/plakette.desktop" "$dest/applications/plakette-link.desktop" "$dest/icons/hicolor/256x256/apps/plakette.png" \
        "$dest/mime/packages/plakette.xml"
    refresh
    if [ -n "$german" ]; then
        echo "Plakette entfernt. Einstellungen und Etiketten bleiben (Einstellungen in ~/.config/plakette)."
    else
        echo "Plakette removed. Settings and labels stay (settings in ~/.config/plakette)."
    fi
    exit 0
fi

mkdir -p "$HOME/.local/opt" "$bin" "$dest/applications" "$dest/icons/hicolor/256x256/apps" "$dest/mime/packages"
if [ "$src" != "$opt" ]; then
    rm -rf "$opt"
    cp -R "$src" "$opt"
fi
chmod +x "$opt/Plakette" "$opt/install.sh"
ln -sf "$opt/Plakette" "$bin/plakette"
cp "$opt/plakette.png" "$dest/icons/hicolor/256x256/apps/plakette.png"
cp "$opt/plakette-mime.xml" "$dest/mime/packages/plakette.xml"
# Exec mit vollem Pfad (~/.local/bin steht nicht immer im PATH des Desktops), %f für Doppelklick und „Öffnen mit“
sed "s|^Exec=.*|Exec=\"$opt/Plakette\" %f|" "$opt/plakette.desktop" > "$dest/applications/plakette.desktop"
# Verweise „In Plakette öffnen“ der Setzerei
sed "s|^Exec=.*|Exec=\"$opt/Plakette\" --link %u|" "$opt/plakette-link.desktop" > "$dest/applications/plakette-link.desktop"
refresh
if [ -n "$german" ]; then
    echo "Plakette ist eingerichtet: im Anwendungsmenü, mit dem Befehl „plakette“ (liegt in $bin) und per Doppelklick auf .plakette-Dateien."
else
    echo "Plakette is set up: in the application menu, with the command \"plakette\" (in $bin) and by double-clicking .plakette files."
fi
