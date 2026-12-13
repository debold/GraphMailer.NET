# Sender validation

This is **Senders and content › Sender validation** in the Configuration Tool.

> [!NOTE]
> Changes on this page apply to the running service **without a restart**. They affect mail
> accepted after you save.

Optionally check every **MAIL FROM** against your Microsoft 365 tenant *before* accepting the
message, so an unknown sender is rejected immediately with a `550` instead of failing later at
delivery. Aliases are resolved to the owning mailbox for sending.

| Setting | Default | Notes |
|---|---|---|
| Validate senders against the tenant | Off | Master switch for this feature. |
| Reject when validation is unavailable (fail-closed) | Off (fail-open) | See callout below. |
| Refresh interval (minutes) | `60` | How often the tenant directory is re-synced. Range 1–1440 (24 h). New mailboxes are also found on demand between syncs. |

Only addresses in your tenant's **mail domains** count as senders. This matters in a hybrid setup:
directory synchronisation copies the on-premises address list into Microsoft 365 unchanged, so a
mailbox routinely carries an address in the internal AD namespace (`user@ad.corp.com`) next to its
real ones. Those domains carry no mail — Exchange will not send from them and refuses even a SendAs
grant over one — so they are left out of the directory rather than accepted and rejected later.

Senders that own no mailbox — distribution lists, public folders, mail users — are handled entirely
under [Sender routing](sender-routing.md), including whether validation recognises them.

The **⟲ Sync now** button asks the running service to re-sync the directory immediately (available
while validation is enabled and the service is running). The status line below it reports what the
last sync found — and, in red, anything it had to skip.

> [!IMPORTANT]
> Sender validation requires the **`User.Read.All`** and **`Domain.Read.All`** application
> permissions on the Entra app registration — the
> [Entra setup wizard](../getting-started/entra-setup.md) grants both. Without `Domain.Read.All`
> validation keeps working, but the mail domains stay unknown, so the addresses described above
> cannot be filtered out and the sync status line says so.

> [!WARNING]
> **Fail-open vs. fail-closed.** By default (fail-open), if Microsoft 365 is unreachable or the
> permission is missing, senders are accepted *unvalidated* and an admin notification is sent — mail
> keeps flowing. Enabling **fail-closed** rejects with `550` instead, which is stricter but means a
> Microsoft 365 / Entra outage will **stop mail acceptance**. Choose deliberately.

## Related

- [Sender and recipient lists](sender-lists.md) — allow and block lists
- [Sender routing](sender-routing.md) — senders without a mailbox of their own
- [Entra / Graph Setup](../getting-started/entra-setup.md) — the `User.Read.All` permission
