# IP filtering

This is the **IP filtering** page of the Configuration Tool. It controls **which network addresses**
may relay mail through GraphMailer, and automatically blocks IPs that misbehave. For an internal
relay this is the first line of defence, especially for unencrypted listeners that do not ask for
a sign-in.

> [!NOTE]
> Changes on this page apply to the running service **without a restart**.

## Allowed IP addresses

A list of allowed IP addresses or ranges (CIDR), each with an optional comment.

- When the list is **not empty**, **only** listed addresses may send mail. Every other source
  is rejected as soon as it **connects**, with `554 5.7.1 Access denied`, before it can send a
  command or try a password. On an Implicit TLS listener the connection is closed without a reply,
  because nothing readable can be sent before the TLS handshake.
- A fresh install fills the list with the private/internal address space, so internal apps
  work out of the box and the public internet does not:

| Entry | Comment |
|---|---|
| `10.0.0.0/8` | Private network (RFC 1918) |
| `172.16.0.0/12` | Private network (RFC 1918) |
| `192.168.0.0/16` | Private network (RFC 1918) |
| `127.0.0.0/8` | IPv4 loopback |
| `::1/128` | IPv6 loopback |
| `fc00::/7` | IPv6 unique-local (RFC 4193) |
| `fe80::/10` | IPv6 link-local |

Add the specific IP of each relaying application, or keep the broad private ranges if you trust
your whole internal network.

> [!WARNING]
> Removing **all** entries means *no IP restriction at all*: any source that can reach
> the port may attempt to relay. Keep the list filled unless another control (a required sign-in
> on every listener) fully covers access.

## Blocked IP addresses

IP addresses or ranges that are **always rejected** when they connect, even when they are on the allowed list.
Use it to stop a specific problem source.

## Adding an address from the log

Both lists can be filled straight from the [Logs](../monitoring/logs.md) page: right-click a log
entry and pick *Allow &lt;address&gt; (IP filtering)…* or *Block &lt;address&gt; (IP filtering)…*. That switches to this page and
opens the same dialog you get from **Add address**, with the address filled in. So you can widen it
to a CIDR range and add a comment before confirming, and a duplicate is rejected the same way.

The new row is added to the list but **not saved**; press *Save* to apply it. Saving takes effect
without a service restart, but it does not disconnect a session that is already open.

## Automatic blocking

GraphMailer counts failed events (failed sign-ins, filter rejections) per source IP and
temporarily blocks an address that crosses a threshold, basic brute-force / abuse protection.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Failures before blocking | `10` | 1–100 | Failures from one IP within the window before it is blocked. |
| Counting window (minutes) | `10` | 1–1440 | Sliding window in which failures are counted; resets if the threshold is not reached. |
| Block duration (minutes) | `10` | 1–1440 | How long the IP stays blocked; all its connections are rejected until it expires. |

So the default reads: **10 failures within 10 minutes** lead to a block of **10 minutes**.

> [!NOTE]
> A blocked address is rejected as soon as it **connects** (`554 5.7.1 Access denied`), so it cannot
> keep trying passwords during the block. The failure counter is kept per unique IP in memory.
> Blocks do not survive a service restart.

> [!IMPORTANT]
> A monitoring system that only opens the port and expects the `220` greeting must be on the
> allowed list. From an address that is not allowed it now sees `554` instead of the greeting.

## Blocked right now

A view of the addresses blocked **right now**, with the number of failures that triggered the block,
when it started and when it expires. Use **Refresh** to re-read it.

The blocking itself happens inside the service, which passes the current list on whenever an address is blocked or a block expires.
The line above the list tells you how old the information is. If the service is stopped, the list is
empty and says so: nothing is being blocked while it is not running.

> [!NOTE]
> This list is read-only. There is no *Unblock* button. With the default settings a block lasts
> **10 minutes** and then clears itself, and restarting the service drops all blocks immediately
> (the failure counters live in memory). If an address must be let back in right now, restarting the
> service is the way.

> [!TIP]
> If a real application keeps getting blocked, check the [Logs](../monitoring/logs.md) for *why*
> its attempts fail (wrong password, not on the allowed list, rejected sender) and fix that cause, rather
> than waiting out the block repeatedly.

## Related

- [Listeners](listeners.md): listener ports and whether they require a sign-in
- [SMTP users](smtp-users.md) and [sender and recipient lists](sender-lists.md)
- [Logs](../monitoring/logs.md): the reason behind each rejection or block
