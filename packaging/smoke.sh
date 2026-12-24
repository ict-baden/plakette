#!/bin/sh
# SPDX-License-Identifier: MIT
# Rauchtest eines fertigen Pakets, ohne zu drucken: „--version“, „umwandeln“ des kleinen Testetiketts smoke.plakette
# (neben diesem Skript) in eine ZPL-Datei in einem eigenen Temp-Ordner, ein Verweis mit angehängtem Befehl, der abgelehnt
# werden muss, und der MCP-Handshake von „mcp“ (0.3).
#   smoke.sh <plakette-programm> [<erwartete-version>]
# Das Etikett hat eine Grafikschrift (geht als ^GFA, gezeichnet mit SkiaSharp), einen Code 128 und einen QR-Code
# (kodiert mit zxing-cpp). Der Test schlägt also auch fehl, wenn eine native Bibliothek auf dem System nicht lädt
# (Exitcode 3) oder ein Paket eine Abhängigkeit vergisst. Läuft auch in schlanken Containern (nur sh) und unter
# Windows in Git Bash (Pfade wandelt MSYS für Plakette.exe um).
set -eu
plakette=$1
expected=${2:-}
here=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
fail() { echo "Rauchtest fehlgeschlagen: $*" >&2; exit 1; }

code=0
version=$("$plakette" --version) || code=$?
[ "$code" -eq 0 ] || fail "--version endet mit Exitcode $code: $version"
case "$version" in
    *"Plakette "[0-9]*) ;;
    *) fail "--version meldet keine Plakette-Version: $version" ;;
esac
if [ -n "$expected" ]; then
    case "$version" in
        *"Plakette $expected "*) ;;
        *) fail "--version meldet nicht $expected: $version" ;;
    esac
fi

zpl="$work/smoke.zpl"
code=0
message=$("$plakette" umwandeln "$here/smoke.plakette" "$zpl" 2>&1) || code=$?
[ "$code" -eq 0 ] || fail "umwandeln endet mit Exitcode $code: $message"
[ -s "$zpl" ] || fail "umwandeln hat keine ZPL-Datei geschrieben: $message"
[ "$(head -c 3 "$zpl")" = "^XA" ] || fail "die ZPL-Datei beginnt nicht mit ^XA: $(head -c 40 "$zpl")"
[ "$(tail -n 1 "$zpl" | tr -d '\r')" = "^XZ" ] || fail "die ZPL-Datei endet nicht mit ^XZ"
for command in '^GFA' '^BC' '^BQ' '^FDPLAKETTE-0001^FS'; do
    grep -qF "$command" "$zpl" || fail "$command fehlt in der ZPL-Datei"
done
# Verweise der Setzerei: Kommt hinter dem Verweis noch etwas, führt Plakette nichts davon aus und öffnet kein Fenster
for link in "--link" "plakette:open?server=https%3A%2F%2Fa.example&file=1"; do
    code=0
    message=$("$plakette" "$link" "plakette:open?server=https%3A%2F%2Fa.example&file=1" umwandeln "$here/smoke.plakette" "$work/link.zpl" 2>&1) || code=$?
    [ "$code" -eq 3 ] || fail "ein Verweis mit weiteren Angaben endet mit Exitcode $code statt 3: $message"
    [ ! -e "$work/link.zpl" ] || fail "ein Verweis mit weiteren Angaben hat einen Befehl ausgeführt"
done
# Spezifikation 0.3 §7 C13 Nr. 3a: MCP-Handshake über stdio mit dem gebauten Programm – initialize (2025-11-25), dann
# tools/list; auf stdout steht ausschließlich JSON-RPC, nach dem Schließen von stdin endet der Server mit Exitcode 0.
# stdin bleibt offen, bis die Antworten da sind (Anfragen, die beim Ende von stdin noch offen sind, beantwortet der Server
# nicht mehr). Das Aktivitätsprotokoll geht in den Temp-Ordner; unter Linux und macOS liegen auch Einstellungen und Daten
# dort (HOME/XDG), unter Windows liest der Server die Einstellungen des Benutzers nur.
mcp_out="$work/mcp.jsonl"
mcp_home="$work/home"
mkdir -p "$mcp_home"
chmod 700 "$mcp_home"
wait_lines() {
    i=0
    while [ "$(wc -l < "$mcp_out" | tr -d ' ')" -lt "$1" ]; do
        i=$((i + 1))
        [ "$i" -le 300 ] || return 0
        sleep 0.1
    done
}
: > "$mcp_out"
code=0
{
    printf '%s\n' '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"smoke","version":"1"}}}'
    wait_lines 1
    printf '%s\n' '{"jsonrpc":"2.0","method":"notifications/initialized"}' '{"jsonrpc":"2.0","id":2,"method":"tools/list"}'
    wait_lines 2
} | HOME="$mcp_home" XDG_CONFIG_HOME="$mcp_home/config" XDG_DATA_HOME="$mcp_home/data" XDG_STATE_HOME="$mcp_home/state" \
    XDG_RUNTIME_DIR="$mcp_home" PLAKETTE_MCP_LOG_FOLDER="$work" "$plakette" mcp > "$mcp_out" 2> "$work/mcp.err" || code=$?
[ "$code" -eq 0 ] || fail "mcp endet mit Exitcode $code: $(head -c 400 "$work/mcp.err")"
[ "$(wc -l < "$mcp_out" | tr -d ' ')" -eq 2 ] || fail "mcp hat nicht genau zwei Antworten geschrieben: $(head -c 400 "$mcp_out")"
if grep -v '^{.*"jsonrpc":"2.0".*}$' "$mcp_out" | grep -q .; then fail "auf stdout von mcp steht etwas anderes als JSON-RPC: $(head -c 400 "$mcp_out")"; fi
head -n 1 "$mcp_out" | grep -q '"id":1' || fail "keine Antwort auf initialize: $(head -c 400 "$mcp_out")"
head -n 1 "$mcp_out" | grep -q '"serverInfo"' || fail "initialize ohne serverInfo: $(head -c 400 "$mcp_out")"
if [ -n "$expected" ]; then
    head -n 1 "$mcp_out" | grep -qF "\"version\":\"$expected" || fail "serverInfo meldet nicht $expected: $(head -c 400 "$mcp_out")"
fi
for tool in plakette_status label_new label_edit label_check label_preview label_save live_status; do
    tail -n 1 "$mcp_out" | grep -qF "\"name\":\"$tool\"" || fail "tools/list nennt $tool nicht"
done
# Der MCP-Server legt im Ordner der Live-Verbindung (ki) nichts ab; was die App dort anlegt, räumt sie beim Beenden weg.
# Lage wie LiveLocation.For: Linux $XDG_RUNTIME_DIR/plakette/ki bzw. $XDG_STATE_HOME/plakette/ki, macOS im Datenordner
# (~/Library/Application Support/Plakette/ki). Unter Windows liegt der Ordner in einem bekannten Ordner des Systems
# (%LocalAppData%), den HOME nicht umlenkt – dort entfällt die Prüfung.
case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*) ki_note=", ki-Prüfung nur unter Linux/macOS" ;;
    *)
        ki_note=""
        for ki in "$mcp_home/plakette/ki" "$mcp_home/state/plakette/ki" "$mcp_home/Library/Application Support/Plakette/ki"; do
            if [ -d "$ki" ] && [ -n "$(ls -A "$ki")" ]; then fail "nach dem Ende von mcp liegt noch etwas in $ki: $(ls -A "$ki")"; fi
        done
        ;;
esac
tools=$(tail -n 1 "$mcp_out" | grep -o '"inputSchema"' | wc -l | tr -d ' ')

echo "Rauchtest bestanden: $version, $(wc -c < "$zpl" | tr -d ' ') Bytes ZPL, MCP-Handshake mit $tools Werkzeugen$ki_note"
