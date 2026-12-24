# Mitmachen / Contributing

Danke für Ihr Interesse! Thank you for your interest!

## Vor größeren Änderungen / Before larger changes

Bitte erst ein Issue anlegen und den Plan kurz beschreiben. So vermeiden wir doppelte Arbeit.
Please open an issue first and describe your plan.

## Pull Requests

- Ein Thema pro Pull Request, mit Tests.
- `dotnet build Plakette.sln -c Release` ohne Fehler und ohne neue Warnungen, `tools/tests.sh` (alle Tests, unter Windows in Git Bash) grün.
  Build without errors or new warnings, all tests green (`tools/tests.sh`, on Windows in Git Bash).
- Keine Texte fest im Code: neue Texte in alle fünf Sprachdateien (en, de, es, fr, zh-Hans), Fachbegriffe aus `docs/glossary.csv`.
  No hard-coded texts: new texts in all five language files, terms from `docs/glossary.csv`.
- Jede neue `.cs`-Datei beginnt mit `// SPDX-License-Identifier: MIT`, jede `.axaml` mit `<!-- SPDX-License-Identifier: MIT -->`.
  Every new source file starts with its SPDX licence header.
- Commit-Nachrichten auf Deutsch; `CHANGELOG.md` und die Doku auf Englisch (Abschnitt *Unreleased*).
  Commit messages in German; changelog and documentation in English.
- Kein Test darf einen echten Drucker ansprechen. / No test may reach a real printer.
- Keine neuen Abhängigkeiten ohne Rücksprache. Nur freizügige Lizenzen (MIT, BSD, Apache-2.0, ISC), keine GPL/AGPL.
- Keine Passwörter, internen Hostnamen oder Kundendaten in Code, Tests oder Screenshots.
- Clean Room: Code nur aus eigener Arbeit und öffentlicher Herstellerdokumentation der Druckersprachen (Programmierhandbücher, Datenblätter) sowie offenen Spezifikationen – kein Code, keine Texte, Symbole oder Bilder aus fremden Etikettenprogrammen; jede Angabe zu einer Druckersprache nennt ihre Quelle im Kommentar.
  Clean room: only your own work and the public manufacturer documentation of the printer languages (programming manuals, data sheets) and open specifications – no code, texts, icons or images from other label software; every statement about a printer language names its source in a comment.

## Developer Certificate of Origin (DCO)

Mit jedem Commit bestätigen Sie, dass Sie den Beitrag unter der Lizenz dieses Projekts (MIT) einbringen dürfen ([developercertificate.org](https://developercertificate.org/)). Dafür jeden Commit mit `-s` erstellen:

By contributing you certify the [DCO](https://developercertificate.org/). Sign off every commit:

```
git commit -s -m "Fehler beim Lesen leerer Dateien behoben"
```

Das fügt `Signed-off-by: Name <E-Mail>` hinzu.

Mehr zu Aufbau, Tests, Golden Files und Sprachdateien / more on structure, tests, golden files and languages: [docs/development.md](docs/development.md).
