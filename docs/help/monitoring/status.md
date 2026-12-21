# Status

This is the **Status** page. The dashboard you land on when you open the Configuration Tool. It
gives an at-a-glance view of how GraphMailer is doing right now and lets you start, stop, and manage
the Windows service.

![The Status page: today's tiles, service control and the system health areas](../assets/screenshots/overview.png)

> [!NOTE]
> This page is **read-only monitoring** plus service control. It does not change any configuration.

## Get started

While the first setup is not complete, the page starts with **Get started**: five steps in the
order that works best. Each shows *Done* or *To do*, and **Set up** opens the page for it (the next
open step is highlighted). The card disappears when every step is done.

| Step | Done when |
|---|---|
| 1. Graph API | Tenant ID, client ID and a client secret or certificate are entered. |
| 2. Certificate | A certificate is selected, or no listener uses TLS. |
| 3. Listeners | At least one listener is turned on. |
| 4. SMTP users | At least one account is turned on, or no listener requires sign-in. |
| 5. Service | The service is installed and running. |

## Today

Five tiles across the top summarise current activity:

| Tile | Shows |
|---|---|
| Sent today | Messages successfully sent to Microsoft 365 today. |
| In queue | Messages currently waiting in the queue to be delivered. |
| Failed today | Messages that failed delivery today. Select the tile to open them on the Messages page. |
| Malware | Messages the malware scan blocked today. |
| Uptime | How long the service has been running. |

## Service

A status badge shows whether the service is **Running**, **Stopped**, or another state, with buttons
to manage it:

| Button | Action |
|---|---|
| Start / Stop / Restart | Control the running Windows service. |
| Install / Uninstall | Register or remove the GraphMailer Windows service. |
| Use its own account… / Back to LocalSystem… | Change the Windows account the service runs under. See [Service account](../configuration/service-account.md). |

> [!TIP]
> Use **Restart** here after changing any restart-required setting (listeners, TLS certificate,
> mail folder, polling interval). The Configuration Tool shows
> *Restart the service to apply the saved changes* to remind you.

> [!IMPORTANT]
> The Configuration Tool runs elevated so it can control the service. Stopping the service stops
> **all** mail relaying: connecting applications will be unable to send until it is running again
> (their mail is typically retried on their side, not queued by GraphMailer while it is down).

The installed version and the software update check are on the [About](../reference/about.md) page.

## System health

The same self-checks that are configured on the [Monitoring](../configuration/monitoring.md) page,
grouped into four areas: **Mail reception** (service, listeners, TLS certificate), **Delivery**
(Graph permissions, last delivery, failed messages), **Configuration** (stored secrets) and **Server**
(disk space and the remaining checks). Each area tile shows the worst state of its checks:
*Healthy*, *Attention*, *Problem* or *Not checked*.

The checks follow the saved configuration: they count the messages in the configured
[mail folder](../configuration/mail-queue.md#folders), and the disk space and TLS certificate checks
warn at the thresholds set on the [Monitoring](../configuration/monitoring.md) page, the same values
the service alerts on. Disk space below half the threshold counts as a problem, and so does less
free space than the [disk space reserve](../configuration/mail-queue.md#disk-space-reserve), below
which new mail is refused. Mail that has waited longer than the
[mail queue check](../configuration/monitoring.md#mail-queue) allows needs attention.

Below the tiles there is one card for every check that needs attention: what is wrong, what to do,
and a **Resolve** button that opens the page where you fix it (highlighted for errors). For failed
or waiting messages it opens the Messages page with the *Failed* or *Queue* filter already set. Checks that
passed are folded into **Checks passed** at the bottom; open it to see them, aligned by area.

> [!IMPORTANT]
> The **Graph certificate** check matters more than it looks. When the sign-in method is a certificate
> and that certificate expires, GraphMailer cannot obtain a token, delivery stops
> and no [notification email](../configuration/notifications.md) can be sent about it, because
> sending one would need the very certificate that just lapsed. This check and the log are the only
> places the condition shows up.

The **Graph permissions** check answers the notification email *"Graph application permissions are
missing"*. It asks Entra ID for an app-only token and reads which application permissions that token
actually carries, then compares them with what your configuration needs. So it reports the same gap
the service messages about, and names the permissions that are absent. An upgrade is the usual reason
for it to report a problem: a new GraphMailer version can need a permission your app registration was never
granted. The fix is on the [Graph API](../configuration/graph-api.md) page.

Note the difference between this check and **Last delivery** next to it: Last delivery reports when mail
last went out, which stays green while a directory permission is missing. The check shows *Unknown*
when the question cannot be answered at all (no credentials configured, no network), because that
is not evidence of a gap.

## Secrets that cannot be decrypted

If a stored secret cannot be decrypted (for example after restoring the configuration on a different server,
where the encryption key differs), the **Configuration** area reports a problem, the Configuration Tool says so
once when it starts, and the affected page gets a red badge in the sidebar. Re-enter the secret on
its page ([Graph API](../configuration/graph-api.md) or [SMTP users](../configuration/smtp-users.md)) and save to clear it.

## Related

- [Monitoring](../configuration/monitoring.md): configure the checks shown here
- [Metrics](metrics.md): longer-term statistics and trends
- [Logs](logs.md): the detailed event log behind a problem
