# About

The **About** page sits at the bottom of the sidebar. It shows which GraphMailer version is
installed, whether a newer one is available, and where GraphMailer keeps its files.

## Author

The card at the top shows the MD>_ logo of the author, Marc Debold. **Visit team-debold.de**
opens his blog with more free tools and articles in your browser. The same link sits at the very
bottom of the sidebar. The address carries only `utm_` parameters that tell the website's
statistics the visit came from GraphMailer; nothing about your installation is sent.

## Version and software update

| Element | Meaning |
|---|---|
| GraphMailer version | The version of this installation. |
| Software update | The newest release found on GitHub by the last check, with *Up to date* or *Update available*, and when the last and next check run. |
| Check now | Asks the running service to query GitHub immediately (works even while the weekly check is disabled). |

The weekly check is switched on or off on the [Monitoring](../configuration/monitoring.md) page.

> [!NOTE]
> Updates are never installed automatically — download the new release from GitHub and install it
> yourself. An optional email alert for new releases can be enabled on the
> [Notifications](../configuration/notifications.md) page.

While an update is available, a small green badge with the new version number also appears next to
the GraphMailer name in the title bar — visible on every page. Clicking it opens this page.

## Help and links

Opens this help, the release notes, the source code and the page for reporting a problem.

## Folders

Where GraphMailer keeps its configuration, its logs, the mail directories, and its data and backups.
**Open folder** opens each one in Explorer.

## Third-party software

The libraries and icons GraphMailer is built on, with their licences.

## Related

- [Status](../monitoring/status.md) — how the service is doing right now
- [Monitoring](../configuration/monitoring.md) — the weekly update check
