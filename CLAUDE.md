# GraphMailer.NET — agent instructions

Windows SMTP relay that delivers through Microsoft Graph: a .NET 10 worker service
(`GraphMailer.exe`, Windows service) and a WPF Configuration Tool (`GraphMailer.ConfigTool.exe`,
elevated, separate process). win-x64 only. How the code fits together:
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md). Read it before changing more than one file.

## Working agreements

- Chat with the maintainer in **German**. Code, comments, UI, logs and docs are **English**
  (British spelling, see the text rules).
- Commit to `main` only when asked. Feature work goes on a branch with a PR when the maintainer
  asks for one. Rulesets protect `main` (no deletion, no force push) and `v*` tags (no update,
  no deletion).
- **Public repository.** Never commit tenant ids, mailbox addresses, secrets or customer data.
  Live-test values live in .NET user secrets. Details of an unfixed vulnerability stay out of
  issues, commits and PRs until the fix is released (see SECURITY.md).
- Every user-visible change gets a `CHANGELOG.md` entry, and the matching help page in
  `docs/help/` is updated in the same change (verify values against the code, never guess).
- **Zero warnings**: CI builds with `-warnaserror`. Fix new warnings; a deliberate exception is
  a local `[SuppressMessage(..., Justification = "...")]`, never a blanket switch.
- **Schema changes go through versioned migrations**: `ConfigSchema.Current` for
  `graphmailer.json`, `PRAGMA user_version` in `MetricsSchema` for `metrics.db`. Bump, add a
  step, add tests. Never change a shape silently.
- Prefer built-in .NET mechanisms (Options + `IOptionsMonitor`, `IValidateOptions`,
  `BackgroundService`/`PeriodicTimer`, Data Protection, X509 APIs) over own code. Serilog is the
  only logging framework.
- Dependency updates: the monthly workflow handles them (`tools/Update-Dependencies.ps1`,
  limits with reasons in `tools/dependency-policy.json`). Manual updates: one package per commit.

## Guardrails by topic (read the file before working in that area)

| Area | Rules | Checked by |
|---|---|---|
| Visible texts (UI, emails, installer, help) | `docs/design/ui-texts.md` | `TextLintTests` |
| ConfigTool look and layout | `docs/design/configtool-ui.md` | `StyleLintTests` |
| ConfigTool keyboard, screen readers, contrast | `docs/design/configtool-ui.md` (Keyboard and screen readers) | `AccessibilityLintTests` |
| Settings search | every new setting gets an entry in `Helpers/SettingsIndex.cs` | `SettingsIndexTests` |
| Config schema (both sides) | checklist below | `ConfigSchemaLoadTests`, `ConfigSchemaBindingTests`, `SettingDefaultsTests`, `SettingRangesTests` |
| Tests | `docs/TEST_DOCUMENTATION.md` | — |
| Installer | `installer/README.md` | `tools/Test-Installer.ps1` (release workflow) |

Short form of the UI rules: Fluent theme only, no literal colours, fonts, paddings or corners in
views; use a standard WPF/Fluent control first, otherwise a reusable component in
`Themes/Components.xaml`; every page works at 960 × 680; tables use the full width. When a text
changes, change it everywhere it shows (view, `SettingsIndex`, `tools/UiSnapshots/Catalog.cs`,
tests, help). Notification subject lines change only with a changelog entry naming old and new.

UI changes are reviewed as before/after images from the `UI snapshots` workflow (runs on push to
`claude/**`; push once at the end, every push cancels the running job).

## Security rules (a violation is a bug)

- Data folder `%ProgramData%\GraphMailer` and key ring `HKLM\SOFTWARE\GraphMailer\DataProtection`
  are restricted to SYSTEM, Administrators and the service account (`AccessHardening`). Do not
  widen them; existing installations must keep working after an update.
- Secrets in `graphmailer.json` are `ENC[...]` (Data Protection, machine key ring only, no file
  fallback). SMTP user passwords are stored as PBKDF2 hashes, never encrypted or plain.
- Compare secrets with `CryptographicOperations.FixedTimeEquals`.
- IP filter and blocking apply at connect (`GuardedEndpointListenerFactory`) and again at
  MAIL FROM. Connection limits answer 421.
- Auth failure reasons go to the log only; SMTP replies stay generic.
- TLS certificate SAN matching is exact. Queue file names are GUIDs, never user input.
- The Entra wizard grants only the Graph permissions the configuration needs
  (`GraphPermissions` is the single list for wizard and monitor).
- The service may run as `NT SERVICE\GraphMailer`; never assume LocalSystem rights.
- Links from the elevated ConfigTool open unelevated through the desktop shell (`ExternalLink`).

## Config schema checklist

The service reads `Configuration/*Options.cs`; the ConfigTool reads and writes `ConfigDocument`
through `ConfigService`. For every added, renamed or removed setting:

- [ ] `*Options` property, `ConfigDocument` property and `ConfigService` Read/Write use the same
      key and default (also `appsettings.json`)
- [ ] page `LoadFrom`/`CollectTo`, range in the XAML and in the help table
- [ ] restart needed? Then add it to `RestartSnapshot` (ConfigTool `Helpers/`), otherwise not
- [ ] `SettingsIndex` entry, help page, changelog
- [ ] tests in both ConfigSchema test files; a migration step if the shape changes

## Build and test

- `global.json` pins the .NET 10 SDK (newest installed 10.0 feature band), so a newer SDK on the
  machine or a CI runner does not build the release. Change it together with the target framework.
- `.\build-debug.ps1` (Debug output `C:\Build\GraphMailer.NET\Debug\`; a plain `dotnet build`
  without `-c Debug` misses the redirect). Stop the service and close the ConfigTool first.
- After every change: `dotnet test tests/GraphMailer.Tests.Unit` and `…Tests.Integration`.
  `…Tests.Live` (real tenant, opt-in) when the Graph path changes.
- New class → unit tests; SMTP interaction → integration test; config option → default and
  invalid input; security logic → every branch; bug fix → regression test. Every new test gets a
  row in `docs/TEST_DOCUMENTATION.md` (`TestDocumentationTests` fails otherwise). Names: `Subject_Condition_ExpectedResult`.
- New constructor dependency of an SMTP session class → also register it in
  `tests/GraphMailer.Tests.Integration/Smtp/SmtpTestHost.cs`.
- Linux (cloud): build and integration tests work; unit tests need Windows. Set
  `EnableWindowsTargeting=true`, never commit lock-file changes made on Linux, delete stray
  `src/*/C:/` folders.

## Logging

Prefix every message with the component (`[SmtpRelay]`, `[QueueProcessor]`, `[GraphApi]`),
structured templates only. Debug = per-request flow, Information = business events, Warning =
rejections with the concrete reason, Error = needs an operator, Fatal = cannot continue. No
message content, passwords or tokens in logs. A warning that is the operator's only signal
(for example mail passing unscanned) gets a test that asserts it.

## Releases

Only the maintainer decides when to release. `tools/New-Release.ps1 -CoverageReviewed [-Push]`
in **PowerShell 7** (5.1 breaks on git warnings) after `tools/coverage.ps1 -IncludeLive` (admin
shell). The tag starts `.github/workflows/release.yml`, which builds, tests the installer and
drafts the release. The README "is out" note names the released version. Before a release,
regenerate the help and README screenshots. Afterwards bump `<Version>` in
`src/Directory.Build.props`. Never build a release locally for distribution.
