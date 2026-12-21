# GraphMailer architecture

This page is for developers. It explains how the two programs fit together, where data lives and
where to start reading. Rules for texts and the UI are in `docs/design/`, user help in
`docs/help/`.

## Two programs, no network between them

| Program | Project | Runs as | Job |
|---|---|---|---|
| `GraphMailer.exe` | `src/GraphMailer.Service` | Windows service (LocalSystem or `NT SERVICE\GraphMailer`) | Accepts SMTP, queues, delivers through Microsoft Graph, monitors, sends alerts and reports |
| `GraphMailer.ConfigTool.exe` | `src/GraphMailer.ConfigTool` | Desktop app, elevated (UAC manifest) | Edits the configuration, shows status, messages, logs and metrics |

The ConfigTool references the service project and uses its internal types (configuration,
recommendations, rules, paths). Both publish into the same folder and share every DLL.

They never talk over a socket or pipe. They share files under `%ProgramData%\GraphMailer`:

```
%ProgramData%\GraphMailer\
├── config\graphmailer.json   configuration; secrets as ENC[...], SMTP passwords as PBKDF2 hashes
├── data\metrics.db           SQLite: statistics and message history (written by the service only)
├── data\*.json / *.request   small status and request files (sender directory, update check,
│                             blocked IPs, alert state)
├── logs\                     graphmailer-*.log, error-*.log, startup-*.log, configtool-*.log
├── mail\queue|sent|failed\   {guid}.eml + {guid}.meta.json per message
├── mail\blocked\             records of rejected or discarded messages
└── backups\                  encrypted configuration backups (*.gmbak)
```

`AppPaths` resolves these paths (`GRAPHMAILER_DATA_DIR` overrides the base for tests). The mail
and backup folders can be moved in the configuration. The data folder and the Data Protection
key ring `HKLM\SOFTWARE\GraphMailer\DataProtection` are restricted to SYSTEM, Administrators and
the service account (`AccessHardening`, applied by setup via `GraphMailer.exe --harden` and
checked at every start).

## The path of a message

```
client ──TCP──► GuardedEndpointListenerFactory   IP filter, blocking, connection limits (554/421)
          SMTP ► SmtpUserAuthenticator            AUTH against SMTP users (hash check)
               ► SmtpMailboxFilter                MAIL FROM / RCPT TO: sender and recipient lists,
                                                  allowed senders per user, sender validation,
                                                  disk space reserve (QueueStorageGuard, 452)
               ► SmtpMessageStore (DATA)          malware scan (AMSI) → message rules → MailQueueWriter
                                                  ──► mail\queue\{guid}.eml + .meta.json, reply 250
QueueProcessor (QueueIndex in memory, woken by QueueWakeSignal; up to 4 sends, 1 per mailbox)
               ► SenderRouter / TenantSenderDirectory   which mailbox sends (alias → owner, relay mailbox)
               ► GraphApiClient                   sendMail (< 3 MB) or draft + upload session;
                                                  GraphMessageBuilder builds the Graph message,
                                                  GraphErrorClassifier sorts the errors
               ► success: delete or move to sent\ │ failure: RetrySchedule, Retry-After, mailbox hold
                 give up after MessageExpirationHours → failed\ + non-delivery report
```

Every step writes to the message history in `metrics.db` (`MessageTrace`), which the Messages
page shows as a timeline. A statistics write never changes the SMTP outcome. `MetricsSchema`
creates and migrates the tables (`PRAGMA user_version`); `MetricsQueries` holds the read queries
that the weekly report and the ConfigTool's Status and Metrics pages share, so they count alike.

Retries are time-based (`RetrySchedule`, also used by the ConfigTool preview): fast retries, then
a steady interval, until the expiration time. Permanent Graph rejections fail at once
(`GraphDeliveryException.IsPermanent`). Throttling holds only the affected mailbox
(`MailboxHolds`). `QueueRetention` cleans up `sent\`, `failed\` and orphaned queue files hourly.

## Configuration

- The service reads `appsettings.json` (scalar defaults) overlaid with `config\graphmailer.json`
  into the `Configuration/*Options.cs` classes and reads them through `IOptionsMonitor<T>`, so
  most changes apply without a restart. Array defaults (listeners, allowed IP ranges) are seeded
  once into `graphmailer.json` by `FirstRunProvisioner` (`DefaultConfiguration`).
- The ConfigTool reads and writes the same file through `ConfigService` into `ConfigDocument`.
  Every setting therefore exists twice; `ConfigSchemaLoadTests` and `ConfigSchemaBindingTests`
  keep the two sides in step.
- `ConfigSchema` migrates older files on service start and ConfigTool open, with a backup.
- Settings that need a restart are listed in `RestartSnapshot` (ConfigTool `Helpers/`); the ConfigTool
  shows a restart hint when they differ from what the service runs with.
- Validators (`Infrastructure/Validation`) reject bad values when the options are read.

## Background services in the service

Besides `SmtpRelayService` and `QueueProcessor`: monitors for certificates, disk space, ports,
the mail queue (`QueueMonitoringService`, fed by `QueueActivity`) and the Graph connection; `SenderDirectorySyncService` (tenant mailboxes for sender validation and
routing); `AdminNotificationService` (alerts with reminders and all-clear); scheduled report;
backup; update check; optional telemetry; secret integrity check. Each is a `BackgroundService`
registered in `Program.cs`.

## ConfigTool structure

- `MainWindow`: shell with navigation, title-bar settings search (`SettingsIndex`), save bar and
  service status, split into partial files by topic (`MainWindow.Navigation.cs`, `.Search.cs`,
  `.ServiceStatus.cs`, `.Recommendations.cs`). Pages live in `Views/` (code-behind, no MVVM); the ten settings pages
  implement `ISettingsPage` (`LoadFrom`, `CollectTo`, `SaveBlocker`) for their part of
  `ConfigDocument`, and the main window loads, checks and saves them in one loop.
- `Controls/` and `Themes/`: own components on top of the WPF Fluent theme (see
  `docs/design/configtool-ui.md`).
- `Data/`: read-only access to what the service writes: mail folders, logs, `metrics.db`
  (message trace, rule statistics; shared figures come from `MetricsQueries` in the service).
- `Services/`: Graph test and lookup, Entra setup wizard, script generators, requeue of failed
  mail.
- `Helpers/`: UI and validation helpers, `ServiceControl` (sc.exe) and the Status page health
  checks (`HealthChecks`).
- Statistics and the message history are read straight from `metrics.db` (read-only).
- `tools/UiSnapshots` renders every page and dialog headless for the before/after gallery.

## Tests

| Suite | Runs on | Covers |
|---|---|---|
| `tests/GraphMailer.Tests.Unit` | Windows | Service and ConfigTool logic, lint tests for texts and styles |
| `tests/GraphMailer.Tests.Integration` | Windows, Linux | Real SMTP sessions against `SmtpTestHost` |
| `tests/GraphMailer.Tests.Live` | Opt-in | Real delivery in a Microsoft 365 test tenant |

Installer tests (`tools/Test-Installer.ps1`) run in the release workflow. Every test is listed in
`docs/TEST_DOCUMENTATION.md`; `TestDocumentationTests` checks that none is missing.

## Build and release

- `build-debug.ps1`, `build-release.ps1`, `build-help.ps1`, `build-installer.ps1` (WiX 5: MSI +
  bootstrapper that installs the .NET 10 Desktop Runtime).
- Versions: `Version` in `src/Directory.Build.props`; the fourth number is 1000 + git commit
  count (`tools/Get-BuildFileVersion.ps1`).
- Workflows: `ci.yml` (push to main, weekly), `release.yml` (tag `v*` → tests, installer tests,
  draft release with attestations), `ui-snapshots.yml`, `dependency-update.yml` (monthly).
- NuGet lock files and vulnerability audit for every project (`Directory.Build.props`).
