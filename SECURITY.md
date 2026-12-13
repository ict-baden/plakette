# Sicherheit / Security

## Schwachstelle melden / Reporting a vulnerability

Bitte **kein öffentliches Issue**. Melden Sie Sicherheitslücken vertraulich:

- über GitHub: [Private vulnerability report](https://github.com/ict-baden/plakette/security/advisories/new)
- ohne GitHub-Konto: per E-Mail an [security@ict-baden.de](mailto:security@ict-baden.de) (Policy: <https://ict-baden.de/sicherheit/>)

Please **do not open a public issue**. Report vulnerabilities privately via the link above or, without a GitHub account, by email to [security@ict-baden.de](mailto:security@ict-baden.de) (policy: <https://ict-baden.de/en/security/>).

Hilfreich sind: betroffene Version, Schritte zum Nachstellen, mögliche Auswirkung.

## Was Sie erwarten können / What to expect

| Schritt | Frist |
|---|---|
| Eingangsbestätigung / Acknowledgement | 3 Werktage / business days |
| Einschätzung / Assessment | 10 Werktage / business days |
| Behebung / Fix | so schnell wie möglich, abhängig von der Schwere / as soon as possible, depending on severity |

Wir veröffentlichen behobene Schwachstellen als GitHub Security Advisory und nennen Sie auf Wunsch als Finder.

## Unterstützte Versionen / Supported versions

Sicherheitsupdates gibt es für die jeweils **neueste veröffentlichte Version**; Kunden mit Supportvertrag zusätzlich für die vorherige Hauptversion bis zwölf Monate nach Erscheinen der Nachfolgerin. Kunden mit Supportvertrag erhalten Sicherheitsinformationen vorab.

Security fixes are provided for the **latest released version**; customers with a support contract also receive them for the previous major version until twelve months after its successor appears.

## KI-Assistenten / AI assistants

Ab Version 0.3 können KI-Assistenten wie Claude Code Plakette über den MCP-Server `Plakette.exe mcp` und, wenn erlaubt, über eine Live-Verbindung zur laufenden App bedienen. Einzelheiten stehen in [docs/ai.md](docs/ai.md#security) (englisch).

From version 0.3, AI assistants such as Claude Code can operate Plakette through the MCP server `Plakette.exe mcp` and, if allowed, through a live connection to the running app. Details: [docs/ai.md](docs/ai.md#security).

**Bedrohungsmodell / Threat model.** Die Grenze ist das **eigene Benutzerkonto**: Ein Assistent läuft mit den Rechten des Benutzers, und Plakette schützt nicht vor einem Programm, das schon unter diesem Konto läuft. Die Einstellungen `ai.*` sind Leitplanken, keine Sicherheitsgrenze – ein Assistent, der Programme starten darf, kann die Befehlszeile direkt aufrufen. Echte Grenzen sind Betriebsart, Richtlinien, Drucker-Erlaubnis- und Sperrlisten, abgeschaltete Funktionen, der Pfad-Wächter und die Berechtigungsregeln von Claude Code.

The boundary is **the user's own account**: an assistant runs with the user's rights, and Plakette does not protect against a program that already runs under that account. The `ai.*` settings are guard rails, not a security boundary – an assistant that may start programs can call the command line directly. The real limits are the operator mode, policies, allowed and blocked printers, switched-off functions, the path guard and Claude Code's permission rules. Within that model Plakette protects against mistakes of the assistant, instructions hidden in label files, other users of the same computer and access to other computers triggered by a label.

| No. | Area / Bereich | Protection |
|---|---|---|
| SEC-039 | AI access through MCP / KI-Zugang über MCP | every call checks `ai.*`, the operator mode and switched-off functions; paths through the path guard (other computers only from `files.trustedHosts`, also for paths inside labels and with `files.remote = allow`), reading only supported label formats up to 32 MiB, writing only into the folders for writing, never overwriting unasked |
| SEC-040 | Live connection / Live-Verbindung | pipe or socket only for the same user (Windows: network logons denied), random token in an owner-only file, constant-time comparison, process checks on both sides, consent in the app per connection (60 s without answer = denied; programs the user or administrator lists in `ai.liveTrusted` connect without it – self-reported names, a convenience, not a boundary; no MCP tool can change the list), a new token for every offered connection, disconnect and idle timeout |
| SEC-041 | Secrets in results / Geheimnisse in Ergebnissen | no password arguments, no password prompts; results redacted (embedded data, password-like parameters, protection hash, print API settings; database values only with `ai.readData`) |
| SEC-042 | Printing through AI / Drucken über KI | off by default (`ai.allowPrint`), quantity limit `ai.maxQuantity`, every risky job refused, confirmation per call by the client (Claude Code enforces it in every permission mode; other MCP clients and Agent SDK applications may not), marked in the print log |
| SEC-043 | `~HI` query during the printer search / Abfrage `~HI` bei der Druckersuche | sent only to devices with evidence of ZPL; `--query-zpl-all` restores the behaviour of 0.2 |
| SEC-044 | Prompt injection through label contents / über Etiketteninhalte | contents marked as data, server instructions and skill say so, no automatic printing, confirmation per print, every live change can be undone; paths in labels reach other computers only from `files.trustedHosts`; linked text files are read only with `ai.readData`, only with a text file type and never from hidden folders; pictures a label refers to are decoded as images from any local path and appear in previews |

Claude Codes Leseregeln (z. B. `deny: Read(~/.ssh/**)`) gelten nicht für MCP-Werkzeuge; der Server hat eigene Pfadregeln (SEC-039, SEC-044). / Claude Code's read rules (e.g. `deny: Read(~/.ssh/**)`) do not apply to MCP tools; the server has its own path rules (SEC-039, SEC-044).
