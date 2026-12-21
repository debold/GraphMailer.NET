# Backup & restore

This is the **Backup & restore** page of the Configuration Tool. It creates **encrypted, portable
backups of your configuration**, including the secrets, so you can recover after a failure or
move GraphMailer to another server.

A backup is protected by its own password and is **not tied to the server's encryption key**, so
it can be restored anywhere.

> [!NOTE]
> Changes on this page apply to the running service **without a restart**.

## Scheduled backups

Have the service write a backup on a schedule.

| Setting | Default | Range | Meaning |
|---|---|---|---|
| Back up automatically | Off | — | Master switch. |
| Frequency | Weekly | Daily / Weekly | How often a backup runs. |
| Day of the week | Sunday | — | Used for Weekly. |
| Time of day | `03:00` | `HH:mm` | 24-hour, service local time. |
| Number of backups to keep | `14` | 1–365 | Older backups beyond this count are deleted (rotation). |
| Folder | `%ProgramData%\GraphMailer\backups` | — | Where backups are written; change with **Browse…**. |

## Backup password

> [!CAUTION]
> This is a **separate password** that encrypts the backup file, **not** your Microsoft 365 client
> secret. It is required for both scheduled and manual backups. **Store it somewhere safe: without
> it, a backup cannot be restored.** There is no recovery if it is lost.

Enter and confirm the password here. It is stored encrypted (`ENC[…]`) so the service can run
unattended backups, but you must remember it independently to restore on another server.

An **enabled schedule without a password shows a validation error**: the service would pause
scheduled backups in that state and no backup would ever be created. Either set a password or
disable the schedule.

## Email backups

Optionally email each scheduled backup to a list of recipients (separate from the admin recipients).

> [!IMPORTANT]
> Emailed backups are sent **from the sender address configured on the
> [Notifications](notifications.md) page**. There is no separate sender here and no fallback
> account. If email backups are enabled without that sender, the page shows a validation error
> and the configuration cannot be saved.

| Setting | Default | Meaning |
|---|---|---|
| Email each scheduled backup | Off | Send each new scheduled backup as an email attachment. |
| Recipients (the list in the same group) | — | Who receives the emailed backups. **Required** when email backups are on. Switching them on with an empty list shows a validation error, because the service would silently skip the email step. |

> [!WARNING]
> Emailing a backup sends your full encrypted configuration, secrets included, through Microsoft
> 365 to those recipients. The backup password still protects it, but treat the recipient list and
> the password with the same care as the secrets themselves.

## Back up and restore now

- **Create backup**: writes a backup immediately using the current settings and backup
  password.
- **Restore…**: pick a backup file and restore the configuration from it. You will need
  the password that backup was created with.

A backup made by an older version of GraphMailer is brought up to date while it is restored, in
the same way an update converts the configuration. Settings added since then get the values an
update would give them. A backup made by a newer version cannot be restored; install that version
first.

> [!IMPORTANT]
> Restoring **replaces** the current configuration. After a restore, review the settings and
> restart the service if any restart-required settings (listeners, TLS certificate, mail folder,
> polling interval) changed.

> [!NOTE]
> Separately from these backups, GraphMailer automatically keeps a copy of the previous config file
> whenever an update changes the configuration format (under `config\backups\`). That is
> an internal safety net for upgrades. The encrypted backups on this page are your portable,
> restorable copies.

## Related

- [Notifications](notifications.md): sender address and the **Backup result** alert
- [Entra / Graph Setup](../getting-started/entra-setup.md): what the encrypted secrets protect
