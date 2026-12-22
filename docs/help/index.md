# GraphMailer Help

GraphMailer is a Windows SMTP relay that accepts mail from legacy applications and devices on
your network and delivers it through Microsoft 365 using the Graph API. No SMTP AUTH against
Exchange Online, no basic authentication, no on-premises mail server required.

This help covers installation, first-time setup, and a reference page for every screen in the
**GraphMailer Configuration Tool**.

> [!TIP]
> Every page in the Configuration Tool has an (i) icon next to its title (and the **F1** key) that
> opens the matching page here. So you can jump straight from a setting to its documentation.

## Keyboard and screen readers

The Configuration Tool works without a mouse and with Narrator or other screen readers.

| Key | What it does |
|---|---|
| **Tab** / **Shift+Tab** | Next or previous area. The navigation and each list are one stop. |
| **Arrow keys**, **Home**, **End** | Move inside the navigation or a list. **Enter** opens the page or group. |
| **F6** / **Shift+F6** | Jump between search, navigation, page and the save bar |
| **Ctrl+F** | Search the settings |
| **Ctrl+S** | Save |
| **Alt+Left** | Back |
| **F5** | Run the page's **Refresh** button (Logs, blocked addresses, detections) |
| **Enter** / **Delete** in a list | Edit or remove the selected entry. **Space** selects. |
| **F1** | Open the help for the current page |

## New here? Start with these

1. **[Installation](getting-started/installation.md)**: install the service and the Configuration Tool.
2. **[Quickstart](getting-started/quickstart.md)**: what to do right after installation.
3. **[Entra / Graph Setup](getting-started/entra-setup.md)**: register the app in Microsoft 365 so GraphMailer may send mail.

## Reference for every page

The groups below follow the Configuration Tool's sidebar.

**Overview**
- [Status](monitoring/status.md): today's numbers and the health of the service
- [Recommendations](monitoring/recommendations.md): suggestions that make the setup safer
- [Service account](configuration/service-account.md): the Windows account the service runs under

**Mail reception**
- [Listeners](configuration/listeners.md): SMTP ports, encryption, sign-in and limits
- [Certificate](configuration/certificate.md): the TLS certificate the listeners present
- [SMTP users](configuration/smtp-users.md): accounts that sign in to send mail
- [IP filtering](configuration/ip-filtering.md): allowed networks and automatic blocking

**Senders and content**
- [Sender and recipient lists](configuration/sender-lists.md): allowed and blocked addresses
- [Sender validation](configuration/sender-validation.md): check senders against Microsoft 365
- [Malware scan](configuration/malware-scan.md): AMSI scanning of incoming mail, false-positive handling
- [Message rules](configuration/message-rules.md): rules that change or reject incoming mail

**Delivery**
- [Graph API](configuration/graph-api.md): Microsoft 365 connection and certificate
- [Sender routing](configuration/sender-routing.md): send for groups, public folders and mail users
- [Mail queue](configuration/mail-queue.md): delivery, retries, archiving

**Operations**
- [Monitoring](configuration/monitoring.md): self-check thresholds, metrics recording, log level
- [Notifications](configuration/notifications.md): admin alerts and the scheduled report
- [Backup & restore](configuration/backup-restore.md): configuration backups

**Activity**
- [Messages](monitoring/messages.md) · [Logs](monitoring/logs.md) · [Metrics](monitoring/metrics.md)

**Reference**
- [Troubleshooting](reference/troubleshooting.md) · [FAQ](reference/faq.md) · [Glossary](reference/glossary.md) · [About](reference/about.md)
