# Troubleshooting

Common symptoms and what to do about them. The [Logs](../monitoring/logs.md) page is almost
always the fastest way to find the concrete reason. GraphMailer logs *why* it rejected or failed a
message at **Warning** level or above.

> [!TIP]
> Start here: open **Logs**, filter to **Warning and above**, and search for the affected sender or recipient
> address. Most answers below come straight from that log line.

## Mail is accepted but never delivered

The message sits in the queue, or eventually lands in **failed**.

- **Microsoft 365 not connected.** Until the [Entra / Graph Setup](../getting-started/entra-setup.md)
  is complete and admin consent is granted, every delivery attempt fails. Check the **Delivery** area under **System health** on the **Status** page.
- **Admin consent not granted.** The app can sign in but has no permission to send. Re-run the setup
  with an administrator who can grant consent.
- **Outage within the retry window.** A transient Microsoft 365 / network problem is normal. The
  message is retried until the expiration window elapses (default 24 h). It only fails permanently
  after that. See [Mail queue](../configuration/mail-queue.md).

## One sender is delayed (mailbox throttled)

Mail from one sender address stays in the queue for a long time while all other senders are
delivered normally. The log shows *“Mailbox … is throttled by Exchange Online”* with an error code
such as `ErrorDirectoryConcurrencyLimit` or `CommandConcurrencyLimitReached`, or *“Mailbox … is
temporarily unavailable in Exchange Online”* with a code such as `MailboxInfoStale`.

Exchange Online limits how many requests one mailbox handles at the same time. GraphMailer sends one
message at a time, so on its own it stays well below that limit. When the limit is reached anyway,
something else is loading the mailbox. GraphMailer holds that sender's mail back and retries at the
time Microsoft 365 names in its `Retry-After` header, or on the normal
[retry schedule](../configuration/mail-queue.md#throttled-sender-mailboxes) if it names none. No mail
is lost within the expiration window.

A single *temporarily unavailable* warning followed shortly by *“Mailbox … accepts mail again”* is a
short-lived Exchange Online condition and needs no action. If the hold lasts 15 minutes or more,
GraphMailer logs *“Mailbox … has not accepted mail for …”*.

If it keeps happening, look at the mailbox in Microsoft 365:

- **Other clients and apps** using the same mailbox: many Outlook users with full access to a shared
  mailbox, mobile devices, ERP or line-of-business software connecting via EWS, IMAP or Graph,
  backup and archiving tools, Power Automate flows.
- **Mailbox size and folder item counts** (`Get-MailboxStatistics`, `Get-MailboxFolderStatistics`),
  in particular a very large *Sent Items* folder.
- **Microsoft 365 Service health** for Exchange Online incidents at that time.

If the cause is not on your side, open a Microsoft support case and include the `RequestId` values
from the GraphMailer log.

### Collecting diagnostics

Every rejection is logged as a warning that includes the response headers Microsoft support asks for:
`Retry-After`, `client-request-id`, `Date` and `x-ms-ags-diagnostic`. The last one names the Exchange
Online datacenter and server that handled the request. The `client-request-id` of every delivery
request is the message's **queue id** (the file name in `mail\queue\`, in GUID form), so Microsoft can
find all attempts of one message from that id alone.

To also see the size, timing and outcome of every single Graph request, raise the log level for the
delivery components only. The global *Debug* level would also log every SMTP session and health
probe. Add this to the configuration file `graphmailer.json`, next to the `MinimumLevel` value the Configuration Tool writes, and
restart the GraphMailer service:

```json
"Serilog": {
  "MinimumLevel": {
    "Default": "Information",
    "Override": {
      "GraphMailer.Service.Services.GraphApiClient": "Debug",
      "GraphMailer.Service.Services.QueueProcessor": "Debug"
    }
  }
}
```

The log then shows, per message, the mailbox, size, attachments and whether a copy is saved to
*Sent Items*, followed by one line per Graph request with its duration and result. Remove the
`Override` block again once the diagnosis is complete.

## `MailboxNotEnabledForRESTAPI`

The sender passes validation but delivery fails with this error.

> [!NOTE]
> This means the **From** address has no Exchange Online mailbox, typically an on-premises user in a
> hybrid tenant. Microsoft 365 cannot send on its behalf. This is a Microsoft 365 limitation, not a
> GraphMailer defect. Use a sender address that has an Exchange Online mailbox.

If the sender is a **distribution list, a mail-enabled public folder or a mail user**, this is
expected, none of them owns a mailbox. Turn on **Sender routing** under
[Delivery › Sender routing](../configuration/sender-routing.md) to send their mail through a relay mailbox
while keeping the original From.

## A sender validation option seems to do nothing

You switched on *Accept groups, public folders and mail users as senders*, but they are still
rejected.

First check that a **relay mailbox** is set under *Sender routing*. The option stays disabled
without one, because accepting a sender you cannot deliver only turns a clean `550` into a
delayed non-delivery report.

Otherwise: the option needs two Graph permissions that an app registration created before it does not
have.
Run **Sign in and set up** again on the [Graph API page](../configuration/graph-api.md). It keeps
the existing registration and certificate and only adds what is missing. The sync status line on
[Sender validation](../configuration/sender-validation.md) names the missing permission, and the service
log records it as an error.

Nothing else is affected while the permission is missing: users and aliases keep validating, and
anything the directory already knew keeps working.

## Mail from a distribution list or public folder is not sent

Depending on where it fails:

- **Rejected at `MAIL FROM` with `550`**: sender validation does not recognise the address. Enable
  *Accept groups, public folders and mail users as senders*, or add a **route** naming the address;
  both are under [Sender routing](../configuration/sender-routing.md). Use **Show senders**
  there to see what the last sync actually recognised.
- **Accepted, then stuck in the queue with `ErrorSendAsDenied`**: the relay mailbox is not allowed
  to send as that object. The log names the exact `Add-RecipientPermission` command; the **Generate
  script** button produces it too. Exchange needs **up to an hour** to apply the grant,
  after which the queued mail goes out on its own.
- **Accepted, then failed with `554 5.2.252 SendAsDenied`**: the From address is outside your
  accepted domains (typical for a mail user pointing at an external address). No permission can
  authorise that; it is spoofing protection.

## Mail from a sender is rejected at submission

The client gets a rejection during the SMTP conversation.

- **Sender not allowed.** Check the **Allowed senders** and **Blocked senders** lists under
  [Sender lists](../configuration/sender-lists.md).
- **Sender not in the tenant.** If Microsoft 365 sender validation is on, an unknown From address is
  rejected with `550`. Confirm the address exists (a mailbox or alias) in your tenant.
- **From address the tenant doesn't own.** The From must resolve to a real mailbox or alias in your
  tenant, see the [Quickstart](../getting-started/quickstart.md).

## A client cannot connect at all

- **Not on the allowed list.** While the **Allowed IP addresses** list has entries, only listed addresses and ranges may connect. Add the
  client's IP on [IP filtering](../configuration/ip-filtering.md).
- **Automatically blocked.** Repeated failures (for example a wrong password) get an IP address temporarily blocked.
  Check **Blocked right now**, fix the cause and wait for the block to end, or restart the service to drop it at once.
- **Wrong port or encryption.** Confirm the client uses a configured listener port and the matching
  encryption (unencrypted 25, STARTTLS 587, Implicit TLS 465). See [Listeners](../configuration/listeners.md).
- **Service stopped.** Check the service state on the [Status](../monitoring/status.md) page.

## Sign-in keeps failing

> [!NOTE]
> For privacy, the SMTP response to the client is intentionally generic. It never reveals whether
> the username, password, or account state was the problem. The **real reason is in the
> [Logs](../monitoring/logs.md)** (unknown user / wrong password / disabled). Look there.

Also check the user is **Enabled** and the password is correct under
[SMTP users](../configuration/smtp-users.md).

## Connections are not encrypted even though TLS is configured

> [!WARNING]
> If a TLS listener has no usable certificate, GraphMailer logs an **error** and falls back to
> **unencrypted** SMTP on that port to keep mail flowing. Fix the certificate on
> [Certificate](../configuration/certificate.md) (select one, or create a self-signed one) and
> restart the service. Watch the [Logs](../monitoring/logs.md) for the certificate error.

## A stored secret shows as blank / a red warning appears

A secret could not be read with the key of this server, which is common after restoring the configuration on a
different server. Re-enter the affected secret (on [Graph API](../configuration/graph-api.md) or
[SMTP users](../configuration/smtp-users.md)) and save. The **Configuration** area on
[Status](../monitoring/status.md) names the affected secrets.

## A setting I changed had no effect

Some settings need a restart: **listeners, the server name in the greeting, the maximum message size, the TLS
certificate, the mail folder, and the polling interval.** The Configuration Tool shows *Restart the service to apply the saved changes*.
Restart from the [Status](../monitoring/status.md) page. Everything else applies
immediately.

## Notifications or reports are not arriving

- A **sender address** must be set and a **recipient** added on
  [Notifications](../configuration/notifications.md).
- The Graph connection must be working (notifications go through Microsoft 365 too).
- The specific event/report must be enabled.

## Malware scanning shows as unavailable

The [Malware scan](../configuration/malware-scan.md) page reports no AMSI provider, and the log
carries `[MalwareScan] No AMSI provider is registered on this machine`.

Check what is registered:

```powershell
$ids = (Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\AMSI\Providers').PSChildName
$ids | ForEach-Object { Get-ChildItem "HKLM:\SOFTWARE\Classes\CLSID\$_" | Format-Table -AutoSize }
```

- **Nothing listed**: no antivirus product on this server offers an AMSI provider. Microsoft
  Defender registers one automatically; some third-party products do not. Scanning stays inactive
  until one exists.
- **Listed but nothing is ever detected**: the provider may not be loading. Since Windows 10 1903
  an unsigned provider DLL can be rejected by Windows; look for Code Integrity events in
  *Applications and Services Logs › Microsoft › Windows › Code Integrity › Operational*.

> [!WARNING]
> Do **not** add `GraphMailer.exe` as an antivirus process exclusion to silence a false positive.
> That disables scanning for the whole service. Allow the specific attachment by its hash on the
> Malware scan page, or allow the specific detection in your antivirus product. With Defender via
> `Add-MpPreference -ThreatIDDefaultAction_Ids <id> -ThreatIDDefaultAction_Actions Allow`.

## A message was rejected with "content failed malware scan"

The message was flagged and the scan mode is **Enforce**. Nothing was stored, so it cannot be
released. The sender has to send it again after the content is allowed.

Open **Recent detections** on the **Malware scan** page to see what was found. If it is a false positive in an
attachment, select it and choose **Allow attachment**, then save. A detection in the message
**body** carries no hash and cannot be allowed; the scan bypass is the only option there.

## Related

- [Logs](../monitoring/logs.md) · [Messages](../monitoring/messages.md) · [Status](../monitoring/status.md)
- [FAQ](faq.md) · [Glossary](glossary.md)
