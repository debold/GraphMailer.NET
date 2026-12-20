# Recommendations

This is the **Recommendations** page. A short list of settings that would make this installation
more secure, more reliable, or easier to operate. GraphMailer checks your configuration against a
fixed catalogue of suggestions and lists the ones that apply.

![The Recommendations page with its Open, Done, and Hidden sections](../assets/screenshots/recommendations.png)

> [!NOTE]
> These are suggestions, **not** problems. Nothing on this page affects the service's health status,
> blocks a save, or stops mail from flowing. An installation that shows several tips is working
> perfectly well. The tips only point at features you have not switched on.

When there is something to suggest, the sidebar shows a count next to **Recommendations**:

```
  Status
  Recommendations  ③
```

The count is the number of **open** suggestions only. Handled and hidden ones are not something
to act on.

## Badges throughout the tool

You do not have to open this page to see where a suggestion applies. Each **configuration page**
that has an open suggestion shows its own count badge in the sidebar (a closed group adds up the
counts of its pages), and on the page itself the
affected card carries a clickable **Recommendation** badge next to its title. Click it to jump
straight back here:

```
  Mail reception       ①     group closed: the count of its pages
  Senders and content
  Delivery             ●     red dot: Graph is not set up yet
     Graph API   [Required]
     Sender routing
     Mail queue
  Operations
     Monitoring        ②     two open suggestions on this page
     Notifications     ①
     Backup & restore  ①
```

A page badge is coloured by the **most severe** open suggestion on that page (High in the warning colour,
Medium and Low in blue), so the
worst item is never hidden behind a lower one. Like the count on **Recommendations**, these badges
reflect what is **saved** on disk, so they clear when you save the setting that resolves the
suggestion.

The red **Required** badge on **Graph API** is different: it is not a suggestion but a
*setup-incomplete* marker, shown until a tenant ID and client ID are configured. Mail cannot be
delivered before that. It disappears once Graph is set up.

## The three sections

The page has three parts: **Open**, and under **Handled** the two collapsible groups **Done** and **Hidden**:

| Section | Contains | Default |
|---|---|---|
| **Open** | Suggestions that apply and have not been acted on. | Expanded |
| **Done** | Suggestions this installation already satisfies. | Collapsed |
| **Hidden** | Suggestions you hid, whether or not they still apply. | Collapsed |

Nothing disappears when you fix a setting. It moves from **Open** to **Done**, so the page stays a
record of everything that was ever suggested rather than a list that quietly shrinks. A handled
suggestion keeps its title but shows a short confirmation line instead of the argument for it.

A section with nothing in it is not shown at all.

> [!NOTE]
> Suggestions that are not relevant to this installation appear in **no** section. If Graph is not
> set up yet, the two Graph-related tips are absent entirely rather than listed as done. GraphMailer
> has not checked anything it could call handled.

## What is checked

| Priority | Suggestion | Appears when | Fix it on |
|---|---|---|---|
| High | Turn on TLS on the listeners that accept a sign-in | An enabled listener is not encrypted **and** its sign-in is Optional or Required | [Listeners](../configuration/listeners.md) |
| High | Sign in to Graph with a certificate instead of a client secret | The sign-in method is a client secret and no certificate is set | [Graph API](../configuration/graph-api.md) |
| High | Switch on the alerts that warn you before mail stops | An early-warning alert is off while admin notifications are otherwise working | [Notifications](../configuration/notifications.md) |
| Medium | Require STARTTLS on the listeners that offer it | An enabled listener runs in *STARTTLS (optional)* mode | [Listeners](../configuration/listeners.md) |
| Medium | Limit the Windows Firewall rule to domain and private networks | The rule setup created also applies to public networks | [Listeners](../configuration/listeners.md) |
| Low | Run the service under its own account | The service runs as LocalSystem | [Service account](../configuration/service-account.md) |
| Medium | Turn on sender validation | Sender validation is off (and Graph is configured) | [Sender validation](../configuration/sender-validation.md) |
| Medium | Enable automatic configuration backups | Scheduled backups are off | [Backup & restore](../configuration/backup-restore.md) |
| Medium | Send non-delivery reports | Non-delivery reports are off | [Notifications](../configuration/notifications.md) |
| Medium | Add a recipient for admin notifications | No admin notification recipient is configured | [Notifications](../configuration/notifications.md) |
| Medium | Turn on the update check | The weekly GitHub release check is off | [Monitoring](../configuration/monitoring.md) |
| Low | Set the log level back to Information | The log level is anything other than *Information* | [Monitoring](../configuration/monitoring.md) |
| Low | Consider sharing anonymous usage telemetry | Anonymous telemetry is off | [Monitoring](../configuration/monitoring.md) |

> [!NOTE]
> The TLS suggestion is about **credentials**, not encryption in general. An unencrypted listener whose
> sign-in is *None* never sees a password, so it is not flagged. The default port-25 relay
> listener is a normal, supported setup. It is a listener that accepts SMTP AUTH *and* runs
> unencrypted that puts passwords on the wire.

The **early-warning alerts** the third suggestion looks at are the ones that reach you while there
is still time to act:

- Graph certificate expiring (only when the sign-in method is a certificate)
- Delivery failed
- Graph API unreachable
- Listener certificate expiring
- Low disk space
- SMTP port not reachable

It names whichever of these are switched off. The remaining events (IP address blocked, service
started or stopped, backup result, new version available) report something already over and are a matter of
taste, so they are not part of it. The suggestion only appears once admin notifications are
switched on and have a recipient. Before that, the *Add a recipient for admin notifications*
suggestion already covers the same ground.

## Priority

Every suggestion carries a priority, shown as a chip on its card, and the list is sorted by it:

| Priority | Means |
|---|---|
| **High** | Credentials or secrets are exposed, or a foreseeable outage is being set up. |
| **Medium** | A failure would go unnoticed, or recovery would be markedly harder. |
| **Low** | Good practice and optional extras. Worth doing, but nothing breaks without it. |

Even *High* describes a risk you may knowingly accept. It is never a fault in the running service,
and it never changes the health status on the [Status](status.md) page.

Each open suggestion also carries a **Why it matters** paragraph: the concrete consequence of
leaving the setting as it is, kept separate from the description so you can weigh the change
without reading the whole card. Handled suggestions drop it. The argument is moot once it is done.

Suggestions that depend on a finished setup are left out until then: the two Graph-related tips only
appear once a tenant ID and client ID exist, and the TLS tip only once at least one listener is
enabled. A brand-new installation is therefore not flooded with advice about steps you have not
reached yet.

Within each section the tips are sorted by priority first and then by category: **Security**,
**Reliability**, **Operations**, **Product**. Each card shows its category next to the page that
fixes it.

## Acting on a tip

| Button | What it does |
|---|---|
| Go to setting | Opens the configuration page that holds the matching setting. |
| Hide | Moves the tip to **Hidden** and drops it from the report email. |
| Show again | Returns a hidden tip to **Open** or **Done**, depending on the current setting. |

> [!IMPORTANT]
> A tip moves from **Open** to **Done** when you **save** the setting that resolves it, not when
> you change it on its page. The page always describes the configuration as it is stored on disk, which
> is what the running service and the report email see too.

## Hiding tips

Not every suggestion fits every installation. A relay on an isolated network segment may have good
reasons to run unencrypted SMTP; an environment with its own central backup does not need GraphMailer's.
**Hide** removes such a tip for good.

- Hiding takes effect immediately and is written straight to the configuration file. It does **not**
  wait for the Save button and does not create unsaved changes.
- A hidden tip is also dropped from the **Recommendations** box of the periodic
  [report email](../configuration/notifications.md).
- Hiding is sticky: if you later switch the feature on and off again, the tip stays hidden.
- A hidden tip stays in **Hidden** even once the setting satisfies it, so that section always shows
  exactly what you have hidden and remains the one place to review the list.
- Nothing is lost. Open the **Hidden** section to see them, each with a **Show again** button.

The preference is stored in the configuration (`Recommendations.Dismissed`, a list of short
identifiers), so it travels with a configuration backup and is restored along with everything else.

```json
"Recommendations": {
  "Dismissed": [ "telemetry", "log-level" ]
}
```

## Related

- [Status](status.md): the health checks, which are about problems rather than suggestions
- [Notifications](../configuration/notifications.md): the periodic report that repeats these tips
- [Monitoring](../configuration/monitoring.md): log level, update check and telemetry settings
