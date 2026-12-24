<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Installation</sub>

# Installation

Which package to download, what it needs, what happens at the first start, and how to update or remove Plakette. Linux and macOS have their own sections at the end.

**Contents:** [Requirements](#requirements) · [Downloads](#downloads) · [Checking a download](#checking-a-download) · [Windows](#windows) · [First start](#first-start) · [Printers](#printers) · [Updates and uninstalling](#updates-and-uninstalling) · [Linux](#linux) · [macOS](#macos) · [Building from source](#building-from-source)

> [!TIP]
> Print a test label – page *Printers* › *Print test label* – before you rely on a new printer: it shows at once whether the label size, the resolution and the media settings match.

## Requirements

| Topic | Requirement |
|---|---|
| **Operating system** | 64-bit Windows 10 version 1809 (build 17763) or later, or Windows 11; Linux (x64 and arm64) with glibc 2.34 or later (Ubuntu 22.04, Debian 12 and newer) and a graphical session for the window; macOS 13 or later (Apple Silicon and Intel). The command line works without a window. |
| **.NET** | None for the MSI, `Plakette.exe`, the `.deb`, the `.tar.gz` and the macOS app – they carry the .NET 10 runtime. The ZIP for Windows needs the **.NET 10 Runtime**. |
| **Printer** | A label printer in one of its languages (ZPL, EPL2, CPCL, TSPL, DPL, SBPL, cab JScript, Brother QL raster, Brother P-touch raster – see [Supported printers](printers.md)), connected as a **system queue** (Windows print spooler, or CUPS on Linux and macOS), a **network printer** that accepts raw data over TCP (port 9100 unless you give another), or none at all – a **file** as target. No printer driver from the manufacturer is needed: Plakette sends the printer data unchanged (raw). Any other printer prints as raster through its system driver. |
| **CUPS** (Linux, macOS) | Only for system queues: the commands `lp` and `lpstat` and a running CUPS service. Network printers and files work without CUPS. See [CUPS on Linux and macOS](platform-linux.md). |
| **Language** | English, German, Spanish, French or Chinese (simplified): follows the display language of the system (English for any other language), switchable under *Settings › Language* or preset with `"Language": "de"` (`en`, `de`, `es`, `fr`, `zh-Hans`) in `einstellungen.json`. Spanish, French and Chinese are machine translations, not yet reviewed. |

## Downloads

Plakette is published on the repository page under [*Releases*](https://github.com/ict-baden/plakette/releases/latest); the current version is **Plakette 1.8.0**. Releases of a version carry the version in the file names (for example `Plakette-1.8.0-x64.msi`); `Plakette.exe` keeps its name, so scripts that call it keep working when you replace it, and [`releases/latest/download/Plakette.exe`](https://github.com/ict-baden/plakette/releases/latest/download/Plakette.exe) always delivers the current version. Builds from `main` are published in the pre-release [*latest*](https://github.com/ict-baden/plakette/releases/tag/latest) under the same names without the version (for example `Plakette-x64.msi` and `plakette_amd64.deb`). The `SHA256SUMS.txt` of the same release lets you verify a download (see [Checking a download](#checking-a-download)), and `Plakette-<version>-sbom.cdx.json` lists the bundled components (CycloneDX). What changed is in the [CHANGELOG](../CHANGELOG.md).

| File | System | Runtime | Use it for |
|---|---|---|---|
| `Plakette-<version>-x64.msi` | Windows x64 | included | Installing for all users of a PC, also through software distribution. |
| `Plakette.exe` | Windows x64 | included | Running without installation, e.g. from a user folder: a single file. |
| `Plakette-<version>-win-x64-framework.zip` | Windows x64 | **.NET 10 Runtime** | A small download where the runtime is already installed: unpack and start `Plakette.exe`. |
| `plakette_<version>_amd64.deb` | Debian, Ubuntu and derivatives (x64 only) | included | Installing with `sudo apt install ./<file>.deb`. |
| `Plakette-<version>-linux-x64.tar.gz`, `…-linux-arm64.tar.gz` | other Linux distributions, x64 or arm64 | included | Unpacking and running without a package manager; `install.sh` inside sets it up for your user. |
| `Plakette-<version>-macos-arm64.zip`, `…-macos-x64.zip` | macOS, Apple Silicon or Intel | included | `Plakette.app`, to move to *Applications*. |
| `Plakette-<version>-policies.zip` | all | – | Policy templates for administrators: ADMX/ADML for group policies, `defaults.json` and `policies.json` examples – see [Settings › Defaults and policies](settings.md#defaults-and-policies). |

All packages contain the same program: the same pages, the same command line, the same settings file (per user, see [Settings](settings.md#the-settings-file)) and the same `.plakette` files – a label designed on Windows prints the same from Linux.

**From the command line** – with the [GitHub CLI](https://cli.github.com/) or PowerShell:

```powershell
# the current version (gh without a tag takes the release marked Latest)
gh release download -R ict-baden/plakette -p 'Plakette-*-x64.msi' -p SHA256SUMS.txt --clobber
Invoke-WebRequest https://github.com/ict-baden/plakette/releases/latest/download/Plakette.exe -OutFile Plakette.exe
# a fixed version
Invoke-WebRequest https://github.com/ict-baden/plakette/releases/download/v1.8.0/Plakette-1.8.0-x64.msi -OutFile Plakette-1.8.0-x64.msi
# the newest build from main
Invoke-WebRequest https://github.com/ict-baden/plakette/releases/download/latest/Plakette-x64.msi -OutFile Plakette-x64.msi
```

### Checking a download

Every release has a `SHA256SUMS.txt` with the SHA-256 checksum of each file. Compare the checksum of your download with the line of the same name:

```powershell
(Get-FileHash Plakette-1.8.0-x64.msi -Algorithm SHA256).Hash.ToLower()   # Windows
```

```sh
sha256sum -c SHA256SUMS.txt --ignore-missing                              # Linux
shasum -a 256 -c SHA256SUMS.txt --ignore-missing                          # macOS
```

The release files of a version also carry a build provenance attestation from GitHub: `gh attestation verify Plakette-1.8.0-x64.msi -R ict-baden/plakette` confirms that the file was built by the workflow of this repository from the tagged source.

**Code signing.** The release notes say whether the Windows files are code-signed. A program or MSI without a signature makes Windows SmartScreen show *Windows protected your PC* on the first start; *More info* › *Run anyway* starts it – check the checksum first. macOS asks once before the first start of an app that is not notarised (see [macOS](#macos)).

## Windows

**MSI.** Install it like any other MSI. Interactively it shows *Welcome*, the licence, the destination folder, *Ready to install*, the progress and *Finished*; started again it offers *Repair* and *Remove*. It installs for all users into `%ProgramFiles%\Plakette`, adds *Plakette* and *Plakette Samples* (the sample labels) to the Start menu and registers the file type `.plakette`: such files show the Plakette icon, and a double-click or *Open with* › *Plakette* opens the label. It also registers `plakette:` links, with which the page of a [Setzerei](server.md#links-from-the-browser) opens its templates in Plakette. Explorer may show the new icon only after a refresh or the next sign-in. The installation folder is recorded in `HKLM\SOFTWARE\ICT-Baden\Plakette` (`InstallFolder`). Plakette installs no service, no autostart and no printer driver. Settings are per user and are created at the first change.

**Silent installation and software distribution** (Intune, group policy, scripts) – as administrator:

```bat
msiexec /i Plakette-1.8.0-x64.msi /qn
msiexec /i Plakette-1.8.0-x64.msi /qn DESKTOPSHORTCUT=1 ASSOCIATEZPL=1 LANGUAGE=de UPDATECHECK=0 /l*v plakette.log
```

Exit code 0 means installed, 3010 installed but a restart is pending because a file was in use. Since 1.7.0 the MSI never restarts the computer by itself; add `/norestart` when you install or uninstall a version up to 1.6.0, otherwise `/qn` can restart Windows at once and without asking (exit code 1641).

To uninstall silently, address the installed product rather than an MSI file: every build has its own product code, so `msiexec /x` with a newer download than the installed one fails with error 1605. Plakette's upgrade code stays the same for all versions, and Windows Installer finds the installed product by it:

```powershell
$installer = New-Object -ComObject WindowsInstaller.Installer
foreach ($product in $installer.RelatedProducts('{7F56A9FF-C112-4B33-9DB0-F54A8F2B410C}')) {
    (Start-Process msiexec.exe "/x $product /qn /norestart" -Wait -PassThru).ExitCode    # 0 = removed, 3010 = removed, restart pending
}
```

| Property | Effect |
|---|---|
| `INSTALLFOLDER=<folder>` | another destination folder |
| `DESKTOPSHORTCUT=1` | a *Plakette* shortcut on the desktop of all users |
| `ASSOCIATEZPL=1` | offers Plakette under *Open with* for `.zpl` and `.prn` files; the extensions stay with their current program. Plakette opens them as a new label through its built-in [import](usage.md#start). |
| `LANGUAGE=<code>` | the default language for all users (`en`, `de`, `es`, `fr`, `zh-Hans`), written to `HKLM\SOFTWARE\ICT-Baden\Plakette\Defaults`; a user can still choose another |
| `UPDATECHECK=0` | switches the optional version check off by policy (`HKLM\SOFTWARE\Policies\ICT-Baden\Plakette`, `CheckForUpdates` = 0) |
| `UPDATECHECK=1` | switches it on as a default; users can switch it off |
| `AIENABLED=0` | switches the use by [AI assistants](ai.md) off by policy (`HKLM\SOFTWARE\Policies\ICT-Baden\Plakette`, `AiEnabled` = 0) |

Without these properties the MSI writes no defaults and no policies. Everything else is preset or enforced with group policies (ADMX templates in `Plakette-<version>-policies.zip`) or `defaults.json`/`policies.json` – see [Settings › Defaults and policies](settings.md#defaults-and-policies). Uninstalling removes the shortcuts, the *Open with* entries and the values the properties wrote.

**Plakette.exe.** Copy the single file into any folder and start it; it needs nothing else. Like the ZIP, it registers no file type and no links and adds no Start menu entry.

**ZIP.** Unpack it into any folder and start `Plakette.exe`. It needs the .NET 10 Runtime; if that is missing, Windows shows a message with a link to download it instead of starting Plakette.

If a program file is not code-signed, Windows SmartScreen may show *Windows protected your PC*; *More info* › *Run anyway* starts it (see [Checking a download](#checking-a-download)).

`Plakette.exe` is a Windows program with a window; the same file is also the command-line tool (`Plakette.exe print …`, see [Command line](command-line.md)).

## First start

Plakette first asks **How would you like to use Plakette?** – *Simple* (only what you need to design and print a label) or *Full* (all features). The question comes at every start until you tick *Don’t show again*; the switch *Simple view* at the bottom left changes the view at any time.

Then the page *Start* opens:

1. **Set up your printer.** In the simple view, *Set up a printer* is the first step; otherwise click the card *No printer* at the top left or open the page *Printers*. After adding the printer, choose the labels that are loaded in it – Plakette then suggests this size everywhere.
2. **New label.** In the simple view, one click creates a label in the size loaded in your printer; *Other printer or format* shows more. In the full view, *For which printer?* leads from the printer or its kind to the matching label formats; *Skip* goes straight to width, height and resolution, with common sizes to click. The full view also has the sample labels.
3. Or **open** a `.plakette` file, a ZPL or print file, a picture or a PDF ([what happens then](usage.md#start)).

<kbd>F1</kbd> opens the help on every page – it works offline and in all five languages.

- Started with a file – `Plakette.exe label.plakette`, a double-click on a `.plakette` file (after installing the MSI, the `.deb` or `install.sh`), or *Open with* – Plakette opens that label and shows the *Designer* right away. A missing or damaged file is reported once the window is open.
- With *Settings › Open last label on start* switched on, Plakette opens the most recently used label when it is started without a file.
- Several Plakette windows can run side by side; each has its own label. *Settings › Start* can open each label in its own window, or hand every file to the one running Plakette instead.
- Nothing connects to the internet unless you ask for it: the version check is off until you switch it on (*Settings › Privacy and updates*).

The card at the top left shows the **active printer** – the default printer, or *No printer* with *Set up a printer* as long as none is set up. A click on it opens the page *Printers*.

## Printers

Before the first print, add a printer on the page *Printers* (details in [Using the app › Printers](usage.md#printers)):

| Kind | What you enter | How Plakette sends |
|---|---|---|
| *System queue* | choose a queue from the list of the operating system | Windows: a RAW job through the print spooler. Linux and macOS: `lp -o raw` to CUPS. |
| *Network printer* | host name or IP address, optional port | a TCP connection, port 9100 unless another is given |
| *ZPL file* | the full path of a `.zpl` file | writes the file; each print replaces it |

**The queue must pass the data through unchanged.** Plakette submits a job with the data type RAW (Windows) or with `lp -o raw` (CUPS). A queue that cannot take raw jobs refuses or changes them – then use a queue that can, or a network printer.

The **resolution** of each printer is set by hand (203, 300 or 600 dpi) on its card. *Query printer* on the card asks a ZPL network printer and tells you when it reports another resolution than the one set; Plakette does not change the value itself. Labels always print at the resolution of the *label*; if the printer has a different one, Plakette shows a hint because the label then comes out in a different size.

## Updates and uninstalling

- **MSI:** install the newer MSI over the old one. If Plakette is running, the installer asks it to close first; with unsaved changes Plakette asks *Save*, *Don’t save* or *Cancel*. If Plakette is still running after 30 seconds (for example because nobody answered during an unattended installation), the installer ends it and unsaved changes are lost.
- **`Plakette.exe` and ZIP:** replace the file or the files.
- **`.deb`:** `sudo apt install ./<newer file>.deb`.
- **`.tar.gz`:** unpack the newer version and, if you used `install.sh`, run its `./install.sh` again; it replaces `~/.local/opt/plakette`.
- **Settings and labels** stay where they are and are read by the new version. A label saved with a **newer** Plakette (a higher `formatVersion`) is refused by an older one with a message – see [File format › Versions](file-format.md#versions).
- **Uninstalling** – MSI: *Settings › Apps* (or `msiexec /x <file>.msi`); it also removes the Start menu entry, the file type `.plakette` and the `plakette:` links. `.deb`, `.tar.gz` and macOS: see [Linux](#linux) and [macOS](#macos). Uninstalling removes the program. It does **not** remove the settings of each user (`%LocalAppData%\Plakette`) or your labels and ZPL files. Delete them by hand if you like – see [Data & privacy › Removing everything](data-and-privacy.md#removing-everything).

## Linux

- **`.deb`:** `sudo apt install ./<file>.deb` installs Plakette into `/opt/plakette` with the command `plakette`, an entry in the application menu and the file type `.plakette` (MIME type `application/x-plakette+json`, double-click opens the label), and opens `plakette:` links of a [Setzerei](server.md#links-from-the-browser). `sudo apt remove ictbaden-plakette` removes it (that is the package name). The help and this documentation call the command `plakette`. Examples for `/etc/plakette/defaults.json` and `/etc/plakette/policies.json` are in `/usr/share/doc/ictbaden-plakette/`.
- **`.tar.gz`:** unpack it anywhere and start the program `./Plakette` inside the folder `plakette`. `./install.sh` sets it up for your user without root: the program in `~/.local/opt/plakette`, the command `plakette` in `~/.local/bin`, the menu entry, the file type `.plakette` and the `plakette:` links. `~/.local/opt/plakette/install.sh --remove` removes all of that again. The `README.txt` in the folder lists the system libraries (X11, fontconfig, ICU) with the commands to install them.
- **Display:** the window needs an X server. Under Wayland that is XWayland; without it, Plakette ends with a message (*Plakette cannot open a window: no X server …*). `plakette print` and `plakette convert` work without a display.
- **System queues** need CUPS (`lp`, `lpstat`). Without them the page *Printers* explains why (*System queues on Linux need CUPS …*), and network printers and files still work. USB label printers without a queue can be set up with one click (*Set up*, needs `lpinfo` and `lpadmin` and the right to manage printers). Details: [CUPS on Linux and macOS](platform-linux.md).
- **Settings:** `~/.config/plakette/einstellungen.json` (or `$XDG_CONFIG_HOME/plakette`), readable only by your user. Secret values go to the keyring of the session through `secret-tool` (package `libsecret-tools`); without it they stay in a file only you can read, and the page *Settings* says so.

## macOS

Unzip the download with the Finder (double-click) and move `Plakette.app` to *Applications*. The app declares the file type `.plakette`: the Finder shows its icon and offers Plakette under *Open With*. A double-click or *Open With* › *Plakette* opens the label – also while Plakette is already running (after asking about unsaved changes). It also opens `plakette:` links of a [Setzerei](server.md#links-from-the-browser). The command-line tool is the program inside the bundle: `/Applications/Plakette.app/Contents/MacOS/Plakette` (there is no `plakette` on the `PATH`; an alias helps).

- **Gatekeeper:** if the app is not signed with a Developer ID and notarised (the release notes say whether it is; otherwise it is only signed ad hoc), macOS refuses the first start. Open *System Settings › Privacy & Security*, scroll to *Security* and click ***Open Anyway*** next to the line about Plakette, then start it again.
- **Keyboard shortcuts** use <kbd>⌘</kbd> instead of <kbd>Ctrl</kbd>.
- **System queues** go through the CUPS that is part of macOS (`lp`, `lpstat`).
- **USB label printers** without a queue appear on the page *Printers* under *System queue* with ***Set up***: Plakette creates the queue itself (macOS no longer allows raw queues, so it uses the label printer driver that comes with the system and sends past it). macOS may ask for an administrator password. Details: [USB printers without a queue](platform-linux.md#usb-printers-without-a-queue).
- **Settings:** `~/Library/Application Support/Plakette/einstellungen.json`; secret values go to the login keychain.
- **Uninstalling:** quit Plakette, delete `Plakette.app` and, if you like, the folder above.

## Building from source

```powershell
dotnet build Plakette.sln -c Release
dotnet run --project src/Plakette -f net10.0-windows10.0.19041.0 -- --demo   # Windows
dotnet run --project src/Plakette -f net10.0 -- --demo                       # Linux, macOS
```

Needs the .NET 10 SDK. Everything else – tests, publishing, screenshots: [Development](development.md).

---

<p align="center"><sub>
<b>Installation</b> · <a href="usage.md">Using the app</a> · <a href="command-line.md">Command line</a> · <a href="settings.md">Settings</a> · <a href="file-format.md">File format</a> · <a href="zpl-output.md">ZPL output</a> · <a href="how-it-works.md">How it works</a> · <a href="data-and-privacy.md">Data &amp; privacy</a> · <a href="limitations.md">Limitations</a> · <a href="development.md">Development</a><br>
<a href="../README.md">← Back to Plakette</a>
</sub></p>
