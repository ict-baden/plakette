<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › <a href="development.md">Development</a> › CUPS on Linux and macOS</sub>

# CUPS on Linux and macOS

How Plakette reaches system print queues on Linux and macOS, what it needs from the system and how it reports problems. The code lives once in `src/Plakette.Platform.Linux` (`CupsPrinters`, `CupsOutput`, `ProcessCommandRunner`); `src/Plakette.Platform.MacOS` refers to it. User-visible messages come from `PrinterStrings*.resx` in the UI language. This note is for administrators, packagers and developers.

Network printers and ZPL files do **not** use CUPS – they work on any system.

## Commands

Plakette uses the CUPS command-line clients, never the CUPS library or a web interface:

| Purpose | Command | Evaluated |
|---|---|---|
| list the queues | `lpstat -e` | one queue name per line |
| default queue | `lpstat -d` | the text after the first colon (e.g. `system default destination: Shipping`) |
| is the service running? | `lpstat -r` | only when `lpstat -e` returned nothing or failed: *scheduler is not running* (or a German line with *läuft* and *nicht*) means the service is stopped |
| send a job | `lp -d <queue> -o raw -t <job name>` | the ZPL on standard input; exit code 0 = accepted |
| USB printers | `lpinfo --include-schemes usb -v` | the `usb://…` device URIs (manufacturer and model from the URI) |
| queues and their devices | `lpstat -v` | `device for <queue>: <URI>` – a USB printer whose URI already has a queue is not offered again |
| create a queue (only after *Set up* and a confirmation) | `lpadmin -p <name> -E -v <URI> -m <driver> -D <description> -o printer-is-shared=false` | exit code 0 = created |

- **Where:** `lp` and `lpstat` are looked up on the `PATH` and in `/usr/bin`, `/bin`, `/usr/sbin`, `/sbin`, `/usr/local/bin` and `/opt/homebrew/bin`. If either is missing, system queues are not available and the page *Printers* says why (*System queues on Linux need CUPS (the commands lp and lpstat were not found) – network printers and files do not need it.*).
- **No shell:** the commands are started directly with an argument list, so no queue name or job name is ever interpreted by a shell.
- **Fixed language:** `LC_ALL`, `LC_MESSAGES` and `LANG` are set to `C`, `LANGUAGE` is removed, and `SOFTWARE=Plakette` is set (it makes CUPS on macOS follow `LANG` instead of the system language), so the output can be parsed.
- **Time limits:** `lpstat` 10 seconds, the search for USB printers (`lpinfo`, `lpstat -v`) 5 seconds each, `lpadmin` 30 seconds, `lp` 60 seconds (handing the data to the local CUPS service, not printing it); after that the process is ended and the error reported.
- **Checks before `lp`:** a queue name with spaces or control characters, a `#`, or a `-` at the start is refused, so a value can never be read as an option. Control characters in the job name become spaces; an empty job name leaves out `-t`.
- **Cancel:** cancelling ends the `lp` process; data already handed to CUPS may still print.

## Raw queues

`-o raw` asks CUPS to pass the data to the printer unchanged. The queue must accept that: a queue created for raw printing, or one whose driver passes ZPL through. A queue that converts every job (for example to PostScript or an image) does not produce a usable label.

**macOS no longer creates raw queues:** `lpadmin … -m raw` ends with *Raw queues are no longer supported on macOS*. A queue with the label printer driver that comes with CUPS works instead – `-m drv:///sample.drv/zebra.ppd` – because Plakette sends with `-o raw` past the driver. CUPS warns that printer drivers are deprecated, so this way may stop working in a future CUPS version ([Limitations](limitations.md#printers-page)).

## USB printers without a queue

A label printer connected over USB usually has no queue yet. On macOS and Linux the card *System queue* on the page *Printers* lists every USB printer that CUPS sees without a queue (*MFLABEL DT426B – connected over USB, no printer queue yet*) with the suggested printer language and a button ***Set up***. After a confirmation Plakette creates the queue and adds the printer – no Terminal needed:

- **Linux:** a raw queue (`-m raw`); if CUPS refuses it, the driver `drv:///sample.drv/zebra.ppd`.
- **macOS:** always `drv:///sample.drv/zebra.ppd` (see above). An administrator may create queues without a password; if CUPS refuses (*Forbidden*), macOS asks for an administrator password (`osascript … with administrator privileges`) – Plakette never sees it. Cancelling the question cancels the setup.
- **Name:** the model from the device URI (`DT426B`), with `_2`, `_3` … if it is taken; the queue is not shared in the network.
- **Language:** from the manufacturer and model in the device URI (for example `MFLABEL` → Xprinter → TSPL). The borrowed Zebra driver of such a queue does not count as evidence for ZPL.
- **Unknown language:** CUPS lists every USB printer, office printers too. When the manufacturer is not in Plakette's table or its printers speak no clear language (for example HP, or Brother except QL), there is no suggestion: *Set up* works only after you have chosen the printer language from the manual of the label printer. Set up an office printer in the system settings instead.
- **If it fails,** the message gives the reason and the complete `lpadmin` command to run in Terminal (with `sudo` when CUPS refused for lack of rights). A device URI with quotes, `;`, `$`, `` ` `` or a backslash is refused, and no command is started.
- **No list:** on some Linux systems only an administrator may ask CUPS for devices, or `lpinfo` is not installed. Then no USB printers are listed and there is no message; the queues appear as usual.

The assistant does the same through `printer_discover` and `printer_add` ([AI assistants](ai.md)).

Manually, the same queue is (replace the URI with the one from `lpinfo -v`):

```sh
lpinfo --include-schemes usb -v
lpadmin -p DT426B -E -v 'usb://MFLABEL/DT426B?serial=…' -m drv:///sample.drv/zebra.ppd -o printer-is-shared=false
```

## Problems shown to the user

| Situation | Message (English) |
|---|---|
| `lp` or `lpstat` missing | *System queues on {system} need CUPS …* – the card *System queue* explains it, network printers and files still work |
| CUPS service stopped | *The CUPS print service (cupsd) is not running – system queues on {system} are only available once it has been started.* |
| `lpstat` fails | *The CUPS queues could not be listed: … (exit code n).* |
| a command hangs | *The command “lpstat -e” did not finish within 10 seconds.* |
| CUPS refuses the job | *CUPS did not accept the print job for “…”: … (exit code n).* |
| invalid queue name | *“…” is not a valid name for a CUPS queue.* |
| a queue cannot be created | *The printer queue for “…” could not be created: …. In Terminal you can create it with: lpadmin …* |

The list of queues is read when the page *Printers* is shown or refreshed; queues added in the meantime appear after *Read the list again*.

## Without a display

The window needs an X server (under Wayland: XWayland). Without one, Plakette ends with *Plakette cannot open a window: no X server …* and points to the command line. `plakette print`, `plakette convert`, `--help` and `--version` need no display – also on a headless print server. `--screenshots` renders without a display as well.

## Tested

The parsing of `lpstat` and `lpinfo` output and the `lp` and `lpadmin` arguments are covered by tests through a test command runner on every OS; the process tests (with `cat`, `env` and `sleep` standing in for the CUPS commands) run only on Linux and macOS. A real CUPS service has not been used in the tests yet – see [Limitations › Testing status](limitations.md#testing-status).

---

<p align="center"><sub>
<a href="development.md">Development</a> · <a href="architecture-platforms.md">Platform architecture</a> · <b>CUPS on Linux and macOS</b><br>
<a href="../README.md">← Back to Plakette</a>
</sub></p>
