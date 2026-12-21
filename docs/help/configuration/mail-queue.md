# Mail queue

This is the **Mail queue** page of the Configuration Tool. It controls how GraphMailer stores
accepted mail, how often it tries to deliver it, how long it keeps retrying before giving up, and
whether sent mail is archived.

Every message GraphMailer accepts is written to disk first, then delivered from there. So nothing
is lost if delivery is briefly impossible (a Microsoft 365 or network outage).

> [!IMPORTANT]
> The **Polling interval** and the **Mail folder** take effect only after a service
> **restart** (the Configuration Tool shows *Restart the service to apply the saved changes*). The retry settings, archiving and retention
> apply **without** a restart.

## Delivery

GraphMailer delivers up to four messages at the same time, each through a different sender
mailbox. Messages from one sender go out one after the other, in the order they arrived, so
Exchange Online sees one request at a time per mailbox. A slow message, such as one with large
attachments, no longer holds up the other senders.

GraphMailer uses a two-phase, time-based retry policy modelled on Microsoft Exchange: a message is
retried quickly a few times (for transient blips), then at a steady interval, until its expiration
time elapses, measured from when it was **received**.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Polling interval (seconds) | `5` | 1–1440 | How often the whole queue folder is read again. New mail goes out at once and retries start when they are due, so this only matters for changes made outside the service, such as a message sent back with *Retry delivery* on the Messages page. |
| Fast retries (count) | `6` | 0–20 | Fast initial retries before switching to the longer interval. |
| Wait between fast retries (seconds) | `300` | 10–3600 | Wait between the fast retries (5 min). |
| Then retry every (seconds) | `900` | 30–86400 | Retry interval after the fast retries (15 min). |
| Give up after (hours) | `24` | 0–240 | How long a message is retried before it is given up. `0` gives up on the first error. |

The **Retry schedule** card shows a summary that updates live as you change these values. It is
exactly the schedule the service will apply when Microsoft 365 does not say otherwise.

> [!NOTE]
> When Microsoft 365 rejects a message **and tells GraphMailer when to try again** (the
> `Retry-After` response header), that time is used instead of the schedule, on every attempt and
> without a minimum of its own. The schedule only applies to failures without such a header. The
> one limit is the expiration: a requested wait that reaches beyond it is cut short, so the final
> attempt and the non-delivery report still happen on time.

> [!NOTE]
> Give-up is by **time, not attempt count**. A long Microsoft 365 or internet outage that stays
> within the expiration window never permanently fails mail: delivery resumes when the connection
> returns. Only when the expiration time is exceeded is the message moved to *failed* and (if
> enabled) a non-delivery report is sent.

### Throttled sender mailboxes

Exchange Online limits how many requests a single mailbox handles at once. When a mailbox is
overloaded, typically because other clients or apps work on it at the same time, Microsoft 365
answers with a throttling error (`ErrorDirectoryConcurrencyLimit`, `CommandConcurrencyLimitReached`,
HTTP 429). A mailbox can also be **briefly unavailable** for reasons that have nothing to do with
load, such as `MailboxInfoStale` or another HTTP 503/504. In both cases GraphMailer **holds back
every queued message from that mailbox** until the failed message's next retry, instead of trying
each one in turn against a mailbox that cannot take them right now. Mail from all other senders
keeps flowing.

The hold lasts exactly as long as Microsoft 365 asks for in its `Retry-After` header, often only a
few seconds. Only without that header does it follow the retry schedule above.

Held messages are not counted as failed attempts and keep their full expiration window. When the
hold ends, the oldest message goes out first; once it is delivered, the rest follow. The log shows
one warning when a mailbox is first held (*“Mailbox … is throttled by Exchange Online”* or
*“Mailbox … is temporarily unavailable in Exchange Online”*) and an information line with the
duration when it accepts mail again. If a hold lasts 15 minutes or more, one further warning
(*“Mailbox … has not accepted mail for …”*) points at the usual causes. See
[Troubleshooting](../reference/troubleshooting.md#one-sender-is-delayed-mailbox-throttled) if a
mailbox stays held.

## Folders

All mail lives under one **Mail folder** (default
`C:\ProgramData\GraphMailer\mail`). You can point it at another path or drive with **Browse…**, or reset it to the default with **Reset**. Three sub-folders are derived from it (shown
read-only):

| Folder | Contents |
|---|---|
| `queue\` | Accepted messages awaiting delivery. |
| `sent\` | Delivered messages (only when archiving is enabled). |
| `failed\` | Messages that exhausted the retry window, kept for manual inspection until the failed-mail retention period elapses. |

Each message is stored as an `{id}.eml` file plus an `{id}.meta.json` sidecar. You can browse these
folders from the [Messages](../monitoring/messages.md) page.

### Disk space reserve

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Disk space reserve (MB) | `1024` | 0–1048576 | Free space the drive of the mail folder must keep. Below it, new mail is refused. `0` turns the reserve off. |

While less space is free, every sender gets `452 4.3.1 Insufficient system storage` at `MAIL FROM`.
The reply is temporary: the sending program keeps the message and tries again later, so nothing
is lost. The reserve leaves room for what the queue still has to write: retry times, failed
mail and notifications. Free space is measured at most every 10 seconds. The change applies
without a restart.

The log shows one error when GraphMailer starts refusing mail (*“Refusing new mail with 452”*) and
one information line when it accepts mail again. Each refused session is counted on the
[Metrics](../monitoring/metrics.md) page as *Not enough disk space*. The
[disk space check](monitoring.md#disk-space) warns earlier, at a percentage you choose.

> [!TIP]
> Moving the mail folder to a dedicated drive can help on a busy relay. Remember it requires a
> restart, and the [service account](service-account.md) must be able to write to the new location.

## Archive and cleanup

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Archive sent mail | Off | — | When on, delivered messages are copied to `sent\` instead of being discarded. |
| Keep sent mail (days) | `7` | 1–9125 | How long archived mail is kept before the [hourly cleanup](#when-the-cleanup-runs) deletes it. |
| Keep failed mail (days) | `60` | 0–9125 | How long permanently failed messages are kept in `failed\` for diagnosis before the [hourly cleanup](#when-the-cleanup-runs) deletes them. `0` keeps them forever. |

> [!WARNING]
> Archiving keeps a full copy of every delivered message on disk, including its content and
> attachments. Make sure the retention period and disk capacity match your storage and data-
> retention policy, and that the location is appropriately secured.

### When the cleanup runs

The service deletes expired mail itself. There is no Windows scheduled task to set up.

- **Schedule:** once when the service **starts**, then **every hour**. The hour is counted from the
  service start, not from a fixed time of day. A restart runs the cleanup immediately and starts a
  new hourly cycle. While the service is stopped, nothing is deleted.
- **Age of a message:** counted from the moment it was **moved** into `sent\` or `failed\` (the
  modification time of its `.meta.json`), not from when it was received. A message is deleted by
  the first run after it exceeds the retention period, so at most about an hour late. With the
  default of 60 days, a message that failed on 1 March is deleted on 30 April.
- **What is deleted:** the `.eml` and its `.meta.json` together.
- **Changed retention values** apply from the next hourly run, without a restart. To apply them at
  once, restart the service.
- **Archiving switched off:** the cleanup no longer touches `sent\` at all. Messages that were
  archived before you switched it off stay there until you delete them by hand.
- **Keep failed mail `0`:** `failed\` is never cleaned up. Keep an eye on its size (the
  *Delivery failed* [notification](notifications.md) and [disk-space monitoring](monitoring.md) help).

The same hourly run also moves stray `.eml` files without a matching `.meta.json` (left behind by a
crash while a message was being written, and older than 5 minutes) from `queue\` to `failed\`, and
removes expired records from `mail\blocked\` according to the *Keep detection records* and *Keep records* settings on the
[Malware scan](malware-scan.md#scanning-limits) and [Message rules](message-rules.md#keep-records-days)
pages.

The log shows one information line per run that deleted something, for example
*“Retention cleanup: deleted 3 failed email(s) older than 60 day(s)”*. The individual message ids
appear at Debug level. If a run fails (for example because a file is locked), an error is logged
and the next hourly run tries again.

## Related

- [Messages](../monitoring/messages.md): browse the queue, sent and failed folders
- [Notifications](notifications.md): non-delivery reports and the *Delivery failed* alert
- [Monitoring](monitoring.md): disk-space monitoring for the mail folder
