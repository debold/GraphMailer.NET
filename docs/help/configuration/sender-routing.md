# Sender routing

This is **Delivery › Sender routing** in the Configuration Tool.

> [!NOTE]
> Changes on this page apply to the running service **without a restart**. They affect mail
> accepted after you save.

Microsoft 365 only accepts a **real mailbox** as the sending account. Three sender types have none
of their own and are rejected without this feature:

- **distribution lists** and mail-enabled security groups,
- **mail-enabled public folders**,
- **mail users** (directory accounts without an Exchange Online mailbox).

GraphMailer sends their mail through a **relay mailbox** instead, keeping the original address in
the `From` header. Recipients see the group or public folder as the sender. There is no "on behalf
of" note. Exchange authorises this via the **SendAs** permission, which has to be granted on each
object to the relay mailbox.

| Setting | Default | Notes |
|---|---|---|
| Send as recipients that have no mailbox of their own | Off | Master switch for this feature. |
| Relay mailbox | *(empty)* | Sign-in name or primary address of a real mailbox. A **shared mailbox is enough** and needs no licence. |
| Routes | *(empty)* | Optional. Only needed to pin a sender to a different mailbox, or to name senders Microsoft 365 cannot report. Same form as in the sender lists: `reports@contoso.com` or `@lists.contoso.com`. |

A sender without a mailbox is relayed automatically: the direct attempt and the relay retry happen
**within the same delivery attempt**, so the message still goes out on its first try, and the result
is remembered so later mail from the same address skips the failing request.

A sender covered by a route is always accepted as a sender, even when sender validation would
not recognise it.

## Recognising these senders

One more option decides whether sender validation lets these senders through in the first place. It
stays disabled until a relay mailbox is set, **deliberately**: without one it would let a group
through `MAIL FROM` only for Microsoft 365 to reject it a moment later, turning a clean `550` during
the SMTP session into a delayed non-delivery report. It also only matters while sender validation is on; with it
off, every sender is accepted anyway.

| Setting | Default | Notes |
|---|---|---|
| Accept groups, public folders and mail users as senders | Off | Requires the extra **`Group.Read.All`** permission (`Domain.Read.All` is already needed by sender validation itself). |

It works in two steps, because Microsoft 365 exposes these sender types very differently:

- **Groups**: distribution groups, mail-enabled security groups and Microsoft 365 groups (the kind
  behind every Team) are read into the directory and matched by address, exactly like mailboxes.
  Each still needs its own SendAs grant; the generated script covers all of them.
- **Public folders and dynamic distribution groups**: neither exists in Microsoft 365's API at all,
  so an address is accepted when its **domain** is one of your tenant's verified mail domains. That
  list comes from Microsoft 365 directly, so it includes the coexistence domain
  `<tenant>.mail.onmicrosoft.com` that hybrid setups rely on.

That second step is weaker than an address-exact check: a made-up address in one of your own domains
passes too. Every external sender is still rejected. If you would rather name these senders
explicitly, leave the option off and give each one a **route** instead.

> [!NOTE]
> The domain list is asked for, not inferred from your users' addresses, deliberately. An
> unlicensed directory account has no mailbox and no Exchange object behind it, yet can carry any
> address at all in its alias list, including one in a domain you do not own. Microsoft 365 offers
> nothing that tells such an account apart from a genuine mail user, so inferring domains from
> addresses would either let a foreign domain in or drop real recipients.
>
> The blind spot is a verified domain that carries no mail service; senders there need a route.
> **B2B guests are excluded from the sync** entirely. They have no mailbox in your tenant.

> [!IMPORTANT]
> **After an update, switching this on is not enough.** It needs an extra Graph permission, and an
> app registration created before this version does not have it. Go to the
> [Graph API page](graph-api.md) and run **Sign in and set up** again: it keeps the existing
> registration and certificate and only adds the permissions that are missing.
>
> If you forget, nothing breaks. The option simply has no effect. The rest of the directory keeps
> syncing normally, the groups that were already known keep working, and the sync status line names
> the missing permission. You also get an admin notification, and the service log records it as an
> error.

## Checking what was recognised

**Show senders** opens a read-only list of every mailbox and group the last sync
found, with their name, primary address and all addresses, one address per line, so a
mailbox with a dozen aliases stays readable. Sort by any column, and filter by typing: the filter
searches the name, the primary address and every alias, so you can confirm that a specific alias
really is known before wondering why a sender is rejected.

The rows of type **Domain** are the tenant mail domains derived from those mailboxes and groups.
They are what lets a mail-enabled public folder or a dynamic distribution group through, and this
list is the only place they are visible. It is worth a look if such a sender is rejected unexpectedly.

Public folders and dynamic distribution groups themselves never appear: Microsoft 365 does not
expose them as objects, which is exactly why they are matched by domain or by a route instead.
**B2B guests are not listed either**: they have no mailbox in your tenant and can never be a
sender.

> [!NOTE]
> **Sign-in names are not sender addresses.** An account's user principal name is only *supposed*
> to match its primary address; an account synced from on-premises Active Directory usually keeps
> the internal AD suffix (`user@ad.corp.com`) instead, and that suffix carries no mail at all. Only
> the mailbox's real addresses, primary and aliases, count as senders and are listed here. If a
> sender is rejected and you expected the sign-in name to work, use the address shown in this list.

## Granting SendAs

Microsoft 365's API can neither grant nor read this permission, so it is set once in Exchange Online
PowerShell. The **Generate script** button on the **SendAs script** card builds the script for you. Choose *All
mail-enabled objects* (re-runnable, and the only variant that reaches public folders) or *Only the
objects I select*, then copy it or save it as a `.ps1` and run it as an Exchange administrator. The
script ends with a read-back of what is actually granted, plus a granted/skipped/failed summary.

It walks every recipient type separately, because Exchange keeps them apart: ordinary distribution
groups, **Microsoft 365 groups** (what a Team is), dynamic distribution groups, mail-enabled public
folders and mail users. A group that is a Team therefore needs the script just like any other. It
has a mailbox of its own, but nothing can send as it until the relay mailbox holds SendAs on it.

Some lines in that output are expected rather than problems:

- **`skip … is not an accepted domain`**: one of the recipient's addresses lies outside your
  tenant's domains. Exchange does not allow SendAs for those whatever you do; mail users pointing at an
  external address and B2B guests all land here. Both the primary address and the external address
  a mail user forwards to are checked, because either one is enough for Exchange to decline.
- **`failed …`** for a single object: Exchange considers that object inconsistent. The rest of the
  run is unaffected; fix the object separately if you need it as a sender.
- **`… could not be listed`**: that recipient type is unavailable in your tenant. Public folders
  report this when they live on-premises; give those senders a route instead.

The core command, per object:

```powershell
Add-RecipientPermission -Identity "<group, public folder or mail user>" `
                        -Trustee "<relay mailbox>" -AccessRights SendAs
```

> [!IMPORTANT]
> Exchange applies permission changes with a delay. Allow **up to an hour** before testing. Until the
> permission is live, affected mail stays in the queue and is retried; no non-delivery report is sent. The log
> names the missing permission and the exact command.

> [!NOTE]
> **Mail users pointing at an external address cannot be used.** If the address is outside your
> accepted domains, Exchange rejects the send with `554 5.2.252 SendAsDenied` no matter what
> permissions you grant. That is spoofing protection, not a permission problem. Mail users whose
> primary address is inside your tenant work normally.

Relayed mail is **not** copied into the relay mailbox's Sent Items: the copy would not belong to the
actual sender, and a group or public folder has no Sent Items at all. (Messages with attachments
of 3 MB or more take a different delivery path where Microsoft 365 always keeps a copy.)

## Related

- [Sender validation](sender-validation.md): how senders are recognised in your tenant
- [Graph API](graph-api.md): the connection that sends through these mailboxes
- [Entra / Graph Setup](../getting-started/entra-setup.md): the `User.Read.All` permission
