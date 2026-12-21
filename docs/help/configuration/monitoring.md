# Monitoring

This is the **Monitoring** page of the Configuration Tool. It tunes the background self-checks
GraphMailer runs to catch problems early (expiring certificates, low disk space, an unreachable
SMTP port, or a broken Microsoft 365 connection), and it controls how statistics and logs are
recorded.

When a check fails, GraphMailer raises an admin notification (if configured on the
[Notifications](notifications.md) page) and reflects the condition in the scheduled report and on
the [Status](../monitoring/status.md) page.

> [!NOTE]
> Changes on this page apply to the running service **without a restart**, with one exception:
> the two log retention settings take effect after the service restarts (the Configuration Tool shows *Restart the service to apply the saved changes*). The log level takes effect immediately.

## Check for updates

Once a week, queries the GraphMailer releases on GitHub (`api.github.com`) and reports whether a
newer version is available. The result appears in the **Software update** card on the
[About](../reference/about.md) page, which also offers a **Check now** button for an immediate
check, and as a **Software update** row in the health table of the scheduled
[report](notifications.md). An optional admin email for new releases can be enabled on the
[Notifications](notifications.md) page (one email per new version).

| Setting | Default | Meaning |
|---|---|---|
| Check for updates | Off | Master switch for the weekly release check. While disabled, no request leaves the server. |

> [!NOTE]
> The check only downloads the public release information from GitHub. It sends no data about
> your installation, and it never installs anything automatically. A failed check (for example no
> internet access) is retried the next day.

## Anonymous usage telemetry

Once a day, sends **one anonymous report** to the GraphMailer developer to help improve the
software: which versions are in use, whether mail flows succeed, and which unexpected errors occur
in the field.

| Setting | Default | Meaning |
|---|---|---|
| Anonymous usage telemetry | Off | Master switch. While disabled, nothing is collected and nothing leaves the server. |
| Last report | — | Read-only: this installation's random ID and when the last report was sent. |

**Exactly what is transmitted** (and nothing else):

- **Daily report**: a random installation ID (a GUID, not derived from your hardware, user,
  or network), the GraphMailer version, Windows and .NET runtime version, service uptime, the
  *number* of received / sent / failed messages since the last report, and the configuration *shape*
  (how many listeners, whether TLS, sign-in and archiving are switched on). Also aggregated
  mail-traffic *counters* from the statistics database: SMTP sessions
  (total / aborted / faulted / encrypted / signed in), rejection counts grouped by cause (IP address /
  sign-in / sender / recipient / size), messages with attachments, deliveries on the first try /
  after retries / via upload session, and the average time in the queue. Counts and averages
  only, never IP addresses, mail addresses or usernames.
- **Error reports**: for unexpected errors only (log level Error or Fatal): the exception type,
  the stack trace, the log message *template* (for example `Delivery failed for {MessageId}`. The
  placeholders, never the actual values), the affected component, the Microsoft Graph error code /
  HTTP status if any, and how often the error occurred.

**Never transmitted**: email addresses, message content, subjects, IP addresses, hostnames, user
or tenant names, or any configuration values. Error messages are deliberately dropped because they
could contain such data. Only type names and code locations are kept. GraphMailer also suppresses
the location lookup that the telemetry service would otherwise perform on the sending connection,
so no country, region or city is recorded either.

> [!NOTE]
> The data is sent to the developer's Microsoft Azure telemetry endpoint (Application Insights,
> EU region) over HTTPS. A failed transmission is retried hourly and never affects mail delivery.

## Health checks

The five cards under **Health checks** all work the same way and expose the same controls: an **on/off switch** in the card header, a
**check interval**, and, where it applies, a **threshold** for what counts as a problem. All three
take effect without restarting the service.

How often a detected problem turns into an *email* is deliberately **not** set here. That is one
shared setting for all monitors, on the [Notifications](notifications.md) page under
**Reminders and all-clear**.

## Certificate expiry

Warns before a certificate (the TLS listener certificate or the Graph sign-in certificate)
expires, so you can renew in time.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Certificate expiry (switch) | On | — | Master switch for the certificate check. |
| Check interval (hours) | `24` | 1–168 | How often the certificate store is inspected. |
| Warning threshold (days) | `14` | 1–60 | Raise a notification when a certificate expires within this many days. |

## Disk space

Warns when the drive holding GraphMailer's data is running low. This matters because accepted mail is
queued to disk.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Disk space (switch) | On | — | Master switch for the disk space check. |
| Check interval (minutes) | `60` | 1–1440 | How often free disk space is measured. |
| Warning threshold (%) | `10` | 1–100 | Notify when free disk space falls below this percentage. |

## Port connectivity

Periodically opens a TCP connection to each configured SMTP listener port to confirm it is actually
accepting connections.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Port connectivity (switch) | On | — | Master switch for the port check. |
| Check interval (minutes) | `5` | 1–1440 | How often each listener port is probed. |
| Outage threshold (minutes) | `10` | 1–1440 | How long a port must stay unreachable before it is reported. Keeps a brief service restart from raising an alert. |

## Mail queue

Watches the queue itself. The service can keep running while mail stops leaving: queue processing
has stopped after an unexpected error, or Microsoft 365 keeps refusing or throttling the mail.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Mail queue (switch) | On | — | Master switch for the queue check. |
| Check interval (minutes) | `5` | 1–1440 | How often the queue is checked. |
| Maximum wait (minutes) | `60` | 5–10080 | Report mail that has waited in the queue longer than this, counted from when it was received. |

The check reports two problems, as the *Mail queue not moving* [notification](notifications.md):

- **Queue processing has stopped:** no sign of activity for 20 minutes. One send can take up to 15
  minutes (a large attachment), so a shorter gap is never reported. Restart the service and check
  the error log.
- **Mail is waiting in the queue:** at least one message has waited longer than *Maximum wait*.
  The [Messages](../monitoring/messages.md) page shows the last error of each message.

Both are also logged as an error, once each time the problem starts.

## Graph API

Periodically signs in to the Graph API to confirm the credentials still work and the
required permissions are present.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Graph API (switch) | On | — | Master switch for the Graph check. |
| Check interval (minutes) | `15` | 1–1440 | How often the Graph connection is verified. |

> [!TIP]
> This check is what warns you when admin consent was revoked, a client secret expired, or a
> permission is missing, long before users notice mail failing. Keep it enabled.

## Mail statistics

Records mail and performance statistics to the local database that feeds the
[Metrics](../monitoring/metrics.md) page and the scheduled report. Since 1.6.0 it also records the
history of every message for the timeline on the [Messages](../monitoring/messages.md) page, kept
for the same retention.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Mail statistics (switch) | On | — | Master switch for statistics recording. |
| Retention (days) | `90` | 1–3650 | How long records are kept before automatic cleanup. |
| Cleanup interval (hours) | `24` | 1–168 | How often expired records are removed. |

## Performance samples

Periodically samples the service's resource usage (memory, CPU, disk) into the statistics database.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Performance samples (switch) | On | — | Master switch for resource sampling. |
| Memory sample interval (seconds) | `60` | 10–3600 | How often working-set memory is recorded. |
| CPU sample interval (seconds) | `60` | 10–3600 | How often CPU usage is recorded. |
| Disk sample interval (seconds) | `300` | 10–86400 | How often disk usage is recorded. |

## Logging

| Setting | Default | Meaning |
|---|---|---|
| Log level | `Information` | Minimum level written to the log files. Lower it to `Debug` for detailed per-request troubleshooting; raise it to `Warning` to log only problems. |
| Log retention (days) | `7` | How long `graphmailer-*.log` is kept, 1–3650 days. Config key `LogFiles.RetentionDays`. |
| Error log retention (days) | `30` | How long `error-*.log` (errors only) is kept, 1–3650 days. Config key `LogFiles.ErrorRetentionDays`. |
| Subject and recipients in the log | Off (on for installations updated from 1.7.1 or older) | On: the *Queued* and *Delivered* lines name the subject and every recipient address. Off: they name the sender and the number of recipients only. The [Messages](../monitoring/messages.md) page shows the full details either way. Applies right away. Config key `LogFiles.MessageDetails`. |

> [!NOTE]
> The log level and *Subject and recipients in the log* change **immediately**, no restart needed. Microsoft and System framework logs are
> always kept at `Warning` regardless of this setting, to keep the logs readable. View the files on
> the [Logs](../monitoring/logs.md) page.

> [!NOTE]
> The **retention** settings take effect after a **service restart**. A log file older than the
> retention is deleted when the log rolls over to the next day, so on a quiet error log an old file
> can stay until the next error is written. As a guard against a log flood filling the disk, at most
> four files per retained day are kept (a day that exceeds 100 MB continues in `_001`, `_002` …).
>
> The retention covers the service logs only. The message history on the
> [Messages](../monitoring/messages.md) page follows the mail statistics
> retention above, and the `.eml` files follow the retention on the
> [Mail queue](mail-queue.md) page.

## Related

- [Notifications](notifications.md): where alerts from these checks are delivered
- [Metrics](../monitoring/metrics.md): the statistics this page records
- [Logs](../monitoring/logs.md): the log files the log level and retention control
