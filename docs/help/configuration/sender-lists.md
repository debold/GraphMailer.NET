# Sender and recipient lists

These are **Senders and content › Sender lists** and **Recipient lists** in the Configuration Tool.
They decide which sender addresses (`MAIL FROM`) and recipient addresses (`RCPT TO`) GraphMailer accepts.

> [!NOTE]
> Changes on this page apply to the running service **without a restart**. They affect mail
> accepted after you save.

## Allowed and blocked senders

Control which sender addresses are accepted:

- **Allowed senders**: if the list is **empty, all** senders are allowed. If it has
  entries, only matching addresses or domains may send.
- **Blocked senders**: addresses or domains that are **always rejected**, even when they are on the
  allowed list.

Entries can be a full address (`app@corp.com`) or a domain (`@corp.com`).

## Allowed and blocked recipients

The same model applied to the recipient address:

- **Allowed recipients**: while the list is empty, mail may go to any recipient; otherwise only to matching recipients.
- **Blocked recipients**: always rejected, even when they are on the allowed list.

> [!TIP]
> A common pattern for an internal relay: leave senders and recipients open and rely on
> [IP filtering](ip-filtering.md) plus SMTP users that sign in, then add a blocked list only if you
> need to stop a specific address.

## Related

- [Sender validation](sender-validation.md): check senders against your Microsoft 365 tenant
- [SMTP users](smtp-users.md): the addresses each user may send as
- [IP filtering](ip-filtering.md): network-level access control
