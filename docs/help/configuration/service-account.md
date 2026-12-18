# Service account

This is the **Service account** card on the **Status** page of the Configuration Tool. It shows
which Windows account the GraphMailer service runs under and switches between the two that
GraphMailer supports.

| Account | What it may do |
|---|---|
| **LocalSystem** | Everything on this server. Every installation starts with it, and updates keep it. |
| **`NT SERVICE\GraphMailer`** (the service's own account) | Only what it is granted by name: GraphMailer's data folder, its key store and the private keys of its certificates. It has no password to manage and cannot be used to sign in. |

The service receives mail from the network and takes it apart: addresses, headers, attachments. A
flaw in that handling would give an attacker the rights of the service. As LocalSystem that is the
whole server; under its own account it is GraphMailer's own data. Switching is recommended, and
the [Recommendations](../monitoring/recommendations.md) page lists it until it is done.

## Switching to the service's own account

Choose **Use its own account…**. Before anything is changed, the Configuration Tool checks what
the service needs and prepares what belongs to GraphMailer:

| Check | What happens |
|---|---|
| Data folder and key store | `C:\ProgramData\GraphMailer` and `HKLM\SOFTWARE\GraphMailer` already grant the service account access; this is verified and repaired if needed. |
| TLS certificate | The service account is given read access to the private key of every valid certificate the [Certificate](certificate.md) selection matches. |
| Graph client certificate | The same for the certificate GraphMailer signs in to Microsoft 365 with. |
| Mail folder, backup folder | Only when they lie outside the data folder. GraphMailer does not change folders it does not own: if the service account cannot write there, the switch is not offered and the message says which folder needs `Modify` for `NT SERVICE\GraphMailer`. |

The result is shown, and after your confirmation the service is stopped, set to the new account and
started again. Mail reception is interrupted for about half a minute.

> [!NOTE]
> If the service does not start under its own account, or stops again within a few seconds, the
> Configuration Tool sets it back to LocalSystem and starts it again by itself. The steps are in
> `logs\configtool-*.log`, the reason in the service log.

**Back to LocalSystem…** on the same card reverses the switch at any time.

## What to keep in mind afterwards

- **New certificates.** A certificate created in the Configuration Tool is usable by the service
  right away. A certificate from elsewhere (your CA, an ACME client) is not: its private key is
  readable by SYSTEM and administrators only. After each renewal, grant the new key in
  `certlm.msc` (**All Tasks › Manage Private Keys**, read access for `NT SERVICE\GraphMailer`), or
  let your renewal tool do it.
  Without it the service logs *"Private key … is not accessible to the service account"* and the
  encrypted listeners do not start.
- **Folders on other drives or shares.** When you move the mail or backup folder later, grant the
  service account `Modify` there. On a network share the service appears as this computer's
  account, as it does as LocalSystem.
- **Updates keep the account.** Setup reads the account the service is registered with and
  registers it the same way. An account set by hand in `services.msc` (a domain account, for
  example) cannot be kept, because setup does not know its password; the service is then
  registered as LocalSystem again.
- **Unattended installation.** `msiexec … SERVICEACCOUNT="NT SERVICE\GraphMailer"` registers the
  service under its own account from the start. On a new installation this only works when no
  certificate from elsewhere is needed, because nothing has granted its key yet.

## Related

- [Status](../monitoring/status.md) — where the card is
- [Certificate](certificate.md) — the TLS certificate the service needs to read
- [Recommendations](../monitoring/recommendations.md)
