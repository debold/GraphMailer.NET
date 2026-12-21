# Listeners

This is **Mail reception › Listeners** in the Configuration Tool. It controls how applications connect
to GraphMailer over SMTP: which ports it listens on, whether those connections are encrypted and
whether they ask for a sign-in, plus the size, recipient and time limits of a session.

> [!IMPORTANT]
> Every setting on this page takes effect only after the service **restarts**. After you save changes here, the Configuration
> Tool shows *Restart the service to apply the saved changes*. Mail already accepted is not
> affected by the restart.

## Ports

A *listener* is one TCP port GraphMailer accepts mail on. A fresh install starts with three,
matching the industry-standard SMTP ports:

| Port | Description | Encryption | Sign-in | Purpose |
|---|---|---|---|---|
| `25` | SMTP (Plain) | None | None | Plain submission from internal apps/devices |
| `465` | SMTPS (Implicit TLS) | Implicit TLS | Optional | Encrypted from the first byte |
| `587` | Submission (STARTTLS) | STARTTLS (required) | Optional | Upgrades to TLS after connecting |

Select one or more rows with the check boxes on the left. The bar above the list has **Add listener**, **Edit** (one row, or double-click it) and **Remove** (all selected rows). Each
listener has these fields:

| Field | Meaning |
|---|---|
| Enabled | When off, the listener is kept in the config but not started. |
| Description | A free-text label shown in the list. No effect on delivery. |
| Port | The TCP port to listen on. |
| Encryption (TLS) | `None` (unencrypted), `STARTTLS (optional)`, `STARTTLS (required)`, or `Implicit TLS`. |
| Sign-in (authentication) | `None`, `Optional`, or `Required`: whether clients may or must sign in. See [SMTP users](smtp-users.md). |

> [!NOTE]
> `STARTTLS (optional)` lets a client choose to encrypt; `STARTTLS (required)` does not accept
> mail until the client upgrades to TLS. `Implicit TLS` expects the connection to be encrypted
> immediately (the classic port 465 behaviour).

With `STARTTLS (required)` a client that sends `MAIL FROM` without having upgraded gets
`530 5.7.0 Must issue a STARTTLS command first`, and the log names the address and the port. Nothing
is accepted in the clear, also not when the listener's certificate is missing.

> [!NOTE]
> **After an update, listeners keep the behaviour they had.** A STARTTLS listener that requires
> a sign-in already rejected a sign-in without TLS and is shown as *required*. Every other
> STARTTLS listener stays *optional*, so that no application that sends without TLS stops working.
> The [Recommendations](../monitoring/recommendations.md) page suggests switching such a listener to *required*; check in the log first that
> every application on that port connects with TLS.

**TLS versions** are not configurable, and deliberately so: encrypted listeners accept **TLS 1.2 and
TLS 1.3**, and nothing older. TLS 1.3 needs Windows Server 2022 / Windows 11 or newer; on earlier
Windows versions the listener offers TLS 1.2 only. GraphMailer does not follow the server's
Schannel settings here. On a server where TLS 1.0 or 1.1 is still switched on for some other
application, the mail listeners stay at 1.2 as their lowest version regardless.

> [!WARNING]
> Unencrypted (`None`) listeners and an `Optional` sign-in rely entirely on the
> allowed IP addresses under [IP filtering](ip-filtering.md) to decide who may relay mail. Only keep port 25
> plain on a trusted internal network. For anything reachable more widely, require TLS and
> a sign-in.

## Limits

| Setting | Default | Notes |
|---|---|---|
| Maximum message size (MB) | `25` | Largest message accepted during SMTP DATA. Range 1–150. |
| Maximum recipients per message | `500` | Most envelope recipients accepted for one message. Range 1–1000. |
| Server name in the greeting | `GraphMailer` | The name announced in the SMTP greeting. Cosmetic, does not affect delivery. |
| Idle timeout (seconds) | `300` | How long the server waits for the client's next command before it closes the connection. Range 30–3600. |
| Session timeout (seconds) | `600` | Longest a session may last in total, from connect to QUIT, including the upload of the message. Range 60–7200, not lower than the idle timeout. |
| Simultaneous connections | `200` | Most SMTP connections open at the same time, over all listeners. Range 0–10000, `0` switches the limit off. |
| Simultaneous connections per address | `50` | Most connections one IP address may hold open at the same time. Range 0–10000, `0` switches the limit off. Not higher than the total. |

The first two limits mirror settings **your tenant owns**, and GraphMailer cannot read them: no Microsoft
Graph permission the service holds exposes them, and one that did would mean granting the relay
tenant-wide Exchange administration rights. So you configure them here to match your tenant.

### Reading your tenant's real values

In [Exchange Online PowerShell](https://learn.microsoft.com/powershell/exchange/connect-to-exchange-online-powershell),
ask the mailbox GraphMailer sends as:

```powershell
Connect-ExchangeOnline
Get-Mailbox relay@contoso.com | Format-List MaxSendSize, RecipientLimits
```

```
MaxSendSize     : 35 MB (36,700,160 bytes)
RecipientLimits : Unlimited
```

- **`MaxSendSize`** is the *Maximum message size* value. Round down to whole MB (for `35 MB` enter `35`).
- **`RecipientLimits`** is the *Maximum recipients per message* value. **`Unlimited` does not mean
  unlimited**, it means the mailbox uses the Exchange Online service default of **500**, so enter
  `500`. A number means the administrator set a custom limit (Microsoft allows 1–1000).

Different senders can have different limits. If GraphMailer relays for several mailboxes, take the
**highest** value of each. For the same reason:

> [!TIP]
> **When unsure, set both higher rather than lower.** Too high only means Exchange rejects the
> message itself. GraphMailer reports the rejection and sends a non-delivery report, and you can correct the
> setting. Too low means GraphMailer rejects mail that your tenant would have accepted, and no
> Exchange setting can rescue it: the sender simply gets a rejection for a message that was fine.

> [!NOTE]
> Microsoft 365 enforces a hard **150 MB** ceiling on message size regardless of `MaxSendSize`, so
> setting the limit higher cannot help, messages above 150 MB are undeliverable via Graph and the
> service warns about it at startup. Internally, messages up to ~3 MB are sent directly; larger ones
> are uploaded in a streaming session.

### Connection limits

The two connection limits keep one misbehaving or hostile client from tying up the service. They
are checked the moment a client connects, before the greeting. A connection over the limit is
answered with `421 4.7.0 Too many connections, try again later` and closed; a well-behaved
application simply tries again. Unlike the other settings on this page, a change to the two limits
applies **without a restart**.

The log reports a rejected connection once per address and minute:

```text
[SmtpGate] Connection from 192.0.2.10 on port 25 refused: too many simultaneous connections from this address (Smtp.MaxConnectionsPerIp)
```

Raise the per-address limit when many applications reach GraphMailer through one address (a NAT
gateway, a load balancer or an application server that sends in parallel) and this line appears
during normal operation. The [Metrics](../monitoring/metrics.md) page counts these under
*Rejections by reason*.

### Timeouts

Both timeouts take effect after a **service restart**. When the server ends a session on one of
them, it first answers `421 4.4.2 … closing connection`, so a well-behaved client treats the
message as temporarily failed and sends it again. A client still uploading a message when the
session limit is reached is disconnected without a reply, and the partial message is discarded.

The log says so at the *Information* level, with the commands the client sent:

```text
[SmtpRelay] Session ended for 192.0.2.10 on port 25: outcome=cancelled, helo=app01, last stage=mail, … commands=HELO,MAIL, messages=none, duration=600000ms, reason=session time limit of 600 s reached (Smtp.SessionTimeoutSeconds) (session 3f2a9c1e)
```

- **Idle timeout.** Some programs open the connection for their next mail early, send HELO and
  MAIL FROM, and only continue once that mail is ready. If such sessions end with
  `reason=idle timeout`, the program waited longer than allowed. Raise the value, and ask the
  program's vendor to open the connection only when the mail is ready.
- **Session timeout.** It also bounds the upload of a large message. Raise it when big attachments
  arrive over slow lines and sessions end with `reason=session time limit`.

> [!IMPORTANT]
> A client that reports a message as sent although the server ended the session never received
> `250` for that message. Look for its sender and time in the log: a `Session ended` line with a
> `reason=` whose session has no `Queued` line (`messages=none`) means the message never reached
> GraphMailer.

## Windows Firewall

Setup creates one inbound rule, **GraphMailer SMTP Relay**. It is bound to the service program and
not to a port, so every listener you add is reachable without another rule.

- A **new installation** limits the rule to networks Windows classifies as *Domain* or *Private*.
- An installation **updated from an earlier version** keeps the rule for all networks, including
  *Public*, so that a server without a domain, which Windows often classifies as public, stays
  reachable. The [Recommendations](../monitoring/recommendations.md) page then suggests limiting it.

The card **Rule created by setup** shows the networks the rule applies to. **Limit to domain and
private** changes it at once, without saving, and later updates keep it that way.

> [!WARNING]
> Check the active network profile before you limit the rule: `Get-NetConnectionProfile` in
> PowerShell. If it says *Public*, devices can no longer reach GraphMailer afterwards. Either
> correct the profile (`Set-NetConnectionProfile -NetworkCategory Private`) or leave the rule as
> it is.

The section is not shown when the rule does not exist, for example when the service was registered
without setup. To choose the profiles during an unattended installation, pass `FWPROFILES` to
`msiexec` (1 = domain, 2 = private, 4 = public, added up; `FWPROFILES=7` for all three).

## Related

- [Certificate](certificate.md): the TLS certificate the encrypted listeners present
- [SMTP users](smtp-users.md): the accounts that sign in on these listeners
- [IP filtering](ip-filtering.md): which networks may connect at all
