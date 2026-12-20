# Metrics

This is the **Metrics** page. It shows mail-traffic statistics and resource usage recorded over time,
so you can see trends and spot problems building up, including behaviour that is hard to see in the
logs, such as clients that connect and disconnect without sending mail. The data comes from the local
statistics database and is the same data the scheduled
[report](../configuration/notifications.md) is built from.

The page is split into five tabs (**Overview**, **Reception**, **Delivery**, **End-to-end** and
**Server**) with one **time range** selector (last 24 hours, 7, 30 or 90 days) that
applies to all tabs. The page reloads itself every few seconds while it is open, so there is nothing
to refresh by hand.

![The Metrics page, Overview tab: summary cards, the Mail Flow per Day chart, and volume/latency tiles](../assets/screenshots/metrics.png)

> [!NOTE]
> This page is **read-only**. What is recorded (and for how long) is controlled by *Mail statistics*
> and *Performance samples* on the [Monitoring](../configuration/monitoring.md) page.

## Overview

The combined picture of the selected time range:

| Card | Shows |
|---|---|
| Received | Messages accepted over SMTP. |
| Delivered | Messages delivered to Microsoft 365 via the Graph API. |
| Failed | Permanently failed messages (with the permanently-rejected share). |
| Success rate | Delivered / (delivered + failed). |
| Volume | Total delivered bytes and average message size. |
| Avg. delivery time | Average and maximum time to hand a message to Microsoft 365. |
| Unique senders | Distinct From addresses, plus the most active one. |
| Queued now | Messages currently waiting in the mail queue. |

**Mail flow per day** charts delivered and failed messages per day (per hour in the 24h range).

> [!TIP]
> To follow a single message (when it arrived, how it was received, each delivery attempt and the
> result), open it on the [Messages](messages.md) page.

## Reception

How the SMTP side of the relay is being used:

| Card | Shows |
|---|---|
| Sessions | SMTP connections in the range (the service's own health probes are excluded). |
| Aborted | Sessions the client dropped without saying QUIT, and their share. |
| Rejected | Commands/connections rejected by filters, sign-in or policy. |
| Encrypted / Signed in | How many sessions were encrypted and how many signed in. |

- **Aborted sessions by last stage**: at which protocol stage clients disconnect (before HELO,
  after EHLO, after AUTH, after MAIL/RCPT, …). Many aborts right after AUTH are the typical
  fingerprint of a monitoring system checking the relay.
- **Rejections by reason**: IP address blocked or not allowed, blocked after repeated failures, failed
  sign-in, blocked sender or recipient, size limit, and more. A message rejected by a rule
  appears here as *Rejected by a message rule*; a discarded one does not, because the sending
  application was told it was accepted.
- **Message rules**: how often each rule fired, split by mode. *Changed*, *Rejected* and
  *Discarded* are what the rule did; *No effect* counts a rule that matched but whose actions
  could not run, such as a body change on a signed message. Hits from rules in audit mode are
  called out separately. Those messages were relayed unchanged. See
  [Message rules](../configuration/message-rules.md).
- **Top client hosts**: sessions, aborted sessions and delivered messages per client IP, for the ten
  busiest hosts. Hosts with a high aborted share are flagged as possible monitoring probes. If more
  hosts were seen, a line below the table says how many are not shown.
- **Per listener**: sessions, messages, encrypted and signed-in share per configured listener port, plus the
  average recipients per message (To/CC/BCC) and the share of messages with attachments.

## Delivery

How messages leave the relay towards Microsoft 365:

| Card | Shows |
|---|---|
| Delivered | Messages delivered via the Graph API. |
| Avg. delivery time | Average and maximum Graph send duration. |
| First-try rate | Share of messages delivered on the first attempt. |
| Retries per message | Average retries across all delivered messages. |

- **Delivery attempts until success**: how many messages needed 1, 2, 3 or more attempts.
- **Delivery method**: direct `sendMail` versus draft + upload session (used for attachments
  ≥ 3 MB).
- **Top failure causes**: the ten most frequent Graph errors, grouped. If more distinct causes
  occurred, a line below the table says how many are not shown.

## End-to-end

The complete journey from SMTP receipt to Graph delivery:

| Card | Shows |
|---|---|
| Avg. time in queue / Time in queue (95 %) / Longest time in queue | Time between SMTP receipt and delivery. |
| First-try rate | Share of messages delivered on the first attempt. |

- **Message funnel**: what became of the received messages: delivered, failed or still queued.
- **Permanent failures**: messages rejected permanently by Graph versus messages that expired
  after the retry window.

## Server

The latest sampled **Memory**, **CPU** and **Disk free** values with trend charts over the selected
time range, plus the on-disk size of the statistics database.

> [!NOTE]
> If the charts are empty and you see *No performance data yet*, performance sampling is turned
> off. Switch on **Performance samples** on the [Monitoring](../configuration/monitoring.md)
> page to start recording memory, CPU and disk usage.

> [!NOTE]
> If you see *No data yet*, the service has not handled any messages yet, or
> **Mail statistics** is switched off on the Monitoring page. Session and rejection statistics start
> being recorded after the first service start with version 1.3 or later.

## Related

- [Monitoring](../configuration/monitoring.md): what is recorded and for how long
- [Messages](messages.md): the actual queued / sent / failed message files
- [Notifications](../configuration/notifications.md): the scheduled report built from this data
