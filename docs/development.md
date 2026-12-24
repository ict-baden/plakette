<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Development</sub>

# Development

Building and testing Plakette, how the code is organised, the golden files of the ZPL output, the language files, the images in this documentation, and the rules every change follows.

**Contents:** [Requirements](#requirements) · [Build](#build) · [Tests](#tests) · [Golden files](#golden-files) · [Architecture](#architecture) · [Languages](#languages) · [Screenshots](#screenshots) · [Demo and screenshot switches](#demo-and-screenshot-switches) · [Packages and CI](#packages-and-ci) · [Rules](#rules)

## Requirements

- **.NET 10 SDK.** `global.json` pins `10.0.100` with `rollForward: latestFeature`, so newer 10.0 feature bands work too.
- **Windows, Linux or macOS.** The app (`src/Plakette`, Avalonia) multi-targets `net10.0-windows10.0.19041.0` (with `Plakette.Platform.Windows`, minimum Windows 10 1809) and `net10.0` (with `Plakette.Platform.Linux` and `Plakette.Platform.MacOS`, chosen at run time). `EnableWindowsTargeting` lets the Windows target compile elsewhere too. The full test set runs on Windows; the `net10.0` tests run everywhere.
- **Python with Pillow** only to redraw the app icon and the logo (`tools/make-icon.py`).
- **Node.js and Google Chrome** only to render the README banner (`tools/banner`).

## Build

```powershell
dotnet build Plakette.sln -c Release
dotnet run --project src/Plakette -f net10.0-windows10.0.19041.0 -- --demo   # Windows
dotnet run --project src/Plakette -f net10.0 -- --demo                       # Linux, macOS
dotnet run --project src/Plakette -f net10.0 -- --help                       # command-line help
```

A build must finish with **no errors and no new warnings**. With a runtime identifier only the matching target is built, so publish commands need no `-f`:

```powershell
dotnet publish src/Plakette/Plakette.csproj -c Release -r win-x64 --self-contained true -o out/win-x64
dotnet publish src/Plakette/Plakette.csproj -c Release -r linux-x64 --self-contained true -o out/linux-x64
```

The version comes from `<Version>` in `src/Plakette/Plakette.csproj`. The publish output contains `THIRD-PARTY-NOTICES.txt` and `LICENSE.txt`; both are also embedded for the page *About*. Native debug symbols of SkiaSharp and HarfBuzzSharp are left out of the publish output.

## Tests

```bash
dotnet build Plakette.sln -c Release
tools/tests.sh                 # everything; on Windows in Git Bash, both target frameworks one after the other
tools/tests.sh net10.0         # one target framework (the default on Linux and macOS)
tools/tests.sh -j 3 -o out     # at most three parts at the same time, results into the folder out
```

The xUnit project `tests/Plakette.Tests` has about 7,000 test cases per target framework. `tools/tests.sh` runs them **in six processes side by side** – `kern` (everything outside `Plakette.Tests.Ui`) and `ui1` to `ui5` –, because all UI tests of a process share one UI thread; the CI runs the same script. It spreads the UI test classes over the parts itself, compares what ran with the test list (`dotnet test --list-tests`) and fails if a test is missing or ran twice, so no test drops out unnoticed. For every part it prints the number of tests, the time and the peak memory of the test process; results (`.trx`) and logs are in `TestResults/<target framework>/<part>/`. A part in which no test finishes for 8 minutes is stopped and names the tests that were running. For one area while you work, use a filter: `dotnet test tests/Plakette.Tests -c Release -f net10.0 --filter "FullyQualifiedName~Plakette.Tests.Zpl"`. A plain `dotnet test Plakette.sln -c Release` still works, it only takes much longer. `tests/Plakette.Import.Sample` is a small optional module that the tests load like a real import module (it is never shipped). Tests that need something the machine may not have **skip themselves** with a reason instead of failing – check the skipped count before you trust a green run:

| Attribute | Runs only … | Skipped … |
|---|---|---|
| `[WindowsFact]` | on Windows – file locks, Windows paths, the spooler, the golden file with graphic text | on Linux and macOS |
| `[NotWindowsFact]` | on Linux and macOS – the process tests of the CUPS runner (`cat`, `env`, `sleep` stand in for `lp` and `lpstat`), device paths such as `/dev/zero`, Windows network paths written on Linux and macOS | on Windows |
| `[LinuxFact]` | on Linux – `XDG_RUNTIME_DIR`, Unix permissions and owners | on Windows and macOS |
| `[TextRasterGoldenFact]`, `[TextRasterGoldenTheory]` | on Windows – pure comparisons with a printer language golden file whose raster image contains text (see [Golden files](#golden-files)) | on Linux and macOS |

The tests run in German (`tests/Plakette.Tests/TestCulture.cs` sets the culture and `PLAKETTE_LANGUAGE=de` for child processes); tests for other languages set their culture themselves. **No test talks to a real printer**: network printing runs against a local `TcpListener`, the spooler only against a queue name that does not exist, CUPS through a test command runner, and the UI tests use a fake platform or the demo queues of the screenshots.

The connection to a Setzerei is tested against a server that the tests bring along (`TestSupport/FakeSetzerei.cs`). The classes `*LiveTests` also run the same way against a real one, which is not available yet; without the variables they skip themselves:

| Variable | Value |
|---|---|
| `PLAKETTE_SETZEREI_URL` | address of a **test** server; the tests create and delete templates and print |
| `PLAKETTE_SETZEREI_ACCOUNTS` | file with the accounts: `{"accounts": {"<name>": {"password": "…"}}}` |
| `PLAKETTE_SETZEREI_CONTROL` | optional program that stops (`stop [seconds]`) and starts (`start`) the server and writes the data received by its simulated printers (`labels <word>`); needed for the tests with outages and for counting labels |

Tests that read files of the repository (source scans such as `LanguageCatalogTests`, the installer, `Program.cs`) find it by walking up from the test output to `Plakette.sln` (`McpTestHost.RepositoryRoot()`), never through `[CallerFilePath]`: the CI builds deterministically (`ContinuousIntegrationBuild`) and maps the source paths to `/_/`, where no source folder exists. `[CallerFilePath]` is only used to *write* golden files locally with `PLAKETTE_GOLDEN_UPDATE=1`; reference files are read from the copy next to the test DLL. Time limits are tested without depending on the speed of the machine – for example, an import time limit of zero is already expired (`MaliciousFileTests.Zeitlimit`), it does not race a timer. The CI runs the Windows tests elevated on Windows Server, where the token owner is the Administrators group; the live connection therefore checks the owner of its pipe against the user's SID itself (`LiveClient.IsOwnedByCurrentUser`) instead of using `PipeOptions.CurrentUserOnly`.

| Tests | Check |
|---|---|
| `Model/*`, `Format/*` | units and rounding, round trip of `.plakette` including unknown fields, version too new, normalising, tolerant reading; format version 2: migration of version 1 files (golden files), a document with every object, variable and function type, defaults left out, `$` fields at every level, the rules of `LabelValidator.Validate`, the schema file |
| `Data/*` | placeholder parser (brace escapes, errors), counters (step, negative, repeat, padding, overflow), dates with a fixed clock, validation of inputs |
| `Barcodes/*` | valid and invalid content of all 15 types; **round trip**: render the barcode, read it back with the zxing-cpp reader, compare the content |
| `Rendering/*` | layout, renderer, images (formats, damaged data, size limits), 1-bit conversion; arrangement of layers, groups, visibility, conditions, anchor points and relative positions, and “not shown in this version yet” |
| `Extensibility/*` | loading modules from the program folder, import with report, batch conversion, secret values |
| `Zpl/*` | golden files for every object, every rotation and every barcode type, jobs with and without counters, escapes, unit rounding, graphics instead of commands, limits |
| `Printing/*`, `Platform/*` | network transport against a local listener (timeouts, reset after sending, cancellation), file transport, print service, Windows queue list, CUPS argument and output logic |
| `Settings/*` | broken and locked files, atomic writes, normalising |
| `Cli/*` | `print` and `convert` end to end with `--var`, `--start`, targets, wrong arguments → exit code and message, Ctrl+C |
| `Designer/*`, `Print/*`, `Printers/*` | designer session (geometry, undo history and its memory limit, snapshots), number input, object checks, printer setup, test label |
| `Ui/*` | the Avalonia UI without a screen (`Avalonia.Headless`): start → new label → insert text → change a property → undo; printing to a file printer; every page opens; shortcuts; `--screenshots` runs |
| `Localization/*` | every language file family has the same keys and placeholders as English and no empty texts |

## Golden files

The ZPL tests compare the output with files in `tests/Plakette.Tests/Zpl/Golden/*.zpl` (UTF-8 without byte order mark, line end LF – enforced by `.gitattributes`). The ZPL writer is deterministic, so any difference is a real change.

When a change of the output is **intended**, regenerate the files and review every difference:

```powershell
$env:PLAKETTE_GOLDEN_UPDATE = "1"
dotnet test tests/Plakette.Tests -c Release --filter "FullyQualifiedName~Zpl"
Remove-Item Env:PLAKETTE_GOLDEN_UPDATE
git diff tests/Plakette.Tests/Zpl/Golden
```

With `PLAKETTE_GOLDEN_UPDATE=1` the tests write the files into the source folder instead of comparing. A missing golden file fails with a hint to create it this way. Graphics (graphic text, images) are rendered with SkiaSharp and the platform's glyph scaler, so `text_graphic.zpl` is checked on Windows only, and a SkiaSharp update can require regenerating the files – see [Limitations › ZPL output](limitations.md#zpl-output).

The other printer languages compare with readable dumps in `tests/Plakette.Tests/Printing/Languages/Golden/*.golden` (`LanguageGolden`: printable ASCII stays, every other byte is `\xNN`, line end LF). Most of them contain **text rendered into the raster image** (EPL2 `GW`, CPCL, TSPL `BITMAP`, DPL, SBPL, cab JScript, Brother QL and P-touch raster, ZPL in graphic mode). Plakette uses its embedded Inter font, but SkiaSharp rasterizes the glyphs with the scaler of the operating system – DirectWrite on Windows, FreeType on Linux, CoreText on macOS – and these set single dots at the glyph edges differently. The files were generated on Windows; on Linux and macOS single bits in the raster lines differ (with TSPL also the bounding box of the bitmap, with compressed raster such as PackBits even the lengths), so a tolerant comparison is not possible in a language-neutral way. The files are **never regenerated on Linux or macOS**. How the tests deal with it (`TestSupport/TextRasterGoldenFactAttribute.cs`, class `TextRaster`):

- Pure golden comparisons (`Golden_File_*` of the writers, `ResolutionGoldenTests`, `LegacyWriterGoldenTests`, `PrinterLanguageTests.Golden_File_je_Sprache`) are `[TextRasterGoldenTheory]`: bit-exact on Windows, skipped with a reason on Linux and macOS.
- Tests that check more than the bytes (print paths, command line, forms, hotfolder, reprint, status queries) call `LanguageGolden.AssertMatchesTextRaster`: on every system the bytes must equal the writer's output for the same label on this system (the path changes nothing), on Windows they must also equal the golden file bit by bit.
- Independent readers and the import (`LegacyCrossCheckTests`, `BrotherPtGoldenReadTests`, `PrinterCodeRoundTripTests`) read `LanguageGolden.TextRasterReference`: the golden file on Windows (which must equal the writer's output), the writer's output of this system on Linux and macOS – compared with the preview of the same system, so the check that file and preview agree dot by dot runs everywhere.

Golden files without rendered text (for example the ZPL emulation profiles `c5_*` except DPL) are compared bit by bit on every system. When the output changes on purpose, regenerate on Windows.

The format tests compare in the same way with `tests/Plakette.Tests/Format/Golden/v2/*.plakette` (the result of reading the version 1 files in `Format/Golden/v1/` and of the complete test document) and `Format/Golden/v3/` (format version 3, written only for labels that bind cab JScript or Brother QL raster), and `LabelSchemaTests` compares `docs/schema/plakette-3.schema.json` with the schema generated from the model; `plakette-2.schema.json` stays frozen (checked by SHA-256 in `LabelSchemaTests.Schema_Version_2_bleibt_eingefroren`). After a change to the model, regenerate with `PLAKETTE_GOLDEN_UPDATE=1` and the filter `FullyQualifiedName~Format`. A change of a **default value** changes the meaning of existing files (defaults are not written) and needs a new format version with a migration in `FormatMigration`.

## Architecture

```mermaid
flowchart TB
    subgraph App["Plakette – app"]
        direction LR
        P["Program.cs<br>command line, window or screenshots"]
        CLI["Cli<br>print, convert, console"]
        UI["UI<br>pages, designer, theme"]
        P --> CLI
        P --> UI
    end
    subgraph Core["Plakette.Core – no UI, no system calls"]
        direction LR
        MOD["Model, Data, Format"]
        BAR["Barcodes, Rendering"]
        ZPL["Zpl"]
        PRN["Printing"]
        SET["Settings, Localization"]
    end
    subgraph Plat["Platform backends"]
        WIN["Windows<br>spooler RAW"]
        CUPS["Linux, macOS<br>CUPS lp/lpstat"]
    end
    CLI --> Core
    UI --> Core
    PRN --> Plat
```

| Project / folder | Content |
|---|---|
| `src/Plakette.Core/Model` | `LabelDocument` (file: labels, forms, assets), `LabelDefinition`, `LabelSetup`, `LabelPage`, `Layer`, the object types in `Items/`, `ItemTree`, `ItemGeometry`, `Units` (the one rounding mm → dots) |
| `src/Plakette.Core/Data` | `Variable` types, functions, databases, placeholder parser `Template`, `LabelDataEngine` (values and validation per label), `ConditionEvaluator`, the formula entry point `IFormulaEngine`, `IClock` |
| `src/Plakette.Core/Format` | `LabelFile` (`.plakette` reading and writing), `FormatMigration` (version 1 → 2), `DefaultValues`, `LabelValidator` (normalising and rules), `LabelSchema` |
| `src/Plakette.Core/Extensibility` | `ILabelImporter`, `ILabelExporter`, `ModuleCatalog` (optional modules `Plakette.Import.*.dll`, `Plakette.Export.*.dll`), `LabelImport` (open, batch conversion), secret values |
| `src/Plakette.Core/Barcodes` | `BarcodeEncoder` (zxing-cpp), `BarcodeRules` (checks per type, GS1) |
| `src/Plakette.Core/Rendering` | `LabelArrangement` (layers, groups, anchor, relative position), `LabelLayout`, `LabelRenderer`, text blocks, embedded Inter fonts, `MonochromeImage`; `Support/` lists what the preview and printing already handle (`RenderSupport`, `PrintSupport`) |
| `src/Plakette.Core/Zpl` | `ZplWriter`, `ZplException` |
| `src/Plakette.Core/Printing` | `PrintService`, `NetworkTransport`, `FileTransport`, `PrinterDefinition`, `PrintJob` |
| `src/Plakette.Core/Platform` | `IPlatform`, `IPrinterProvider`, `PlakettePlatform`, `UnsupportedPlatform` – see [Platform architecture](architecture-platforms.md) |
| `src/Plakette.Core/Settings`, `Localization`, `Resources` | `SettingsStore`, `SettingsFile`, `AtomicFile`, `AppPaths`; `UiLanguage`; the language files |
| `src/Plakette.Platform.Windows` | queue list and RAW printing through the spooler |
| `src/Plakette.Platform.Linux`, `.MacOS` | CUPS, see [CUPS on Linux and macOS](platform-linux.md) |
| `src/Plakette` | `Program.cs` (entry: command line, window or headless screenshots), `App.axaml`, `AppState` (document, settings, printers, messages), `UI/` (`MainWindow`, `Pages/`, `Designer/`, `Print/`, `Printers/`, `Theme/`, `Screenshots`), `Cli/` (`CommandLine`, `LabelCommand`, `ConsoleSession`), `Demo/`, `Services/` |
| `tests/Plakette.Tests` | xUnit tests, see above |
| `tools/make-icon.py` | draws `src/Plakette/Assets/plakette.png` and `plakette.ico` (Pillow) and writes the same motif as `docs/assets/logo.svg` |
| `tools/tests.sh` | runs all tests in several processes and checks that none is missing, see [Tests](#tests) |
| `tools/banner` | `make-assets.ps1` renders the documentation screenshots and the README banner `docs/assets/banner.png` (`banner.html` through Chrome with `playwright-core`) |

Core dependencies: `SkiaSharp` 3.119.4 and `ZXingCpp` 0.5.3; the app uses Avalonia 12.2.2. Licence texts of all third-party components are in [`THIRD-PARTY-NOTICES.txt`](../THIRD-PARTY-NOTICES.txt) – update it together with a package. For PDFium, take the licence texts of appendix 3 from the folder `licenses` of the release `chromium/<build>` of [pdfium-binaries](https://github.com/bblanchon/pdfium-binaries/releases) – the NuGet packages do not contain them, and the components change –, and check which macOS version `libpdfium.dylib` requires (`packaging/check-natives.sh` compares it with `LSMinimumSystemVersion`). `PackageVersionTests` keeps the PDFium version and the macOS minimum the same everywhere. Code comments, log and trace messages and some identifiers are in German; user-facing text is in the language files.

## Languages

No user-visible text is hard-coded. The texts live in `src/Plakette.Core/Resources/`, one **family** of `.resx` files per area, each in English (no language suffix, also the fallback) and in `.de`, `.es`, `.fr` and `.zh-Hans`:

| Family | Area | Key prefixes |
|---|---|---|
| `Strings` | window, general texts, core messages | `App_`, `Core_`, `Data_`, `Language_` |
| `DesignerStrings` | designer, barcode and render messages | `Designer_`, `Barcode_`, `Render_` |
| `PrintStrings` | page *Print*, ZPL writer, print service | `Print_Page_`, `Print_Zpl_`, `Print_Service_` |
| `PrinterStrings` | page *Printers*, platforms, transports | `Printers_`, `Transport_`, `Spooler_`, `Cups_` |
| `PageStrings` | pages *Start*, *Settings*, *About* | `Page_` |
| `CliStrings` | command line | `Cli_` |

- The build generates a class per family (`Plakette.Core.Resources.DesignerStrings` …); XAML uses `{x:Static l:DesignerStrings.Key}`.
- Texts with values use numbered placeholders (`string.Format(…)`), never glued pieces.
- Every new text goes into **all five** files of its family. Spanish, French and Chinese are machine-translated and not yet reviewed; an uncertain translation gets the English text and the marker `TODO-übersetzen`.
- Technical terms are translated the same way everywhere: [`docs/glossary.csv`](glossary.csv) lists them for every language. A term missing there: keep the wording already used in the language files, and add it to the glossary.
- `LocalizationTests` checks every family: the same keys and placeholders as English, no empty texts.
- `UiLanguage.Apply` sets the culture at the start of `Main`: `PLAKETTE_LANGUAGE`, then the setting `Language`, then the system language; anything without its own files falls back to English. Settings and `PLAKETTE_LANGUAGE` also accept locale spellings (`de-DE`, `de_DE.UTF-8`). If .NET reports the invariant culture as system language (locale `C`, no culture data), `LC_ALL`, `LC_MESSAGES`, `LANG` and `LANGUAGE` decide. Without culture data (`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`) a non-English language gets a culture with only its name (texts translated, number and date formats neutral); English is the invariant culture with the English texts.
- Command-line keywords have a German and an English name, both accepted in every language.

## Screenshots

The images in `docs/assets/screenshots` are made with the app itself, without a screen (Avalonia.Headless with Skia). `tools/banner/make-assets.ps1` does everything in one go – builds the app, renders the pages, copies them under their documentation names and renders the README banner (once: `npm install` in `tools/banner`):

```powershell
cd tools\banner; npm install; .\make-assets.ps1
```

By hand, the switch is:

```powershell
$env:PLAKETTE_LANGUAGE = "en"
$env:DOTNET_SYSTEM_GLOBALIZATION_INVARIANT = "1"   # number format 1.0 instead of the regional one
dotnet run --project src/Plakette -c Release -f net10.0-windows10.0.19041.0 -- --screenshots <temp folder> --theme both
```

The switch renders every page of the demo with the window at 1100 × 740 points and 1.5× scale (1650 × 1110 pixels), light and dark, with a fixed accent colour (the Windows default blue) and without Mica. The files are named after the German page slugs (`start`, `designer`, `formulare`, `drucken`, `drucker`, `einstellungen`, `info`, suffix `-hell`/`-dunkel`); the documentation uses `start`, `designer`, `print`, `printers` and `settings` with `-light`/`-dark`. The page *Printers* shows invented demo printers and queues (no local path, no user name); a date on the label shows the day the images were made. After the pages the switch also renders the surfaces of the printer experience: `start-ptouch`, `start-industrie` (*New label* after choosing a kind of printer), `designer-ptouch`, `designer-ql` (the medium around the label), `designer-ptouch-band` (the panel of the chip, in its own small window, since panels are not part of a window image), `drucker-ptouch`, `drucker-hinzufuegen` (*Add printer* with the hint after adding) and `unterstuetzte-drucker` (the overview window, 900 × 720 points); the documentation uses `new-label-ptouch` and `designer-ptouch` from them. Then come the symbols: `designer-symbole` (a label with symbols, one white on a black area, and a symbol selected), `symbole` (the symbol library with the category *Electrical and IT*, 900 × 640 points) and `symbole-suche` (a search with *White on black area*); the documentation uses `symbol-library` from `symbole`, `designer-symbols` from `designer-symbole` and `supported-printers` from `unterstuetzte-drucker`. The label and the printers of the demo come back afterwards; nothing is printed or saved. Then comes `pdf-einpassen` (the dialog *Label size* with the sample shipping label on an A4 page, 900 × 640 points; the documentation uses `fit-pdf`). Then come `einstellungen-suche` (the settings search with a hit) and `einstellungen-ki-auslagern` (*Hand it to your AI*, found through the search). Last come the test labels, once, without a theme: `testetikett-<size>.png` for every size of the selection (all P-touch tapes, Brother QL 17 × 54, 29 × 90, 62 mm continuous, 62 × 29 and 62 × 100 mm, every label size from 25 × 25 mm to 102 × 152 mm and A6, the receipt rolls of 58 and 80 mm, A4 and Letter), rendered as printed – in the dot pitch of the printer language, one bit with a fixed threshold – and enlarged in whole pixels, each also as a template `testetikett-<size>.plakette`, plus `testetikett-100x50-neutral.png` (promotion switched off); `make-assets.ps1` copies pictures and templates to `docs/assets/test-labels`.

## Demo and screenshot switches

```text
Plakette.exe --demo
Plakette.exe --screenshots <folder> [--theme light|dark|both]
```

- `--demo` – the window with the demo label (a 100 × 50 mm sample label in the style of the test label – ICT Baden logo, headline, short text, QR code to the Plakette page, footer – with a prompt, a counter, a date and an EAN-13) and one demo printer of the kind *File*, which writes into a new temporary folder removed when Plakette quits (only for your user on Linux and macOS). Settings are not saved.
- `--screenshots` – see above. Errors end with exit code 3 and are printed to the console, so an incomplete image set never goes unnoticed.

## Packages and CI

The packages are built by the GitHub workflow `.github/workflows/build.yml` (same structure as Lupe). Pushes and pull requests run only the Linux build and tests; the full build – Windows, macOS, arm64, all packages, smoke tests, SBOM and releases – runs nightly when `main` has changed, for tags `v*`, by hand, with `[voll]` in the commit message, or for pull requests with the label `voll-bauen` or with changes to the installer, the packaging, the workflows, the Windows/macOS platform code (`Program.cs`, `app.manifest`, `Interop/`), project files, `global.json`, `Directory.Build.props` or `THIRD-PARTY-NOTICES.txt` (`FULL_PATHS` in the job *gate*). Actions are pinned to a commit with the version as a comment (`uses: owner/action@<commit> # v1.2.3`); the job *version* fails if one names only a tag. Builds from `main` replace the rolling release *latest* (fixed file names); a tag publishes a release with the version in the file names.

**Before a tag:** turn *Unreleased* in `CHANGELOG.md` into `## [x.y.z] – date` (an empty *Unreleased* stays above it) – the job *version* renders the release notes from that section and fails without it – and render the notes once locally: `GITHUB_REPOSITORY=ict-baden/plakette GITHUB_SHA=x pwsh .github/scripts/release-notes.ps1 -Tag vx.y.z -Version x.y.z -Suffix -x.y.z`. A pre-release tag (`v1.0.0-rc1`) without its own section uses the section of 1.0.0 or *Unreleased*. Set `<Version>` in `src/Plakette/Plakette.csproj` to the version beforehand (the MSI takes it from there; the download tables use `<version>` and need no change).

| Package | Built by |
|---|---|
| MSI (WiX 5) | `installer/Plakette.Installer.wixproj` and `installer/Package.wxs` from a self-contained `win-x64` publish |
| `Plakette.exe`, framework-dependent ZIP | `dotnet publish -p:PublishSingleFile=true` in the workflow |
| `.deb` (x64), `tar.gz` (x64, arm64) | `packaging/linux/package.sh` (menu entry `plakette.desktop`, MIME type `plakette-mime.xml`, `install.sh`) |
| `Plakette.app` as ZIP (arm64, x64) | `packaging/macos/package.sh` (`Info.plist` with the document type `.plakette`) |
| SBOM (CycloneDX) | `packaging/sbom.py` |

The packages ship a zxing-cpp built by `packaging/zxing/build.sh` instead of the one from the NuGet package (that one needs a newer glibc and macOS and, on Windows, the VC++ runtime); `-p:PlaketteZXingDir=<folder>` selects it when publishing. Without it – in development and tests – the library from the NuGet package is used. `packaging/limits.env` sets the oldest supported systems that `packaging/check-natives.sh` checks for every native file, and `packaging/check-notices.py` checks that `THIRD-PARTY-NOTICES.txt` covers every bundled component. `packaging/smoke.sh` tests a finished package without printing: `--version` and `convert` of the test label `packaging/smoke.plakette` to a ZPL file.

Building the MSI locally (Windows; restores the WiX SDK from NuGet):

```powershell
dotnet publish src/Plakette/Plakette.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
dotnet build installer/Plakette.Installer.wixproj -c Release
```

Without `-p:ProductVersion=…` the MSI takes `<Version>` from `src/Plakette/Plakette.csproj`. The MSI is not part of `Plakette.sln`, so `dotnet build Plakette.sln` needs no publish. The `.deb`, `tar.gz` and `.app` need Linux or macOS tools (`dpkg-deb`, `sips`, `codesign` …) and are built in CI.

## Rules

The rules for every change – also in [CONTRIBUTING.md](../CONTRIBUTING.md):

- **Done** means: `dotnet build Plakette.sln -c Release` with no errors and no new warnings, `tools/tests.sh` green, the `net10.0` target compiles.
- No hard-coded user-visible text; new texts in all five languages (see [Languages](#languages)).
- Every `.cs` file starts with `// SPDX-License-Identifier: MIT`, every `.axaml` file with `<!-- SPDX-License-Identifier: MIT -->`; scripts carry the SPDX comment of their language.
- Public types and methods have a `<summary>` (in German, like the code comments).
- No `TODO` without an entry in [`docs/limitations.md`](limitations.md).
- The documentation follows the program: `DocumentationTests` fails when a setting is missing in `settings.md`, an MSI property in `installation.md`, a documented option in `--help` or a kind of network connection in `data-and-privacy.md`. `SampleTests` keeps the sample labels free of findings of the label check, also with the longest inputs.
- Commit messages in German; `CHANGELOG.md` and the documentation in English, changes under *Unreleased*.
- New third-party libraries only with a permissive licence (MIT, BSD, Apache-2.0, ISC) and an entry in `THIRD-PARTY-NOTICES.txt`.
- Tests that need something that may be missing skip themselves (`TestSupport/*FactAttribute`); no test may reach a real printer.
- **Clean room:** Plakette is written from its own specification and the public documentation of the manufacturers (programming manuals of the printer languages, data sheets) and open specifications (MCP) only. No code, resources, texts, icons or images from other label software or its installations; trademarks of other manufacturers only descriptively, never in the product name.

---

<p align="center"><sub>
<a href="installation.md">Installation</a> · <a href="usage.md">Using the app</a> · <a href="command-line.md">Command line</a> · <a href="settings.md">Settings</a> · <a href="file-format.md">File format</a> · <a href="zpl-output.md">ZPL output</a> · <a href="how-it-works.md">How it works</a> · <a href="data-and-privacy.md">Data &amp; privacy</a> · <a href="limitations.md">Limitations</a> · <b>Development</b><br>
<a href="architecture-platforms.md">Platform architecture</a> · <a href="platform-linux.md">CUPS on Linux and macOS</a> · <a href="../README.md">← Back to Plakette</a>
</sub></p>
