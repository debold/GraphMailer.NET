# Logs

This is the **Logs** page. It reads GraphMailer's rolling log files and lets you filter and search
them. It is the place to find the concrete reason behind any rejection, failure, or warning.

Logs are written to `C:\ProgramData\GraphMailer\logs\` and roll over automatically. Every entry is
tagged with the component that produced it (for example `[SmtpRelay]`, `[QueueProcessor]`,
`[GraphApi]`).

| File | Contents |
|---|---|
| `graphmailer-*.log` | The service log: everything at or above the configured log level. Kept 7 days by default. |
| `error-*.log` | Service errors only (a filtered copy, kept longer for post-incident review). Kept 30 days by default. |
| `startup-*.log` | The few messages from before the service log is open. A configuration it could not read, a key store it could not reach, another instance already running. Normally almost empty; the place to look when the service will not start and `graphmailer-*.log` shows nothing. |
| `configtool-*.log` | Diagnostic log of the Configuration Tool: the errors it showed, with full detail. |
| `configtool-crash.log` | Written only if the Configuration Tool itself crashes. |

> [!NOTE]
> This page is **read-only**. The minimum level that gets *written* and how many days the files are
> kept are set under **Logging** on the [Monitoring](../configuration/monitoring.md) page.

## Filtering

| Control | Effect |
|---|---|
| Level | Show entries at the chosen level **and above** (*Warning and above* shows Warning, Error, Fatal). |
| Component | Limit to one component (for example only SMTP relay or only Graph API entries). |
| Search | Free-text search across the message, the component and any error detail. The **X** in the box clears it again. |

All three search the **whole retained history**. Every `graphmailer-*.log` file still on disk, not
only the entries currently on screen. Results appear shortly after you stop typing.

The *Component* dropdown lists every component seen while reading, so narrowing to one component
never removes the others from the list.

## How much is loaded

The page loads the newest **2,000 entries** at a time. The counter in the toolbar always says what
you are looking at: `newest 2,000 entries` while more history is available, and `47 matches of
12,430` once a filter is active. The second number being how many entries were examined. When more
exists, a **Load 2,000 more** button appears below the list; each click reaches further back. The
loaded amount is kept while the page reloads itself and resets when you change a filter.

On a very large log a filtered search stops after 25,000 entries and says so in the counter rather
than presenting a partial result as complete. Narrow the level or component to search further back.

## Live view

**Live** reloads the log every 5 seconds and jumps to the newest entry, which is useful while
reproducing a problem. Turn it off to read or search undisturbed; the **Refresh**
button still reloads on demand.

## Reading an entry

The list shows **Time**, **Level** (colour-coded), **Component**, and **Message**. Select a row to
open the details panel below the list with the full entry, including any exception detail; right-click
the message to copy it. The **X** in the top right corner of the panel closes it again.

What the levels mean:

| Level | Meaning |
|---|---|
| Debug | Detailed per-request flow (connections, filter decisions, sign-in attempts). Only present if the log level is set to Debug. |
| Information | Normal business events (queued, delivered, listener started). |
| Warning | A policy rejection or recoverable anomaly, **always with the concrete reason** (which rule matched, why a sign-in failed, when a block expires). |
| Error | An infrastructure failure needing operator action (cannot write the queue, certificate missing, decryption failure). |
| Fatal | The service cannot continue. |

Every line written for an SMTP connection ends with `(session …)`, a short id of that connection.
Search for it to see one connection on its own, even when a program keeps several open at the
same time. The connection's last line, `Session ended`, lists the queue ids of the messages it
handed over under `messages=`; search for one of them to follow that message to its delivery.

> [!NOTE]
> Errors always include the full error detail in the log files, regardless of the
> configured log level. The Debug level adds per-request flow, not more error detail.

> [!TIP]
> Investigating a rejected or failed message? Filter to **Warning and above**, then narrow by **Component**
> or search for the sender/recipient address. GraphMailer logs the *reason* for every rejection at
> Warning level.

> [!NOTE]
> For privacy, the reasons for a failed sign-in (unknown user, wrong password, disabled account) are
> written to the log only. The SMTP responses sent to clients stay generic. So the log is the
> authoritative place to see *why* a sign-in was rejected.

## The row context menu

**Right-click a row** for the actions on that entry.

**Copy entry** puts the complete entry on the clipboard (time, level, component, message and
any error detail), which is the form worth pasting into a ticket or an email. (To copy just the message
text, right-click it in the details panel below the list instead.)

Below that, the menu offers every IP address the entry mentions. A rejection line usually names
both the client and the rule it matched. For each one there is an *Allow … (IP filtering)…* and a *Block … (IP filtering)…* choice.
Entries with no address show a disabled *No IP address in this entry*.

Picking one switches to the [IP filtering](../configuration/ip-filtering.md) page and opens the
dialog with the address filled in, so you can widen it to a range and add a comment
before confirming. If the address is already on that list, the existing row is selected instead.

> [!IMPORTANT]
> The entry is **not saved yet**. It is added to the page, and you still have to press *Save*. Once
> saved it takes effect without a service restart, but a session that is already open is not
> disconnected.

Version numbers, timestamps and similar dotted or colon-separated values in a log line are not
offered: a candidate has to be a real address to appear in the menu.

## Related

- [Monitoring](../configuration/monitoring.md): set the log level (applies immediately)
- [Messages](messages.md): the message files referenced by delivery log entries
- [Troubleshooting](../reference/troubleshooting.md): common messages and what to do
