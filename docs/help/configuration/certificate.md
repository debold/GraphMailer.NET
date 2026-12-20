# Certificate

This is **Mail reception › Certificate** in the Configuration Tool. It selects the TLS certificate that
the encrypted listeners present to clients, and decides what happens when no certificate can be loaded.

> [!IMPORTANT]
> Every setting on this page takes effect only after the service **restarts**. After you save changes here, the Configuration
> Tool shows *Restart the service to apply the saved changes*. Mail already accepted is not
> affected by the restart.

Any listener using STARTTLS or Implicit TLS needs a certificate to present to clients. GraphMailer
selects it from the Windows certificate store (`LocalMachine\My`). You pick it from the list on
this page.

> [!IMPORTANT]
> Subject name and issuer are matched **exactly**, not as a fragment. A subject of
> `mail.contoso.com` selects a certificate whose Common Name (or a DNS entry in its Subject
> Alternative Names) is exactly that, `mail.contoso.com.example.net` and `mail.contoso.community`
> are not selected. The same applies to the issuer: enter the CA's full name (`My Internal CA`,
> with or without a leading `CN=`), not a part of it. If nothing matches, no listener certificate
> is loaded and the log says which selector found nothing.

- Selection is **by subject name** (and optional issuer); when a renewed certificate with the same
  subject appears, the one with the latest expiry is used automatically. This makes certificate
  **renewal seamless**: no need to reselect after renewal.
- The **Create self-signed** button generates a new self-signed certificate
  (`CN=GraphMailer SMTP`, RSA-2048, valid 2 years) and installs it in `LocalMachine\My`, ready to
  select. Its private key cannot be exported. On a brand-new install GraphMailer already created
  one of these for you. Certificates created by earlier versions stay valid for their 10 years and
  are not replaced.

> [!TIP]
> A self-signed certificate encrypts the connection but clients cannot verify it against a trusted
> authority, so they may warn or need to “trust” it. For wider trust, install a certificate from
> your internal CA (or a public CA) into `LocalMachine\My` and select it here.

> [!CAUTION]
> If a TLS listener is configured but **no certificate can be loaded**, GraphMailer logs an error
> and falls back to **plain (unencrypted)** SMTP on that port rather than rejecting all mail. This
> keeps mail flowing during a certificate problem, but means traffic is briefly unencrypted.
> Watch the [Logs](../monitoring/logs.md) and [Monitoring](monitoring.md) for this.

## Keep encrypted listeners closed

Default **off**. When **Keep encrypted listeners closed** is on, the plain-SMTP fallback described above is disabled: a TLS or
STARTTLS listener whose certificate cannot be loaded is **not started at all**. The port stays
closed until a certificate is available (the service logs an error naming the listener). Plain
listeners are unaffected.

Choose this when confidentiality matters more than availability: credentials and mail content can
then never cross the wire unencrypted, but clients cannot deliver on the encrypted ports while the
certificate is missing. Changing the option requires a **service restart**.

## Related

- [Listeners](listeners.md): which ports use TLS or STARTTLS
- [Monitoring](monitoring.md): alerts when a certificate is missing or expiring
- [Notifications](notifications.md): certificate expiry warnings
