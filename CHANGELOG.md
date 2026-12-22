# Changelog

## Unreleased

### Added

- **Disk space reserve for the mail queue (*Mail queue → Disk space reserve (MB)*,
  `MailQueue.MinFreeDiskSpaceMb`, default 1024).** When less space is free on the drive of the
  mail folder, new mail is refused at `MAIL FROM` with `452 4.3.1 Insufficient system storage`.
  The reply is temporary, so the sending program keeps the message and tries again later. Until
  now the queue filled the disk until it could no longer write retry times, failed mail or
  notifications. `0` turns the reserve off. The refusal is counted on the Metrics page as *Not
  enough disk space*, and the Status page shows it as a problem.
- **Mail queue check (*Monitoring → Mail queue*).** It reports when queue processing has stopped
  (no activity for 20 minutes) or when mail has waited longer than *Maximum wait* (default 60
  minutes), as the new notification *Mail queue not moving* (subject *Mail queue processing
  stopped* or *Mail waiting in the queue*, and *Mail queue moving again* when it clears). Before,
  a stopped queue was visible only in the log while the service looked healthy. The Status page
  shows mail waiting longer than the limit.
- **Configuration Tool: keyboard and screen readers.** Fields, switches, lists and icon buttons
  now have names that Narrator and other screen readers read out. The navigation is one Tab
  stop (arrow keys move inside it), so Tab reaches the page after at most a few steps; F6 jumps
  between search, navigation, page and save bar. New shortcuts: Ctrl+S (save), Ctrl+F (settings
  search), Alt+Left (back), F5 (refresh). Lists are one Tab stop; Enter edits and Delete removes
  the selected entry. Logs and Messages keep the keyboard focus when they refresh. Dialogs
  start in their first field and put OK/Cancel last. Info bars, field errors and "Unsaved
  changes" are announced. The update badge and the recommendation badges
  work with the keyboard.
- **Get started on the Status page.** Until the first setup is complete, the Status page lists
  its five steps in order (Graph API, certificate, listeners, SMTP users, service), each marked
  *Done* or *To do* with a button to the page. The card disappears when everything is set up.
- **Failed messages one click away.** The *Failed today* tile opens the Messages page with the
  *Failed* filter, and *Resolve* on a mail queue problem opens it with the *Failed* or *Queue*
  filter set.

- **Session id in the log.** Every log line written for an SMTP connection ends with
  `(session …)`, a short id of that connection, so the lines of several connections from the same
  program can be told apart. The `Session ended` line also lists the queue ids of the messages the
  connection handed over (`messages=…`), which connects it to the `Queued` and `Delivered` lines.
- **Subject and recipients in the log (*Monitoring → Subject and recipients in the log*,
  `LogFiles.MessageDetails`, config schema v18).** Decides whether the `Queued` and `Delivered`
  lines name the subject and every recipient address. Applies without a restart.

### Changed

- **Mail is delivered faster.** New mail goes out at once instead of waiting for the next check
  of the queue folder (up to 5 seconds), and up to four messages are delivered at the same time,
  each through a different sender mailbox. Messages from one sender still go out one after the
  other, in the order they arrived. Before, the queue sent one message after the other: at most
  about two messages per second, and one large upload held up every other sender. A large
  backlog no longer costs noticeable CPU, because the service keeps the queue in memory instead of
  reading every waiting message on each check. The *Polling interval* now only sets how often the
  queue folder is read again for changes made outside the service, such as *Retry delivery* on the
  Messages page.
- **Configuration Tool: contrast and screen sizes.** Badges stay readable in Windows contrast
  themes (they were white on white). Grey badges, chart labels and placeholders have more
  contrast. The window can be made as low as 480 px, so it fits 1366 × 768 at 125 % and Full HD
  at 200 % scaling; it stays sharp when moved between screens with different scaling.
- **New installations no longer write subjects and recipient addresses to the log.** The `Queued`
  and `Delivered` lines name the sender and the number of recipients; the Messages page keeps the
  full details. Installations updated from an earlier version keep logging them (the update turns
  *Subject and recipients in the log* on), so their log reads as before.
- **A configuration saved by a newer version is protected after a downgrade.** The service still
  runs with it, but now reports it in the main log and the Windows event log, not only in the
  start-up log. The Configuration Tool shows it and refuses to save, because saving would lose the
  settings and stored passwords of the newer version; it also refuses to restore a backup made by
  a newer version. Problems with the configuration file found at start (a damaged file set aside,
  a migration) are also written to the main log now.

- **Messages whose content is not a readable mail message are refused with `554 5.6.0`.** Until
  now GraphMailer accepted them with `250`, retried them for the whole expiration window and then
  sent a non-delivery report, because a message that cannot be read can never be handed to
  Microsoft 365. The sending program now gets the error at once. The refusal is counted on the
  Metrics page as *Message could not be read*. Such a message already in the queue fails at the
  next attempt with a non-delivery report instead of being retried.

- **The texts of the Configuration Tool were reviewed from end to end.** Pages, dialogs, messages,
  the settings search, the recommendations, the emails GraphMailer sends and the installer now use
  one word per thing (for example *allowed* and *blocked* instead of whitelist and blacklist,
  *sign-in* instead of authentication, *non-delivery report* instead of NDR), sentence case
  throughout and one date format. Buttons say what they do, questions name the action on their
  buttons instead of Yes and No, and explanations were shortened so that they fit at the smallest
  window size. The sidebar entries read *IP filtering*, *Malware scan*, *Message rules*,
  *Mail queue* and *Backup & restore*. No setting changed its meaning or its place.
- **Some subject lines of the notification emails changed. Check inbox rules that filter on
  them.** `Certificate EXPIRED: …` is now `Certificate expired: …`, `Configuration backup FAILED`
  is now `Configuration backup failed`,
  `Config secrets cannot be decrypted` is now `Encrypted settings cannot be decrypted`, and
  `NDR: …` on the administrator's copy is now `Non-delivery report: …`. The report arrives as
  `Weekly operations report: 2026-12-14 to 2026-12-20` (formerly `Weekly Operations Report — …`),
  the backup email as `GraphMailer configuration backup: <file>`. The subject prefix and all
  other subjects are unchanged.
- **The Start-menu shortcut is called *GraphMailer Configuration Tool*** (formerly *GraphMailer
  Configuration*). An update replaces the old shortcut; a shortcut pinned to the taskbar or copied
  elsewhere has to be pinned again.
- **The help follows the new wording** and names every setting as the Configuration Tool shows it.

- **The Notifications page has a switch for *Secrets cannot be read*.** The service already sent
  this alert when a stored password or secret no longer decrypts (for example after a restore on
  another server), but it could only be turned off in `graphmailer.json`. The *All* switch now
  also covers the two malware scan alerts.

### Removed

- **The unused setting `AdminNotifications.NotificationTypes.AuthenticationFailureAlert`.** No
  code ever sent this alert. Failed SMTP sign-ins are still reported by the IP block alert. An
  existing value in `graphmailer.json` is ignored.

### Fixed

- **Configuration Tool: the minimise button in the title bar is visible again.** Its line was
  drawn thinner than one pixel and almost disappeared at 100 % display scaling.
- **Malware scan: Esc discards a change to a hash note.** The typed text stayed in the note.
- **A backup made by an older version is brought up to date when it is restored.** Until now the
  configuration was restored as it was, without the conversions an update applies. Settings
  added since that version then missed the values an update gives them: for example, a listener
  that required sign-in no longer required STARTTLS, and the log stopped showing subjects and
  recipients.
- **A delivered message is no longer sent a second time when its queue file cannot be updated.**
  If the queue file could not be marked as sent right after Microsoft 365 accepted the message (a
  full disk, or a virus scanner or backup agent holding the file), the next pass sent the message
  again. The service now remembers delivered messages until their files are gone and removes the
  files from the queue even when the archive copy in `mail\sent` cannot be written. Replacing a
  file that another process holds for a moment is retried briefly.
- **Stopping or restarting the service no longer cuts off a message that is being sent.** The send
  in progress may finish for up to 20 seconds. Before, the request was cancelled immediately,
  and a message Microsoft 365 had already accepted was sent again after the restart.
- **A non-delivery report is no longer lost when the service stops while a message is given up.**
  The message was moved to the failed folder, but the report to the sender and the administrator
  notification were skipped. Both are now sent, and a failure to create them is logged as an
  error instead of stopping the queue pass.
- **The *Delivery failed* notification is no longer postponed for as long as failures keep
  coming.** Every new failure restarted the 5-minute wait, so during an outage with failures more
  often than that, the email was never sent. It now goes out at the latest 15 minutes after the
  first failure. Failures still waiting when the service stops are sent at once instead of being
  lost, and a batch that falls due within a minute of the previous one is sent a little later
  instead of being dropped.
- **A full disk no longer sends a failed message to Microsoft 365 on every queue pass.** When the
  new retry time could not be saved, the old one, already elapsed, made the next pass a few
  seconds later try again. The retry time is now kept in memory as well, and the rest of the
  queue pass goes on.
- **Queue files are written to disk before they count as stored.** A power loss right after the
  `250` reply could leave an empty or incomplete message file behind.
- **The Configuration Tool fits its smallest window size (960 × 680).** Lists no longer break
  names letter by letter: they hide less important columns instead (*When* and *Hits* in Message
  rules, *Attempts* in Messages), and the message details pane gets narrower. Command bars put
  buttons that do not fit on a second row. The tiles on the
  Status page wrap into two rows instead of cutting off *Stopped* or *Not checked*, the service
  buttons move under the description, search fields show *Search* when their hint does not fit,
  and large dialogs such as the SendAs script and the rule tester stay inside the window.
- **The Configuration Tool checks for .NET 10 before it installs or starts the service.** The
  check still looked for .NET 8 and linked to the .NET 8 download, so a server with only .NET 8
  got no warning and a server with only .NET 10 was told that the runtime was missing.
- **The server tells the client when it closes a session on a timeout.** When a session reaches
  the idle timeout (`Smtp.IdleTimeoutSeconds`) or the session limit (`Smtp.SessionTimeoutSeconds`),
  the server now answers `421 4.4.2 … closing connection` before it disconnects, as RFC 5321 asks,
  so the client treats the message as temporarily failed and retries it. The SMTP library sent
  nothing at all on its session limit and `221` (the reply to QUIT) on its idle timeout, which
  some clients took as success. GraphMailer now enforces both limits itself; a client still
  uploading a message when the session limit is reached is disconnected without a reply, and the
  partial message is not queued. Sessions ended this way are logged with `outcome=cancelled`.
- **The Status, Metrics and About pages follow a moved mail or backup folder.** They read the
  default folder under `%ProgramData%\GraphMailer` even when *Mail queue → Mail folder* or the
  backup folder pointed elsewhere, so the queue count, the disk check and the folder buttons
  showed the wrong folder.
- **The health checks on the Status page use the thresholds from *Monitoring*.** The disk space
  check warned at a fixed 10 % free and the certificate check at a fixed 14 days, whatever was
  set. Disk space now warns below the configured threshold and turns red below half of it. The
  certificate check now uses the configured store and the same exact name match as the service.
- **The help and the README were corrected where they described something GraphMailer does not
  do:** reports are weekly or monthly (not daily), records are kept for 1 to 3650 days (0 is not
  allowed), the status colours on the Messages page, the installation steps for servers without
  internet access, and failed messages are reported by the *Delivery failed* notification (there
  is no separate alert for the failed folder).
- **The Install button on the Status page sets the crash recovery.** A service installed there
  now restarts 60 seconds after a crash, up to three times a day, like one installed by the setup.
  Before, it stayed stopped after a crash. A service installed earlier through the button keeps its
  settings; reinstall it there, or run the setup, to get the recovery actions.
- **The TLS certificate row in the operations report uses the configured store and exact names.**
  It looked in the computer's personal store only and accepted any certificate whose subject
  contained the configured name, so it could report on a different certificate than the one the
  SMTP listeners use.

## 1.7.1.1236 — 2026-12-20

### Security

> **Please update every installation.** After the update, on servers where users other than
> administrators can sign in, create a new Graph client secret (if the installation signs in with a
> secret rather than a certificate) and change the SMTP passwords, because until now every local user
> could read the key store and decrypt them. Then look in the service log for the `[Hardening]`
> warning about items that *belonged to an account other than SYSTEM or Administrators*: if one of
> those accounts is not an administrator, review the configuration as well. Going back to an
> older version needs the configuration backup the update takes (`config\backups`), because older
> versions cannot read the new password hashes.

- **Data folder and key store are now restricted to administrators and the service.** Until now
  `%ProgramData%\GraphMailer` and the registry key holding the encryption keys kept the Windows
  default permissions, so every local user of the server could read queued mail, logs and the
  configuration, and could decrypt the protected values in it. The service and the Configuration
  Tool now set the permissions at every start: SYSTEM, Administrators and the service's own
  identity only. Existing installations are corrected automatically at the first start after the
  update; nothing has to be configured, and mail folders or backup folders outside the data folder
  are left untouched (the log warns if such a folder is readable by ordinary users). Files and
  folders in the data folder that were created by an ordinary user are listed in the log once.
  What was changed is written to the main log as well as to the startup log.
- **Logging destinations can no longer be set in `graphmailer.json`.** Only the log level is read
  from that file; where the service writes its logs is fixed by the installation. Ignored entries
  are named in the log at start.
- **Temporary files get unpredictable names.** Configuration, queue and state files are written
  through a randomly named temporary file that must not exist beforehand, instead of a fixed
  `.tmp` name next to the target.
- **The queue no longer trusts the message id inside a meta file.** A meta file that names a
  different message than its own file name is moved to `failed` with an error text and no other
  file is touched.
- **SMTP passwords are stored as hashes.** Until now the passwords of SMTP users were kept
  encrypted with the machine's key, so whoever could read the configuration and that key had every
  device's password. Now only a salted hash (PBKDF2-HMAC-SHA256, 600,000 rounds) is stored. The
  update converts the stored passwords at its first start; devices keep signing in unchanged and
  nobody has to enter a password again. The Configuration Tool can no longer show a saved
  password, only replace it: when editing a user, empty password boxes keep the saved one.
  A password that could not be decrypted before stays flagged as before. Going back to an older
  version needs the configuration backup the update takes (`config\backups`), because older
  versions cannot read hashes.
- **Addresses that may not send are refused when they connect.** The IP whitelist, the IP blacklist
  and the automatic IP block are now applied the moment a client connects, with
  `554 5.7.1 Access denied`, instead of at MAIL FROM. A blocked address can therefore no longer
  keep trying passwords. A monitoring system that only checks for the `220` greeting must be on the
  whitelist.
- **Limits for simultaneous connections.** New on **Listeners › Limits**: at most 200 connections in
  total and 50 per IP address by default, both adjustable from 0 (off) to 10000 and applied without
  a restart. A connection over the limit gets `421 4.7.0 Too many connections, try again later`.
  Raise the per-address value if many applications send through one address.
- **Firewall rule of new installations limited to domain and private networks.** Until now setup
  opened the rule for every network profile, public included. An updated installation keeps its
  rule as it is, so that no server becomes unreachable; **Listeners** shows which networks the rule
  covers and offers **Limit to domain and private**, and the Recommendations page suggests it.
  `FWPROFILES` on the `msiexec` command line sets the profiles for unattended installations.
- **The service can run under its own account.** New on **Status › Service account**: the service
  can be switched from LocalSystem to `NT SERVICE\GraphMailer`, which may only reach GraphMailer's
  data, key store and certificates. The Configuration Tool checks first what the service needs,
  grants it access to the private keys of its certificates, and sets the service back to
  LocalSystem by itself when it does not start. Nothing changes without this step: updates and new
  installations keep LocalSystem, and an update keeps the service's own account once chosen. A
  new recommendation points to it.
- **The Entra setup grants only the permissions the configuration needs.** `User.Read.All`,
  `Domain.Read.All` and `Group.Read.All` are granted only with sender validation (and accepted
  groups), no longer always. Existing registrations are not changed; the wizard never removes a
  permission.
- **Script to limit the app to the sending mailboxes.** New on **Graph API**: a script for Exchange
  Online that assigns `Mail.Send` and `Mail.ReadWrite` for the members of one group only, instead
  of every mailbox of the tenant, with the steps to finish in Entra ID. The new switch **Mail
  permissions are assigned in Exchange Online** tells the permission check about it.
- **Setup sets the permissions itself.** The data folder and the key store are restricted during
  installation, before the service starts for the first time, and no longer only at its first
  start. The result is written to `logs\setup.log`.
- **The Entra setup offers sender validation.** Before signing in, the wizard asks whether to
  switch sender validation on, the first moment at which that is possible on a new installation.
  Nothing changes without a Yes.
- **STARTTLS can be required.** A STARTTLS listener can refuse mail until the client has upgraded
  to TLS (`530 5.7.0 Must issue a STARTTLS command first`). New installations require it on port 587. After an
  update every listener keeps the behaviour it had: only listeners that already required
  authentication, and with it TLS, are shown as *required*. The Recommendations page suggests the
  setting for the others.
- **Password capture ends by itself.** "Capture password on next SMTP login" stays armed for 60
  minutes after saving and then switches itself off; the list shows until when. Users that were
  waiting for capture at the time of the update get 24 hours.
- **New certificates: private key not exportable, SMTP certificate valid 2 years.** This applies to
  the self-signed SMTP certificate and to the certificate of the Entra setup. Existing certificates
  are not touched.
- **Links open without administrator rights.** The Configuration Tool runs elevated; the browser it
  opens for the help, the website and the Entra sign-in no longer does, unless the desktop's
  Explorer cannot be reached, in which case the link opens as before.
- **New installations do not fall back to plain SMTP when the certificate is missing.** A new
  installation that created its SMTP certificate does not start a TLS or STARTTLS listener whose
  certificate cannot be loaded. Existing installations keep their setting.

### Changed

- **Configuration schema 16.** The configuration is migrated at the first start; a backup of the
  previous file is kept as before.
- **Major dependency updates (December 2026).** Packages: Serilog.Sinks.File 7.0.0 → 8.0.0,
  MimeKit 4.18.2 → 5.1.0, MailKit 4.18.2 → 5.1.0.

## 1.7.0.1209 — 2026-12-13

### Changed

- **New look for the Configuration Tool.** Every page, dialog and message now follows the Windows
  Settings app: Fluent controls, settings in cards with a short description, longer explanations
  behind an (i), and status shown in info bars. The sidebar is sorted along the mail flow into
  the groups Mail reception, Senders and content, Delivery, Operations and Activity. Lists have check boxes for selecting several rows, with Add, Edit,
  Remove, Enable and Disable in a bar above them. Dialogs open inside the window. The software
  update check moved from Status to the new **About** page.
- **Help in the same look and order.** The help uses the Configuration Tool's colours and layout
  and the same groups as the sidebar, with one page for each sidebar entry.

### Added

- **Search in the title bar.** Finds individual settings while you type; choosing one opens the
  page, unfolds the setting and highlights it briefly.
- **Link to the author's website** on About and at the bottom of the sidebar.

## 1.6.1.1151 — 2026-12-11

### Added

- **Retry delivery for failed messages.** On the **Messages** page, a failed message whose file
  is still on disk can be sent back to the queue with **Retry delivery**, once the cause is fixed
  (a missing Send As permission, a full mailbox, an outage). The button sits in the details and,
  for several messages selected with Ctrl+click or Shift+click, in the list's toolbar. It replaces
  moving the `.eml` and `.meta.json` from `failed\` to `queue\` by hand. The service tries the
  message on its next run with the full retry period again, counted from the retry, and the
  timeline shows the step *Sent back to the queue for another try* with the Windows account that
  did it. Messages Microsoft 365 already accepted are never sent twice.

- **Configurable SMTP timeouts.** The **SMTP** page has two new fields under **Limits**:
  *Idle timeout* (`Smtp.IdleTimeoutSeconds`, default 300 s) and *Session timeout*
  (`Smtp.SessionTimeoutSeconds`, default 600 s). Both take effect after a service restart. Config
  schema **v14**, additive.

### Changed

- **Dependency update (December 2026).** Packages: Microsoft.Graph 6.10.0 → 6.12.0,
  Microsoft.Identity.Client 4.92.0 → 4.93.0, Microsoft.AspNetCore.DataProtection 10.0.15 →
  10.0.16, Microsoft.Data.Sqlite 10.0.15 → 10.0.16, System.Security.Cryptography.ProtectedData
  10.0.15 → 10.0.16, Microsoft.Extensions.Hosting.WindowsServices 10.0.15 → 10.0.16,
  Microsoft.Extensions.Configuration 10.0.15 → 10.0.16, Microsoft.Extensions.Configuration.Binder
  10.0.15 → 10.0.16, Microsoft.Extensions.Configuration.EnvironmentVariables 10.0.15 → 10.0.16,
  Microsoft.Extensions.Configuration.Json 10.0.15 → 10.0.16,
  Microsoft.Extensions.Configuration.UserSecrets 10.0.15 → 10.0.16, Serilog 4.4.0 → 4.4.2,
  Serilog.Sinks.Console 6.1.1 → 6.1.2, SkiaSharp 4.156.1 → 4.159.0, SkiaSharp.NativeAssets.Win32
  4.156.1 → 4.159.0, Microsoft.NET.Test.Sdk 18.12.0 → 18.13.0, xunit.runner.visualstudio 4.0.1 →
  4.0.2.

- **The message timeline now shows how many attachments a message had.** The SMTP step
  *Accepted and queued* names the count next to the recipients (*1 recipient: … · 2 attachments*),
  taken after the message rules, so it is what was actually delivered. Messages from before 1.6.0
  show it in their receipt line, from the statistics. It was the one detail the old **Recent
  Activity** list had that the timeline did not.

### Fixed

- **SMTP sessions no longer end after two minutes.** The SMTP library ended every session two
  minutes after the connection was opened, however active the client still was. A client that
  opens the connection for its next mail early and then waits, or a slow upload of a large
  message, lost the message, while some clients still reported it as sent. The limit is now
  10 minutes by default and configurable (see above).

- **Sessions the server ends are visible in the log.** A session ended by the session limit or the
  idle timeout used to leave only a Debug line, so in a normal log the connection simply had no
  end. It now gets the usual *Session ended* summary at Information level, with the commands the
  client sent and a `reason=` that names the limit and its setting. Every summary also names the
  last error reply the client got (`last error sent: 501 …`) — including a `RCPT TO` the server
  could not parse, which was refused before any filter saw it and so was logged nowhere.

- **Sender Routing shows which setting depends on which.** On the **Access Control** page the
  card now hangs two equal ways off the master switch: *Routes*, which send through their own
  mailbox and need no relay mailbox, and *Relay mailbox for all other senders*, which is optional
  once a route exists. *Accept groups, public folders and mail users as senders* sits under the
  relay mailbox, with chips for what it needs (relay mailbox set, sender validation on). Below, a
  short summary says how a routed sender, other groups and everyone else are handled with the
  current settings. The relay mailbox was flagged as required as soon as routing was on, although
  the service never needed it for a routed sender.

- **The Messages page shows its list right away on a busy server.** With the
  sent archive on, the page read every `.meta.json` in `queue\`, `failed\` and `sent\` one by one,
  and checked each message's `.eml` with its own file access, every time it refreshed. With about
  3,000 archived messages, a cold file cache and the virus scanner checking each file, the first
  display took 10–15 seconds. The list now appears right away from the message history in
  `metrics.db`; the folder details (envelope icon, live queue state) follow once the folders are
  read. That first read runs in parallel and takes the `.eml` files from the same directory
  listing, and the refresh every 5 seconds reads only messages that are new or changed. The
  ConfigTool log notes how long the first load took, split into history and mail folders.

- **A recommendation's link now goes to the setting, not just to the page.** The ConfigTool keeps
  each settings page once it has been opened, so a link from **Recommendations** opened the page
  wherever it had last been scrolled to — on the long Notifications page often far away from the
  setting. The link now scrolls the card with the setting to the top and briefly highlights its
  border. The Graph client certificate recommendation also opens the collapsed **Manual
  Configuration** section, where that setting lives.

### Removed

- **The Activity tab on the Metrics page.** Its per-event list was the predecessor of the message
  timeline on the **Messages** page, which shows the same facts per message and in context —
  receipt (client, port, TLS, sign-in, size, attachments), each delivery attempt with its error,
  and the result — and searches them the same way. The Metrics page keeps its five statistics
  tabs; the hint that no metrics data is available now sits next to the time range, where every
  tab shows it.

## 1.6.0.1133 — 2026-11-20

### Added

- **Every message now has a timeline: was it delivered, and when?** After a Microsoft 365 outage
  the question is always the same, and until now the answer had to be pieced together from the log.
  The **Messages** page shows the recent messages on the left and, for the selected one, a timeline
  on the right: the SMTP receipt (client, port, TLS, sign-in), the malware scan and the message
  rules, every delivery attempt with the error Microsoft 365 returned and when the next one was
  due, and the delivery or the reason it stopped. A sentence on top answers the question in plain
  words (*Delivered on 12.11. at 10:50, 36 minutes after it arrived. 2 attempts failed before
  that …*), and **Copy summary** puts it on the clipboard for the reply. New filters show
  **Delayed** messages (delivered late or still retrying) and **Rejected** ones (refused during the
  SMTP session or discarded by a rule), which the page could not show before because they never
  reached the mail folders. The search also finds messages by the errors they hit.

  The service records each step in `metrics.db` (schema v5, two new tables) and keeps the history
  for the metrics retention, 90 days by default, so it outlives the `.eml` files in `sent\`.
  Messages handled before this version are rebuilt from the receipt statistics in `metrics.db`
  (and the `.meta.json`, if a file is still stored), so they show up even when sent mail is not
  archived; their timeline is shortened and marked as incomplete. An envelope in the list marks
  messages whose `.eml` file is stored, and the details show its path. An empty list now says why
  (metrics off, no archive, nothing recorded yet, or an unreadable database). With metrics switched
  off nothing is recorded and the page shows the mail folders as before.

- **How long log files are kept is now a setting, in days.** **Monitoring › Logging** has two new
  fields: *Log retention* for `graphmailer-*.log` (default 7 days) and *Error log retention* for
  `error-*.log` (default 30 days), each 1–3650 days. The config keys are `LogFiles.RetentionDays`
  and `LogFiles.ErrorRetentionDays` (config schema v13, additive). Until now the service kept a
  fixed number of *files*, so a busy day that rolled over the 100 MB size limit shortened the history
  below a week; retention now counts days, with a cap of four files per day as a guard against a log
  flood. The defaults match the previous behaviour. A change takes effect after a service restart,
  and the Config Tool shows its restart badge for it. The message history on the Messages page is
  not affected: it lives in `metrics.db` and follows the metrics retention.

### Security

- **The `Microsoft.*` packages moved to the 10.0.13 servicing release.** It fixes four
  denial-of-service vulnerabilities in the cryptography libraries that Data Protection and
  MimeKit use: CVE-2026-84008 and CVE-2026-70162 (`System.Security.Cryptography.Pkcs`), and
  CVE-2026-96958 and CVE-2026-96960 (`System.Security.Cryptography.Xml`). Microsoft published
  them on 2026-10-13, after 1.5.2 was released. Behaviour is unchanged: existing `ENC[...]`
  secrets still decrypt, and `metrics.db` keeps its format.

- **The private key of the self-signed SMTP certificate is no longer readable by NETWORK
  SERVICE.** When GraphMailer created its self-signed certificate (on first start, or with the
  button on the SMTP page), it also gave the built-in NETWORK SERVICE account read access to the
  private key. GraphMailer does not need that, because the service runs as LocalSystem. It let
  any other service running as NETWORK SERVICE read the key of a certificate that this machine
  trusts. New certificates keep the default key permissions (SYSTEM and Administrators).
  Certificates created by earlier versions keep the extra access. To remove it, open
  `certlm.msc` → *Personal* → *Certificates*, right-click *GraphMailer SMTP* → *All Tasks* →
  *Manage Private Keys*, and remove the NETWORK SERVICE entry.

- **The ConfigTool loads `user32.dll` only from System32.** Its three window-handling calls
  (bring to front, restore, minimised check) did not pin the DLL search path. Every other
  native call in GraphMailer already did. The ConfigTool runs elevated, so a `user32.dll`
  planted in a writable folder on the search path must never be loaded.

### Fixed

- **The Malware Scan recommendations open their page again.** On the Recommendations page, a
  click on *Switch malware scanning to Enforce* or *Install an AMSI-capable antivirus product*
  did nothing: the jump to the Malware Scan page was missing. The report email and the card also
  showed the page as *MalwareScan* instead of *Malware Scan*. A unit test now checks that every
  recommendation target has a page label and opens an existing sidebar entry.

- **Statistics work when the data folder's path contains a semicolon.** A semicolon is allowed
  in Windows folder names, and the data folder can be moved with `GRAPHMAILER_DATA_DIR` or
  `Metrics:BasePath`. The connection string to `metrics.db` was assembled as plain text and was
  cut off at the first semicolon. In that case the service recorded no metrics, the scheduled
  report had no figures, and the ConfigTool's Metrics and Status pages stayed empty.

### Changed

- **The ConfigTool opens where you left it.** It remembers its size, position and whether it was
  maximized, instead of starting at the default size in the middle of the screen every time. The
  placement is kept per Windows user in `%LOCALAPPDATA%\GraphMailer\configtool-window.json`, not in
  the service configuration. If the saved position is no longer on any screen (a monitor was
  disconnected), the window opens centred as before.

- **Dependency round.** The `Microsoft.*` packages moved to the 10.0.15 servicing release,
  matching the newest .NET 10 runtime. Microsoft Graph SDK moved to 6.10.0, MSAL to 4.92.0,
  SkiaSharp to 4.156.1 and MimeKit/MailKit to 4.18.2. The test tooling, the help renderer's
  Markdig (1.6.0) and the `setup-dotnet` action (6.1.0) moved too. No package in the tree has a
  known vulnerability, and behaviour is unchanged.

- **S/MIME and PGP detection before Graph delivery no longer relies on MimeKit's cryptography
  classes.** The warning that the relay breaks a message's signature now checks the content
  types, as the message rules already did. It also catches a signed part nested inside a
  `multipart/mixed` message, which it missed before.

## 1.5.2.1112 — 2026-10-13

### Security

- **The `Microsoft.*` packages moved to the 10.0.12 servicing release**, which fixes six .NET
  security vulnerabilities (CVE-2026-69439, CVE-2026-71328, CVE-2026-69522, CVE-2026-69304,
  CVE-2026-58649, CVE-2026-69806). This covers Data Protection, SQLite, the Windows Service host
  and configuration loading. Behaviour is unchanged: existing `ENC[...]` secrets still decrypt, and
  `metrics.db` keeps its format and migrations. The installer already ships the newest .NET 10
  Desktop Runtime.

- **MimeKit moved to 4.18.1**, which fixes integer overflows when reading corrupt TNEF content
  (`winmail.dat` attachments). MimeKit parses every message GraphMailer receives. Message handling
  is unchanged.

### Fixed

- **GraphMailer now retries when Microsoft 365 says to.** When a rejection carried a `Retry-After`
  header, GraphMailer ignored it and waited for its own retry schedule instead. In one case Exchange
  Online answered `503 MailboxInfoStale` with `Retry-After: 5`, and the sender mailbox was held for 5
  minutes instead of 5 seconds, which delayed two dozen messages. The server's `Retry-After` now sets
  the next attempt and the mailbox hold, on every attempt and in both header forms (seconds or a
  date, measured against the server's clock). The retry schedule only applies when no header is
  sent. A wait reaching past the message expiration is cut to it, so the NDR stays on time.

### Changed

- **A briefly unavailable mailbox is no longer reported as throttled.** A plain HTTP 503/504 such as
  `MailboxInfoStale` says nothing about load. Until now it was logged as *“throttled by Exchange
  Online … other clients or apps are overloading this mailbox”*, which sent admins looking for a
  cause that did not exist. It is now logged as *“temporarily unavailable in Exchange Online”*.
  Actual rate limits (HTTP 429, concurrency-limit codes) are still reported as throttling. Both
  hold the mailbox as before. The hint about other clients loading the mailbox now comes only when
  a hold lasts 15 minutes or more, as its own warning. The *“accepts mail again”* line shows how
  long the mailbox was held.

- **The help explains when the mail cleanup runs.** *Mail Queue → When the cleanup runs* now
  describes the schedule: once at service start, then every hour, counted from the start. It also
  explains that a message's age counts from when it was moved to `sent\` or `failed\`, and that
  `sent\` is left alone once archiving is switched off. The same run also moves stray `.eml` files
  out of the queue and deletes expired `mail\blocked\` records, which the Malware Scan and Message
  Rules pages now point out.

- **Dependency round: all packages are current again.** Besides the two security updates above,
  the runtime packages moved to their latest versions: Microsoft Graph SDK 6.8.0, MSAL 4.91.0,
  SkiaSharp 4.153.1 and Application Insights 3.2.0. The test tooling and the help renderer's
  Markdig moved too. Application Insights also brings a newer Azure.Core (1.63.0), which the
  Graph token sign-in uses as well. No package in the tree has a known vulnerability, and
  behaviour is unchanged.

## 1.5.1.1094 — 2026-09-22

### Fixed

- **A throttled sender mailbox no longer slows down every other sender.** When Exchange Online
  throttles a mailbox (`ErrorDirectoryConcurrencyLimit`, `CommandConcurrencyLimitReached`, HTTP
  429/503/504), usually because other clients are loading it at the same time, GraphMailer tried
  every queued message from that mailbox in turn. Each try took 20 to 60 seconds, so mail from all
  other senders waited behind them, and the extra requests added load to a mailbox that was already
  saturated. Now one throttled attempt holds back all queued messages from that mailbox until the
  failed message's next retry. Other senders go out immediately. Held messages are not counted as
  failed attempts and keep their full expiration window. The log shows one warning naming the
  mailbox when the hold starts and an information line when it accepts mail again.

- **Busy or timed-out mailbox writes are no longer resent within seconds.** The Graph SDK resent
  `sendMail` (and the draft/upload-session requests) up to three times on HTTP 503 and 504. A 504
  gives no guarantee that the send did not happen, so this could deliver the same message twice. A
  503 from a saturated mailbox only made the saturation worse. These requests now go back to the
  queue after one try, and the queue's retry schedule takes over. Graph's own 429 throttling, which
  names a safe retry time, is still retried in place.

- **Graph errors are logged with code and request id even after the SDK's retries run out.** In that
  case the SDK throws a different exception type, which the error handling did not recognise. The
  log then contained only a multi-line "Too many retries performed" dump, the queue stored that dump
  as the message's last error, and the error code and request id Microsoft support asks for were
  buried in the stack trace. These failures are now classified like any other Graph rejection and
  logged in one line: `HTTP 503 ErrorDirectoryConcurrencyLimit: … (RequestId: …)`. The queue's
  *“failed (attempt n)”* warning for a Graph rejection now ends with that same text and no longer
  repeats the stack trace.

- **Graph rejections carry what Microsoft support needs.** The rejection warning now includes the
  response headers `Retry-After`, `client-request-id`, `Date` and `x-ms-ags-diagnostic`. The last
  one names the Exchange Online datacenter and server that handled the request. Every delivery
  request also sends the message's queue id as its `client-request-id`, so Microsoft can find all
  attempts of one message from that id alone.

- **Per-request timing at Debug level.** With Debug logging for the delivery components (see
  *Troubleshooting → Collecting diagnostics* for a targeted override that leaves the rest of the log
  at Information), each message logs its mailbox, size, attachments and Sent Items setting, followed
  by one line per Graph request with its duration and result. This shows whether a mailbox gets
  slower before Exchange starts refusing it.

- **A message that is delivered only after retries now says so in the log.** Until now the log showed
  the failed attempts and then an ordinary *Delivered* line, and nothing tied the two together. An
  extra line now reports the attempt number, how long after receipt the message went out, and the
  last error that held it up, e.g. *“… delivered on attempt 7, 1h 28m 35s after receipt (last error:
  HTTP 503 ErrorDirectoryConcurrencyLimit: …)”*. Messages delivered on the first try log nothing
  extra.

- **Queue retry times in the log are shown in local time.** *“retry after 2026-01-01 10:05:00Z”*
  (UTC) next to a local log timestamp of 12:00 read like a time in the past. Retry and hold times now
  use the same local format with offset as the log line itself.

- **A missing Graph permission is now visible in the ConfigTool, not only in an email.** The service
  has always checked which application permissions the app registration really grants and mailed the
  admin about a gap. The ConfigTool had no matching display: the green box on the **Graph API** page
  said "Entra ID app registration is active" as soon as a Tenant ID, Client ID and certificate were
  filled in, and the **Graph API** health row only reported when mail last went out — neither asks
  Entra what was actually granted. An administrator who received the alert after upgrading to 1.5.0
  (which started requiring `Domain.Read.All` and `Group.Read.All`) therefore found nothing to act on.

  The Graph API page now asks Entra ID for a token when it opens and reads the permissions that token
  carries. The box reports what came back: green when the configuration's requirements are met,
  yellow naming each missing permission and what it is needed for, grey when the check itself could
  not run — no credentials, no network — because that is not evidence of a gap. The **Status** page
  gained a matching **Graph Permissions** row. Re-running the Entra setup wizard was already the fix
  and still is; it keeps the existing registration and certificate and grants only what is missing.

- **The periodic operations report reports the same gap.** Its health section listed nine components
  and none of them looked at permissions — its *Graph API* row reports when mail last went out and
  stays green while a directory permission is missing. The report could therefore arrive with a
  clean bill of health in the same week the service mailed a critical permission alert. It now
  carries a **Graph Permissions** row alongside the others, which counts towards the report's error
  total.

- The required permissions now live in one place (`GraphPermissions`) shared by the setup wizard, the
  monitor and the ConfigTool. They were written out separately per consumer, which is how 1.5.0's two
  new permissions reached the wizard and the monitor but not the ConfigTool.

### Changed

- The help pages for **Graph API**, **Entra / Graph Setup**, **Quick Start**, **Status** and
  **Notifications** document all five permissions with the condition each one applies under. Two of
  them still described the three-permission set from before 1.5.0.

## 1.5.0.1090 — 2026-09-13

### Added

- **Mail can now be sent as distribution lists, mail-enabled public folders and mail users.**
  None of these owns an Exchange Online mailbox, and Microsoft 365 accepts only a real mailbox as
  the sending account — so until now they were validated as legitimate senders and then rejected at
  delivery. A new *Sender Routing* section on the **Access Control** page sends their mail through a
  **relay mailbox** instead, keeping the original address in the `From` header. Recipients see the
  group or public folder as the sender; there is no "on behalf of" note.

  Nothing beyond the relay mailbox has to be configured: a sender that turns out to have no mailbox
  is retried through it **within the same delivery attempt**, so the message still goes out on its
  first try, and the result is remembered so later mail from the same address skips the failing
  request. The optional **routes** list only exists to pin a sender to a different mailbox, or to
  name senders Microsoft 365 cannot report at all.

  A shared mailbox works as the relay and needs no licence. Relayed mail leaves no copy in its Sent
  Items — the copy would not belong to the actual sender, and a group or public folder has no Sent
  Items to begin with.

- **A button that writes the Exchange permission script for you.** Exchange authorises this kind of
  sending via the **SendAs** permission, which Microsoft 365's API can neither grant nor even read.
  *Generate SendAs script* builds the Exchange Online PowerShell for it — either for every
  mail-enabled object in the tenant (re-runnable, and the only variant that reaches public folders,
  which cannot be listed) or for objects you pick from your groups. The script skips objects that
  are already granted, so running it again is harmless, and it ends with a read-back of what is
  actually in place plus a granted/skipped/failed summary. Copy it or save it as a `.ps1`.

  It is built for a real tenant rather than a clean one: recipients whose address lies outside the
  accepted domains — most mail users, every guest — are skipped with one readable line instead of an
  error each, since Exchange refuses those no matter what; a single object Exchange reports as
  inconsistent does not stop the rest; and a recipient type that cannot be listed at all is reported
  and skipped, which is what happens to public folders in tenants that keep them on-premises.

- **Sender validation can now recognise these senders too.** One option in the same *Sender Routing*
  section — *Accept groups, public folders and mail users as senders* — covers the whole class in two
  steps: distribution groups, mail-enabled security groups and Microsoft 365 groups are synced into
  the directory and matched by address, while mail-enabled public folders and dynamic distribution
  lists, which do not exist in Microsoft 365's API at all, are accepted when their domain is one of
  your tenant's verified mail domains — a list Microsoft 365 is asked for directly, so it includes
  the `<tenant>.mail.onmicrosoft.com` coexistence domain that hybrid setups depend on. Needs
  `Group.Read.All` and `Domain.Read.All`.

  The option is off by default and stays disabled until a relay mailbox is configured: accepting a
  sender you have no way to deliver would only replace a clean `550` during the SMTP session with a
  delayed NDR. A hand-edited config that sets it anyway is called out with a warning at service
  start. The domain step is deliberately weaker than an address-exact check and says so on the page;
  a route remains the way to name such senders explicitly.

- **A read-only list of everything the sync recognised.** *Show synchronised senders* on the Access
  Control page opens every mailbox and group from the last tenant sync with its display name,
  primary address and all aliases, one address per line — sortable by column, and filterable across
  names, primary addresses and aliases at once. The derived tenant mail domains are listed alongside
  them, since they are what lets a public folder or dynamic distribution group through and nothing
  else makes them visible. It answers "is this alias actually known?" without guessing from a
  rejection. The service writes the list to `data\sender-directory.json` after each sync; the window
  only reads it.

- **Incoming mail can now be changed or refused by configurable rules.** A new *Message Rules*
  page holds an ordered list of rules; each one has any number of conditions and any number of
  actions. A rule applies when its conditions match, and the rules run top to bottom, so a rule
  further down sees what the ones above it did. Any rule can end the run for the messages it
  matches.

  Rules are evaluated **when a message arrives**, during the SMTP session and before anything is
  queued. That is what makes a rejection useful: the sending application gets a real SMTP reply
  with the code and the text you configured, instead of an NDR hours later. It also means the
  queued message, the copy in `mail\sent\` and the statistics all show the same thing — what
  actually went out.

  **Conditions** can look at the envelope sender and recipients, the From/To/Cc/Reply-To headers,
  the subject, the plain-text and HTML bodies, any named header, attachment names, extensions,
  sizes and count, the message size, the importance, whether the message is signed or encrypted,
  and the session itself: client IP (including CIDR ranges), listener port, whether the sender
  authenticated, and whether TLS was used. Each condition compares with equals, contains, starts
  or ends with, a wildcard, a regular expression, an exact domain, an IP range or a numeric
  comparison — and each one can be inverted on its own. A rule combines its conditions with
  *all* or *any*.

  Fields that can hold several values — recipients, headers, attachments — match when **any** of
  them matches, so inverting such a condition means *none* of them match. That is the reading
  that makes "no recipient outside the company" expressible, and the condition dialog says so
  where it is configured.

  **Actions** are: refuse the message with a reply code and text of your choosing; discard it
  silently; add, remove or replace a recipient in To, Cc or Bcc; set, prefix or suffix the
  subject; put text above or below the message body; set, add or remove a header; remove
  attachments by name pattern, extension or size; set the importance; and rewrite the From or
  Reply-To address.

  **Subject and body text is stored exactly as typed**, including leading and trailing spaces —
  a prefix of `[EXTERNAL] ` needs its trailing space, or the subject arrives as
  `[EXTERNAL]Quarterly report`. Everywhere else (addresses, header names, patterns) surrounding
  spaces are removed, because there they are only a typo. Addresses are validated by the same
  rule the Notifications, Backup and SMTP user pages already use, so an address one page accepts
  is an address every page accepts; the *address to match* of a recipient action additionally
  takes an `@domain` entry or a `*` wildcard.

  **A new rule starts in Audit mode**, and the rule engine as a whole is off after an upgrade.
  In Audit mode a rule logs and counts exactly what it *would* have done and changes nothing,
  which is the safe way to introduce a rule into live mail flow. Audit follows the same path
  enforcement would — it honours "stop after this rule", and it stops where a rejection would
  have happened — so switching a rule to Enforce cannot surprise you with a different set of
  rules having run.

  **A rule tester** — its own window, opened from the rule list — runs the rules exactly as they
  stand on screen, saved or not, against a message you describe or a stored message you load. It reports which rules matched,
  what each action did or would do, the resulting recipients, subject, headers and attachments,
  and the SMTP reply a rejection would produce. It uses the service's own rule engine rather than
  a copy of it, so what it shows is what the relay does. Nothing is sent, queued or written.

  Rule hits are counted per rule and per mode in `metrics.db` (schema **v4**, additive) and shown
  as a **Message Rules** card in the statistics, next to the malware breakdown and for the same
  reason: an audit-mode hit changed nothing, so it must stay distinguishable from one that did.
  Rules that matched but could not act — a body change on a signed message — are counted
  separately as well, because "my rule matches and nothing happens" is exactly the question the
  statistics should answer. A refusal also appears in the rejection breakdown as *Refused by a
  message rule*.

  The rules live in a new config section — schema **v11**, purely additive, so an upgraded
  installation relays exactly as it did before until the engine is switched on.

### Notes on how rules interact with Microsoft 365

  Some of these are worth knowing before writing a rule, because Graph does not relay raw MIME —
  it rebuilds the message property by property:

- **Recipients follow the envelope, not the headers.** Every recipient action therefore changes
  both. This matters most for removal: taking a recipient out of the header alone would leave
  them in the envelope, and they would still receive the message — as an invisible blind copy.
- **A Bcc recipient is added to the envelope only.** Writing a Bcc header would achieve nothing
  on delivery and would put the blind copy into the archived message.
- **Only `x-…` headers reach the recipient**, and Microsoft 365 carries at most five of them. The
  action dialog says so for any other header, and the service warns at runtime when a message
  ends up over the limit — exceeding it makes Graph reject the message, and the retry then drops
  every custom header. The header is still set in the archived message either way.
- **On a message with both a plain-text and an HTML body, only the HTML one is delivered.** Body
  actions take a text and an optional HTML version; leaving the HTML empty generates it from the
  text. The rule tester states which of the two will actually be delivered.
- **A body part the message does not have is never created.** Adding an HTML body to a plain-text
  message would change how every recipient sees it, which is far more than the rule asked for.

### Fixed

- **The malware filter left no trace in audit mode.** Audit mode exists to be watched — it rejects
  nothing, so the log is the only evidence of what the scanner is doing — but only detections were
  written, at Warning. On a normal mail flow with nothing to find, that meant complete silence,
  indistinguishable from a scanner that was never running. Audit mode now logs the disposition of
  **every** message at Information: how many parts were scanned and how long it took, which
  messages a bypass rule skipped, and which ones went out unscanned after a failed or oversized
  scan. In Enforce mode the same lines are written at Debug, so the rejection stays the visible
  event there.

- **Recent Detections could show an empty list while detections were on disk.** The list is built
  from `mail\blocked\`, a folder the malware scan shares with the message rules' discard records.
  It took the newest 200 *files* and only then dropped the rule discards — so a busy rule could
  fill those 200 slots and push every finding out of sight, leaving the page reporting "No
  detections recorded" with the records sitting right there. The limit now counts detections, and
  the search reads past discards to find them. It stops after 5,000 records so the page cannot
  stall on a huge folder, and says so in the caption instead of claiming there is nothing.

- **The scanner never reported itself at service start.** Its startup line — the AMSI providers it
  found and the mode it runs in, or a loud error when no provider is registered at all — was
  written only when the first message arrived, because the scanner was not created until then. On a
  quiet server the most important state of a security control was therefore missing from the
  startup log for hours. It is now initialised while the service starts, unless scanning is switched
  off entirely.

- **The Graph API test mail ignored the configured subject prefix.** It always went out as
  `[GraphMailer] Connection test`, so an inbox rule built on a customised prefix (Notifications →
  *Subject prefix*) never caught it — the one message you send while setting the connection up was
  the one message that did not look like the rest. The test mail now uses the prefix currently
  shown on the Notifications page, including an edit that has not been saved yet, and every
  GraphMailer-generated subject is built in one shared place. A prefix left empty now yields the
  bare subject instead of one starting with a space.
- **A missing SendAs permission was not reported for senders the directory already knew.** When the
  sender was recognised as a group up front, the message went straight through the relay mailbox —
  and a SendAs rejection on that path was mistaken for a message-format problem: the mail was
  resent unchanged, the log blamed the preserved headers, and the Error entry naming the exact
  `Add-RecipientPermission` command never appeared. That entry is the only notification for a
  permission only an Exchange administrator can grant, so the cause was invisible in the one case
  it matters most. Delivery behaviour is unchanged — such mail was always kept queued and retried.
- **The SendAs script skipped Microsoft 365 groups — the kind behind every Team.** Microsoft 365
  reports every mail-enabled group in one place, so sender validation recognised them all, but
  Exchange splits them across separate commands and the script only walked ordinary distribution
  groups. Such a group was therefore accepted as a sender and then could not be delivered, because
  the SendAs permission it needs was never granted. Microsoft 365 groups and dynamic distribution
  groups are now covered as well. **Re-generate and re-run the script** if you have either kind.
- **Switching *Accept groups, public folders and mail users as senders* on did not survive
  reopening the Configuration Tool.** Filling the page raised each field's change event as it went,
  and the routing card re-evaluated itself while the page was still half-loaded: it saw the relay
  mailbox field before it had been filled, concluded there was no relay mailbox, and cleared the
  option that had just been restored. The saved setting was intact — the page showed it switched
  off, and saving from there would have written that back. The card is now evaluated once the whole
  page is loaded.
- **A restart could leave the service down.** The outgoing process holds a machine-wide
  single-instance lock until it exits, which is a moment *after* Windows reports the service as
  stopped — long enough to finish the "service stopping" admin mail. An incoming instance started
  in that window found the lock taken and exited before it could reach the service control manager,
  which then sat waiting for a connection that never came. Nothing was written to the service log,
  because the lock is taken before the log file is opened, so the failure left no trace at all.

  Three changes: the service now waits up to 15 seconds for the lock instead of giving up at once,
  so *any* restart path recovers; the ConfigTool waits for the previous process to actually exit
  before starting the new one; and startup messages from before the configured logger exists now go
  to `logs\startup-*.log` rather than to a console no service has.
- Restart Service now records every step (stop, wait, start, wait) with its `sc.exe` exit code in
  `logs\configtool-*.log`, and says which stage failed instead of reporting success regardless —
  each step is a separate call that reports nothing but a number, so a failed restart used to leave
  nothing to go on.
- **Restart Service stopped the service but did not start it again**, and reported success either
  way: the result of the start was discarded, so a service that never came back looked fine in the
  tool. Restart now checks each step and says what actually happened. Two things went wrong along
  the way — the wait for "stopped" treated *running* as a failure, which is exactly what the
  service still reports in the moment between accepting the stop and beginning to shut down; and
  starting while the previous process was still exiting is rejected by Windows with "service is
  already running". Both are now waited through, the latter with one retry.

### Changed

- **Accounts that are not mail-enabled are no longer synced into the sender directory.** Admin
  accounts, licence placeholders and the like carry no mail address and no proxy addresses, own no
  mailbox, and could never be a sender — they only made the directory harder to read. A sender like
  that is now rejected with a clean `550` instead of being accepted and failing at delivery.
- **Addresses outside the tenant's mail domains are no longer synced as senders.** In a hybrid
  setup, directory synchronisation copies the on-premises address list into Microsoft 365 as it
  stands, so a mailbox routinely carries an address in the internal AD namespace
  (`user@ad.corp.com`) next to its real ones. Those domains carry no mail — Exchange will not send
  from them and refuses even a SendAs grant over one — yet such an address was accepted at MAIL FROM
  and then failed at delivery. The directory now keeps only addresses in the tenant's own mail
  domains, and an object left with none of them drops out entirely. The on-demand lookup that runs
  between syncs applies the same rule, so it cannot re-admit what the sync leaves out.

  The tenant's mail domains are therefore read on every sync now, not only when *Accept groups,
  public folders and mail users as senders* is on, which makes **`Domain.Read.All` a permission
  sender validation itself needs**. Without it nothing breaks: validation keeps working exactly as
  before, the addresses simply cannot be filtered, and the sync status line names the permission to
  grant. The Entra setup wizard grants it — on an existing installation, run it once more.
- **An account's sign-in name is no longer treated as one of its sender addresses.** The user
  principal name is only *supposed* to match the primary address — an account synced from
  on-premises Active Directory typically keeps the internal AD suffix (`user@ad.corp.com`), a
  domain that carries no mail at all. Such an address was accepted at MAIL FROM and then rejected
  by Microsoft 365 at delivery. Only a mailbox's real addresses, primary and aliases, are now
  synced, matched and shown as the primary address in the sender list. Where the sign-in name does
  match a mail address — the common case — nothing changes, because that address is in the mailbox's
  own address list anyway.
- **B2B guests are no longer synced into the sender directory.** They have no mailbox in the tenant
  and could never be a sender, so they only inflated the list — and their address is their home
  organisation's (`name_partner.com#EXT#@tenant.onmicrosoft.com` alongside the real
  `name@partner.com`), which would have put a foreign domain into the set of domains the MAIL FROM
  check treats as your own.
- The Entra setup wizard now also grants `Group.Read.All` and `Domain.Read.All`, so the new
  validation option works without a second trip to the Entra portal. Both stay unused until that
  option is switched on. **On an existing installation the wizard has to be run once more** — it
  keeps the app registration and its certificate and only adds the missing permissions.
- A SendAs denial is normally kept retryable, because it usually means Exchange has not replicated a
  freshly granted permission yet. That no longer applies when nothing vouched for the sender at all
  — not the directory, not a route, not sender validation. Such a message now fails immediately
  instead of occupying the queue for a day.
- **A missing permission no longer takes sender validation down with it.** Group and domain lookups
  are optional add-ons, and each one now fails on its own: users and aliases keep syncing, groups
  and domains that were already known are carried over, and the sync status line on the Access
  Control page names the permission to grant. Previously — switching an option on without the
  matching permission would have failed the entire directory sync.
- A missing SendAs permission is now logged at **Error** with the exact `Add-RecipientPermission`
  command, and the affected mail stays queued instead of bouncing — Exchange takes up to an hour to
  replicate such a grant, and the message goes out by itself once it is live.
- Config schema version 12: adds the `SenderRouting` section and `SenderValidation.AcceptMailboxlessSenders`.
  Purely additive — every new key defaults to the previous behaviour, so an existing installation
  keeps working unchanged until the options are switched on.
- Rules run **after** the malware scan, never before it. The scanner has to see the message
  exactly as the client sent it — otherwise a rule that strips attachments could delete the very
  part the scan is meant to catch.
- Rewriting the sender with *Set From* re-checks the new address against the allowed and blocked
  sender lists, because those ran at MAIL FROM against the original address. A rule cannot
  quietly get around the sender policy. The tenant sender check is not repeated (it is a lookup
  against Microsoft 365, and this happens mid-session); a sender the directory does not know
  fails at delivery instead.
- A rule that removes every recipient discards the message rather than queueing it. Queueing a
  message with nobody to deliver to would only produce a delivery failure and an NDR to a sender
  who did nothing wrong.
- If a rule pushes a message over the configured recipient limit, it is refused during the SMTP
  session instead of failing permanently at delivery hours later.
- Body and attachment actions are **skipped on signed and encrypted messages**, with a warning in
  the log — the signature covers exactly that content. Everything else (refusing, recipients,
  subject, headers) still applies, since those sit outside the signature.
- Records of discarded messages are kept under `mail\blocked\` alongside the malware findings but
  are marked as their own kind, so neither list shows the other's entries. They have **their own
  retention setting** rather than sharing the malware page's, which applies even when scanning is
  switched off entirely. The message itself is stored only if you ask for it — a silent drop is
  otherwise impossible to debug, but keeping every discarded message is a deliberate decision.
- The rule engine fails open. A rule that cannot work — an invalid pattern, an unparsable
  message, an unexpected error — is reported and the message is relayed unmodified. A policy
  detail must never become a mail outage. Regular expressions run under a time limit for the same
  reason: a pattern that cannot finish counts as no match rather than holding up the session.
- Rejection texts are stripped of line breaks and control characters before they are sent. They
  are written by an administrator and read by whoever is sending mail, and a newline in an SMTP
  reply would let the rest of the text be read as further protocol responses.


## 1.4.0.1084 — 2026-08-22

### Added

- **Incoming mail can now be scanned for malware.** A new *Malware Scan* page enables scanning
  through the Windows Antimalware Scan Interface (AMSI), which hands the content to whichever
  antivirus product registered a provider on the machine — Microsoft Defender registers one
  automatically, and this is not limited to Defender. The scan runs as the last gate of the SMTP
  session, before anything is queued, so a rejected message is refused with a permanent `554` that
  the sending application sees; nothing is written to the queue and no NDR is needed.

  Attachments are **decoded** before scanning and the body is scanned separately, because
  attachments travel base64-encoded and no signature matches base64 text. Attachments inside a
  forwarded mail are unpacked too, up to five levels deep.

  **The default mode is Audit**, for new installations and for existing ones upgrading to this
  version: every detection is logged, recorded and reported, but the message is still delivered.
  An update must never start rejecting mail that flowed the day before, so switching to *Enforce*
  is always a deliberate act. A recommendation reminds you while the mode is still Audit, and a
  second one appears when no AMSI provider is registered at all — in that case scanning is inactive
  no matter what is configured, because a scan without a provider returns the same answer as a scan
  that found nothing.

  **The scan fails open.** A timeout, a scanner error or an oversized part means the message is
  delivered unscanned: a broken antivirus product must not turn into a mail outage. Because that
  failure is otherwise invisible, a new threshold-based notification reports repeated scan failures.

  Handling false positives: each detection is recorded under `mail\blocked\` as **metadata only** —
  sender, recipients, subject, the attachment name and its SHA-256. The messages themselves are never
  stored, which keeps malicious content off the server but also means a false positive cannot be
  released; the sender has to send it again once it is allowed. The *Recent Detections* list on the
  new page turns a detection into an allowlist entry with one click, so nobody has to copy hashes out
  of log files. An entry allows one exact file by hash — not a sender, a name or a file type. Message
  bodies cannot be allowlisted (they differ on every mail); for those there is a scan bypass keyed on
  the authenticated user or the client IP. The envelope sender is deliberately not an option there,
  since it is freely chosen by the client and would let anyone opt out of scanning.

  Findings are visible in five places: a **Malware Today** tile on the Status page and a **Malware**
  tile in the Metrics overview — both placed next to *Failed*, since they answer the same question —
  a **Malware Scan** card in the Metrics reception section, a section in the periodic report, and
  — for rejected messages only — the rejection breakdown as *Malware detected*. Blocked and
  audit-only findings are always counted **separately**, because merging them would report
  protection that is not in place: an audit finding was delivered. They live in their own
  `malware_detections` table (metrics.db schema **v3**, additive) rather than among the rejection
  reasons, so the audit count cannot inflate the rejection totals, and so the statistics survive a
  short retention on the detection records. Config schema is now **v10**; the new section is
  purely additive.

  The page rejects input that could not work rather than storing it: the three limits accept digits
  only within their documented ranges and block saving when out of range, the scan size is entered
  in kB (stored in bytes, like the message size limit on the Servers page), a hash must be a real
  64-character digest, and a bypass address must be a valid IP or CIDR — `123` is refused instead of
  quietly becoming `0.0.0.123`. Bypass users are picked from the configured SMTP users instead of
  typed, and entries already in a list cannot be added twice. Each of these otherwise fails
  silently at runtime: a malformed hash never matches a scanned attachment, and a malformed address
  never matches a client, with nothing to say so. Bypass addresses carry an optional comment,
  stored in a parallel map like the IP whitelist's so the runtime option stays a plain address
  list; deleting an address deletes its comment with it.

  The detection notification is batched **60 seconds from the first detection** rather than 300
  seconds from the last. The restart-on-every-event batching used for delivery failures is wrong
  here: a steady trickle of detections would keep postponing the alert indefinitely, in exactly the
  situation where it is most needed.

  Finally, a **Test scanner** button on the page answers the question the provider list cannot: a
  registered provider proves an antivirus product is installed, not that scanning works. The test
  scans the standard, harmless antivirus test file as an attachment through the real scanner, so it
  exercises AMSI initialisation, the session, the MIME split and the per-part decode — the parts
  that can actually be misconfigured. It runs with the settings **currently shown on the page**,
  including unsaved ones, so a timeout or size limit can be checked before it is committed; nothing
  is sent by mail and no message is stored. A green result means the engine flagged the file; yellow
  means the scan completed but the provider waved it through, which is deliberately *not* reported
  as success — that state looks like a working filter while nothing is being caught. If the scan
  mode is `Off`, a passing test says so rather than letting a green line imply mail is being
  scanned. Expect the antivirus product to record a detection for the test file; that is the test
  working. The test runs in the ConfigTool's process, so it confirms the engine on the machine, not
  that the service's scanner started — the service reports that itself in the log at start.

- **The Logs page has a row context menu.** **Copy entry** puts the complete entry on the clipboard
  — timestamp, level, component, message and any stack trace — which is the form worth pasting into
  a ticket. Copying used to be possible only from the details panel, and only for the message text
  on its own.

- **An IP in the log can be filtered with a right-click.** Acting on a rejection used to mean
  reading the address off a log entry, switching to the IP Filtering page, pressing *Add* and
  typing it back in. The Logs page now offers every address a log entry mentions — a deny reason
  usually names both the client and the rule it matched — with a whitelist and a blacklist choice
  for each; an entry without an address says so instead of offering an empty menu.

  Picking one switches to the IP Filtering page and opens the **same dialog** the *Add* button
  opens, prefilled: the duplicate check, the validation and the comment field are the ones already
  there, and the address can be widened to a CIDR range before confirming. An address already on
  the list selects the existing row rather than opening a dialog that could only end in a duplicate
  error. Landing on the page is deliberate — the entry is added to the document but **not saved**,
  and the operator needs to see the list and the unsaved-changes marker to know that.

  Candidates are validated as addresses rather than pattern-matched, which is what keeps the menu
  usable: a log line is full of dotted and colon-separated numbers, and a build number like
  `1.3.3.1067`, a Defender platform path, a wall-clock time, or a qualified name like
  `Amsi::ScanBuffer` would otherwise all turn up as offers. Zero-padded octets are refused too —
  they are ambiguous, and an entry that reads back differently from what the log showed is worse
  than none.

- **The "Currently Blocked IPs" list on the IP Filtering page now works.** It was a stub: the
  ↺ Refresh button emptied the list, *Unblock* only removed the row from the screen, and the help
  page described all of it as a live view — so the page answered "is this address blocked?" with a
  confident, wrong "no". The service now publishes its current blocks to `data\blocked-ips.json`
  (the same file-based bridge the sender directory uses, since the two processes share no socket),
  and the page shows them with the failure count that tripped the threshold, when the block started
  and when it expires, plus a line stating how old the information is.

  The list is **read-only** — the *Unblock* button is gone. Releasing an address across process
  boundaries would need a second request file and a watcher in the service, which is a lot of
  machinery for something the default 10-minute block clears on its own; restarting the service
  drops all blocks immediately. Entries that have expired since the last write are filtered out on
  read, so a file left behind by a stopped service never reads as a live block.

- **Open recommendations are now flagged where you fix them.** Until now the sidebar showed a single
  count on the *Recommendations* entry; you still had to open that page to learn which settings it
  meant. Each configuration page now carries its own count badge in the navigation, coloured by the
  most-severe open hint on that page, and the affected card on the page itself carries a clickable
  **Recommendation** badge that jumps straight to the Recommendations page. Every badge uses the same
  bordered-pill style as the toolbar's *Unsaved changes* / *Restart required* badges, so the whole app
  speaks one badge language. The *Graph API* entry additionally shows a red **Required** badge until
  the tenant and
  client id are configured, so an unfinished setup is visible at a glance rather than only inside the
  page.

- **The recipient limit per message is now configurable** (Servers & TLS → Limits, default 500).
  It used to be a hard-coded 500 — Exchange Online's default for a mailbox's `RecipientLimits`, but
  a value an administrator can set anywhere from 1 to 1000. A tenant that had raised it saw
  GraphMailer reject mail with an immediate NDR that Exchange would have accepted, and nothing
  could be done about it short of a new build.

  The value cannot be read from the tenant: no Microsoft Graph permission the service holds
  (`Mail.Send`, `Mail.ReadWrite`, `User.Read.All`) exposes it, and the ones that do — the Exchange
  admin API and Tenant Configuration Management — require `Exchange.ManageAsApp` plus a directory
  role, i.e. tenant-wide Exchange administration rights for an SMTP relay. That trade is not worth
  making, so the limit is configured instead, validated against Microsoft's 1–1000 range at startup.
  Same for the message size, whose real ceiling is the mailbox's `MaxSendSize` (typically 35 MB).

  The help now shows how to read both values (`Get-Mailbox … | Format-List MaxSendSize,
  RecipientLimits`), explains that `RecipientLimits: Unlimited` means the 500 default rather than
  "no limit", and says to err on the high side: too high costs an Exchange rejection you can see and
  fix, too low silently refuses mail the tenant would have taken.

### Fixed

- **"Set 0 to disable the limit" for the message size never worked.** The ConfigTool hint, its
  tooltip and the help all documented it, but a `MaxSizeBytes` of 0 fails options validation and the
  SMTP listeners never start — so following the documentation took the service down. There is no
  unlimited setting (Microsoft 365 rejects anything above 150 MB anyway), so the field now starts at
  1 MB and the misleading hints are gone. A config that already carries 0 is lifted to 150 MB by the
  schema migration, which brings such an installation back up.

### Changed

- **TLS listeners now offer TLS 1.3 as well as 1.2.** The SMTP library's endpoint default is TLS 1.2
  alone, and it was never overridden — so a listener could not negotiate 1.3 however new the machine
  underneath was. TLS 1.2 remains the **floor**: handing the choice to the operating system instead
  would have been the shorter fix, but on a server whose Schannel registry still has TLS 1.0/1.1
  enabled — not unusual on the kind of machine this relay exists for — that would silently lower it.
  On Windows builds before Server 2022 / Windows 11, whose Schannel does not know TLS 1.3, the
  listener keeps offering 1.2 only. Nothing to configure; existing clients are unaffected.

- **Certificate selection now matches the subject and issuer exactly.** The subject was compared as
  a substring of the certificate's distinguished name. A DN reads `CN=mail.contoso.com, O=Contoso`,
  so that anchored the start of the name but not its end: a certificate for
  `mail.contoso.com.example.net` — or simply `mail.contoso.community` — also counted as a match,
  and since the newest expiry date wins, the wrong certificate could be picked with nothing in the
  log to suggest it. Placing such a certificate requires write access to the machine's certificate
  store, so this was never remotely exploitable; the realistic case is two similarly named
  certificates and the wrong one being served. Common Names are now compared as values rather than
  searched for as text, matching how Subject Alternative Names were already handled.

  **This is stricter than before.** An issuer configured as a fragment — `Internal`, expecting it to
  find `CN=My Internal CA` — no longer matches. Enter the CA's full name (with or without `CN=`).
  If nothing matches, no certificate is loaded and the log names the selector that found nothing.

- **Secrets left unencrypted in the configuration are now reported at startup.** `graphmailer.json`
  accepts a plaintext value where an `ENC[...]` one belongs — that is what makes the initial setup
  work — but nothing ever encrypts it afterwards. The startup check that verifies secrets only ever
  looked at values that *were* encrypted, so a plaintext Graph client secret or SMTP password stayed
  readable in the file, and in every copy and backup of it, with no signal at all. The service now
  names each affected field in a warning. Re-enter the value in the ConfigTool and save to encrypt
  it; nothing is changed automatically, and nothing stops working in the meantime.

- **Malformed IP filter rules are no longer silent.** An entry in the IP whitelist or blacklist that
  is not a valid address or CIDR range matches nothing — while the startup line still counted it as
  an active rule and no rejection ever mentioned it. On a blacklist that meant a rule the operator
  believed was blocking traffic did nothing. Such entries are now named in a warning at startup. The
  ConfigTool validates what is typed into it; this catches hand-edited and migrated configurations.

- **Dependency round: everything current, and the dependency graph is now pinned.** All runtime
  packages moved to their latest versions — the `Microsoft.*` 10.0.11 servicing band, Graph 6.5.0,
  MSAL 4.88.0, SkiaSharp 4.151.1 — plus the test tooling and the help renderer's Markdig. No
  package in the tree carries a known vulnerability.

  The `SQLitePCLRaw` security pin is **gone**, and that is a fix rather than a regression: it
  existed because `Microsoft.Data.Sqlite` used to drag in a SQLite affected by CVE-2025-6965.
  Version 10.0.11 depends on the fixed 2.1.12 itself, so the pin had done its job.

  Restore is now **reproducible**: a `packages.lock.json` per project pins all ~90 transitive
  packages with a content hash, where "pinned versions" previously covered only the packages named
  in the project files. A `nuget.config` restricts resolution to nuget.org alone instead of
  inheriting whatever feeds a machine happens to have configured, and a high or critical advisory
  in any package — direct or transitive — now fails the build rather than printing a warning.

- **Security hardening, three findings from a dependency and component review.** None of them was
  exploitable as shipped, and all three needed only a local fix:

  The service and the ConfigTool disagreed about which **MSAL** version to use — the ConfigTool
  pinned one, the service silently took whatever `Azure.Identity` brought along. Both publish into
  the same folder, so one of the two shipped DLLs won by publish order while the other application's
  `deps.json` still named the version it was built against. That is the same failure class as the
  `Microsoft.Data.Sqlite` mismatch this project already fixed once, on the library that fetches
  Graph tokens; the service now pins the same version explicitly.

  The **AMSI** interop and one network-status call resolved `amsi.dll` / `iphlpapi.dll` through the
  default search order, which looks in the application directory before `System32`. Neither is a
  Windows KnownDLL, so a file planted next to the executable would have been loaded — in the
  malware scanner's case, both disabling the scan and running as SYSTEM. Both imports are now pinned
  to `System32`.

  The **release link** on the Status page came from GitHub's API response and was handed to the
  shell unchecked, in an elevated process — a non-web string (a UNC path, a `file://` URL, any
  registered protocol handler) would have been launched with full privileges. The only page this
  application ever has reason to open is a release of its own repository, so that is what is
  accepted now: `https`, host `github.com` exactly, and a path inside `debold/GraphMailer.NET`.
  Look-alike hosts (`github.com.example.org`) and the credentials trick (`https://github.com@…`)
  fail that check, and the filter runs twice — in the service before the URL is written to its
  status file, and in the ConfigTool before the link is opened. Anything else hides the link.

- **The Logs page reads all retained log files, not just the newest two.** The service keeps seven
  days of `graphmailer-*.log`, but the page only ever read the two most recent — and only the last
  2,000 lines of those — while the counter said `(1,997 entries)` as though that were the whole log.
  Five of the seven retained days were unreachable, and searching for an error from three days ago
  returned "no matches" from a page that had never looked at that day.

  The page now loads **2,000 entries at a time** across all files with a **Load 2,000 more** button,
  and the counter states what is on screen (`newest 2,000 entries`, or `47 matches of 12,430` when a
  filter is active). Level, component and search now all apply while reading, so they cover the
  whole retained history rather than the loaded page; a search stops after 25,000 entries and says
  so instead of presenting a partial result as complete. The component dropdown lists every
  component seen while reading, so narrowing to one no longer removes the others.

- **The Messages page pages through its folders and has a search box.** It showed the newest 500
  messages per folder — the counter was already honest about that — but there was no way to reach
  older ones and no way to search at all, on the very list where one looks for a specific recipient
  or failure reason. There is now a **Load 500 more** button and a **Search** box covering sender,
  recipient, subject, status, client IP, message id and the failure reason. The search runs over the
  whole folder: every message file is read and parsed anyway, so the limit only ever protected the
  grid, never the disk.

- **Recent Activity on the Metrics page is no longer capped at a silent 200 events.** The list
  loaded the newest 200 events of the selected time range and said nothing about the cut-off, so on
  a busy relay the 24h and 90d ranges could show the same rows — and an event that was in the range
  but outside those 200 was simply unreachable. The list now loads **500 events at a time** with a
  **Load 500 more** button below it, and the counter next to the search box always states what is on
  screen (`newest 500 of 3,421`). The loaded amount survives the 5-second auto-refresh and is reset
  only by a range change or a new search term.

- **The Recent Activity search now searches the whole time range**, not just the events already
  loaded. Previously it filtered the loaded rows, so searching for a sender or an error string
  found nothing whenever the matching event sat outside the newest 200 — the case where searching
  matters most. The search runs against the statistics database shortly after you stop typing and
  still matches every field, including those shown only in the details panel. The counter reads
  `47 matches of 3,421`; a `+` (`500+ matches`) means further matches follow. On a very large
  statistics database a search stops after 25,000 events and says so in the counter rather than
  presenting a partial result as complete.

- **The Metrics rankings are the same length and admit what they leave out.** *Top hosts* showed 8
  entries and *top failure causes* 6 — two different numbers with no reason behind either — and
  nothing indicated that a 30-cause installation was seeing a fifth of the picture. Both now list
  **ten** entries and carry a `+ 18 more causes not shown` line when there are more. They stay
  rankings rather than becoming pageable lists: the question they answer is "who is worst", not
  "show me everything".

- **Every monitor now follows the same notification cadence.** How often a lasting problem was
  reported depended entirely on which monitor found it: low disk space and expiring certificates
  mailed on *every* check (hourly and daily respectively, indefinitely), while an unreachable port
  or a Graph outage mailed exactly once and then went quiet — including across a service restart,
  where the "once" silently reset. Certificates and disk space had no all-clear at all, so a
  resolved problem simply stopped being mentioned.

  There is now one shared rule, configurable on *Notifications → Repeat & Recovery*: **Repeat after
  (minutes)** (default 1440, i.e. a daily reminder; `0` reports each occurrence exactly once) and
  **All-clear notifications** (default on). It covers low disk space, both certificates, port
  outages, Graph connectivity and missing Graph permissions. One-off events — backup result, new
  version, service start/stop, failed delivery — are unaffected; they report a moment in time, not
  a state.

  A condition that *changes* still reports immediately rather than waiting out the interval (a
  certificate going from *expiring* to *expired*, or a second permission being revoked). The alert
  state is persisted to `data\alert-state.json`, so restarting during an outage no longer re-alerts,
  and an outage that began before the restart still produces its all-clear.

- **The Monitoring page now offers the same controls for all four monitors.** Each of certificate,
  disk space, port and Graph API monitoring now has an on/off switch, a check interval and its
  threshold. Previously the switches were not exposed at all and two of the four intervals could
  only be changed by hand-editing `graphmailer.json`. All of them now take effect without restarting
  the service.

- Config schema **v8**: adds `Smtp.MaxRecipients` (default 500) and repairs `Smtp.MaxSizeBytes = 0`.
  Older files migrate automatically on service start / ConfigTool open, with a backup in
  `config\backups\`.

- **The "configuration migrated" notice now shows the backup path as selectable text** with
  *Copy path* and *Open folder* buttons, instead of a plain message box you had to read and retype.
  The backup file is named after the *source* schema version (e.g. `graphmailer.json.v7-….bak` for a
  v7 → v8 migration) and timestamped in UTC, so "reveal in Explorer" is the reliable way to find it.

- **The Data Protection key ring no longer falls back to file-based keys.** Secrets in
  `graphmailer.json` are encrypted with the machine-DPAPI registry ring
  (`HKLM\SOFTWARE\GraphMailer\DataProtection`), which both real processes always reach — the service
  runs as SYSTEM and the ConfigTool's manifest forces elevation. The previous fallback to a
  file-based ring under `config\keys` could only ever trigger for a *non-elevated* start, and it was
  dangerous: the ConfigTool would encrypt a secret with a throwaway key the SYSTEM service could not
  decrypt, silently corrupting the shared config. The fallback is removed; an unreachable ring now
  fails fast with a clear message (the service aborts startup, the ConfigTool shows a dialog and does
  not save) instead of diverging in silence. Existing installations are unaffected — they have always
  used the registry ring. A leftover `config\keys` folder from an earlier non-elevated run can be
  deleted.

### Removed

- **Four configuration keys that did nothing have been removed.**
  `AdminNotifications.NotificationTypes.QueueProcessorFailure` and `.PortMonitoringSustainedOutage`
  were switches for notifications that no code ever sent, and `PortMonitoring.AlertCooldownMinutes`
  was never read. `.PortMonitoringRecovery` and `.GraphApiConnectivityRestored` are superseded by
  the new global **All-clear notifications** switch, which now covers every monitor rather than
  those two. The schema migration (v9) removes all of them; an explicit `false` on either recovery
  toggle is carried over to the global switch, so a deliberately silenced installation stays silent.

## 1.3.2.1058 — 2026-07-23

### Added

- **The Graph client certificate is now monitored.** Until now only the TLS listener certificate
  was watched. The certificate that authenticates GraphMailer against Entra was not — and it is the
  one whose expiry is unrecoverable: when it lapses, no Graph token can be obtained, mail delivery
  stops completely, and no notification can be sent about it, because sending one would need the
  very certificate that just expired.

  `CertificateMonitoringService` now checks both on the same schedule, resolving the Graph
  certificate through the same selection logic the credential uses so it can never end up watching
  a different certificate than Entra sees. A new **Graph client certificate expiring** alert (on by
  default) warns while the certificate is still valid — that is deliberately the only alert for it:

  | | TLS listener certificate | Graph client certificate |
  |---|---|---|
  | Expiring alert | yes | yes |
  | Expired alert | yes | **impossible** — no Graph token, no email |
  | Fallback when expired | — | log + **Graph Certificate** health row |

  A `Graph Certificate` row joins the health checks in the operations report and on the Status
  page, so the state is visible in the last report that did go out.

- **A "Switch on the alerts that warn you before mail stops" recommendation** (High). It names
  whichever early-warning alerts are switched off — Graph client certificate expiring, email
  delivery failed, Graph API unreachable, TLS listener certificate expiring, low disk space, SMTP
  port connectivity failure — and leaves the informational events (IP blocked, service start/stop,
  backup result) alone. It only applies once admin notifications can actually be delivered;
  before that the existing *Add a recipient* suggestion already covers the same ground.

- **A master switch for admin notifications** (Notifications page). One toggle stops every admin
  alert at once while keeping the recipient list, the sender address and all the individual event
  settings — they take effect again when it is switched back on, and the event toggles grey out
  meanwhile. Non-delivery reports and the periodic report keep their own switches, and the
  recipient list stays editable because they use it too.

  The service already had an `AdminNotifications.Enabled` flag, but the ConfigTool derived it from
  the recipient count on every save instead of exposing it; it is now an authoritative setting.

- **Recommendations are now a first-class screen in the Configuration Tool.** Until now the only
  place suggestions appeared was the periodic report email, and only two of them (update check,
  telemetry) hard-coded into the report renderer. There is now a shared catalogue of nine
  suggestions, evaluated against the saved configuration and shown on a new **Recommendations**
  page in the sidebar's Overview group, with a count badge that appears whenever something applies.

  The page is split into three collapsible sections — **Open** (expanded), **Done** and **Hidden**.
  Fixing a setting moves its suggestion from Open to Done rather than making it vanish, so the page
  stays a record of everything that was suggested and already handled. A handled suggestion keeps
  its title but shows a short confirmation line instead of the argument for it. The sidebar badge
  counts open suggestions only.

  Each suggestion names what it does and why it is worth having, is ordered by category
  (Security → Reliability → Operations → Product), and carries a **Go to setting** button that
  jumps straight to the page holding it. The catalogue:

  | Priority | Suggestion | Appears when |
  |---|---|---|
  | High | Enable TLS on the listeners that accept authentication | An enabled listener is plaintext **and** its auth mode is Optional or Required |
  | High | Authenticate to Graph with a certificate instead of a client secret | The Entra app uses a client secret and no certificate |
  | Medium | Turn on sender validation | Sender validation is off (and Graph is configured) |
  | Medium | Enable automatic configuration backups | Scheduled backups are off |
  | Medium | Send non-delivery reports | NDRs are off |
  | Medium | Add a recipient for admin notifications | No admin notification recipient is configured |
  | Medium | Turn on the update check | The weekly GitHub release check is off |
  | Low | Set the log level back to Information | The log level is anything other than *Information* |
  | Low | Consider sharing anonymous usage telemetry | Anonymous telemetry is off |

  Each suggestion carries a **priority** — the primary sort order, shown as a chip on the card and
  as a group heading in the report email — and a **Why it matters** paragraph naming the concrete
  consequence of leaving the setting as it is, kept separate from the description so the rating is
  justified in words rather than merely asserted.

  The TLS suggestion is deliberately about **credentials**, not encryption in general: a plaintext
  listener whose auth mode is *None* never sees a password and is not flagged, so the default
  port-25 relay listener stays a supported setup. It is a listener that accepts SMTP AUTH *and*
  runs unencrypted that puts passwords on the wire — and the hint names the affected listeners by
  name and port.

  Suggestions that only make sense on a finished installation carry a precondition — the two
  Graph-related ones are left out until a tenant and client id exist, the TLS one until at least
  one listener is enabled. Those appear in *no* section rather than being listed as done, since
  nothing was checked that could be called handled. So a fresh install is not flooded with advice
  about setup steps the operator has not reached yet. None of this affects the service's health
  status: they are suggestions, never findings.

- **Individual tips can be hidden permanently.** *Hide* moves a tip to the **Hidden** section and
  drops it from the report email; *Show again* brings it back. A hidden tip stays in that section
  even once the setting satisfies it, so it always shows exactly what you have hidden. Hiding is
  written straight to `graphmailer.json` the moment it is clicked — it does not wait for the Save
  button and does not create unsaved changes, so it never persists half-finished edits on other
  pages. The preference travels with configuration backups.

### Fixed

- **Three German strings in the Entra ID setup dialog are now English.** The login-URL fallback
  panel of the Entra setup progress window still carried its label and the *Open browser* / *Copy URL*
  buttons in German, against the English-only UI rule.

- **Mail carrying more than five `X-` headers was rejected outright and never delivered.** Graph
  accepts at most five custom internet headers per message and answers a sixth with HTTP 400
  `InvalidInternetMessageHeaderCollection`. GraphMailer forwarded *every* `x-` header it found, and
  because 400 counts as a permanent rejection the message was moved to `mail\failed\` with an NDR
  on the first attempt — no retry, no second chance. Ordinary mail trips this easily: `X-Mailer`,
  `X-Originating-IP`, `X-Spam-Status`, `X-Spam-Level`, `X-Virus-Scanned` and one more is enough.

  The header list is now capped at Graph's limit, and should Graph still object, the message is
  resent once without any custom headers — the mail arrives and a warning names the cause. A
  message is never lost over a header again.

- **Privacy markings, receipt requests and the `Sender` header were silently discarded.** Delivery
  rebuilds the message as a Graph object, and anything without an explicit mapping simply vanished:

  | Signal | Now carried as |
  |---|---|
  | `Sensitivity: Personal / Private / Company-Confidential` | MAPI property `0x0036` — Graph's message resource has no sensitivity field, so this is the only route |
  | `Disposition-Notification-To` (read receipt) | `isReadReceiptRequested` |
  | `Return-Receipt-To` (delivery receipt) | `isDeliveryReceiptRequested` |
  | `Sender:` (shared mailbox / "on behalf of") | `Message.Sender` |
  | `Priority: urgent` (RFC 2156) | Importance — the third signal after `Importance` and `X-Priority` |

- **Meeting invitations arrived as a nameless file.** A `text/calendar` part inside
  `multipart/alternative` carries no file name, and it was attached literally as `attachment` — no
  extension, so no mail client recognised it as an invitation. Unnamed parts now get a file name
  derived from their media type (`invite-1.ics`), and several unnamed parts in one message get
  distinct names instead of colliding.

- **Messages could be rejected as too large although they were deliverable.** The size estimate
  compared UTF-16 character counts against a byte budget and understated base64 padding. It now
  measures UTF-8 bytes and exact base64 length — and if Graph still answers 413, the message is
  retried through the draft + upload session, which moves the attachment bytes out of the request
  instead of giving up.

- **The notification sender address could not be cleared while any recipient was configured**, even
  with every notification switched off. The cross-page rule that guards the address keyed off the
  recipient list alone, so an operator who had disabled all events, the NDR admin copy and emailed
  backups still got "A sender email address is required" and had to empty the recipient list to get
  rid of it. It now keys off whether admin notifications will actually be sent.

### Changed

- **The user help is now browsable on GitHub, and the README links it.** The help sources cross-link
  each other with relative `.md` targets (which GitHub resolves), and `build-help.ps1` rewrites those
  to `.html` when it renders the shipped HTML — so the same pages read correctly both online and in
  the bundled offline help. `build-help.ps1` also gained a link check that fails the build on a
  relative `.html` target (a regression to the old scheme) or a relative link whose file is missing,
  so a broken help link can no longer slip in. The README now links the help start page (in
  *Getting started*) and adds a *Testing* section pointing at `docs/TEST_DOCUMENTATION.md`.

- **The help now carries screenshots of the Configuration Tool** (Status/overview, Graph API,
  Metrics, Recommendations, with the Entra setup wizard to follow), stored under
  `docs/help/assets/screenshots/` and styled by `help.css`. `build-help.ps1` now clears the output
  `assets/` folder before copying, so edited assets and newly added subfolders (like the screenshots)
  actually propagate on a rebuild instead of being copied into a nested `assets/assets/`.

- **Mail is now delivered strictly to the SMTP envelope recipients.** `To:` and `Cc:` headers were
  handed to Graph as-is, so an address listed in a header but never sent as `RCPT TO` received the
  message anyway — a client that splits recipients per domain would have its mail delivered to
  everyone on the list by each of its sessions. Delivery now follows the envelope; header addresses
  without a matching `RCPT TO` are logged with a warning and skipped. Every envelope recipient still
  lands in exactly one of To/Cc/Bcc, so nobody is dropped.

- **S/MIME and PGP-protected mail is now flagged in the log.** Relaying rebuilds the message, which
  invalidates the sender's signature; encrypted parts arrive as an attachment. This was a silent
  degradation and is now a warning naming the affected message.

  Everything else that cannot come along is logged at Debug, so nothing is dropped without a
  trace: the headers Graph has no place for (`Date`, `Received`, `List-*`, `Auto-Submitted` — it
  accepts custom headers only with an `x-` prefix), and the plain-text alternative of an HTML
  message (a Graph message body holds one rendering; Exchange regenerates the text part).

- **The Notifications page is reordered** to follow how the settings depend on each other:
  Notification Settings (the shared sender, also used by emailed backups) → Non-Delivery Reports →
  Admin Recipients → Admin Notifications → Notify on Events → Periodic Reports. The master switch
  now sits directly above the event toggles it governs, and is a toggle switch like the other
  switches on the page rather than a checkbox.

- **An "All" switch in the Notify on Events header** turns every event alert on or off at once. It
  reads back as on only while every single event is enabled, so it doubles as an at-a-glance
  indicator that nothing was quietly switched off.

- **The two certificate alerts are renamed to "TLS listener certificate …"**. They always watched
  the SMTP listener certificate, never the Graph client certificate used for Entra authentication,
  but the old labels did not say so. An info icon on the page and a note in the help now spell out
  the consequence: an expiring *listener* certificate can still be emailed about, an expiring
  *Graph client* certificate cannot — without Graph there is no way to send the warning — so that
  expiry needs tracking outside GraphMailer.

- **Every remaining checkbox in the ConfigTool is now a toggle switch** (Monitoring page: update
  check, telemetry, metrics, performance metrics; Logs page: auto-refresh). The rest of the app
  already used them.

- **"Send NDR copy to admin recipients" is switched off and locked while no admin recipient
  exists**, with a hint next to it saying so. It previously accepted a setting that could not do
  anything: at runtime the copy had nowhere to go.

- **The report email's Recommendations box now draws from the same catalogue**, grouped by
  category and naming the Configuration Tool page that fixes each entry. Previously it only ever
  showed the update-check and telemetry hints, and its closing sentence ("Both are switched on
  in the ConfigTool → Monitoring page") was wrong as soon as more than two applied. The email
  carries **open** suggestions only — in a recurring report, a growing block of "nothing to do
  here" would train the reader to skip the box.

- **Config schema v4 → v7.** v5 and v7 are additive: `Recommendations.Dismissed` holds the hidden
  tips (absent = nothing hidden), and
  `AdminNotifications.NotificationTypes.GraphCertificateExpiringWarning` carries the new Graph
  certificate alert (absent = on). v6 turns `AdminNotifications.Enabled`
  from a derived value into an authoritative setting — the migration fills the key in from the
  recipient count where it is missing, so an existing installation does not come back from the
  upgrade with notifications silently off. Files that bypass the migration (a restored pre-v6
  backup) are read with the same rule. Older files migrate automatically on service start and when
  the Configuration Tool opens, with the original backed up to `config\backups\`.

- `SmtpServerEntry.AuthMode` is now bound on the service side too. The key was already written to
  `graphmailer.json`; only the ConfigTool read it, so nothing else could tell "accepts credentials"
  from "no authentication at all".

## 1.3.1.1052 — 2026-07-22

### Fixed

- **Attachments with malformed or missing `Content-Disposition` headers are no longer silently
  dropped.** Attachment detection was stricter than RFC 2183 allows: only parts whose disposition
  type was literally `attachment` or `inline` were carried over to Graph. Everything else vanished
  without a trace — the mail was logged as delivered, the archived copy contained the attachment,
  but the recipient never got it. Seen in the wild with SecureBlackbox 16, which writes the file
  name where the disposition type belongs (`Content-Disposition: scan.png; filename="scan.png"`).

  Attachment classification is now shared between reception statistics and Graph delivery
  (`MimeMessageSplitter`) and follows RFC 2183 §2.8: any disposition type other than `inline` —
  including unknown or malformed tokens — is treated as an attachment. The same rework closes
  three further silent-drop gaps:
  - `.txt`/`.html` file attachments were dropped by MIME type, even with a correct
    `Content-Disposition: attachment`.
  - Attached e-mails (`message/rfc822`) were dropped, and their inner parts hoisted into the
    outer mail instead. They are now forwarded byte-exact as a single `.eml` file attachment.
  - `cid:`-referenced inline resources without any disposition header were dropped; they now
    stay embedded (Content-ID and inline flag preserved).

  By construction nothing is discarded anymore: every MIME part ends up either in the body or in
  the attachment list. The only exception is surplus renderings inside `multipart/alternative`
  (which no client displays either); those are counted and logged at Debug.

### Changed

- **The "Queued" and "Delivered" log lines now include the attachment count**, so operators can
  verify from the default Information log that a message arrived and left with its attachments —
  a mismatch between the two lines is visible without enabling Debug logging.
- **Reception statistics count attachments the same way delivery does.** Inline images and parts
  with malformed disposition headers are now included in `AttachmentCount`/`AttachmentBytes`
  (meta files and metrics), so received and sent counts describe the same thing.

## 1.3.0.1051 — 2026-07-22

A platform release: GraphMailer moves from .NET 8 to .NET 10, and every dependency follows onto
the .NET 10 line. Nothing about relaying mail changes — but **existing installations need the new
runtime**, so read the upgrade note below before updating.

### Changed

- **GraphMailer now runs on .NET 10 instead of .NET 8.** .NET 8 support ends in November 2026;
  .NET 10 is the current LTS and is supported into November 2028. Nothing about how GraphMailer
  behaves changes — this is a platform move.

  > **Upgrading an existing installation:** the target machine now needs the **.NET 10 Desktop
  > Runtime (x64)**. Use `GraphMailerSetup-<version>.exe`, which installs it for you. The bare
  > `GraphMailer-<version>.msi` now **refuses to install** when that runtime is missing, instead
  > of leaving behind a registered service that cannot start. Your configuration, secrets, queue
  > and metrics in `C:\ProgramData\GraphMailer\` are untouched by the upgrade.

- **Certificate loading moved to the current .NET API.** Self-signed SMTP certificate creation
  and the Entra setup wizard now use `X509CertificateLoader`; the constructors they used before
  are obsolete as of .NET 9. No change in behaviour or in the certificates produced.
- **Updated SkiaSharp 2.88.9 → 4.150.1**, which renders the daily-volume chart in the scheduled
  operations report. SkiaSharp 4 moved text state out of the paint object, so the chart drawing
  code was rewritten against `SKFont` and `SKPathBuilder`. The chart looks the same — same
  layout, same axis labels, same colours.
- **All framework dependencies moved onto the .NET 10 line** alongside the runtime:
  `Microsoft.AspNetCore.DataProtection`, `Microsoft.Extensions.Configuration.*`,
  `Microsoft.Extensions.Hosting.WindowsServices` and `Microsoft.Data.Sqlite` to 10.0.10,
  `Serilog.Extensions.Hosting` to 10.0.0 and `Serilog.Settings.Configuration` to 10.0.1. No
  8.0.x package remains. Behaviour is unchanged throughout: the Data Protection key ring format
  still reads existing `ENC[...]` secrets, and `metrics.db` keeps its format and migrations.
- **Opt-in telemetry: no more location data, and one wire-format change.** GraphMailer now tells
  the telemetry endpoint to skip the IP geo-lookup, so no country, region or city is recorded —
  bringing the transmitted data back in line with what the help page promises. (This applies only
  when telemetry is switched on, which it is not by default.) As a side effect of the underlying
  Application Insights SDK upgrade (2 → 3), the daily heartbeat's numeric counters now travel as
  event properties rather than measurements; this only matters for anyone running Kusto queries
  against their own telemetry instance (see `internal/TELEMETRY.md`).

## 1.2.4.1031 — 2026-07-21

Reworked list and details layout across Logs, Messages and the new Activity tab, plus a full
dependency maintenance round: every third-party component was reviewed against
`internal/DEPENDENCY_UPDATE_PLAYBOOK.md`, and all eleven security advisories that affected the
project are closed — service and ConfigTool both report no vulnerable packages at all. The
dependency work is not intended to change any behaviour.

### Security

- **Updated `Microsoft.AspNetCore.DataProtection` 8.0.0 → 8.0.29**, which pulls in
  `System.Security.Cryptography.Xml` 8.0.4 and closes seven High-severity advisories in that
  transitive dependency (GHSA-mmjf-rqrv-855v, GHSA-37gx-xxp4-5rgx, GHSA-w3x6-4m5h-cxqf,
  GHSA-g8r8-53c2-pm3f, GHSA-8q5v-6pqq-x66h, GHSA-cvvh-rhrc-wg4q, GHSA-23rf-6693-g89p).
  Data Protection encrypts every `ENC[...]` secret in `graphmailer.json`; the key ring format
  is unchanged, so existing secrets keep decrypting.
- **Pinned `SQLitePCLRaw.bundle_e_sqlite3` to 2.1.12**, closing CVE-2025-6965 /
  GHSA-2m69-gcr7-jv3q (High, memory corruption in the bundled SQLite). `Microsoft.Data.Sqlite`
  8.0.29 — the highest version available for .NET 8 — still resolves SQLitePCLRaw 2.1.6, so no
  parent update fixes this and an explicit pin was required. `metrics.db` now runs on SQLite
  3.53.3; the file format is unchanged.
- **Closed CVE-2026-44503 / GHSA-7j59-v9qr-6fq9** (High) in the Kiota libraries underneath the
  Graph SDK: their redirect handler stripped the `Authorization` header when following a 3xx to
  a different host, but forwarded `Cookie`, `Proxy-Authorization` and all custom headers. The
  Graph SDK 6 upgrade below pulls Kiota 2.0.0, well past the fixed 1.22.0.
- **Updated MailKit 4.11.0 → 4.17.0 in the integration test suite**, closing
  GHSA-9j88-vvj5-vhgr (Moderate, STARTTLS response injection allowing a SASL downgrade). MailKit
  is the SMTP *client* the tests drive the relay with — it is not part of the shipped product,
  so no deployed version of GraphMailer was ever exposed to this. The `NoWarn="NU1902"` that
  suppressed the advisory has been removed, so future MailKit advisories surface again.

### Added

- **New “Activity” tab on the Metrics page.** *Recent Activity* used to sit at the bottom of
  *Overview*, where the details of an event opened below the fold. It now has its own tab in
  which the list fills the height and the details are always visible.
- **Live search for Recent Activity.** The box in the card header filters the listed events as
  you type — across every field, including those shown only in the details panel, so an error
  message or a single sender can be found directly. A counter shows how many of the loaded
  events match, and a **✕** in the box clears the search again. The Logs page's search box got
  the same clear button.
- **Details panel for a selected event**, showing what the list no longer carries: size,
  attachment count, receiving listener, TLS, authenticated user, duration and the message id —
  or the failure reason for a failed event. Right-click copies that last line.
- **New “All” folder on the Messages page**, merging queue, failed and sent into one list,
  newest first — and the new default view. An extra **Status** column marks each message as
  *Queued* (amber), *Sent* (blue) or *Failed* (red). The 500-message cap applies to the merged
  result, so the newest messages win regardless of which folder they are in.

### Changed

- **Logs, Messages and the new Activity tab now share one layout.** Each page is a single card
  holding toolbar, list and details, instead of separate cards with a splitter between them.
  The details panel is part of the same surface as the list, opens by selecting a row and
  closes with a **✕** in its top right corner — the *▼ Details* toggle buttons are gone.
- **Details are shown as a label/value raster** with fixed label columns and fixed row heights
  instead of monospaced text with padded labels, in the same typography on all three pages.
  Values that are worth pasting elsewhere (message ids, error texts, log messages incl. stack
  traces) can be copied from the context menu. Empty fields show an em dash, so the raster no
  longer shifts depending on which fields a message happens to have.
- **The ↺ Refresh button on the Metrics and Messages pages is gone.** Both pages reload
  themselves every five seconds and offer no way to pause that, which left the button without
  a job. The Logs page keeps its Refresh button — there it works together with the
  *Auto-refresh* checkbox, which can freeze the view.
- **Upgraded the Microsoft Graph SDK from 5.105.0 to 6.2.0** (Graph.Core 4.0.1, Kiota 2.0.0).
  No functional change — mail delivery, sender directory lookups, the Entra setup wizard and the
  permission self-check all use the same SDK surface as before, and the upgrade required no code
  changes. Operators should see identical behaviour; the install grows by the
  `Microsoft.IdentityModel.*` assemblies that Graph.Core 4 brings along.
- **Kept the remaining runtime dependencies current**: Serilog 4.4.0, Serilog.Sinks.File 7.0.0,
  Serilog.Sinks.Console 6.1.1 and Microsoft.Extensions.Hosting.WindowsServices 8.0.1. Logging,
  service lifecycle and configuration behave as before. Test tooling (xunit, NSubstitute,
  coverlet, FluentAssertions, the test SDK) was updated in the same round without touching the
  shipped product.

### Fixed

- **Column widths in Recent Activity and the log list no longer snap back.** Every automatic
  refresh replaced the list contents, which made WPF re-apply the column layout and discard any
  width the user had dragged. The widths (and the selected row) now survive a refresh. The
  *Subject* column additionally moved to the end of the grid: a proportional column between
  fixed ones is re-measured to “whatever space is left” on every layout pass, which no saved
  value could override.
- **Recent Activity now honours the time range selector.** It listed the newest 200 events
  regardless of the selected 24h/7d/30d/90d range, while every other section of the page
  filtered correctly.
- **The rounded bottom corners of the list cards are no longer covered** by the grid painting
  its background over them.

## 1.2.3.1013 — 2026-07-21

### Added

- The scheduled **operations report** now ends with a **Recommendations** box listing the
  optional features that are switched off on this machine — the weekly **update check** and
  the anonymous **usage telemetry** — with one sentence each on what they do and what is (not)
  transmitted. Purely informational: neutral styling, no health warning, and the box is
  omitted entirely once both are enabled.

### Changed

- The ConfigTool's **Monitoring** page now starts with the **Update Check** and **Anonymous
  Usage Telemetry** cards (previously in the middle of the page, below the self-checks).
  Both are off by default and easy to miss when they sit further down. The help page mirrors
  the new order.
- **Relayed mail now appears in the sender's "Sent Items"** in Exchange Online. Messages
  delivered via `sendMail` were previously sent with `saveToSentItems=false`, so nothing was
  left in the sender's mailbox — only mail with attachments ≥ 3 MB (draft + upload session)
  showed up there. Every message received over SMTP now keeps a copy, matching what users
  expect from a mailbox they send as. No additional Graph permission is required
  (`Mail.Send` already covers it). Service-generated mail (NDRs, admin notifications, the
  operations report, the ConfigTool test mail) is unchanged and still leaves no copy.
- The SMTP **session summary log line** now includes the name the client announced in
  `HELO`/`EHLO` (`helo=…`, `helo=(none)` if the client never greeted). This makes individual
  clients distinguishable when several sit behind the same source IP (NAT, load balancer,
  application server). The value is client-controlled and therefore capped at 255 characters.

## 1.2.2.1012 — 2026-07-20

### Changed

#### All system emails now use a unified HTML template
- Every mail the service (and ConfigTool) generates is now styled like the existing HTML
  operations report — same header, severity banner (green/blue/yellow/red), details table
  and footer — instead of unformatted plain text:
  - all **admin notifications** (certificate expiring/expired, low disk space, IP blocked,
    auth-failure alert, Graph API error/restored, config-decryption error, backup result,
    update available, port outage/restored, service start/stop, batched delivery failures);
  - **NDRs (bounces)** — sent as multipart/alternative with a plain-text fallback, so
    legacy applications that parse bounce text keep working;
  - the **emailed configuration backup** (file name + size shown in the details table);
  - the ConfigTool's **Graph API test email**.
- The "Update available" notification now renders the release link as a button.

### Added

#### Deep mail-traffic statistics (metrics.db schema v2)
- The **Metrics page** in the ConfigTool is now split into five tabs — **Overview, Reception,
  Delivery, End-to-End, Server** — with a global time-range selector (24h/7d/30d/90d) and much
  deeper insights into how the relay is used:
  - **Reception**: SMTP session counts, TLS/auth share, sessions **aborted without QUIT broken
    down by protocol stage** (before HELO / after EHLO / after AUTH / after MAIL…) — makes
    monitoring probes that connect, authenticate and drop immediately visible and countable;
    **rejection counters by reason** (IP blacklist, missing whitelist entry, dynamic IP block,
    failed auth, blocked sender/recipient, size limit, …); top client hosts with an
    aborted-share flag; per-listener breakdown; Ø recipients (To/CC/BCC) and attachment share.
  - **Delivery**: first-try rate, retry histogram (attempts until success), delivery-variant
    split (`sendMail` vs. draft + upload session for large attachments), top failure causes
    grouped by Graph error.
  - **End-to-End**: queue latency Ø/P95/Max (SMTP receipt → Graph delivery), message funnel,
    permanent vs. expired failures.
  - **Overview**: received/delivered/failed/success rate, per-day (or per-hour) mail-flow
    chart, volume, unique senders, queued-now; the Recent Activity table gains attachment
    count, receiving listener, TLS and auth-user columns.
  - **Server**: the existing Memory/CPU/Disk charts (now following the global time range)
    plus the metrics database size.
- **New data recorded** (metrics.db migrated to **schema v2**, idempotent, existing data kept):
  - per received mail: CC/BCC counts (BCC derived from envelope vs. headers), attachment
    count/bytes, receiving listener port, TLS, authenticated user;
  - per delivered mail: retry count, queue latency, delivery variant, attachment count/bytes;
  - per failed mail: retry count and permanent-rejection flag;
  - per SMTP session: hourly aggregate buckets (client IP, listener, outcome clean/aborted/
    faulted/cancelled, last protocol stage, TLS, auth, duration) — no per-session rows;
  - per rejection: hourly aggregate buckets by reason, client IP and listener.
  The service's own health-probe connections are excluded. Retention follows the existing
  `Metrics.RetentionDays`; no new configuration keys.
- **Session summary log line**: when an SMTP session ends, the service now logs one
  Information line with outcome, last protocol stage, TLS, authenticated user, the command
  sequence and duration (replaces the bare "Session completed" line) — client aborts such as
  monitoring probes are now directly readable in the log.
- **Telemetry heartbeat** (opt-in, unchanged mechanism) now includes the new aggregates as
  anonymous counters: sessions total/aborted/faulted/TLS/authenticated, rejection counts by
  group, mails with attachments, delivered first-try/after-retry/via-upload and average queue
  latency. Counters only — still no IPs, addresses or usernames.

## 1.2.1.1009 — 2026-07-19

### Added

#### Anonymous usage telemetry (opt-in)
- The service can send **one anonymous daily report** to the developer's Application Insights
  instance to reveal the install base, version distribution and field errors. Fully opt-in:
  **Monitoring → Anonymous Usage Telemetry** in the ConfigTool (config key
  `Telemetry.Enabled`, default off) — while disabled, nothing is collected and nothing leaves
  the machine.
- **Heartbeat contents**: random install id (GUID, not derived from hardware/user/network),
  GraphMailer version, OS + .NET runtime version, uptime, received/sent/failed mail counts
  since the last report (from the local metrics DB) and the configuration shape (listener
  count, TLS/auth/archiving enabled). **Error reports** (log level Error/Fatal): exception
  type, stack trace, log message *template* (placeholders, never rendered values), component,
  Graph error code/HTTP status, occurrence count — deduplicated by fingerprint, capped at 50
  distinct errors per day. PII-free by construction: no addresses, hostnames, message content
  or exception messages are ever transmitted; the SDK's hostname tags are scrubbed.
- Transmission state (install id, last/next heartbeat) is persisted in
  `data\telemetry-status.json` and shown on the Monitoring page ("Last transmission").
  A failed transmission retries hourly and keeps its unsent counters/error reports.
- Config schema bumped to **v4** (purely additive: `Telemetry.Enabled`).

#### Weekly update check with admin notification (opt-in)
- The service can check the GraphMailer releases on GitHub once a week and report a newer
  version. Fully opt-in: **Monitoring → Update Check** in the ConfigTool (config key
  `UpdateCheck.Enabled`, default off) — while disabled, no request leaves the machine. The
  check downloads only the public release info from `api.github.com`; nothing about the
  installation is sent, and nothing is installed automatically. A failed check (no internet,
  proxy) is retried the next day instead of waiting a week.
- **Status page: new "Software Update" card** showing the installed version, the latest
  release (with *Up to date* / *Update available* badge and release-notes link), last/next
  check time, and a **Check now** button that asks the running service for an immediate
  check (file-based IPC: `data\update-status.json` + `data\update-check.request`).
- **New admin notification type "New GraphMailer version available"** (Notifications page,
  default off): one email per new release — not a weekly reminder — with both versions and
  the release link.
- **Scheduled operations report: new "Software Update" row** in the Health Checks table,
  mirroring the Status page's Software Update card: *Up to date* (OK), *Update available*
  with both versions (Warning, so it also surfaces in the report's alert summary), or
  Unknown while the check is disabled / has not run / last failed.
- **Sidebar update badge**: while an update is available, a small green pill with the new
  version number appears next to the GraphMailer name at the top of the sidebar — visible
  on every page; clicking it opens the Status page.
- Config schema bumped to **v3** (purely additive: `UpdateCheck.Enabled`,
  `AdminNotifications.NotificationTypes.UpdateAvailable.Enabled`).

### Changed

#### "Health Checks" page renamed to "Monitoring"
- The ConfigTool configuration page **Health Checks** is now called **Monitoring** — the name
  matches what the page actually configures (certificate/disk/port/Graph monitoring, metrics
  recording, update check, telemetry, log level). Renamed everywhere the page is referenced:
  sidebar entry, page title, the "Graph API Health Checks" card (now "Graph API Monitoring"),
  hint texts on the Metrics/Notifications/Status pages, and the help
  (`configuration/health-checks.html` → `configuration/monitoring.html` including all
  cross-links). Pure UI/docs rename — no config keys or behaviour changed.

#### Build number is now a running counter instead of the day-of-year
- The 4th part of the version (e.g. `1.2.0.**1004**`) is now `offset + git commit count`
  instead of "days since 2026-01-01". Every commit bumps it by one, so builds are distinct
  and reproducible from the git history — no more identical numbers for several builds on the
  same day. The derivation now lives once in `tools/Get-BuildFileVersion.ps1` (shared by all
  `build-*.ps1` scripts) and in the `_ResolveBuildNumber` MSBuild target for plain
  `dotnet build`/IDE builds, replacing the previously duplicated date arithmetic.
- A fixed offset of **1000** keeps the counter above the old scheme's highest shipped value
  (`.198`), so the version never appears to move backwards — important because the update
  check compares `FileVersion` as a four-part number.

## 1.2.0.198 — 2026-07-18

### Fixed

#### Release build could ship a stale DLL that crashes the apps (`FileNotFoundException: Microsoft.Data.Sqlite`)
- Release 1.2.0.196 shipped a `Microsoft.Data.Sqlite.dll` with assembly version 8.0.28.0
  while both `deps.json` files (and the compiled-in references) demanded 8.0.29.0 — on any
  target machine the ConfigTool's Status page (and the service's metrics access) then died
  with `FileNotFoundException: Could not load … Microsoft.Data.Sqlite, Version=8.0.29.0`.
  Root cause was a build-pipeline gap, not the target system: the floating package version
  (`8.*`) silently moved from 8.0.28 to 8.0.29 between builds, but the incremental
  ReadyToRun step never invalidated its cached compiled image (`obj\Release\R2R\`), and
  `build-release.ps1` publishes with `--no-build` from those intermediates — fresh
  `deps.json`, stale DLL. Two fixes:
  - `build-release.ps1` now deletes `bin\Release` + `obj\Release` of both projects before
    building, so every release is produced from fresh intermediates.
  - All floating NuGet versions (`8.*`, `5.*`, `1.*`, `4.*`, `2.88.*`) in the Service and
    ConfigTool projects are pinned to exact versions; upgrades are now deliberate edits.

#### ConfigTool: window opened partly off-screen on low resolutions
- On screens smaller than the designed window size (1180×860 — e.g. low-resolution server
  consoles or RDP sessions), the ConfigTool opened partly outside the visible area, and a
  minimum size larger than the screen prevented shrinking it back into view. The window
  now clamps its start and minimum size to the available work area (screen minus taskbar)
  and opens centered, so it is always fully visible; the pages scroll when the window is
  smaller than designed.

## 1.2.0.196 — 2026-07-16

### Added

#### Stack traces for troubleshooting (service + ConfigTool)
- **ConfigTool: new diagnostic log** `C:\ProgramData\GraphMailer\logs\configtool-*.log`
  (rolling daily, 7 days retention). Every error the ConfigTool shows in its UI — service
  control actions, health checks, backup/restore, Entra setup, Graph API test send,
  certificate creation, config load/save — is now also persisted with the full exception
  detail (stack trace, inner exceptions); the UI messages are unchanged. Periodic checks
  (status poller, health rows) log de-duplicated so a recurring failure appears once, not
  every 5 seconds.
- **ConfigTool: crash handling hardened.** Unobserved task exceptions (fire-and-forget
  handlers) are now caught and logged; the crash log moved from the install directory to
  the logs directory (`configtool-crash.log`, install dir remains the fallback).
- **Service: Error-level log entries always carry the stack trace.** Five catch sites
  (queue write failure, SMTP password decryption, password capture persistence, TLS
  private-key access, Graph authentication) logged only the exception message; they now
  attach the exception so Serilog writes the full trace to `graphmailer-*.log` /
  `error-*.log` at any configured log level.

#### End-user help (HTML documentation, bundled with the installer)
- New **Markdown-based user help** for administrators (not developers): a Quickstart, the
  post-install / Entra setup path, and one reference page per ConfigTool screen
  (Servers & TLS, Access Control, IP Filtering, Graph API, Mail Queue, Health Checks,
  Notifications, Backup & Restore, plus Status / Metrics / Messages / Logs and a
  Troubleshooting / FAQ / Glossary section) — 19 pages under `docs/help/`.
- **Design matches the HTML operations report** (GitHub-Primer palette, Segoe UI + Consolas),
  with GitHub-style callouts (`> [!NOTE] / [!TIP] / [!IMPORTANT] / [!WARNING] / [!CAUTION]`),
  a shared sidebar mirroring the ConfigTool navigation, breadcrumb and prev/next links, and
  relative links so the HTML works offline by double-click.
- New **`build-help.ps1`** (project root, alongside `build-release.ps1` / `build-installer.ps1`):
  renders the Markdown to standalone HTML via Markdig (cached in `%TEMP%`), with the page order
  and grouping in a single `$SiteMap`. The help carries **no own version** — its footer shows the
  same version as the EXEs (FileVersion derived identically), passed in by the installer build.
- **`build-installer.ps1` now also builds the help**, so a final installer always bundles
  program + service + help. The help tree is published under `INSTALLFOLDER\help` and harvested
  by the MSI; the Start-menu folder gains a **"GraphMailer Help"** shortcut that opens the start
  page (`help\index.html`) in the default browser. This replaces the earlier docs-link placeholder.
- **ConfigTool: in-app help.** An unobtrusive help icon in the toolbar (same place on every page)
  and the **F1** key open the help page that matches the current screen — Status → Status, Servers
  & TLS → Servers & TLS, etc. (`ApplicationCommands.Help`, opens the bundled `help\…` HTML in the
  default browser; a friendly notice appears if the help is absent, e.g. an uninstalled dev build).

#### Sensible out-of-the-box defaults (listeners, TLS certificate, IP whitelist)
- A fresh install now starts with **industry-standard SMTP listeners** — port 25 (plain),
  465 (implicit TLS) and 587 (STARTTLS), with authentication optional on the encrypted
  connectors — instead of a single plain listener on 2525.
- On first start (when no `graphmailer.json` exists) the service **generates and binds a
  self-signed `GraphMailer SMTP` certificate** so the TLS listeners work immediately. The
  certificate-creation logic is now shared between the service and the ConfigTool's
  "Create self-signed certificate" button. If certificate creation is unavailable (e.g. a
  non-elevated dev run) the TLS listeners fall back to plain with an error log, as before.
- The default **IP whitelist is pre-filled with the private address space** (RFC 1918,
  loopback, IPv6 unique-local and link-local), so the relay only accepts internal senders
  out of the box.
- These array-shaped defaults are materialised into `graphmailer.json` on first run rather
  than shipped in `appsettings.json`, avoiding the `IConfiguration` index-merge pitfall where
  a shorter user list would otherwise leak trailing default entries.
- Disabled listeners (`Enabled: false`) are now actually skipped by the service — previously
  every configured listener started regardless of the flag.

#### Single source of truth for defaults
- The ConfigTool no longer carries its own hard-coded defaults: `ConfigService` now overlays
  the user's `graphmailer.json` on top of the bundled `appsettings.json`, so a field the user
  omits inherits the same default the service uses. This also fixes a drift where the backup
  frequency defaulted to `Daily` in the ConfigTool but `Weekly` in `appsettings.json`. The
  `NdrNotifications` and `SenderValidation` defaults are now present in `appsettings.json` too.



#### Installer: firewall exception, launch-on-finish, docs-link placeholder
- The MSI now registers an **inbound Windows Firewall exception** bound to the service
  executable (`GraphMailer SMTP Relay`, program-based — no fixed port), so SMTP connections
  on any configured listener port are allowed without manual firewall rules. The rule is
  removed again on uninstall (`WixToolset.Firewall.wixext`).
- The setup bootstrapper now shows a **"Launch" button** on the success page that starts the
  ConfigTool after an interactive install (suppressed under `/quiet` and `/passive`).
- Start-menu entry stays in the existing `GraphMailer` subfolder; added a code placeholder for
  a future documentation link.

### Added

#### Failed-mail retention (`MailQueue.FailedEmailRetentionDays`)
- New setting on the **Mail Queue** page: permanently failed messages in `mail\failed\` are now
  deleted by the hourly cleanup after a retention period (default **60 days**, `0` = keep forever
  — the previous behaviour). Without a bound the folder grew indefinitely. Part of config schema
  v2 (additive).

#### Message fidelity: inline images, priority, custom headers, threading
- **Inline (CID) images** are forwarded with their `ContentId` and `IsInline` flag — previously
  `<img src="cid:…">` references broke and embedded images appeared as visible attachments. Works
  on both delivery paths (direct sendMail and draft + upload session).
- **Importance/priority** is mapped to Graph (`Importance` header, `X-Priority` as fallback).
- **Custom `X-*` headers** are forwarded (Graph only permits custom headers with the `x-` prefix;
  transport-reserved `x-ms-exchange-*` headers are skipped).
- The **original `Message-ID`** is preserved (`internetMessageId`) and **`In-Reply-To` /
  `References`** are forwarded via the underlying MAPI properties, so reply threading on the
  recipient side keeps working. Verified end-to-end against the real Graph API by a live test.

#### Fail-closed TLS option (`Certificate.FailClosed`)
- New option on the **Servers & TLS** page: *"Do not start TLS listeners without a certificate
  (fail-closed)"*. Default off — the existing behaviour (TLS listener falls back to plain SMTP
  with an error log when the certificate is missing) is unchanged. When enabled, such a listener
  is **not started at all**: the encrypted port stays closed until a certificate is available, so
  credentials and mail content can never be transmitted in cleartext by clients using
  opportunistic STARTTLS. Requires a service restart; documented in the Servers & TLS help page.
  Config schema bumped to **v2** (additive migration).

### Fixed

#### Operations report: "Avg delivery" card showed "no data" instead of the peak
- The emailed report's "Avg delivery" card could show a valid average (e.g. "298 ms") with
  "no data" underneath where the peak belongs. Root cause: `SELECT MAX(duration_ms)` returns
  the value with the column's INTEGER affinity (a `long`), while `AVG` always returns a
  `double`; the collector's scalar reader only accepted `double` and silently dropped the
  peak. It now accepts both numeric types. Same latent risk removed for the memory/CPU peak
  values. Regression test added.

#### ConfigTool could open a configuration but not save it (encryption failure)
- Saving in the ConfigTool failed with *"An error occurred while trying to encrypt the
  provided data"* whenever a secret had to be (re-)encrypted — e.g. entering a backup
  password. Root cause: `DataProtectionExtensions.BuildConfigProtector()` disposed the
  Data Protection `ServiceProvider` (a `using`) before returning the protector; the
  protector then resolved its key-ring services lazily from the disposed provider on
  `Protect()`, throwing `ObjectDisposedException` (wrapped as the DPAPI error). Loading
  worked because decrypting existing values does not hit that path — which is exactly
  why the tool could display but not save. The backing provider is now kept alive for
  the process lifetime. Regression tests added.

#### Quarantined messages no longer disappear silently
- Messages moved to `mail\failed\` because of a corrupt meta file, a missing or an unreadable
  `.eml` were only logged — the SMTP client had already received `250 OK`, so the mail vanished
  from every external viewpoint. All quarantine paths now record the failure in the metrics,
  notify the admin, and send an NDR when the sender is known (NDRs themselves stay exempt — loop
  guard).

#### Rotating the Graph client secret no longer requires a service restart
- The cached Graph client was keyed only on tenant/client-id/auth-method: rotating the client
  secret (or switching the configured certificate) via config reload kept the stale credential
  failing until a restart — a delivery outage the reload should have fixed. The cache key now
  includes a credential fingerprint (SHA-256 of the secret / the certificate selector), so the
  client is rebuilt on rotation. Certificate selection by subject name still picks up a newly
  installed certificate only on restart.

#### Messages with more than 500 recipients fail fast with a clear NDR
- Exchange Online rejects messages with more than ~500 envelope recipients; the relay now
  pre-validates and fails such messages immediately as permanent (clear NDR text) instead of
  making a doomed Graph call.

#### Queue is processed in arrival order (FIFO) with a per-send timeout
- The queue was processed in GUID-filename order — effectively random. Messages are now delivered
  in arrival order (by receipt time). Processing stays deliberately sequential to preserve this
  ordering. A hung Graph send is additionally bounded by an explicit 15-minute per-send timeout
  (generous, because large-attachment uploads legitimately take minutes) and then follows the
  normal retry schedule instead of stalling the queue.

#### Corrupt graphmailer.json no longer keeps the service down
- A syntactically corrupt config file (e.g. a truncated hand-edit) threw during configuration
  load on **every** start — the service stayed down until manually repaired. The file is now
  quarantined to `graphmailer.json.corrupt-<timestamp>` with a clear error log, and the service
  starts with built-in defaults (first-run provisioning re-seeds the listeners). Rename the
  repaired file back to restore the configuration.

#### Data Protection key-ring fallback is no longer silent
- When the registry key ring is inaccessible, the fallback to file-based keys was silent — every
  `ENC[...]` secret then failed to decrypt and only the *symptom* was reported. The fallback now
  logs an error naming the cause and the consequence.

#### Housekeeping: metrics.db compaction and bounded migration backups
- `metrics.db` never shrank: the retention cleanup deleted rows but the file only grew. The
  cleanup now runs `VACUUM` and truncates the WAL after deleting rows.
- Config schema-migration backups under `config\backups\` are now pruned to the newest 10.

#### IP blocking: periodic global sweep
- Failure histories were only pruned when the *same* IP caused another event — one-off source
  addresses (trivially rotated over IPv6) kept a dictionary entry forever. A 10-minute sweep now
  evicts expired blocks and stale failure histories globally.

#### ConfigTool: startup crash no longer leaves a window-less zombie process
- The UI-thread exception handler set `Handled = true` to keep the app alive so the user
  could read the message — correct while running, but a crash **during startup** (before
  the main window loaded) then left a windowless process holding the single-instance
  mutex, blocking every restart until killed via Task Manager. The handler now detects
  the not-yet-started case and exits cleanly (releasing the lock) after showing the error.
  (Fixed alongside the crash trigger below — a validation handler that ran during XAML
  initialization before its dependent elements existed.)

#### Missing notification sender is now a visible, save-blocking error
- Graph app-only authentication needs an explicit sender mailbox — there is no fallback
  account. A configuration without `AdminNotifications.SenderAddress` silently disabled
  **four** features (admin notifications, NDRs, scheduled reports, emailed backups): the
  service skipped every send with a log-only warning, while the ConfigTool saved the
  state without complaint (only the address FORMAT was checked, and even that didn't
  block saving). Now: a red error under the sender field on the Notifications page
  whenever something on that page depends on it, plus a save-time gate over the full
  collected configuration (covers the Backup page's email toggle) that names the
  affected features. An invalidly formatted sender also blocks saving.

#### Mail Queue page: retention fields no longer indented
- On *Archiving & Cleanup*, the "Retention (days)" input and its description were visually
  indented compared to the other entries: the fixed-width TextBox was centered inside its
  auto-sized column instead of left-aligned. Both retention rows (sent + failed) now share a
  fixed label column — fields sit flush at the card edge, hints align vertically.

#### Backup page: dead configurations are now visible errors (password, email recipients)
- The ConfigTool allowed saving an **enabled** backup schedule with **empty** password fields —
  a configuration that looks functional but never produces a backup: the service pauses
  scheduled backups without a password and only logs a warning. The Backup page now shows the
  same red validation error used for short/mismatched passwords ("A password is required for
  scheduled backups …"), re-evaluated when the schedule is toggled. Manual backups were already
  guarded. Documented on the Backup & Restore help page.
- Same class of gap for **email backups**: the toggle could be enabled and saved with an
  **empty recipient list**, and the service silently skips the email step in that state —
  not even a log line. The page now shows a red validation error ("Add at least one
  recipient …"), re-evaluated when the toggle or the recipient list changes. Both errors
  block **Save** (the existing validation gate now covers them).
- The **cross-page dependency is now visible where it bites**: emailed backups are sent
  from the sender address configured on the *Notifications* page, but nothing on the
  Backup page said so beyond a subtle subtitle. The Backup page now queries the sender
  live and shows a red error pointing to the Notifications page when email backups are
  enabled without one; conversely, the Notifications page's sender error now also lists
  "emailed backups" when only that feature depends on it. Both pages re-validate when
  they become visible, so fixing the value on one page clears the error on the other.

#### Config cleanup: dead `Api` section and never-binding keys removed
- The entire **`Api` section** in `appsettings.json` — a leftover from the Node.js
  predecessor (web dashboard on port 3000/3443 with a default password `"admin"`) that no
  code has ever read — is removed. It contradicted the "no web server, no open port"
  architecture and looked alarming in security reviews.
- Two never-binding keys removed (`CertificateExpiringWarning.DaysBeforeExpiry` — the real
  threshold is `CertificateMonitoring.WarningThresholdDays` — and
  `GraphApiConnectionError.DelayBeforeNotificationSeconds`), and the misnamed
  `IpBlockedAlert.BlockedAttemptsThreshold` is renamed to `FailureThreshold` so it actually
  binds (same value as the code default — no behaviour change).

#### Readable message metadata: proper header parsing
- Subject and Message-ID for the queue metadata (logs, metrics, ConfigTool Messages page)
  are now extracted with MimeKit's header parser instead of a manual 8 KB scan: RFC 2047
  encoded-word subjects (`=?utf-8?B?…?=`) are decoded to readable text, messages with
  large Received/DKIM header blocks no longer lose their subject, and `Subject:`-looking
  lines in the body can no longer be mis-extracted. Metadata only — delivery always uses
  the raw bytes.

#### Housekeeping & logging polish
- **Orphaned-eml cleanup runs hourly** (previously only at startup), with a 5-minute grace
  period so a message whose meta rename is still in flight is never quarantined by mistake.
- **Log rolling**: a day exceeding the 100 MB log size limit now rolls to a `_001` file
  (`rollOnFileSizeLimit`) instead of silently dropping the rest of that day's output.
- **`Smtp.MaxSizeBytes` above ~2 GB** (the library's int limit) is now clamped **with a
  warning** naming the difference between the configured and the advertised EHLO SIZE.

#### Password-capture window is logged as a warning
- While `CaptureNextPassword` is armed, **any** password authenticates that user. Each such
  authentication is now logged at Warning (previously Information) — the log is the operator's
  only signal that the capture window is open.

#### Permanent Graph rejections no longer retry for 24 hours before the NDR
- Every Graph error was treated as transient, so permanently hopeless deliveries — invalid
  recipient, sender mailbox not found (404), request too large (413), recipient limit exceeded,
  and the hybrid-tenant `MailboxNotEnabledForRESTAPI` — churned through the full
  `MessageExpirationHours` window (default 24 h) before the sender got an NDR.
  `GraphApiClient` now classifies rejections (new `GraphDeliveryException.IsPermanent`,
  conservative: auth/permission problems and throttling stay transient because an operator can
  fix them within the window), and `QueueProcessor` fails permanent rejections immediately —
  NDR after seconds instead of a day. Verified against the real Graph API by a live test.

#### NDRs are now queued and retried instead of one-shot via Graph
- NDRs were sent directly via Graph exactly once, with all errors swallowed. Since a permanent
  delivery failure usually coincides with a Graph outage, the NDR typically failed too and the
  sender never learned the mail was lost. NDRs (sender + admin copy) are now written into the
  service's own mail queue as regular messages and inherit the full retry schedule. A new
  `IsNotification` marker in the queue metadata prevents NDR-for-NDR loops: a permanently
  failing NDR is quarantined with an admin notification, but never generates another NDR.

#### Messages with several small attachments could exceed Graph's 4 MB request cap
- The sendMail-vs-upload-session routing decided per single attachment (≥ 3 MB), ignoring the
  total: a message with e.g. three 1.5 MB attachments stayed on the direct path and was rejected
  by Graph's hard 4 MB request cap (and, before the classification fix above, retried for 24 h).
  The router now estimates the total encoded request size (body + attachments × 4/3 base64
  overhead) and moves the largest attachments to the upload-session path until the direct
  payload fits.

#### Large-attachment uploads are now resumable and throttling-aware
- Upload-session chunks were sent through a bare `HttpClient` without the Graph middleware —
  no 429/`Retry-After` handling, no 5xx retry, and any single chunk failure restarted the whole
  upload from byte 0. The upload now uses the Graph SDK's `LargeFileUploadTask` (slices go
  through the standard retry pipeline) and resumes an interrupted upload once at the server's
  `NextExpectedRanges` instead of restarting. Verified by the live upload-session test.

#### Failed AUTH no longer blocks the session after a successful re-authentication
- The `Auth:Failed` session flag set by a failed AUTH was never cleared, so a client that
  mistyped its password once and then authenticated correctly **on the same connection** stayed
  blocked at MAIL FROM for the rest of the session. The flag is now removed on successful
  authentication. Regression test added.
- After Microsoft Graph accepted a message there was a window (crash, power loss, or a
  normal service stop) in which the queue files were not yet removed — on the next start
  the message was **sent again** and the recipient received it twice. Two-part fix in
  `QueueProcessor`: the post-send commit (metrics, archive/delete) no longer runs on the
  shutdown token, so a service stop can no longer interrupt it; and the delivery is now
  persisted to the meta file (`SentAt`, written atomically) **before** the cleanup, so a
  message whose commit was interrupted by a hard crash is recognised on the next pass and
  its cleanup is completed **without re-sending**. Regression tests added.
- The retry-schedule update in the queue meta file is now written atomically
  (temp + rename, like the initial queue write) — a crash mid-write could corrupt the meta
  and quarantine a still-deliverable message.

#### SMTP client received 554 for a successfully queued message (duplicate delivery)
- The metrics write ran inside the same `try` as the queue write: when recording the
  received-mail metric failed (e.g. SQLite briefly locked) **after** the message was already
  durably queued, the client got `554 Transaction failed`, re-sent the message, and the
  recipient received it twice. The metrics call is now telemetry-only: once the message is
  queued, the client always gets `250 OK`. Regression test added.

#### Temporary disk problems caused silent mail loss (554 instead of 4xx)
- A failed queue write (disk full, IO error, ACL problem) was answered with the **permanent**
  `554 Transaction failed` — conforming SMTP clients discard the message on 5xx, so a
  temporary local condition silently lost mail. The relay now answers with the **transient**
  `451 Requested action aborted: local error in processing`, so the client keeps the message
  and retries. Regression test added.

#### One faulted background worker stopped the whole service — and nothing restarted it
- The host ran with .NET's default `BackgroundServiceExceptionBehavior.StopHost`: a single
  unhandled exception in any of the ~13 background workers (e.g. a monitoring service) took
  down SMTP relaying and queue processing with it. The host now uses `Ignore` (the fault is
  still logged), `QueueProcessor` additionally guards each polling/cleanup tick so one failed
  batch cannot end delivery for the process lifetime, and the shutdown timeout is set
  explicitly (30 s).
- Neither the CLI install (`GraphMailer.exe --install`) nor the MSI configured **service
  recovery actions**, so a crashed service stayed stopped until an operator intervened.
  Both now register restart-on-failure (60 s delay, up to three restarts, failure counter
  resets daily): `sc.exe failure` in `ServiceManager.Install`, `util:ServiceConfig` in the
  MSI.

#### A single invalid listener port crashed the whole service
- An out-of-range `Port` (e.g. `0` or `70000`) or a duplicate port in the `Servers` config
  threw during listener construction and terminated the service. Listeners are now validated
  and built individually: an invalid or duplicate entry is skipped with an error log naming
  the listener and the reason, while the remaining listeners start normally. Regression
  tests added.

#### Installer: fewer interruptions on install / upgrade
- **Unnecessary .NET runtime reinstall removed.** The bootstrapper detected the runtime by
  checking for the *exact* build-time version folder (e.g. `…\Microsoft.WindowsDesktop.App\8.0.28`).
  A machine that already had a usable but older `8.0.x` (e.g. 8.0.18) reinstalled the **shared**
  .NET Desktop Runtime, which triggers Restart Manager and asks the user to close unrelated running
  .NET apps (e.g. PowerToys). Detection is now **version-tolerant** via `netfx:DotNetCoreSearch`
  (any installed .NET 8 Desktop Runtime x64 satisfies it; a net8.0 app runs on any 8.0.x), so the
  runtime is installed only when truly absent.
- **ConfigTool no longer triggers the slow "Files In Use" prompt.** On install/upgrade the MSI now
  closes a running ConfigTool up front via `util:CloseApplication` (WixCloseApplications), instead
  of the user having to wait for the generic Restart-Manager prompt and close it manually. The
  service is released by its existing `ServiceControl` stop. (Requires the `WixToolset.Util.wixext`
  extension on the MSI build, now passed by `build-installer.ps1`.)

#### Default notification subject prefix differed between service and ConfigTool
- The service defaulted the alert/report subject prefix to `[SMTP Alert]`
  (`AdminNotificationsOptions` + `appsettings.json`) while the ConfigTool defaulted to
  `[GraphMailer]` (`ConfigDocument` + `ConfigService`), so an unconfigured `graphmailer.json`
  produced a different subject than the ConfigTool advertised. Both sides now default to
  `[GraphMailer]` (the product brand).

#### ConfigTool showed different default listeners than the service
- On a fresh install the service binds the listeners from the bundled `appsettings.json` (a
  single `Plain SMTP` listener on port **2525**), but the ConfigTool's SMTP page displayed its own
  hard-coded defaults (three connectors on **25 / 465 / 587**) whenever the user config had no
  listeners — so the tool advertised a setup the service never ran. The ConfigTool now reads the
  listener defaults from the same `appsettings.json` the service uses
  (`ConfigService.ReadDefaultServers`), so the out-of-the-box view matches what the service
  actually starts. Tests added

#### Service failed to start on a fresh install (missing config directory)
- On a clean machine (no `%ProgramData%\GraphMailer`), the service crashed at startup with
  `DirectoryNotFoundException` before any logging or folder creation, so the installer's
  service-start timed out and rolled back. Cause: `AddEncryptedJsonFile` builds a
  `PhysicalFileProvider` (for `reloadOnChange`) rooted at the config directory, whose constructor
  throws when that directory does not exist yet. It now creates the directory first. Regression
  test added
- Hardening (shared Data Protection key ring): the key ring is now protected with **machine-wide
  DPAPI** (`ProtectKeysWithDpapi(protectToLocalMachine: true)`) so the **LocalSystem** service and
  the elevated (admin-user) ConfigTool reliably share the same registry keys, and
  `PersistToRegistryOrFallback` catches `SecurityException` / `IOException` (not only
  `UnauthorizedAccessException`) so a non-privileged process falls back to file keys instead of
  crashing. _Existing dev machines with a key ring from an older build: delete
  `HKLM\SOFTWARE\GraphMailer\DataProtection` once before reinstalling._

#### Queue head-of-line blocking (newly queued mail never delivered)
- `QueueProcessor` selected each batch with `EnumerateFiles().Take(BatchSize)` — the first
  *BatchSize* files by GUID filename. Messages still inside their exponential back-off
  window were skipped **but still consumed a batch slot**, so once *BatchSize* messages at
  the front of the queue were in back-off, every later message (e.g. freshly queued mail)
  was never even attempted — its `RetryCount` stayed at 0 indefinitely. The batch now
  counts only messages it actually attempts, scanning past back-off entries, so ready mail
  is always processed regardless of how many earlier messages are waiting to retry.
  Regression test added

### Added

#### Config & database schema versioning (forward-only migrations)
- `graphmailer.json` now carries a top-level **`SchemaVersion`**. On an application upgrade the
  service (at startup) and the ConfigTool (on open) migrate an older file up to the version the
  build understands — backing up the original to `config\backups\` first — so renamed/removed
  keys are handled instead of silently dropped. A config written by a **newer** build is used
  as-is with a warning (the ConfigTool shows a dialog). First migration (v0→v1) removes the
  obsolete `MailQueue.MaxRetries` / `RetryDelaySeconds` keys left by the retry-policy change
- `metrics.db` is now versioned via SQLite **`PRAGMA user_version`** (`MetricsService`). Existing
  databases are upgraded by **idempotent, forward-only** steps in a transaction-safe path —
  e.g. the `client_ip` column is added automatically, so an old database no longer has to be
  deleted. A database newer than the build is left as-is with a warning
- New `ConfigSchema` / `ConfigMigrator`; `MetricsService.ApplyMigrations`. The greenfield
  "change schemas directly" rule is retired — schema changes now bump a version + add a tested
  migration step (see CLAUDE.md)

#### Windows installer (MSI + bootstrapper)
- New WiX-based installer: a per-machine **MSI** plus a **setup.exe bootstrapper** that chains
  the **.NET 8 Desktop Runtime** prerequisite (downloaded on demand, so the package stays small;
  skipped when already present). Installs Service + ConfigTool to `Program Files`, **registers
  the `GraphMailer` Windows service** (auto-start, LocalSystem) directly from the MSI, and adds a
  Start-menu shortcut for the ConfigTool. Data stays in `ProgramData` as before. Branded with the
  app icon (setup.exe + Add/Remove Programs) and the GraphMailer logo in the setup window —
  `tools\generate-icons.ps1` now also emits `installer\graphmailer.ico`
- **Silent install/uninstall** supported: `GraphMailerSetup-<ver>.exe /quiet /norestart` and
  `… /uninstall /quiet /norestart` (also `/passive`, `/log`); or `msiexec /i|/x … /qn`. Major
  upgrades replace the previous version automatically (stable `UpgradeCode`)
- New `installer/` (`Package.wxs`, `Bundle.wxs`, `README.md`) and `build-installer.ps1`
  (publish → MSI → bootstrapper, runtime resolved/downloaded, version stamped from
  `Directory.Build.props`). Requires the WiX 5 tool (`dotnet tool install --global wix`)

#### Standards-aligned retry policy (time-based, two-phase)
- The queue retry behaviour was reworked to follow Microsoft Exchange and RFC 5321 §4.5.4.1
  instead of a short exponential back-off. It is now **two-phase and time-based**: a few fast
  **transient** retries for short blips, then a **steady** interval, until a **message
  expiration** budget elapses (measured from receipt) — only then is the message moved to the
  failed queue and an NDR is sent. Give-up is by **time, not a fixed attempt count**
- New `MailQueue` settings replace `MaxRetries` / `RetryDelaySeconds`:
  `TransientRetryCount` (default 6), `TransientRetryIntervalSeconds` (300 = 5 min),
  `RetryIntervalSeconds` (900 = 15 min), `MessageExpirationHours` (24). Defaults match
  Exchange; the old ~2.5 h window is replaced by a 24 h window (≈ 100 attempts)
- The Mail Queue page shows a **live "Calculated retry schedule"** derived from these settings,
  e.g. *"Retry every 5m for the first 6 retries, then every 15m, until the message expires 24h
  after receipt (≈ 101 attempts total)"*. The formula lives in one place (`RetrySchedule`) used
  by **both** the `QueueProcessor` and the preview, so they cannot drift apart
- The Messages page and report "failed queue" list now show a plain **attempt count** (retries
  are no longer bounded by a fixed maximum)
- **Config note**: this is a `MailQueue` schema change — re-save the configuration in the
  ConfigTool (or update `graphmailer.json`) so the new keys are written

#### Periodic operations report (weekly/monthly HTML email)
- The service can now send a **scheduled HTML operations report** (weekly or monthly) to
  the **admin notification recipients** (no separate recipient list). Off by default; the
  whole report is toggled by a single switch
- **Contents**: a status banner, mail-queue & backlog counters (failed/queued/delivered),
  a **failed-queue action list** (messages in `mail\failed\` with sender, recipient,
  subject and last error), live **health checks** (SMTP service, config secrets, TLS
  certificate, SMTP ports, disk, queue, Graph API), email **statistics** vs. the previous
  period (delivered, failed, success rate, avg delivery time, distinct senders, volume),
  a **daily-volume chart**, **top senders** and **top sending hosts**, plus system &
  performance figures
- **Design**: minimal, technical, GitHub-Primer styling; Outlook-safe (table layout,
  inline styles). The daily-volume chart is a **server-rendered PNG** (area/line, two series
  on independent scales) embedded as a **CID inline image** — both Outlook Classic and new
  Outlook strip inline SVG, so a raster image is the only chart that renders in both. PNG
  rendering uses **SkiaSharp** (new dependency, platform-neutral). All dynamic text is
  HTML-encoded
- **Scheduling**: default weekly, Monday, 07:00 (also monthly on a day-of-month 1–28).
  The scheduler holds its next-run target across ticks and hot-reloads on config change —
  it does **not** recompute the target every tick (which would never fire)
- New config under `AdminNotifications.ScheduledReport`
  (`Enabled`, `Frequency`, `TimeOfDay`, `DayOfWeek`, `DayOfMonth`). New
  `ScheduledReportOptions`, `ReportSchedule`, `ReportDataCollector`, `HtmlReportRenderer`,
  `DailyChartImage` (SkiaSharp), `ScheduledReportService`, and
  `IGraphApiClient.SendHtmlNotificationAsync` (now supports a CID inline image)
- **ConfigTool → Notifications**: a new "Periodic Reports" card (enable toggle with
  dependent controls disabled when off; frequency switches between day-of-week and
  day-of-month)
- **Metrics**: `email_events` gains a `client_ip` column (recorded for `received` events)
  to power the top-sending-hosts table. No migration path — delete `data\metrics.db` if an
  older database exists; it is recreated on next start

#### Version logged at service startup
- The service now logs its version at startup (e.g. `version 1.1.0.163`), derived
  automatically from the assembly — no manual upkeep. The four-part value equals the
  release folder name, so an operator can confirm at a glance which build is running
  (and spot a stale installed binary). New `BuildInfo` helper

#### Configuration backup & restore (portable, password-encrypted)
- The configuration (including secrets) can now be backed up to a portable, encrypted
  `*.gmbak` file. **Format**: a manifest + config ZIP wrapped in a password-encrypted
  container — PBKDF2-HMAC-SHA256 (600k iterations) + AES-256-GCM, all .NET built-ins, no
  third-party crypto. The container is authenticated, so a wrong password or a tampered
  file fails cleanly instead of producing garbage
- **Portable by design**: secrets are decrypted on backup and **re-encrypted with the
  target machine's key on restore**, so a backup restores on any machine — the registry
  Data Protection key ring is *not* needed (and isn't transportable anyway, being
  DPAPI-bound). The backup is protected by a **separate** password, independent of the
  Microsoft 365 secret
- **Scheduled backups** (service): off by default; **default schedule weekly, Sunday,
  03:00** (also configurable to daily, at a chosen time). Rotation keeps the newest
  *N* backups. Default location `%ProgramData%\GraphMailer\backups`
- **Email backups** (optional): each scheduled backup can be emailed to a dedicated
  recipient list (separate from admin-notification recipients), using the notification
  sender address
- **ConfigTool "Backup & Restore" page**: configure the schedule/rotation/password/email,
  **create a backup now**, and **restore** — file browser (defaults to the backups
  directory), password prompt, a warning before overwriting an existing configuration,
  then overwrite and reload (restart the service to apply)
- **Status notifications**: after every scheduled run the service sends an admin
  notification with the outcome — success (file, size, retention, email status) or
  failure (with the reason). New `BackupResult` notification type (default enabled);
  failures are also logged at `Error`. Comprehensive `[Backup]` logging throughout
- New config section `Backup` (`Enabled`, `Frequency`, `TimeOfDay`, `DayOfWeek`,
  `MaxBackups`, `Directory`, `Password` as `ENC[...]`, `Email.{Enabled,Recipients}`).
  New `BackupCrypto`, `BackupArchive`, `ConfigBackupService`, `BackupSchedule`,
  `BackupBackgroundService`; 32 tests

### Fixed

#### Scheduled backups now actually fire at the configured time
- The scheduler recomputed the "next run" (always a future time) on every loop iteration,
  so the fire moment was never detected — scheduled backups never ran. It now holds the
  target time until it is reached, then runs and reschedules. The next run time is logged
  (`[Backup] Next backup scheduled for …`). Regression covered by `PlanTick` unit tests
- The scheduler now picks up backup-config changes **without a service restart**: an
  options change wakes the sleeping loop and re-schedules immediately (consistent with the
  other hot-reloadable settings; backup settings are intentionally not restart-required)

#### Backup & Restore page polish
- The ConfigTool window is taller so the navigation no longer scrolls
- Backup toggles render correctly (were stretched/misaligned)
- When scheduled backups are disabled the rest of the schedule box is greyed out and
  non-interactive; the day-of-week field is greyed when frequency is not Weekly
- Time of day is validated as **HH:mm** (separate hour 0–23 / minute 0–59 fields) — invalid
  input is rejected; "Keep last N backups" has up/down steppers and a visible 1–365 range
- Backup directory is prefilled with the default path and chosen via a folder picker
  (read-only field, no free-text)
- Backup password now requires confirmation with the same rules as user passwords
  (≥ 8 chars, must match); save is blocked on mismatch
- **"Create backup now" now verifies the file exists** after writing and reports the full
  path and size (previously it could report success without writing); restore's file
  browser opens in the backups directory
- A successful **restore now triggers the "restart required" badge** (a restore replaces
  the whole configuration, so the running service is always out of date until restarted);
  the badge clears automatically once the service restart is detected
- Email recipient validation accepts normal addresses (e.g. `jane.doe@contoso.com`);
  validation centralized in a tested `EmailValidation` helper
- The backup status notification can be toggled on the **Notifications** page
  ("Configuration backup result")

#### ConfigTool no longer fails to load on a single undecryptable secret
- Previously, one `ENC[...]` value that could not be decrypted (e.g. config restored to a
  different machine, or a manually edited secret) made `ConfigService.Load()` throw and
  the ConfigTool started with **all defaults** — the entire configuration appeared empty
- Now the load is resilient: every decryptable value loads normally, only the affected
  field(s) are left blank, and the ConfigTool shows a non-blocking warning naming the
  exact JSON paths (e.g. `Users[0].Password`). Re-enter and save to re-encrypt
- `ConfigDocument.DecryptionFailures` carries the affected paths; the now-unused
  `ConfigCorruptException` was removed
- The service runtime already loaded the rest of the config (the optional config provider
  blanks an undecryptable value and continues); the [startup secret-integrity check]
  added below logs and alerts on it
- ConfigTool: undecryptable secrets are now **marked inline** so they are easy to find — a
  warning under the Graph **Client Secret** field, a warning icon on the affected rows in the
  **Users** grid, and a red dot on the **Graph API** / **Access Control** nav items. The
  markers (including the nav dots) clear when the affected value is re-entered or the config
  is saved. New `DecryptionFailureMap` helper (10 tests)

### Added

#### Startup secret-integrity check
- On startup the service now verifies that every `ENC[...]` value in `graphmailer.json`
  can be decrypted with the current Data Protection key ring (registry
  `HKLM\SOFTWARE\GraphMailer\DataProtection`). Because the user config is loaded as
  *optional*, an undecryptable secret was previously blanked silently and only surfaced
  at the first Graph call or SMTP login — typically after restoring the config to a
  different machine without its key ring
- A mismatch is now reported eagerly: `LogError` listing the affected JSON paths (field
  paths only — never cipher text or secret material) plus an admin notification
  (`ConfigDecryptionError`, enabled by default). The notification goes out via Graph API;
  if the Graph client secret itself is the undecryptable value, the log entry remains the
  signal
- New `SecretIntegrityChecker` (pure scan) + `SecretIntegrityCheckService` (one-shot
  hosted check); 13 unit tests
- ConfigTool: the Status page now shows a **"Config Secrets"** health row that runs the
  same decryptability check locally (shared key ring, no service required) — so an
  operator sees a key-ring/config mismatch **before** starting the service, e.g. right
  after a restore. When a secret cannot be decrypted, a dismissible warning banner
  appears at the top of the page naming the affected values

#### Single-instance enforcement
- The Windows service and the ConfigTool now each refuse to start a second instance,
  enforced machine-wide via a named `Global\` mutex (`GraphMailer.Service` /
  `GraphMailer.ConfigTool`). A second service process (e.g. started manually while the
  Windows service runs) would otherwise compete for the SMTP ports and the mail queue;
  a second ConfigTool would race on `graphmailer.json` writes and the file-based IPC
- The service logs `Fatal` and exits with code 1; the CLI commands
  (`--install`/`--uninstall`/`--status`) are exempt
- The ConfigTool brings the already running window to the foreground instead of opening
  a second window (falls back to an info message box across sessions)
- New `SingleInstanceGuard` (Service Infrastructure); 4 unit tests

#### Microsoft 365 Sender Validation (default off)
- MAIL FROM addresses can now be validated against the tenant directory **before** a
  message is accepted: unknown senders get an immediate `550` at SMTP time instead of
  failing at Graph delivery after 3 retries (~7 min) and landing in `mail/failed/`
- New `SenderValidation` config section (`Enabled`, `RefreshIntervalMinutes`,
  `FailClosed`) — live-reloadable, no service restart required
- **Aliases (proxyAddresses) are valid senders** and are resolved to the mailbox
  owner's Graph object id at send time — previously an alias as envelope sender
  always failed with 404 because `/users/{key}/sendMail` only accepts UPN or object id.
  Shared mailboxes (sign-in disabled) are recognized as valid senders
- Caching: periodic full directory sync (`GET /users` paged, default hourly) plus
  on-demand single-address lookup for cache misses (catches newly created mailboxes);
  negative results are cached for 5 minutes; lookups are bounded and time-limited
  (5 s) so MAIL FROM never hangs on Graph
- **Fail-open by default**: if Graph is unreachable or the permission is missing,
  senders are accepted unvalidated, a warning is logged and one admin notification
  per outage is sent; optional `FailClosed` rejects instead
- Requires the **User.Read.All application permission**; the ConfigTool's Entra
  setup wizard now grants it alongside Mail.Send (existing installations: add the
  permission manually in Entra, or re-run the setup wizard)
- ConfigTool: new "Microsoft 365 Sender Validation" card on the Access Control page
- The card shows the **directory sync status** (last sync time, user/address counts,
  next sync, last error) and offers a **"Sync now"** button. The service writes a
  status file after every sync and picks up a sync-request file dropped by the
  ConfigTool within a few seconds (file-based IPC, same pattern as password capture).
  "Sync now" is only available while validation is enabled **and the service is
  running** (the status line notes "service not running" otherwise)
- New services: `TenantSenderDirectory` (cache), `GraphDirectoryGateway` (Graph
  queries), `SenderDirectorySyncService` (periodic refresh), `GraphClientProvider`
  (GraphServiceClient creation extracted from `GraphApiClient`, now shared)
- Tests: 11 unit tests for the directory cache, 3 config round-trip tests,
  5 SMTP integration tests (Valid/Unknown/Indeterminate × FailClosed matrix)

#### Versioning
- Version properties in `src/Directory.Build.props`: `Version` 1.1.0 (manual SemVer),
  `AssemblyVersion` fixed at 1.1.0.0, `FileVersion` 1.1.0.`<build>` where the build number
  is auto-derived as days since 2026-01-01 (UTC), `InformationalVersion` 1.1.0+`<yyyyMMdd>`
- `build-release.ps1` at project root: publishes Service + ConfigTool as self-contained
  win-x64 Release into a versioned folder `C:\Build\GraphMailer.NET\Releases\<FileVersion>\`
  (cleaned before each build); the build number is computed once and passed to MSBuild
  via `/p:_BuildNumber` so folder name and embedded FileVersion always match

#### Messages page (mail folder browser)
- New read-only **Messages** page in the ConfigTool (Operations section): browses the
  service's mail directories with a folder selector (Queue / Failed / Sent)
- Columns: received timestamp, from, to, subject, status; for queue/failed entries
  additionally attempts (e.g. "2/3" vs. configured MaxRetries), last attempt time,
  last error, and (queue only) next retry time
- Auto-refreshes every 5 s while visible; capped at the newest 500 entries;
  corrupt/mid-write meta files are skipped
- Shows a hint when the Sent folder is empty because "Archive sent emails" is disabled
- Slim grid (received / from / to / subject / attempts) with a collapsible details
  panel (same pattern as the log viewer) for status, client IP, last attempt,
  last error, next retry and message ids; user-resized column widths and the
  current selection survive the 5 s auto-refresh
- Service: `MailMetadata` gained `LastAttemptAt` and `LastError`; the `QueueProcessor`
  now persists the failure time and error message of every delivery attempt into the
  message's meta.json (previously the per-attempt error existed only in the log)
- The non-delivery failure paths (corrupt meta file, missing/unreadable EML,
  orphaned EML) also record a `LastError` so every entry in `mail\failed\` carries
  a reason
- `MailMetadata` gained `SentAt`: the successful Graph delivery time is recorded and
  shown in the Messages details panel. On delivery the stale `NextRetryAt` from
  earlier failed attempts is cleared (it made archived mails look like another
  attempt was pending); permanently failed messages also clear it.
  `LastAttemptAt`/`LastError` are kept as history on delivered messages

#### Live test suite (opt-in, real M365 tenant)
- New test project `GraphMailer.Tests.Live`: 7 end-to-end tests against a real
  test tenant — sendMail delivery, ≥3 MB upload-session delivery, unknown-sender
  rejection, alias→object-id delivery, sender-directory sync and lookups
- Tests are **skipped automatically** when no tenant is configured; normal
  `dotnet test` runs stay green and never touch the network
- Credentials live outside the repository: .NET user secrets (populate via
  `tools\set-live-test-secrets.ps1`, which copies TenantId/ClientId/certificate
  reference from the ProgramData runtime config), a gitignored
  `livesettings.local.json`, or `GRAPHMAILER_LiveTests__*` environment variables (CI)
- New root `.gitignore` (bin/obj, `*.local.json`, runtime folders) in preparation
  for publishing the repository

#### Application icons
- New shared base icon (white envelope on a blue Fluent tile, accent color #0078D4)
  with per-app badges: the Service EXE shows a green play badge, the ConfigTool a
  slate gear badge (also used as the ConfigTool window icon)
- The Service EXE previously had no icon at all
- Generated by `tools\generate-icons.ps1` (multi-resolution ICO, 16–256 px,
  PNG-compressed entries) — re-run the script to change the artwork

### Changed

#### ConfigTool navigation: configuration vs. monitoring
- The sidebar is now split into three visually separated groups: **Overview** (Status),
  **Configuration** (all pages whose changes go through Save/Discard: Servers & TLS,
  Access Control, IP Filtering, Graph API, Mail Queue, Health Checks, Notifications)
  and **Monitoring** (read-only runtime data: Metrics, Messages, Logs) — previously
  the Operations group mixed editable settings with read-only viewers
- Monitoring nav items use green-tinted icons to signal "live runtime data";
  configuration items keep the neutral gray
- The **Monitoring settings page was renamed to "Health Checks"** (it configures
  certificate/disk/port/Graph API health monitoring) to avoid colliding with the
  new Monitoring nav group
- The **Logging card (log level) moved from the Metrics page to the Health Checks
  page** — it was the only editable setting on a monitoring page. Metrics is now
  purely read-only and no longer participates in Save/Discard

### Security

- **Disabled SMTP users could still authenticate**: the runtime `UserEntry` was missing
  the `Enabled` property, so the flag written by the ConfigTool was silently dropped
  during options binding and never checked. `AuthHandler.ValidateUser` now rejects
  disabled users (incl. capture mode); a regression binding test guards the contract

### Improved logging (rejection reasons)

- SMTP rejections now name the rule that caused them:
  - Sender/recipient filter: `matches block list entry '@bad.org'` / `not covered by any allow list entry`
  - IP filter: `matches IP blacklist entry '203.0.113.0/24'` / `not covered by any IP whitelist entry`
  - Dynamic IP blocking (MAIL FROM, AUTH, DATA): block expiry is included (`until 14:32:05 UTC`)
- Failed SMTP AUTH logs the reason (`unknown user`, `user is disabled`, `wrong password`,
  `no usable password configured`) — log only; the SMTP response stays generic
- MAIL FROM after failed auth names the username that failed
- Admin-notification skip names the missing setting (SenderAddress vs RecipientAddresses)

#### Large attachments require Mail.ReadWrite
- Messages with attachments ≥ 3 MB failed with `HTTP 403 ErrorAccessDenied`: Graph's
  `sendMail` request is capped at 4 MB, so large attachments are delivered via a
  draft + upload session — mailbox **write** operations that `Mail.Send` alone does
  not permit. There is no Graph alternative below `Mail.ReadWrite` for this path
  (sendMail with raw MIME is subject to the same 4 MB write-request limit)
- The Entra setup wizard now grants **Mail.ReadWrite** (application) alongside
  Mail.Send and User.Read.All. Existing app registrations: re-run the wizard
  (it grants only what is missing) or add the permission manually in Entra
- **Security recommendation**: scope the app to the allowed sender mailboxes with an
  Exchange Online Application Access Policy (`New-ApplicationAccessPolicy` against a
  mail-enabled security group) — without it, Mail.Send and Mail.ReadWrite apply to
  every mailbox in the tenant

#### Retry policy: outage-proof defaults + capped backoff
- The previous defaults (3 attempts, 60 s base, uncapped doubling) gave up
  **3 minutes** after the first attempt — any short internet outage permanently
  failed messages
- The exponential backoff is now **capped at 30 minutes** so retries keep coming
  at a sane rate during long outages instead of doubling into multi-hour gaps
- New default `MaxRetries = 10` (UI range raised to 1–20): attempts at
  0, 1, 3, 7, 15, 31, 61, 91, 121, 151 min ≈ **2.5 h delivery window**
  (20 attempts ≈ 7.5 h) — an outage well over 30 minutes no longer loses mail
- Messages page: the Attempts column now counts **tries used** — for delivered
  messages the successful attempt is included (first-try delivery shows "1/10"
  instead of the confusing "0/10"); queued/failed entries keep counting failed
  attempts so far

#### Graph API health check: real probe instead of fake mail
- The connectivity monitor "probed" Graph by sending a notification as the fake
  user `healthcheck@invalid.local` every check interval. This logged a warning
  with a full ODataError stack trace every 15 minutes — and was functionally
  dead: `SendNotificationAsync` swallows all exceptions, so the monitor could
  **never** detect an outage and always reported "reachable"
- The check now acquires a real OAuth2 token (`GraphConnectivityProbe`) with a
  fresh credential per probe (a reused credential would answer from MSAL's token
  cache and mask outages). Validates certificate/secret, app registration and
  network without sending anything — no more log noise
- Down/restored notifications now actually fire; covered by 4 new unit tests and
  a live token-acquisition test
- The check also **verifies the granted application permissions**: the probe reads
  the token's `roles` claim (no extra Graph call) and alerts when `Mail.Send`,
  `Mail.ReadWrite` or — with sender validation enabled — `User.Read.All` is
  missing. Each distinct gap is reported once (log error + admin notification)
  with a hint to re-run the Entra setup wizard

#### Port health probes no longer pollute the log
- Every PortMonitor check logged "Connection accepted" / "Session completed" at
  Information (and on TLS ports a session fault) — recurring noise per interval
- The port monitor now announces its probes via an in-process `PortProbeRegistry`;
  the SMTP session logging recognizes loopback connections within the probe window
  and logs them at Debug instead. Real client connections are unaffected
  (non-loopback traffic is never demoted)

#### Log viewer fixes
- The "Auto-scroll" checkbox had no effect on the periodic reload: the list was
  replaced every 5 s regardless, so entries moved while reading or searching.
  The checkbox is now **Auto-refresh**: enabled = live tail (reload + jump to newest);
  disabled = the view is frozen (the Refresh button still works)
- The level filter matched the selected level **exactly** (choosing Debug hid
  Information/Warning/Error). It is now a minimum-severity filter: "Debug+" shows
  the selected level and everything above it
- The selected log entry (and its details panel) survives an auto-refresh

#### Release build: framework-dependent by default
- The release publish no longer bundles the .NET runtime: **89 files / ~118 MB**
  instead of 323 files / ~260 MB. The target machine must have the
  **.NET Desktop Runtime 8 (x64)** installed (covers both apps; the service only
  needs the base runtime included in it)
- `build-release.ps1 -SelfContained` still produces the fully bundled package
  for machines where installing .NET is not an option
- Missing-runtime handling: without any .NET, the native app host itself shows a
  download dialog (ConfigTool) or console message (`GraphMailer.exe --install`)
  before managed code runs. The ConfigTool additionally verifies the service
  runtime (`DotNetRuntimeCheck`) before installing the service and points at the
  Desktop-Runtime download when a service start fails without a runtime —
  this catches mixed deployments (e.g. self-contained ConfigTool next to a
  framework-dependent service)
- The service logs the active runtime version at startup

#### Release output trimmed
- `SatelliteResourceLanguages=en`: the self-contained publish no longer includes
  the 13 localized .NET/WPF resource folders (~16 MB, 220+ files) — the app is
  English-only and the English fallback always works
- `appsettings.Development.json` is excluded from publish (dev-only)
- Release folder: 323 files / ~260 MB, everything flat in one directory

### Fixed

- **ConfigTool: misleading IP filter hint texts corrected** — the whitelist hint
  claimed whitelisted IPs "bypass authentication and sender filtering" (they don't;
  a non-empty whitelist is an exclusive allow-list and all other checks still apply),
  and the blacklist hint claimed rejection happens "before the SMTP banner is sent"
  (it happens at MAIL FROM). Both texts on the IP Filtering page and in the
  add/edit dialogs now describe the actual behavior

### Fixed (code review follow-up)

- **Log level does not require a restart** — `graphmailer.json` is loaded with
  `reloadOnChange: true` and Serilog.Settings.Configuration hot-swaps the minimum level;
  the log level was removed from the restart-badge fingerprint (the 2026-06-10 notes
  below claiming otherwise were corrected)
- Restart badge logic redesigned: the badge now reflects "config on disk differs from
  config the running service loaded". This fixes three bugs: a failed Save no longer
  suppresses the badge on retry, reverting a change and saving again clears the badge
  without a restart, and a transient `sc.exe` polling error no longer clears it falsely
- Restart-snapshot fingerprint is now JSON-serialized instead of string-concatenated
  (free-text fields like the SMTP banner could previously collide with the delimiters)
- `ConfigService.ReadLogging` now understands Serilog's string shorthand
  (`"MinimumLevel": "Debug"`); previously it was read as Information and overwritten on save
- `ConfigService.WriteLogging` no longer materializes a `MinimumLevel` section for the
  default value — it would have permanently shadowed a level configured in appsettings.json
- `Fatal` added to the log-level ComboBox; the level list is now single-sourced from
  the `LogLevels` array (a hand-configured `Fatal` was previously rewritten to `Information`)
- Service status polling (`sc.exe queryex`) moved off the UI thread (`Task.Run`);
  a wedged SCM no longer freezes the ConfigTool
- `MetricsPage` no longer runs its SQLite queries in the constructor at app startup;
  data loads when the page is first shown (as before via `IsVisibleChanged`)

## 2026-06-10

### Added

#### Non-Delivery Reports (NDR)
- New `NdrOptions` configuration class (`NdrNotifications` section in `graphmailer.json`)
  - `Enabled` — activates NDR sending globally
  - `NotifySender` — sends an NDR to the original sender (loop-safe: skipped if sender equals the configured Graph sender address)
  - `NotifyAdmin` — sends a copy of the NDR to admin recipients
- `IAdminNotificationService.SendNdrAsync` — new method for routing NDRs; fire-and-forget, never enters the mail queue
- `AdminNotificationService.SendNdrAsync` — implementation including NDR body with From, To, Subject, Message-ID, Sent timestamp and delivery error
- `QueueProcessor` calls `SendNdrAsync` after a message permanently fails (after all retries exhausted)
- NDR section wired into `ConfigService` (read/write round-trip for `graphmailer.json`)
- NDR card on the **Notifications** page in ConfigTool with three toggle switches
- Service registration: `NdrOptions` bound via `IOptionsMonitor<NdrOptions>` in `Program.cs`
- 7 new unit tests in `AdminNotificationServiceNdrTests`:
  `SendNdrAsync_Disabled_DoesNotSend`, `SendNdrAsync_NotifySender_SendsToOriginalSender`,
  `SendNdrAsync_NotifyAdmin_SendsToAdminRecipients`, `SendNdrAsync_BothEnabled_SendsTwice`,
  `SendNdrAsync_EmptyFrom_SkipsSenderNdr`, `SendNdrAsync_FromEqualsAdminSender_SkipsSenderNdrToPreventLoop`,
  `SendNdrAsync_NoSenderAddress_DoesNotSend`

#### Log Level Configuration
- New `LoggingSection` in `ConfigDocument` (`DefaultLevel`, default `"Information"`)
- `ConfigService` reads and writes `Serilog → MinimumLevel → Default` in `graphmailer.json`
- **Logging card** added to the **Metrics** page in ConfigTool: ComboBox with levels Verbose / Debug / Information / Warning / Error
- `MetricsPage` now participates in the full config load/save/discard cycle (`LoadFrom` / `CollectTo`)

#### "Restart Required" Badge
- Toolbar badge "⚠ Restart required" (orange) appears after saving settings that cannot be applied without a service restart
- Settings that trigger the badge: SMTP listeners (port, mode, auth), SMTP banner, max message size, TLS certificate, mail queue directory, polling interval (log level was initially included but removed on 2026-06-11 — it hot-reloads)
- Badge clears automatically when a service restart is detected via two mechanisms:
  - **Slow restart** (> 5 s): detected when the service transitions STOPPED → RUNNING in the status poller
  - **Fast restart** (< 5 s, e.g. Restart button): detected by PID change while service remains in RUNNING state
- Status poller upgraded from `sc query` to `sc queryex` to obtain the service PID for restart detection

### Fixed

#### Certificate Store Tests (3 previously failing)
- `LoadCertificate_SubjectMatch_ReturnsCert`, `LoadCertificate_SubjectAndIssuerMatch_ReturnsCert`,
  `LoadCertificate_MultipleMatches_ReturnsLatestExpiry` were failing because `RSA.Create(2048)`
  produces an ephemeral CNG key with no Windows KSP backing file; after `store.Add()` + `store.Close()`,
  the cert was re-read with `HasPrivateKey = false`, causing `CertificateStoreService.LoadCertificate()`
  to filter it out
- Fixed by exporting the ephemeral cert to PFX and reimporting with `PersistKeySet | Exportable`,
  which writes the private key to a real KSP container
- Added `DeletePersistedKey()` cleanup helper (calls `RSACng.Key.Delete()`) called in each test's
  `finally` block to remove the KSP container after the test
- Bonus: `IssuerMismatch` and `SubjectNotFound` tests now pass for the correct reason

### Changed

#### ConfigTool — Scrollable Lists
- All DataGrids that accept user-managed entries now have `MaxHeight="240"` so they scroll
  internally instead of growing the page. Affected grids:
  - **IP Filtering**: `WhitelistGrid`, `BlacklistGrid`, `BlockedGrid`
  - **Access Control**: `UsersGrid`, `SendersGrid`, `BlockedSendersGrid`, `RecipientsGrid`, `BlockedRecipientsGrid`
  - **Notifications**: `RecipientsGrid`
  - **Servers & TLS**: `ListenersGrid`

#### ConfigTool — MetricsPage lifecycle
- `MetricsPage` is now created eagerly at startup (alongside all other config pages) so that
  `CollectTo` always runs on Save and `LoadFrom` always runs on Discard, even if the page was
  never navigated to

#### Tests
- `AdminNotificationServiceTests.CreateService` updated to pass an `IOptionsMonitor<NdrOptions>`
  (with `Enabled = false`) as the new third constructor argument
- `TEST_DOCUMENTATION.md` updated: total 338 tests (300 unit · 38 integration),
  new section "AdminNotificationService — NDR" with 7 rows

---

### Notes on live reload vs. restart

Settings marked with ⚠ in the ConfigTool require a service restart because they are consumed
at process startup and cannot be hot-reloaded:

| Setting | Reason |
|---|---|
| SMTP listeners (port, mode, auth, name) | `SmtpRelayService` starts listeners once on startup |
| SMTP banner, max message size | Read once in `BuildServer()` at startup |
| TLS certificate (store, subject, issuer) | Bound via `IOptions<>` (not Monitor); loaded once |
| Mail queue directory | Stored as field in constructor of `QueueProcessor` and `MailQueueWriter` |
| Polling interval | Used to create `PeriodicTimer` at startup |

All other settings (Graph API credentials, access lists, IP filtering, notifications, NDR,
monitoring thresholds, metrics, mail queue retries/batch/archive) are picked up live via
`IOptionsMonitor<T>` without restarting the service. The log level also reloads live:
graphmailer.json is registered with `reloadOnChange: true` and Serilog.Settings.Configuration
subscribes to configuration change tokens.
