# SMTP users

This is **Mail reception › SMTP users** in the Configuration Tool. It holds the accounts that clients
use to authenticate (SMTP AUTH) before they may submit mail.

> [!NOTE]
> Changes on this page apply to the running service **without a restart**. They affect mail
> accepted after you save.

Accounts that clients use to authenticate (SMTP AUTH). Whether authentication is offered or
demanded is set per listener under [Listeners](listeners.md) (Auth = `None` /
`Optional` / `Required`).

Select one or more rows with the check boxes on the left. The bar above the list has **Add**, **Edit** (one row, or double-click it) and **Remove** (all selected rows); **Enable** / **Disable** switch all selected accounts. Each user has:

| Field | Meaning |
|---|---|
| Enabled | Turn the account on/off without deleting it. |
| Username | The SMTP login name. |
| Password | The login password. Only a salted hash of it is stored (`PBKDF2$…`), so it cannot be read back, by this tool or by anyone who gets hold of the configuration. |
| Display Name | A free-text label for your reference. |
| Allowed MAIL FROM | Optional comma-separated addresses or `@domain` patterns this user may send from. Empty = any sender address. |

When you **edit** a user, the password boxes are empty: a saved password cannot be shown. Leave
them empty to keep it, or type a new one to replace it. If a device's password is lost, set a new
one here and on the device.

> [!NOTE]
> Versions before 1.7.1 stored the password encrypted (`ENC[…]`) instead. The update converts every
> stored password to a hash at its first start; devices keep signing in with the password they
> have. The configuration backup taken before that conversion (`config\backups`) still holds the
> encrypted values and is what an older version would need.

## Capturing a password instead of typing it

When adding a user you can tick **“Capture password on next SMTP login”** instead of entering a
password. The service then accepts **any** password on that user's first login, stores its
hash, and uses it from then on. This is handy when the connecting application already has a
password configured that you do not want to retype.

Capture stays armed for **60 minutes** after you save. The list shows until when. If the
application has not signed in by then, capture switches itself off, the user cannot sign in, and
the log says so; edit the user and tick the box again to open a new 60 minutes. A user that was
already waiting for capture when GraphMailer was updated gets 24 hours from the first start of the
new version.

> [!CAUTION]
> While capture is armed, the **first** login for that user succeeds with any password, from any
> address that may connect. Make sure
> the intended application connects before anyone else could, and confirm in the
> [Logs](../monitoring/logs.md) that the expected client authenticated.

> [!NOTE]
> A red warning icon next to a user means its stored password could not be decrypted with the
> current key (for example after restoring config to a different machine). Edit the user, re-enter
> the password, and save to fix it.

## Related

- [Listeners](listeners.md) — where per-listener authentication is enabled
- [Sender and recipient lists](sender-lists.md) — which addresses may be used
- [IP Filtering](ip-filtering.md) — network-level access control
