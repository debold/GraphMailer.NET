# Entra / Graph Setup

Before GraphMailer can deliver anything, Microsoft 365 has to **trust it**. You register
GraphMailer as an application in your **Microsoft Entra ID** (formerly Azure AD) tenant and grant
it permission to send mail through the Graph API. This page is done once per tenant.

There are two ways to do it, both on the **Graph API** page of the Configuration Tool:

- the **automatic setup wizard** (recommended — a few clicks), or
- **manual configuration**, if your organisation registers the app for you.

## What you need

- An account with the **Application Administrator** or **Global Administrator** role in your tenant.
  The wizard signs in with this account in your browser.
- The ability to grant **admin consent** for the application permissions GraphMailer requests.

> [!IMPORTANT]
> The permissions GraphMailer needs are *application* permissions, which always require an
> administrator to consent on behalf of the organisation. If you sign in with a normal user
> account, the wizard cannot finish. The connection appears configured but **every delivery
> fails** until consent is granted.

## Option A — Automatic setup (recommended)

On the **Graph API** page, click **“Sign in & set up automatically.”** A browser window opens for
you to sign in.

![The wizard waiting for you to sign in, with a fallback link if the browser window was closed](../assets/screenshots/entra-setup-1.png)

The wizard then performs these steps and shows the progress of each:

1. **Sign in to Microsoft Entra ID** — in your system browser (times out after 3 minutes).
2. **Check for an existing app registration** — reuses one named *GraphMailer* if it already exists.
3. **Generate a self-signed certificate** — `GraphMailer Entra Auth`, valid for **2 years**, stored
   in the Windows certificate store (`LocalMachine\My`).
4. **Create the app registration** in your tenant.
5. **Create the service principal** for that app.
6. **Grant the Graph permissions this configuration needs** (with admin consent): `Mail.Send` and
   `Mail.ReadWrite` always; `User.Read.All` and `Domain.Read.All` only with sender validation;
   `Group.Read.All` only when groups and public folders are accepted as senders. Before signing
   in, the wizard asks whether to switch sender validation on. A registration that already has
   more keeps it: the wizard never removes a permission.
7. **Apply the configuration** — Tenant ID, Client ID and certificate are written to the service
   config for you.

![The setup wizard running: sign-in done, checking the registration, and deciding on the certificate](../assets/screenshots/entra-setup-2.png)

> [!NOTE]
> The sign-in itself runs through Microsoft's own public application **Microsoft Azure CLI**
> (ID `04b07795-8ddb-461a-bbee-02f9e1bf7b46`), because GraphMailer's own registration does not
> exist yet at that point. You will find that name, not GraphMailer, in your tenant's sign-in log
> for the setup. If a Conditional Access policy in your tenant blocks the Azure CLI, the wizard
> cannot sign in; use the manual setup below instead. The token is used for the steps listed here
> only and is not stored. The private key of the generated certificate cannot be exported.

If a `GraphMailer Entra Auth` certificate already exists (for example when you re-run setup), the
wizard offers to **keep** or **replace** it rather than generating a new one.

> [!TIP]
> Running the wizard again on an existing registration is safe and is the normal way to repair a
> permission gap: it keeps the app and its certificate and grants only what is missing. A
> GraphMailer upgrade can introduce a permission your registration never had — the registration
> status box on the [Graph API](../configuration/graph-api.md) page and the **Graph Permissions**
> row on the [Status](../monitoring/status.md) page both name what is absent.

Before it signs in, the wizard asks whether to switch on
[sender validation](../configuration/sender-validation.md), unless it is on already. It cannot be on
before Graph is set up, so this is the first moment it can be, and the answer decides whether the
app is given the right to read users and domains of your tenant at all. With it on, GraphMailer accepts mail
only from sender addresses that exist in your tenant; answer **No** if devices send from addresses
without a mailbox, group or alias. The switch is saved with your next **Save**.

When it finishes, the page shows the result: app name, Tenant ID, Client ID, certificate subject,
thumbprint and expiry date.

![The wizard after every step has completed successfully](../assets/screenshots/entra-setup-3.png)

### Why these permissions?

| Permission | Why GraphMailer needs it |
|---|---|
| `Mail.Send` | Sending mail — the core function. |
| `Mail.ReadWrite` | Attachments **≥ 3 MB**. Graph caps a direct send at 4 MB, so large mail is uploaded as a draft, which is a mailbox write operation. |
| `User.Read.All` | Optional sender validation — checking that a *From* address belongs to a real mailbox in your tenant. |
| `Group.Read.All` | Used only when sender validation is set to accept **groups, public folders and mail users** as senders — this half reads the mail-enabled groups. |
| `Domain.Read.All` | Used with sender validation: the tenant’s verified mail domains. They decide which of a mailbox’s addresses can really send — an address synced from on-premises Active Directory often sits in a domain that carries no mail — and they are how public folders and dynamic distribution groups are recognised. |

> [!CAUTION]
> By default these permissions apply to **every mailbox in the tenant** — the app could send as
> any user. This is standard for Graph application permissions. To limit GraphMailer to only the
> mailboxes it sends from, use **Limit the app to the sending mailboxes** on the
> [Graph API](../configuration/graph-api.md#limit-the-app-to-the-sending-mailboxes) page. This is
> strongly recommended for production.

## Option B — Manual configuration

Under **Manual configuration** on the Graph API page, open **Tenant, app and sign-in** if the app registration is managed for you.
Fill in:

- **Tenant ID** — your Entra tenant GUID (Azure Portal → Entra ID → Overview).
- **Client ID (App ID)** — the registered application's ID (App registrations → your app → Overview).
- **Authentication**, one of:
  - **Client Secret** — a secret created in *Certificates & secrets*. It is stored
    **encrypted** (`ENC[…]`) in the config, never in plain text.
  - **Certificate** — select a certificate from the Windows store (`LocalMachine\My`, Client
    Authentication). Its thumbprint is saved and used to locate it at runtime.

> [!NOTE]
> Certificate authentication is preferred over a client secret: there is no shared secret to leak
> or rotate on a schedule, and Entra trusts the exact registered certificate. If you use a
> certificate, it must also be uploaded to the app registration in Entra.

See the [Graph API](../configuration/graph-api.md) reference for every field on this page.

## Send a test email

The **Test Email Delivery** card lets you verify the connection immediately — enter a **From**
address (a licensed mailbox in your tenant) and a **To** address, then **Send test email**. It uses
the current settings, including unsaved changes, so you can confirm everything before saving.

> [!WARNING]
> The **From** address must be a real Microsoft 365 mailbox (or one of its aliases). A test from an
> address your tenant does not own will be rejected.

## Renewing the certificate

The setup certificate is valid for **2 years**. Before it expires, return to the Graph API page and
run the renewal: it signs you in, generates a fresh certificate, uploads it to the existing app
registration in Entra, and updates the config — no new app registration, no downtime.

> [!TIP]
> The [Monitoring](../configuration/monitoring.md) page and the scheduled
> [report](../configuration/notifications.md) warn you as the certificate approaches expiry, so
> renewal never takes you by surprise.

## Troubleshooting

- **Sign-in window times out** — it waits 3 minutes; start the wizard again.
- **Permissions look granted but mail fails** — confirm an administrator granted *admin consent*
  in step 6.
- **`MailboxNotEnabledForRESTAPI`** — the sender has no Exchange Online mailbox (e.g. an on-premises
  hybrid user). See [Troubleshooting](../reference/troubleshooting.md).
