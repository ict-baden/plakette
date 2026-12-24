# SPDX-License-Identifier: MIT
<#
.SYNOPSIS
    Erzeugt die Bilder der Doku neu: Screenshots der echten App und das README-Banner.

.DESCRIPTION
    1. Baut Plakette (Release) und rendert mit "Plakette.exe --screenshots" jede Seite hell und dunkel auf Englisch
       (Demo-Etikett und Demo-Drucker, ohne sichtbaren Desktop, nichts wird gedruckt oder gespeichert). Die Dateien der
       App heißen nach den deutschen Seiten (designer-hell.png); hier werden sie auf die Namen der Doku abgebildet
       (designer-light.png) und nach docs/assets/screenshots kopiert; die Testetiketten je Format kommen als Bild und als
       Vorlage (.plakette) nach docs/assets/test-labels.
    2. Rendert banner.html mit Chrome über playwright-core (npm install in diesem Ordner) nach docs/assets/banner.png.
    Das Logo docs/assets/logo.svg kommt aus tools/make-icon.py.

.EXAMPLE
    cd tools\banner; npm install; .\make-assets.ps1
#>
$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$shots = Join-Path $repo 'docs\assets\screenshots'
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("plakette-assets-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force $shots, $tmp | Out-Null

# Seiten der App (Dateiname ohne -hell/-dunkel) -> Name in der Doku
$names = [ordered]@{
    'start' = 'start'; 'designer' = 'designer'; 'drucken' = 'print'; 'drucker' = 'printers'; 'einstellungen' = 'settings'
    'designer-ptouch' = 'designer-ptouch'; 'start-ptouch' = 'new-label-ptouch'; 'symbole' = 'symbol-library'
    'unterstuetzte-drucker' = 'supported-printers'; 'designer-symbole' = 'designer-symbols'
    'pdf-einpassen' = 'fit-pdf'
}

$saved = @{ PLAKETTE_LANGUAGE = $env:PLAKETTE_LANGUAGE; DOTNET_SYSTEM_GLOBALIZATION_INVARIANT = $env:DOTNET_SYSTEM_GLOBALIZATION_INVARIANT }
try {
    dotnet build (Join-Path $repo 'src\Plakette\Plakette.csproj') -c Release -f net10.0-windows10.0.19041.0 -nologo -v q
    if ($LASTEXITCODE -ne 0) { throw "Build fehlgeschlagen ($LASTEXITCODE)" }
    $exe = Join-Path $repo 'src\Plakette\bin\Release\net10.0-windows10.0.19041.0\Plakette.exe'

    # 1. Screenshots: englische Texte, Zahlen ohne Ländereinstellung (1.0 statt 1,0)
    $env:PLAKETTE_LANGUAGE = 'en'
    $env:DOTNET_SYSTEM_GLOBALIZATION_INVARIANT = '1'
    & $exe --screenshots $tmp --theme both | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Screenshots fehlgeschlagen ($LASTEXITCODE)" }
    foreach ($page in $names.Keys) {
        foreach ($theme in @(@('hell', 'light'), @('dunkel', 'dark'))) {
            $file = Join-Path $tmp "$page-$($theme[0]).png"
            if (-not (Test-Path $file)) { throw "Screenshot fehlt: $page-$($theme[0]).png" }
            Copy-Item $file (Join-Path $shots "$($names[$page])-$($theme[1]).png") -Force
        }
    }
    # Das Testetikett je Format (ohne Farbschema): testetikett-50x25.png -> docs/assets/test-labels/50x25.png
    $labels = Join-Path $repo 'docs/assets/test-labels'
    New-Item -ItemType Directory -Force $labels | Out-Null
    $found = Get-ChildItem $tmp -Filter 'testetikett-*.png'
    if ($found.Count -eq 0) { throw 'Testetiketten fehlen' }
    foreach ($file in $found) { Copy-Item $file.FullName (Join-Path $labels ($file.Name -replace '^testetikett-', '')) -Force }
    # Dazu je Format die Vorlage (testetikett-50x25.plakette -> docs/assets/test-labels/50x25.plakette)
    foreach ($file in Get-ChildItem $tmp -Filter 'testetikett-*.plakette') { Copy-Item $file.FullName (Join-Path $labels ($file.Name -replace '^testetikett-', '')) -Force }

    # 2. Banner (nutzt designer-light.png aus Schritt 1)
    node (Join-Path $PSScriptRoot 'banner.js')
    if ($LASTEXITCODE -ne 0) { throw "Banner fehlgeschlagen ($LASTEXITCODE)" }
}
finally {
    foreach ($name in $saved.Keys) {
        if ($null -eq $saved[$name]) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue }
        else { Set-Item "Env:$name" -Value $saved[$name] }
    }
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
