<sub><a href="../README.md">Plakette</a> › <a href="../README.md#documentation">Documentation</a> › Working with a Setzerei</sub>

# Working with a Setzerei

Setzerei is a label server that Plakette can connect to: shared templates with versions and approval, printers and queues in one place. Plakette designs, Setzerei keeps and prints.

> [!NOTE]
> **The server is not available yet** – neither to buy nor to download. Plakette 1.8.0 already contains the connection to it, and this page describes that connection.
>
> **You need no server.** Designing, printing on your own printers, forms, hotfolders and the print API work without one, and so does a [template library](usage.md#library) with versions, check-out and approval, in a folder or on a network drive. As long as no address is entered, Plakette contacts no server.

**For users:** [What goes where](#what-goes-where) · [Connect](#connect) · [The library of the server](#the-library-of-the-server) · [Edit a label](#edit-a-label) · [Work without a connection](#work-without-a-connection) · [When somebody else was faster](#when-somebody-else-was-faster) · [Print through the server](#print-through-the-server) · [Links from the browser](#links-from-the-browser)<br>
**For administrators:** [Set the address for everyone](#set-the-address-for-everyone) · [Network](#network) · [The link scheme](#the-link-scheme) · [What lies on the computer](#what-lies-on-the-computer) · [Messages](#messages)

## What goes where

The connection leads to one server: the address that you or your administrator entered. It is run by your organisation or by somebody it has chosen; who may see what lies there is decided on the server. Nothing of this goes to ICT Baden GmbH through Plakette, unless that is the address you entered.

| You … | goes to the server | stays on this computer |
|---|---|---|
| use no server | nothing | everything, as described under [Data & privacy](data-and-privacy.md) |
| sign in | the name of this computer, so that you recognise the access there | your password: you type it only into the page of the server in your browser |
| browse or search the server | the folder and the words you search for | – |
| open a label of the server | the request for it and for its pictures and tables | a [working copy](#what-lies-on-the-computer) |
| save or check in a label of the server | the label, and your comment | the working copy, until it is cleaned up |
| choose *Save on the server…* | the open label and the pictures and tables you tick | the original file; what you do not tick |
| print on a **printer of the server** | which template, the quantity, the values you typed, the name of this computer | the job, only until its result is known |
| print on **your own printer**, also a label of the server | nothing about the print | the printer data, the entries and the last values of counters, the [print log](production.md#print-log) |
| keep the window open while signed in | every 30 seconds the question what has changed | – |

Every request carries the version of Plakette, the language of its user interface (the server answers in it) and, once you are signed in, the access key. Labels you do not save on the server, your settings, your printers and your print log are never sent there.

## Connect

1. *Settings › Library and operation › Setzerei* › ***Connect to a Setzerei…***, and enter the address your administrator gave you, for example `https://labels.example.com`.
2. Your browser opens the page of the server. Sign in there as usual and check that it shows **the same code** as Plakette; then confirm. If the server sends you to another address than the one you entered, Plakette names it and opens it only when you click.

Plakette never sees your password. It gets an access of its own, which you end at any time: here with *Sign out*, or on the server in the list of your programs. Signing out works at once on this computer, even if the server does not answer; then end the access in the list on the server. One Plakette works with one server.

## The library of the server

On the page *Library* you choose between your folder libraries and the Setzerei. The server view shows the folders and the templates with thumbnail, version, approval and who has checked them out. From there you open, search, check out and in, compare and bring back versions, rename, move and delete (into the recycle bin of the server), and take a template through the steps of its approval. A step that needs a signature is signed in the browser. What you may not do is switched off and says why.

***Save on the server…*** stores an open label as a new template in a folder of your choice, on request together with its pictures and tables. Files next to the label are ticked; files from other folders are listed with their full path and go along only if you tick them. What should be a picture but is none stays here. A name that already exists is never overwritten. What you have already printed with the label counts on: on your own printers its counters with *Remember the last value* go on from there, whether the label was already saved on this computer or not. If the label stays open next to the new template, or its file stays on this computer, both count on their own from then on.

## Edit a label

A label from the server opens read-only. The bar in the Designer shows its path on the server, its version and who has checked it out.

| Button | Does |
|---|---|
| **Check out and edit** | locks the label for everyone else and loads the newest version |
| *Save* (<kbd>Ctrl</kbd>+<kbd>S</kbd>) | stores your changes on the server, still invisible to others |
| **Check in…** | makes them a new version, with a comment if you like or if the server requires one |
| **Discard changes** | goes back to the last version, after a question |

While the window is open and you are signed in, Plakette notices what others do. If there is a newer version of a label you have open, a message and the bar say so and offer *Load newer version*.

A label changed by somebody else never replaces the open one by itself. Your own windows on this computer are different, because they share one working copy: if you save or check in a label in one window, the others reload it and say so. If you have unsaved changes there, they stay; the bar tells you and offers *Reload*.

If the server is slow, checking out, checking in, discarding and opening can be cancelled. Afterwards Plakette shows what applies on the server, because it may have been faster. While a label is loading you can go on working, or open the copy on this computer if there is one.

## Work without a connection

You keep working on a label you have checked out. *Saved* always means saved on the server: otherwise the bar says *saved only on this computer*, the tab keeps its mark for unsaved changes, and closing asks whether to *Transfer again* or *Leave on this computer*. What was left is transferred by itself as soon as the server answers again, or at the next start of Plakette. The card *Setzerei* in the settings lists what is still waiting.

Labels you never opened are not available without a connection, and checking out, checking in and discarding need the server.

## When somebody else was faster

Somebody released your lock and saved a newer version, or you saved from another computer: nothing is overwritten, neither there nor here. The bar explains what happened and offers *Compare…*, *Load server version*, *Save as new file…* and, if there is no newer version, *Check out again and transfer*.

The same happens if the server forgot something: after a restored backup, or if the label was deleted there, the state on this computer stays until you decide.

## Print through the server

The printer choice on the page *Print* has the group *Printers of the Setzerei* with the printers and queues you may use there. The server prints the version it has, so this works for a label from the server without changes of your own; otherwise the page names the next step, for example checking in. A server that supports it also refuses the job when the version was replaced in the last moment, so nothing prints that you have not seen. Of a file with several labels the server prints the first one; for the others, and for all labels in one go, use a printer of your own. You enter the values as usual. Counters, data sources, date and time come from the server, so numbers stay unique across all computers. For a counter that asks for its start, the page shows the number the server continues with; if you type another one, it applies to this job, and the next job continues from there. *Save as ZPL …* and *Save as PDF …* write files on your computer, which the server does not hear of: they continue with the numbers of this computer unless you type one, and the page says so.

The result says what is known: *sent*, *printed*, or *unclear*. After a lost connection Plakette asks the server about the same job instead of sending it again, and it never repeats an unclear job by itself. If somebody has replaced the version meanwhile, the new one is a job of its own, and the old one stays in the list until you ask about it. Open jobs that you sent under another address stay in the list, because it may be the same server; before you print the same again, Plakette asks. Your own printers keep working as before.

## Links from the browser

*Open in Plakette* on the page of a template hands a link to Plakette, which opens this template in the *Designer*, in its own tab if you are working on something. The link goes to the Plakette that is already running, or starts it.

Any web page can contain such a link, so it can do nothing but open:

- **Only from your server.** A link to another server opens nothing and changes nothing; Plakette tells you which server it names.
- **No server set up yet:** Plakette shows the address and asks. If you go on, the address is only filled in; you connect yourself. Do that only with an address you know.
- **Not signed in:** Plakette asks before it opens the browser for the sign-in.
- A link never prints, saves, checks out or signs in.

Links work when Plakette was installed with the MSI, the `.deb`, `install.sh` of the `.tar.gz`, or as `Plakette.app`. The single `Plakette.exe` and the ZIP register nothing.

---

## Set the address for everyone

| Policy | Setting | Effect |
|---|---|---|
| `server.url` | `ServerUrl` | the server of all users; they cannot change or remove it, only sign in |
| `server.disabled` | `ServerDisabled` | no connection to any Setzerei, also when an address is set; links open nothing |

Both are in the ADMX templates (*Administrative Templates › ICT Baden › Plakette*, in five languages) and in `policies.example.json` of `Plakette-<version>-policies.zip`. As a default instead of a policy (`defaults.json`), `ServerUrl` is a suggestion users can change. See [Settings › Defaults and policies](settings.md#defaults-and-policies).

Everyone signs in personally; there is no shared key to distribute. What a person may see and do is decided by the server alone.

## Network

- One address, HTTPS only (`http://` only for `localhost`, `127.0.0.1` and `[::1]`). The certificate must be trusted by the computer; there is no switch to ignore it. A certificate of your own authority belongs into the certificate store of the system.
- Plakette does not follow redirects. Enter the final address, including a path if the server has one (`https://intranet.example.com/setzerei`).
- The [proxy](settings.md#privacy-and-updates) of the settings applies here too, otherwise that of the system.
- While the window is open and somebody is signed in, Plakette asks the server every 30 seconds what has changed. After errors the pauses grow to five minutes, and a longer pause the server asks for is respected.
- Plakette and the server check at the connection whether their versions fit together, and name the side that needs the update.

## The link scheme

```text
plakette:open?server=<address, percent-encoded>&file=<id of the file>
```

Example: `plakette:open?server=https%3A%2F%2Flabels.example.com&file=01a2a7d2cc007849859720610d0fb991`

| System | Registered as |
|---|---|
| Windows (MSI) | `HKLM\SOFTWARE\Classes\plakette`, command `"…\Plakette.exe" --link "%1"` |
| Linux (`.deb`, `install.sh`) | `plakette-link.desktop` with `x-scheme-handler/plakette`, command `plakette --link %u` |
| macOS | `CFBundleURLTypes` in `Plakette.app` |

A link is foreign input. Plakette reads exactly these two values and refuses the whole link if anything else is in it, if a value is missing or given twice, if it is longer than 2048 characters, or if the address is not one Plakette would accept in its settings (other schemes, file and UNC paths, user names in the address, control characters). International host names are shown in their encoded form (`xn--…`), so that look-alikes stand out. A call with anything after the link ends with an error, and nothing of it runs.

To keep browsers from offering the scheme at all, remove the key or the file above, or block it with the policies of your browser.

## What lies on the computer

- **Working copies** of the opened labels with their pictures and tables, in the folder `server` of the data folder, readable only by the user. Copies without changes are removed after 30 days without use; changes that are not on the server yet are never removed on their own.
- **Last values** of entries and counters for prints on your own printers, in the folder `server-values`. They stay when the working copy is removed, so that no number is used twice.
- **The access** in the [secret values](settings.md#secret-values) of the system, never in the settings, a label or a log.

Details, and what is sent: [Data & privacy](data-and-privacy.md). AI assistants, the command line, forms and shortcuts do not reach the server – see [Limitations](limitations.md#labels-on-a-setzerei).

## Messages

| Message | What to do |
|---|---|
| *There is no Setzerei at …* | The address leads to another program or to a proxy page. Open it in the browser and compare. |
| *… has no certificate that this computer trusts* | Install the certificate of your authority on this computer, or correct the certificate of the server (name, expiry, chain). Nothing was sent. |
| *… gives no usable address for the sign-in in the browser* | The server names a page without HTTPS, or none. Correct the field *Address* in the settings of the Setzerei; behind a proxy it must be the public address. |
| *The server … cannot be reached at the moment* | Check the network. Plakette tries again by itself; checked-out labels can still be edited. |
| *This Plakette is too old …*, *The server … is too old …* | Update the side that is named. |
| *You are not signed in to …, or your sign-in has ended* | Sign in again. An administrator, or you, ended the access on the server. |
| *The link leads to the server …, but this Plakette works with …* | The link belongs to another server. If the address in Plakette is outdated – for example after the server moved to a new name – change it in the settings or in the policy. |
| *This link does not lead to a label on a Setzerei* | The link was cut off or changed on the way. Copy it again from the server. |

---

<p align="center"><sub>
<a href="installation.md">Installation</a> · <a href="usage.md">Using the app</a> · <a href="command-line.md">Command line</a> · <a href="settings.md">Settings</a> · <a href="file-format.md">File format</a> · <a href="zpl-output.md">ZPL output</a> · <a href="how-it-works.md">How it works</a> · <a href="data-and-privacy.md">Data &amp; privacy</a> · <a href="limitations.md">Limitations</a> · <a href="development.md">Development</a><br>
<a href="../README.md">← Back to Plakette</a>
</sub></p>
