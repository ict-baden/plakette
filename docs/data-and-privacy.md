<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Data &amp; privacy</sub>

# Data & privacy

What Plakette keeps where, which connections it makes, and how to get rid of everything. In short: your labels and settings stay on your computer, and the only data Plakette sends anywhere is the ZPL of a job – to the printer or file you chose. If you let an AI assistant work with Plakette, what the assistant reads goes to its provider – see [AI assistants](#ai-assistants).

**Contents:** [What is stored where](#what-is-stored-where) · [Labels and ZPL files](#labels-and-zpl-files) · [Temporary files](#temporary-files) · [Network connections](#network-connections) · [AI assistants](#ai-assistants) · [Other programs Plakette starts](#other-programs-plakette-starts) · [Removing everything](#removing-everything)

## What is stored where

Plakette stores per user the settings, the secret values (only if you set any) and a cache of previews:

| System | Settings |
|---|---|
| Windows | `%LocalAppData%\Plakette\einstellungen.json` – usually `C:\Users\<name>\AppData\Local\Plakette` |
| Linux | `~/.config/plakette/einstellungen.json` (or `$XDG_CONFIG_HOME/plakette`) |
| macOS | `~/Library/Application Support/Plakette/einstellungen.json` |

It contains the language, unit, grid and the other options, the printers you set up (name, kind, queue name, host and port, or file path, resolution), the default printer, the paths of the last ten labels and folders you used, the default folders, and the position of the window and its separators – see [Settings › The settings file](settings.md#the-settings-file). It contains no label content, no values you entered for printing and no passwords.

| What | Where | Content |
|---|---|---|
| **Secret values** (passwords of modules and data sources) | Windows: `geheimnisse.json` next to the settings, encrypted with DPAPI for your account. macOS: the login keychain. Linux: the keyring of your session (`secret-tool`), or `geheimnisse.json` readable only by you when there is no keyring | the values only protected by the system; the file lists module and key names – see [Settings › Secret values](settings.md#secret-values) |
| **Saved data sources** (page *Data sources*, only when you save one) | `datenquellen.json` next to the settings; on Linux and macOS readable only by you | name, description and definition of each data source: type, file path or server, port, database, DSN, user name, tables, fields, filter and sorting – never a password (that stays in the secret values) – see [Using the app › Saved data sources](usage.md#saved-data-sources) |
| **Previews** of recently used labels (page *Start*) | Windows `%LocalAppData%\Plakette\Cache\vorschau`, Linux `~/.cache/plakette/vorschau` (or `$XDG_CACHE_HOME`), macOS `~/Library/Caches/Plakette/vorschau` | a small PNG per label and `index.json` with path, modification time, size and label size; at most 50 entries; may be deleted at any time; *Settings › Start › Thumbnails* switches them off |
| **Global variables** (only when a label uses them or you set some up) | Windows `%ProgramData%\Plakette\global-variables.json` (shared by all users of the computer), Linux `~/.local/share/plakette/global-variables.json`, macOS `~/Library/Application Support/Plakette/global-variables.json`, or the path you set | name, description, rules and current value of each global variable and counter; on Linux and macOS a file `global-variables.json.lock` stays next to it |
| **Sample copies** | `…/Plakette/Beispiele` under the data folder, only when the samples are not next to the program (single `Plakette.exe`) and you open *Sample files* | copies of the sample labels and `articles.csv` |

- **Windows:** the folder inherits the permissions of your profile – you, *SYSTEM* and the administrators of the PC.
- **Linux and macOS:** the folder is created with mode `0700`, the file with `0600` – readable only by your user.
- Next to it, `einstellungen.json.defekt-YYYYMMDD-hhmmss` appears only if a damaged settings file had to be replaced (the unchanged old file), and a `*.tmp` file only for a moment while the file is written.
- *Settings › Open folder* opens the folder.
- The subfolder `Wiederherstellung` holds, while Plakette runs, a copy of every open label with unsaved changes (`reiter-….plakette`, refreshed every 30 seconds) – for recovery after a crash –, next to it the path of the label file (`reiter-….json`, only for labels that have one). Every running Plakette uses a subfolder of its own. Closing Plakette normally removes the copies; after a crash the next start opens the labels and keeps the copies until you save or close them (see [Using the app › Tabs, pages and labels](usage.md#tabs-pages-and-labels)). The demo keeps no copies.

| What | Where | Content |
|---|---|---|
| **Activity log of AI assistants** (only when an assistant uses Plakette's MCP server) | `ki-protokoll.jsonl` in the data folder (Windows `%LocalAppData%\Plakette`, Linux `~/.local/share/plakette`, macOS `~/Library/Application Support/Plakette`), or the folder in `PLAKETTE_MCP_LOG_FOLDER`; at 5 MB renamed to `ki-protokoll.1.jsonl` | one line per tool call: time, tool, document ID or path, result code, revision, name of the client – no label contents and no values – see [AI assistants](ai.md#setup) |
| **Live connection of AI assistants** (only while the app accepts it, setting `ai.live`) | a file `<process ID>.json` in the folder `ki` next to the settings file: on Windows and macOS in the data folder (Windows `%LocalAppData%\Plakette\ki`), on Linux in `$XDG_RUNTIME_DIR/plakette/ki` when that folder is private, otherwise in `$XDG_STATE_HOME/plakette/ki`; with `--settings <file>` next to that file; readable only by you (on Linux and macOS the socket `<process ID>.sock` lies in the same private folder) | pipe name, version, start time and a random token of the connection the app offers; deleted when the connection or the app ends (while `ai.live` stays on, the app offers a new connection with a new token in a new file), a leftover file at the next start – see [AI assistants › Live connection](ai.md#live-connection) |
| **Print log** (setting *Keep the print log*, on by default) | `Druckprotokoll` under the data folder (Windows `%LocalAppData%\Plakette\Druckprotokoll`, Linux `~/.local/share/plakette/Druckprotokoll`, macOS `~/Library/Application Support/Plakette/Druckprotokoll`) or a folder of your choice | one hash-chained entry per print, reprint, save and approval: login name, computer, template path, printer, quantity, result; with *Store values for reprints* also the inputs and the sent ZPL (`auftraege/`), and every printed version of a template (`vorlagen/`); the approval list `freigaben.json` – see [Production and automation](production.md#privacy) |

Apart from these recovery copies, the print log and the activity log of AI assistants, Plakette writes no history, no other log file, no crash report and nothing to the Windows registry. It only **reads** defaults and policies of the computer (`HKLM\SOFTWARE\ICT-Baden\Plakette\Defaults`, `HKLM`/`HKCU\SOFTWARE\Policies\ICT-Baden\Plakette`, `defaults.json`, `policies.json`), see [Settings › Defaults and policies](settings.md#defaults-and-policies). Only the MSI writes to the registry when it installs: the file type `.plakette` (icon, *Open with*), markers for the Start menu and desktop entries and the installation folder under `HKLM\SOFTWARE\ICT-Baden\Plakette`, with `ASSOCIATEZPL=1` the *Open with* entries for `.zpl` and `.prn`, with `LANGUAGE`/`UPDATECHECK` the values named in [Installation](installation.md#windows), and the entry under *Settings › Apps* – it removes them again when Plakette is uninstalled. The demo (`--demo`) saves no settings at all; the command line never writes them. It reads them for the language of its messages and – for `print` without a target or with `--printer` – for the printer.

## Labels and ZPL files

Labels (`.plakette`) and ZPL files go only where **you** save them – with *Save*, *Save as ZPL …*, a *ZPL file* printer or `convert`. A label contains everything it needs, including embedded images, and nothing about your computer or printer. Values entered on the page *Print* are not saved in the label; they stay in memory while the label is open.

A label or ZPL file is written atomically and keeps the permissions of an existing file (Linux and macOS); a new one follows your umask.

## Temporary files

| What | Where | Removed |
|---|---|---|
| ZPL of the demo printer (`--demo`) | a new folder `plakette-demo-…` in the temporary folder (readable only by you on Linux and macOS) | when Plakette quits |
| licence texts opened from *About*, when no `THIRD-PARTY-NOTICES.txt` / `LICENSE.txt` lies next to the program | a new folder `plakette-…` in the temporary folder | when Plakette quits |
| print data received by the capture window (*Import printer data › Capture …*), one file `capture-….zpl` with everything on the label | Windows `%LocalAppData%\Plakette\Capture`, Linux `$XDG_RUNTIME_DIR/Plakette/Capture` (otherwise `~/.local/share/Plakette/Capture`), macOS `~/Library/Application Support/Plakette/Capture`; on Linux and macOS readable only by you | when the next job arrives and when the window closes, also after *Take over*; what a crash or an earlier version left there is removed the next time the window opens (files older than a day) |
| `*.tmp` next to a file being written | the target folder | right after writing |
| files an AI assistant saved or exported into its own folder (only while `ai.folders` is empty) | the folder `plakette-ki` (Linux and macOS: readable only by you): Windows `%TEMP%\plakette-ki`, Linux `$XDG_RUNTIME_DIR/plakette-ki` (otherwise `~/.local/state/plakette/plakette-ki`), macOS `~/Library/Application Support/Plakette/plakette-ki` | not automatically – delete it when you no longer need the files (see [AI assistants](ai.md#settings-and-policies)) |

## Network connections

**Only to the printers you set up – and to the release page if you switch the version check on.** Plakette has no telemetry, no usage statistics, no licence check, no online fonts and no cloud service; it sends no data about you or your computer to ICT Baden GmbH or anyone else.

| Connection | When | What is sent |
|---|---|---|
| TCP to a **network printer** (`host:port`, default 9100) | when you print, print a test label, or run `print --network` / to a network printer | the ZPL of the job – nothing else; replies of the printer are read and discarded |
| **System queue** | when you print to it | the ZPL goes to the local print spooler or CUPS; where it goes from there is the configuration of your system |
| **Name resolution** | when a network printer is given by host name | the host name, through your system's DNS |
| **Version check** (opt-in, off by default) | at every start only after you switched it on in *Settings › Privacy and updates*, or once when you click *Check now* | one HTTPS `GET` to `https://api.github.com/repos/ict-baden/plakette/releases/latest` (or the address set by your administrator): no cookie, no ID, no version, the user agent is just `Plakette`; the TLS certificate is always checked; the answer is only read for the version number and the link. Nothing is downloaded or installed. A policy can forbid it. |
| your **browser** | only when you click a link: *Website* or *Open in browser* on the page *About*, the help links (*User guide*, *Technical support*, *Home page* …) in the help and on the page *Start*, *Download* after a version check | the browser opens the page; from then on the browser's privacy rules apply. Only `http` and `https` links are opened; your administrator can replace the help links. |
| the **local print API** (opt-in, off by default) | only while *Settings › Production and automation › Local print API* is on or `serve` runs: Plakette **listens** on a TCP port (9310 by default) on this computer, or also for private networks | answers only requests with the token, only to the allowed addresses; it sends nothing on its own |
| a local **pipe** (*Only one Plakette at a time*) | when the setting is on: a second start hands its file to the running Plakette | the path of the file, only on this computer and only to a Plakette of the same user (named pipe / Unix socket, current user only) |

The ZPL can contain everything on the label – including names, addresses or other personal data you print. It travels to a network printer **unencrypted** (raw TCP, as printers expect it); use a trusted network or a system queue for sensitive labels.

## AI assistants

From version 0.3 an AI assistant such as Claude Code can use Plakette through its MCP server (`Plakette.exe mcp`) and, if you allow it, through a live connection to the running app – see [AI assistants](ai.md).

- **Plakette itself still sends nothing.** It has no AI, no API key and no connection to Anthropic or any other provider. The MCP server talks only to the program that started it, over standard input and output; the live connection only connects the app with the MCP server of the same user on the same computer (named pipe or Unix socket, no network port).
- **What the assistant reads leaves your computer through the assistant.** Claude Code sends tool results to Anthropic, under the terms of your Claude plan or API account: label contents (texts, barcode contents, names, descriptions), outlines, previews (with the pictures in the label, also local pictures a label refers to by path), pictures of the Plakette window (live connection), import reports, file paths, printer names, the effective `ai.*` settings and the values the assistant passes in.
- **What it does not get:** embedded image data as data (`assets`, `imageBase64`) – the pictures themselves appear in previews and pictures of the window –, passwords and other secret values, the check value of a password protection, the settings of the print API, printer addresses, and – unless *Read database contents* (`ai.readData`) is on, which it is not by default – database records and the text of linked files.
- **What stays on your computer:** the activity log `ki-protokoll.jsonl` (no contents, no values; see the table above), the files the assistant saves or exports (only in its folders for writing), and the print-log entries of its prints, marked with the name of the assistant. When you set Plakette up with the assistant, the printers it added and the loaded labels it remembered are stored in `einstellungen.json` like those you set up yourself; finding printers and asking them for their labels reaches the printers on USB and in your local network, as the page *Printers* does.
- **Switching it off:** the setting or policy `ai.enabled` (on Windows also `AIENABLED=0` when installing the MSI) switches every AI tool off; `ai.readData`, `ai.allowPrint` and `ai.live` are off by default – see [Settings › AI assistants](settings.md#ai-assistants).

## Other programs Plakette starts

| Program | When |
|---|---|
| `lpstat`, `lp` (Linux, macOS) | listing queues and printing to a system queue – see [CUPS](platform-linux.md) |
| `lpinfo` (Linux, macOS) | listing USB printers without a queue, whenever the page *Printers* reads the queues and when an AI assistant searches for printers |
| `lpadmin` (Linux, macOS), `osascript` (macOS) | only after you confirmed *Set up* for a USB printer (or the assistant's `printer_add`): creating its queue; `osascript` only when CUPS refuses for lack of rights – macOS then asks for the administrator password, Plakette does not see it. Details: [USB printers without a queue](platform-linux.md#usb-printers-without-a-queue) |
| the default browser | links on the page *About*, in the help and on the page *Start* |
| the file manager | *Open folder* on the page *Settings*, *Sample files* |
| `security` (macOS), `secret-tool` (Linux) | storing and reading secret values; the value goes through standard input, never on the command line |
| Plakette itself | *Each label in its own window*: a new Plakette window |
| Plakette as MCP server | Plakette does not start it – Claude Code or another AI assistant starts `Plakette.exe mcp` when you set it up (see [AI assistants](ai.md#setup)) |
| the default text editor | *Show* (licence) and *License texts* on the page *About* |

## Removing everything

1. Quit Plakette.
2. Delete the settings folder (`%LocalAppData%\Plakette`, `~/.config/plakette` or `~/Library/Application Support/Plakette`; on Linux also `~/.local/share/plakette` with the print log, the activity log of AI assistants and the global variables, and `~/.local/share/Plakette`; on Windows the global variables of all users in `%ProgramData%\Plakette\global-variables.json`), the cache (`~/.cache/plakette`, `~/Library/Caches/Plakette`; on Windows it is inside the settings folder) and, if you stored secret values, their entries in the keychain (macOS, service `de.ict-baden.plakette`) or keyring (Linux, `secret-tool clear application de.ict-baden.plakette account <module>/<key>`).
3. If you added Plakette to Claude Code: `claude mcp remove plakette --scope user`, or delete the plugin folder `~/.claude/skills/plakette` and the skills `~/.claude/skills/etiketten` and `~/.claude/skills/einrichten`; delete the folder `plakette-ki`, which holds only files an assistant saved or exported there – Windows `%TEMP%\plakette-ki`, Linux `$XDG_RUNTIME_DIR/plakette-ki` (without `XDG_RUNTIME_DIR`: `~/.local/state/plakette/plakette-ki`, or under `$XDG_STATE_HOME`), macOS `~/Library/Application Support/Plakette/plakette-ki`.
4. Uninstall the program (MSI, `.deb`, or `install.sh --remove` for the tar.gz) or delete its folder or `Plakette.app` – see [Installation](installation.md#updates-and-uninstalling).
5. Your labels and ZPL files stay where you saved them; delete them if you like.

---

<p align="center"><sub>
<a href="installation.md">Installation</a> · <a href="usage.md">Using the app</a> · <a href="command-line.md">Command line</a> · <a href="settings.md">Settings</a> · <a href="file-format.md">File format</a> · <a href="zpl-output.md">ZPL output</a> · <a href="how-it-works.md">How it works</a> · <b>Data &amp; privacy</b> · <a href="limitations.md">Limitations</a> · <a href="development.md">Development</a><br>
<a href="../README.md">← Back to Plakette</a>
</sub></p>
