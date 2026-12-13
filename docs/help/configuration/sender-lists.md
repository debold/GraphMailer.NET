# Sender and recipient lists

These are **Senders and content › Sender lists** and **Recipient lists** in the Configuration Tool.
They decide which **MAIL FROM** and **RCPT TO** addresses GraphMailer accepts.

> [!NOTE]
> Changes on this page apply to the running service **without a restart**. They affect mail
> accepted after you save.

## Allowed / Blocked Senders

Control which **MAIL FROM** addresses are accepted:

- **Allowed Senders** — if the list is **empty, all** (authenticated) senders are allowed. If it has
  entries, only matching addresses/patterns may send.
- **Blocked Senders** — addresses/patterns that are **always rejected**, evaluated *after* the allow
  list (a block wins).

Entries can be a full address (`app@corp.com`) or a domain pattern (`@corp.com`).

## Allowed / Blocked Recipients

The same model applied to **RCPT TO** (the destination address):

- **Allowed Recipients** — empty = any recipient domain allowed; otherwise only matching recipients.
- **Blocked Recipients** — always rejected, evaluated after the allow list.

> [!TIP]
> A common pattern for an internal relay: leave senders/recipients open and rely on
> [IP Filtering](ip-filtering.md) plus authenticated users, then add a Blocked list only if you
> need to stop a specific address.

## Related

- [Sender validation](sender-validation.md) — check senders against your Microsoft 365 tenant
- [SMTP users](smtp-users.md) — per-user allowed sender addresses
- [IP Filtering](ip-filtering.md) — network-level access control
