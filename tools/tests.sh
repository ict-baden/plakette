#!/bin/bash
# SPDX-License-Identifier: MIT
# Alle Tests, je Ziel in mehreren Prozessen nebeneinander – lokal und in der CI derselbe Weg:
#   tools/tests.sh [-j <anzahl>] [-o <ordner>] [--ohne-ui] [<ziel>...]
#   -j         so viele Teile laufen zugleich (Vorgabe: ein Viertel der Prozessorkerne, 2 bis 6)
#   -o         Ergebnisordner (Vorgabe: TestResults); je Ziel und Teil ein eigener Unterordner
#   --ohne-ui  ohne die Oberflächentests (macOS-Runner)
#   <ziel>     net10.0-windows10.0.19041.0, net10.0 (Vorgabe: unter Windows beide nacheinander, sonst net10.0)
# Vorher bauen: dotnet build Plakette.sln -c Release (unter Windows in Git Bash aufrufen).
#
# Teile: „kern“ (alles außer Plakette.Tests.Ui) und ui1 bis ui5. Alle Oberflächentests eines Prozesses teilen sich einen
# UI-Thread; aufgeteilt laufen sie nebeneinander. Die Klassen verteilt das Skript selbst aus der Testliste, neue Klassen
# kommen also von allein dazu. Am Ende vergleicht es die gelaufenen Tests mit der Liste (dotnet test --list-tests) und
# bricht ab, wenn einer fehlt oder doppelt lief. Exitcode 0 nur, wenn alles gelaufen und grün ist.
set -euo pipefail
cd "$(dirname "$0")/.."
UI=Plakette.Tests.Ui.
UI_TEILE=5
# Darüber warnt das Skript: Ein GitHub-Runner hat 16 GB, und es laufen mehrere Teile zugleich
WARNUNG_MB=6000

kerne=$( (nproc || sysctl -n hw.ncpu) 2>/dev/null || echo 4)
zugleich=$((kerne / 4))
[ "$zugleich" -ge 2 ] || zugleich=2
[ "$zugleich" -le 6 ] || zugleich=6
out=TestResults
ohne_ui=0
ziele=()
while [ $# -gt 0 ]; do
    case "$1" in
        -j) zugleich=${2:?-j braucht eine Anzahl}; shift 2 ;;
        -o) out=${2:?-o braucht einen Ordner}; shift 2 ;;
        --ohne-ui) ohne_ui=1; shift ;;
        -*) echo "Unbekannte Angabe: $1" >&2; exit 2 ;;
        *) ziele+=("$1"); shift ;;
    esac
done
case "$zugleich" in ''|*[!0-9]*|0) echo "-j braucht eine Anzahl ab 1" >&2; exit 2 ;; esac
if [ ${#ziele[@]} -eq 0 ]; then
    case "$(uname -s)" in
        MINGW*|MSYS*|CYGWIN*) ziele=(net10.0-windows10.0.19041.0 net10.0) ;;
        *) ziele=(net10.0) ;;
    esac
fi
trap 'kill $(jobs -p) 2>/dev/null; exit 130' INT TERM

fehler() { echo "FEHLER: $*" >&2; [ -z "${GITHUB_ACTIONS:-}" ] || echo "::error::$*"; }
warnung() { echo "WARNUNG: $*" >&2; [ -z "${GITHUB_ACTIONS:-}" ] || echo "::warning::$*"; }
# Voller Pfad, unter Windows mit Laufwerk (der Testprozess kennt die Pfade von Git Bash nicht)
voll() { (cd "$1" && { pwd -W 2>/dev/null || pwd; }); }
# Freier Arbeitsspeicher in MB (Linux und Git Bash; macOS hat kein /proc)
frei() { [ ! -r /proc/meminfo ] || awk '/^MemAvailable:/ { a = $2 } /^MemFree:/ { f = $2 } END { printf ", frei %d MB", (a ? a : f) / 1024 }' /proc/meminfo; }

# Ein Teil in einem eigenen Prozess: teil <dll> <ordner> <name> <filter>
teil() {
    local dll=$1 ordner=$2/$3 name=$3 filter=$4 beginn=$SECONDS code=0 zahlen spitze
    mkdir -p "$ordner"
    # Endet 8 min lang kein Test, bricht der Teil ab und nennt die laufenden. Nicht kürzer: Während ScreenshotTests alle
    # Seiten zeichnet, wartet jeder andere Oberflächentest des Teils, auf einem ausgelasteten Rechner über 4 min
    PLAKETTE_TEST_MEMORY="$(voll "$ordner")/speicher.txt" dotnet test "$dll" --nologo --filter "$filter" \
        --blame-hang-timeout 8m --blame-hang-dump-type none \
        --logger "console;verbosity=minimal" --logger "trx;LogFileName=$name.trx" --results-directory "$ordner" \
        > "$ordner/$name.log" 2>&1 || code=$?
    zahlen=$(sed -n 's/.*<Counters total="\([0-9]*\)" executed="\([0-9]*\)" passed="\([0-9]*\)".*/\1 \2 \3/p' "$ordner/$name.trx" 2>/dev/null || true)
    spitze=$(cat "$ordner/speicher.txt" 2>/dev/null || echo 0)
    # shellcheck disable=SC2086 # drei Zahlen
    set -- ${zahlen:-0 0 0}
    echo "  $name: $1 Tests, $(($2 - $3)) rot, $(($1 - $2)) übersprungen, $((SECONDS - beginn)) s, höchstens $spitze MB$(frei)"
    [ "$spitze" -le "$WARNUNG_MB" ] || warnung "Testteil $name brauchte $spitze MB (mehr als $WARNUNG_MB MB)"
    if [ $code -ne 0 ]; then
        cat "$ordner/$name.log"
        fehler "Testteil $name: Exitcode $code"
        echo "$name" >> "$ordner/../rot.txt"
    fi
}

# Alle Teile eines Ziels: ziel <tfm>
ziel() {
    local tfm=$1 dll="tests/Plakette.Tests/bin/Release/$1/Plakette.Tests.dll" ordner="$out/$1" beginn=$SECONDS name filter
    [ -f "$dll" ] || { fehler "$dll fehlt – erst bauen: dotnet build Plakette.sln -c Release"; return 1; }
    rm -rf "${out:?}/$tfm"
    mkdir -p "$ordner"
    echo "== $tfm (höchstens $zugleich Teile zugleich)"

    # Testliste: je Zeile „Klasse.Methode“ ohne Werte. Theorien, deren Werte sich erst beim Lauf ergeben, stehen einmal
    # darin und laufen mehrfach – deshalb zählt am Ende je Methode „mindestens so oft wie in der Liste“.
    dotnet test "$dll" --nologo --list-tests > "$ordner/liste.log" 2>&1 || { cat "$ordner/liste.log"; fehler "Testliste von $tfm"; return 1; }
    tr -d '\r' < "$ordner/liste.log" | sed -n 's/^    \(Plakette\.Tests\.[^( ]*\).*/\1/p' > "$ordner/soll.txt"
    if [ $ohne_ui = 1 ]; then
        grep -v "^$UI" "$ordner/soll.txt" > "$ordner/soll.tmp" && mv "$ordner/soll.tmp" "$ordner/soll.txt"
    fi
    [ -s "$ordner/soll.txt" ] || { fehler "Keine Tests in $dll gefunden"; return 1; }

    # Klassen der Oberflächentests nach Größe auf die Teile verteilen: immer in den bis dahin kleinsten
    { echo "kern FullyQualifiedName!~$UI"
      grep "^$UI" "$ordner/soll.txt" | sed 's/\.[^.]*$//' | sort | uniq -c | sort -k1,1nr -k2 | awk -v teile=$UI_TEILE '
          { klein = 1; for (t = 2; t <= teile; t++) if (summe[t] + 0 < summe[klein] + 0) klein = t
            summe[klein] += $1; filter[klein] = filter[klein] (filter[klein] == "" ? "" : "|") "FullyQualifiedName~" $2 "." }
          END { for (t = 1; t <= teile; t++) if (filter[t] != "") print "ui" t, filter[t] }' || true
    } > "$ordner/teile.txt"

    while read -r name filter; do
        while [ "$(jobs -rp | wc -l)" -ge "$zugleich" ]; do sleep 1; done
        teil "$dll" "$ordner" "$name" "$filter" < /dev/null &
    done < "$ordner/teile.txt"
    wait

    # Gelaufen: „Klasse.Methode Teil“ aus den Ergebnisdateien
    while read -r name filter; do
        [ ! -f "$ordner/$name/$name.trx" ] || sed -n 's/.*<UnitTestResult [^>]*testName="\([^"( ]*\).*/\1/p' "$ordner/$name/$name.trx" | sed "s/\$/ $name/"
    done < "$ordner/teile.txt" > "$ordner/ist.txt"
    awk 'NR == FNR { soll[$1]++; next }
         { ist[$1]++; if (($1 in in_teil) && in_teil[$1] != $2) mehrfach[$1] = 1; in_teil[$1] = $2 }
         END { for (m in soll) if (ist[m] + 0 < soll[m]) print "nicht gelaufen: " m " (" ist[m] + 0 " von " soll[m] ")"
               for (m in ist) if (!(m in soll)) print "nicht in der Liste: " m
               for (m in mehrfach) print "in mehreren Teilen gelaufen: " m }' "$ordner/soll.txt" "$ordner/ist.txt" | sort > "$ordner/abweichung.txt"
    echo "  zusammen $(wc -l < "$ordner/ist.txt" | tr -d ' ') Tests in $((SECONDS - beginn)) s, $(wc -l < "$ordner/soll.txt" | tr -d ' ') in der Liste"
    if [ -s "$ordner/abweichung.txt" ]; then
        head -n 40 "$ordner/abweichung.txt"
        fehler "$tfm: $(wc -l < "$ordner/abweichung.txt" | tr -d ' ') Abweichungen zwischen Testliste und gelaufenen Tests"
        return 1
    fi
    [ ! -f "$ordner/rot.txt" ]
}

code=0
for tfm in "${ziele[@]}"; do ziel "$tfm" || code=1; done
[ $code -eq 0 ] && echo "Alle Tests gelaufen und grün" || fehler "Testlauf nicht in Ordnung"
exit $code
