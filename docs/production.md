<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Production and automation</sub>

# Production and automation

Plakette can run where labels are printed in production, in the warehouse, in IT and in regulated environments: every print goes into a **hash-chained print log**, a job can be **reprinted** exactly from the history with a reason, templates are **approved** with name and time and only approved versions may print, every save is in the **change log**, and other programs print through **hotfolders**, **job files** or a **local print API**. Everything stays on this computer or on a share of your own – nothing is sent anywhere else.

**Contents:** [Print log](#print-log) · [Reprint](#reprint-from-the-history) · [Approvals](#approvals-and-the-approval-lock) · [Change log](#change-log) · [Read-only mode](#read-only-mode) · [Batch printing](#batch-printing-with-header-and-footer-labels) · [Job files](#job-files) · [Hotfolders](#hotfolders) · [Print API](#local-print-api) · [Command line](#command-line) · [Sample templates](#sample-templates) · [Scope](#scope) · [Privacy](#privacy)

## Print log

With *Settings › Production and automation › Keep the print log* (on by default) every print, failed or blocked print, cancel, reprint, save, approval, withdrawal, report export and hotfolder or API event becomes one entry: **who** (login name with domain, computer), **what** (template path and the SHA-256 of the printed version), **when** (time with time zone), **where** (printer name, kind and address), **how much** (quantity, copies, labels, bytes) and the **result** with its message. With *Store values for reprints* (on by default, `printLog.allowStoredValues`) the inputs, the counter start values and the ZPL that was sent are kept as well.

The log lives in `Druckprotokoll` in Plakette's data folder (or a folder of your choice, also a share): one file per month, `druckprotokoll-YYYY-MM.jsonl` (an entry whose clock is behind the newest file goes into the newest file, so the order of the chain stays), one JSON object per line:

```json
{"prev":"<check value of the previous entry>","kid":"<key ID>","mac":"<HMAC-SHA256 of prev + newline + entry>","entry":{"sequence":42,"id":"…","time":"2026-11-28T10:00:00+01:00","kind":"printed","user":"ICT\\anna",…}}
```

The **key** of the chain (HMAC-SHA256) is not in the file: Plakette creates it with the first entry and keeps it in the protected secret store of the account that writes the log (Windows DPAPI, macOS keychain, Linux secret service – one key per log folder). Whoever only changes the file and recomputes the chain – with or without SHA-256 – is detected. Logs from before 0.2 (`"hash"` = SHA-256 without key) stay readable; `log verify` counts those entries as *without key*, and an entry without key after one with key is reported as damage.

**Limits, honestly:** the account that writes the log can read its own key. Against a determined operator who prints with this very account the log is evidence of tampering by laypeople, not proof against everyone. For more, let a separate **service account** print (`serve`, hotfolders, API) and give operators only read access to the log folder, and **publish the check value** regularly (for example a scheduled `log verify` whose output goes to your SIEM or syslog); `log verify --expected <check value>` then detects a log that was cut off or replaced. Another account (or computer) can only check the chain of entries written with someone else's key; `log verify` reports them as *not verifiable with this account* and `--strict` makes that an error. If the secret store cannot keep the key (Linux without secret service and with the policy `secrets.allowUnprotected` off), entries are written without key.

The chain runs across the monthly files and the sequence numbers have no gaps. *Verify log* on the page *History* (or `log verify`) recomputes every hash: a changed value, a deleted, inserted or swapped entry or a missing month file is reported with file and line. Note the **check value** (the last hash) that the check reports – only someone who knows it can tell that entries were cut off at the end. Writing is locked, so the app, the service and the command line can share one log. If the log cannot be written (folder not reachable, damaged last line), **nothing is printed** and the message says why.

**Prints through an AI assistant** (since 0.3) carry the optional field `agent` in their entry: `"<client name> <version> via MCP"` for the tool `print` of `Plakette.exe mcp` (for example `"claude-code 2.1 via MCP"`; `"MCP client via MCP"` when the client does not name itself), and `"Claude Code via command line"` for `print` (`drucken`, also with `--csv`) started by Claude Code (environment variable `CLAUDECODE=1`). The text is written in the language of the user interface at the time of printing. The field is a marker, not a lock: the source stays `commandLine` (there is no new source value), the operator mode, the approval lock and the printer lists apply as for every print, and an entry without the field is not proof that no assistant was involved (an assistant can start the command line in other ways). Like `warnings`, the field is left out when it is empty, so Plakette 0.2 still reads such logs and the chain stays valid. The page *History* shows it as *AI: …* next to the user, and its search finds it; the HTML and CSV audit reports show it as *AI: …* in the column *Details*. Printing through an assistant is described in [AI assistants](ai.md).

**Printer language of the job** (since 0.3): a label job on a single printer carries the optional field `language` with the key of the printer language its data were written in (`zpl`, `epl2`, `cpcl`, `tspl`, `dpl`, `sbpl`, `jscript`, `brotherQl`, `brotherPt`, `raster`). A reprint sends the archived data only to a printer of that language, also when the original printer was removed or set to another language since. Jobs of printer groups (the log names the group, not the member), raw data and entries written before 0.3 have no `language`; their reprint is checked against the printer as it is set up now (see [Command line › Printer language override](command-line.md#printer-language-override)). Like `agent`, the field is left out when it is empty, so Plakette 0.2 still reads such logs.

**Label of the file** (since 1.7): when one label of a file with several is printed, the entry carries the optional field `label` with its number in the file (from 1), and `templateHash` stands for the whole file. *Print all labels of a file* writes one entry per label. Without the field, the first or only label was printed. The page *History* shows it as *Label 2* next to the path, the HTML and CSV audit reports in the column *Details*.

Next to the log are `vorlagen/<hash>.plakette` (every printed or saved version once, the whole file with its embedded pictures and PDF; printer settings for one job only make a version of their own, in which they stand at every label) and, with stored values, `auftraege/YYYY-MM/<id>.zpl.gz` (the sent ZPL). An **audit report** (*Export audit report …* or `log export`) lists the entries of a period with the result of the check and the check value as a self-contained HTML page, as CSV or as JSON.

## Reprint from the history

The page *History* shows the log as a tree by day; open an entry for its details (number, ID, user, computer, source, version, labels, inputs, message, changes). *Reprint …* on a printed entry asks for the printer and a **reason** (required unless *Reprints need a reason* is off) and sends **exactly the archived ZPL** again – the same values, the same counter numbers, the same date. The reprint is a new entry with the reason and a reference to the original job. The read-only mode and the approval lock (for the version that was printed) also apply to reprints. Without stored values there is nothing to reprint; open the template and print again instead.

## Approvals and the approval lock

On the page *History*, card *Open template*, ***Approve …*** signs the saved version of the open label (E-signature light): the dialog shows the template, its version (first 12 characters of the hash) and your login name; you enter the meaning of the signature (default *Approved for production*) and type your **login name** again. Plakette has no passwords of its own – the operating system's sign-in counts. The approval goes into the approval list (`freigaben.json` next to the log, or a file of your choice – for example on a share for all workstations) and into the log. ***Withdraw approval …*** needs a reason and the login name again.

With the **approval lock** on, only approved versions print – in the app, on the command line, from hotfolders and through the print API. The version is the SHA-256 of the template as Plakette writes it, so any change – even moving one object – needs a new approval. An approval covers the whole file: if it holds several labels, each of them prints on its own or [together](usage.md#all-labels-of-a-file), as long as it is unchanged; settings for one job only (darkness, speed, print mode) change the label and are refused. With the **four-eyes principle**, whoever saved a version last cannot approve it.

### Signed approvals and file permissions

Checking an approval opens the list **read-only**, so operators need only read access. Set up the permissions like this: approvers (QA) may change `freigaben.json`, operators may only read it (and need write access to the log folder only for the log). Without signatures this ACL is the only protection – anyone who may write the list could add an entry for their own version.

For **signed approvals**, each approver creates a key pair once with `approval-key create` (`freigabe-schluessel anlegen`). The private key stays in the approver's protected secret store; the command prints the public key. The administrator puts the public keys of all approvers into the policy **`production.approverKeys`** (a list of Base64 strings; only as a policy – the value in a user's settings file is never used). From then on an approval is signed (ECDSA P-256 over version, name, path, approver, time, computer and meaning), and the approval lock accepts **only entries with a valid signature of one of these keys**; an entry added by hand, or a copied signature on another version, approves nothing (the message says *without a valid signature*). Approving without a key, or with a key that is not in the policy, is refused. `approvals` shows for each entry whether it is signed and by which key.

Limits: a withdrawal makes an approval invalid without a signature of its own. Someone who may write the list could delete a withdrawal again and the old signature would be valid once more – so keep the list read-only for operators. Without `production.approverKeys`, approvals count as before (unsigned) and `approvals` marks them *without signature*.

## Change log

Every save in the app is an entry with the version before and after and the list of changes: objects added, removed or changed (with the changed properties), data sources added, removed or changed, label settings, labels and pages. The card *Open template* on the page *History* shows the change log of the open label (all its versions, approvals and withdrawals); `changes <file>` prints it. Saving under another name starts a new template.

## Read-only mode

*Read-only mode* in the settings, the start option `--read-only` (`--nur-lesen`) or the same switch anywhere on the command line: **nothing is sent to a printer** – not to system queues, network printers or file printers – also not through reprints, hotfolders or the API. Preview and *Save as ZPL …* still work. The check sits in the print service itself, so no part of Plakette can get around it; a blocked print is logged. It is the same mode as the operator mode *Read only* of the template library (setting or policy `operator.mode`): all three switches also lock the designer and saving in the app.

Employees who may change and print but not save use the operator mode *Edit and print without saving* together with the approval lock (only approved versions print); *Print only* prints without the designer.

## Batch printing with header and footer labels

In the designer, with nothing selected, the card ***Batch printing*** turns on *Header and footer label per batch*. A batch is the whole job, a fixed number of labels, as many labels as a variable says (read at the first label of each batch), or a new batch whenever a variable changes. An optional condition (*Only form batches if … equals …*) decides per batch; batches that do not meet it print without header and footer. The *printer action after each batch* is none, *Pause the printer* (`^PP`) or *Feed a blank label* (`^PH`).

The header label is the page *Header* of the label, the footer label the page *Footer* (front side, same size as the label); create them with the buttons on the card or with the page tabs. The header shows the values of the first label of its batch, the footer those of the last one. Without a counter, every batch is one block with `^PQ{labels × copies}`.

## Job files

The same readers serve hotfolders, `run` on the command line and the print API. Control fields are the same everywhere (not case-sensitive): `_FORMAT` or `_LABEL` (template), `_PRINTERNAME` or `_PRINTER`, `_QUANTITY`, `_COPIES`, `_JOBNAME`, `_PRINTTOFILE`; every other field is the value of an input variable of the template (a counter that asks for its start takes its start value).

| Format | Example | Notes |
|---|---|---|
| Text/CSV | `_FORMAT;Item;Batch` / `shipping;4711;L1` | one job per row; delimiter, text qualifier, delimited or fixed width, start row and header row as for text databases (detected if not set); columns that are no variable are skipped unless *strict* |
| JSON | `{"label":"shipping","printer":"Warehouse","quantity":2,"variables":{"Item":"4711"}}` | also a list, `{"jobs":[…]}` or `{"label":…,"records":[{…},…]}`; without `variables` all other simple fields are values |
| XML command file | `<commands><label name="shipping"/><print_job quantity="2"><variable name="Item">4711</variable><print_to_file>a.zpl</print_to_file></print_job></commands>` | `label` and `printer` at the top apply to the following jobs; `print_job` may have `label`, `printer`, `quantity`, `copies`, `job_name` |
| Command lines | `LABEL "shipping"` · `PRINTER "Warehouse"` · `SET Item=4711` · `QUANTITY 2` · `COPIES 1` · `JOBNAME "Order 7"` · `PORT "a.zpl"` · `CLEAR` · `PRINT [quantity [copies]]` | comments with `;`, `#` or `COMMENT`; values in double quotes (`""` for one quote) |
| Oracle WMS XML | `<labels _FORMAT="lpn" _PRINTERNAME="Dock 1"><label><variable name="LPN">00123</variable></label></labels>` | the open label XML of Oracle WMS: attributes at the label or inherited from above, quantity 1 without `_QUANTITY` |
| SAP AII XML | as Oracle WMS, also without the underscore | read the same way – see [Limitations](limitations.md#production-and-automation) |
| Any XML | `<delivery><item no="1"><article>4711</article></item>…</delivery>` | every child of the root is a job; its attributes and simple child elements are values |
| Name=Value blocks | `Item: 4711` / `Batch=L1`, blocks separated by an empty line | one job per block |

The encoding is detected: UTF-8 and UTF-16 with byte order mark, UTF-8 without one, otherwise Windows-1252 (the usual “ANSI” of Western European Windows systems, with `€`, `„ “` and `–`).

XML is read without DTDs and without external references. Templates are named relative to the **template folder** of the trigger and must lie inside it (`..` and other folders are refused, only `.plakette`); printers are printers set up in Plakette (by ID or name). Print to file writes only a plain file name into the output folder of the trigger. Jobs of one file for the same printer are sent as one **session** (one transmission), each with its own log entry. The special variables *data file name*, *trigger name*, *host name*, *remote IP address*, *port*, *HTTP query*, *table name* (name of the data file), *number of rows returned* and *last action error* are filled for these jobs.

In the designer, ***Create variables from a job file …*** (card *Job files*) creates an input variable for every name in a job file (for example an Oracle WMS file) that the label does not have yet.

## Hotfolders

*Settings › Production and automation › Hotfolders*: an ERP or another program drops job files into a folder, and Plakette prints them while it is running – or around the clock as a service with `serve`. Per hotfolder: name, folder, file pattern, format (or *Detect*), template folder (default: the watched folder), default template, printer (default: the default printer) and *Test mode* (no printing; the ZPL goes as files into the done folder – the automation preview).

A file counts as finished when its size and time stay the same between two looks (every 2 seconds by default). It is moved to `.in-arbeit` (so two Plakette never print the same file), printed, and then moved to `Erledigt` (or deleted). A file with an error goes to `Fehler` together with `<name>.fehler.txt` that names each job – which were printed and why the others were not; that includes unexpected errors. A file left in `.in-arbeit` by a crash or a stop during the job is moved to `Fehler` with a note when the hotfolder starts again – it is **not** printed again automatically, because part of it may already have been printed. Once sending has started, a job runs to its end even when the hotfolder is stopped. Templates (`.plakette`), files starting with `.` or `~` and `*.tmp`/`*.part` are left alone; files up to 16 MiB with up to 100,000 jobs. The page *History* shows each hotfolder with its folder, state, done and failed files and the last result.

## Local print API

Off by default. *Settings › Production and automation › Local print API* turns it on; *Who may connect* is *this computer only* (127.0.0.1 and ::1) or *this computer and private networks* (10/8, 172.16/12, 192.168/16, 169.254/16, fc00::/7, fe80::/10 – other addresses get 403); *Allowed senders in the LAN* narrows that to addresses or networks (`192.168.1.20, 10.1.0.0/16`). *Create new token* shows a token once; only its SHA-256 is stored (`api-token` does the same on the command line). Every request needs `Authorization: Bearer <token>`.

The API needs its **own template folder**; without one it does not start (otherwise every label in *Documents* would be printable). With a **certificate** (*Certificate for HTTPS*: a `.pfx`/`.p12` without password or a `.pem` with `CertificateKeyFile`; on Windows also `CertificateThumbprint` from the certificate store) it speaks only HTTPS (TLS 1.2/1.3). In the **LAN** it starts only with a certificate – or when *Allow unencrypted in the LAN* is switched on explicitly; then the page *History* and the log show a warning, because the token and all data travel in plain text.

| Request | Answer |
|---|---|
| `GET /api/v1/status` | version, read-only mode, approval lock, printers |
| `GET /api/v1/templates` | templates in the API's template folder with version and approval |
| `GET /api/v1/templates/<name>` | the variables of a template (name, kind, prompt, required, default) |
| `POST /api/v1/print` | one job or a list as in JSON job files → `{"ok":true,"results":[{"ok":true,"message":"…","labels":2}]}`; 422 if a job failed |
| `POST /api/v1/zpl` | one job → its ZPL as `text/plain`, nothing is printed |

```text
curl -H "Authorization: Bearer $TOKEN" -d '{"label":"shipping","variables":{"Item":"4711"}}' http://127.0.0.1:9310/api/v1/print
```

The API is deliberately small: HTTP/1.1 without keep-alive or chunked bodies, headers up to 16 KiB, bodies up to 4 MiB, 15 seconds to read a request, 8 connections at a time, jobs one after the other. A job that waits more than two minutes for the one before gets **503** (nothing printed); once a job is sending it **runs to its end** – no timeout and no stop cuts it off, and stopping the API waits for it. Every answer carries `X-Request-Id`; an internal error gives 500 with that ID instead of a dropped connection. Counter and serial numbers of a job whose sending failed stay used (there may be gaps, never duplicates). A body that is not valid UTF-8 is read as Windows-1252, like a job file. It sends no CORS headers, so web pages of other origins cannot read its answers.

## Command line

```text
Plakette.exe log [show] [--from DATE] [--to DATE] [--count N] [--json]
Plakette.exe log verify [--expected <check value>] [--strict]  exit code 3 if the chain is damaged
Plakette.exe log export <report.html|.csv|.json> [--from DATE] [--to DATE]
Plakette.exe log reprint <id> --reason "<text>" [--printer <name>]
Plakette.exe approve <label.plakette> --confirm <login name> [--comment "<meaning>"]
Plakette.exe revoke <label.plakette | hash> --confirm <login name> --reason "<text>"
Plakette.exe approvals [--all]
Plakette.exe changes <label.plakette>
Plakette.exe run <job file> [--template X] [--template-folder D] [--printer P] [--format F] [--preview]
Plakette.exe watch [<folder>] [--template X] [--template-folder D] [--printer P] [--format F] [--once] [--preview]
Plakette.exe serve [--port N]                              hotfolders and print API from the settings until Ctrl+C
Plakette.exe api-token                                     new token for the print API, shown once
Plakette.exe approval-key [show | create [--replace]]      approval key of this account (public key for production.approverKeys)
```

German words: `protokoll anzeigen|pruefen|export|nachdrucken`, `--erwartet`, `--streng`, `freigabe-schluessel zeigen|anlegen`, `--ersetzen`, `freigeben`, `zurueckziehen`, `freigaben`, `aenderungen`, `befehlsdatei`, `ueberwachen`, `dienst`, `--nur-lesen`, `--bestaetigung`, `--kommentar`, `--grund`, `--von`, `--bis`, `--anzahl`, `--vorlage`, `--vorlagenordner`, `--einmal`, `--vorschau`. Formats for `--format`: `auto`, `csv`, `json`, `xml`, `job`, `oracle`, `sap`, `xml-records`, `keyvalue`. `print` writes to the log too (source *command line*). `watch` without a folder watches the hotfolders of the settings; `watch --once` processes the files that are there and ends (for the task scheduler). For a service, run `serve` with a service manager (Windows task scheduler or a service wrapper, systemd, launchd).

## Sample templates

*Start › Samples* has templates for typical jobs that open as new, unsaved labels: hazardous substance label (GHS, with pictograms switched on by inputs), SSCC pallet label (GS1-128), shelf bin readable from a distance, cable and patch panel label with port counter, laboratory tube at 600 dpi with Data Matrix, rating plate with serial number, asset tag with counter, pipe marker with flow direction, packaging information with recycling symbol and QR code, and a batch with header and footer label.

## Scope

Plakette's hotfolders, job files, print API and log serve one workstation or a small number of printers, with the templates and printers set up in Plakette. A central print server for a site – printer directory with groups, queues and retries across many printers, SAP Output Management, a raw port 9100 that accepts ZPL from other systems, central monitoring – is not part of Plakette.

Plakette can connect to a label server, though: [Setzerei](server.md), a separate product that is not available yet. Nothing on this page needs it. The formats here (job files, JSON of the API, approval list, log) are open and documented, so that a server or another program can use the same templates and approvals.

## Privacy

The log, the archive and the approval list are local files (or files on your own share); Plakette sends none of them anywhere, also not to a [label server](server.md#what-goes-where) you connect to. Jobs you print on the printers of such a server are in the history of that server, with the values you typed, and not in this log. With *Store values for reprints* they contain the inputs printed on the labels – personal data, if the labels carry any. Switch it off if that is not wanted (then no reprints from the history), restrict the folder with file permissions, and delete old monthly files and archives according to your retention rules (the chain check then starts at the first remaining file and reports the gap). The print API listens only while it is switched on and answers only to the addresses allowed above.

### Reprints, unconfirmed sends and approvals

- `reprint` and `log reprint` take the entry's ID, its **number** as `log show` lists it (1, 2, 3 …) or an unambiguous beginning of the ID (at least 4 characters, as with git). A missing reason is a wrong call (exit code 3) and no longer a *Blocked* entry in the log.
- A print to a network printer that did not answer the status query, or that reported an error right after sending, is logged as ***Sent (not confirmed)*** instead of *Printed* – on every send route (page *Print*, command line, forms, hotfolders, print API, reprint) (see [Command line › print](command-line.md#print)). Such entries can be reprinted like printed ones.
- The approval lock names the **version** in the template library (*not approved in version 2 … version 1 is approved – print it with `library get … --approved`*) when the template lies in a library, and refuses with exit code 4.
- Approving and revoking in the **library** (page *Library* and `library approve|revoke`) ask for the login name again, like the page *History* and `approve <file>`; the terms are the same everywhere: *Approve* / *Revoke approval* (German *Freigeben* / *Freigabe zurückziehen*).
