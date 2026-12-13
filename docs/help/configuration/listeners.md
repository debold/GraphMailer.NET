# Listeners

This is **Mail reception › Listeners** in the Configuration Tool. It controls how applications connect
to GraphMailer over SMTP: which ports it listens on, whether those connections are encrypted and
whether they ask for authentication, plus the size, recipient and time limits of a session.

> [!IMPORTANT]
> Every setting on this page takes effect only after the service **restarts**. The Configuration
> Tool shows a *“Restart required”* badge after you save changes here. Mail already accepted is not
> affected by the restart.

## SMTP Listeners

A *listener* is one TCP port GraphMailer accepts mail on. A fresh install starts with three,
matching the industry-standard SMTP ports:

| Port | Description | TLS Mode | Auth | Purpose |
|---|---|---|---|---|
| `25` | SMTP (Plain) | None | None | Plain submission from internal apps/devices |
| `465` | SMTPS (Implicit TLS) | Implicit TLS | Optional | Encrypted from the first byte |
| `587` | Submission (STARTTLS) | STARTTLS | Optional | Upgrades to TLS after connecting |

Select one or more rows with the check boxes on the left. The bar above the list has **Add**, **Edit** (one row, or double-click it) and **Remove** (all selected rows). Each
listener has these fields:

| Field | Meaning |
|---|---|
| Enabled | When off, the listener is kept in the config but not started. |
| Description | A free-text label shown in the list — no effect on delivery. |
| Port | The TCP port to listen on. |
| TLS Mode | `None` (plaintext), `STARTTLS (optional)`, `STARTTLS (required)`, or `Implicit TLS`. |
| Authentication | `None`, `Optional`, or `Required` — whether clients may / must sign in. See [SMTP users](smtp-users.md). |

> [!NOTE]
> `STARTTLS (optional)` lets a client choose to encrypt; `STARTTLS (required)` refuses to accept
> mail until the client upgrades to TLS. `Implicit TLS` expects the connection to be encrypted
> immediately (the classic port 465 behaviour).

**TLS versions** are not configurable, and deliberately so: encrypted listeners accept **TLS 1.2 and
TLS 1.3**, and nothing older. TLS 1.3 needs Windows Server 2022 / Windows 11 or newer; on earlier
Windows versions the listener offers TLS 1.2 only. GraphMailer does not follow the machine's
Schannel settings here — on a server where TLS 1.0 or 1.1 is still switched on for some other
application, the mail listeners stay at 1.2 as their lowest version regardless.

> [!WARNING]
> Plaintext (`None`) listeners and `Optional` authentication rely entirely on the
> [IP Filtering](ip-filtering.md) allow-list to decide who may relay mail. Only keep port 25
> plain on a trusted internal network. For anything reachable more widely, require TLS and
> authentication.

## Limits

| Setting | Default | Notes |
|---|---|---|
| Max message size (MB) | `25` | Largest message accepted during SMTP DATA. Range 1–150. |
| Max recipients per message | `500` | Most envelope recipients accepted for one message. Range 1–1000. |
| SMTP banner | `GraphMailer` | The name announced in the SMTP greeting (EHLO). Cosmetic — does not affect delivery. |
| Idle timeout (seconds) | `300` | How long the server waits for the client's next command before it closes the connection. Range 30–3600. |
| Session timeout (seconds) | `600` | Longest a session may last in total, from connect to QUIT, including the upload of the message. Range 60–7200, not lower than the idle timeout. |

Both limits mirror settings **your tenant owns**, and GraphMailer cannot read them: no Microsoft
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

- **`MaxSendSize`** → the *Max message size* value. Round down to whole MB (`35 MB` → enter `35`).
- **`RecipientLimits`** → the *Max recipients per message* value. **`Unlimited` does not mean
  unlimited** — it means the mailbox uses the Exchange Online service default of **500**, so enter
  `500`. A number means the administrator set a custom limit (Microsoft allows 1–1000).

Different senders can have different limits. If GraphMailer relays for several mailboxes, take the
**highest** value of each — for the same reason:

> [!TIP]
> **When unsure, set both higher rather than lower.** Too high only means Exchange rejects the
> message itself — GraphMailer reports the rejection and sends an NDR, and you can correct the
> setting. Too low means GraphMailer refuses mail that your tenant would have accepted, and no
> Exchange setting can rescue it: the sender simply gets a rejection for a message that was fine.

> [!NOTE]
> Microsoft 365 enforces a hard **150 MB** ceiling on message size regardless of `MaxSendSize`, so
> setting the limit higher cannot help — messages above 150 MB are undeliverable via Graph and the
> service warns about it at startup. Internally, messages up to ~3 MB are sent directly; larger ones
> are uploaded in a streaming session.

### Timeouts

Both timeouts take effect after a **service restart**. When the server ends a session on one of
them, the log says so at the *Information* level, with the commands the client sent:

```text
[SmtpRelay] Session ended for 192.0.2.10 on port 25: outcome=cancelled, helo=app01, last stage=mail, … commands=HELO,MAIL, duration=600000ms, reason=session time limit of 600 s reached (Smtp.SessionTimeoutSeconds)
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
> `reason=` and no `Queued` line before it means the message never reached GraphMailer.

## Related

- [Certificate](certificate.md) — the TLS certificate the encrypted listeners present
- [SMTP users](smtp-users.md) — the accounts that authenticate on these listeners
- [IP Filtering](ip-filtering.md) — which networks may connect at all
