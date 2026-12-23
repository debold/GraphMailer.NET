# GraphMailer.NET – Test Documentation

**Total: 2716 tests** (2596 unit · 120 integration) plus **13 opt-in live tests** against a real M365 test tenant — last updated 2026-12-21

> **Maintenance rule**: Every new test must be documented in this file before the PR/commit is considered complete.  
> Add a row to the matching section. If a new section is needed, follow the existing heading pattern.

## Code coverage

`.\tools\coverage.ps1` runs the unit and integration suites with the coverlet collector and
prints line and branch coverage per assembly and per folder, plus the files with the most
uncovered lines. `-IncludeLive` adds the live suite; without it the Graph path reads lower than
it is. Results go to `C:\Build\GraphMailer.NET\Coverage\` (`summary.txt` + Cobertura XML).
WPF code-behind is left out of the gap list (`-IncludeUi` lists it) because it is not
realistically unit-testable.

CI runs the unit and integration suites through the same script (`-NoBuild`) on every push to
`main`, so each run's summary on GitHub shows the coverage per assembly and folder and the files
with the most uncovered lines.

Coverage is a tool for finding untested code, not a quality score. There is no threshold that
fails a build.

> **Release rule**: run `.\tools\coverage.ps1 -IncludeLive` before every release and review the
> gap list. Untested security or decision logic (authentication, encryption, IP blocking, retry and
> give-up decisions, option validators, message rules) gets its tests before the release is
> published. Other gaps are a judgement call and are noted rather than blocking.

## Mutation test

Once a month, after the dependency update, the *mutation-test* job of
`.github/workflows/dependency-update.yml` runs Stryker.NET on the delivery path (QueueProcessor,
RetrySchedule, MailQueueWriter, AtomicFile, SmtpMessageStore, GraphApiClient) against the unit
tests. It changes the code in small ways and counts the changes no test notices. The score per
file is in the run summary; the surviving mutants are in the `stryker` artifact (HTML report, 30
days). The score was 43 % in December 2026; the surviving mutants are the list of tests still
missing. The run never fails on the score.

## Installer tests

`tools/Test-Installer.ps1` tests the built setup end to end — fresh install and upgrade from the
previous release, a message through the running service, TLS, uninstall. It changes the machine,
so it runs in the release workflow on GitHub runners (*Actions → Release*), not with `dotnet test`.
The list of checks is in `installer/README.md` → *What the installer tests check*.

---

## Unit Tests — `GraphMailer.Tests.Unit`

### AuthHandler (`Infrastructure/Security/AuthHandlerTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ValidateUser_PlaintextPassword_ValidCredentials_ReturnsTrue` | Correct username + correct plaintext password | `true` |
| `ValidateUser_PlaintextPassword_WrongPassword_ReturnsFalse` | Correct username + wrong plaintext password | `false` |
| `ValidateUser_UnknownUser_ReturnsFalse` | Username does not exist in config | `false` |
| `ValidateUser_UsernameIsCaseInsensitive` | Username stored as `Alice`, validated as `ALICE` | `true` (case-insensitive match) |
| `ValidateUser_NoUsers_ReturnsFalse` | Empty user list in config | `false` |
| `ValidateUser_EncryptedPassword_ValidCredentials_ReturnsTrue` | Password stored as `ENC[...]`, correct plaintext supplied | `true` |
| `ValidateUser_EncryptedPassword_WrongPassword_ReturnsFalse` | Password stored as `ENC[...]`, wrong plaintext supplied | `false` |
| `ValidateUser_CorruptEncryptedPassword_ReturnsFalse` | `ENC[invalid-ciphertext]` in config | `false` |
| `ValidateUser_CorruptEncryptedPassword_LogsError` | `ENC[invalid-ciphertext]` in config | `LogError` containing `"Failed to decrypt"` is emitted so the operator is alerted |
| `ValidateUser_CaptureMode_LogsWarningAboutOpenWindow` | `CaptureNextPassword = true`, arbitrary password | Auth succeeds, capture triggered, and a `Warning` containing "ANY password" is logged (the open capture window is security-relevant) |
| `ValidateUser_NullPassword_ReturnsFalse` | `Password = null` (unconfigured) | `false` |
| `ValidateUser_EmptyPassword_ReturnsFalse` | `Password = ""` | `false` |
| `ValidateUser_EmptyUsername_ReturnsFalse` | Empty string as username | `false` |
| `ValidateUser_MultipleUsers_CorrectUserSelected` | Three users; validates each independently | Correct user accepted, wrong user/password rejected |
| `GetFromRestrictions_UserWithRestrictions_ReturnsThemList` | User has `FromRestrictions` configured | Returns the restriction list |
| `GetFromRestrictions_UserWithoutRestrictions_ReturnsNull` | User exists but has no `FromRestrictions` | `null` |
| `GetFromRestrictions_UnknownUser_ReturnsNull` | Username not in config | `null` |
| `GetFromRestrictions_CaseInsensitiveUsername` | Username stored as `Dave`, queried as `DAVE` / `dave` | Restrictions returned (case-insensitive) |
| `ValidateUser_DisabledUser_ReturnsFalse_EvenWithCorrectPassword` | `Enabled = false`, correct password | `false` — disabled users cannot authenticate |
| `ValidateUser_DisabledUser_CaptureModeDoesNotBypass` | `Enabled = false` + `CaptureNextPassword = true` | `false`, capture not triggered |
| `ValidateUser_EnabledDefaultsToTrue_ForConfigsWithoutTheFlag` | UserEntry without explicit Enabled (older config) | `true` — default keeps old configs working |
| `ValidateUser_Failure_ReportsReason` (Theory) | Unknown user / wrong password | `failureReason` = `"unknown user"` / `"wrong password"` |
| `ValidateUser_DisabledUser_ReportsReason` | Disabled user | `failureReason` = `"user is disabled"` |
| `ValidateUser_NoPasswordConfigured_ReportsReason` | `Password = null` | `failureReason` = `"no usable password configured"` |
| `ValidateUser_Success_ReasonIsNull` | Valid credentials | `failureReason` = `null` |
| `ValidateUser_HashedPassword_RightPassword_ReturnsTrue` | Password stored as a `PBKDF2$…` hash, right password supplied | `true`, no capture requested, `failureReason` = `null` |
| `ValidateUser_HashedPassword_WrongPassword_ReturnsFalse` | Stored hash of `s3cr3t`, `s3cr3T` supplied | `false`, `failureReason` = `"wrong password"` |
| `ValidateUser_HashedPassword_TheHashItselfIsNotAPassword` | The stored hash string itself sent as the password | `false` — whoever reads the configuration must not be able to sign in with what is in it |
| `ValidateUser_HashedPassword_RecognisedAgain_StillRejectsADifferentOne` | Right password twice, then a different one, then the right one again | `true`, `true`, `false`, `true` — the remembered sign-in shortcut never lets a different password through |
| `ValidateUser_PasswordChanged_TheOldOneNoLongerWorks` | Old password accepted once, then the user's stored hash is replaced with one of a new password | Old password `false`, new password `true` — the remembered sign-in belongs to the old stored value |
| `ValidateUser_CaptureWindowOpen_AcceptsAnyPasswordAndAsksForCapture` | Capture armed, clock 1 min before `CaptureExpiresAt`, no stored password | `true` with any password; capture requested |
| `ValidateUser_CaptureWindowEnded_NoStoredPassword_Refuses` | Capture armed, clock 1 min after `CaptureExpiresAt`, no stored password | `false`, no capture, `failureReason` = `"no usable password configured"` — a forgotten capture no longer lets anyone in |
| `ValidateUser_CaptureWindowEnded_StoredPasswordStillDecides` | Capture armed but window ended, password `right` stored | `right` accepted without capture, `wrong` rejected — the stored password is checked, not captured |

---

### PasswordHash (`Infrastructure/Security/PasswordHashTests.cs`)

SMTP user passwords are stored as a salted PBKDF2 hash (`PBKDF2$sha256$<iterations>$<salt>$<hash>`) instead of
the earlier `ENC[…]`, so the configuration only allows checking a presented password, never reading it back.

| Test | Scenario | Expected result |
|---|---|---|
| `Create_ProducesTheDocumentedFormat` | Hash with the default parameters | Five `$`-separated parts: `PBKDF2`, `sha256`, `600000`, 16-byte salt, 32-byte hash |
| `Verify_RightPassword_IsTrue_WrongPassword_IsFalse` | Right password, one changed character, empty string | `true`, `false`, `false` |
| `Create_SamePasswordTwice_GivesDifferentValues` | Same password hashed twice | Different values — a salt per password, so two devices with equal passwords are not recognisable as equal |
| `Verify_UsesTheIterationsStoredWithTheHash` | Hash made with 2500 iterations, password with umlauts | Value contains `$2500$` and verifies — raising the default later must not lock out passwords stored with the old figure |
| `IsHash_AnythingElse_IsFalse_AndNeverVerifies` (Theory) | `null`, empty, plain text, `ENC[abc]`, bare `PBKDF2$`, `sha1` algorithm, 12 iterations (below the 1,000 minimum), salt that is not base64, hash of the wrong length | `IsHash` = `false` and `Verify` = `false` — a malformed or foreign value never counts as a match |
| `IsHash_OwnOutput_IsTrue` | Output of `Create` | `IsHash` = `true` |

---

### ServiceRegistration — the service as installed without the MSI (`Infrastructure/ServiceRegistrationTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Name_display_name_and_description_match_the_msi` | `ServiceInstall` in `installer/Package.wxs` | Same name, display name and description as `ServiceRegistration` |
| `Recovery_actions_match_the_msi` | `util:ServiceConfig` in `installer/Package.wxs` | Three restarts with the same delay and reset period as the sc.exe `failure` arguments used by `--install` and the Install button |
| `CreateArguments_quote_the_path_and_start_automatically` | Path with spaces | Quoted `binPath`, `start= auto`, display name |

---

### AppPaths — configured folders (`Infrastructure/AppPathsTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ResolveMailDir_NotConfigured_ReturnsDefault` | Mail folder `null`, empty or blank (3 cases) | Default `%ProgramData%\GraphMailer\mail` |
| `ResolveMailDir_Configured_ReturnsConfiguredFolder` | Mail folder set | The configured folder — every page and service reads the same folder |
| `ResolveBackupsDir_NotConfigured_ReturnsDefault` | Backup folder `null`, empty or blank (3 cases) | Default `%ProgramData%\GraphMailer\backups` |
| `ResolveBackupsDir_Configured_ReturnsConfiguredFolder` | Backup folder set | The configured folder |

---

### BuildInfo (`Infrastructure/BuildInfoTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `FileVersion_IsFourPartVersion_FromBuild` | Read assembly file version | Matches `^\d+\.\d+\.\d+\.\d+$` (real build version, not "unknown") |
| `InformationalVersion_IsNotEmpty` | Read informational version | Non-empty |

---

### QueueStorageGuard (`Infrastructure/QueueStorageGuardTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `HasRoom_FreeSpaceAboveReserve_ReturnsTrue` | 5000 MB free, reserve 1024 | `true`, 5000 MB reported |
| `HasRoom_FreeSpaceBelowReserve_ReturnsFalse` | 900 MB free, reserve 1024 | `false` (the filter answers 452) |
| `HasRoom_ReserveZero_NeverMeasuresAndReturnsTrue` | Reserve 0 | `true` without measuring |
| `HasRoom_FreeSpaceUnknown_ReturnsTrue` | Drive cannot be measured | `true`: a failing check must not stop mail |
| `HasRoom_WithinCacheWindow_MeasuresOnlyOnce` | Two calls, then the cache window passes | Measured once, then again |
| `HasRoom_RefusingStartsAndEnds_LogsErrorOnceThenInformation` | Below reserve twice, then above | One Error "Refusing new mail with 452", one Information when it ends |

---

### AtomicFile (`Infrastructure/AtomicFileTests.cs`)

Every file the service replaces in place is written to a temporary file and renamed. Besides the content arriving
intact, the temporary file must have an unpredictable name (one no other account could have prepared) and none may be left behind.

| Test | Scenario | Expected result |
|---|---|---|
| `WriteAllText_ReplacesTheFileAndLeavesNoTempFile` | Existing file overwritten | New content; the target is the only file in the folder |
| `WriteAllText_DefaultEncoding_WritesNoByteOrderMark` | Write `ä` without an encoding | Bytes `C3 A4` only — UTF-8 without BOM |
| `WriteAllText_EncodingWithPreamble_WritesIt` | Write `x` with `Encoding.UTF8` | `EF BB BF` + `x` — keeps `graphmailer.json` byte-compatible with its BOM |
| `WriteAllText_OverwriteFalseAndTargetExists_ThrowsAndCleansUp` | `overwrite: false`, target exists | `IOException`; old content kept and no temp file left |
| `TempPathFor_IsDifferentEveryTimeAndStaysNextToTheTarget` | 50 temp paths for one target | All unique, in the target's folder, `<target>.<random>.tmp` |
| `WriteAllText_FileWaitingUnderTheFixedTempName_IsLeftAlone` | A file planted as `<target>.tmp` beforehand | Planted file untouched, target written — a prepared fixed-name temp file is never used |
| `WriteAllText_TargetBrieflyHeldByAnotherProcess_SucceedsAfterItIsReleased` | Target opened with `FileShare.None`, released after 120 ms | Write succeeds after the short retries — a scanner or backup agent holding the queue's meta file must not fail it |
| `WriteTempAsync_ThenCommit_MovesTheFileIntoPlace` | Write the temp file, then `Commit` | Nothing under the final name before the commit; afterwards the content is there and the temp file gone |
| `WriteAllBytesAsync_WritesTheContent` | Write bytes `1 2 3` asynchronously | File holds `1 2 3` |

---

### SingleInstanceGuard (`Infrastructure/SingleInstanceGuardTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `FirstInstance_LockFree_IsPrimary` | No mutex held yet for the name | `IsPrimaryInstance` = `true` |
| `SecondInstance_LockHeld_IsNotPrimary` | A first guard already holds the named lock | second guard's `IsPrimaryInstance` = `false` |
| `NewInstance_AfterPrimaryDisposed_IsPrimary` | Primary disposed (mutex released) before a new guard is created | new guard's `IsPrimaryInstance` = `true` |
| `Dispose_AsNonPrimary_DoesNotThrow` | Dispose a guard that never owned the mutex | no exception (no `ReleaseMutex` on a non-owner) |
| `SecondInstance_WithoutAWait_GivesUpImmediately` | Lock held, no grace period | Not primary |
| `SecondInstance_WaitExpires_IsNotPrimary` | Lock held for longer than the grace period | Not primary — a genuinely running instance still wins |
| `SecondInstance_HolderReleasesWithinTheWait_BecomesPrimary` | Holder releases 300 ms into a 10 s wait | Primary — the restart case: the outgoing process holds the lock past the point where Windows reports the service stopped, and without the wait that start is silently lost |

---

### StartupNotices (`Infrastructure/Security/StartupNoticesTests.cs`)

Holds what was reported before the configured logger existed (only the bootstrap `startup-*.log` is written then),
so it can be replayed into the main log that operators and the ConfigTool read.

| Test | Scenario | Expected result |
|---|---|---|
| `Replay_WritesEveryNoticeInOrderWithItsSeverity` | Information, Warning and Error notices added | Replayed in the order added, each with its severity |
| `Replay_SecondCall_WritesNothing` | Replay once, then again | Second replay writes nothing; `Count` = 0 — each notice is written once |
| `Replay_NothingAdded_WritesNothing` | Replay on an empty instance | Nothing written |

---

### PasswordCaptureService (`Infrastructure/Security/PasswordCaptureServiceTests.cs`)

When an admin arms *Capture next password* for an SMTP user, the next successful AUTH stores that
password. Every branch decides whether a password is written to disk. The tests use a real
`graphmailer.json` in a temp folder (`ConfigPath` override) and an ephemeral Data Protection key.

| Test | Scenario | Expected result |
|---|---|---|
| `IsCaptureEnabled_FlagSet_ReturnsTrueIgnoringUsernameCase` | Runtime user `Relay` armed; asked for `relay` | `true` |
| `IsCaptureEnabled_FlagNotSet_ReturnsFalse` | User present, flag off | `false` |
| `IsCaptureEnabled_UnknownUser_ReturnsFalse` | Asked for a user not in the options | `false` |
| `CaptureAsync_Armed_StoresThePasswordAndClearsTheFlag` | Armed user with an old password | New password stored; `CaptureNextPassword` cleared (one-shot) |
| `CaptureAsync_UsernameInDifferentCase_StillCaptures` | Stored `Relay`, captured as `relay` | Password stored on `Relay` |
| `CaptureAsync_FlagAlreadyCleared_LeavesThePasswordUnchanged` | Flag already off (concurrent capture or admin disarmed it) | Existing password kept |
| `CaptureAsync_UnknownUser_ChangesNothingAndWarns` | Capture for a user missing from the file | File byte-identical; Warning `"not found"` |
| `CaptureAsync_OnlyTheCapturedUserChanges` | Two armed users, one captured | The other user's password and pending flag are untouched |
| `CaptureAsync_UnreadableConfig_DoesNotThrowAndLogsAnError` | `graphmailer.json` is invalid JSON | No exception (the AUTH reply is already sent); Error `"Failed to persist"` logged |
| `CaptureAsync_Armed_WritesOnlyTheHashOfThePassword` | Armed user captures a password | Raw file contains `PBKDF2$`, not the plaintext and no `ENC[` — a captured password is no longer kept in a form it can be read back from |
| `IsCaptureEnabled_WindowHasEnded_ReturnsFalse` | Flag set, clock 1 s after `CaptureExpiresAt` | `false` |
| `IsCaptureEnabled_WindowStillOpen_ReturnsTrue` | Flag set, clock 1 min before `CaptureExpiresAt` | `true` |
| `CaptureAsync_WindowHasEnded_StoresNothing` | File has the user armed with an end time; capture runs 5 min after it | Password stays empty |
| `CaptureAsync_WithinTheWindow_StoresThePasswordAndClearsFlagAndEndTime` | Capture runs 5 min before the end time | Password hash stored; `CaptureNextPassword` cleared and `CaptureExpiresAt` = `null` |
| `ExpireStaleAsync_WindowEnded_SwitchesCaptureOffAndSaysSo` | Users `old` (window ended), `fresh` (2 h left) and `plain` (stored password) | `old`: flag and end time cleared, Warning naming it; `fresh` unchanged; `plain`'s password written back intact |
| `ExpireStaleAsync_NothingExpired_DoesNotTouchTheFile` | Only an open window in the options | File content and last-write time unchanged — the file is only opened when the options snapshot shows something to clear |
| `ExpireStaleAsync_ConfigFileMissing_DoesNotThrow` | Options show an expired capture, `graphmailer.json` does not exist | No exception |

---

### PasswordCapturePolicy (`Infrastructure/Security/PasswordCapturePolicyTests.cs`)

While *Capture next password* is open, anyone who knows the user name signs in with any password, so the
window has an end. These tests pin when it is open, when it counts as expired, and the fixed durations.

| Test | Scenario | Expected result |
|---|---|---|
| `IsOpen_FlagOff_IsClosedWhateverTheTimestamp` | Flag off, end time an hour ahead | Closed |
| `IsOpen_BeforeTheEnd_IsOpen` | Flag on, end 1 min ahead | Open |
| `IsOpen_ExactlyAtTheEnd_IsClosed` | Flag on, now = end time | Closed — the end is exclusive |
| `IsOpen_AfterTheEnd_IsClosedAndReportedAsExpired` | Flag on, end 1 s in the past | Closed; `IsExpired` = `true` |
| `IsExpired_FlagOff_IsNotExpired` | Flag off, end 5 h in the past | Not expired — nothing to switch off |
| `FlagWithoutEndTime_IsBoundedByTheWindowFromFirstSight` | Flag on, no end time (hand-edited file) | `EndsAt` = first sight + `Window`; open 1 s before that, closed 1 s after — such a flag must not stay open for good |
| `EndsAt_FlagOff_IsNull` | Flag off, end time set | `null` |
| `Window_IsSixtyMinutes_UpgradeGraceIsOneDay` | Read the constants | `Window` = 60 min, `UpgradeGrace` = 24 h |

---

### IpBlockingService (`Infrastructure/Security/IpBlockingServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IsBlocked_WhenDisabled_AlwaysReturnsFalse` | Blocking globally disabled | `IsBlocked` always `false`, failures ignored |
| `RecordFailure_BelowThreshold_IpNotBlocked` | 2 failures, threshold = 3 | `IsBlocked` = `false` |
| `RecordFailure_AtThreshold_IpBlocked` | 3 failures, threshold = 3 | `IsBlocked` = `true` |
| `RecordFailure_DifferentIps_AreIndependent` | IP A reaches threshold, IP B does not | A blocked, B not blocked |
| `GetBlockedIps_AfterBlock_ContainsIp` | IP blocked after reaching threshold | IP appears in `GetBlockedIps()` snapshot |
| `GetBlockedIps_UnblockedIp_NotIncluded` | IP below threshold | IP absent from `GetBlockedIps()` |
| `RecordFailure_MixedTypes_CountCombined` | 1× `authFailure` + 1× `blockedSender`, threshold = 2 | `IsBlocked` = `true` (failure types are combined) |
| `RecordFailure_FailuresOutsideTimeframe_NotCounted` | 2 failures at t=0, 1 failure at t=61 s, timeframe = 60 s, threshold = 3 | Only the 1 failure inside the window counts → not blocked |
| `RecordFailure_FailuresSpanningTwoWindows_OnlyRecentCounted` | 1 failure at t=0, 2 failures at t=59 s, timeframe = 60 s, threshold = 3 | All 3 are within the same 60 s window → blocked |
| `IsBlocked_AfterBlockExpires_ReturnsFalse` | Block duration = 10 s, clock advanced 11 s | `IsBlocked` = `false` |
| `IsBlocked_BeforeBlockExpires_ReturnsTrue` | Block duration = 30 s, clock advanced 29 s | `IsBlocked` = `true` |
| `GetBlockedIps_AfterBlockExpires_ExcludesExpiredEntry` | Block expires; `IsBlocked` called to trigger lazy removal | Expired entry absent from `GetBlockedIps()` |
| `Sweep_RemovesStaleFailureHistories_OfOneOffIps` | Two IPs fail once, tracking window elapses, `Sweep()` | `TrackedFailureIpCount == 0` (regression: one-off IPs kept an entry forever — IPv6-rotation memory growth) |
| `Sweep_KeepsRecentFailures_AndRemovesExpiredBlocks` | Block expired but failure still inside the window | Block swept; failure history kept |

---

### IpFilterService (`Infrastructure/Security/IpFilterServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IsAllowed_EmptyLists_AllowsAnyIp` | No whitelist, no blacklist | Every IP allowed |
| `IsAllowed_BlacklistedIp_ReturnsFalse` | Exact IP in blacklist | `false` |
| `IsAllowed_BlacklistedCidr_ReturnsFalse` | IP falls inside blacklisted CIDR | `false` |
| `IsAllowed_IpOutsideBlacklistedCidr_ReturnsTrue` | IP outside blacklisted CIDR | `true` |
| `IsAllowed_WhitelistedIp_ReturnsTrue` | Exact IP in whitelist | `true` |
| `IsAllowed_NonWhitelistedIp_ReturnsFalse` | IP not in whitelist (whitelist is set) | `false` |
| `IsAllowed_WhitelistedCidr_ReturnsTrue` | IP falls inside whitelisted CIDR | `true` |
| `IsAllowed_IpInBothLists_BlacklistWins` | IP in both whitelist and blacklist | `false` (blacklist takes priority) |
| `IsAllowed_IPv6Loopback_WithWhitelist_Allowed` | `::1` with `::1/128` whitelist | `true` |
| `IsAllowed_IPv6_Cidr_Blacklist` | IPv6 address inside blacklisted CIDR | `false` |
| `IsAllowed_InvalidIp_ReturnsFalse` | Non-parseable IP string | `false` |
| `IsAllowed_MalformedCidrEntry_IsSkipped` | One malformed + one valid entry in whitelist | Malformed entry ignored; valid entry matches → `true` |
| `IsAllowed_BareIpInWhitelist_Matched` | Plain IP (no CIDR suffix) in whitelist | `true` |
| `GetDenyReason_BlacklistedByCidr_NamesTheEntry` | IP covered by blacklist CIDR | `"matches IP blacklist entry '203.0.113.0/24'"` |
| `GetDenyReason_NotInWhitelist_SaysSo` | Whitelist non-empty, IP not covered | `"not covered by any IP whitelist entry"` |
| `GetDenyReason_UnparsableIp_SaysSo` | `"unknown"` as remote IP | `"remote IP could not be parsed"` |
| `GetDenyReason_BlacklistWinsOverWhitelist` | IP in both lists | Blacklist match reported (mirrors `IsAllowed` precedence) |
| `FindInvalidEntries_MalformedEntry_IsReported` (Theory) | `not-an-ip`, `10.0.0.300`, `/33`, `/abc`, empty, whitespace | Each reported — a blacklist rule that cannot parse matches nothing and says so nowhere else |
| `FindInvalidEntries_ValidEntry_IsNotReported` (Theory) | Bare IPv4/IPv6, CIDR ranges, surrounding whitespace | Nothing reported |
| `FindInvalidEntries_ReportsOnlyTheBadOnes` | Mixed list of valid and malformed entries | Only the two malformed entries, in list order |
| `MalformedEntry_MatchesNothing_AndDoesNotThrow` | Malformed entry alongside a valid one | Matching stays tolerant — one bad entry cannot break the rest of the list |

---

### AccessHardening (`Infrastructure/Security/AccessHardeningTests.cs`)

The data directory and the Data Protection key ring are created at run time and would inherit permissions that let every local user read them — enough to decrypt every `ENC[...]` value. `AccessHardening` restricts both to SYSTEM, Administrators and the service account. The tests run against a scratch folder and a scratch `HKCU` key without elevation; the current user stands in for owner and service account, production accounts are covered by the `Build*Security` tests.

| Test | Scenario | Expected result |
|---|---|---|
| `HardenDirectory_LegacyTree_LeavesOnlyTrustedAccountsEverywhere` | Tree as an older version left it: root and `config/graphmailer.json` open to Everyone, nested `mail/queue` | No problems, `Changed`; root protected with only SYSTEM, Administrators and the service account; every subfolder and file has no Everyone/Users access and only inherited entries; file content untouched; `.permissions` marker written with the current version |
| `HardenDirectory_SecondRun_ChangesNothing` | Harden the legacy tree twice | Second pass: `Changed` = `false`, no problems — the pass is idempotent |
| `HardenDirectory_NewFileAfterwards_InheritsTheRestrictedPermissions` | File created in `mail/queue` after hardening | No Everyone or Users access — new content inherits the restricted permissions |
| `HardenDirectory_RootTamperedWithLater_IsRepairedWithoutWalkingAgain` | After hardening, Everyone is granted on the root again; harden again | `Changed`; Everyone gone from the root — the root is checked on every start even though the marker skips the full walk |
| `HardenDirectory_MissingDirectory_IsCreatedRestricted` | Data directory does not exist | Created, `Changed`, no problems; protected, no Everyone or Users access |
| `HardenDirectory_JunctionInside_IsReportedAndItsTargetKeepsItsPermissions` | Junction under `mail` pointing to an outside folder whose file is open to Everyone | Exactly one problem naming the junction; the target file keeps its Everyone entry — resetting through a junction would rewrite somebody else's files; no marker written, so the incomplete pass runs again next start |
| `HardenDirectory_NeverThrows_EvenForAnUnusablePath` | Path containing a NUL character | No exception; `Succeeded` = `false` — a relay that cannot tighten permissions must still run |
| `FindBroadAccess_NamesTheOpenAccounts_AndNoneAfterHardening` | Legacy tree before and after hardening; missing folder | Non-empty before, empty after; empty for a missing folder |
| `FindBroadAccess_FolderOpenToAllApplicationPackagesOnly_IsReported` | Protected folder granting only the current user plus ALL APPLICATION PACKAGES (`S-1-15-2-1`) read | Exactly one broad account reported |
| `BuildDirectorySecurity_Production_GrantsSystemAndAdministratorsFullAndTheServiceModify` | Service SID `S-1-5-80-…`, owner Administrators | Protected, owner Administrators, three inheriting Allow rules: SYSTEM and Administrators Full Control, service Modify without ChangePermissions or TakeOwnership — the service must not decide who else gets in |
| `BuildDirectorySecurity_NoServiceAccount_GrantsOnlySystemAndAdministrators` | No service SID (service not registered) | Rules for SYSTEM and Administrators only |
| `HardenRegistryKey_ExistingKeyRing_LeavesOnlyTrustedAccountsAndKeepsTheValues` | Existing `DataProtection` subkey with a value, Everyone granted read | No problems, `Changed`; root key protected with only SYSTEM, Administrators and the service account; subkey has no Everyone/Users access; the stored key value is unchanged |
| `HardenRegistryKey_ServiceAccount_CanStillAddAKey` | After hardening, the service account opens the key ring writable and adds a value | Value written and readable — Data Protection rotates keys, so the service needs write access |
| `HardenRegistryKey_SecondRun_ChangesNothing` | Harden the key twice | Second pass: `Changed` = `false`, no problems |
| `HardenRegistryKey_MissingKey_IsCreatedRestricted` | Key does not exist | Created, `Changed`; protected, no Users access |
| `BuildRegistrySecurity_Production_ServiceMayReadAndWriteButNotChangePermissions` | Service SID, owner Administrators | Three rules: SYSTEM and Administrators Full Control; service has SetValue and CreateSubKey but not ChangePermissions or TakeOwnership |

---

### InstallationHardening (`Infrastructure/Security/InstallationHardeningTests.cs`)

How the outcome of the hardening pass is reported to the operator — errors for what could not be set, a warning (with the hint to change the stored secrets) for items that belonged to other accounts, and one notice that access was restricted — plus the warning for folders outside the data folder that ordinary users can reach, which are reported and never changed.

| Test | Scenario | Expected result |
|---|---|---|
| `NothingChanged_LogsNothing` | Report with nothing changed, no foreign owners, no problems | Nothing logged |
| `Restricted_IsOneInformationLine` | Report with `Changed` only | Exactly one Information line: `'C:\ProgramData\GraphMailer' is now restricted to SYSTEM, Administrators and the service account` |
| `Problems_AreErrors_AndNoSuccessNotice` | `Changed` with two problems | Exactly two entries, both Errors, one per problem — no "restricted" success notice |
| `ForeignOwners_AreAWarning_ThatAsksToChangeTheSecrets` | `Changed`, one item owned by `PC\alice` | One Warning naming "1 item(s)", that it belonged to an account other than SYSTEM or Administrators, the item, and asking to change the stored secrets; no "more)" suffix |
| `ForeignOwners_BeyondTheCap_AreCounted` | Two listed foreign items, total count 7 | Single entry with "7 item(s)" and "(and 5 more)" |
| `ExternalFolderOpenToUsers_IsAWarning_AndIsNotChanged` | `MailQueue.MailDir` points to a scratch folder granting Users read | One Warning naming the setting, the folder and "restrict this one to SYSTEM and Administrators"; folder ACL unchanged |
| `ExternalFolderWithoutBroadAccess_IsQuiet` | `Backup.Directory` folder accessible only to the current user | Nothing logged |
| `NoFolderConfigured_IsQuiet` (Theory) | Folder `null` / empty | Nothing logged |
| `FolderInsideTheDataFolder_IsLeftToTheHardening` | `MailQueue.MailDir` = `<data folder>\mail` | Nothing logged — the hardening pass already covers it |

---

### ServiceAccount (`Infrastructure/Security/ServiceAccountTests.cs`)

Classifying the account the service runs as, the `sc.exe config` arguments, the switch between LocalSystem and the service's own virtual account (`NT SERVICE\GraphMailer`) with its way back if the service does not come up, and the overall verdict over the readiness checks. The service control manager is replaced by a fake backend that records its calls.

| Test | Scenario | Expected result |
|---|---|---|
| `Classify_NamesTheKindOfAccount` (Theory) | `LocalSystem` in any case, `.\LocalSystem`, `NT AUTHORITY\SYSTEM`, German `NT-AUTORITÄT\SYSTEM`; `NT SERVICE\GraphMailer` in any case; `NT SERVICE\Other`, a domain account, `NetworkService`; empty / `null` | `LocalSystem` / `Virtual` / `Other` / `Unknown` respectively |
| `ConfigArguments_VirtualAccount_PassesNoPassword` | Virtual account | `config "GraphMailer" obj= "NT SERVICE\GraphMailer"` with no `password=` — an empty password makes `ChangeServiceConfig` fail with 1057 |
| `ConfigArguments_LocalSystem_NeedsNoPassword` | LocalSystem | `config "GraphMailer" obj= LocalSystem` |
| `ConfigArguments_AnyOtherAccount_IsRefused` (Theory) | `Other` / `Unknown` | `ArgumentOutOfRangeException` |
| `Switch_ServiceComesUp_KeepsTheNewAccount` | Running service, LocalSystem → Virtual, healthy afterwards | Succeeded, not reverted, running; account Virtual; calls `stop`, `config Virtual`, `start` |
| `Switch_ServiceDoesNotComeUp_GoesBackToThePreviousAccount` | Service healthy only under LocalSystem | Not succeeded, reverted, running again under LocalSystem; calls stop/config Virtual/start then stop/config LocalSystem/start; message contains "set back to LocalSystem" |
| `Switch_ServiceCannotBeStopped_ChangesNothing` | Stop fails | Not succeeded, not reverted, still running under LocalSystem; only `stop` was called |
| `Switch_WindowsRefusesTheAccount_StartsTheServiceAgainAsItWas` | `sc config` fails | Not succeeded, not reverted, running again under LocalSystem; calls `stop`, `config Virtual`, `start`; message contains the `sc` output "(refused)" |
| `Switch_WayBackFailsToo_SaysSoAndLeavesTheServiceDown` | New account does not come up and reconfiguring back to LocalSystem fails | Not succeeded, not reverted, `RunningAgain` = `false`; message points to `services.msc` |
| `Switch_StoppedService_IsNotStoppedFirst_AndIsStartedToCheckIt` | Service not running, Virtual → LocalSystem | Succeeded; calls only `config LocalSystem`, `start` — started to verify the new account |
| `CanSwitch_WarningsAndFixes_DoNotStandInTheWay` | Readiness items Ok, Fixed and Warning | `true` |
| `CanSwitch_OneBlockedItem_Does` | One Ok item and one Blocked item | `false` |
| `Format_OneLinePerItem_MarksWhatBlocks` | Fixed, Warning and Blocked items | Three lines: `✓ TLS certificate: granted`, `! Backup folder: on the network`, `✗ Mail folder: cannot write` |

---

### ServiceAccountReadiness — folders outside the data folder (`Infrastructure/Security/ServiceAccountReadinessTests.cs`)

GraphMailer never changes a custom mail or backup folder outside its data folder, so the switch to the service's own account is blocked unless that account can already write there. The tests use scratch folders without elevation; a made-up service SID stands in for `NT SERVICE\GraphMailer`.

| Test | Scenario | Expected result |
|---|---|---|
| `NoFolderConfigured_AddsNothing` (Theory) | Folder `null` / empty / whitespace | No readiness item |
| `FolderInsideTheDataFolder_AddsNothing_BecauseHardeningCoversIt` | `<data folder>\mail` | No readiness item — the hardening pass grants the service account there |
| `NetworkFolder_IsAWarning_NotABlock` | UNC path `\\fileserver\relay\mail` | One Warning item, detail "on the network" — access cannot be checked locally |
| `MissingFolder_Blocks` | Folder does not exist | One Blocked item; detail says it does not exist and names the virtual account |
| `FolderTheServiceAccountCannotWrite_Blocks_AndIsLeftAsItWas` | Folder granting only the current user | One Blocked item, detail "cannot write"; folder ACL unchanged — outside folders are never changed |
| `ReadOnlyGrant_Blocks` | Service SID granted Read & Execute | Blocked |
| `GrantThatOnlyReachesChildren_Blocks` | Service SID granted Modify with `InheritOnly` | Blocked — the grant does not apply to the folder itself |
| `ModifyForTheServiceAccount_IsOk` | Service SID granted Modify | Ok |
| `ModifyForAGroupTheServiceTokenCarries_IsOk` | Builtin Users granted Modify | Ok — the service token carries the Users group |

---

### InstallerFirewallRule (`Infrastructure/Security/InstallerFirewallRuleTests.cs`)

How readings of the installer's Windows Firewall rule (`GraphMailer SMTP Relay`) are combined and judged, e.g. whether the SMTP port is open on the Public profile. The COM query itself is not exercised — it would report whatever the build machine holds.

| Test | Scenario | Expected result |
|---|---|---|
| `Combine_NoRule_IsNull` | No rule found | `null` |
| `Combine_RuleForAllProfiles_CoversPublic` | One enabled rule for all profiles | Enabled, `CoversPublic`; described as `Domain, Private, Public` |
| `Combine_RuleForDomainAndPrivate_DoesNotCoverPublic` | One enabled rule for Domain and Private | `CoversPublic` = `false`; described as `Domain, Private` |
| `Combine_SeveralRulesOfTheName_AddsUpTheEnabledOnes` | Enabled Domain rule, enabled Private rule, disabled all-profiles rule (leftover from an older setup) | Profiles = Domain and Private, not Public — only enabled rules count |
| `Combine_OnlyDisabledRules_IsSwitchedOffAndCoversNothing` | One disabled all-profiles rule | Not enabled, `CoversPublic` = `false`; described as `switched off` |
| `RememberedValue_MatchesWhatSetupWritesForANewInstallation` | Constants | `DomainAndPrivate` = 3 (what `Package.wxs` writes to `FWPROFILES` for a new installation); rule name `GraphMailer SMTP Relay` |

---

### MailAddressFilter (`Infrastructure/Smtp/MailAddressFilterTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IsAllowed_EmptyBothLists_AllowsAnyAddress` | No allow list, no block list | Every address allowed |
| `IsAllowed_AllowList_ExactMatch_Allowed` | Exact address in allow list | `true` |
| `IsAllowed_AllowList_NoMatch_Denied` | Address not in allow list (allow list is set) | `false` |
| `IsAllowed_AllowList_DomainWildcard_Match_Allowed` | `@example.com` matches `user@example.com` | `true` |
| `IsAllowed_AllowList_DomainWildcard_SubdomainNotMatched_Denied` | `@example.com` does NOT match `user@sub.example.com` | `false` |
| `IsAllowed_AllowList_DomainWildcard_OtherDomain_Denied` | `@example.com` does not match `user@other.com` | `false` |
| `IsAllowed_AllowList_MultipleEntries_FirstMatches_Allowed` | Address matches second entry in a three-entry list | `true` |
| `IsAllowed_AllowList_MultipleEntries_NoneMatch_Denied` | No entry in allow list matches | `false` |
| `IsAllowed_BlockList_ExactMatch_Denied` | Exact address in block list | `false` |
| `IsAllowed_BlockList_NoMatch_Allowed` | Address not in block list | `true` |
| `IsAllowed_BlockList_DomainWildcard_Match_Denied` | `@blocked.com` matches `anyone@blocked.com` | `false` |
| `IsAllowed_BlockList_DomainWildcard_OtherDomain_Allowed` | `@blocked.com` does not match `user@safe.com` | `true` |
| `IsAllowed_AddressInBothLists_BlockListWins_Denied` | Address in both allow and block list | `false` (block list wins) |
| `IsAllowed_DomainInBothLists_BlockListWins_Denied` | Domain wildcard in both lists | `false` (block list wins) |
| `IsAllowed_AllowedByDomain_BlockedByExactAddress_Denied` | Whole domain allowed, specific address blocked | `false` |
| `IsAllowed_BlockedByDomain_AllowedByExactAddress_Denied` | Specific address allowed, whole domain blocked | `false` (block list wins) |
| `IsAllowed_ExactMatch_CaseInsensitive_Allowed` | Mixed-case address matched against lower-case list entry | `true` |
| `IsAllowed_DomainWildcard_CaseInsensitive_Allowed` | Mixed-case address matched against lower-case domain wildcard | `true` |
| `IsAllowed_BlockList_CaseInsensitive_Denied` | Upper-case address matched against lower-case block entry | `false` |
| `IsAllowed_NullReversePath_EmptyLists_Allowed` | `MAIL FROM:<>` → address `"@"`, no filter lists | `true` (NDRs must pass through) |
| `IsAllowed_NullReversePath_AllowListSet_Denied` | `MAIL FROM:<>` → address `"@"`, allow list is set | `false` (no list entry matches `"@"`) |
| `MatchesAny_EmptyList_ReturnsFalse` | `MatchesAny` called with empty list | `false` |
| `MatchesAny_DomainWildcard_SubdomainSuffix_NotMatched` | `user@xexample.com` vs. `@example.com` | `false` (suffix-spoofing guard) |
| `GetDenyReason_BlockedByExactEntry_NamesTheEntry` | Address in block list | `"matches block list entry 'spam@example.com'"` |
| `GetDenyReason_BlockedByDomainWildcard_NamesTheWildcard` | Address matches `@bad.org` wildcard | `"matches block list entry '@bad.org'"` |
| `GetDenyReason_NotInAllowList_SaysSo` | Allow list non-empty, address not covered | `"not covered by any allow list entry"` |
| `GetDenyReason_BlockListWinsOverAllowList` | Address in both lists | Block match reported (mirrors `IsAllowed` precedence) |

---

### SmtpOptionsValidator (`Infrastructure/Validation/SmtpOptionsValidatorTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Validate_DefaultMaxSizeBytes_Succeeds` | Default `SmtpOptions` (25 MB) | Validation succeeds |
| `Validate_ValidMaxSizeBytes_Succeeds` _(Theory)_ | Values 1 byte, 1 KB, 25 MB, ~35 MB, 150 MB | Each succeeds |
| `Validate_ZeroOrNegativeMaxSizeBytes_Fails` _(Theory)_ | `MaxSizeBytes` = 0, -1, `long.MinValue` | Validation fails; error message contains `"MaxSizeBytes"` |
| `Validate_AboveExchangeOnlineLimit_SucceedsWithWarning` _(Theory)_ | Values > 150 MB (e.g. 200 MB) | Validation succeeds (warning logged, no startup failure) |
| `Validate_ValidMaxRecipients_Succeeds` (Theory, 3 cases) | `MaxRecipients` = 1, 500, 1000 | Each succeeds — the range Exchange Online allows for a mailbox's `RecipientLimits` |
| `Validate_MaxRecipientsOutsideMicrosoftRange_Fails` (Theory, 4 cases) | `MaxRecipients` = 0, -1, 1001, `int.MaxValue` | Validation fails; error message contains `"MaxRecipients"` (a silent clamp would hide the misread tenant setting) |
| `Validate_DefaultMaxRecipients_Is500` | Untouched `SmtpOptions` | `MaxRecipients == 500` — matches Exchange Online's own default, so making it configurable changed no behaviour |
| `ExchangeOnlineMaxBytes_Is150Mb` | Constant value check | `SmtpOptionsValidator.ExchangeOnlineMaxBytes == 150 * 1024 * 1024` |
| `RecipientRange_MatchesMicrosoftLimits` | Constant value check | `MinRecipients == 1`, `MaxRecipients == 1000` |
| `Defaults_IdleTimeout300_SessionTimeout600` | Untouched `SmtpOptions` | `IdleTimeoutSeconds == 300` (RFC 5321, library default), `SessionTimeoutSeconds == 600`; validation succeeds |
| `Validate_TimeoutsInRange_Succeed` (Theory, 4 cases) | 30/60, 300/600, 600/600, 3600/7200 | Each succeeds — equal values are allowed |
| `Validate_IdleTimeoutOutOfRange_Fails` (Theory, 4 cases) | `IdleTimeoutSeconds` = 29, 0, -1, 3601 | Fails; message contains `"IdleTimeoutSeconds"` |
| `Validate_SessionTimeoutOutOfRange_Fails` (Theory, 2 cases) | `SessionTimeoutSeconds` = 59, 7201 | Fails; message contains `"SessionTimeoutSeconds"` |
| `Validate_SessionTimeoutBelowIdleTimeout_Fails` | Idle 900, session 600 | Fails — every waiting client would hit the session limit first |
| `Validate_ConnectionLimitsInRange_Succeed` (Theory) | `MaxConnections` / `MaxConnectionsPerIp` = 0/0, 200/50, 10000/10000, 1/500 | Each succeeds — 0 switches a limit off; a per-address value above the total is not rejected |
| `Validate_ConnectionLimitOutOfRange_FailsNamingTheSetting` (Theory) | -1 or 10001 for `MaxConnections`, then for `MaxConnectionsPerIp` | Fails; message contains `Smtp.MaxConnections` or `Smtp.MaxConnectionsPerIp` respectively |
| `Defaults_ConnectionLimits_Are200And50` | Untouched `SmtpOptions` | `MaxConnections == 200`, `MaxConnectionsPerIp == 50` |

---

### ConnectionGate — admission at connect (`Infrastructure/Smtp/ConnectionGateTests.cs`)

Decides before the greeting whether a client gets an SMTP session: IP lists, the automatic block and the connection limits (total and per address). A wrong "no" keeps a legitimate device from sending; a slot that is never given back shuts the listener for everyone.

| Test | Scenario | Expected result |
|---|---|---|
| `TryAdmit_NoListsNoLimitReached_AdmitsAndCounts` | No lists, default limits, one connection | `Admitted` with a lease; total and per-address count both 1 |
| `TryAdmit_AddressOnBlacklist_IsRefusedAndNotCounted` | Address inside a blacklisted `/24` | `IpBlacklisted`, no lease, total count stays 0 |
| `TryAdmit_AddressOutsideWhitelist_IsRefused` | Whitelist `192.168.1.0/24`, client `10.0.0.5` | `IpNotWhitelisted` |
| `TryAdmit_AddressInsideWhitelist_IsAdmitted` | Whitelist `192.168.1.0/24`, client `192.168.1.20` | `Admitted` |
| `TryAdmit_EmptyWhitelist_AdmitsAnyAddress` | No whitelist, public address | `Admitted` — an empty whitelist restricts nothing |
| `TryAdmit_AddressBlockedAfterRepeatedFailures_IsRefused` | Two auth failures recorded with IP blocking threshold 2 | `IpBlocked` — the automatic block now applies at connect, not only at MAIL FROM |
| `TryAdmit_PerAddressLimitReached_RefusesThatAddressOnly` | Per-address limit 2, third connection from the same address, then one from another | Third gets `TooManyConnectionsFromIp` and no lease; the other address is `Admitted`; first address stays at 2 |
| `TryAdmit_TotalLimitReached_RefusesEveryAddress` | Total limit 2 used by two addresses, a third address connects | `TooManyConnections`; total stays 2 and the refused address has no count left behind |
| `TryAdmit_LimitsSetToZero_NeverRefuseForCount` | Both limits 0, 500 connections from one address | All `Admitted` — 0 switches the limits off |
| `LeaseDisposed_FreesTheSlotForTheNextConnection` | Per-address limit 1, lease disposed | Counts back to 0; the next connection from that address is `Admitted` |
| `LeaseDisposedTwice_FreesOnlyOneSlot` | Two leases from one address, the first disposed twice | Total and per-address count stay at 1 — the session's pipe and the session-end event both release |
| `TryAdmit_UnknownAddress_IsAdmittedAndCountsTowardsTheTotalOnly` | Remote address `null`, whitelist set, total limit 1 | First `Admitted` despite the whitelist, second `TooManyConnections`; disposing frees the total — MAIL FROM still refuses it as before |
| `TryAdmit_ManyThreads_NeverExceedsTheLimitAndReleasesEverything` | Total limit 20, 500 parallel attempts from 7 addresses, then all leases disposed in parallel | Exactly 20 admitted; count back to 0 afterwards — no race over- or under-counts |
| `RefusalLine_LimitsAreTemporary_ListsArePermanent` (Theory) | Each refusal verdict: both connection limits, blacklist, not whitelisted, blocked | Limits start with `421 ` (try again later), list and block refusals with `554 `; every line ends in CRLF |
| `RejectionReason_MatchesTheStatisticsKeys` (Theory) | Each refusal verdict | `ip_blacklist`, `ip_not_whitelisted`, `ip_blocked`, `connection_limit`, `connection_limit_per_ip` — the keys the rejection statistics already use |

---

### GraphApiOptionsValidator (`Infrastructure/Validation/GraphApiOptionsValidatorTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Validate_NothingConfigured_Succeeds` | All fields null/empty | Validation succeeds (SMTP intake must still start) |
| `Validate_NothingConfigured_LogsWarning` | All fields null/empty | Warning containing `"Graph API credentials are not configured"` logged |
| `Validate_WithClientSecret_Succeeds` | TenantId + ClientId + ClientSecret | Validation succeeds |
| `Validate_WithCertificateThumbprint_Succeeds` | TenantId + ClientId + ClientCertificateThumbprint | Validation succeeds |
| `Validate_WithCertificateSubjectName_Succeeds` | TenantId + ClientId + ClientCertificateSubjectName | Validation succeeds |
| `Validate_BothSecretAndCert_SucceedsWithWarning` | All four credential fields set | Succeeds; Warning `"certificate will be used"` logged |
| `Validate_MissingTenantId_Fails` | ClientId + ClientSecret, TenantId null | Validation fails; error contains `"TenantId"` |
| `Validate_MissingClientId_Fails` | TenantId + ClientSecret, ClientId null | Validation fails; error contains `"ClientId"` |
| `Validate_MissingClientSecret_Fails` | TenantId + ClientId, no auth method set | Validation fails; error mentions `ClientSecret` or `ClientCertificateSubjectName` |

---

### MalwareScanOptionsValidator (`Infrastructure/Validation/MalwareScanOptionsValidatorTests.cs`)

A setting under which no message could ever be scanned fails startup; one that scans less than it
could is a warning, because the scan fails open. Those warnings are the operator's only signal that
mail passes unscanned, so they are asserted.

| Test | Scenario | Expected result |
|---|---|---|
| `Validate_Defaults_SucceedWithoutWarnings` | Default options (Audit, scan limit = message limit, no bypass) | Succeeds; no warning |
| `Validate_ModeOff_SucceedsEvenWithUnusableValues` | `Mode = Off`, timeout 0, scan limit 0 | Succeeds — nothing is scanned, so nothing can fail |
| `Validate_NonPositiveTimeout_Fails` (×2) | Timeout 0 (Audit) / −1 (Enforce) | Fails; message names `TimeoutSeconds` |
| `Validate_NonPositiveMaxScanBytes_Fails` (×2) | Scan limit 0 (Audit) / −1 (Enforce) | Fails; message names `MaxScanBytes` |
| `Validate_ScanLimitBelowMessageLimit_SucceedsAndWarnsThatPartsGoUnscanned` | Scan limit one byte below `Smtp.MaxSizeBytes` | Succeeds; Warning containing `"without being inspected"` |
| `Validate_ScanLimitEqualToMessageLimit_DoesNotWarn` | Scan limit = message limit | Succeeds; no warning |
| `Validate_EnforceWithBypassRules_SucceedsAndRestatesTheHoles` | Enforce, 1 bypass user + 2 bypass IP ranges | Succeeds; Warning `"3 scan bypass rule(s)"` — restated at every start |
| `Validate_AuditWithBypassRules_DoesNotWarn` | Audit with a bypass user | Succeeds; no warning — nothing is blocked in Audit, so no hole in enforcement |

---

### DataProtection / Encryption (`Infrastructure/Encryption/EncryptionTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Protect_Unprotect_Roundtrip` | Protect a string, then unprotect with same protector | Decrypted value equals original |
| `Protect_ProducesEncFormat_ThatProviderRecognises` | `ENC[<ciphertext>]` format | String starts with `ENC[` and ends with `]` |
| `Unprotect_WithWrongKey_ThrowsCryptographicException` | Unprotect ciphertext using a different key ring | `CryptographicException` thrown |
| `Protect_SameInput_ProducesDifferentCiphertexts` | Same plaintext protected twice | Two different ciphertexts (random nonce) |

---

### EncryptedJsonConfigurationProvider (`Infrastructure/Encryption/EncryptedJsonConfigurationProviderTests.cs`)

The service reads `graphmailer.json` through this provider. A value that cannot be decrypted must
never reach the service as the raw ciphertext, and the required file must fail loudly instead.

| Test | Scenario | Expected result |
|---|---|---|
| `Load_EncValue_IsDecrypted` | `GraphApi:ClientSecret` stored as `ENC[…]` | Configuration returns the plaintext |
| `Load_EncValueInsideAnArray_IsDecrypted` | Two SMTP users with encrypted passwords | `Access:Users:0/1:Password` both decrypted |
| `Load_ValueNotInEncFormat_IsLeftUntouched` (×4) | Plain value, `ENC[` without `]`, `ENC[` not at the start, lower-case `enc[` | Value returned unchanged — only exact `ENC[…]` is treated as encrypted |
| `Load_UndecryptableValue_OptionalFile_ClearsTheValueInsteadOfPassingTheCiphertext` | Value encrypted under another key ring; optional file | Value becomes empty (treated as unconfigured); other keys still load |
| `Load_UndecryptableValue_RequiredFile_ThrowsAndNamesTheKey` | Same, required file | `InvalidOperationException` naming `GraphApi:ClientSecret`, inner `CryptographicException` |
| `Load_UndecryptableValue_ErrorMessageContainsNeitherCiphertextNorSecret` | Same, required file | Message contains neither the plaintext nor the ciphertext — it ends up in logs and the event log |
| `HashedUserPassword_ReachesTheServiceUnchanged` | User password stored as a `PasswordHash` | `Users:0:Password` is the hash, unchanged — it is not `ENC[...]`, AuthHandler checks it |
| `Load_SerilogSinksInTheUserFile_AreDroppedAndTheLevelIsKept` | User file with `Serilog.MinimumLevel` (default + override), `Using` and a `WriteTo` file sink | Levels and other sections kept; `WriteTo`/`Using` dropped and listed in `IgnoredSerilogSettings` — a sink from the user file could write chosen text to a chosen path |
| `Load_PlainMinimumLevel_IsKept` | `Serilog.MinimumLevel` as a plain string | Kept; `IgnoredSerilogSettings` empty |
| `IsLoggingPipelineKey_OnlyTheMinimumLevelSurvives` (Theory) | `Serilog:WriteTo:0:Name`, `serilog:using:0`, `Serilog:Enrich:0`, `Serilog:MinimumLevelX` / `Serilog:MinimumLevel`, `Serilog:MinimumLevel:Default`, `Serilog`, `Smtp:Banner` | First four dropped (case-insensitive); the rest kept |

---

### SecretIntegrityChecker (`Infrastructure/Encryption/SecretIntegrityCheckerTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `NoEncryptedValues_ReturnsEmpty` | Config JSON without any `ENC[...]` values | Empty result (nothing to verify) |
| `AllValuesDecryptable_ReturnsEmpty` | `ENC[...]` value decryptable with the given protector | Empty result |
| `UndecryptableValue_ReturnsItsPath` | `ENC[...]` encrypted with a different key ring | Returns `["GraphApi.ClientSecret"]` |
| `UndecryptableValueInArray_ReturnsIndexedPath` | Broken secret nested in an array | Returns `["Users[0].Password"]` (indexed path) |
| `MixedValidAndInvalid_ReturnsOnlyInvalidPaths` | One decryptable + one undecryptable value | Only the undecryptable path returned |
| `GarbageCipher_IsReportedAsUndecryptable` | `ENC[not-real-ciphertext]` | Path reported as undecryptable |
| `NonStringValues_AreIgnored` | Numbers / booleans / null in JSON | Empty result (only strings inspected) |
| `Scan_CountsTotalEncryptedValues` | Two `ENC[...]` values (decryptable) + one plain string | `TotalEncrypted` = 2, no undecryptable |
| `Scan_ReportsTotalAndFailuresForMixedDocument` | Two values encrypted with a foreign key ring | `TotalEncrypted` = 2, both paths undecryptable |

---

### Plaintext secret detection (`Infrastructure/Encryption/PlaintextSecretDetectionTests.cs`)

The runtime accepts a config value that is not `ENC[...]` — that is what makes initial setup
possible — but nothing encrypts it afterwards, and the integrity check used to look only at values
that already were encrypted. A plaintext client secret or SMTP password therefore stayed readable
in `graphmailer.json`, and in any copy or backup of it, with no signal at all.

| Test | Scenario | Expected result |
|---|---|---|
| `GraphClientSecret_InPlaintext_IsReported` | `GraphApi.ClientSecret` unencrypted | Path reported |
| `UserPasswords_InPlaintext_AreReportedPerUser` | Users 0 and 2 plaintext, user 1 encrypted | `Users[0].Password`, `Users[2].Password` — the index tells the operator which user to fix |
| `BackupPassword_InPlaintext_IsReported` | `Backup.Password` unencrypted | Path reported |
| `EncryptedSecrets_AreNotReported` | All secrets `ENC[...]` | Empty |
| `EmptySecret_IsNotReported` | Secret keys present but empty | Empty — an unconfigured secret is not a leaked one |
| `NonSecretKeys_AreNotReported` | Banner, MaxSizeBytes, SubjectName, Issuer | Empty — only keys that carry a secret count |
| `SecretKeyName_IsMatchedCaseInsensitively` | Lowercase `password` key | Reported |
| `MalformedEncMarker_CountsAsPlaintext` | `"ENC[truncated"` without closing bracket | Reported — the runtime would hand that to the client as a literal password |
| `UserPasswordHash_IsNotReported` | SMTP user password is a `PasswordHash` (schema 16) | Empty — a hash is not readable, so not plaintext |
| `HashShapedValue_OutsideUserPasswords_IsStillReported` | Hash in `Backup.Password` and `GraphApi.ClientSecret` | Both reported — those must stay decryptable, a hash there is a broken value |

---

### BackupCrypto (`Infrastructure/Backup/BackupCryptoTests.cs`)

Password-based container: PBKDF2-HMAC-SHA256 + AES-256-GCM (header authenticated as AAD).

| Test | Scenario | Expected result |
|---|---|---|
| `EncryptThenDecrypt_SamePassword_RoundTrips` | Encrypt then decrypt with the same password | Plaintext recovered byte-for-byte |
| `Decrypt_WrongPassword_ThrowsDecryptionException` | Decrypt with a different password | `BackupDecryptionException` |
| `Decrypt_TamperedCiphertext_ThrowsDecryptionException` | Flip a ciphertext byte | `BackupDecryptionException` (GCM auth fails) |
| `Decrypt_TamperedHeader_ThrowsDecryptionException` | Flip a salt byte in the authenticated header | `BackupDecryptionException` |
| `Decrypt_BadMagic_ThrowsFormatException` | Corrupt the magic bytes | `BackupFormatException` |
| `Decrypt_TruncatedFile_ThrowsFormatException` | 3-byte input | `BackupFormatException` |
| `Encrypt_EmptyPassword_Throws` | Empty password | `ArgumentException` |
| `Encrypt_SameInputTwice_ProducesDifferentContainers` | Encrypt same input twice | Different output (random salt + nonce) |

---

### BackupArchive (`Infrastructure/Backup/BackupArchiveTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `BuildThenRead_RoundTripsManifestAndConfig` | Pack manifest + config, then read | Manifest fields and config JSON preserved |
| `Read_NonArchiveBytes_ThrowsFormatException` | Non-ZIP bytes | `BackupFormatException` |
| `EncryptedRoundTrip_ThroughCrypto_PreservesConfig` | Archive → encrypt → decrypt → read | Config JSON preserved end-to-end |

---

### ConfigBackupService (`Infrastructure/Backup/ConfigBackupServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `BuildBackup_ThenReadManifest_RoundTrips` | Build a backup, read its manifest | Manifest has source machine + recent timestamp |
| `ReadManifest_WrongPassword_Throws` | Read manifest with wrong password | `BackupDecryptionException` |
| `Restore_RewritesConfig_WithSecretsReEncryptedUnderLocalKey` | Restore to a fresh path | Secrets written as `ENC[...]` and decrypt back to originals |
| `Restore_BackupFromAnOlderVersion_RunsTheSchemaMigrations` | v14 backup: StartTls listener with required sign-in, plaintext user password, no `LogFiles` | Restored at the current schema; `RequireTls = true`, `LogFiles.MessageDetails = true`, password stored as a hash of the same password |
| `Restore_BackupFromTheCurrentVersion_KeepsItsValues` | Current backup with `MessageDetails = false` | Stays `false` — no migration step runs |
| `Restore_BackupFromANewerVersion_IsRefusedAndTheConfigStays` | Backup at `Current + 1` | `ConfigSchemaTooNewException`; the existing configuration is unchanged |
| `MigrateToCurrent_TextThatIsNotAJsonObject_IsPassedOnUnchanged` | `not json`, `[1,2]` | Returned unchanged, so loading reports the error |
| `Rotate_KeepsNewest_DeletesOldest` | 5 backups, max 3 | 2 oldest deleted, 3 newest kept |
| `Rotate_FewerThanMax_DeletesNothing` | 1 backup, max 5 | Nothing deleted |

---

### BackupSchedule (`Infrastructure/Backup/BackupScheduleTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Daily_TimeLaterToday_ReturnsToday` | Daily, time later today | Today at the configured time |
| `Daily_TimeAlreadyPassed_ReturnsTomorrow` | Daily, time already passed | Tomorrow at the time |
| `Weekly_SameDayLaterTime_ReturnsToday` | Weekly on today, time later | Today |
| `Weekly_SameDayPassedTime_ReturnsNextWeek` | Weekly on today, time passed | +7 days |
| `Weekly_LaterInWeek_ReturnsThatDay` | Weekly on a later weekday | That day this week |
| `NextRun_InvalidTimeOfDay_ReturnsNull` | `TimeOfDay` not "HH:mm" | `null` |
| `NextRun_FromOptions_ParsesTimeAndFrequency` | From `BackupOptions` | Parsed correctly (03:30 passed → tomorrow) |

---

### BackupBackgroundService (`Services/BackupBackgroundServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `RunBackup_Success_NotifiesSucceeded` | Backup written, rotation runs | `NotifyBackupResultAsync(true, …)` sent; no failure notification |
| `RunBackup_WriteFails_NotifiesFailed_AndDoesNotRotate` | `WriteBackup` throws (disk full) | No rotation; `NotifyBackupResultAsync(false, …)` with the reason |
| `PlanTick_HoldsTarget_FiresAtScheduledTime_ThenRescheduges` | Before → at → after scheduled time | `Wait` → `Run` → `Wait` (regression: never fired before because the target was recomputed every tick) |
| `PlanTick_AfterOptionsChange_AdoptsNewTime_EvenIfLater` | Options change to a later time after a target was set | New target adopted (hot reload, no restart) |
| `PlanTick_Disabled_ReturnsIdle` | `Enabled = false` | `Idle` |
| `PlanTick_EnabledButNoPassword_ReturnsIdle` | No backup password | `Idle` |
| `PlanTick_InvalidTime_ReturnsIdle` | `TimeOfDay` not parseable | `Idle` |

---

### RetrySchedule (`Services/RetryScheduleTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `NextRetryInterval_WithinTransientPhase_UsesTransientInterval` | retryCount 1 and 6, transientCount 6 | Transient interval (300 s) |
| `NextRetryInterval_AfterTransientPhase_UsesSteadyInterval` | retryCount 7 and 50 | Steady interval (900 s) |
| `NextAttempt_NoServerRetryAfter_UsesTheSchedule` | First failure, no `Retry-After` | now + transient interval (300 s) |
| `NextAttempt_ServerRetryAfter_IsFollowedExactly` (Theory) | `Retry-After` 5 s (first failure — incident 2026-10-12), 20 s (steady phase), 0 s, 1800 s | now + exactly the server's wait — on every attempt, no floor, also when longer than the schedule |
| `NextAttempt_ServerRetryAfterBeyondExpiration_IsCutToTheExpiration` | 10 min before expiry, `Retry-After` 1 h | Cut to receipt + 24 h, so the final attempt and the NDR stay on time |
| `HasExpired_BeforeBudget_False` | received, now = +23 h, expiration 24 h | `false` |
| `HasExpired_AtOrAfterBudget_True` | now = +24 h / +30 h, expiration 24 h | `true` |
| `HasExpired_ZeroHours_AlwaysExpired` | expiration 0 h | `true` (give up on first failure) |
| `ApproxAttempts_DefaultPolicy_IsAroundHundred` | defaults (6×5min + 15min until 24 h) | 101 |
| `Describe_DefaultPolicy_IsHumanReadable` | default policy | Contains "every 5m", "first 6 retries", "then every 15m", "expires 24h" |
| `Describe_ExpirationZero_ExplainsImmediateFailure` | expiration 0 h | Text explains "immediately" |
| `Describe_NoTransientPhase_OmitsTransientWording` | transientCount 0 | "Retry every 15m"; no "first 0 retries" |

---

### ReportSchedule (`Services/Reporting/ReportScheduleTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `NextRun_InvalidTimeOfDay_ReturnsNull` | `TimeOfDay` not parseable | `null` |
| `NextRun_Weekly_BeforeSlotToday_ReturnsTodayWhenWeekdayMatches` | Weekly Monday 07:00, now Monday 06:00 | Today 07:00 |
| `NextRun_Weekly_AfterSlot_RollsToNextWeek` | Weekly Monday 07:00, now Monday 07:30 | Next Monday 07:00 |
| `NextRun_Weekly_DifferentWeekday_AdvancesToThatDay` | Weekly Friday, now Monday | Coming Friday 07:00 |
| `NextRun_Monthly_BeforeDayThisMonth_ReturnsThisMonth` | Monthly day 15, now the 10th | This month's 15th 07:00 |
| `NextRun_Monthly_AfterDay_RollsToNextMonth` | Monthly day 15, now the 20th | Next month's 15th 07:00 |
| `NextRun_Monthly_DayOfMonthClampedTo28` | Monthly day 31 in February | Clamped to the 28th (exists in every month) |

---

### ScheduledReportService (`Services/Reporting/ScheduledReportServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `PlanTick_ReportDisabled_ReturnsIdle` | `ScheduledReport.Enabled = false` | `Idle` |
| `PlanTick_NoSenderAddress_ReturnsIdle` | Report enabled but no sender address | `Idle` (paused, warning logged) |
| `PlanTick_NoRecipients_ReturnsIdle` | Report enabled but no admin recipients | `Idle` (paused, warning logged) |
| `PlanTick_BeforeSlot_Waits_AtSlot_Runs_ThenReschedules` | Before → at → after scheduled time | `Wait` → `Run` → `Wait` (regression: target held across ticks, not recomputed every tick) |
| `RunReportAsync_SendsHtmlToRecipients` | Enabled, sender + recipients set | `SendHtmlNotificationAsync` called once with the sender, the recipients, an "operations report" subject and an HTML document body |

---

### HtmlReportRenderer (`Services/Reporting/HtmlReportRendererTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Render_ProducesWellFormedHtmlDocument_WithCidChartImage` | Render a sample report | Full HTML doc with title, host, thousands-formatted KPIs; chart referenced via `cid:` (no `<svg>`); `ChartPng` PNG bytes produced for attachment |
| `Render_NoFailedQueue_OmitsActionRequiredSection` | `FailedQueueCount = 0` | No "Action Required" section |
| `Render_WithFailedQueue_ShowsActionRequiredSection` | One failed-queue item | "Action Required" section with the item's error |
| `Render_WithoutRecommendations_OmitsTheBoxEntirely` | `Recommendations` empty (every opt-in feature enabled) | No "Recommendations" box at all — an all-enabled install is never nagged |
| `Render_WithRecommendations_ShowsThemWithoutWarningStyling` | One recommendation | Title + detail rendered in the neutral info palette (`EmailTheme.InfoBg`), never the warning colours |
| `Render_WithRecommendations_NamesTheConfigToolPageThatFixesEachOne` | One recommendation targeting Backup & Restore | "ConfigTool → Backup &amp; Restore" rendered (page name HTML-encoded) plus the closing pointer to the Recommendations page |
| `Render_WithRecommendationsOfSeveralSeverities_GroupsThemUnderPriorityLabels` | High + Medium + Low hints | "High/Medium/Low priority" labels rendered, categories kept as per-item labels; the engine's severity order survives rendering |
| `Render_WithRecommendations_ExplainsWhyEachOneMatters` | One recommendation | "Why it matters" and the `Impact` text rendered |
| `Render_HtmlEncodesUserControlledText` | Subject/sender/top-sender contain `<script>` and other markup | Raw tags are HTML-encoded (`&lt;script&gt;…`); no live markup in the output |

---

### NotificationHtmlRenderer (`Services/Reporting/NotificationHtmlRendererTests.cs`)

> Shared Outlook-safe HTML template for all system mails (admin notifications, NDRs,
> backup mail, ConfigTool test mail) — same Primer shell as the operations report.

| Test | Scenario | Expected result |
|---|---|---|
| `Render_ProducesWellFormedHtmlDocument_WithTitleIntroAndFields` | Render a sample warning notification | Full HTML doc with title, intro, field values, default "System Notification" kicker; no `<svg>` |
| `Render_BannerBackground_MatchesSeverity` | Render once per severity (Success/Info/Warning/Critical) | Each severity uses its Primer banner background color |
| `Render_HtmlEncodesUntrustedText` | Title/intro/fields/items/note contain `<script>`, `<img onerror>`, `<iframe>` | All markup HTML-encoded; no live tags in the output |
| `Render_WithItems_RendersItemsTitleAndLines` | Two mono line items with a heading | Heading and both lines rendered |
| `Render_WithLink_RendersButtonWithUrl` | `LinkUrl` + `LinkLabel` set | Button with `href` to the URL and the label text |
| `Render_WithoutLink_OmitsButton` | No `LinkUrl` | No `href` in the output |
| `Render_CustomKickerAndFooterNote_OverrideDefaults` | NDR-style kicker + footer note | Custom kicker/footer rendered, default ConfigTool footer absent |

---

### NotificationSubject (`Services/Reporting/NotificationSubjectTests.cs`)

> Shared subject builder for every mail GraphMailer sends itself (admin notifications, NDR admin
> copies, scheduled reports, ConfigTool test mail), so all of them carry the configured prefix.

| Test | Scenario | Expected result |
|---|---|---|
| `Build_WithPrefix_PutsPrefixInFrontOfSubject` | Default prefix `[GraphMailer]` + "Connection test" | `"[GraphMailer] Connection test"` |
| `Build_CustomPrefix_IsUsedVerbatim` | Configured prefix `[MAIL-PROD]` | Custom prefix used, never a hard-coded one |
| `Build_MissingPrefix_ReturnsBareSubjectWithoutLeadingSpace` (Theory) | Prefix `null` / `""` / whitespace | Bare subject, no leading space |
| `Build_PrefixWithSurroundingWhitespace_IsTrimmedToASingleSeparator` | Prefix `"  [GM]  "` | `"[GM] Queue stalled"` |

---

### ReportDataCollector (`Services/Reporting/ReportDataCollectorTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Collect_AggregatesDeliveredFailedAndTopHosts` | Seeded metrics DB: 2 received from one IP, 1 sent, 1 failed | `Delivered == 1`, `Failed == 1`, top hosts contains that IP with count 2 |
| `Collect_ReadsFailedQueueFolder` | One `*.meta.json` in `mail\failed\` | `FailedQueueCount == 1`; the item's subject and last error are surfaced |
| `Collect_SentWithDuration_ReportsAvgAndPeakDelivery` | Two sent events with 200 ms / 400 ms durations | `AvgDeliveryMs == 300` **and** `PeakDeliveryMs == 400` — regression: SQLite returns `MAX(duration_ms)` on the INT column as `long`, which was once dropped and rendered as "no data" |
| `Collect_NoMetricsDb_ReturnsZeroedStatsWithoutThrowing` | No metrics DB present | Stats are zero, health checks still populated, no exception (monthly title) |
| `Collect_UpdateAvailable_ReportsSoftwareUpdateWarning` | `update-status.json` with `UpdateAvailable = true` | Health row "Software Update" is `Warning` and names both the latest and the installed version |
| `Collect_UpToDate_ReportsSoftwareUpdateOk` | `update-status.json` with `UpdateAvailable = false` | Health row "Software Update" is `Ok` with "Up to date" and the last-check date |
| `Collect_NoUpdateStatusFile_ReportsSoftwareUpdateUnknown` | No status file; update check disabled vs. enabled | `Unknown` with "Update check disabled" (off) / "No check has run yet" (on) |
| `Collect_UpdateCheckFailedWithoutResult_ReportsSoftwareUpdateUnknown` | Status file has only `LastError`, no version | `Unknown` with the error text surfaced in the detail |
| `Collect_BothOptInFeaturesDisabled_RecommendsUpdateCheckAndTelemetry` | Update check and telemetry both off | Two recommendations — one per feature |
| `Collect_OnlyTelemetryDisabled_RecommendsTelemetryOnly` | Update check on, telemetry off | Exactly one recommendation (telemetry) |
| `Collect_EverythingRecommendedIsConfigured_RecommendsNothing` | Every rule satisfied | `Recommendations` empty |
| `Collect_ServiceSideInputMatchesRules_SurfacesEachDisabledFeature` | Sender validation / backup / NDR off, log level `Debug`, no Graph app | Backup + NDR + log-level hints; sender validation stays silent without a configured Graph app — guards the service-side `RecommendationInput` adapter against a mis-wired options monitor |
| `Collect_DismissedRecommendation_IsOmittedFromTheReport` | Telemetry + backup applicable, telemetry dismissed | Only the backup hint reaches the report |
| `Collect_DisabledOptInFeatures_DoNotAffectHealthSeverity` | Four features off, compared against an otherwise identical all-configured install | Same `WarningCount`/`ErrorCount` as the baseline; no "Telemetry" health row; "Software Update" stays `Unknown`, not `Warning` — a deliberate opt-out must never cry wolf in the severity banner |
| `Collect_AllGraphPermissionsGranted_ReportsPermissionsOk` | Token carries every permission sender validation needs | Health row "Graph Permissions" is `Ok` |
| `Collect_GraphPermissionMissing_ReportsErrorNamingTheRole` | Token lacks `Domain.Read.All` with sender validation on | Row is `Error`, names the role, and raises `ErrorCount` — the report must not read "all clear" in the same week the service mailed a permission alert |
| `Collect_SenderValidationOff_DirectoryPermissionsAreNotRequired` | Delivery permissions only, sender validation off | Row is `Ok` — an unused permission is not a gap |
| `Collect_ProbeThrows_ReportsPermissionsUnknownNotError` | Probe throws (network failure) | Row is `Unknown`, not `Error` — an unreachable Graph has its own health row |
| `Collect_GraphNotConfigured_ReportsPermissionsUnknownWithoutProbing` | No tenant/client id | Row is `Unknown` and the probe is never called |

---

### RecommendationEngine (`Services/Advisor/RecommendationEngineTests.cs`)

> The shared catalogue of operational hints, consumed by both the ConfigTool's Recommendations
> page and the periodic report email. Every rule gets an open/done pair: a rule that never fires is
> invisible, and one that always fires trains operators to ignore the whole feature. Evaluation
> splits the catalogue into **Open** / **Done** / **Dismissed**; rules whose precondition fails
> appear in none of them.

| Test | Scenario | Expected result |
|---|---|---|
| `Evaluate_FullyConfiguredInstallation_HasNothingOpen` | Baseline input satisfying every rule | `Open` empty |
| `Evaluate_FullyConfiguredInstallation_ReportsEveryRuleAsDone` | Baseline input satisfying every rule | All 13 ids that apply to it in `Done` with `State == Done`; `Dismissed` empty — satisfied rules are kept, not dropped |
| `Evaluate_DoneHint_CarriesTheSatisfiedWordingNotTheArgumentForIt` | Telemetry on | `DoneSummary` says "is on" and differs from `Detail` — the "why you should" text reads wrong once done |
| `Evaluate_GraphUsesClientSecret_RecommendsCertificate` | Graph configured with a secret, no certificate | Single hint `graph-client-certificate` |
| `Evaluate_GraphUsesBothSecretAndCertificate_DoesNotRecommendCertificate` | Both a secret and a certificate present | No hint — the certificate already takes precedence |
| `Evaluate_GraphNotConfigured_OmitsGraphRulesEntirely` | No tenant/client id, secret-only auth, sender validation off | Neither `graph-client-certificate` nor `sender-validation` in **any** section — advice before setup is noise, and calling them done would claim an unchecked result |
| `Evaluate_PlaintextListenerAcceptsAuth_RecommendsTls` | Enabled plain listener with auth Optional/Required | Single hint `tls-listener` |
| `Evaluate_PlaintextListenerWithoutAuth_DoesNotRecommendTls` | Plain listener with auth `None`, no TLS listener | No hint — a listener that never sees a password has nothing to protect |
| `Evaluate_PlaintextAuthListener_NamesTheAffectedListeners` | Two plaintext auth listeners | Detail names both by name and port — "some listener" is not actionable |
| `Evaluate_TlsRule_IsRatedHighBecauseCredentialsAreExposed` | Plaintext auth listener | `Severity == High` |
| `Evaluate_NoEnabledListener_OmitsTheTlsRuleEntirely` | No enabled listener at all | `tls-listener` in no section — that install has a different problem |
| `Evaluate_SenderValidationOff_RecommendsSenderValidation` | Graph configured, sender validation off | Single hint `sender-validation` |
| `Evaluate_BackupOff_RecommendsBackup` | Scheduled backups off | Single hint `config-backup` |
| `Evaluate_NdrOff_RecommendsNdr` | NDRs off | Single hint `ndr` |
| `Evaluate_LogLevelOtherThanInformation_RecommendsInformation` (Theory) | Level = Verbose / Debug / Warning / Error / Fatal | Single hint `log-level` in every case |
| `Evaluate_LogLevelInformationInAnyCasing_DoesNotRecommend` | Level = `"information"` | No hint (case-insensitive comparison) |
| `Evaluate_VerboseLogLevel_ExplainsTheNoiseNotTheBlindSpot` | Level = Debug | Detail names the level and the disk-churn reason |
| `Evaluate_HighLogLevel_ExplainsTheBlindSpotNotTheNoise` | Level = Error | Detail names the level and the missing-history reason |
| `Evaluate_NoAdminRecipients_RecommendsAddingOne` | No admin notification recipient | Single hint `admin-notifications` |
| `Evaluate_CriticalNotificationsOff_RecommendsSwitchingThemOn` | One early-warning alert off, notifications otherwise working | Single hint `critical-notifications` |
| `Evaluate_CriticalNotificationsHint_NamesTheDisabledAlerts` | Two early-warning alerts off | Detail names both — the operator has to know which switches to flip |
| `Evaluate_CriticalNotificationsHint_IsRatedHighAndCallsOutTheGraphCertificate` | Graph certificate warning off | `Severity == High`; impact says GraphMailer "can no longer send email" — the one alert whose absence cannot be recovered from |
| `Evaluate_NotificationsCannotBeDelivered_OmitsTheCriticalNotificationsRule` (Theory) | Master switch off / no recipients | Rule in no section — `admin-notifications` already covers it, repeating would be the same advice twice |
| `Evaluate_UpdateCheckOff_RecommendsUpdateCheck` | Weekly update check off | Single hint `update-check` |
| `Evaluate_TelemetryOff_RecommendsTelemetry` | Anonymous telemetry off | Single hint `telemetry` |
| `Evaluate_MultipleHints_SortsBySeverityFirst` | High + Medium + Low rules firing | Severities in ascending order, High first, Low last |
| `Evaluate_SameSeverity_FallsBackToCategoryOrder` | Two Medium rules from different categories | Reliability before Operations |
| `Evaluate_EveryHint_ExplainsWhyItMatters` | Fully unconfigured install | Every hint has a non-empty `Impact` that differs from `Detail` — the severity rating must be justified in words |
| `Evaluate_EveryHint_CarriesATargetPageAndHelpPage` | Four inputs: unconfigured install, alerts off, malware scan in Audit, firewall rule open to every network (some rules exclude each other by design) | Every rule fires in one of them; each has a target page name, an `.html` help page and a non-empty done summary |
| `Evaluate_EveryRelevantRule_LandsInExactlyOneSection` | One open, one dismissed, the rest satisfied | Ids unique across all three lists; 1 open + 1 dismissed + 11 done |
| `Evaluate_DismissedId_MovesTheHintOutOfTheOpenList` | Two hints apply, one dismissed | Dismissed one appears only in `Dismissed`, with `State == Dismissed` |
| `Evaluate_DismissedIdThatIsAlreadySatisfied_StaysInTheHiddenSection` | Dismissed id whose condition is satisfied | Stays in `Dismissed`, absent from `Done` — hiding wins over done so the hidden list stays the operator's persisted list |
| `Evaluate_UnknownDismissedId_IsIgnored` | Dismissed list holds an unknown id and an empty string | Evaluation unaffected; `Dismissed` empty — a config from a newer build must never break it |
| `Evaluate_NullDismissedList_ShowsEverythingAsOpenOrDone` | `null` passed for the dismissed ids | Applicable hint still open |
| `Evaluate_DismissedIdInDifferentCasing_StillMatches` | `"CONFIG-BACKUP"` dismissed | Hint not open (case-insensitive id match) |
| `FromConfigDocument_DefaultDocument_MapsTheOffSwitches` | Brand-new `ConfigDocument` | Every toggle false, no listeners, log level `Information` |
| `FromConfigDocument_ConfiguredDocument_MatchesTheServiceSideSnapshot` | Fully configured document (cert auth, StartTls listener, all features on) | Snapshot mirrors it; nothing open and every rule that applies done — guards the ConfigTool adapter against the service-side one |
| `FromConfigDocument_DisabledTlsListener_DoesNotCountAsTlsCoverage` | Enabled plain listener with auth + disabled Ssl listener | `HasTlsListener == false`; the plain listener is flagged — a switched-off listener protects nothing |
| `FromConfigDocument_PlainListenerAcceptingAuth_IsFlagged` (Theory) | Plain listener with AuthMode Optional / Required | Listed in `PlaintextAuthListeners` with name and port |
| `FromConfigDocument_PlainListenerWithoutAuth_IsNotFlagged` | Default port-25 relay listener, AuthMode `None` | `PlaintextAuthListeners` empty — a supported setup must not raise a High-severity hint |
| `FromConfigDocument_TlsListenerWithAuth_IsNotFlagged` | StartTls listener with AuthMode Required | `PlaintextAuthListeners` empty |
| `Evaluate_AuditMode_RecommendsSwitchingToEnforce` | Malware scan in Audit with a provider present | Only `malware-scan-audit` open — the half-way state looks like a working filter but stops nothing |
| `Evaluate_ScanModeOff_IsNotNaggedAbout` | Scan mode Off | Nothing open — switching scanning off is a deliberate decision |
| `Evaluate_NoAmsiProvider_RecommendsInstallingOne` | No AMSI provider registered | Only `malware-scan-provider` open — configured but inert, and the scanner cannot report this itself |
| `Evaluate_NoAmsiProvider_DoesNotAlsoAskToEnforce` | Audit mode **and** no provider | The Enforce hint stays closed — the missing provider is the thing to fix first |
| `Evaluate_ScanModeOff_DoesNotAskForAProviderEither` | Scan off and no provider | Nothing open |
| `Evaluate_FirewallRuleCoversPublicNetworks_RecommendsLimitingIt` | Setup's firewall rule also covers the Public profile | Single hint `firewall-public-profile` |
| `Evaluate_FirewallRuleLimited_IsListedAsDone` | Rule limited to non-public profiles | Nothing open; `firewall-public-profile` in `Done` |
| `Evaluate_NoFirewallRuleFromSetup_SaysNothingAboutIt` | No rule reading (service registered by hand or rule removed) | Rule in no section — nothing to limit, and "done" would claim a protection that is not there |
| `Evaluate_ServiceRunsAsLocalSystem_RecommendsItsOwnAccount` | Service runs as LocalSystem | Single hint `service-account`, `Severity == Low`, target the Service Status page |
| `Evaluate_ServiceRunsUnderItsOwnAccount_IsListedAsDone` | Service runs under a virtual service account | Nothing open; `service-account` in `Done` |
| `Evaluate_ServiceNotRegisteredOrAccountChosenByHand_SaysNothingAboutIt` (Theory) | Account kind `Unknown` / `Other` | `service-account` in no section — an unregistered service or a deliberately chosen account is not second-guessed |
| `FromConfigDocument_PassesTheFirewallReadingThrough` | Default document, with and without a firewall reading | `FirewallRuleCoversPublic` is `null` when none is given, `true` when passed in |
| `Evaluate_StartTlsOnlyOffered_RecommendsRequiringIt` | A StartTls listener where TLS is optional | Single hint `starttls-required`, `Severity == Medium`, detail names `Submission (port 587)` |
| `Evaluate_EveryStartTlsListenerRequiresIt_ReportsTheRuleAsDone` | Baseline input (no optional-StartTls listener) | `starttls-required` in `Done` |
| `FromConfigDocument_StartTlsListeners_ListsOnlyTheOptionalEnabledOnes` | Enabled StartTls without `RequireTls`, one with it, a disabled one, an implicit-TLS and a plain listener | `OptionalStartTlsListeners` is just `"Optional (port 587)"` |

---

### RecommendationSummary — OpenByTarget (`Services/Advisor/RecommendationSummaryOpenByTargetTests.cs`)

> The aggregation the ConfigTool sidebar uses to badge each navigation entry with a per-page count,
> coloured by the most-severe open hint. Only **open** hints may light up the navigation, and the
> colour must follow the worst hint on the page so a High hint is never hidden behind a Medium count.

| Test | Scenario | Expected result |
|---|---|---|
| `OpenByTarget_NothingOpen_ReturnsEmpty` | Baseline input satisfying every rule | Empty dictionary — nothing to badge |
| `OpenByTarget_CountsOpenHintsPerPage` | Update check, log level and telemetry all off | `Monitoring` → count 3 |
| `OpenByTarget_MixedSeverities_KeepsTheHighestPerPage` | NDR off (Medium) + a critical alert off (High) | `Notifications` → count 2, `MaxSeverity == High` |
| `OpenByTarget_IgnoresDismissedAndDoneHints` | Only telemetry off, and it is dismissed | Empty dictionary — dismissed and satisfied hints never light up the nav |

---

### Recommendation page labels (`Services/Advisor/RecommendationTargetPageNameTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Every_target_shows_its_sidebar_label` | Every `RecommendationTarget` | `TargetPageName` is the sidebar label ("Malware Scan", not "MalwareScan") |

### DailyChartImage (`Services/Reporting/DailyChartImageTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Render_ReturnsValidPngBytes` | Render 4 days of sent/failed data | Non-empty byte array beginning with the PNG magic number `89 50 4E 47 …` |
| `Render_SingleDay_DoesNotThrow` | One data point | Valid PNG (single point centred, no divide-by-zero) |
| `Render_AllZero_DoesNotThrow` | All sent/failed counts zero | Valid PNG (scale falls back to 1, no exception) |

---

### CertificateStoreService (`Infrastructure/Certificates/CertificateStoreServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `FindByThumbprint_UnknownThumbprint_ReturnsNull` | Thumbprint no certificate has | `null` after searching LocalMachine\My and CurrentUser\My — the one thumbprint lookup for service and Configuration Tool |
| `IsConfigured_NoSelector_ReturnsFalse` | `CertificateOptions` with no `SubjectName` / `FriendlyName` | `IsConfigured()` = `false` |
| `IsConfigured_WithSubjectName_ReturnsTrue` | `SubjectName` set | `IsConfigured()` = `true` |
| `LoadCertificate_NoSelector_ReturnsNull` | No selector configured | `null` |
| `LoadCertificate_InvalidStoreLocation_ReturnsNull` | `StoreLocation = "InvalidLocation"` | `null` (parsing fails gracefully) |
| `LoadCertificate_InvalidStoreName_ReturnsNull` | `StoreName = "InvalidStoreName"` | `null` (parsing fails gracefully) |
| `LoadCertificate_SubjectMatch_ReturnsCert` | Self-signed cert installed in `CurrentUser\My`; matching `SubjectName` | Certificate returned |
| `LoadCertificate_SubjectAndIssuerMatch_ReturnsCert` | Self-signed cert; `Issuer` filter matches self-signed issuer | Certificate returned |
| `LoadCertificate_IssuerMismatch_ReturnsNull` | Self-signed cert; `Issuer` filter set to a different CA | `null` |
| `LoadCertificate_MultipleMatches_ReturnsLatestExpiry` | Two certs with same subject but different validity periods | Cert with later `NotAfter` returned (renewal-safe) |
| `LoadCertificate_SubjectNotFound_ReturnsNull` | Subject not present in certificate store | `null` |

---

### Certificate selector matching (`Infrastructure/Certificates/CertificateSelectorMatchingTests.cs`)

The subject used to be matched with `Subject.Contains("CN=" + name)`. A DN reads
`CN=mail.contoso.com, O=Contoso`, so that anchors the start of the value and nothing anchors the
end. Placing such a certificate needs write access to the machine store, so this was never a remote
attack — but "newest `NotAfter` wins" then picks the wrong certificate silently, and the exact-match
rule that already governed SAN matching applies to the CN too.

| Test | Scenario | Expected result |
|---|---|---|
| `SubjectMatches_ExactCommonName_IsAccepted` | `CN=mail.contoso.com, O=Contoso, C=DE` | Accepted — the normal case still works |
| `SubjectMatches_CasingIsIgnored` | Search term in upper case | Accepted |
| `SubjectMatches_NameExtendedToAnotherDomain_IsRejected` | `CN=mail.contoso.com.attacker.net` | Rejected — the regression case |
| `SubjectMatches_LongerTldOnTheSameLabel_IsRejected` | `CN=mail.contoso.community` | Rejected |
| `SubjectMatches_PrefixedName_IsRejected` | `CN=notmail.contoso.com` | Rejected — already correct before, pinned so the fix cannot regress it |
| `SubjectMatches_NameOnlyInAnotherAttribute_IsRejected` | Wanted name appears as `O=`, not as CN | Rejected |
| `IssuerMatches_ConfiguredAsDnFragment_IsAccepted` | `CN=My Internal CA` (the documented form) | Accepted |
| `IssuerMatches_ConfiguredAsBareName_IsAccepted` | `My Internal CA` (the form people type) | Accepted |
| `IssuerMatches_PartialCaName_IsRejected` | `Internal` against `CN=My Internal CA` | Rejected — deliberate tightening over the old substring match |
| `IssuerMatches_DifferentCa_IsRejected` | Certificate issued by another CA | Rejected |
| `IssuerMatches_CaNameExtended_IsRejected` | `CN=My Internal CA Backup` | Rejected |

---

### MailQueueWriter (`Services/MailQueueWriterTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `WriteAsync_CreatesEmlAndMetaFiles` | Write one message | Exactly one `.eml` and one `.meta.json` in `mail/queue/` |
| `WriteAsync_MessageDetailsOff_QueuedLineHasRecipientCountButNoAddressOrSubject` | `MessageDetails = false`, two recipients | `Queued` line names the sender and `Recipients: 2`; no recipient address, no subject |
| `WriteAsync_MessageDetailsOn_QueuedLineNamesRecipientsAndSubject` | `MessageDetails = true` | `Queued` line lists both recipients and the subject (the log before 1.7.2) |
| `WriteAsync_NoLogFilesOptions_LeavesSubjectOutOfTheLog` | Writer built without the option | Subject appears in no log line |
| `WriteAsync_EmlContainsCorrectBytes` | Write known byte array | `.eml` file byte content matches input exactly |
| `WriteAsync_MetaContainsCorrectFields` | Write with known sender, recipients, IP | `.meta.json` contains sender, all recipients, source IP, `"Status": "queued"` |
| `WriteAsync_MultipleMessages_EachGetUniqueId` | Write two messages | Two `.eml` and two `.meta.json` files with distinct names |
| `WriteAsync_NoTempFilesLeftOnSuccess` | Successful write | No `.tmp` files remain in `mail/queue/` |
| `WriteAsync_ReturnsMailMetadataWithCorrectFields` | Write with known sender/recipient/IP | Returned `MailMetadata` has matching `From`, `To`, `ClientIp`, `Status`, non-empty `MessageId` |
| `WriteAsync_ExtractsSubjectFromEmlHeaders` | EML has `Subject:` header | `meta.Subject` matches the header value |
| `WriteAsync_ExtractsSmtpMessageIdFromEmlHeaders` | EML has `Message-ID:` header | `meta.SmtpMessageId` contains the message ID without angle brackets |
| `WriteAsync_HandlesHeaderFolding` | Subject header has RFC 2822 folded continuation line | `meta.Subject` is the unfolded single-line value |
| `WriteAsync_DecodesEncodedWordSubject` | `Subject: =?utf-8?B?…?=` (RFC 2047) | `meta.Subject` is the decoded UTF-8 text (regression: was stored raw/unreadable) |
| `WriteAsync_SubjectAfterLargeHeaderBlock_IsStillExtracted` | ~12 KB of Received headers before Subject | Subject extracted (regression: the old 8 KB scan cutoff lost it) |
| `WriteAsync_SubjectLookalikeInBody_IsNotExtracted` | No Subject header; body contains `Subject: …` | `meta.Subject` empty — parsing stops at the blank line |
| `WriteAsync_CountsAttachmentsAndBytes` | MIME message with two attachments | `meta.AttachmentCount` = 2, `meta.AttachmentBytes` > 0 (reception statistics) |
| `WriteAsync_MalformedAttachmentDisposition_IsCounted` | `Content-Disposition: <filename>; filename="…"` — file name where RFC 2183 expects the type (SecureBlackbox 16) | `AttachmentCount` = 1, `AttachmentBytes` > 0 (regression: MimeKit's `Attachments` view counted 0 — incident 2026-07-22) |
| `WriteAsync_InlineCidImage_IsCountedAsAttachment` | HTML body with one `cid:`-referenced inline image | `AttachmentCount` = 1 — reception statistics use the same classification as Graph delivery (received == sent semantics) |
| `WriteAsync_NoAttachments_CountsZero` | MIME message without attachments | `AttachmentCount` = 0, `AttachmentBytes` = 0 |
| `WriteAsync_DerivesCcAndBccFromHeadersAndEnvelope` | To + Cc headers; envelope has one extra recipient | `CcCount` = 1; `BccCount` = 1 (envelope recipient in no header was blind-copied) |
| `WriteAsync_BccDerivation_IsCaseInsensitive` | Envelope address differs from To header only by case | `BccCount` = 0 — matching ignores case |
| `WriteAsync_UnreadableContent_IsRefusedAndNothingIsQueued` | Empty message bytes (MimeKit cannot load them) | `UnreadableMessageException`; no file left in the queue — SMTP answers 554 instead of queueing a message that can never be delivered |
| `WriteAsync_HeaderlessBodyOnly_IsStillQueued` | Body text without any header | Queued — only content MimeKit cannot load at all is refused |
| `WriteAsync_WithWakeSignal_SignalsTheQueuedMessageId` | Writer constructed with a `QueueWakeSignal` | The new message id is signalled, and only after both files are in place |

---

### SmtpMessageStore — DATA response contract (`Infrastructure/Smtp/SmtpMessageStoreTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `SaveAsync_QueueWriteSucceeds_Returns250AndQueuesPair` | Message written to `mail/queue/` successfully | SMTP 250; `.eml` + `.meta.json` pair in queue |
| `SaveAsync_MetricsThrowAfterQueueWrite_StillReturns250` | Metrics write throws after the message is durably queued | SMTP 250 (regression: a telemetry failure must not make the client re-send an already-queued message → duplicate delivery) |
| `SaveAsync_QueueWriteFails_ReturnsTransient451` | Queue directory replaced by a file → write throws (simulated disk/IO failure) | SMTP 451 transient (regression: the old permanent 554 made conforming clients discard the mail → silent mail loss) |
| `SaveAsync_BlockedIp_ReturnsPermanent550AndQueuesNothing` | Client IP blocked by `IpBlockingService` | SMTP 550 permanent, nothing queued (audit verification: `SmtpResponse.MailboxUnavailable` is 550, not a transient 4xx) |
| `SaveAsync_QueueWriteFails_LogsErrorWithException` | Queue write throws (same sabotage as the 451 test) | Single Error entry with the exception object attached — the log is the operator's only signal, and the attached exception is what puts the stack trace into the log file |

---

### SmtpMessageStore — malware scan (`Infrastructure/Smtp/SmtpMessageStoreTests.cs`)

Mode matrix, fail-open contract, hash allowlist and source bypass. The scanner is faked
throughout; the machine's real antimalware provider is never involved.

| Test | Scenario | Expected result |
|---|---|---|
| `SaveAsync_MalwareDetected_EnforceMode_Returns554AndQueuesNothing` | Detection, mode Enforce | SMTP 554 permanent, queue empty — the content is the problem, so a retry is pointless |
| `SaveAsync_MalwareDetected_EnforceMode_ResponseDoesNotLeakDetectionDetail` | Detection with file name + hash | Reply text contains neither; detection detail is operator information, not the sender's |
| `SaveAsync_MalwareDetected_AuditMode_Returns250AndQueuesMessage` | Detection, mode Audit | SMTP 250, message queued — audit observes, it does not block |
| `SaveAsync_MalwareDetected_AuditMode_RecordsDetectionAsNotBlocked` | Detection, mode Audit | Record in `mail/blocked/` with `"Blocked": false` and mode `Audit` |
| `SaveAsync_MalwareDetected_AuditMode_RecordSharesTheQueuedMessageId` | Detection, mode Audit | Blocked record id == queued `.eml` id, so an audit finding is traceable to the delivered mail |
| `SaveAsync_MalwareDetected_EnforceMode_RecordsRejectionMetric` | Detection, mode Enforce | `RecordRejectionAsync("malware_detected", …)` called once |
| `SaveAsync_MalwareDetected_AuditMode_RecordsNoRejectionMetric` | Detection, mode Audit | No rejection metric — nothing was rejected, and counting it would report rejections that never happened |
| `SaveAsync_ModeOff_DoesNotScan` | Mode Off, detecting scanner | Scanner never called; SMTP 250 |
| `SaveAsync_ScannerUnavailable_DoesNotScanAndDelivers` | `IsAvailable = false`, mode Enforce | Scanner never called; SMTP 250 — a scanner that cannot run must not block mail |
| `SaveAsync_ScanFailed_DeliversEvenInEnforceMode` | Scan errors, mode Enforce | SMTP 250, message queued, no blocked record (fail-open) |
| `SaveAsync_ScanSkippedOversizedPart_DeliversEvenInEnforceMode` | Part exceeds `MaxScanBytes`, mode Enforce | SMTP 250, message queued, no blocked record (fail-open) |
| `SaveAsync_ScanFailed_NotifiesScanFailure` | Scan errors | `NotifyMalwareScanFailureAsync` called — fail-open is invisible otherwise |
| `SaveAsync_ScanSkippedOversizedPart_NotifiesScanFailure` | Oversized part skipped | `NotifyMalwareScanFailureAsync` called |
| `SaveAsync_AllowlistedAttachmentHash_DeliversDespiteDetection` | Detection whose hash is allowlisted (different case) | SMTP 250 — comparison is case-insensitive |
| `SaveAsync_DifferentAttachmentHash_StillBlocked` | Detection, allowlist holds a different hash | SMTP 554 — the allowlist exempts one exact byte sequence, not a name or sender |
| `SaveAsync_BodyDetection_CannotBeAllowlisted` | Body detection (no hash), allowlist populated | SMTP 554 — a body differs per message, so no entry can match it |
| `SaveAsync_BypassedAuthenticatedUser_DoesNotScan` | Authenticated user on the bypass list (different case) | Scanner never called; SMTP 250 |
| `SaveAsync_BypassedIpRange_DoesNotScan` | Client IP inside a bypassed CIDR range | Scanner never called; SMTP 250 |
| `SaveAsync_UnlistedIp_IsStillScanned` | Client IP outside the bypassed range | Scanned once; SMTP 554 |
| `SaveAsync_EnvelopeSenderIsNeverABypass` | Unauthenticated session, MAIL FROM matches a bypass *user* entry | Scanned and blocked — regression guard: MAIL FROM is client-chosen and must never exempt a message |
| `SaveAsync_MalwareDetected_EnforceMode_NotifiesTheAdmin` | Detection, mode Enforce | `NotifyMalwareDetectedAsync` called once with the part name and `blocked: true` |
| `SaveAsync_MalwareDetected_AuditMode_NotifiesTheAdminAsNotBlocked` | Detection, mode Audit | Called once with `blocked: false` — audit findings are reported too, but flagged as delivered |
| `SaveAsync_AllowlistedHash_DoesNotNotify` | Detection whose hash is allowlisted | No notification — a known false positive is not an event worth an email |
| `SaveAsync_MalwareDetected_EnforceMode_CountsTheDetectionAsBlocked` | Detection, mode Enforce | `RecordMalwareDetectionAsync(blocked: true, "attachment", …)` |
| `SaveAsync_MalwareDetected_AuditMode_CountsTheDetectionAsNotBlocked` | Detection, mode Audit | Recorded with `blocked: false` — without it an audit installation would look like it had found nothing |
| `SaveAsync_BodyDetection_IsCountedAsBody` | Body detection | Recorded with `detectedIn = "body"` |

---

### SmtpMessageStore — malware scan audit trail (`Infrastructure/Smtp/SmtpMessageStoreTests.cs`)

In audit mode the log is the entire product of the feature — nothing is rejected, so the operator
deciding whether to switch to Enforce has only these lines. "No detections" must therefore be
distinguishable from "nothing was ever scanned", which is why the uneventful outcomes are asserted
here instead of being treated as tracing noise.

| Test | Scenario | Expected result |
|---|---|---|
| `SaveAsync_CleanScan_AuditMode_LogsThatTheMessageWasScanned` | Clean scan of 3 parts, mode Audit | `Information` line containing `3 part(s)` and `no detection` — the count separates a real scan from a scanner that inspected nothing |
| `SaveAsync_CleanScan_EnforceMode_DoesNotLogPerMessageAtInformation` | Clean scan, mode Enforce | Nothing at `Information`; the same line at `Debug` — in Enforce the rejection is the event, and a line per clean message would bury it |
| `SaveAsync_BypassedUser_AuditMode_LogsTheSkipWithItsReason` | Bypassed authenticated user, mode Audit | `Information` line containing `scan skipped` and the matching user — a coverage hole must be visible in the mode whose job is showing coverage |
| `SaveAsync_IncompleteScan_AuditMode_LogsThatTheMessageWentOutUnscanned` (Theory, 2 cases) | Scan failed / oversized part skipped, mode Audit | SMTP 250 plus an `Information` line containing `delivered unscanned` — fail-open must not read like a clean scan |
| `SaveAsync_UnavailableScanner_IsNeverReportedAsScanned` | Scanner returns `Unavailable`, mode Audit | No `no detection` line — the audit trail must never claim coverage that did not happen |

---

### SmtpMessageStore — message rules (`Infrastructure/Smtp/SmtpMessageStoreTests.cs`)

Where the rule engine sits in the DATA gate: what the client is told, what reaches the queue, and
the ordering guarantee against the malware scan.

| Test | Scenario | Expected result |
|---|---|---|
| `SaveAsync_RulesDisabled_QueuesTheMessageUnchanged` | Engine off | Message queued exactly as received |
| `SaveAsync_RuleRejects_ReturnsTheConfiguredCodeAndQueuesNothing` | Reject rule with code 554 | The configured code reaches the client; queue empty |
| `SaveAsync_RuleRejects_CountsARuleRejection` | Reject rule | `RecordRejectionAsync("rule_rejected", …)` called once, so the rejection breakdown stays coherent |
| `SaveAsync_RuleDiscards_Returns250AndQueuesNothing` | Discard rule | SMTP 250, queue empty, record written with source `MessageRule` and the rule name |
| `SaveAsync_RuleDiscards_StoresTheMessageOnlyWhenAskedTo` | Discard with storage off | No `.eml` alongside the record — keeping every discarded message is a deliberate choice |
| `SaveAsync_RuleDiscards_WithStorageEnabled_KeepsTheMessage` | Discard with storage on | The message is stored — a silent drop is otherwise impossible to debug |
| `SaveAsync_RuleDiscards_DoesNotCountAsReceived` | Discard rule | No received metric — consistent with the malware-Enforce path; a discarded message never entered the mail flow |
| `SaveAsync_RuleModifiesSubject_QueuesTheModifiedMessage` | Subject prefix rule | Both the queued `.eml` and its metadata carry the new subject |
| `SaveAsync_RuleAddsBccRecipient_QueuesTheNewEnvelope` | Bcc rule | Address in the queued envelope, absent from the message |
| `SaveAsync_RuleRemovesEveryRecipient_DiscardsRatherThanQueues` | Rule removes all recipients | SMTP 250, nothing queued — a message with nobody to deliver to would only produce an NDR to an innocent sender |
| `SaveAsync_AuditRule_QueuesTheMessageUnchanged` | Audit-mode subject rule | Message queued unchanged |
| `SaveAsync_MatchedRule_IsCounted` | Enforce rule that changes the message | `RecordRuleHitAsync(rule, "Enforce", "modified", …)` called once — one row per rule and message |
| `SaveAsync_RulesRunAfterTheMalwareScan` | Enforce scan plus a subject rule | The scanner saw the original bytes, the rule still ran afterwards — regression guard for an antivirus bypass: a rule that strips attachments must not be able to delete the part the scan is meant to catch |
| `SaveAsync_MalwareRejection_PreventsRulesFromRunning` | Detection in Enforce mode plus a rule | 554 and no rule-hit metric — a malware verdict outranks a policy verdict |

---

### HealthChecks — Status page thresholds (`ConfigTool/HealthChecksTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `DiskStatus_FollowsConfiguredThreshold` | Free space against warning threshold 10 % and 20 % (7 cases) | OK at or above the threshold, Warning below it, Error below half of it |
| `CertificateStatus_FollowsConfiguredWarningDays` | Days left against 14 and 30 warning days (6 cases) | OK at or above the warning days, Warning below, Error once expired |
| `BelowReserve_FollowsConfiguredDiskSpaceReserve` (Theory) | 2000/1024/1023 MB free with reserve 1024, reserve 0 | Below the reserve only at 1023 MB; never with reserve 0 |
| `QueueStatus_FailedMailOrLongWait_IsAWarning` (Theory) | Failed count, oldest wait, limit | Warning for failed mail or a wait past the limit; limit 0 never warns |
| `Settings_FromConfig_QueueCheckOff_DoesNotLimitTheWait` | Queue check off, reserve 2048 | Wait limit 0, reserve 2048 |
| `Settings_FromConfig_UseConfiguredFolderAndThresholds` | Config with mail folder, disk threshold, warning days and certificate store | All taken from the config |
| `Settings_FromConfig_NoMailFolder_UsesDefault` | No mail folder configured | Default mail folder |

---

### Malware scan page input rules (`ConfigTool/MalwareScanValidationTests.cs`)

These matter more than typical UI validation: a hash that is not a real digest can never equal a
computed one, and an unparsable bypass entry never matches a client — both fail silently at
runtime, so this is the only place to catch them.

| Test | Scenario | Expected result |
|---|---|---|
| `ValidateSha256_ProperDigest_IsAccepted` | 64 hex characters | Accepted |
| `ValidateSha256_UppercaseDigest_IsAccepted` | Upper-case digest | Accepted — the runtime comparison is case-insensitive |
| `ValidateSha256_SurroundingWhitespace_IsAccepted` | Padded with spaces | Accepted (trimmed) |
| `ValidateSha256_ShortValue_IsRejectedWithTheActualLength` | `"123"` | Rejected, message names both the required and the actual length (the reported defect) |
| `ValidateSha256_NonHexCharacters_AreRejected` | 64 `z` characters | Rejected |
| `ValidateSha256_Empty_IsRejected` / `ValidateSha256_Null_IsRejected` | Blank / null | Rejected |
| `ValidateIpOrCidr_ValidEntries_AreAccepted` (Theory, 5 cases) | IPv4, IPv4 CIDR, IPv6, IPv6 CIDR, `0.0.0.0/0` | Accepted |
| `ValidateIpOrCidr_InvalidEntries_AreRejected` (Theory, 5 cases) | `123`, text, octet > 255, non-numeric prefix, blank | Rejected — `123` in particular, which `IPAddress.TryParse` would happily read as `0.0.0.123` |
| `ValidateIpOrCidr_PrefixTooLargeForIPv4_IsRejected` | `192.168.0.0/33` | Rejected, message names the 32-bit maximum |
| `ValidateIpOrCidr_IPv6AllowsPrefixesAboveThirtyTwo` | `2001:db8::/64` | Accepted — the prefix limit follows the address family |
| `IsDuplicate_SameValueDifferentCase_IsADuplicate` | `LegacyApp` vs `legacyapp` | Duplicate |
| `IsDuplicate_SameValueWithWhitespace_IsADuplicate` | Padded copy of an existing range | Duplicate — whitespace must not create a second entry that behaves identically |
| `IsDuplicate_DifferentValue_IsNot` | `/8` vs `/16` | Not a duplicate |
| `IsDuplicate_EmptyCandidate_IsNeverADuplicate` | Blank candidate | Not a duplicate |

---

### DetectionRecordReader — *Recent Detections* list (`ConfigTool/DetectionRecordReaderTests.cs`)

`mail\blocked\` is shared with the message rules: both subsystems write records there, interleaved
in time. The display limit therefore has to count **detections, not files** — the regression these
tests guard is a burst of rule discards pushing real findings out of a list that then reports none.

| Test | Scenario | Expected result |
|---|---|---|
| `Read_MissingDirectory_ReturnsEmpty` | `blocked\` does not exist | Empty, not truncated — a service that never blocked anything is the normal case |
| `Read_RuleDiscards_AreNotDetections` | Only `Source = MessageRule` records | Empty — a rule discard was never flagged by the scanner |
| `Read_RecordWithoutSource_CountsAsDetection` | Record predating the `Source` field | Counted as a detection — everything written back then came from the scanner |
| `Read_DetectionOlderThanManyRuleDiscards_IsStillFound` | One detection behind 250 newer rule discards | The detection is returned (the reported defect: cutting to the newest N *files* hid it) |
| `Read_ReturnsNewestFirst` | Two detections | Newest first |
| `Read_MoreDetectionsThanTheLimit_ReturnsTheNewestOnes` | 210 detections | Exactly `MaxDetectionsShown` (200), newest first |
| `Read_UnreadableRecord_DoesNotHideTheRest` | Corrupt JSON newer than a valid record | The valid detection is still returned |
| `Read_SearchStoppedAtTheExaminationLimit_ReportsTruncated` | Nothing but discards within the examination limit | Empty **and** `Truncated = true` — the caller must not read this as "none exist" |
| `Read_WholeFolderRead_IsNotReportedAsTruncated` | Exactly as many files as the limit allows | `Truncated = false` — a complete search, not a cut-off one |
| `Describe_NothingFoundAndNothingSkipped_SaysTheFolderIsEmpty` | 0 rows, complete search | `"No detections recorded."` |
| `Describe_NothingFoundAfterATruncatedSearch_DoesNotClaimTheFolderIsEmpty` | 0 rows, truncated search | A different caption naming the examined window — the empty claim would cover records never opened |
| `Describe_FewerThanTheLimit_ReportsThePlainCount` | 3 rows | `"3 detection(s)"` |
| `Describe_AtTheLimit_SaysTheListIsCut` | 200 rows | Caption contains `"newest shown"` |

---

### AMSI content scanner (`Infrastructure/Security/Amsi/AmsiContentScannerTests.cs`)

Result semantics, provider enumeration and message walking. The native round-trip has its own
opt-in test at the end of the table.

| Test | Scenario | Expected result |
|---|---|---|
| `IsMalware_MatchesTheAmsiResultIsMalwareMacro` (Theory, 7 cases) | `AMSI_RESULT` values 0, 1, 16383, 16384, 20479, 32768, 40000 | Blocks from 16384 up — reimplements the `AmsiResultIsMalware` macro, including the admin-block range |
| `ScanResult_AttachmentDetectionWithHash_IsAllowlistable` | Attachment detection carrying a hash | `IsAllowlistable == true` |
| `ScanResult_BodyDetectionWithoutHash_IsNotAllowlistable` | Body detection, no hash | `false` — the absent hash encodes that a body entry could never match again |
| `ScanResult_CleanOutcome_IsNotAllowlistable` | Clean result | `false` |
| `Enumerate_ReturnsWellFormedEntriesAndNeverThrows` | Registry read on the test machine | Never throws; every entry carries a CLSID (a machine without antivirus legitimately returns none) |
| `Describe_WithNameAndDll_UsesTheFileNameOnly` | Provider with display name + full DLL path | `"Windows Defender (MpOav.dll)"` |
| `Describe_WithoutName_FallsBackToTheClsid` | Provider with neither name nor DLL | `"{clsid} (unknown DLL)"` |
| `EnumerateTargets_PlainTextMessage_YieldsOneBodyTarget` | text/plain message | One non-attachment target carrying the decoded text |
| `EnumerateTargets_HtmlAndTextBody_YieldsBoth` | multipart/alternative with text + html | Two body targets |
| `EnumerateTargets_Attachment_IsLoadedDecoded` | Base64 attachment | Target loads the **decoded** bytes — base64 text would match no signature |
| `EnumerateTargets_NestedRfc822_WalksTheInnerMessage` | Forwarded mail with an attachment | The inner attachment appears as its own target (delivery keeps it opaque; scanning must not) |
| `EnumerateTargets_AtTheDepthLimit_ScansTheAttachedMessageWhole` | Nesting at depth 5 | One `"attached message"` target — degraded, never ignored, so a nesting chain cannot smuggle content past |
| `EnumerateTargets_AttachmentWithoutFileName_StillGetsAName` | Attachment with no file name | Non-empty name — AMSI needs a content name for every buffer |
| `Scanner_WhenUnavailable_ReturnsUnavailableWithoutTouchingTheMessage` | Scanner constructed on the test machine | Availability and provider list agree; unavailable is distinct from "clean" |
| `ScanAsync_AntivirusTestVectorAsAttachment_IsDetected` | **Opt-in** (`GRAPHMAILER_AMSI_LIVE_TEST=1`): industry-standard test vector as an attachment, through the real AMSI stack | `Malware`, correct part name, hash present. Skipped by default: a detection is a genuine antivirus event logged against this process. The vector is stored XOR-masked so neither this source file nor the compiled test assembly contains the signature — a plain literal would be quarantined by the antivirus on the build machine, and splitting a literal does not help because the compiler folds adjacent literals back together |

### AMSI scanner self-test (`Infrastructure/Security/Amsi/AmsiSelfTestTests.cs`)

Backs the ConfigTool's **Test scanner** button. The vector now lives in `AmsiSelfTest` and is shared with the opt-in round-trip above, so one masked copy serves both.

| Test | Scenario | Expected result |
|---|---|---|
| `TestVector_IsTheStandardAntivirusTestFile` | SHA-256 of the unmasked vector | Matches the well-known hash — pins the vector without writing the signature into the source (a hash is not a signature) |
| `TestVector_ReturnsAFreshArrayEachCall` | Two consecutive calls | Equal content, different instances — the buffer reaches native code and must not be shared |
| `BuildProbeMessage_ExposesTheVectorAsADecodableAttachment` | Probe walked through `AmsiContentScanner.EnumerateTargets` | Exactly one attachment target, named `amsi-selftest.txt`, loading the **decoded** bytes — the probe must take the same path a real attachment takes |
| `BuildProbeMessage_IsNeverAddressedOutsideTheMachine` | From/To of the probe | Only `@localhost` — a stray send stays harmless |
| `Interpret_Detection_ReportsSuccessAndNamesTheResultCode` | `Malware` outcome, result code 32768 | `Detected`, detail names the code |
| `Interpret_CleanProbe_IsNotReportedAsSuccess` | Scan completes, test file **not** flagged | `NotDetected` (not a pass) and the detail points at real-time protection — reporting this as success would claim mail is scanned when it is not |
| `Interpret_SkippedBySizeLimit_IsAFailureThatNamesTheLimit` | Probe skipped by `MaxScanBytes` | `Failed`, detail names the maximum scan size |
| `Interpret_Unavailable_ReportsUnavailable` | Scanner unavailable | `Unavailable` |
| `Interpret_Failure_CarriesTheUnderlyingError` | `Failed("scan timed out after 30s")` | `Failed`, detail carries the original error |
| `Interpret_EveryOutcome_ProducesAnExplanation` | Every `ScanOutcome` value | Non-empty detail for each — the text is the operator's whole answer |
| `FixedOptionsMonitor_ReturnsTheSnapshotForEveryName` | Named and unnamed `Get`, `OnChange` | Same instance for any name; `OnChange` returns `null` — a one-shot probe has no reload lifetime |

---

### QueueIndex (`Services/QueueIndexTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Synchronize_OrdersMessagesByEmlCreationTime` | "zzz" created before "aaa" | Index lists them in arrival order |
| `Synchronize_ReadsSenderRetryAndDeliveredState` | One message in back-off, one with `SentAt` | Sender and retry time read; back-off entry not due until its retry, delivered entry due for cleanup |
| `Synchronize_UnchangedMetaFile_IsNotReadAgain` | Second listing while the meta file is held open without sharing | Entry stays readable: an unchanged file is not read again |
| `Synchronize_ChangedMetaFile_IsReadAgain` | Meta file rewritten with a retry time | New retry time picked up |
| `Synchronize_RemovedMessage_IsDropped` | Meta file deleted between two listings | Entry dropped, the other stays |
| `Synchronize_CorruptMetaFile_StaysDueAsUnreadable` | Meta file is not JSON | Entry unreadable and due, so the delivery attempt quarantines it |
| `Refresh_NewMessage_IsAddedWithoutAFullListing` | Message written after the listing, then `Refresh` | Entry added |
| `Refresh_FilesGone_DropsTheEntry` | Meta file deleted, then `Refresh` | Entry dropped |
| `NextRetryAfter_ReturnsTheEarliestFutureRetry` | Retries in 10 min, in 2 min and one overdue | The 2-minute retry |

---

### QueueProcessor (`Services/QueueProcessorTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ProcessBatch_MessageDetailsOff_DeliveredLineHasRecipientCountButNoAddressOrSubject` | `MessageDetails = false`, one message delivered | `Delivered` line names the sender and `Recipients: 1`; no recipient address, no subject |
| `ProcessBatch_MessageDetailsOn_DeliveredLineNamesRecipientsAndSubject` | `MessageDetails = true` | `Delivered` line names the recipient and the subject |
| `ProcessBatch_GraphApiNotConfigured_DoesNotProcessFiles` | Graph API credentials not set, message in queue | Both files remain in `mail/queue/`, `IGraphApiClient.SendAsync` not called |
| `ProcessBatch_EmptyQueue_DoesNotCallGraphClient` | `mail/queue/` is empty | `IGraphApiClient.SendAsync` not called |
| `ProcessMessage_DeliverySucceeds_DeletesBothFiles` | Delivery succeeds, `ArchiveSentEmails = false` | Both `.eml` and `.meta.json` deleted from `mail/queue/` |
| `ProcessMessage_DeliverySucceeds_ArchivesFilesWhenEnabled` | Delivery succeeds, `ArchiveSentEmails = true` | Files moved to `mail/sent/`, `mail/queue/` empty |
| `ProcessMessage_FailedAttempt_PersistsLastAttemptAndError` | Delivery throws, retries remaining | meta.json updated with `LastError` text and `LastAttemptAt` timestamp |
| `ProcessMessage_PermanentFailure_FailedMetaContainsLastAttemptAndError` | Delivery throws, `MessageExpirationHours = 0` (give up on first failure) | Failed meta has `Status="failed"`, `LastError`, `LastAttemptAt` |
| `ProcessMessage_EmlMissing_FailedMetaContainsReason` | meta.json without matching .eml | Failed meta has `LastError = "EML file missing from queue directory"` |
| `ProcessMessage_DeliveredAfterRetry_SentMetaHasSentAtAndNoNextRetry` | Delivery succeeds on retry, archiving on | Sent meta has `SentAt`, `NextRetryAt = null`, `RetryCount` history kept |
| `ProcessMessage_FirstDeliveryFails_IncrementsRetryCountAndSetsBackoff` | First delivery attempt throws, `RetryCount = 0` | `RetryCount` = 1 in updated meta; `NextRetryAt` set in future |
| `ProcessMessage_TransientPhase_UsesTransientInterval` | First failure, defaults | `NextRetryAt` ≈ now + 300 s (transient interval) |
| `ProcessMessage_AfterTransientPhase_UsesSteadyInterval` | `RetryCount = 7` (beyond 6 transient), defaults | `NextRetryAt` ≈ now + 900 s (steady interval) |
| `ProcessMessage_ExpirationReached_MovesToFailed` | Delivery throws, received 25 h ago, expiration 24 h | Files moved to `mail/failed/`, `mail/queue/` empty (time-based give-up) |
| `ProcessMessage_BackoffNotElapsed_SkipsMessage` | `NextRetryAt` is one hour in the future | `IGraphApiClient.SendAsync` not called |
| `ProcessBatch_BackoffMessagesDoNotConsumeBatchBudget_EligibleMessageIsStillDelivered` | 10 back-off messages (sort first by GUID name) + 1 ready message, `BatchSize = 10` | Ready message is delivered (regression: head-of-line blocking — back-off entries no longer consume the batch budget); back-off entries not attempted |
| `ProcessMessage_MissingEmlFile_MovesToFailed` | Only `.meta.json` exists, no `.eml` | Meta moved to `mail/failed/`, `mail/queue/` empty |
| `CleanupOrphanedEmls_EmlWithoutMeta_MovesToFailed` | `.eml` without `.meta.json`, older than the 5-min grace period | EML + synthetic meta moved to `mail/failed/`; Warning logged |
| `CleanupOrphanedEmls_FreshOrphan_IsLeftForTheNextPass` | Orphan `.eml` younger than the grace period | Left in queue (the meta rename may still be in flight — cleanup now also runs hourly) |
| `CleanupOrphanedEmls_EmlWithMatchingMeta_IsNotTouched` | Complete `.eml` + `.meta.json` pair | Both files remain in `mail/queue/`, untouched |
| `ProcessBatch_CorruptMetaFile_MovesToFailed` | `.meta.json` contains invalid JSON | Both files moved to `mail/failed/`; Error logged |
| `CleanupSentEmails_ArchiveDisabled_DoesNothing` | `ArchiveSentEmails = false` | Files in `mail/sent/` untouched |
| `CleanupSentEmails_FileWithinRetention_IsKept` | `mtime` within retention window | File remains in `mail/sent/` |
| `CleanupSentEmails_ExpiredFile_DeletesBothFiles` | `mtime` older than `SentEmailRetentionDays` | `.eml` + `.meta.json` deleted from `mail/sent/` |
| `ProcessMessage_MetaAlreadyMarkedSent_CompletesCleanupWithoutResending` | Meta in queue with `SentAt` set (previous run crashed after Graph accepted the message) | `SendAsync` NOT called; queue emptied (regression: idempotency guard against duplicate delivery) |
| `ProcessMessage_MetaMarkedSentAndEmlAlreadyGone_ResumedArchiveCommitCompletes` | Archive mode; `SentAt` set, `.eml` already moved by the interrupted commit | `SendAsync` NOT called; meta lands in `mail/sent/`, queue emptied (re-entrant commit) |
| `ProcessMessage_ShutdownStartsDuringSend_CommitStillCompletes` | Shutdown token cancelled while `SendAsync` is in flight | Queue emptied anyway (regression: post-send commit runs on `CancellationToken.None`, not the shutdown token) |
| `ProcessMessage_ShutdownDuringSend_SendInFlightMayFinish` | Shutdown requested while `SendAsync` still runs for 300 ms | Send completes within the grace period and is committed (regression: the request was cancelled at once and the message re-sent after the restart) |
| `ProcessMessage_ShutdownGraceExceeded_MessageStaysQueuedWithoutCountingAFailure` | Grace 100 ms, send needs 30 s | `OperationCanceledException`; meta unchanged (`RetryCount` 0, no `SentAt`) |
| `ProcessMessage_SentMarkerCannotBeWritten_MessageIsNeverSentAgain` | Meta path blocked during the send, old meta restored before the second pass | One `SendAsync` call; the second pass completes the cleanup (regression: duplicate delivery) |
| `ProcessMessage_RetryTimeCannotBeWritten_MessageWaitsInsteadOfRetryingEveryTick` | Transient failure while the meta path is blocked, old meta restored, two more passes | One `SendAsync` call: the retry time kept in memory holds the message (regression: retry on every tick with a full disk) |
| `ProcessMessage_RetryTimeCannotBeWritten_RestOfTheBatchIsStillSent` | First message's meta cannot be written after a transient failure, second message queued behind it | Both attempted; the second is delivered |
| `ProcessBatch_Pass_ReportsQueueActivity` | Activity last seen an hour ago, one pass | `QueueActivity.LastBeatUtc` is now (the queue monitor's sign of life) |
| `ProcessMessage_ArchiveCannotBeWritten_QueueFilesAreRemovedWithoutCopy` | Archiving on, archive target blocked | One `SendAsync` call; queue emptied without the archive copy |
| `ProcessMessage_ShutdownDuringPermanentFailure_NdrIsStillSent` | Shutdown requested, then a permanent Graph rejection | NDR and admin notification sent once, message in `failed/` (regression: both were skipped) |
| `ProcessMessage_NdrCannotBeCreated_MessageIsStillQuarantined` | `SendNdrAsync` throws | Message moved to `failed/`, queue empty, no exception out of the batch |
| `ProcessMessage_MetricsFailAfterSend_MessageIsStillCompletedAndNotRetried` | `RecordEmailSentAsync` throws after a successful send | Exactly one `SendAsync`; queue emptied; no retry scheduled (metrics are telemetry only) |
| `ProcessMessage_PermanentGraphRejection_FailsImmediatelyAndSendsNdr` | `GraphDeliveryException(IsPermanent: true)`, expiration window NOT reached | Message moved to `failed/` on the first attempt; NDR sent (no 24 h retry churn) |
| `ProcessMessage_TransientGraphRejection_IsRetriedNotFailed` | `GraphDeliveryException(IsPermanent: false)` | Message stays in queue; `RetryCount = 1`, `NextRetryAt` set |
| `ProcessMessage_NotificationMetaFailsPermanently_NoNdrForTheNdr` | Meta with `IsNotification = true` fails permanently | Moved to `failed/`; `SendNdrAsync` NOT called (loop guard); admin `NotifyEmailDeliveryFailedAsync` still fires |
| `ProcessBatch_CorruptMetaFile_NotifiesAdmin` | Corrupt meta quarantined | `NotifyEmailDeliveryFailedAsync` called (regression: quarantine used to be log-only — silent mail loss) |
| `ProcessMessage_EmlMissing_SendsNdrAndNotifiesAdmin` | Meta readable, `.eml` missing | Admin notification AND NDR to the known sender |
| `ProcessBatch_DeliversMessagesInArrivalOrder_NotFilenameOrder` | "zzz" queued before "aaa" (creation times set) | Delivered in arrival order (FIFO), not GUID-filename order |
| `ProcessMessage_RelayedMail_IsSavedToSentItems` | Ordinary queued message (`IsNotification = false`) | `SendAsync` called with `saveToSentItems: true` — the sender finds the mail in their Exchange Online "Sent Items" |
| `ProcessMessage_RelayRoute_TellsTheGraphClientItIsAlreadyRelaying` | Router returns a relay route | The relay flag reaches the Graph client — regression: without it a SendAs rejection was mistaken for a header problem and the Error naming the permission never appeared |
| `ProcessMessage_DirectRoute_DoesNotClaimToBeRelaying` | Ordinary passthrough route | Flag stays false, so a rejected `Sender` header still degrades instead of being reported as a missing permission |
| `ProcessMessage_NotificationMail_IsNotSavedToSentItems` | Queued message with `IsNotification = true` (NDR / admin notification) | `SendAsync` called with `saveToSentItems: false` — service mail must not clutter the mailbox |
| `CleanupFailedEmails_ExpiredFile_DeletesBothFiles` | `mtime` older than `FailedEmailRetentionDays` | `.eml` + `.meta.json` deleted from `mail/failed/` |
| `CleanupFailedEmails_FileWithinRetention_IsKept` | `mtime` within retention window | File remains in `mail/failed/` |
| `CleanupFailedEmails_RetentionZero_KeepsEverything` | `FailedEmailRetentionDays = 0`, year-old file | File kept (0 = keep forever) |
| `ProcessBatch_ThrottledMailbox_HoldsItsOtherMessages_OtherSendersStillDelivered` | Four queued messages, three from a mailbox Exchange throttles, one from another sender | Only the first throttled message and the other sender's message are attempted; the held ones keep `RetryCount = 0` and no `NextRetryAt` — regression: one throttled mailbox stalled all other senders |
| `ProcessBatch_ThrottledMailbox_StaysHeldOnTheNextTick` | Throttled mailbox, second polling tick within the hold | No further attempt against that mailbox |
| `ProcessBatch_HoldElapsed_NextMessageGoesOutAsProbe` | Transient retry interval `0` (hold ends immediately) | The next message from the mailbox is attempted — the hold is bounded by the failed message's retry interval |
| `ProcessBatch_HeldMailbox_ExpiredMessageStillGetsItsFinalAttempt` | Mailbox held; a second message from it is past `MessageExpirationHours` | The expired message is still attempted and moves to `mail/failed/` (NDR), so a permanently throttled mailbox cannot keep mail from ever failing |
| `ProcessBatch_NonThrottledFailure_DoesNotHoldTheMailbox` | HTTP 500 without throttling classification | Both messages from the sender are attempted — only throttling holds a mailbox |
| `ProcessBatch_ThrottledMailboxRecovered_AllItsMessagesAreDelivered` | Throttled once, then Exchange accepts again | The retried message and the later ones from the same mailbox are delivered; queue empty |
| `ProcessMessage_ServerSentRetryAfter_RetriesThenNotOnTheSchedule` | Steady phase (`RetryCount = 7`), rejection with `Retry-After` 20 s | `NextRetryAt` ≈ now + 20 s, not the 900 s steady interval |
| `ProcessBatch_UnavailableMailboxWithRetryAfter_HoldEndsWhenTheServerSaid` | 503 `MailboxInfoStale` with `Retry-After` 0, default 300 s transient interval | Hold ends at once; the next message from the mailbox is attempted — regression: incident 2026-10-12, `Retry-After` 5 s was answered with a 5-min hold |
| `ProcessBatch_UnavailableMailboxWithRetryAfter_OtherMessagesWaitUntilThen` | 503 `MailboxInfoStale` with `Retry-After` 30 s, second message from that mailbox + another sender | Mailbox held for the 30 s (`NextRetryAt` ≈ now + 30 s, held message untouched); the other sender is delivered |
| `FormatDelay_RendersCompactDuration` (Theory) | 0 s, 42 s, 5 m 3 s, 1 h, 26 h 1 m 1 s, negative | `0s`, `42s`, `5m 3s`, `1h 0m 0s`, `26h 1m 1s` (no day unit, comparable to the expiration hours), `0s` — used by the *delivered on attempt n* log line |
| `ProcessMessage_RequeuedAfterExpiry_GetsAFreshWindowAndTheTransientInterval` | Received 3 days ago, 40 failed attempts, sent back to the queue just now; delivery fails again | Stays queued (window counts from the requeue, not from receipt); `RetryCount = 41`; `RequeueRecorded` set; `NextRetryAt` ≈ now + 300 s — back in the transient phase, not 900 s |
| `ProcessMessage_RequeuedWindowExpired_MovesToFailedAgain` | Sent back 25 h ago, 24 h expiration, delivery fails | Moved to `mail/failed/` again |
| `ProcessMessage_MetaNamesAnotherMessageId_IsQuarantinedAndTheOtherFileIsNotTouched` | Two planted meta files whose `MessageId` is `..\secret` (one unsent, one with `SentAt` set), a `secret.eml` outside the queue | `secret.eml` untouched, nothing sent; both metas moved to `mail/failed/` under their own file name with `LastError` "different message id" — a meta file must not make the service read, send or delete another file |
| `CleanupOrphanedEmls_StaleTempFile_IsRemovedAndAFreshOneIsKept` | Two `*.eml.*.tmp` files in the queue, one last written 2 days ago | Stale one deleted (older than 1 day); fresh one kept — a write may still be in progress |
| `ProcessBatch_TwoSenders_AreDeliveredAtTheSameTime` | Two messages from two senders, sends block until both started | Both sends run at the same time (regression: the queue sent strictly one after the other) |
| `ProcessBatch_SameSender_NeverTwoAtOnceAndInArrivalOrder` | Three messages from one sender | Never two sends through that mailbox at once; sent in arrival order |
| `ProcessBatch_MoreSendersThanWorkers_ConcurrencyCappedAtMaxParallelSends` | Five senders, `MaxParallelSends = 2` | At most two sends at a time; all five delivered |
| `ProcessBatch_RetryDueAtOnce_AttemptedOncePerPass` | Non-throttled failure with a retry interval of 0 | Exactly one attempt in the pass, no tight retry loop |
| `ProcessBatch_MessageRemovedSinceListing_SkippedWithoutQuarantine` | Second message of a sender deleted while the first is sent | Skipped: nothing in `failed/`, no delivery-failed notification |
| `ExecuteAsync_MessageQueued_DeliveredWithoutWaitingForThePollingInterval` | Service running with a 1-hour polling interval, message written through `MailQueueWriter` with the shared `QueueWakeSignal` | Delivered within seconds (regression: new mail waited for the next polling tick) |

---

### MailboxHolds — per-mailbox hold after throttling (`Services/MailboxHoldsTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IsHeld_NoHold_ReturnsFalse` | Mailbox never held | `false`, no end time |
| `IsHeld_HoldInTheFuture_ReturnsTrueWithEnd` | Hold 5 minutes ahead, queried in other letter case | `true` with the end time |
| `IsHeld_HoldElapsed_ReturnsFalseSoTheNextMessageProbes` | Hold end in the past | `false`: the next message goes out as a probe |
| `End_AfterHold_RemovesItAndReturnsTheStart` | Delivery went through after a hold | Returns the hold with its start; a second call returns `null` |
| `NextEnd_SeveralHolds_ReturnsTheEarliestFutureEnd` | Holds ending in 10 min, 3 min and in the past | 3 minutes |
| `NextEnd_NoHolds_ReturnsNull` | No holds | `null` |
| `Hold_FirstHold_LogsOneWarningNamingTheCause` | First hold for a rate-limited and an unavailable mailbox | One Warning each: "throttled" and "temporarily unavailable" |
| `Hold_RenewedPastThreshold_WarnsOnceAboutPersistence` | Hold renewed before and after `PersistentHoldThreshold` | One first-hold Warning and one persistence Warning; the hold keeps its start |

---

### QueueProcessor — message history (`Services/QueueProcessorTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Trace_FirstTryDelivery_RecordsSentWithOneAttempt` | Delivered on the first try | One trace write: status `sent`, 1 attempt, "Delivered to Exchange Online" |
| `Trace_FailedAttempt_RecordsRetryWithErrorAndNextAttempt` | Transient 503 | Status `queued`, 1 attempt, retry step "Attempt 1 failed" with the error and "next attempt in …" |
| `Trace_DeliveryAfterRetries_NamesTheAttempt` | Delivered with `RetryCount = 3` | Status `sent`, 4 attempts, "Delivered to Exchange Online on attempt 4" |
| `Trace_PermanentRejection_RecordsTheAttemptAndTheGiveUp` | Permanent 404 | Failed attempt step, then status `failed` with "Given up, moved to the failed folder" and the reason |
| `Trace_FailingWrite_NeverChangesDelivery` | Trace write throws | Message still delivered and removed from the queue |
| `ProcessMessage_Requeued_RecordsTheRetryInTheHistoryOnce` | Message sent back by user `marc`, two failed delivery passes | Exactly one `queue` step: status `queued`, outcome info, timestamp = the requeue time, detail names the user — no second "sent back" step on the next attempt |

### GraphApiClient — S/MIME and PGP warning (`Services/GraphApiClientProtectionWarningTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Plain_multipart_signed_body_raises_the_warning` | `multipart/signed` as a plain `Multipart` (no cryptography hooks) | Warning that the signature will not verify |
| `Signed_part_nested_in_multipart_mixed_raises_the_warning` | Signed part inside `multipart/mixed` | Warning |
| `Unprotected_message_raises_no_warning` | Plain text message | No warning |

### GraphApiClient — Exchange throttling (`Services/GraphApiClientThrottlingTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IsThrottlingRejection_BusyMailboxOrService_ReturnsTrue` (Theory) | 503 `ErrorDirectoryConcurrencyLimit` / `CommandConcurrencyLimitReached`, 504, 429 `ApplicationThrottled`, 503 generic, 503 `MailboxInfoStale`, `ErrorServerBusy` / `MailboxConcurrency` by code | `true` |
| `IsRateLimitRejection_OnlyActualRateLimitsCount` (Theory) | 429, concurrency/busy codes vs. 503 `MailboxInfoStale` / generic 503, 504, 500 | `true` only for actual rate limits — a briefly unavailable mailbox is not reported as throttled |
| `ParseRetryAfter_DelaySeconds_ReturnsThatDelay` (Theory) | `5`, `0`, `120`, repeated header `5 \| 30` | That delay; the first of repeated values |
| `ParseRetryAfter_MissingOrUnreadable_ReturnsNull` (Theory) | null, empty, `soon`, `-5` | `null` — the retry schedule applies |
| `ParseRetryAfter_HttpDate_IsMeasuredAgainstTheServersDate` | HTTP-date 30 s after the server's `Date`, local clock 10 min ahead | 30 s — clock skew does not shorten the wait |
| `ParseRetryAfter_HttpDateWithoutServerDate_IsMeasuredAgainstLocalTime` | HTTP-date, no `Date` header | Difference to local time |
| `ParseRetryAfter_HttpDateInThePast_MeansNow` | HTTP-date already passed | `TimeSpan.Zero` |
| `ParseRetryAfter_HeadersReadThroughTheSdk_AreUnderstood` | 503 `MailboxInfoStale` through the SDK pipeline with HTTP-date `Retry-After` and `Date` | The header strings Kiota hands over parse to 45 s |
| `IsThrottlingRejection_OtherFailures_ReturnsFalse` (Theory) | 500, 400, 403 SendAs, 404, 401 | `false` |
| `TryReadApiFailure_RetryHandlerGaveUp_ReadsTheLastAttemptFromTheAggregate` | Real Kiota `RetryHandler` with Exchange-shaped 504 + 3 × 503 bodies | The thrown `AggregateException` is read as 503 `ErrorDirectoryConcurrencyLimit` with its message; throttled, not permanent — regression: the ODataError-only catch missed this shape |
| `TryReadApiFailure_GatewayTimeoutBody_ReadsRequestIdFromInnerError` | 4 × 504 with Graph's `innerError.request-id` | Status 504, code `UnknownError`, request id extracted |
| `TryReadApiFailure_MappedODataError_ReadsItsFields` | `ODataError` with status, code, message, request id | All four fields carried over |
| `TryReadApiFailure_NonHttpFailure_ReturnsFalse` | `HttpRequestException`; aggregate of `IOException` | `false` — not an HTTP-level Graph failure |
| `ShouldRetryMailboxWrite_OnlyGraphThrottlingIsRetriedInPlace` (Theory) | 429 / 503 / 504 | Only 429 is retried in place |
| `MailboxWriteRetryOption_BusyMailboxOrTimeout_IsNotResentByTheSdk` (Theory) | 503 / 504 through the real `RetryHandler` with the mailbox-write option | Exactly one request — 504 risks a duplicate send, 503 only adds load to a saturated mailbox |
| `MailboxWriteRetryOption_GraphThrottling_IsStillRetriedInPlace` | 429 then 202 | Retried once, returns 202 |
| `TryReadApiFailure_MappedODataError_ReadsDiagnosticResponseHeaders` | 503 through the SDK's default pipeline with `Retry-After`, `client-request-id`, `Date`, `x-ms-ags-diagnostic` | All four headers read from the `ODataError`; `DescribeHeaders()` lists them for the rejection warning |
| `TryReadApiFailure_RetryHandlerGaveUp_ReadsDiagnosticHeadersOfTheLastAttempt` | 429 until the real `RetryHandler` gives up | Headers of the last attempt are read from the `AggregateException` |
| `DeliveryRequest_ThroughGraphServiceClient_SendsTheQueueIdAsClientRequestId` | `sendMail` through the SDK's default pipeline | The request carries the queue id (GUID form) as `client-request-id` — the SDK's telemetry handler does not replace it |
| `ClientRequestIdFor_QueueId_IsSentInGuidForm` (Theory) | 32-hex queue id, dashed GUID, non-GUID id | Dashed GUID for both GUID forms; `null` (SDK default) otherwise |
| `DescribeHeaders_NoHeaders_IsADash` | Failure without any diagnostic header | `-` |
| `MailboxWriteRetryOption_ThroughGraphServiceClient_SendsOnceAndSurfacesODataError` | `sendMail` through the SDK's default middleware pipeline with the per-request option, stub answers 503 | One request; an `ODataError` the classifier reads as throttled `ErrorDirectoryConcurrencyLimit` |

---

### GraphApiClient — static delivery logic (`Services/GraphApiClientTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IsPermanentRejection_PermanentCases_ReturnsTrue` (Theory, 8 cases) | HTTP 400/404/413 and error codes `ErrorInvalidRecipients`, `ErrorRecipientLimitExceeded`, `ErrorMessageSizeExceeded`, `MailboxNotEnabledForRESTAPI`, `ErrorInvalidUser` | `true` — fail fast, no retry can succeed |
| `IsPermanentRejection_TransientCases_ReturnsFalse` (Theory, 6 cases) | 429/5xx/408 and auth/permission problems (401, 403 `Authorization_RequestDenied`) | `false` — stays on the retry schedule (operator-fixable or outage) |
| `Rebalance_TotalUnderCap_MovesNothing` | Body + small attachments fit the 4 MB budget | Nothing moved to the upload-session path |
| `Rebalance_IndividuallySmallButCollectivelyLarge_MovesLargestUntilFit` | Three attachments < 3 MB each, > 4 MB total after base64 | Largest attachment(s) moved until the direct payload fits (regression: was rejected with 413) |
| `Rebalance_HugeBodyAloneOverCap_MovesAllAttachmentsAndStops` | 5 MB body, one small attachment | Loop terminates; all attachments moved (body alone cannot be fixed) |
| `Rebalance_MovedInlineAttachment_KeepsContentIdAndInlineFlag` | Inline attachment moved to the upload-session path | `ContentId` and `IsInline` survive the move (cid: reference keeps working) |
| `SendAsync_TooManyRecipients_ThrowsPermanentWithoutGraphCall` | 11 envelope recipients against a configured `Smtp.MaxRecipients` of 10 | `GraphDeliveryException` with `IsPermanent == true`, thrown before any Graph call; the non-default limit proves the option is read instead of a hard-coded 500 |
| `SendAsync_UnreadableContent_ThrowsPermanentWithoutGraphCall` | Empty `.eml` bytes | `GraphDeliveryException` with `IsPermanent == true` before any Graph call — the NDR comes now instead of after the expiration window |
| `EnsureRecipientLimit_WithinConfiguredLimit_DoesNotThrow` (Theory, 4 cases) | 500/500, 499/500, 700/800 (tenant raised `RecipientLimits`), 1/1 | No throw — mail the tenant accepts must not be rejected here |
| `EnsureRecipientLimit_AboveConfiguredLimit_ThrowsPermanent` (Theory, 3 cases) | 501/500, 200/100 (tenant lowered the limit), 1001/1000 | `GraphDeliveryException` with `IsPermanent == true` — fail fast instead of a doomed Graph call |
| `BuildMessage_HighImportance_IsMapped` | MIME `Importance: high` | Graph `Importance.High` |
| `BuildMessage_XPriorityFallback_IsMapped` | `X-Priority: 1`, no Importance header | Graph `Importance.High` (legacy priority signal) |
| `BuildMessage_MessageIdAndThreadingHeaders_AreForwarded` | Message-ID, In-Reply-To, References set | `internetMessageId` + MAPI extended properties `0x1042`/`0x1039` populated |
| `BuildMessage_CustomXHeaders_AreForwarded_ReservedOnesAreNot` | `X-Legacy-App`, `X-MS-Exchange-*`, `X-Priority`, non-x header | Only `X-Legacy-App` forwarded (Graph allows x-* only; reserved/mapped ones skipped) |
| `CollectAttachments_InlineCidImage_KeepsContentIdAndInlineFlag` | multipart/related with inline PNG (`cid:`) | Small attachment carries `ContentId` + `IsInline == true` (regression: inline images showed as visible attachments) |
| `CollectAttachments_CidImageWithoutDisposition_IsInlineAttachment` | `cid:`-referenced image with a Content-ID but no Content-Disposition header at all | Attached with `IsInline == true` + `ContentId` kept (regression: the old filter required a disposition and silently dropped the part) |
| `CollectAttachments_MalformedDispositionToken_IsAttached` | `Content-Disposition: scan.png; filename="scan.png"` — file name where RFC 2183 expects the type (SecureBlackbox 16, incident 2026-07-22) | Part is attached (RFC 2183 §2.8: unknown disposition type = attachment); body stays the body |
| `CollectAttachments_TextPlainWithAttachmentDisposition_IsAttached` | `.txt` file with proper `Content-Disposition: attachment` next to a text body | Attached as `text/plain` (regression: the old MIME-type exclusion dropped every text/plain / text/html attachment) |
| `CollectAttachments_NamedTextPartWithoutDisposition_IsAttached` | Text part with `Content-Type` `name=` parameter but no disposition header | Attached under its file name; NOT duplicated into the body (every part ends up in exactly one place) |
| `CollectAttachments_AttachedMessage_IsForwardedAsEmlFile` | `message/rfc822` part (attached e-mail that itself contains an attachment) | One `message/rfc822` attachment named `*.eml`, byte-exact round-trip; inner parts NOT hoisted (regression: `OfType<MimePart>()` dropped the mail and hoisted its inner parts) |
| `CollectAttachments_AlternativeBodies_AreNotAttached` | multipart/alternative with plain + HTML rendering | No attachments; Graph body is the HTML alternative (richest wins, as in every client) |
| `BuildMessage_MoreThanFiveCustomHeaders_AreCappedAtGraphsLimit` | Nine `X-Scanner-*` headers | Exactly 5 forwarded, first ones in message order (regression: Graph rejects >5 with 400 `InvalidInternetMessageHeaderCollection`, which was classified permanent → NDR) |
| `BuildMessage_WithoutOptionalExtras_OmitsHeadersAndSender` | `MessageFidelity.WithoutOptionalExtras` with an x-header and a Sender | `InternetMessageHeaders` and `Sender` null; subject/recipients untouched (the degraded retry drops extras, never the message) |
| `BuildMessage_SensitivityHeader_IsMappedToMapiProperty` (Theory, 3 cases) | `Sensitivity: Personal` / `Private` / `Company-Confidential` | MAPI extended property `Integer 0x0036` = 1/2/3 (Graph's message resource has no sensitivity property) |
| `BuildMessage_NormalOrEmptySensitivity_SetsNoMapiProperty` (Theory, 2 cases) | `Sensitivity: Normal` / header absent | No `0x0036` property (normal is Graph's default) |
| `BuildMessage_DispositionNotificationTo_RequestsReadReceipt` | `Disposition-Notification-To` header | `isReadReceiptRequested == true`, delivery receipt untouched |
| `BuildMessage_ReturnReceiptTo_RequestsDeliveryReceipt` | `Return-Receipt-To` header | `isDeliveryReceiptRequested == true` |
| `BuildMessage_NoReceiptHeaders_LeavesFlagsUnset` | Plain message | Both receipt flags null |
| `BuildMessage_SenderHeader_IsMapped` | `Sender:` differs from `From:` | `Message.Sender` set to the Sender header, `From` unchanged |
| `BuildMessage_PriorityHeader_IsMappedToImportance` (Theory, 2 cases) | RFC 2156 `Priority: urgent` / `non-urgent`, no Importance/X-Priority | `Importance.High` / `Importance.Low` (third priority signal) |
| `BuildMessage_HeaderRecipientNotInEnvelope_IsNotDeliveredTo` | `To:` lists an address that was never RCPT TO'd | Only the envelope address in `ToRecipients` (the relay must not invent recipients) |
| `BuildMessage_EnvelopeRecipients_AreSplitAcrossToCcAndBcc_WithoutLoss` | Envelope = To header + Cc header + one blind address | Each envelope address lands in exactly one of To/Cc/Bcc — no recipient lost |
| `BuildMessage_ReplyTo_IsNotFilteredAgainstTheEnvelope` | `Reply-To` address that is not an envelope recipient | Preserved with display name — Reply-To is not a delivery target; guards against "making it consistent" with the To/Cc filter |
| `BuildMessage_RecipientDisplayNames_ArePreserved` | `To: Jane Doe <rcpt@example.com>`, address in the envelope | Display name survives the envelope filter |
| `FindNonEnvelopeRecipients_ReportsHeaderOnlyAddresses` | To/Cc headers with one address missing from the envelope | Returns exactly that address (drives the Warning log) |
| `IsOptionalPropertyRejection_RecoverableCodes_ReturnTrue` (Theory, 3 cases) | `InvalidInternetMessageHeaderCollection`, `ErrorSendAsDenied`, `ErrorInvalidSender` | `true` — resend without the fidelity extras |
| `IsOptionalPropertyRejection_OtherCodes_ReturnFalse` (Theory, 3 cases) | `ErrorInvalidRecipients`, `MailboxNotEnabledForRESTAPI`, `null` | `false` — not recoverable by dropping extras |
| `IsPermanentRejection_TooManyCustomHeaders_IsNotPermanent` | HTTP 400 `InvalidInternetMessageHeaderCollection` | `false` — a mail must never be NDR'd over one header too many |
| `Base64Length_MatchesFrameworkEncoding` | Sizes 0–1023 | Matches `Convert.ToBase64String` exactly (the old `n * 4 / 3` underestimated padding) |
| `EstimateBodyBytes_MultiByteCharacters_CountsUtf8Bytes` | Body with umlauts and an emoji | UTF-8 byte count, greater than the UTF-16 char count (old estimate compared chars against a byte budget) |
| `CollectAttachments_UnnamedCalendarPart_GetsIcsFileName` | `text/calendar` alternative without a file name | Attachment name ends in `.ics` (regression: arrived as a nameless "attachment", so no client recognised the invitation) |
| `CollectAttachments_MultipleUnnamedParts_GetDistinctNames` | Two unnamed `application/octet-stream` attachments | Distinct names — two attachments must not look like one |
| `FallbackFileName_KnownMediaType_GetsMatchingExtension` | `text/calendar`, `image/png` | `invite-1.ics`, `attachment-2.png` |
| `CollectAttachments_SecondTextPartInMixed_IsAttachedNotDropped` | Two unnamed text/plain parts in multipart/mixed (digest-style) | First becomes the body, second becomes an attachment — content outside multipart/alternative is never discarded |
| `IsMailboxUnavailable_SenderHasNoMailbox_ReturnsTrue` (Theory) | `MailboxNotEnabledForRESTAPI`, `ErrorInvalidUser`, `ErrorNonExistentMailbox`, `ResourceNotFound`, `Request_ResourceNotFound`, bare HTTP 404, lowercased code | `true` — the sender is a valid recipient without a mailbox, so the message is retried through the relay mailbox |
| `IsMailboxUnavailable_OtherRejections_ReturnsFalse` (Theory) | `ErrorSendAsDenied`, `ErrorMessageSizeExceeded`, 429, 500, header rejection | `false` — these are not "no mailbox" and must not trigger a relay |
| `IsMailboxUnavailable_NoErrorCode_FallsBackToTheHttpStatus` | Null code with 404 / 500 | `true` / `false` |
| `IsSendAsRejection_SendAsCodes_ReturnsTrue` (Theory) | `ErrorSendAsDenied`, `ErrorInvalidSender`, lowercased | `true` |
| `IsSendAsRejection_OtherCodes_ReturnsFalse` (Theory) | Header rejection, `ErrorInvalidUser`, `null` | `false` |
| `IsSendAsRejection_IsASubsetOfTheOptionalPropertyRejections` | Both SendAs codes | Also classified as optional-property rejections — the direct path degrades, the relay path reports a missing Exchange permission |
| `IsPermanentRejection_SendAsDenied_StaysTransient_SoThePermissionCanStillBeGranted` | HTTP 403 `ErrorSendAsDenied` | `false` — Exchange takes up to an hour to replicate a new SendAs grant |

---

### GraphDirectoryGateway — user mapping (`Services/GraphDirectoryGatewayTests.cs`)

Turning a Graph user object into a directory entry. The guest rule is security-relevant: a B2B
guest carries its home organisation's address, and letting that through would put a foreign domain
into the derived mail-domain set — which the MAIL FROM check then treats as one of ours.

| Test | Scenario | Expected result |
|---|---|---|
| `MapUser_Guest_IsDropped` | `userType = "Guest"`, external mail + `#EXT#` UPN | `null` — no mailbox here, and its domain must not reach the derived set |
| `MapUser_Member_IsKept` | Ordinary member | Mapped |
| `MapUser_GuestFlag_IsCaseInsensitive` | `userType = "guest"` | `null` |
| `MapUser_UserTypeAbsent_IsKept` | No `userType` (shared mailboxes, synced accounts) | Mapped — absence must not exclude real senders |
| `MapUser_FlattensMailAndSmtpProxyAddresses` | mail, `SMTP:`/`smtp:`/`sip:` proxies | Both SMTP addresses, `sip:` ignored |
| `MapUser_UpnInANonMailDomain_IsNotASenderAddress` | UPN `user1@ad.corp.com`, mail `user1@corp.com` | Only the mail address; the on-prem AD sign-in suffix is no sender address |
| `MapUser_PrimaryAddressIsMail_NotTheUpn` | Same shape | `PrimaryOrFirstAddress()` reports the mail address |
| `MapUser_CarriesDisplayNameAndKind` | Ordinary member | Display name kept, `Kind = Mailbox` |
| `MapUser_WithoutId_IsDropped` | No object id | `null` |
| `MapUser_NoMailAndNoProxyAddresses_IsDropped` | Admin account / licence placeholder | `null` — not mail-enabled by any measure, so it can never be a sender |
| `MapUser_MailButNoProxyAddresses_IsKept` | Only `mail` set | Kept |
| `MapUser_ProxyAddressesButNoMail_IsKept` | Shared/room mailbox shape | Kept, with both proxy addresses |
| `MapUser_OnlyNonSmtpProxyAddresses_IsDropped` | Only `sip:` / `x500:` proxies | `null` — neither is a mail address |

---

### GraphClientProvider — client caching (`Services/GraphClientProviderTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `GetClient_SameOptions_ReturnsCachedInstance` | Two calls with identical options | Same `GraphServiceClient` instance (cache hit) |
| `GetClient_RotatedClientSecret_RebuildsClient` | Second call with a different `ClientSecret` | New instance (regression: rotation used to keep the stale credential until restart) |

---

### Worker (`Services/WorkerTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Worker_StopsGracefully_WhenCancelled` | Start then stop | No exception thrown |
| `Worker_DoesNotThrow_WhenStoppedImmediately` | Start then stop immediately | No exception thrown |
| `Worker_StopAsync_CompletesWithinTimeout` | Stop with 5 s cancellation token | Completes well within timeout |

---

### SecretIntegrityCheckService (`Services/SecretIntegrityCheckServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `AllSecretsDecryptable_NoNotification_LogsInformation` | All `ENC[...]` values decrypt with the key ring | No admin notification; `Information` log "all secrets decryptable" |
| `UndecryptableSecret_LogsError_AndNotifiesWithFieldPath` | One secret encrypted with a foreign key ring | `LogError` "cannot be decrypted" + `NotifyConfigDecryptionFailedAsync` called with `["GraphApi.ClientSecret"]` |
| `NoConfigFile_NoNotification` | Config file does not exist | No notification (nothing to verify) |
| `InvalidJson_NoNotification_LogsWarning` | Config file is not valid JSON | No notification; `Warning` log "not valid JSON" |
| `PlaintextSecret_LogsWarningNamingTheField` | `GraphApi.ClientSecret` stored unencrypted | `Warning` naming both "plaintext" and the field path — the log is the only channel that reports this |
| `PlaintextSecret_DoesNotSuppressTheUndecryptableCheck` | One plaintext secret **and** one undecryptable one | Both reported: `Warning` for the plaintext, `LogError` + notification for the undecryptable |
| `EncryptedSecretsOnly_LogsNoPlaintextWarning` | All secrets correctly `ENC[...]` | No plaintext warning — a false alarm would train operators to ignore it |

---

### GraphApiMonitoringService (`Services/GraphApiMonitoringServiceTests.cs`)

> The monitor reports the **current state** on every check and holds no notification state of its
> own — the repeat/recovery cadence lives in `AlertStateStore`. Asserting "notified once" here
> would test the wrong layer.

| Test | Scenario | Expected result |
|---|---|---|
| `Check_ProbeFails_ReportsOutageOnEveryCheck` | Probe throws on two consecutive checks | 2 outage reports, no restored report |
| `Check_ProbeRecovers_NotifiesRestored` | Probe fails, then succeeds | Restored notification fires |
| `Check_ProbeHealthy_ReportsHealthyStateAndNoFault` | Probe succeeds | Restored + permissions-restored reported (clears any alert from before a restart); no fault reported |
| `Check_GraphNotConfigured_DoesNotProbe` | Graph credentials missing | Probe never called |
| `Check_MissingMailReadWrite_ReportsGapWithRoleAndDetail` | Token lacks Mail.ReadWrite | `NotifyGraphPermissionsMissingAsync` with the role in both the role list and the detail text |
| `Check_SameGapTwice_ReportsBothTimesWithSameRoleKey` | Same permission gap on two checks | Both reported with an identical role list, so the alert store sees one condition |
| `Check_UserReadAll_RequiredOnlyWhenSenderValidationEnabled` | Token lacks User.Read.All | Gap reported only when sender validation is enabled |
| `Check_PermissionGapFixed_ReportsRestored` | Gap → all permissions granted | `NotifyGraphPermissionsRestoredAsync` fires only after the gap closes |
| `Check_PermissionGapWidens_ReportsChangedRoleSet` | 1 role missing → 3 roles missing | Two reports with different role sets (a changed condition, reported immediately) |

---

### GraphConnectivityProbe (`Services/GraphConnectivityProbeTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ParseRoles_TokenWithRoles_ReturnsThem` | JWT with `roles` claim | Role values extracted |
| `ParseRoles_TokenWithoutRolesClaim_ReturnsEmpty` | JWT without `roles` (no grants) | Empty list |
| `ParseRoles_GarbageInput_ReturnsEmpty` | Non-JWT strings | Empty list, no exception |

---

### GraphPermissions (`Services/GraphPermissionsTests.cs`)

> The shared definition of the Graph application permissions GraphMailer needs, used by the Entra
> setup wizard (grants them), the Graph monitor (alerts on gaps) and the ConfigTool (shows them).
> The set used to be written out separately per consumer and drifted apart in 1.5.0.

| Test | Scenario | Expected result |
|---|---|---|
| `Required_SenderValidationOff_IsDeliveryOnly` | Sender validation disabled | Only Mail.Send + Mail.ReadWrite required |
| `Required_SenderValidationOn_AddsUserAndDomainRead` | Sender validation enabled | User.Read.All and Domain.Read.All added |
| `Required_SenderValidationOnWithoutMailboxless_StillNeedsDomainRead` | Validation on, mailbox-less senders off | Domain.Read.All required, Group.Read.All not |
| `Required_AcceptMailboxlessSenders_AddsGroupRead` | Validation on + mailbox-less senders on | All five permissions required |
| `Required_MailboxlessWithoutValidation_IsDeliveryOnly` | Mailbox-less flag on, validation off | Delivery permissions only — the flag is never read, so no false alarm |
| `All_CoversEveryRequirableRole` | The wizard's superset vs. the maximal requirement | Superset contains every requirable role, so re-running the wizard closes any gap |
| `All_RoleIdsAreUniqueAndNonEmpty` | The wizard's role table | No blank and no duplicate Entra app-role id |
| `Missing_AllGranted_IsEmpty` | Token carries every required role | No gap reported |
| `Missing_GapPresent_NamesOnlyTheAbsentRoles` | Token carries 2 of 4 required roles | Exactly the two absent roles returned |
| `Missing_GrantedRolesInDifferentCase_CountAsGranted` | Roles claim in lower/upper case | Treated as granted (case-insensitive) |
| `Missing_ExtraRolesGranted_AreIgnored` | Token carries a role that is not required | No gap reported |
| `DetailList_NamesEachRoleWithItsPurpose` | One role formatted for the operator | `"Mail.ReadWrite (needed for attachments ≥ 3 MB)"` |
| `NameList_JoinsBareRoleNames` | Two roles formatted compactly | `"Mail.Send, Domain.Read.All"` |
| `Required_MailAccessScopedInExchange_DoesNotAskEntraForTheMailPermissions` | Sender validation on, mail access scoped in Exchange Online | Mail.Send and Mail.ReadWrite not required from Entra; User.Read.All and Domain.Read.All still are — Exchange RBAC for Applications grants the mail roles instead |
| `Missing_MailAccessScopedInExchange_TokenWithoutMailRoles_IsComplete` | Token without any role, validation off, mail access scoped | No gap reported — no false alarm about the deliberately removed roles |
| `Missing_NotScoped_TokenWithoutMailRoles_ReportsBoth` | Token without any role, validation off, not scoped | Mail.Send and Mail.ReadWrite reported, in that order |

---

### PortProbeRegistry (`Services/PortProbeRegistryTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IsProbeConnection_MarkedPortFromLoopback_ReturnsTrue` | Probe marked, loopback IP (v4/v6) | `true` — session logs demote to Debug |
| `IsProbeConnection_UnmarkedPort_ReturnsFalse` | Different port | `false` |
| `IsProbeConnection_NonLoopbackIp_ReturnsFalse` | Real client IP during probe window | `false` — real clients keep their log entry |
| `IsProbeConnection_ProbeWindowElapsed_ReturnsFalse` | Clock advanced past the window | `false` |

---

### TenantSenderDirectory (`Services/TenantSenderDirectoryTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ValidateAsync_NullReversePath_AlwaysValid_NoGatewayCall` | `MAIL FROM:<>` normalized to `"@"` | `Valid`, no Graph lookup |
| `ValidateAsync_AfterRefresh_UpnAndAliasAreValid` | Full sync cached UPN + alias | Both `Valid` (case-insensitive), no on-demand lookup |
| `ValidateAsync_SharedMailbox_AccountDisabled_IsValid` | Shared mailbox (`AccountEnabled=false`) | `Valid` — sign-in state is irrelevant for sending |
| `RefreshAsync_ReplacesCache_RemovedUserNoLongerResolves` | Second sync returns empty tenant | Cache swapped atomically, address no longer resolves |
| `ValidateAsync_CacheMiss_OnDemandHit_PopulatesCache` | Alias unknown to cache, Graph lookup finds user | `Valid`; all user addresses cached; exactly 1 gateway call |
| `ValidateAsync_UnknownSender_NegativeCached` | Graph confirms address does not exist | `Unknown` twice, second answer from negative cache (1 gateway call) |
| `ValidateAsync_GraphNotConfigured_Indeterminate_NoGatewayCall` | Graph credentials missing | `Indeterminate` without Graph call |
| `ValidateAsync_GatewayThrows_Indeterminate_SingleAdminNotification` | Graph throws on two consecutive lookups | `Indeterminate` both times, exactly 1 admin notification per outage |
| `TryResolveGraphUserKey_GroupSender_ReturnsFalse` | Address belongs to a mail-enabled group | `false` — a group object id is not a valid sendMail user key |
| `TryResolveSender_GroupSender_ReportsTheGroupKind` | Same address | `true`, id returned, `Kind = Group` so the caller can relay |
| `RefreshAsync_AddressOnBothAUserAndAGroup_KeepsTheMailbox` | Same address on a user and a group | The mailbox wins — only it has a usable sendMail user key |
| `ValidateAsync_UserMiss_FallsBackToTheGroupLookup` | On-demand lookup misses users, hits groups | `Valid` |
| `ToDomainSuffixes_AddsTheLeadingAt` | Two verified domains | Stored as `@domain`, so matching is the same exact-domain suffix compare as an allow-list entry |
| `ToDomainSuffixes_KeepsTheCoexistenceDomain` | `contoso.mail.onmicrosoft.com` | Kept — the domain that matters most in a hybrid tenant, and the one no sign-in name ever carries |
| `ToDomainSuffixes_IgnoresBlanksAndDeduplicates` | Blank entries and a case variant | One entry |
| `RefreshAsync_AcceptMailboxlessDisabled_StillQueriesDomains` | Option off | The domains endpoint is called anyway — the list shapes the directory, not just the opt-in |
| `PruneToMailDomains_DropsAddressesOutsideTheMailDomains` | Mailbox with an on-prem AD address alongside real ones | Only the addresses in tenant mail domains survive |
| `PruneToMailDomains_SubdomainIsNotTheParentDomain` | `@corp.com` vs. `user1@ad.corp.com` | The subdomain is not matched — same semantics as an `@domain` filter entry |
| `PruneToMailDomains_RecipientLeftWithNoAddress_IsDropped` | Object whose every address is on-prem | Recipient removed entirely |
| `PruneToMailDomains_NoDomainsKnown_PrunesNothing` | Empty domain list (missing permission) | Nothing pruned — filtering against an empty list would empty the directory |
| `PruneToMailDomains_MatchIsCaseInsensitive` | `y@CORP.com` vs. `@corp.com` | Kept |
| `RefreshAsync_OnPremAddress_IsNotAValidSender` | Sync of that mailbox | Real address `Valid`, on-prem address `Unknown` |
| `ValidateAsync_OnDemandHitOutsideTheMailDomains_IsNotAccepted` | Graph finds the object by its on-prem proxy address | `Unknown` — the lookup agrees with the sync instead of re-admitting it |
| `ValidateAsync_OnDemandHit_CachesOnlyTheUsableAddresses` | On-demand hit on a mixed-address mailbox | Only the usable address enters the cache |
| `RefreshAsync_DomainPermissionMissing_KeepsThePreviousDomainList` | Domains synced once, permission gone on the next sync | List kept and the warning names `Domain.Read.All` — dropping it would start rejecting public-folder senders |
| `ValidateAsync_UnknownAddressInAVerifiedDomain_ReturnsKnownDomain` | Unknown address at a verified tenant domain | `KnownDomain` — what a mail-enabled public folder looks like |
| `ValidateAsync_UnknownAddressInAForeignDomain_StaysUnknown` | Unknown address at an external domain | `Unknown` — external spoofing stays blocked |
| `ValidateAsync_SubdomainOfAVerifiedDomain_StaysUnknown` | `spoof@sub.corp.com` with `corp.com` verified | `Unknown` — exact domain match only |
| `ValidateAsync_NegativeCachedAddressInAVerifiedDomain_StillReportsKnownDomain` | Second call served from the negative cache | `KnownDomain` again, with only one Graph lookup |
| `RefreshAsync_GroupPermissionMissing_StillSyncsTheUserDirectory` | `AcceptMailboxlessSenders` on, group call returns 403 | Sync still succeeds and users validate — a missing add-on permission must not take sender validation down |
| `RefreshAsync_GroupPermissionMissing_ReportsTheMissingPermission` | Same | `Warning` names `Group.Read.All` and points at re-running the Entra setup |
| `RefreshAsync_GroupPermissionMissing_LogsErrorNamingThePermission` | Same, with `FakeLogger` | `Error` entry containing `Group.Read.All` — the operator's only signal for a grant only they can make |
| `RefreshAsync_GroupPermissionMissing_KeepsPreviouslyKnownGroups` | Groups synced once, permission gone on the next sync | Known groups are carried over and keep validating |
| `RefreshAsync_UserPermissionMissing_StillFailsTheWholeSync` | `User.Read.All` denied | `Success = false` — without the user directory there is nothing to validate against |
| `RefreshAsync_AllPermissionsPresent_ReportsNoWarning` | All three permissions granted | `Warning` is null |
| `Recipients_ListsEachRecipientOnce_NotOncePerAlias` | Two mailboxes, one with two addresses | 2 rows — the address-keyed cache is collapsed by object identity |
| `Recipients_IncludesGroupsWithTheirKind` | Users + one group synced | A row with `Kind = Group` |
| `Recipients_BeforeTheFirstSync_IsEmpty` | Directory never synced | Empty |
| `ValidateAsync_GraphRecoversAfterOutage_NotifiesAgainOnNextOutage` | Outage → recovery → second outage | 2 notifications total (flag reset on success) |
| `TryResolveGraphUserKey_Alias_ReturnsObjectId` | Alias of cached user | Returns the Graph object id |
| `TryResolveGraphUserKey_FeatureDisabled_ReturnsFalse` | Feature toggle off | `false` — send path unchanged |
| `RefreshAsync_Success_ReportsCounts` | Sync with 2 users / 3 addresses | Result has `Success=true`, counts for the status display |
| `RefreshAsync_GatewayThrows_ReportsFailureWithError` | Gateway throws | `Success=false`, error message in result |
| `RefreshAsync_IncludeGroupsDisabled_DoesNotQueryGroups` | Default options (`AcceptMailboxlessSenders = false`) | The group endpoint is never called — no Group.Read.All needed |
| `RefreshAsync_IncludeGroupsEnabled_GroupAddressesValidate` | `AcceptMailboxlessSenders = true`, group with primary + alias address | Both addresses validate as `Valid` |
| `RefreshAsync_IncludeGroupsEnabled_ReportsGroupCount` | 1 user (2 addresses) + 1 group (2 addresses) | `GroupCount = 1`, `AddressCount = 4` |
| `ValidateAsync_UnknownAddress_QueriesGroupsOnlyWhenIncludeGroupsIsOn` | On-demand lookup misses users, `AcceptMailboxlessSenders = false` | Group lookup is not attempted |

---

### SenderRouter — which mailbox a message is sent through (`Services/SenderRouterTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Resolve_RoutingDisabled_SendsDirectlyAsEnvelopeSender` | Feature off | Envelope sender used as Graph user key, no relay, no fallback |
| `Resolve_RoutingDisabled_IgnoresConfiguredRoutes` | Feature off, route configured | Route ignored — the toggle wins |
| `Resolve_ExplicitRoute_ExactAddress_RelaysThroughConfiguredMailbox` | Route `pf@corp.com` → `pfrelay@corp.com` | Relayed through that mailbox, no further fallback |
| `Resolve_ExplicitRoute_DomainWildcard_RelaysThroughConfiguredMailbox` | Route `@pf.corp.com` | Any address at that domain is relayed |
| `Resolve_ExplicitRoute_DoesNotMatchSubdomain` | Route `@corp.com`, sender `spoof@evil.corp.com` | No match — same exact-domain semantics as the allow lists |
| `Resolve_ExplicitRoute_IncompleteEntry_IsIgnored` | Route with a blank mailbox | Ignored — it has nowhere to send |
| `Resolve_KnownMailbox_SendsDirectlyAsObjectId` | Address resolves to a tenant mailbox | Direct send with the object id, relay carried as fallback |
| `Resolve_KnownGroup_IsRelayed_NeverUsesTheGroupObjectId` | Address resolves to a mail-enabled group | Relayed — `/users/{groupId}/sendMail` answers "Group Shard is used in non-Groups URI" |
| `Resolve_KnownGroup_WithoutRelayMailbox_FallsBackToEnvelopeSender` | Group sender, no relay configured | Previous behaviour, no relay claimed |
| `Resolve_UnknownSender_CarriesRelayAsFallback` | Unresolved sender | Direct attempt with the relay mailbox as safety net |
| `MarkMailboxUnavailable_NextResolve_RelaysWithoutTryingDirectlyAgain` | Sender learned to have no mailbox | Next message goes straight to the relay |
| `MarkMailboxUnavailable_IsCaseInsensitive` | Marked as `PF@corp.com`, resolved as `pf@CORP.com` | Still relayed |
| `MarkMailboxUnavailable_AfterTtlExpires_SendsDirectlyAgain` | `RelayCacheMinutes = 30`, clock advanced 31 min | Direct attempt again — the sender may have been given a mailbox |
| `MarkMailboxUnavailable_RoutingDisabled_RemembersNothing` | Feature off | Nothing is learned |
| `HasExplicitRoute_MatchingRoute_IsTrue` | Route `@pf.corp.com` | `true` for a covered address, `false` otherwise |
| `HasExplicitRoute_RoutingDisabled_IsFalse` | Feature off, route configured | `false` |

---

### SenderDirectorySyncService — startup config guard (`Services/SenderDirectorySyncServiceTests.cs`)

Guards a combination the ConfigTool prevents but a hand-edited `graphmailer.json` can still hold:
accepting senders that own no mailbox while no relay mailbox exists to deliver them. Those senders
pass MAIL FROM and are then bounced by Graph — a delayed NDR where a clean 550 during the SMTP
session was available. The log is the only place this surfaces.

| Test | Scenario | Expected result |
|---|---|---|
| `Warn_AcceptsMailboxlessSendersWithoutARelayMailbox_LogsWarning` | `AcceptMailboxlessSenders` on, routing off | `Warning` naming the option and the missing relay mailbox |
| `Warn_RoutingOnButMailboxBlank_LogsWarning` | Option on, routing on but the mailbox is blank | `Warning` naming the missing relay mailbox |
| `Warn_RelayMailboxConfigured_StaysSilent` | Option on, relay mailbox configured | No log entry — the combination is sound |
| `Warn_OptionNotSet_StaysSilent` | Plain sender validation | No log entry |
| `Warn_ValidationDisabled_StaysSilent` | Validation off, option on | No log entry — nothing is rejected at MAIL FROM anyway |

---

### SenderDirectorySnapshot (`Services/SenderDirectorySnapshotTests.cs`)

The file the service writes after every sync so the ConfigTool — a separate process — can show
what was recognised. Informational only: it must never disturb the sync, and a half-written or
corrupt file has to read back as "nothing yet".

| Test | Scenario | Expected result |
|---|---|---|
| `From_CarriesKindNameAddressesAndAliases` | Mailbox with one alias | Kind, display name, primary address and both addresses survive |
| `From_GroupsAreLabelledAsSuch` | A synced group | `Kind == "Group"` |
| `From_StampsTheGenerationTime` | Fixed clock | Timestamp round-trips |
| `From_SortsMailboxesBeforeGroupsThenByName` | Mixed, unordered input | Mailboxes first, then groups, each alphabetically — a stable view between syncs |
| `From_NotTruncated_ForAnOrdinaryTenant` | One recipient | `Truncated == false` |
| `SaveAndLoad_RoundTripsEveryField` | Mailbox + group written and read back | Every field, including the alias list |
| `TryLoad_MissingFile_ReturnsNull` | No file | `null` — the viewer shows "no sync yet" |
| `TryLoad_CorruptFile_ReturnsNullInsteadOfThrowing` | Truncated JSON (mid-write) | `null`, no exception |
| `Save_CreatesTheDirectoryWhenMissing` | Nested target path | File written |
| `From_CarriesTheDerivedMailDomains_Sorted` | Two domains, unordered | Carried, alphabetically — a stable view between syncs |
| `SaveAndLoad_RoundTripsTheDomains` | Snapshot with two domains | Both come back |
| `From_NoDomains_LeavesTheListEmptyRatherThanNull` | No domains | Empty list, not null |

---

### Service control exit codes — ConfigTool (`ConfigTool/ServiceControlExitCodeTests.cs`)

Which `sc.exe` exit codes count as "the command did what we wanted". The Restart button used to
discard these entirely and always report success, so a service that stopped and never came back
looked fine in the UI.

| Test | Scenario | Expected result |
|---|---|---|
| `IsStopAccepted_Success` | Exit 0 | Accepted |
| `IsStopAccepted_AlreadyStopped_IsFine` | 1062 `ERROR_SERVICE_NOT_ACTIVE` | Accepted — restarting a service that was already down is no error |
| `IsStopAccepted_RealFailures_AreRejected` (Theory) | Access denied, no such service, marked for deletion | Rejected |
| `IsStartAccepted_Success` | Exit 0 | Accepted |
| `IsStartAccepted_RequestTimeout_IsFine` | 1053 `ERROR_SERVICE_REQUEST_TIMEOUT` | Accepted — a slow start is settled by polling the state |
| `IsStartAccepted_AlreadyRunning_IsFine` | 1056 `ERROR_SERVICE_ALREADY_RUNNING` | Accepted — the SCM can still hold the previous process right after a stop |
| `IsStartAccepted_RealFailures_AreRejected` (Theory) | Access denied, no such service, logon failure | Rejected |
| `StopAndStart_DoNotShareTheirTolerances` | Each code against the other command | Rejected both ways — either would hide one half of a failed restart |
| `OemEncoding_DecodesGermanScOutput` | Bytes of German `sc.exe` output for error 1057 in code page 850 | Decoded to `"unzulässig für"` — redirected console output is in the OEM code page, not UTF-8 |
| `OemEncoding_UnknownCodePage_FallsBackToUtf8` | Code page 1 | `Encoding.UTF8`, no exception |

---

### SMTP connection limit fields — ConfigTool (`ConfigTool/SmtpConnectionLimitInputTests.cs`)

Reads the *Max connections* and *Max connections per address* fields of the SMTP page. Whatever the page saves must pass the service's `SmtpOptionsValidator` — a refused value keeps every listener down.

| Test | Scenario | Expected result |
|---|---|---|
| `Parse_ValuesInRange_AreKept` (Theory) | 200/50, 0/0, 10000/10000, 0/75 | Kept as entered — with no total limit (0) the per-address limit stands |
| `Parse_InvalidOrOutOfRange_FallsBackToTheDefaults` (Theory) | Empty, `null`, text, negative, above 10000 | 200 / 50 |
| `Parse_PerAddressAboveTotal_IsLoweredToTheTotal` | 20 / 50 | 20 / 20 — a per-address limit above the total could never be reached |
| `Parse_Result_AlwaysPassesTheServiceValidator` | Mix of empty, zero, invalid, boundary and far-out-of-range input pairs | Every parsed result passes `SmtpOptionsValidator` |

---

### CaptureWindowText — password capture button in the users list (`ConfigTool/CaptureWindowTextTests.cs`)

*Capture next password* stays open only for a limited time; the button text and tooltip in the SMTP users list say until when, and warn that any password is accepted while it is open.

| Test | Scenario | Expected result |
|---|---|---|
| `Label_CaptureOff_OffersCapture` | Capture off | "Capture" |
| `Label_SwitchedOnButNotSavedYet_HasNoEndTime` | Capture on, no end time yet (not saved) | "Capturing…" |
| `Label_WindowOpen_NamesTheLocalEndTime` | Window ends in 45 minutes | "Capturing until HH:mm" in local time |
| `Label_WindowEndsOnAnotherDay_IncludesTheDate` | Window ends in 30 hours | Label includes the local date `yyyy-MM-dd` |
| `Label_WindowPassed_SaysSo` | End time one minute ago | "Capture ended" |
| `Tooltip_WindowOpen_WarnsThatAnyPasswordIsAccepted` | Window open for another 10 minutes | Tooltip contains "ANY password" |
| `Tooltip_CaptureOff_NamesTheLengthOfTheWindow` | Capture off, 60-minute window | Tooltip contains "60 minutes" |
| `Tooltip_WindowPassed_ExplainsHowToReopen` | End time one minute ago | Tooltip says the window has "ended" (and how to switch capture off and on again) |

---

### Sender directory search — ConfigTool (`ConfigTool/SenderDirectorySearchTests.cs`)

Filter predicate of the read-only directory viewer. The grid holds up to 20,000 rows, so a filter
that silently misses a match defeats the point: the operator would conclude an address is not
synced when it is.

| Test | Scenario | Expected result |
|---|---|---|
| `Matches_EmptyQuery_KeepsEveryRow` (Theory) | Empty, whitespace, null | Every row stays |
| `Matches_DisplayName_IsFound` | Query matches the display name | Visible |
| `Matches_PrimaryAddress_IsFound` | Query matches the primary address | Visible |
| `Matches_Alias_IsFound` | Query matches only an alias | Visible — the alias is what the operator comes here to check |
| `Matches_IsCaseInsensitive` | Upper-case query | Visible |
| `Matches_SurroundingWhitespace_IsIgnored` | Query padded with spaces | Visible |
| `Matches_NoOccurrence_FiltersTheRowOut` | No field contains the query | Hidden |
| `Matches_NullFields_DoNotThrow` | All fields null | Hidden, no exception |
| `Matches_OnlyAliasesSet_StillSearchesThem` | Name and primary null, alias matches | Visible |

---

### SenderDirectoryStatus (`Services/SenderDirectoryStatusTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `SaveAndTryLoad_RoundTripsAllFields` | Save → TryLoad | All fields preserved |
| `TryLoad_MissingFile_ReturnsNull` | File absent | `null`, no exception |
| `TryLoad_CorruptFile_ReturnsNull` | Invalid JSON | `null`, no exception |

---

### LogFilesOptions — log file retention (`Configuration/LogFilesOptionsTests.cs`)

> The values the service hands to Serilog's file sinks for `LogFiles.RetentionDays` / `ErrorRetentionDays`.

| Test | Scenario | Expected |
|---|---|---|
| `Defaults_MatchTheFixedRetentionOfEarlierVersions` | New options | 7 and 30 days |
| `Defaults_LeaveSubjectAndRecipientsOutOfTheLog` | New options | `MessageDetails == false` |
| `TimeLimit_IsTheClampedNumberOfDays` | −5, 0, 1, 14, 3650, 99999 | Clamped to 1 – 3650 days |
| `FileCountLimit_AllowsFourSizeRolledFilesPerRetainedDay` | 0, 7, 30 | 4, 28, 120 files |

### ConfigService — secret decryption resilience (`Infrastructure/Config/ConfigServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Load_CorruptEncClientSecret_ReportsFailure_AndDoesNotThrow` | `GraphApi.ClientSecret` is an undecryptable `ENC[...]` | No throw; `DecryptionFailures = ["GraphApi.ClientSecret"]`; secret blank, `TenantId` still loaded |
| `Load_CorruptEncUserPassword_ReportsFailure_WithIndex` | One user with an undecryptable password | `DecryptionFailures` contains `Users[0]`; user still loaded, only password blank |
| `Load_CorruptEncSecondUser_LoadsFirstUser_AndReportsSecondIndex` | First user's password valid, second user's broken | First password decrypted; second blank; `DecryptionFailures` reports `Users[1]` |
| `Load_AllSecretsValid_HasNoDecryptionFailures` | All `ENC[...]` values decrypt | `DecryptionFailures` empty; secret decrypted |
| `UpdateDismissedRecommendations_WritesOnlyThatKey_LeavingEverythingElseUntouched` | Partial write while other sections and an unknown third-party key exist | Only `Recommendations.Dismissed` changes; banner and unknown key survive byte-identical |
| `UpdateDismissedRecommendations_DoesNotDisturbEncryptedSecrets` | Partial write on a config holding an `ENC[...]` secret | Ciphertext unchanged on disk and still decryptable — no decrypt/re-encrypt round-trip |
| `UpdateDismissedRecommendations_EmptyList_ClearsThePreviousSelection` | Empty list written over an existing dismissal | `doc.Recommendations.Dismissed` empty |
| `UpdateDismissedRecommendations_NoConfigFileYet_IsANoOp` | First run, no `graphmailer.json` on disk | No file created — a half-empty config would shadow the appsettings defaults |
| `UpdateDismissedRecommendations_ThenSave_KeepsTheDismissedIds` | Partial write, then a full `Save` of the reloaded document | Both the ids and the unrelated edit survive — the partial path and `Save` agree |
| `Backup_SaveThenLoad_RoundTripsValues_AndDecryptsPassword` | Save then load the `Backup` section | All fields round-trip; password written `ENC[...]` and decrypted back |
| `Load_OmittedScalar_TakesDefaultFromAppSettings_NotHardCodedLiteral` | Config omits a field; bundled `appsettings.json` carries a non-literal default | Loaded value comes from the appsettings overlay (single default source), not the code fallback |
| `Load_UserValue_OverridesAppSettingsDefault` | Config sets a field that also has an appsettings default | User value wins |
| `Load_DefaultsOverlay_DoesNotMaterialiseIntoRawSource` | Load a config that omits a section present in appsettings | Overlay feeds `Read*` but `RawSource` stays the untouched user document (Save round-trips cleanly) |
| `MergeDefaults_ObjectsRecurse_ScalarsAndArraysReplaced` | Merge a defaults object with a user object | Objects merge recursively; scalars/arrays replaced by the user value (empty user array overrides — no index-merge) |

---

### ConfigService — load, save and round-trip (`Infrastructure/Config/ConfigServiceTests.cs`)

`ConfigService` is how the ConfigTool reads and writes `graphmailer.json`. Load must fill gaps with defaults and keep keys it does not know; Save must protect secrets, write atomically and never lose those unknown keys. The tests use a real file in a temp folder and an ephemeral Data Protection key.

| Test | Scenario | Expected result |
|---|---|---|
| `Load_NoFile_ReturnsAllDefaults` | No `graphmailer.json` | Every section at its default (e.g. `MaxSizeBytes` 26 214 400, banner `GraphMailer`, polling 5 s, retention 7 days); lists empty; `RawSource` null |
| `Load_NoFile_FileExistsReturnsFalse` | No file | `FileExists == false` |
| `Load_FullConfig_ReadsAllSections` | File with GraphApi, Smtp, Certificate, MailQueue, Servers, whitelist/blacklist, allowed senders, blocked recipients, Users | Every value read; legacy `AuthRequired: true` becomes `AuthMode = "Required"` |
| `Load_MissingSection_ReturnsDefaultsForThatSection` | File with only `Smtp.Banner` | Banner read; all other sections at their defaults |
| `Load_PartialSection_MissingFieldsGetDefaults` | `MailQueue` with only `MessageExpirationHours = 48` | 48 read; the other `MailQueue` fields at their defaults |
| `Load_EmptyObject_ReturnsAllDefaults` | File contains `{}` | Defaults; `RawSource` set (the file exists) |
| `Load_NullSectionValues_TreatedAsDefaults` | `TenantId`/`ClientId` written as `null` | Both `null` |
| `Load_EncryptedClientSecret_DecryptedCorrectly` | `ClientSecret` stored as `ENC[...]` | Plaintext secret returned |
| `Load_PlaintextClientSecret_ReturnedAsIs` | `ClientSecret` in plaintext (initial setup) | Returned unchanged |
| `Load_EncryptedUserPassword_DecryptedCorrectly` | User password stored as `ENC[...]` | Plaintext password returned |
| `Load_MultipleEncryptedUsers_EachDecryptedIndependently` | Two users, each with its own `ENC[...]` password | Each user gets their own password back |
| `Load_UnknownTopLevelKey_AvailableInRawSource` | Unknown top-level section `FutureFeature` | Available in `RawSource` with its values |
| `Load_UnknownKeyInsideKnownSection_AvailableInRawSource` | Unknown `GraphApi.FutureField` | Known field read; unknown one kept in `RawSource` |
| `Load_InvalidJson_ThrowsConfigLoadException` | Malformed JSON | `ConfigLoadException` with "Invalid JSON" |
| `Load_EmptyFile_ThrowsConfigLoadException` | Zero-byte file | `ConfigLoadException` mentioning "empty" |
| `Load_WhitespaceOnlyFile_ThrowsConfigLoadException` | File with only spaces and line breaks | `ConfigLoadException` |
| `Load_TruncatedJson_ThrowsConfigLoadException` | JSON cut off mid-value | `ConfigLoadException` |
| `Load_JsonArrayRoot_ThrowsConfigLoadException` | Root is an array | `ConfigLoadException` mentioning "JSON object" |
| `Load_JsonStringRoot_ThrowsConfigLoadException` | Root is a string | `ConfigLoadException` |
| `Save_WritesValidJsonFile` | Save a document with GraphApi and Smtp values | File exists; values readable at the expected JSON paths |
| `Save_MailAccessScopedInExchange_SurvivesARoundTrip_AndDefaultsToOff` | Save a default document, then one with the flag on | Default loads as `false`; `true` is written and loaded back |
| `Save_AfterSave_FileExistsReturnsTrue` | Save a default document | `FileExists == true` |
| `Save_CreatesDirectoryIfNotExists` | Target folder does not exist yet | Folder and file created |
| `Save_WritesIndentedJson` | Save a default document | File contains line breaks (indented, readable by hand) |
| `Save_ClientSecret_EncryptedAsEncBlob` | Save a client secret | Written as `ENC[...]`; ciphertext decrypts to the original |
| `Save_UserPassword_WrittenAsHash` | Save an SMTP user password | Written with the `PasswordHash` prefix, plaintext absent; verifies against the right password only |
| `Load_HashedUserPassword_IsHandedOnAsItIs` | User password already a hash | Hash returned unchanged; no `DecryptionFailures` |
| `Save_PasswordStillEncryptedInTheFile_IsHashedOnTheNextSave` | Password still `ENC[...]` (left by a migration that ran without the key ring); Load then Save | Saved value is a hash of the decrypted password |
| `Save_NullClientSecret_WritesNullToJson` | `ClientSecret = null` | JSON value `null` |
| `Save_NullUserPassword_WritesNullToJson` | User with `Password = null` | JSON value `null` |
| `Save_NonSensitiveFields_NotEncrypted` | Save `TenantId` and thumbprint | Both written in plaintext |
| `Save_Atomic_NoTempFileAfterSuccessfulWrite` | Save once | Config file exists; no `*.tmp` file left in the folder |
| `Save_FileWaitingUnderTheOldTempName_IsNeitherUsedNorRenamed` | A file already sits at `graphmailer.json.tmp` (the pre-1.7.1 temp name) | That file stays untouched and the new config is saved — whoever created it first would otherwise own the config |
| `Save_PreservesUnknownTopLevelKeysFromRawSource` | Load a file with an unknown section, change the banner, save | Unknown section kept; banner updated |
| `Save_PreservesUnknownKeysInsideKnownSection` | Load a file with an unknown `GraphApi` key, set `ClientId`, save | Known, new and unknown keys all present |
| `RoundTrip_AllKnownFields_RestoredIdentically` | Load → Save → Load a file covering all sections | Every value restored; the plaintext user password comes back as a hash that verifies |
| `RoundTrip_RequireTlsConnectionLimitsAndCaptureWindow_AreKept` | Save `RequireTls` on one of two STARTTLS listeners, `MaxConnections`/`MaxConnectionsPerIp`, a capture end time | All values loaded back as saved; the other listener stays `false` |
| `Load_FileWithoutTheNewKeys_UsesTheDefaults` | File from before these keys existed | `RequireTls = false` (only the migration decides for an existing file), limits 200 / 50, no capture end time |
| `Save_RequireTlsOnAListenerThatIsNotStartTls_IsWrittenAsFalse` | `RequireTls = true` on a Plain listener | Loaded back as `false` — a stale flag must not come back to life when the mode changes again |
| `Save_CaptureSwitchedOff_DropsTheEndTime` | Capture off but an end time set | End time not kept |
| `SavedFile_BindsToTheServiceOptions` | Save listener, limits and two users, then bind the file with the plain options binder | `RequireTls`/`EnforcesStartTls`, limits and capture flag/end time arrive in the service options — the service reads the file through the binder, not `ConfigDocument` |
| `RoundTrip_EncryptedClientSecret_StableOverMultipleSaveCycles` | Save, then Load/Save twice more | Secret still decrypts to the original |
| `RoundTrip_UserPassword_HashedOnceAndThenLeftAlone` | Save a password, load, save again | Second save writes the identical hash — a new salt every save would look like a password change |
| `RoundTrip_UnknownTopLevelKey_SurvivesMultipleSaveCycles` | Unknown top-level key, two Load/Save cycles | Key still present |
| `RoundTrip_EmptyArrays_RemainEmpty` | Save empty whitelist and user list | Both load back empty |

---

### Configuration loading — missing config directory (`Infrastructure/Encryption/ConfigurationBuilderExtensionsTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `AddEncryptedJsonFile_MissingDirectory_CreatesItAndDoesNotThrow` | Build config with `reloadOnChange` on a config dir that does not exist yet (fresh install) | No throw; the watched config directory is created (regression for the fresh-install service-start crash) |

---

### SettingDefaults — one default per setting (`Infrastructure/Config/SettingDefaultsTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ConfigDocument_and_options_have_the_same_defaults` | 13 `ConfigDocument` sections against their `*Options` class, every same-named simple property (13 cases) | Equal defaults, and at least one shared property per section |
| `Monitoring_defaults_match_the_monitoring_options` | Monitoring section against the four monitoring options classes (renamed properties) | Equal defaults |
| `Appsettings_values_match_the_options_defaults` | Every value in the shipped `appsettings.json` for those sections (13 cases) | Equal to the options default — the file a fresh install starts with says what the code says |

---

### DefaultConfiguration — shared first-run array defaults (`Infrastructure/Config/DefaultConfigurationTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Servers_AreIndustryStandard_25_465_587_AllEnabled` | Default listeners | Ports 25, 465, 587, all `Enabled` |
| `Servers_ModesAndAuth_MatchProtocolConventions` | Default listener modes/auth | 25 Plain/None, 465 Tls/Optional, 587 StartTls/Optional |
| `IpWhitelist_CoversPrivateRanges` | Default whitelist | RFC1918 + loopback + IPv6 ULA/link-local CIDRs |
| `IpWhitelistComments_HaveAnEntryForEveryWhitelistRange` | Whitelist comments | Every default whitelist entry has a non-empty comment |
| `Servers_OnlyTheStartTlsListener_RequiresTls` | Default listeners | 587 `RequireTls = true`; 25 and 465 `false` — implicit TLS is always encrypted, the flag is for STARTTLS |

---

### SelfSignedSmtpCertificate — in-memory creation (`Infrastructure/Certificates/SelfSignedSmtpCertificateTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `CreateSelfSigned_HasExpectedSubjectAndPrivateKey` | Build the self-signed cert | CN `GraphMailer SMTP`, has a private key, RSA-2048 |
| `CreateSelfSigned_HasServerAuthenticationEku` | Build the self-signed cert | EKU contains Server Authentication (`1.3.6.1.5.5.7.3.1`) |
| `CreateSelfSigned_HasSanWithLocalhostAndMachineName` | Build the self-signed cert | SAN contains `localhost` and the machine name |
| `CreateSelfSigned_IsValidForTwoYears_NotTen` | Build the self-signed cert | Remaining lifetime between 700 and 825 days; `ValidityYears == 2` — several TLS clients refuse server certificates valid for longer |

---

### FirstRunProvisioner — seed config on fresh install (`Infrastructure/Config/FirstRunProvisionerTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `EnsureProvisioned_NoFile_LeavesSubjectAndRecipientsOutOfTheLog` | No `graphmailer.json` | Seeded file is at the current schema (no migration runs) and `Logging.MessageDetails == false` |
| `EnsureProvisioned_NoFile_SeedsListenersWhitelistAndCert` | No `graphmailer.json`; cert step returns a subject | File seeded with 25/465/587 listeners, private-range whitelist (+comments), and bound `Certificate.SubjectName` |
| `EnsureProvisioned_CertUnavailable_StillSeedsButLeavesSubjectUnset` | No file; cert step returns null (e.g. non-elevated) | Listeners/whitelist seeded; `SubjectName` left null (runtime plain fallback applies) |
| `EnsureProvisioned_ExistingFile_IsNoOp` | `graphmailer.json` already exists | No-op; existing content untouched, no listeners seeded |
| `EnsureProvisioned_CertificateAvailable_ClosesTlsListenersWithoutItAndRequiresStartTls` | No file; cert step returns a subject | `Certificate.FailClosed = true`; port 587 `RequireTls = true` |
| `EnsureProvisioned_CertificateCouldNotBeMade_KeepsThePlainFallback` | No file; cert step returns null | `SubjectName` null, `FailClosed = false` — fail-closed without a certificate would leave only port 25 with no hint why |
| `EnsureProvisioned_ExistingFile_IsNotMadeStricter` | Existing file with a StartTls listener without `RequireTls` | Listener stays `RequireTls = false`; `FailClosed` stays `false` |

---

### SmtpRelayService — listener selection & validation (`Services/SmtpRelayServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `SelectActiveListeners_ExcludesDisabledEntries` | Mixed enabled/disabled listeners | Only enabled ports returned (disabled never started) |
| `SelectActiveListeners_AllEnabled_ReturnsAll` | All listeners enabled | All returned |
| `SelectActiveListeners_AllDisabled_ReturnsEmpty` | All listeners disabled | Empty (relay inactive) |
| `SelectStartableListeners_InvalidPort_IsSkippedAndLoggedAsError` | Ports `0` and `70000` between a valid `25` | Only port 25 returned; `LogError` per skipped listener (regression: an invalid port used to crash the whole service) |
| `SelectStartableListeners_DuplicatePort_FirstEntryWinsSecondIsSkipped` | Two listeners on port 587 | First kept, second skipped with `LogError` |
| `SelectStartableListeners_AllValid_ReturnsAllWithoutLogging` | Three valid, distinct ports | All returned, nothing logged |
| `EffectiveMaxMessageSize_AboveIntMax_ClampsAndWarns` | `MaxSizeBytes` > `int.MaxValue` (~2 GB) | Clamped to `int.MaxValue` with a Warning (advertised SIZE differs from config) |
| `EffectiveMaxMessageSize_WithinRange_PassesThroughSilently` | Default 25 MB value | Passed through unchanged, no log |
| `EffectiveSslProtocols_Tls13CapableHost_OffersTls12And13` | Host is Windows 11 / Server 2022 or newer | `Tls12 \| Tls13` — SmtpServer's endpoint default (`Tls12` alone) is overridden |
| `EffectiveSslProtocols_HostWithoutTls13_OffersTls12Only` | Older Windows build (Schannel without TLS 1.3) | `Tls12` — no protocol flag its Schannel does not know |
| `EffectiveSslProtocols_NeverOffersAnythingBelowTls12` (Theory) | Both host capabilities | No SSL 2/3, TLS 1.0/1.1 bit ever set — the 1.2 floor is why the OS default (`SslProtocols.None`) is not used |
| `EffectiveSslProtocols_OnThisHost_MatchesItsOsCapability` | Parameterless overload vs. the build-number probe | Both agree — guards the OS check itself |
| `ClosingReply_Idle_Is421WithBannerAndSeconds` | Idle limit, banner `relay.example`, 300 s | `421 4.4.2 relay.example Timeout: no command for 300 seconds, closing connection` |
| `ClosingReply_Session_Is421WithBannerAndSeconds` | Session limit, 600 s | `421 4.4.2 … Session time limit of 600 seconds reached …` — 421 (retry later), not the library's 221 |
| `SessionTimeouts_BackstopIsOneMinuteAfterTheSessionLimit` | 300 / 600 s | Library limits set to 660 s, so the watchdog always acts first |
| `DescribeIdleTimeout_NamesSecondsAndSetting` | 300 s | Reason names `300 s` and `Smtp.IdleTimeoutSeconds` |
| `DescribeCancellation_SessionLimit_NamesSecondsAndSetting` | Not stopping, 600 s | Reason names `600 s` and `Smtp.SessionTimeoutSeconds` |
| `DescribeCancellation_ServiceStopping_SaysSo` | Service stopping | `service stopping` |

---

### AMSI interop — DLL search path (`Infrastructure/Security/Amsi/AmsiNativeMethodsTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `EveryAmsiImport_PinsTheDllSearchPathToSystem32` | Reflection over every `DllImport` in `AmsiNativeMethods` | Each carries `[DefaultDllImportSearchPaths(System32)]` — `amsi.dll` is not a KnownDLL, so a planted copy next to the EXE would otherwise disable the scan and run as SYSTEM |

---

### ConfigService — SenderValidation (`Infrastructure/Config/ConfigServiceSenderValidationTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Load_NoFile_SenderValidationDefaults` | No config file | `Enabled=false`, `RefreshIntervalMinutes=60`, `FailClosed=false` |
| `RoundTrip_SenderValidation_PreservesAllValues` | Save → Load with non-default values | All values preserved |
| `Save_WritesSectionNameMatchingServiceOptions` | Save with feature enabled | JSON contains `"SenderValidation"` section with `RefreshIntervalMinutes` |

---

### Backup page validation rules — ConfigTool (`ConfigTool/BackupPasswordRuleTests.cs`)

Validation rules of the Backup page (`BackupPage.ValidatePasswordRule` /
`ValidateEmailBackupRule`): an enabled schedule without a password would silently never run
(the service pauses it with only a log warning), and enabled email backups without a
recipient are silently skipped by the service. Both block Save.

| Test | Scenario | Expected result |
|---|---|---|
| `EnabledSchedule_NoPassword_IsAnError` | Schedule on, both password fields empty | Error "required for scheduled backups" (regression: was saveable without any hint) |
| `DisabledSchedule_NoPassword_IsValid` | Schedule off, no password | No error (manual backups enforce the password themselves) |
| `EnabledSchedule_ValidPassword_IsValid` | Schedule on, valid matching password | No error |
| `TooShortPassword_IsAnError_RegardlessOfSchedule` (Theory) | Password below 8 characters | "at least" error, schedule state irrelevant |
| `MismatchedConfirmation_IsAnError_RegardlessOfSchedule` (Theory) | Password ≠ confirmation | "do not match" error, schedule state irrelevant |
| `EmailBackupsEnabled_NoRecipients_IsAnError` | Email backups on, empty recipient list | Error "at least one recipient" (regression: the service silently skips the email step in this state) |
| `EmailBackupsEnabled_NoSender_IsAnError_PointingToTheNotificationsPage` | Email backups on, recipient present, no notification sender | Error naming the Notifications page (the cross-page dependency was otherwise invisible) |
| `EmailBackupsEnabled_RecipientAndSenderPresent_IsValid` | Email backups on, recipient + sender configured | No error |
| `EmailBackupsDisabled_NothingElseMatters_IsValid` | Email backups off | No error regardless of recipients/sender |

---

### User dialog password boxes — ConfigTool (`ConfigTool/UserPasswordInputTests.cs`)

A saved SMTP user password is now a hash and cannot be shown, so editing a user starts with empty password boxes: left empty they keep the saved password, filled in they replace it.

| Test | Scenario | Expected result |
|---|---|---|
| `IsStored_Hash_IsTrue_TypedPassword_IsFalse` | A `PasswordHash` value, a typed password, `""`, `null` | Only the hash counts as stored |
| `Validate_EmptyBoxes_AreFineOnlyWhenAPasswordIsSaved` | Both boxes empty, with and without a saved password | No message with a saved one; `"Password is required."` without — empty boxes mean "keep", which needs something to keep |
| `Validate_ATypedPassword_IsCheckedAsBefore_EvenWhenOneIsSaved` (Theory) | `short`/`short`, mismatched pair, empty password with only the confirm box filled; each with and without a saved password | "at least 8 characters" / "do not match" / "is required", the same either way — a saved password does not loosen the rules for a new one |
| `Validate_GoodPassword_IsFine` | 11-character password typed twice | No message |
| `Result_NothingTyped_KeepsTheSavedPassword` | Empty box, saved hash | The saved hash is handed back |
| `Result_SomethingTyped_ReplacesIt` | New password typed, saved hash | The typed password |
| `Result_NothingSaved_HandsBackWhatWasTyped` | New password typed, nothing saved | The typed password |

---

### Sender address rule — ConfigTool (`ConfigTool/SenderAddressRuleTests.cs`)

Cross-page rule (`SenderAddressRule`): Graph app-only auth has no fallback account, so a
missing sender silently disables admin notifications, NDRs, scheduled reports and emailed
backups. The rule feeds the inline error on the Notifications page and the save-time gate.

| Test | Scenario | Expected result |
|---|---|---|
| `NoSender_WithAdminNotificationsEnabled_IsAnError` | Sender empty, admin notifications on with recipients | Error naming "admin notifications" |
| `NoSender_WithNdrEnabled_IsAnError` | Sender empty, NDR on | Error naming "non-delivery reports" |
| `NoSender_WithReportEnabled_IsAnError` | Sender null, scheduled report on | Error naming "scheduled reports" |
| `NoSender_WithEmailedBackups_IsAnError` | Sender whitespace, backup email on | Error naming "emailed backups" |
| `NoSender_AllDependentsListed` | Sender empty, all four features active | Error lists every dependent feature |
| `NoSender_NothingDependsOnIt_IsValid` | Fresh install: nothing depends on the sender | No error |
| `InvalidSenderFormat_IsAnError_EvenWithoutDependents` | `not-an-email`, no dependents | Format error (a typo'd address must not be persisted) |
| `ValidSender_WithAllDependents_IsValid` | Valid address, all features active | No error |
| `DocumentOverload_CoversTheCrossPageBackupEmailDependency` | ConfigDocument with Backup.EmailEnabled only | Error — the overload sees the Backup page's toggle |
| `DocumentOverload_MasterSwitchOff_LetsTheSenderBeCleared` | Master switch off, recipients still listed, NDR/backup-email off | No error — **regression**: the rule used to key off the recipient list alone, so the sender could not be cleared without first emptying the list |
| `DocumentOverload_MasterSwitchOnWithRecipients_StillRequiresASender` | Master switch on, recipients present, no sender | Error naming "admin notifications" |
| `DocumentOverload_MasterSwitchOnWithoutRecipients_DoesNotRequireASender` | Master switch on, no recipients | No error — nothing can be sent without a recipient |

---

### DataProtection — config protector lifetime (`Infrastructure/Encryption/DataProtectionExtensionsTests.cs`)

Regression for the ConfigTool save failure: `BuildConfigProtector` must keep its backing
ServiceProvider alive, or `Protect()` throws "An error occurred while trying to encrypt the
provided data" (disposed provider). Also pins the key-ring contract: registry-only, no file
fallback — an unreachable ring throws `KeyRingUnavailableException` rather than diverging
silently. Windows-only. (3 tests)

| Test | Scenario | Expected result |
|---|---|---|
| `BuildConfigProtector_CanProtectAfterReturn_NotOnlyUnprotect` | Build the protector, then `Protect` → `Unprotect` | Round-trips (regression: `Protect` used to throw after the provider was disposed) |
| `BuildConfigProtector_TwoInstances_ShareTheSameKeyRing` | Two independently built protectors (service + ConfigTool) | A value encrypted by one decrypts with the other |
| `KeyRingUnavailableException_PreservesMessageAndInnerCause` | Construct the exception with a message + inner cause | Both survive, so the ConfigTool message and the service log stay actionable |

---
### Sender Routing card — ConfigTool (`ConfigTool/SenderRoutingAdvisorTests.cs`)

`SenderRoutingAdvisor` decides what the Sender Routing card on the Access Control page says:
the status chips of *Routes* and *Relay mailbox*, the relay mailbox error, whether *Accept groups…*
is available, and the summary *How a sender is routed with these settings*. It mirrors
`SenderRouter.Resolve`: a routed sender goes through the route's own mailbox, the relay mailbox
only catches senders without a route. (9 tests)

| Test | Scenario | Expected result |
|---|---|---|
| `RoutesOnly_RelayMailboxIsNotRequired` | Routing on, one route, no relay mailbox | No error, relay chip "Off — routes only" — **regression**: the card used to call the relay mailbox required |
| `NoRouteAndNoRelay_AsksForOneOfThem` | Routing on, no route, relay blank | Error asking for a route or a relay mailbox, warn chip |
| `RoutingOff_RaisesNoError` | Master switch off | No error, single summary line "Routing is off" |
| `InvalidRelayMailbox_IsAnErrorEvenWithRoutes` | Routes present, relay `not-an-address` | Format error, relay unusable |
| `AcceptOption_NeedsAUsableRelayMailbox` | Routes without relay / routing off / relay set | Accept option available only with routing on and a valid relay mailbox |
| `AcceptHint_SaysWhenValidationIsOff` | Relay set, sender validation off | Hint says the option has no effect |
| `Summary_RoutesAndRelayWithAcceptance_DescribesAllThreeWays` | Route + relay + accept, validation on | Route → its mailbox; other groups → accepted, then relay; everyone else → own mailbox with relay fallback |
| `Summary_RoutesOnly_GroupsWithoutRouteAreRejectedAtMailFrom` | Route, no relay, validation on | Unrouted groups rejected at MAIL FROM, no fallback mentioned |
| `Summary_AcceptRequestedWithoutRelay_IsTreatedAsOff` | Accept flag still set, relay empty | Summary never claims groups are accepted |

---
### SendAs script generator — ConfigTool (`ConfigTool/SendAsScriptGeneratorTests.cs`)

The Exchange Online PowerShell script the ConfigTool hands to the admin. Graph can neither grant
nor read SendAs, so this script is the only way the permission gets set — it has to be correct on
its own, because it is copied out of the tool and run by hand against a live tenant.

| Test | Scenario | Expected result |
|---|---|---|
| `Generate_SetsTheRelayMailboxAsTheTrustee` | Relay `svc-relay@corp.com` | `$Relay = 'svc-relay@corp.com'` |
| `Generate_GrantsSendAsAndNothingElse` | Any variant | `-AccessRights SendAs`, never `FullAccess` — SendAs alone suffices when sending via `/users/{relay}` |
| `Generate_ChecksTheExistingPermissionFirst_SoItStaysReRunnable` | Any variant | `Get-RecipientPermission` guard before `Add-RecipientPermission`, which errors out on a repeat |
| `Generate_SkipsRecipientsOutsideTheAcceptedDomains` | Any variant | Fetches `Get-AcceptedDomain` up front and skips recipients outside it with one readable line — Exchange refuses those per object, and most mail users are in that group |
| `Generate_ChecksTheExternalAddressToo_NotJustThePrimaryOne` | Any variant | Both addresses are checked — a mail user's primary address can be accepted while the external one it forwards to is not, and Exchange rejects the grant over that second one |
| `Generate_StripsTheProxyAddressPrefixBeforeReadingTheDomain` | Any variant | `ExternalEmailAddress` comes back as `SMTP:user@example.com` |
| `Generate_SilencesExchangesOwnWarnings` | Any variant | `-WarningAction SilentlyContinue` on the cmdlets — Exchange repeats its consistency complaint verbatim next to the failure the script already reports |
| `Generate_SurvivesOneInconsistentObject` | Any variant | A per-object `catch`: a group Exchange reports as corrupt must not stop the remaining ones |
| `Generate_SurvivesARecipientTypeThatCannotBeListed` | Any variant | A per-type `catch` — `Get-MailPublicFolder` fails outright where public folders live on-premises |
| `Generate_SuppressesTheCmdletOutput_SoTheReadbackIsTheOnlyTable` | Any variant | `Add-RecipientPermission … \| Out-Null` |
| `Generate_ReportsASummary` | Any variant | Granted / already in place / skipped / failed counts |
| `Generate_EndsWithAReadbackOfWhatIsActuallyGranted` | Any variant | Closes with `Get-RecipientPermission -Trustee $Relay` — the only confirmation Graph cannot give |
| `Generate_MentionsTheReplicationDelay` | Any variant | Header warns about the up-to-one-hour Exchange replication delay |
| `Generate_StampsVersionAndTimestamp` | Fixed clock + version | Both appear in the header |
| `GenerateForAllObjects_CoversAllThreeSenderTypes` | All-objects variant | `Get-DistributionGroup`, `Get-MailPublicFolder`, `Get-MailUser` loops |
| `GenerateForAllObjects_CoversEveryGroupTypeExchangeSplitsApart` | Any variant | `Get-UnifiedGroup` and `Get-DynamicDistributionGroup` are enumerated too — `Get-DistributionGroup` returns neither, and a Microsoft 365 group is what a Team is |
| `GenerateForAllObjects_HasNoHardCodedObjectList` | All-objects variant | No `$Objects` array — later objects are picked up on a re-run |
| `GenerateForObjects_ListsExactlyTheGivenObjects` | Two addresses | Both appear in `$Objects`, iterated by `Grant-SendAs` |
| `GenerateForObjects_ResolvesEachEntryAndReportsUnknownOnes` | Selected variant | `Get-Recipient` per entry, a warning for one that does not exist |
| `Generate_BracesAndParenthesesAreBalanced` (Theory) | Both variants | Balanced — the script is run by hand, so a syntax error would only surface at the admin's prompt |
| `GenerateForObjects_DoesNotEnumerateTheWholeTenant` | Selected variant | No `Get-DistributionGroup` |
| `GenerateForObjects_TrimsBlankAndDuplicateEntries` | Blanks + a case-variant duplicate | One entry, no empty literals |
| `GenerateForObjects_EscapesQuotesInAnAddress` | `o'brien@corp.com` | `'o''brien@corp.com'` — a quote must not break out of the PowerShell literal |
| `GenerateForAllObjects_EscapesQuotesInTheRelayMailbox` | `o'relay@corp.com` | `$Relay = 'o''relay@corp.com'` |

---


### Mailbox scope script generator — ConfigTool (`ConfigTool/MailboxScopeScriptGeneratorTests.cs`)

Builds the Exchange Online PowerShell script that limits the app registration's Mail.Send and Mail.ReadWrite to the direct members of one group (RBAC for Applications). The limit only holds once the tenant-wide grants are removed in Entra ID, which the script tells the admin to do instead of doing it.

| Test | Scenario | Expected result |
|---|---|---|
| `Generate_NamesTheAppTheGroupAndBothMailRoles` | Client id with surrounding spaces, group address, version, fixed time | Trimmed `$AppId`, `$ScopeGroup`, both `Application Mail.Send` / `Application Mail.ReadWrite` roles, a `New-ManagementScope` with a `MemberOfGroup` filter, and the "Generated … UTC by GraphMailer ConfigTool …" line |
| `Generate_SaysThatEntraStillHasToBeChanged` | Any input | Says "The limit is NOT in effect yet" and to remove Mail.Send and Mail.ReadWrite; contains no `Remove-MgServicePrincipalAppRoleAssignment` — the script changes nothing in Entra ID |
| `Generate_NoGroupYet_LeavesAPlaceholder` | Blank group | `$ScopeGroup = 'graphmailer-senders@contoso.com'` |
| `Generate_QuoteInAGroupName_CannotEndTheString` | Group `o'brien@contoso.com'; Remove-Mailbox x; '` | Every `'` doubled inside the single-quoted literal — the injected command stays text |

---

### RestartSnapshot — restart badge (`ConfigTool/RestartSnapshotTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Of_SameSettings_ReturnsSameFingerprint` | Two equal documents | Same fingerprint |
| `Of_SettingReadAtStartChanged_ReturnsDifferentFingerprint` (Theory) | Each of banner, size limit, both SMTP timeouts, certificate subject and fail-closed, mail folder, polling interval, both log retentions, listener port, listener enabled, listener added | Fingerprint changes |
| `Of_LogLevelChanged_ReturnsSameFingerprint` | Log level changed (hot-reloaded) | Same fingerprint |
| `Of_ListenersInOtherOrder_ReturnsSameFingerprint` | Same listeners in reverse order | Same fingerprint |

---

### DecryptionFailureMap — ConfigTool (`ConfigTool/DecryptionFailureMapTests.cs`)

Maps `ConfigDocument.DecryptionFailures` paths to the UI elements that flag undecryptable secrets inline.

| Test | Scenario | Expected result |
|---|---|---|
| `UserPasswordIndex_UserPath_ReturnsIndex` (Theory) | `Users[0].Password`, `Users[12].Password` | Returns 0 / 12 |
| `UserPasswordIndex_NonUserPasswordPath_ReturnsNull` (Theory) | `GraphApi.ClientSecret`, `Users[].Password`, `Users[0].Username`, `""` | `null` |
| `HasGraphApiFailure_WhenClientSecretPresent_ReturnsTrue` | Paths include `GraphApi.ClientSecret` | `true` |
| `HasGraphApiFailure_WhenOnlyUserPasswords_ReturnsFalse` | Only `Users[i].Password` paths | `false` |
| `HasUserFailure_WhenUserPasswordPresent_ReturnsTrue` | Paths include `Users[3].Password` | `true` |
| `HasUserFailure_WhenOnlyGraphSecret_ReturnsFalse` | Only `GraphApi.ClientSecret` | `false` |

---

### GraphPermissionCheckService — ConfigTool (`ConfigTool/GraphPermissionCheckServiceTests.cs`)

Reads the permissions actually granted to the app registration (app-only token → `roles` claim), so
the Graph API page and the System Health grid show the same gap the service mails about. Only the
paths that need no tenant are covered here; acquiring a real token belongs to the live tests.

| Test | Scenario | Expected result |
|---|---|---|
| `Check_NoTenantId_IsUnknownWithReason` | Tenant ID missing | `Unknown` + reason naming Tenant ID — never a reported gap |
| `Check_NoClientId_IsUnknownWithReason` | Client ID blank | `Unknown` + reason naming Client ID |
| `Check_NoSecretAndNoCertificate_IsUnknownWithReason` | Neither credential configured | `Unknown` + reason naming the certificate |
| `Check_CertificateNotInstalled_IsUnknownAndDoesNotThrow` | Thumbprint matches no installed cert | `Unknown` with the failure as reason; no exception escapes into the page |

---

### EmailValidation — ConfigTool (`ConfigTool/EmailValidationTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IsValidRecipient_ValidAddresses_ReturnTrue` (Theory) | `jane.doe@contoso.com`, `ops@corp.com`, `a.b.c@sub.domain.co.uk`, spaced input | `true` |
| `IsValidRecipient_InvalidAddresses_ReturnFalse` (Theory) | empty/whitespace/null, `not-an-email`, `missing@domain` (no TLD dot), display-name form | `false` |

---

### AddressPatternValidator — Access Control address lists (`ConfigTool/AddressPatternValidatorTests.cs`)

Checks an entry before the Access Control page adds it to the sender/recipient allow or block list: format (`user@domain` or `@domain`, the shapes `MailAddressFilter` matches), duplicates, redundant entries in the same list, and conflicts with the opposite list, where block always wins. `@domain` covers that exact domain only, never its subdomains, and the validator must agree with the service on that.

| Test | Scenario | Expected result |
|---|---|---|
| `IsValidPattern_ValidInput_ReturnsTrue` (Theory) | `user@domain.com`, mixed case, `u@sub.domain.co.uk`, `@domain.com`, `@sub.domain.co.uk` | `true` |
| `IsValidPattern_InvalidInput_ReturnsFalse` (Theory) | Empty, whitespace, `domain.com` without `@`, `*@domain.com`, `*`, `nodomain`, `@`, `user@`, `@.com`, `user @domain.com` | `false` — wildcards are not supported, and a pattern needs a domain |
| `Validate_EmptyPattern_ReturnsError` | Whitespace only | "must not be empty" |
| `Validate_InvalidFormat_ReturnsFormatError` (Theory) | `domain.com`, `*`, `*@domain.com` | "not a valid address or pattern" — `*` wildcards are not supported |
| `Validate_ExactDuplicate_ReturnsAlreadyInListError` | `user@domain.com` already in the same list | "already in the list" |
| `Validate_DuplicateCaseInsensitive_ReturnsAlreadyInListError` | `User@Domain.COM` while `user@domain.com` is listed | "already in the list" — comparison ignores case |
| `Validate_DomainWildcardDuplicate_ReturnsAlreadyInListError` | `@domain.com` already in the same list | "already in the list" |
| `Validate_ExactAddressWhenDomainWildcardPresent_ReturnsRedundancyError` | `user@domain.com` while `@domain.com` is in the same list | "Redundant" — the wildcard already covers it |
| `Validate_DomainWildcardWhenExactAddressPresent_IsNotRedundant` | `@domain.com` while `user@domain.com` is in the same list | No error — the wildcard is broader |
| `Validate_AllowExact_WhenExactIsBlocked_ReturnsConflictError` | Allow `user@domain.com`, same address on the block list | Error naming the block list and "takes precedence" |
| `Validate_AllowExact_WhenDomainWildcardIsBlocked_ReturnsConflictError` | Allow `user@domain.com`, `@domain.com` blocked | "are blocked" … "no effect" |
| `Validate_AllowDomainWildcard_WhenSameDomainWildcardIsBlocked_ReturnsConflictError` | Allow `@domain.com`, `@domain.com` blocked | Error naming the block list and "takes precedence" |
| `Validate_AllowExact_WhenDifferentDomainBlocked_ReturnsNull` | Allow `user@domain.com`, `@other.com` blocked | No error |
| `Validate_AllowDomainWildcard_WhenExactAddressOfThatDomainBlocked_ReturnsNull` | Allow `@domain.com`, `user@domain.com` blocked | No error — means "allow the domain except that address" |
| `Validate_BlockDomainWildcard_WhenExactAllowedAddressExists_ReturnsConflictError` | Block `@domain.com`, `user@domain.com` allowed | "make the following allow entries ineffective", lists `'user@domain.com'` |
| `Validate_BlockDomainWildcard_WhenSameDomainWildcardAllowed_ReturnsConflictError` | Block `@domain.com`, `@domain.com` allowed | Same error, lists `'@domain.com'` |
| `Validate_BlockDomainWildcard_MultipleAffectedAllowEntries_ListsAll` | Block `@domain.com`, four allowed addresses at that domain | Message lists three and ends with "+1 more" |
| `Validate_BlockDomainWildcard_WhenOnlyOtherDomainAllowed_ReturnsNull` | Block `@domain.com`, only `user@other.com` allowed | No error |
| `Validate_BlockExactAddress_WhenDomainWildcardAllowed_ReturnsNull` | Block `user@domain.com`, `@domain.com` allowed | No error — other addresses of the domain still get through |
| `Validate_BlockExactAddress_WhenSameExactAllowed_ReturnsNull` | Block `user@domain.com`, same address allowed | No error from the block side — the conflict is reported when adding to the allow list |
| `Validate_FreshExactAddress_EmptyLists_ReturnsNull` | Allow `user@domain.com`, both lists empty | No error |
| `Validate_FreshDomainWildcard_EmptyLists_ReturnsNull` | Allow `@domain.com`, both lists empty | No error |
| `Validate_BlockDomainWildcard_EmptyAllowList_ReturnsNull` | Block `@domain.com`, allow list empty | No error |
| `Validate_BlockDomainWildcard_AllowListHasOtherDomain_ReturnsNull` | Block `@domain.com`, allow list `user@other.com`, `@third.com` | No error |
| `Validate_AllowExact_DifferentDomainInBlock_ReturnsNull` | Allow `user@domain.com`, block list `@other.com`, `someone@third.com` | No error |
| `Validate_AllowExact_BlockedWithDifferentCase_ReturnsConflictError` | Allow `User@Domain.COM`, `user@domain.com` blocked | Error naming the block list — case is ignored |
| `Validate_ExactRedundancy_DifferentCase_ReturnsRedundancyError` | `User@Domain.COM` while `@DOMAIN.COM` is in the same list | "Redundant" |
| `IsValidPattern_SubdomainPatterns_ReturnsTrue` (Theory) | `@sub.domain.com`, `@a.b.domain.com`, `user@sub.domain.com` | `true` |
| `Validate_AllowExact_SubdomainAddress_WhenParentDomainBlocked_ReturnsNull` | Allow `user@sub.domain.com`, `@domain.com` blocked | No error — `@domain.com` does not match subdomains |
| `Validate_AllowSubdomainWildcard_WhenParentDomainBlocked_ReturnsNull` | Allow `@sub.domain.com`, `@domain.com` blocked | No error — distinct entries |
| `Validate_AllowExact_WhenExactSubdomainWildcardBlocked_ReturnsConflictError` | Allow `user@sub.domain.com`, `@sub.domain.com` blocked | "are blocked" … "no effect" |
| `Validate_BlockParentDomain_WhenSubdomainAddressAllowed_DoesNotFlagAsIneffective` | Block `@domain.com`, `user@sub.domain.com` allowed | No error |
| `Validate_BlockSubdomainWildcard_WhenSubdomainAddressAllowed_ReturnsConflictError` | Block `@sub.domain.com`, `user@sub.domain.com` allowed | "make the following allow entries ineffective" |
| `Validate_BlockParentDomain_WhenSubdomainWildcardAllowed_DoesNotFlagAsIneffective` | Block `@domain.com`, `@sub.domain.com` allowed | No error |
| `Validate_ExactSubdomainAddress_WhenSubdomainWildcardInSameList_ReturnsRedundancyError` | `user@sub.domain.com` while `@sub.domain.com` is in the same list | "Redundant" |
| `Validate_ExactSubdomainAddress_WhenParentDomainWildcardInSameList_ReturnsNull` | `user@sub.domain.com` while `@domain.com` is in the same list | No error — the parent wildcard does not cover it |

---

### DotNetRuntimeCheck — ConfigTool (`ConfigTool/DotNetRuntimeCheckTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `GetInstalledMajors_VersionFolders_ReturnsMajors` | shared\Microsoft.NETCore.App\{8.0.16, 6.0.36} | Majors {8, 6} |
| `GetInstalledMajors_PreviewFolder_ParsesMajor` | "9.0.0-preview.5…" folder | Major 9 (suffix stripped) |
| `GetInstalledMajors_GarbageFolderNames_AreIgnored` | Non-version folder next to 8.0.16 | Only major 8 |
| `GetInstalledMajors_MissingFrameworkFolder_ReturnsEmpty` | No shared folder | Empty |
| `GetInstalledMajors_OtherFrameworkOnly_ReturnsEmpty` | Only WindowsDesktop.App present | Empty for NETCore.App query |
| `IsServiceRuntimeInstalled_OnThisMachine_ReturnsTrue` | Real machine running the tests | `true` |
| `RequiredMajor_MatchesTheRuntimeTheAppIsBuiltFor` | Required major against the test runtime | Same major — the check cannot fall behind the target framework again |
| `DownloadUrl_PointsToTheRequiredVersion` | Download link and hint text | Both name the required major |

---

### RowSync — Logs refresh in place (`ConfigTool/RowSyncTests.cs`)

The Logs page updates its shown rows in place so the focused row keeps its cell and a screen
reader its position.

| Test | Scenario | Expected result |
|---|---|---|
| `TryApply_NewRowsOnTop_InsertsThemAndKeepsTheOthers` | New entries above the shown ones | New rows inserted; the existing rows are the same objects |
| `TryApply_RowsDroppedAndAdded_MatchesTheTarget` | Rows removed and added in the middle and at the end | Shown list equals the target |
| `TryApply_Unchanged_RaisesNoChange` | Same rows again | No change notification |
| `TryApply_MoreChangesThanAllowed_ReturnsFalseAndLeavesTheList` | More changes than the limit | False, list unchanged (caller shows a fresh list) |
| `TryApply_TargetEmpty_RemovesAll` | Empty target | All rows removed |

### FirstSetup — "Get started" card on the Status page (`ConfigTool/FirstSetupTests.cs`)

The card lists the first setup in order (Graph API, certificate, listeners, SMTP users, service) and shows while a step is open.

| Test | Scenario | Expected result |
|---|---|---|
| `Build_NewInstallation_ListsFiveOpenStepsInSetupOrder` | Default configuration, service not installed | Five steps in setup order with their pages; Graph API, listeners and service open; card shows |
| `Build_EverythingSetUpAndRunning_HasNoOpenStep` | Credentials, certificate, TLS listener with required sign-in, an enabled user, service running | Every step done; card hidden |
| `Build_OnlyUnencryptedListenersWithoutSignIn_CertificateAndUsersAreNotNeeded` | Only an unencrypted listener with optional sign-in, no certificate, no users | Certificate and SMTP users done with "Not needed" |
| `Build_TlsListenerWithoutCertificate_CertificateStepIsOpen` | STARTTLS listener, blank certificate subject | Certificate step open |
| `Build_SignInRequiredButOnlyDisabledUsers_UsersStepIsOpen` | Sign-in required, the only user disabled | SMTP users step open |
| `Build_OnlyDisabledListeners_ListenersStepIsOpen` | The only listener turned off | Listeners step open |
| `Build_GraphApiWithAnyCredential_GraphStepIsDone` | Tenant and client ID with a secret, a thumbprint or a subject name | Graph API step done |
| `Build_GraphApiWithoutCredential_GraphStepIsOpen` | Tenant and client ID, no credential | Graph API step open |
| `Build_ServiceInstalledButStopped_ServiceStepIsOpenAndSaysStart` | Service installed, not running | Service step open, detail starts with "Start" |
| `HealthTargets_Split_SeparatesPageAndFilter` | `NavMessages?Failed`, `NavGraphApi` | Sidebar entry and list filter (none for a plain entry) |

---

### HealthSummary — Status page health section (`ConfigTool/HealthSummaryTests.cs`)

Turns the eight raw Status page checks into four area tiles (Mail reception, Delivery, Configuration, Server), a card per problem with a short headline, the measured detail and a way to fix it, and a "checks passed" list for the rest. Pure logic, so the mapping is tested without WPF.

| Test | Scenario | Expected result |
|---|---|---|
| `AllOk_FourHealthyAreasAndNoProblems` | All eight checks `OK` | Four tiles in order Mail reception, Delivery, Configuration, Server, all "Healthy"; no problems; eight passed |
| `Problems_ComeFirstByErrorThenArea_AndColourTheirArea` | Certificate `Warning`, Graph permissions `Error` with " — re-run …" instruction in the detail | Problems ordered errors first: Graph permissions, TLS certificate; detail cut at " — " (the card has its own fix line); target `NavGraphApi`; Delivery tile "Problem", Mail reception "Attention"; six passed |
| `MailWaitingTooLong_GetsItsOwnHeadline` | Mail Queue warning with "oldest waiting" | Headline *Mail is waiting in the queue*, opens Messages with the *Queue* filter |
| `DiskBelowReserve_PointsAtTheMailQueuePage` | Disk Space error "new mail is refused" | Headline *New mail is refused: disk almost full*, opens Mail queue |
| `EveryProblemHasAFix` | Each of the eight checks as `Error`, then as `OK` | A fix text when failing, none when `OK` |
| `ServiceNotInstalled_PointsAtTheServiceCard` | SMTP Service `Error`, "Not installed" | Target is the service card, fix mentions "Install", headline "Service is not installed", empty detail — the headline already says it |
| `OnlyUnknownChecks_AreaIsNotChecked` | Only Disk Space, `Unknown` | Server tile "Not checked"; the check is listed as passed with neutral severity |
| `CertificateNotFound_ShortHeadlineAndPlainDetail` | Certificate `Error`, "No cert found for 'CN=relay.contoso.local'" | Headline "Certificate not found"; detail "No certificate for CN=relay.contoso.local in the computer store" |
| `CertificateOk_KeepsTheExpiryDate` | Certificate `OK`, "relay.contoso.local — expires 2027-05-01 (140d)" | Headline "TLS certificate"; detail "relay.contoso.local · expires 2027-05-01" |
| `CertificateExpired_SaysSo` | Certificate `Error`, "EXPIRED: relay — expires 2026-01-01 (-3d)" | Headline "Certificate has expired"; detail "relay · expires 2026-01-01" |
| `Ports_DropOkButKeepDeviations` | Ports "SMTP:25 OK, Submission:587 OK"; then `Warning` "SMTP:25 not listening (service stopped)" | "SMTP :25, Submission :587"; then detail "SMTP :25 not listening", headline "Listeners are closed" |
| `EveryProblemHasAShortHeadline` | Each of the eight checks as `Error` | Headline shorter than 45 characters — fits the card title on one line |

---

### ExternalLink — opening pages without admin rights (`ConfigTool/ExternalLinkTests.cs`)

The ConfigTool runs elevated, and a browser it started directly would be elevated too. Web pages, help pages and folders are therefore handed to the desktop's Explorer (`IShellDispatch2.ShellExecute`), which opens them as the signed-in user, and are opened directly only when that is not possible.

| Test | Scenario | Expected result |
|---|---|---|
| `UseDesktopShell_ElevatedWebAddressOrFullPath_IsTrue` (Theory) | Elevated; Entra sign-in URL with encoded characters, `http://localhost:5000/`, URL with commas, full path to a help file, full folder path | `true` — handed to the desktop's Explorer so the page opens as the signed-in user, not elevated |
| `UseDesktopShell_LongSignInAddress_IsTrue` | Elevated, Entra sign-in URL padded past 4000 characters | `true` — the address travels as a COM string, not on a command line, so its length does not matter |
| `UseDesktopShell_NotElevated_IsFalse` | `https://example.com/`, not elevated | `false` — nothing to shed, open directly |
| `UseDesktopShell_OtherTargets_IsFalse` (Theory) | Elevated; `ms-settings:windowsupdate`, relative `file.html`, empty, whitespace | `false` — other schemes and relative paths are not passed to the shell |
| `Open_Elevated_GoesThroughTheDesktopShellOnly` | Elevated, shell succeeds | Target goes to the shell only; the direct opener is never called |
| `Open_DesktopShellFails_OpensDirectlyAndLogs` | Elevated, shell throws | Opened directly; the very exception is logged once |
| `Open_NotElevated_OpensDirectly` | Not elevated | Opened directly; shell not used |

---

### MailFolderReader — ConfigTool Messages page (`ConfigTool/MailFolderReaderTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ReadFolder_MissingDirectory_ReturnsEmpty` | Directory does not exist | Empty list, no exception |
| `ReadFolder_MapsAllFields` | Full meta.json (incl. LastAttemptAt/LastError/NextRetryAt) | All row fields mapped, UTC → local time, `Attempts = "2"` |
| `ReadFolder_MetaWithoutOptionalFields_MapsToEmptyValues` | Meta without the optional fields | Nulls/empty strings, `Attempts = "0/3"` |
| `ReadFolder_SortsByReceivedAtDescending` | Three entries out of order | Newest first |
| `ReadFolder_SentMessage_AttemptsIncludeTheSuccessfulTry` | Sent with `RetryCount` 0 / 2 | Attempts `"1"` / `"3"` (successful try counted) |
| `ReadFolder_CorruptFile_IsSkipped` | One valid + one invalid JSON file | Valid entry returned, corrupt file ignored |
| `ReadFolder_MoreThanMaxEntries_ReturnsNewestCapped` | MaxEntries + 5 files | Capped at MaxEntries, newest kept, oldest dropped |
| `ReadFolders_MergesAllFoldersNewestFirst` | "All" view: one entry each in queue/failed/sent | Single list ordered by receipt time across folders; each row keeps its own status |
| `ReadFolders_MissingFolder_IsSkipped` | "All" view where sent/failed do not exist yet | Only the existing folder's entries, no exception |
| `ReadFolders_CapsTheMergedResult_NotEachFolder` | Full queue (MaxEntries) plus one much newer sent message | MaxEntries rows with the newer sent message first — the cap applies after merging |
| `StatusPill_LabelIsCapitalised` (Theory) | Status `queued` / `sent` / `failed` / empty | `Queued` / `Sent` / `Failed` / `—` |
| `ReadFolder_MoreThanOnePage_ReportsHasMoreAndTheFolderTotal` | 12 messages, limit 5 | 5 rows, `Total` 12, `HasMore` true |
| `ReadFolder_WholeFolderFitsInTheLimit_ReportsNoMore` | 3 messages, limit 500 | `HasMore` false — no pointless "load more" |
| `ReadFolder_RaisedLimit_ReachesFurtherBack` | Limit raised to 10 | Older messages appear rather than the list reshuffling |
| `ReadFolder_Search_LooksBeyondTheFirstPage` | Match is the oldest of 51 messages, limit 5 | Found; `Total` stays the folder size, not the match count |
| `ReadFolder_SearchMatchingNothing_ReturnsEmptyWithoutHasMore` | Search matches nothing | Empty result, `HasMore` false |
| `ReadFolders_Search_AppliesAcrossTheMergedFolders` | Search in the merged "All" view | Only the matching message, from whichever folder |
| `Matches_TermInAnySearchedField_ReturnsTrue` (Theory) | Term in sender / recipient / subject / status / client IP / failure reason | `true` for each |
| `Matches_EmptySearch_MatchesEveryRow` | Whitespace-only search | `true` |
| `Matches_TermInNoField_ReturnsFalse` | Term in no field | `false` |
| `ReadFolder_StoredMessageFile_IsReportedWithItsPath` | One message with its `.eml`, one with only the `.meta.json` | `EmlPath`/`HasFile` set only for the stored one — drives the envelope icon and "Stored file" |
| `StatusPill_ColoursOnlyWhatNeedsALook` | Statuses sent, sent after 2 failed attempts, queued, failed, rejected, unknown | Neutral / Warning / Informational / Critical / Critical / Neutral — normal delivered mail stays grey; an unknown status falls back to neutral instead of crashing the grid |
| `ToString_Row_ReadsTheVisibleColumns` | Row with status, time, addresses and subject | Status label, time, from, to and subject, as a screen reader reads the row |

---

### MailFolderCache — Messages page refresh (`ConfigTool/MailFolderCacheTests.cs`)

The page refreshes every 5 seconds. With the sent archive on, a busy server keeps thousands of
sidecars, so only new or changed ones may be read again — without missing a change.

| Test | Scenario | Expected result |
|---|---|---|
| `Read_SecondTimeWithoutChanges_ParsesNothing` | 20 sidecars read twice | Second read: 20 rows, 0 parsed from disk |
| `Read_NewSidecar_IsTheOnlyOneParsed` | One sidecar added after the first read | Both rows, 1 parsed |
| `Read_ChangedSidecar_IsReadAgain` | A queued message's sidecar is rewritten as failed | New status and subject, 1 parsed |
| `Read_DeletedSidecar_DropsOut` | One of two sidecars deleted | Only the remaining row; the cache holds 1 entry |
| `Read_MessageFileRemovedLater_LosesItsPath` | `.eml` deleted, sidecar unchanged | `EmlPath` null although the sidecar came from the cache |
| `Read_CorruptSidecar_IsSkippedAndTriedAgain` | Invalid JSON, later rewritten | Skipped at first, listed once valid — failures are not cached |
| `Read_OtherFilesInTheFolder_AreIgnored` | `.eml.tmp` and `.txt` next to a sidecar | 1 row, 1 sidecar counted |
| `Read_ManySidecars_AllArrive` | 300 sidecars on a cold cache (parallel parse) | 300 unique rows, 300 parsed |
| `Read_MissingFolder_ReturnsEmpty` | Folder does not exist | Empty, no exception |

---

### WindowPlacementStore — ConfigTool window position (`ConfigTool/WindowPlacementStoreTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Save_and_load_round_trip` | Placement saved into a folder that does not exist yet | Folder created, the same placement loads back |
| `Missing_or_corrupt_file_loads_nothing` | No file / invalid JSON | `null` — the default placement is used, no exception |
| `Placement_on_the_screen_is_kept` | Window fully on the screen | Kept unchanged |
| `Placement_on_a_disconnected_monitor_falls_back_to_the_default` | Saved on a second monitor that is gone | `null` — opens centred instead of off-screen |
| `Title_bar_above_the_screen_falls_back_to_the_default` | Title bar above the top edge | `null` — the window could not be grabbed |
| `Placement_partly_off_screen_is_kept_while_the_title_bar_can_be_grabbed` | Right part beyond the screen edge | Kept |
| `Size_is_capped_at_the_screen_and_kept_above_the_minimum` | Too large / too small size | Capped at the screen, raised to the window minimum |
| `Nonsense_values_fall_back_to_the_default` (Theory) | NaN position, zero width, negative height | `null` |
| `Second_monitor_left_of_the_primary_is_a_valid_place` | Monitor at negative x | Kept |

### TextLint — ConfigTool texts follow docs/design/ui-texts.md (`ConfigTool/TextLintTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Texts_fit_the_length_of_their_kind` | Headers, descriptions, buttons and messages in the views | Each within the length limit of its kind |
| `Views_use_the_glossary` | Text attributes and element text in every view | No retired term (whitelist, NDR, please, "...", " — ", …); failures list file, line and the word to use instead |
| `Code_texts_use_the_glossary` | String literals in every ConfigTool `.cs` file | Same, except the listed code exceptions such as the raw health check texts that `HealthSummary` parses |

---

### TestDocumentation — every test is listed here (`TestDocumentationTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Every_test_method_is_documented` | Every `[Fact]`, `[Theory]` and `[LiveFact]` method in `tests/` | Its name appears in backticks in this file; failures list file and method |

---

### StyleLint — ConfigTool look comes from the themes (`ConfigTool/StyleLintTests.cs`)

The ConfigTool takes its whole look from `Themes/*.xaml` (docs/design/configtool-ui.md). Views may place things (margins, widths, grid rows), but colours, fonts, corners, borders and padding come from a style. These tests scan the ConfigTool source files to keep it that way.

| Test | Scenario | Expected result |
|---|---|---|
| `Views_take_colours_fonts_and_shapes_from_styles` | Every `Views/*.xaml` plus `MainWindow.xaml` (`WindowChrome` exempt) | No literal `Foreground`, `Background`, `BorderBrush`, `Fill`, `Stroke`, `FontSize`/`Weight`/`Family`/`Style`, `CornerRadius`, `BorderThickness`, `Padding` or `Opacity` value; failures list file, line and attribute |
| `Code_uses_theme_resources_instead_of_literal_colours_and_font_sizes` | Every ConfigTool `.cs` file outside `bin`/`obj`, commented lines skipped | No `Color.FromRgb`, literal `Color.FromArgb`, `"#RRGGBB"` string, `Brushes.X`/`Colors.X` other than `Transparent`, or `FontSize = <number>` |
| `The_legacy_dictionary_stays_gone` | `Themes/Legacy.xaml` | Does not exist |
| `Theme_resources_are_defined_before_they_are_used` | Every `Themes/*.xaml`, XML comments blanked | No `{StaticResource key}` above the `x:Key` it names — such a reference fails when the style is first used and breaks every window |

---

### AccessibilityLint — keyboard and screen reader rules (`ConfigTool/AccessibilityLintTests.cs`)

Keeps the rules of docs/design/configtool-ui.md ("Keyboard and screen readers") by scanning the ConfigTool source files.

| Test | Scenario | Expected result |
|---|---|---|
| `Clickable_things_are_controls_the_keyboard_can_reach` | Every `Views/*.xaml` plus `MainWindow.xaml` | No mouse button event handler on a `Border`, `TextBlock`, panel, shape or image; failures list file, line, element and event |
| `Field_errors_are_announced` | Style `Text.FieldError` in `Themes/Components.xaml` | Sets `AutomationProperties.LiveSetting`, so validation messages reach screen readers |
| `The_app_registers_automatic_screen_reader_names` | `App.xaml.cs` | Calls `AccessibleNames.Register()` |
| `Count_badges_are_read_after_the_label` | Visible texts of a navigation entry such as `2, Recommendations` | Numbers move behind the label (`Recommendations, 2`); texts without a pure number stay as they are |
| `Icon_glyphs_are_not_names` | Icon-font glyphs (private use area), words, empty and null | Only glyph-only text counts as a glyph, so a button showing just a glyph is named by its tooltip |

---

### MessageTimeline — Messages page list and timeline (`ConfigTool/MessageTimelineTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Merge_keeps_history_rows_and_adds_folder_only_messages_as_legacy` | One message in history and folder, one only in the folder | History row enriched with the folder's live attempt count; folder-only row has `HasTrace = false` |
| `Merge_applies_the_filter_to_folder_only_messages` | Folder-only rows, filter Delayed | Only the late delivery |
| `Merge_pages_the_combined_list_newest_first` | Three history + three folder rows, limit 4 | Interleaved newest first, total 6, `HasMore` |
| `Build_groups_steps_under_section_headings` | SMTP, scan, rules and Graph steps | Headings SMTP / Processing / Delivery only on the first step of each section |
| `Build_shortens_a_long_run_of_failed_attempts` | Ten failed attempts in a row | First two, "6 more failed attempts", last two |
| `Build_keeps_a_short_run_of_failed_attempts` | Failed attempts up to the threshold | All shown |
| `Build_without_history_pieces_together_receipt_attempts_and_result` | Message from before 1.6.0 with receipt metrics | Receipt (port, TLS, user, size), failed attempts with last error, delivery |
| `Summary_of_a_late_delivery_names_the_delay_and_the_last_error` | Delivered after two failed attempts | "Delivered on … at 10:50, 36 minutes after it arrived. 2 attempts failed before that, the last one with: 504 GatewayTimeout." |
| `Summary_of_an_on_time_delivery_is_one_sentence` | Delivered on the first try | One sentence with time and delay |
| `Summary_of_a_waiting_message_names_the_next_attempt` | Queued after one failed attempt | Error and time of the next attempt |
| `Summary_of_a_rejected_message_says_why_and_that_the_sender_was_told` | Rejected by the malware scan | Reason, and that the device got an error reply |
| `Summary_of_a_discarded_message_warns_that_the_sender_believes_it_was_sent` | Discarded by a rule | Says the device was told it was accepted |
| `Copy_text_carries_the_facts_an_answer_needs` | "Copy summary" | Summary plus subject, sender, delivery time and GraphMailer id |
| `Delay_reads_naturally` (Theory) | 12 s, 1 min, 36 min, 1 h, 2 h 5 min | "12 seconds", "1 minute", "36 minutes", "1 hour", "2 hours 5 min" |
| `Merge_message_in_two_folders_while_it_moves_shows_the_queued_copy` | Retry delivery: the same message's sidecar is in both `failed\` and `queue\`, history says failed | One row, status `queued` — the queued copy is the live one |

### MessageListHint — note above an empty Messages list (`ConfigTool/MessageListHintTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Read_error_is_shown_even_when_rows_are_listed` | `metrics.db` could not be read ("database is locked"), 12 rows listed | Note with the reason — the list may be incomplete |
| `Switched_off_metrics_explain_the_empty_list` | Empty list, metrics off, archive off | Points to Monitoring and to the Mail Queue archive setting |
| `Switched_off_metrics_with_archive_do_not_mention_the_archive` | Empty list, metrics off, archive on | Mentions metrics only |
| `Missing_database_says_nothing_was_recorded_yet` | Metrics on, no `metrics.db` yet | "No message history recorded yet" |
| `Empty_list_with_recording_on_says_so` | Metrics on, database present, filter All | "No messages recorded yet" |
| `Listed_rows_or_a_search_need_no_hint` | Rows listed, a search that matches nothing, or an empty Failed filter | No note |

### FailedMailRequeue — Retry delivery on the Messages page (`ConfigTool/FailedMailRequeueTests.cs`)

"Retry delivery" moves failed messages from `mail\failed\` back to `mail\queue\` in a state the service delivers on its next tick, and leaves alone any message it cannot send back safely. The tests use real files in a temp mail folder.

| Test | Scenario | Expected result |
|---|---|---|
| `Requeue_FailedMessage_MovesBothFilesToTheQueue` | One failed message (`.eml` + `.meta.json`) | Requeued 1, no problems; both files in the queue, failed folder empty, no `*.tmp` left behind |
| `Requeue_ResetsTheSidecarForAnImmediateAttempt` | Failed message with `RetryCount` 12 | Sidecar: status `queued`, no `NextRetryAt`, `RequeuedAt`/`RequeuedBy` set, `RetryCountAtRequeue` 12, `RetryCount` kept, `RequeueRecorded` false (the service writes the history step), `LastError` kept until the next attempt |
| `Requeue_GivesTheMessageFileAFreshCreationTime` | `.eml` created two days ago | Queued `.eml` creation time ≈ now — the queue is ordered by it and the orphan cleanup skips young files |
| `Requeue_AlreadyDelivered_StaysInFailed` | Sidecar has `SentAt` set | Requeued 0; one problem "already delivered"; files stay, no queue folder created — sending again would deliver it twice |
| `Requeue_SameIdAlreadyQueued_StaysInFailed` | A `.meta.json` with the same id already in the queue | Requeued 0; one problem "already in the queue"; both failed files stay |
| `Requeue_FilesGone_IsReportedNotThrown` | `.eml` deleted before the retry | Requeued 0; one problem "no longer in the failed folder", no exception |
| `Requeue_SeveralMessages_ReportsEachOneThatStayed` | Two retryable messages and one already delivered | Requeued 2; one problem, naming the delivered message by its subject |
| `CanRetry_OnlyFailedMessagesInTheFailedFolder` (Theory) | Status/folder: failed/failed, queued/queue, sent/sent, failed/sent | `true` only for failed/failed — already queued or delivered messages, and rows whose status and folder disagree, are left alone |
| `CanRetry_WithoutMessageFile_IsFalse` | Failed row without an `.eml` path (only recorded history) | `false` — nothing to deliver |

---

### RecommendationNavigation — recommendation links (`ConfigTool/RecommendationNavigationTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Every_target_maps_to_an_existing_sidebar_entry` | Every `RecommendationTarget` | Maps to an `x:Name` that exists on `MainWindow`, so a link never goes nowhere (the Malware Scan links did) |
| `Every_recommendation_has_an_anchor_on_its_target_page` | Every recommendation in the catalogue | Has an anchor (`*RecBadge`) that exists on its target page, so the link scrolls to the setting instead of leaving the page wherever it was |
| `Every_target_has_a_page` | Every `RecommendationTarget` | Maps to a ConfigTool page class |
| `Unknown_recommendation_has_no_anchor` | An id not in the catalogue | `null` — the page then opens at the top |
| `Targets_map_to_distinct_sidebar_entries` | All targets | No two targets share a sidebar entry |

---

### SettingRanges — number fields, descriptions and help agree (`ConfigTool/SettingRangesTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Number_settings_match_their_help` | Every settings card with a `NumericField` box on the ten settings pages (hour boxes exempt) | The help page has a row or `###` section with the card's name that states the field's range (`min–max` or `min to max`) and, where the help names one, the same default as the field |
| `Card_descriptions_name_the_field_range` | Card descriptions that state a range ("1 to 1440") | The range is the one the field enforces |

---

### SettingsPage — every settings page is loaded and saved (`ConfigTool/SettingsPageTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Every_view_that_loads_and_collects_the_config_is_a_settings_page` | Views with `LoadFrom` and `CollectTo(ConfigDocument)` | All implement `ISettingsPage` |
| `The_main_window_holds_every_settings_page` | `ISettingsPage` types against the main window's fields | Ten pages, each held by the main window |

---

### SettingsIndex — title-bar settings search (`ConfigTool/SettingsIndexTests.cs`)

The title-bar search opens a page and scrolls to a setting by name. A renamed control would leave a suggestion that leads nowhere, so every sidebar entry and anchor in the index is checked by reflection (`x:Name` elements compile to fields, so no WPF window is needed).

| Test | Scenario | Expected result |
|---|---|---|
| `Every_entry_opens_an_existing_sidebar_entry` | Every index entry's `NavItem` | A field of that name exists on `MainWindow` |
| `Every_anchor_exists_on_its_page` | Every entry with an `Anchor` | Entry has a `Page`, and the page class has a field of the anchor's name |
| `Titles_are_unique_per_page` | All entries grouped by page title + title | No duplicates |
| `Search_finds_settings_by_title_and_description` | `"timeout"`, `"backup"` | Results for both; `"backup"` finds an entry on a Backup page |
| `Pages_rank_before_settings_with_the_same_score` | `"Message Rules"` | First result is the page entry (no anchor), not a setting on it |
| `Empty_or_unknown_query_finds_nothing` (Theory) | `""`, whitespace, `"zzzzqqq"` | Empty result |
| `Search_respects_the_limit` | `"e"` with `max: 3` | At most 3 results |

---

### Log file reader — ConfigTool Logs page (`ConfigTool/LogFileReaderTests.cs`)

The page used to read only the newest two of the seven retained log files and silently keep 2,000
lines, so an entry from three days ago was both unreachable and unsearchable.

| Test | Scenario | Expected result |
|---|---|---|
| `Read_MissingDirectory_ReturnsEmptyResult` | Log directory does not exist | Empty result, no exception |
| `Read_SplitsLevelComponentAndMessage` | One Serilog-formatted line | Level expanded (`WRN` → `Warning`), `[Component]` split off the message |
| `Read_ContinuationLines_AreAppendedToThePrecedingEntry` | Entry followed by a stack trace | One entry carrying the trace, not three rows |
| `Read_StackTraceContent_IsSearchable` | Search term only inside the stack trace | The owning entry matches |
| `Read_MultipleFiles_ReturnsNewestFileAndNewestLineFirst` | Two daily files | Newest file first, newest line first within each |
| `Read_ReachesFilesBeyondTheNewestTwo` | Five daily files | The oldest file's entry is reachable |
| `Read_LimitReached_ReportsHasMore` | 10 entries, limit 4 | 4 rows, `HasMore` true |
| `Read_WholeLogFitsInTheLimit_ReportsNoMore` | 1 entry, limit 100 | `HasMore` false — no pointless "load more" |
| `Read_RaisedLimit_ReturnsTheEarlierEntriesToo` | Limit raised to 8 | Reaches further back rather than reshuffling |
| `Read_Predicate_SearchesBeyondOnePageOfEntries` | Match is the oldest line, page limit 5 | Found — the bug this replaced |
| `Read_Predicate_StillCollectsEveryComponentItScanned` | Filter narrowed to one component | All three components still reported, so the dropdown cannot trap the user |
| `Read_FilteredScanExceedingTheCap_StopsAndSaysSo` | Filtered scan over the cap | `ScanCapped` true, `Scanned` equals the cap |
| `Read_UnfilteredRead_IsNotSubjectToTheScanCap` | No filter, small cap | Full page returned, `ScanCapped` false |
| `Read_CompletedFilteredScan_ReportsTheWholeLogAsScanned` | Filtered scan that finished | `Scanned` equals the whole log |
| `Matches_EmptyTerm_MatchesEverything` | Whitespace-only search | `true` |
| `Matches_TermInMessageOrComponent_ReturnsTrue` (Theory) | Term in message / component, wrong case | `true` for each |
| `Matches_TermNowhere_ReturnsFalse` | Term in no field | `false` |
| `ToString_Entry_ReadsTheVisibleColumns` | Entry with time, level, component and message | The four visible columns, not the record's generated text with the raw line |

---

### Top-N footnote — ConfigTool Metrics page (`ConfigTool/MetricsTopNLabelTests.cs`)

Top hosts and top failure causes are rankings, not pageable lists — but a ranking that drops most of
its input must still say so, and both must be the same length (they were 8 and 6 for no reason).

| Test | Scenario | Expected result |
|---|---|---|
| `MoreLabel_EverythingFitsInTheRanking_IsEmpty` | 10 of 10 shown | Empty — nothing to admit |
| `MoreLabel_FewerEntriesThanTheRankingHolds_IsEmpty` | 3 of 3 shown | Empty |
| `MoreLabel_EntriesLeftOut_NamesHowMany` | 10 of 28 shown | `+ 18 more causes not shown` |
| `MoreLabel_ExactlyOneLeftOut_UsesTheSingular` | 10 of 11 shown | `+ 1 more host not shown` |
| `MoreLabel_LargeRemainder_IsThousandsSeparated` | 10 of 1,510 shown | `+ 1,500 more hosts not shown` |
| `TopRankingSize_IsOneNumberForEveryRanking` | The shared constant | `10` — pins that the two rankings cannot drift apart again |

---

### Log IP extractor — right-click an address in the Logs page (`ConfigTool/LogIpExtractorTests.cs`)

Feeds the Logs page's context menu. The risk is entirely false positives — a log line is full of dotted and colon-separated numbers — so every case below is a shape that actually occurs in this application's output.

| Test | Scenario | Expected result |
|---|---|---|
| `Extract_RejectionLine_FindsTheClientAndTheMatchedRulesAddress` | `rejected from 192.168.1.50: matches IP blacklist entry '192.168.1.0/24'` | Both addresses, in order — the rule's prefix length is not offered; widening is the dialog's job |
| `Extract_BlockedIpWarning_FindsTheAddress` | Block warning ending in `(until 14:05:00 UTC)` | Only `10.20.30.40` — the expiry time is not an address |
| `Extract_LoopbackIpv6_IsFound` | `Connection from ::1 accepted` | `::1` |
| `Extract_LinkLocalIpv6WithZoneId_IsFound` | `fe80::1%3` | Address including the zone id |
| `Extract_FullIpv6_IsFound` | `2001:db8::8a2e:370:7334` | Found unchanged |
| `Extract_VersionNumber_IsNotAnAddress` | `1.3.3.1067 supersedes 1.3.2.998` | Empty — the last group is out of range |
| `Extract_DefenderPlatformPath_IsNotAnAddress` | `…\Platform\4.18.26070.9-0\MpOav.dll` | Empty |
| `Extract_WallClockTime_IsNotAnAddress` | `Block expires at 13:45:30 UTC` | Empty — three colon-separated numbers are not eight IPv6 groups |
| `Extract_QualifiedNameWithDoubleColon_IsNotAnAddress` | `Native call failed in Amsi::ScanBuffer` | Empty — without the regex lookarounds this yields `::ba`, which parses as a valid address |
| `Extract_OutOfRangeOctets_AreRejected` | `999.888.777.666` | Empty |
| `Extract_PaddedOctets_AreRejected` | `010.000.000.001` | Empty — ambiguous, and would read back differently from the log |
| `Extract_AddressNamedTwice_IsOfferedOnce` | Same address twice in one line | One entry |
| `Extract_SeveralAddresses_KeepsTheOrderTheyAppearIn` | Three addresses | All three, in order of appearance |
| `Extract_AddressWithPort_YieldsTheAddressWithoutThePort` | `192.168.0.9:587` | `192.168.0.9` |
| `Extract_NothingToFind_ReturnsEmpty` (Theory, 4 cases) | `null`, empty, whitespace, a listener line with a port but no address | Empty |

---

### ConfigToolLog — ConfigTool diagnostic log (`ConfigTool/ConfigToolLogTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `CreateLogger_ValidDirectory_WritesExceptionTypeAndStackTrace` | Error logged with an exception carrying a real stack trace | `configtool-*.log` created; contains the `[Source] Context` prefix, exception type and the throwing stack frame |
| `CreateLogger_DirectoryPathIsAFile_ReturnsNullInsteadOfThrowing` | Log "directory" path is an existing file | Returns `null` (silent no-op) — diagnostics must never break the UI |
| `IsNewSignature_RepeatedAndChangedSignatures_SuppressesOnlyExactRepeats` | Same signature repeated, changed, then repeated again | Logged, suppressed, logged, logged — periodic 5 s checks report a recurring failure once, without swallowing new ones |

---

### HomepageLink — homepage link from the ConfigTool (`ConfigTool/HomepageLinkTests.cs`)

The homepage link carries UTM parameters so the website's statistics can tell visits from GraphMailer apart, and from which place in the ConfigTool they came.

| Test | Scenario | Expected result |
|---|---|---|
| `Url_names_source_and_placement` (Theory) | Placement `Nav` / `About` | `https://www.team-debold.de` with `utm_source=graphmailer`, `utm_medium=app`, `utm_campaign=configtool`, ending in `utm_content=nav` / `about` |

---

### MessageRuleEvaluator — condition matching (`Infrastructure/Rules/MessageRuleEvaluatorTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Matches_SubjectOperators_BehaveAsDocumented` | Every text operator against one subject | Equals/Contains/StartsWith/EndsWith/Matches/RegexMatches behave as the operator matrix documents |
| `Matches_CaseSensitive_DistinguishesCase` | Same value with and without the case flag | Case-insensitive by default; the flag makes it exact |
| `Matches_Wildcard_SemicolonSeparatedAlternatives_MatchAnyOne` | `FW:*;RE:*` against "RE: order 4711" | Matches — `;` separates alternatives |
| `Matches_DomainIs_DoesNotMatchSubdomains` | `@example.com` against `a@example.com` and `a@sub.example.com` | Only the exact domain matches — a domain rule must not silently cover every host beneath it |
| `Matches_Exists_And_IsEmpty_AskAboutTheFieldNotAValue` | Message with and without a subject | Exists/IsEmpty answer about the field, ignoring the comparison value |
| `Matches_MultiValuedField_IsExistential` | Two recipients, one at the named domain | True — one matching value is enough |
| `Matches_NegatedMultiValuedField_MeansNoValueMatches` | Negated domain condition over mixed and internal-only recipients | True only when **no** recipient matches — the reading that makes "no external recipient" expressible |
| `Matches_HeaderField_ChecksEveryOccurrence` | Header present twice with different values | Matches on either occurrence |
| `Matches_HeaderField_WithoutHeaderName_NeverMatches` | Header condition with no header name | False — never throws |
| `Matches_RecipientCount_ComparesNumerically` | GreaterThan / LessThan / Equals against 2 recipients | Numeric comparison, not string comparison |
| `Matches_NumericFieldWithNonNumericValue_NeverMatches` | "many" as the value of a numeric condition | False |
| `Matches_BooleanFields_UseIsTrue` | Authenticated / TLS on an authenticated and an anonymous session | IsTrue reflects the session; negation expresses "not authenticated" |
| `Matches_ClientIp_InIpRange_UsesCidr` | 10.20.5.7 and 192.168.1.1 against 10.20.0.0/16 | Only the address inside the range matches |
| `Matches_ClientIp_InIpRange_AcceptsSeveralRanges` | Two CIDRs separated by `;` | Matches the second one |
| `Matches_IsSignedAndIsEncrypted_ClassifyProtectedMail` | S/MIME signed, PGP encrypted, plain | Each classified correctly; plain matches neither |
| `Matches_AttachmentExtension_ChecksEveryAttachment` | PDF plus DOCM attachment | Matches `.docm`, not `.exe` |
| `Matches_AttachmentExtension_AcceptsBothSpellings` | `xml`, `.xml`, `XML`, `docx`, `.docx` against a `.xml` attachment | Both spellings match; the reported defect was that only the dotted form did, while the RemoveAttachments action already accepted either — a rule written one way looked configured and silently never fired |
| `Matches_AttachmentExtension_BothSpellings_WorkWithEveryOperator` | Wildcard, regular expression and EndsWith against `test.xml` | All operators see both spellings |
| `Matches_AttachmentExtension_FileWithoutOne_YieldsNoValue` | Attachment named `README` | No extension value, so Exists is false |
| `Matches_AttachmentName_SupportsWildcards` | `invoice-*.pdf` | Matches the attachment name |
| `Matches_AttachmentCount_CountsSplitterAttachments` | Two attachments | Count is 2, taken from the same splitter the delivery path uses |
| `Matches_Importance_ResolvesTheDeliveredValue` | Importance header, X-Priority, neither | All three resolve to the value that will actually be delivered |
| `Matches_InvalidRegex_DoesNotMatchAndDoesNotThrow` | `([unclosed` as a pattern | No match, no exception — a broken rule must not stop mail |
| `Matches_CatastrophicPattern_CompletesWithoutStalling` | `^(a+)+$` against 40 a's and a `!` | Returns within seconds — ReDoS guard (linear engine, else a match timeout) |
| `Matches_UnsupportedFieldOperatorPair_NeverMatches` | DomainIs on a numeric field | False — the pair is not in the schema |
| `Matches_BodyCondition_TruncatesRatherThanSkipsOversizedBodies` | Needle past a 100-byte cap | Prefix still compared, needle not found, truncation flagged — skipping would make a negated condition fire on every large message |
| `IsMatch_DisabledRule_NeverMatches` | Disabled rule | False regardless of conditions |
| `IsMatch_NoConditions_MatchesEveryMessage` | Rule without conditions | True — a deliberate "apply to all" |
| `IsMatch_MatchAll_RequiresEveryCondition` | Two conditions, one true | False |
| `IsMatch_MatchAny_RequiresOneCondition` | Two conditions, one true | True |
| `FindProblems_ValidRuleSet_ReportsNothing` | Well-formed rule | Empty problem list |
| `FindProblems_InvalidRegex_IsReportedAsAnError` | Uncompilable pattern | Reported as an error — the rule would otherwise silently never fire |
| `FindProblems_UnsupportedFieldOperatorPair_IsReportedAsAnError` | Field/operator pair outside the schema | Reported as an error |
| `FindProblems_ActionMissingRequiredParameter_IsReportedAsAnError` | SetHeader without a header name | Reported as an error |
| `FindProblems_RuleWithoutActions_IsReportedAsAnError` | Rule with no actions | Reported — the rule does nothing |
| `FindProblems_RejectCodeOutOfRange_IsReportedAsAnError` | Reject with code 250 | Reported — 250 is not a rejection |
| `FindProblems_DuplicateRuleNames_AreReportedAsAWarning` | Two rules with the same name | Warning — log lines and statistics identify a rule by name |
| `FindProblems_InvalidCidr_IsReportedAsAnError` | `nonsense;10.0.0.0/99` | Reported; a bare `123` is **not** invalid — the service normalises it like everywhere else |
| `DescribeHeaderDeliveryWarning_FlagsHeadersGraphDoesNotCarry` | `X-Custom`, `List-Unsubscribe`, `X-MS-Exchange-…`, `X-Priority` | Only `x-…` headers pass without a warning |


### Message rules — enum coverage (`Infrastructure/Rules/MessageRuleCoverageTests.cs`)

Exhaustiveness driven by the enums themselves. The individual behaviour lives in the evaluator
and action suites; what these add is the guarantee that the set stays complete — a value added to
either enum without a test case fails here with a message saying so, rather than shipping
something an operator can configure and nobody has ever run.

| Test | Scenario | Expected result |
|---|---|---|
| `EveryConditionField_MatchesAndFailsAsExpected` | Every one of the condition fields, each with a matching and a non-matching condition against one shared message | Both directions behave; an unhandled field throws with "add a test case" |
| `EveryConditionField_IsSupportedByAtLeastOneOperator` | Every field | Has at least one legal operator — a field with none could be selected and would never match |
| `EveryOperator_IsLegalForAtLeastOneField` | Every operator | Usable with at least one field — otherwise it sits in a drop-down that never appears |
| `EveryActionType_HasAnEffect` | Every action type applied to a message that satisfies it | Terminal actions produce a verdict; the rest report a change |
| `EveryActionType_IsAcceptedByTheValidator` | The sample action for each type | No validation error — the runtime is exercised on something the tool would actually save |
| `EveryActionType_HasAReadableDescription` | Every action type | A description beyond the bare enum name (Discard excepted: it carries no parameters) |
| `EveryActionType_DeclaresItsParameters` | Every action type | Declares the properties it uses, so the editor cannot show an empty form for it |

### Message rules — combining conditions (`Infrastructure/Rules/MessageRuleEvaluatorTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IsMatch_MatchAll_AcrossDifferentFieldTypes_RequiresEveryOne` | Text, IP range, attachment and boolean in one All rule | All four must hold; one false condition defeats it — a per-type bug would otherwise hide behind three passing branches |
| `IsMatch_MatchAny_AcrossDifferentFieldTypes_NeedsOnlyOne` | Same mix under Any | One true condition is enough; none true does not match |
| `IsMatch_MatchAll_WithANegatedCondition_CombinesCorrectly` | "Quarterly report, but not to a partner" | Negation composes with the other conditions instead of inverting the rule |
| `IsMatch_MatchAny_WithANegatedCondition_CanBeTheOnlyReason` | Negated boolean as the only satisfied condition | Matches on an anonymous session, not on an authenticated one |
| `IsMatch_TwoNegatedMultiValuedConditions_MeanNeitherSetMatches` | Two negated recipient-domain conditions under All | "No recipient at either domain" — the composition an allow-list-style rule needs |
| `IsMatch_MatchAll_MiddleConditionFalse_DoesNotMatch` | Three conditions, the middle one false | No match — guards an evaluator that stops at the first or only checks the last |
| `IsMatch_MatchAny_MiddleConditionTrue_Matches` | Three conditions, the middle one true | Matches |
| `IsMatch_ConditionsMixingBodyAndEnvelope_ComposeAcrossTheParseBoundary` | Envelope, body and size in one rule | Consistent regardless of which side needs the MIME parse |
| `IsMatch_SingleFalseCondition_IsEnoughToSkipTheRule` | One false condition | Rule skipped |

### MessageRuleActions — MimeKit mutations (`Infrastructure/Rules/MessageRuleActionsTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `AddRecipient_To_AddsToHeaderAndEnvelope` | Add a To recipient | Present in the header **and** the envelope — the envelope is what decides delivery |
| `AddRecipient_Cc_UsesTheCcHeader` | Add a Cc recipient | Lands in Cc, not To; envelope updated |
| `AddRecipient_Bcc_TouchesTheEnvelopeOnlyAndWritesNoHeader` | Add a Bcc recipient | Envelope only — a Bcc header would be ignored on delivery and would leak the blind copy into the archive |
| `AddRecipient_AlreadyPresent_IsNotDuplicated` | Add an address that already exists (different case) | Added once |
| `AddRecipient_InvalidAddress_ChangesNothingAndWarns` | "not an address" | No change, warning returned |
| `RemoveRecipient_RemovesFromEnvelopeAndEveryHeaderList` | Address in To, Cc and the envelope | Gone from all three — a header-only removal would turn the recipient into an invisible blind copy |
| `RemoveRecipient_DomainWildcard_RemovesEveryAddressAtThatDomain` | `@partner.test` | Both matching recipients removed, the third kept |
| `RemoveRecipient_NoMatch_ReportsSoAndChangesNothing` | Pattern matching nobody | Nothing changed; the detail says so |
| `ReplaceRecipient_SwapsInBothPlacesAndKeepsTheOriginalList` | Replace a Cc address | New address in Cc and the envelope; the To recipient untouched |
| `SetSubject_ReplacesTheSubject` | Set subject | Replaced |
| `PrefixSubject_AndSuffixSubject_WrapTheExistingSubject` | Prefix then suffix | Both applied around the original |
| `PrefixSubject_EncodedSubject_KeepsTheDecodedText` | RFC 2047 subject with umlauts | Prefix applied to the decoded text and survives a serialise/parse round-trip |
| `PrependBody_TextOnlyMessage_InsertsBeforeTheBody` | Text-only message | Banner above the body; warning that there is no HTML part |
| `AppendBody_TextOnlyMessage_InsertsAfterTheBody` | Text-only message | Text appended below the body |
| `PrependBody_HtmlMessage_InsertsAfterTheBodyTag` | `<html><body>…` | Fragment spliced right after the body tag, wrapped in one `<div>` |
| `AppendBody_HtmlMessage_InsertsBeforeTheClosingBodyTag` | `…</body></html>` | Fragment spliced before the closing tag |
| `PrependBody_HtmlFragmentWithoutBodyTag_InsertsAtTheStart` | Bare HTML fragment | Prepended at position 0 |
| `PrependBody_Alternative_ChangesBothRenderings` | multipart/alternative | Both the text and the HTML part changed; no warning |
| `PrependBody_Mixed_ChangesTheBodyPartNotTheAttachments` | multipart/mixed with an attachment | Body changed, attachment untouched |
| `PrependBody_MissingHtmlPart_IsNeverSynthesised` | Text-only message with an HTML snippet configured | No HTML part created — that would flip the delivered body type for every recipient |
| `PrependBody_AttachmentOnlyMessage_ChangesNothingAndWarns` | Message with no body part at all | Nothing changed, warning returned |
| `PrependBody_NonAsciiBanner_SurvivesAnIso88591Body` | Banner with umlauts and CJK into a Latin-1 body | Readable after a round-trip — `SetText` updates the charset |
| `BuildHtmlFragment_WithoutHtml_EscapesTheTextAndConvertsNewlines` | Text containing `<b>` and a newline | Escaped first, then newline → `<br>` — an operator's `<` must not become markup |
| `BuildHtmlFragment_WithHtml_WrapsItInASingleBlock` | HTML snippet given | Wrapped in one `<div>` so it cannot merge into the surrounding markup |
| `SetHeader_ReplacesEveryExistingOccurrence` | Header present twice | Exactly one occurrence remains, with the new value |
| `AddHeader_KeepsExistingOccurrences` | Header present once | Two occurrences afterwards |
| `RemoveHeader_RemovesEveryOccurrence` | Header present twice | Both removed; the count is reported |
| `SetHeader_ValueWithNewlines_IsStripped` | Value containing `\r\nBcc: …` | CR/LF removed — header injection straight from a config file |
| `RemoveAttachments_ByExtension_RemovesOnlyMatchingOnes` | `.docm;.xlsm` against a PDF and a DOCM | Only the DOCM removed |
| `RemoveAttachments_ByExtension_AcceptsEntriesWithoutALeadingDot` | `docm` | Matches `.docm` |
| `RemoveAttachments_ByNamePattern_UsesWildcards` | `invoice-*` | Only the matching attachment removed |
| `RemoveAttachments_ByMinSize_RemovesTheLargeOnes` | Threshold 4096 against 64 B and 8 kB | Only the large one removed |
| `RemoveAttachments_InlineParts_AreKept` | Matching pattern against a cid-referenced image | Kept, with a warning — removing it would leave a dangling reference and a broken body |
| `RemoveAttachments_LastAttachmentGone_CollapsesTheMultipartWrapper` | Sole attachment removed from a mixed container | Container collapses to the body part |
| `RemoveAttachments_NoMatch_ChangesNothing` | `.exe` against a PDF | Attachment kept |
| `SetImportance_AcceptsTheDocumentedTokens` | High / low / Normal | Mapped, case-insensitively |
| `SetImportance_UnknownToken_ChangesNothingAndWarns` | "Urgent!" | No change, warning names the valid tokens |
| `PreservesWhitespace_CoversTheProseActionsOnly` | Every action type | Only subject and body actions preserve whitespace; token actions trim |
| `IsValueMissing_ProseAction_AcceptsAWhitespaceOnlyValue` | `" "`, `""`, null on a prefix action | Only empty and null count as missing — a prefix of a single space is a deliberate choice |
| `IsValueMissing_TokenAction_RejectsAWhitespaceOnlyValue` | `"  "` on SetImportance | Missing |
| `PrefixSubject_TrailingSpace_IsKept` | Prefix `"[EXTERNAL] "` | Subject becomes `"[EXTERNAL] Quarterly report"` — trimming would glue the tag onto the subject |
| `SuffixSubject_LeadingSpace_IsKept` | Suffix `" (unverified)"` | Leading space kept |
| `PrependBody_LeadingAndTrailingWhitespace_IsKept` | Indented banner | Indentation preserved — it carries the layout |
| `SetFrom_ChangesTheHeaderAndTheEnvelopeSender` | Rewrite the sender | Header and envelope both changed — the sending mailbox comes from the envelope |
| `SetReplyTo_TouchesOnlyTheReplyToHeader` | Set Reply-To | Reply-To set; From and the envelope sender unchanged |
| `AddressMatches_HandlesExactDomainAndWildcardEntries` | Exact, `@domain`, `*` wildcard, `;` list | Exact domain does not match a subdomain; everything else as documented |

### MessageRuleProcessor — the engine (`Infrastructure/Rules/MessageRuleProcessorTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Run_AppliesRulesInArrayOrder` | Two prefix rules | The second prefixes what the first produced; both recorded in order |
| `Run_StopProcessing_PreventsLaterRules` | First rule stops processing | The second never runs |
| `Run_StopProcessing_IsHonouredInAuditModeToo` | Audit rule with stop-processing | Nothing changed, but the later rule is still skipped — an audit run must follow the enforce path |
| `Run_DisabledRule_IsSkipped` | Disabled rule | No match recorded, message unchanged |
| `Run_GloballyDisabled_DoesNothing` | Engine switched off | No rule evaluated — the switch is honoured in the engine, not only in the caller, so the rule tester sees the truth |
| `Run_AuditMode_RecordsEverythingAndChangesNothing` | Audit rule with a subject action | Message unchanged; the action is recorded as not applied |
| `Run_AuditMode_StopsAtAWouldBeReject` | Audit rule that would reject, then another rule | Verdict stays Continue, but the later rule does not run |
| `Run_Reject_CarriesTheConfiguredCodeAndText` | Reject with 554 and a custom text | Verdict, code, text and the deciding rule reported |
| `Run_Reject_WithoutCode_UsesThePermanentDefault` | Reject with no code | 550 and the default text |
| `Run_Discard_ReportsTheDiscardVerdict` | Discard action | Discard verdict; the rule counts as discarded |
| `Run_TerminalAction_StopsLaterActionsInTheSameRule` | Reject followed by a subject action | The subject action never runs |
| `SanitiseReplyText_StripsControlCharactersAndFallsBack` | CR/LF, whitespace, empty | Control characters removed, trimmed, empty falls back to the default — a newline in an SMTP reply would let the rest be read as protocol |
| `SanitiseReplyText_OverlongText_IsCapped` | 500 characters | Capped at 200 |
| `NormaliseCode_KeepsOnlyRejectionCodes` | null, 250, 399, 600, 451, 554 | Only 4xx/5xx survive; anything else falls back to 550 |
| `Run_ProtectedMessage_SkipsBodyActionsButAppliesTheRest` | Signed/encrypted message with body, subject and header actions | Body action skipped with a warning; subject and header applied — those sit outside the signature |
| `Run_ProtectedMessage_StillRejects` | Signed message, reject rule | Rejected — protection must not neuter a refusal |
| `Run_ProtectedMessage_SkipsAttachmentRemoval` | Signed message, attachment action | Skipped; the rule counts as `skipped`, which is not the same as a dead rule |
| `Run_EveryRecipientRemoved_DiscardsInsteadOfQueueing` | Rule removes all recipients | Discard verdict — queueing would produce a delivery failure and an NDR to an innocent sender |
| `Run_TooManyRecipientsAfterRules_RejectsAtData` | Rule pushes the count over the limit | 554 during the session instead of a permanent failure hours later |
| `Run_SetFromToABlockedSender_IsRejected` | SetFrom to a blocked domain | 550 — the sender policy ran at MAIL FROM against the original address |
| `Run_SetFromToAPermittedSender_Proceeds` | SetFrom to an allowed address | Continues; the envelope sender changed |
| `Run_TooManyCustomHeaders_Warns` | Six `x-` headers added | Warning — over the limit Graph rejects the message and the retry drops every custom header |
| `Apply_NoRuleMatches_ReturnsTheSameByteArrayInstance` | No rule matches | The identical array is returned — an unchanged message is never re-serialised |
| `Apply_RulesDisabled_ReturnsTheSameByteArrayInstance` | Engine off | Identical array returned |
| `Apply_MessageChanged_ReSerialisesWithCrLfAndRoundTrips` | Subject prefixed | New bytes, CRLF line endings, parses back with the new subject |
| `Apply_EnvelopeChanged_ReturnsTheNewRecipientList` | Bcc recipient added | The returned recipient list carries it |
| `Apply_UnparsableMessage_SkipsEveryRuleAndReturnsItUntouched` | Garbage bytes with a reject rule configured | Continue verdict, original bytes — fail open |
| `Apply_ProcessorFailure_DeliversTheMessageUnmodified` | Options monitor throws mid-run | Error logged, message relayed unmodified — a rule-engine bug must not become a mail outage |
| `IsActive_ReflectsWhetherAnythingWouldRun` | No rules / disabled engine / disabled rule / active rule | Only the last one is active — lets the caller skip the MIME parse entirely |
| `Run_TwiceOverTheSameBytes_ProducesTheSameResult` | The same message bytes run through the rules twice | Identical result — the tester used to hold a parsed message that the first run mutated, so the second silently saw a different one and an attachment rule looked broken |
| `Run_AttachmentRemoval_MatchesAMessageBuiltLikeTheTesterBuildsOne` | Attachment removal against a message shaped like the tester builds | Removed — guards the seam between the sample message and the engine |
| `Run_WithoutExplain_RecordsNothingExtra` | Ordinary run | No per-rule explanation recorded — the mail path must not pay for a diagnostic it never reads |
| `Run_Explain_NamesTheConditionThatDidNotMatch` | Rule matching `.xml` against a message carrying a PDF | Reports the exact condition that failed — otherwise there is no way to tell a wrong rule from a message that simply does not fit |
| `Run_Explain_MatchingRuleIsReportedAsMatched` | Same rule against a message carrying an XML | Reported as matched |
| `Run_Explain_DisabledRuleSaysSo` | Disabled rule | Reported as switched off |
| `Run_Explain_RuleAfterAStopIsReportedAsNotReached` | Rule below one that stops processing | Reported as not reached — the other answer to "why did my rule do nothing" |
| `Run_Explain_DoesNotChangeWhatTheRulesDo` | The same rules run with and without the explanation | Identical message, matches and verdict — the explanation is reporting, never behaviour |
| `Run_Explain_MatchAny_SaysNoneOfTheConditionsMatched` | Any-rule where no condition holds | Says so, and lists the conditions |
| `Run_Explain_ReportsEveryRuleInOrder` | Matching, non-matching and disabled rule | All three reported, in configuration order |

### MessageRuleContext — the input snapshot (`Infrastructure/Rules/MessageRuleContextTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Create_ValidMessage_ExposesTheEnvelopeAndTheParsedMessage` | Bytes plus envelope and session | Envelope, subject, size, message id and session facts all present |
| `Create_UnparsableBytes_FlagsParseFailedInsteadOfThrowing` | Malformed bytes | No exception — the caller decides, and for the relay that means "deliver unmodified" |
| `EnvelopeRecipients_IsMutable_AndIsWhatDecidesDelivery` | Add a recipient to the context | The list is mutable; it is what actions change |
| `Split_MatchesTheSplitterTheDeliveryPathUses` | Message with two attachments | Attachment view equals `MimeMessageSplitter.Split` — a second notion of "attachment" would act on parts the delivery path classifies differently |
| `BodyText_And_BodyHtml_ReturnTheChosenRenderings` | multipart/alternative | Both renderings exposed separately |
| `BodyText_MissingPart_IsEmptyRatherThanNull` | HTML-only message | Text body is empty, not null |
| `BodyText_OverTheCap_IsTruncatedAndFlagged` | 5000-character body, 100-byte cap | Truncated to the cap and flagged |
| `BodyTruncated_StaysFalse_WhenNothingReadsTheBody` | Large body, no body condition | Never decoded — body views are materialised on demand |
| `Protection_ClassifiesTheStandardShapes` | multipart/signed with PKCS#7 and PGP, multipart/encrypted | Each classified correctly |
| `Protection_PlainMessage_IsNone` | Ordinary message | None |
| `Protection_Pkcs7Mime_UsesTheSmimeTypeParameter` | `signed-data` vs `enveloped-data` | Signed and Encrypted respectively |
| `Protection_NestedSignedPart_IsFound` | Signed part inside a multipart/mixed | Found — many mailers wrap a signed body to carry an attachment |
| `InvalidateDerived_RefreshesTheCachedViews` | Body changed behind the cache | The refreshed view reflects the change |

### MessageRulesOptionsValidator (`Infrastructure/Validation/MessageRulesOptionsValidatorTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Validate_Defaults_Succeed` | Default options | Success |
| `Validate_Disabled_SucceedsEvenWithBrokenRules` | Engine off, invalid limit, broken rule | Success — nothing is evaluated while it is off |
| `Validate_EnabledWithoutRules_Succeeds` | Enabled, no rules | Success |
| `Validate_NonPositiveMaxBodyScanBytes_Fails` | 0 / −1 | Startup failure — no content condition could ever match |
| `Validate_NonPositiveRegexTimeout_Fails` | 0 / −5 | Startup failure — every pattern would time out |
| `Validate_NonPositiveDiscardRetention_Fails` | 0 | Startup failure — evidence deleted as soon as it is written |
| `Validate_RuleWithInvalidRegex_StillSucceeds` | One rule with an uncompilable pattern | Success with a warning — one unusable rule must not take mail flow down |
| `Validate_RuleWithoutActions_StillSucceeds` | Rule with no actions | Success with a warning |
| `Validate_RuleWithUndeliverableHeader_StillSucceeds` | SetHeader on `List-Unsubscribe` | Success with a warning — the header just will not reach the recipient |
| `Validate_EnforcingRules_Succeed` | Enforce rule plus message storage | Success |

### ListReorder — rule ordering (`ConfigTool/ListReorderTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `MoveUp_MiddleItem_MovesItOnePlaceTowardsTheStart` | Move the middle item up | Order changed by one place |
| `MoveDown_MiddleItem_MovesItOnePlaceTowardsTheEnd` | Move the middle item down | Order changed by one place |
| `MoveUp_FirstItem_DoesNothingAndReportsIt` | First item | `false` and unchanged — the page must not mark the config dirty for a no-op |
| `MoveDown_LastItem_DoesNothingAndReportsIt` | Last item | `false` and unchanged |
| `MoveUp_ItemNotInTheList_DoesNothing` | Unknown item | `false` in both directions |
| `Move_SingleItemList_IsAlwaysANoOp` | One-element list | `false` in both directions |
| `Move_EmptyList_DoesNotThrow` | Empty list | No exception, `false` |
| `MoveUp_ThenMoveDown_RestoresTheOriginalOrder` | Up then down | Original order |

### MessageRuleValidation — page input rules (`ConfigTool/MessageRuleValidationTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ValidateCondition_ValidTextCondition_IsAccepted` | Subject contains "invoice" | Accepted |
| `ValidateCondition_UnsupportedPair_IsRejected` | DomainIs on a numeric field | Rejected |
| `ValidateCondition_HeaderWithoutName_IsRejected` | Header condition without a name | Rejected |
| `ValidateCondition_MissingValue_IsRejected` | Blank value for an operator that needs one | Rejected |
| `ValidateCondition_OperatorWithoutValue_NeedsNone` | IsEmpty with no value | Accepted |
| `ValidateCondition_InvalidRegex_IsRejected` | `([unclosed` | Rejected |
| `ValidateCondition_ValidRegex_IsAccepted` | `^INV-\d+$` | Accepted |
| `ValidateCondition_IpRange_MirrorsTheAddressRules` | CIDR, bare IP, `;` list, `123`, `/99`, nonsense | Only real addresses and ranges accepted — `123` is refused here even though the runtime would normalise it, because a typo becoming a rule for an unintended address is exactly the silent failure this catches |
| `ValidateCondition_NumericFieldWithText_IsRejected` | "many" on a numeric field | Rejected |
| `ValidateCondition_DomainWithoutAtSign_IsRejected` | `example.com` without `@` | Rejected |
| `OperatorsFor_MirrorsTheServiceSchema` | Every condition field | The page offers exactly the operators the runtime supports |
| `ValidateAction_ValidAction_IsAccepted` | PrefixSubject with a value | Accepted |
| `ValidateAction_MissingRequiredValue_IsRejected` | PrefixSubject with no value | Rejected |
| `ValidateAction_HeaderActionWithoutName_IsRejected` | SetHeader without a header name | Rejected |
| `ValidateAction_RecipientActionWithoutList_IsRejected` | AddRecipient without To/Cc/Bcc | Rejected |
| `ValidateAction_Address_UsesTheSameRuleAsEveryOtherPage` | Valid address, display-name form, `user@localhost`, blank | Accepted or refused exactly as `EmailValidation` decides — a different rule here would mean an address one page takes and another refuses |
| `ValidateAction_EveryAddressAction_SharesTheSameRule` | SetFrom, SetReplyTo, ReplaceRecipient | All four address actions go through the one shared rule |
| `ValidateAddressPattern_AcceptsTheShapesTheRuntimeMatches` | Exact, `@domain`, `*@domain`, `invoice-*@domain`, bare `*`, `;` list, nonsense | The Access Control grammar plus the wildcards the rule engine supports |
| `ValidateAction_RemoveRecipient_ValidatesThePattern` | Nonsense vs a domain entry as the address to match | Pattern validated — previously not checked at all |
| `ValidateAction_RejectCode_MustBeARejection` | 550, 554, 451, 250, 600 | Only 4xx/5xx accepted |
| `ValidateAction_AttachmentSizeThatIsNotANumber_IsRejected` | "big" as a byte count | Rejected |
| `ValidateAction_Importance_AcceptsOnlyTheKnownTokens` | High, low, Urgent | Only the documented tokens accepted |
| `DescribeActionWarning_UndeliverableHeader_IsFlagged` | `List-Unsubscribe` | Warned — not carried to Microsoft 365 |
| `DescribeActionWarning_CustomXHeader_IsNotFlagged` | `X-Relay-Policy` | No warning |
| `DescribeActionWarning_BodyActionWithoutHtml_ExplainsWhatIsDelivered` | Body action with no HTML version | Warns that only the HTML body is delivered when both exist |
| `DescribeActionWarning_SetFrom_MentionsTheSenderChecks` | SetFrom | Warns that the sending mailbox changes |
| `DescribeActionWarning_Discard_SaysNothingIsDelivered` | Discard | Warns that the sender is told the message was accepted |
| `FindProblems_ReportsWhatTheServiceWouldReport` | Section with an invalid pattern | Same problem the startup validator reports — the page delegates rather than re-deriving |
| `IsDuplicateName_IsCaseInsensitiveAndIgnoresTheRuleBeingEdited` | Same name in different case; the rule itself | Duplicate detected; editing a rule does not flag itself |
| `IsDuplicateName_BlankName_IsNotADuplicate` | Blank name | Not a duplicate |
| `ToOptions_UnknownEnumToken_FallsBackToTheSafeChoice` | `Enfroce` / `Either` | Audit and All — a typo must not silently start enforcing |
| `ToOptions_CarriesEveryFieldThroughUnchanged` | Fully populated section | Every scalar, condition and action reaches the runtime options |

### MessageRuleStatsReader (`ConfigTool/MessageRuleStatsReaderTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Read_MissingDatabase_ReturnsNothing` | No metrics.db | Empty — a fresh install is not an error |
| `Read_DatabaseWithoutTheTable_ReturnsNothing` | Database written before the table existed | Empty |
| `Read_GroupsByRuleAndMode` | Hits for two rules across both modes | One row per rule and mode, counted correctly |
| `Read_CountsEveryOutcomeSeparately` | modified / rejected / discarded / skipped | Four separate counters |
| `Read_IgnoresHitsOutsideTheWindow` | Window starting in the future | Empty |
| `ReadHitTotals_SumsBothModesPerRule` | Enforce and Audit hits for one rule | Summed per rule name |
| `ReadHitTotals_MissingDatabase_ReturnsAnEmptyMap` | No metrics.db | Empty map |

### MessageSnapshot — before/after comparison (`ConfigTool/MessageSnapshotTests.cs`)

The rule tester used to print the whole message twice and leave the reader to spot the difference.
The point of this class is subtraction, so the tests are mostly about what must **not** appear.

| Test | Scenario | Expected result |
|---|---|---|
| `Diff_IdenticalSnapshots_ReportsNothing` | Same snapshot twice | No changes |
| `Diff_UnrelatedFieldsStaySilent` | Only the subject moves | Only the subject is reported |
| `Diff_Subject_ReportsBothSides` | Subject prefixed | Old and new value |
| `Diff_AddedEnvelopeRecipient_ShowsAsEnvelopeAndBcc` | Envelope recipient added, headers untouched | Envelope and Bcc reported, To is not — that is exactly what a blind copy is |
| `Diff_ReorderedRecipients_IsNotAChange` | Same recipients, different order | Not a change; order carries no meaning in an address list |
| `Diff_AddedHeader_ReportsOnlyThatHeader` | One header added | Only that header — a message carries dozens, and printing them all would bury the one thing that happened |
| `Diff_ChangedHeaderValue_PairsTheOldAndNewValue` | Header value replaced | Reported as one change, not a removal plus an addition |
| `Diff_RemovedHeader_SaysSo` | Header removed | Reported as removed |
| `Diff_Importance_IsReported` | Importance raised | Reported |
| `Diff_BodyChange_IsReportedAndShortened` | Long body replaced | Reported, trimmed, and the trim is visible |
| `Diff_EmptyValue_ReadsAsNoneRatherThanBlank` | Subject cleared | Shows "(none)" rather than an empty gap |
| `Capture_DerivesBccFromTheEnvelope` | Envelope recipient in no header | Reported as Bcc |
| `Capture_NamesHeaderAddressesTheEnvelopeDoesNotConfirm` | To: header naming an address the envelope lacks | Listed as not delivered — it looks like a recipient in the message and is dropped |
| `Capture_ReportsAttachmentsWithTheirSizes` | One attachment | Name and byte size |

### MailPairLocator — message and metadata pairing (`ConfigTool/MailPairLocatorTests.cs`)

The service stores every message as `{id}.eml` plus `{id}.meta.json`. Half a pair is a normal
thing to find, so each case has to yield what it does hold rather than being refused.

| Test | Scenario | Expected result |
|---|---|---|
| `MetaPathFor_MessageFile_AppendsTheSidecarSuffix` | `abc123.eml` | `abc123.meta.json` |
| `EmlPathFor_Sidecar_StripsTheWholeDoubleExtension` | `abc123.meta.json` | `abc123.eml` — guards the near-miss where a naive `ChangeExtension` leaves `abc123.meta` and the lookup can never succeed |
| `MetaPathFor_IsCaseInsensitiveOnTheSuffix` | `.EML`, `.Eml` | Recognised |
| `MetaPathFor_SomethingOtherThanAMessage_IsNull` | `.txt`, a sidecar, blank, null | Null |
| `EmlPathFor_SomethingOtherThanASidecar_IsNull` | `.eml`, `.json`, blank, null | Null |
| `Resolve_CompletePair_FindsBothHalvesFromEitherSide` | Both files present, either one picked | Both paths returned |
| `Resolve_MessageWithoutASidecar_StillYieldsTheMessage` | Lone `.eml` | Message returned, no metadata — the envelope then comes from the headers |
| `Resolve_SidecarWithoutAMessage_StillYieldsTheSidecar` | Lone `.meta.json` | Metadata returned — refusing it would throw away the envelope, which cannot be derived from a message at all |
| `Resolve_UnrelatedFile_IsTakenAsAMessage` | `message.txt` | Treated as a message; whether it parses is the parser's answer to give |
| `Resolve_SidecarOfADifferentMessage_IsNotPairedUp` | `aaa.eml` next to `bbb.meta.json` | Not paired — matching is by exact stem |
| `Resolve_NoPath_YieldsNeitherHalf` | Blank, whitespace, null | Neither half |

### SampleMessageBuilder — rule tester input (`ConfigTool/SampleMessageBuilderTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Build_TextOnly_ProducesASinglePlainPart` | Text body only | One plain part — the shape decides what a body rule can do |
| `Build_HtmlOnly_ProducesASingleHtmlPart` | HTML body only | One HTML part |
| `Build_BothBodies_ProducesAnAlternative` | Both bodies | multipart/alternative |
| `Build_WithAttachments_WrapsTheBodyInAMixedContainer` | Two attachments | Body plus two attachments in a mixed container |
| `Build_SetsSenderRecipientsAndSubject` | Sender, two recipients, subject | All carried into the message |
| `Build_InvalidAddress_IsSkippedRatherThanThrowing` | Half-finished address in the form | No exception — the tester runs on whatever is typed |
| `Build_WithHeaders_AddsThem` | Custom header | Present in the message |
| `ParseRecipients_HandlesTheUsualSeparatorsAndBlanks` | Newlines, commas, semicolons, blanks | Split correctly; blank lines ignored |
| `ParseAttachments_NameOnly_UsesTheDefaultSize` | `report.pdf` | Default size applied |
| `ParseAttachments_NameAndSize_KeepsBoth` | `big.zip | 20480` | Name and size kept — without a size an attachment-size rule cannot be tried out at all |
| `ParseAttachments_UnparsableSize_FallsBackInsteadOfDroppingTheAttachment` | `report.pdf | huge` | Attachment kept at the default size; dropping it would look like the rule failing to match |
| `ParseAttachments_SeveralLinesAndBlanks_AreHandled` | Mixed line endings and blank lines | Parsed, blanks ignored |
| `ParseAttachments_Empty_YieldsNothing` | Blank and null | No attachments |
| `FormatAttachments_RoundTripsThroughParse` | Rendered, then parsed again | Same names and sizes — loading a message fills the box, and editing must see the same list |
| `Build_AttachmentWithASize_IsMatchableByASizeRule` | Attachment built from a spec with a size | The splitter reports that exact size, so a size rule can match it |
| `ParseHeaders_NameAndValue_AreSplitAtTheFirstColon` | `X-Link: https://example.com/x` | Split at the first colon only, so a value may contain one |
| `ParseHeaders_UnusableLine_IsSkipped` | No colon, empty name, blank | Skipped rather than becoming a nameless header |
| `FormatHeaders_RoundTripsThroughParse` | Rendered, then parsed again | Same headers |
| `Build_WithHeaders_MakesThemMatchableByAHeaderCondition` | Header entered in the form | Present on the message — without it a Header condition could not be tried out at all |
| `Build_Importance_ReachesTheMessage` | Low, Normal, High | Set on the message |
| `Build_Protection_IsClassifiedByTheService` | Signed, encrypted, neither | The service.s own classifier recognises the tester.s stand-in — otherwise a rule about signed mail could not be tried out |
| `Build_Signed_KeepsTheBodyReachable` | Signed sample | The body is still found by the splitter; rules skip changing it, they do not stop seeing it |
| `Build_Cc_LandsInTheCcHeaderNotInTo` | Cc entered separately | Reaches the Cc header, not To |
| `Build_HasNoBccParameter_BecauseABlindCopyIsEnvelopeOnly` | Message built with To and Cc | No Bcc header — a blind copy exists in the envelope and in no header |
| `Build_ToAndCc_AreBothVisibleToTheDeliveryView` | To, Cc and an envelope-only address | The snapshot reports them as To, Cc and Bcc — the three boxes round-trip through the view delivery uses |
| `Build_InvalidCcAddress_IsSkippedRatherThanThrowing` | Half-finished Cc address | No exception |

---

## Live Tests — `GraphMailer.Tests.Live` (opt-in, real M365 tenant)

> These tests talk to a **real Microsoft 365 test tenant** and are skipped unless credentials
> are configured. Credentials live **outside the repository**: .NET user secrets
> (id `GraphMailer.Tests.Live`, populate via `tools\set-live-test-secrets.ps1`),
> a gitignored `livesettings.local.json`, or `GRAPHMAILER_LiveTests__*` environment
> variables (CI). All test mail stays inside the tenant (SenderAddress → RecipientAddress).

### Graph Delivery (`GraphDeliveryLiveTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `SmallMessage_IsDelivered_ViaSendMail` | Message without large attachment, `saveToSentItems: true` (as for relayed SMTP mail) | Delivered via `sendMail` (Mail.Send) — verifies that the Sent Items copy needs no extra permission |
| `LargeAttachment_IsDelivered_ViaUploadSession` | 3.5 MB attachment | Delivered via draft + upload session (Mail.ReadWrite) |
| `FidelityMessage_WithHeadersImportanceAndInlineImage_IsDelivered` | Message-ID, In-Reply-To/References (MAPI 0x1042/0x1039), custom x-header, high importance, inline CID image | Graph accepts the full fidelity payload (a rejection would break every relayed message carrying these) |
| `SensitivityReceiptsAndSender_AreAcceptedByGraph` | `Sensitivity: Private` (MAPI 0x0036), `Disposition-Notification-To`, `Return-Receipt-To`, explicit `Sender` | Graph accepts all four — the private marking has no other route, Graph's message resource has no sensitivity property |
| `ManyCustomHeaders_AreCappedAndStillDelivered` | Nine `X-GraphMailer-Scan-*` headers | Delivered — capped at Graph's limit of five instead of failing with 400 `InvalidInternetMessageHeaderCollection` |
| `SensitivityAndReplyTo_SurviveExchangeProcessing` | Send with `Sensitivity: Private` + `Reply-To`, then poll the sender's Sent Items and read the message back | `Reply-To` and MAPI `0x0036` = 2 still on the stored message. Reads back from Sent Items rather than the recipient: the configured `RecipientAddress` is typically outside the test tenant. Graph echoes the id normalised (`Integer 0x36`), so both spellings are accepted |
| `UnknownSender_IsRejected_ByGraph` | Nonexistent sender mailbox | `GraphDeliveryException` with 404/ErrorInvalidUser and `IsPermanent == true` (fail-fast classification verified against real Graph) |
| `AliasSender_IsDelivered_WhenResolvedToUserId` | Alias as From, resolved object id as user key (requires `LiveTests:SenderAlias`) | Resolves and delivers |
| `MailboxlessSender_IsDelivered_ViaRelayMailbox` | Distribution group / public folder / mail user as From, sent through the relay mailbox (requires `LiveTests:RelayMailbox` + `LiveTests:MailboxlessSenderAddress` and a SendAs grant between them) | Direct attempt falls back to the relay and delivers with the original From |

### Graph Connectivity (`GraphConnectivityLiveTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ProbeAsync_AcquiresToken_WithRequiredRoles` | Health probe with configured credentials | Token acquired; `roles` claim contains Mail.Send, Mail.ReadWrite, User.Read.All |

### Sender Directory (`SenderDirectoryLiveTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `GetAllUsersAsync_ReturnsTheSenderMailbox` | Full tenant user sync (User.Read.All) | Sender mailbox present in directory |
| `FindBySmtpAddressAsync_KnownAddress_ReturnsUser` | On-demand lookup of the sender address | User with object id returned |
| `FindBySmtpAddressAsync_UnknownAddress_ReturnsNull` | Lookup of a nonexistent address | `null` |

---

### Message history — service and reader (`Infrastructure/Metrics/MessageTraceTests.cs`)

> Round trip through `metrics.db`: what `MetricsService.RecordTraceAsync` writes and what the ConfigTool's `MessageTraceReader` reads back.

| Test | Scenario | Expected result |
|---|---|---|
| `Receipt_creates_a_list_entry_with_its_steps` | First trace write with three steps | One list entry (status, subject, recipients, `HasTrace`), steps read back in order |
| `Later_updates_move_status_and_attempts_but_keep_what_was_known` | Receipt, then retry and delivery updates without subject/size | Status `sent`, subject and size kept, `FailedAttempts = 1`, "Sent late", three steps |
| `Status_null_keeps_the_current_status` | Update with `status = null`, attempts 3 | Status unchanged, attempts updated |
| `Filters_select_the_matching_messages` | Seven messages across all statuses | Queue / Delayed / Sent / Failed / Rejected / All each select exactly the right ones |
| `Search_finds_messages_by_address_subject_and_by_their_steps` | Search by subject, by a step's detail, by recipient, with LIKE wildcards | Matches found; `%` and `_` in the term are literal |
| `Newest_first_with_paging` | Five messages, limit 3 | Newest three, total 5, `HasMore` |
| `Disabled_metrics_record_nothing` | `Metrics:Enabled = false` | No list entry |
| `Cleanup_removes_history_not_touched_within_the_retention` | One entry last touched 40 days ago, retention 30 | Old entry and its steps removed, new one kept |
| `Reader_returns_nothing_for_a_missing_database` | `metrics.db` does not exist | Empty list, no steps, no receipt — no exception |
| `Receipt_facts_come_from_the_received_metrics_row` | `received` metrics row with port/TLS/user/size | `ReceiptFacts` for the reduced timeline of an older message |
| `Metrics_list_rebuilds_messages_that_have_no_history` | `received`/`sent`/`failed` rows from before 1.6.0, no archive | List entries with status sent / failed / unknown, attempts and last error, `HasTrace = false` |
| `Metrics_list_leaves_out_messages_that_have_a_history` | Same message in `message_traces` and `email_events` | Only the history entry — no duplicate |
| `Metrics_list_applies_filter_and_search` | Sent / Delayed / Failed / Queue filters and a search term | Matching rebuilt entries only; Queue and Rejected return none |
| `Metrics_list_returns_nothing_for_a_missing_database` | `metrics.db` does not exist | Empty list, no error |
| `Unreadable_database_reports_the_reason` | `metrics.db` is not a SQLite database (`ReadList`) | Empty list and the error message, not a silent empty page |

## Integration Tests — `GraphMailer.Tests.Integration`

> All SMTP integration tests run sequentially under the `"SmtpIntegration"` xUnit collection to avoid `Directory.SetCurrentDirectory` race conditions.

---

### Message history over SMTP (`Smtp/SmtpMessageTraceTests.cs`)

> The history the Messages page shows, as written by a real SMTP session: one trace write per message, once the SMTP outcome is decided.

| Test | Scenario | Expected result |
|---|---|---|
| `Accepted_message_is_traced_from_receipt_to_queue` | Clean message, scan in Enforce | One trace write, status `queued`; header carries sender, recipient, subject, client IP; steps SMTP → scan → SMTP in time order, receipt line names port/TLS/sign-in/recipients |
| `Malware_rejection_is_traced_as_rejected_with_its_reason` | Scanner reports malware, Enforce | Status `rejected`; subject parsed although nothing was queued; last step failed, "Rejected: malware found in 'invoice.docm'", detail starts "554 sent." |
| `Audit_mode_finding_is_traced_as_a_warning_and_the_message_continues` | Scanner reports malware, Audit | Status `queued`; a scan step with outcome warning "delivered anyway (audit mode)" |

### Malware scan over SMTP (`Smtp/SmtpMalwareScanTests.cs`)

> What an actual SMTP client sees and what ends up on disk. The unit tests cover the decision
> logic; a verdict that is correct in isolation is still a bug if the client is told to retry
> forever, or if a rejected message leaves a file behind. Every host runs a scripted scanner —
> the machine's real antimalware provider is never involved.

| Test | Scenario | Expected result |
|---|---|---|
| `Enforce_Detection_ClientGetsPermanentFailureAndNothingIsQueued` | Detection, mode Enforce | `SmtpCommandException` with `TransactionFailed` (554); queue directory empty |
| `Enforce_Detection_WritesABlockedRecordWithoutTheMessage` | Detection, mode Enforce | One `.meta.json` in `mail/blocked/` carrying part name + hash and `"Blocked": true`; **no `.eml`** — the record is metadata only |
| `Enforce_Detection_RecordsTheRejectionMetric` | Detection, mode Enforce | `RecordRejectionAsync("malware_detected", …)` recorded |
| `Audit_Detection_MessageIsAcceptedAndQueued` | Detection, mode Audit | No SMTP error; message queued |
| `Audit_Detection_RecordsTheDetectionAndTheDeliveredMessageUnderTheSameId` | Detection, mode Audit | Record with `"Blocked": false`; record id == queued message id |
| `Enforce_ScanFails_MessageIsStillDelivered` | Scanner errors, mode Enforce | Message delivered — a broken scanner must never become a mail outage |
| `Enforce_CleanMessage_IsDeliveredAndLeavesNoRecord` | Clean verdict, mode Enforce | Message queued; `mail/blocked/` empty |
| `Off_DetectingScanner_IsNeverConsulted` | Mode Off with a detecting scanner | Scanner not called; message queued |

---

### Message Rules over a real SMTP session (`Smtp/SmtpMessageRuleTests.cs`)

The unit tests cover the decision logic; these cover the wire contract and what ends up on disk —
the two things a sending application and an operator actually observe.

| Test | Scenario | Expected result |
|---|---|---|
| `Reject_ClientGetsTheConfiguredStatusAndNothingIsQueued` | Rule refuses with 554 and a custom text | Client sees a permanent failure, not a transient one; the queue stays empty |
| `Discard_ClientIsTold250ButNothingIsQueued` | Rule discards | Client sees an ordinary acceptance; nothing queued; a record is written under `mail\blocked\` — the only trace a discarded message leaves |
| `RulesDisabled_MessageIsQueuedUnchanged` | Engine off | Message queued exactly as sent |
| `PrefixSubject_ChangesTheQueuedMessageAndItsMetadata` | Subject prefix rule | Both the queued `.eml` and its metadata carry the new subject |
| `PrefixSubject_KeepsTheTrailingSpaceAllTheWayToTheQueue` | Prefix `"[EXTERNAL] "` over a real session | The space survives the config file, the binder and the engine — a trim anywhere on that path glues the tag onto the subject |
| `SuffixSubject_KeepsTheLeadingSpace` | Suffix `" (unverified)"` over a real session | Leading space preserved |
| `AddBccRecipient_ReachesTheEnvelopeButNotTheMessage` | Bcc rule | Address in the queued envelope, absent from the message — a Bcc header would be ignored on delivery and would leak the blind copy into the archive |
| `RemoveRecipient_LeavesTheEnvelopeAndTheHeader` | Remove one recipient, add another | Gone from the envelope **and** the header — a header-only removal would deliver to them as an invisible blind copy |
| `RemoveAttachments_DropsThemFromTheQueuedMessageAndTheCount` | `.docm` attachment removed | Attachment gone from the message and the recorded count |
| `AddHeader_ReachesTheQueuedMessage` | `X-GraphMailer-Policy` added | Present in the queued message |
| `AuditRule_QueuesTheMessageUnchanged` | Audit-mode subject rule | Message queued unchanged |
| `StopProcessing_PreventsLaterRules` | First rule stops processing | Only the first rule's change is present |
| `ConditionThatDoesNotMatch_LeavesTheMessageAlone` | Recipient-domain condition that does not match | Message queued unchanged |

---

### Service Lifecycle (`ServiceLifecycleTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Host_StartsAndStops_WithoutException` | Full `IHost` start + stop cycle | No exception |
| `Host_StopAsync_CompletesWithinTimeout` | Stop with 5 s cancellation token | Completes within timeout |
| `Host_MultipleStartStop_DoesNotThrow` | 3 consecutive start/stop cycles | No exception in any cycle |

---

### SMTP → Graph fidelity (`Smtp/SmtpFidelityTests.cs`)

The only place the whole chain runs together: a real SMTP session queues the message, the
queued `.eml` + `.meta.json` are read back from disk, and the result goes through the same
`GraphMessageBuilder.BuildMessage` translation the queue processor uses. The envelope therefore
comes from actual `RCPT TO` commands rather than a literal in the test. No tenant required.

| Test | Scenario | Expected result |
|---|---|---|
| `HeaderRecipientWithoutRcptTo_IsNotDeliveredTo` | `To:` lists two addresses, client sends `RCPT TO` for one (per-domain splitting) | Only the envelope address delivered to; the header-only address dropped |
| `RcptToWithoutHeaderEntry_BecomesBccRecipient` | Envelope address absent from every header (a real Bcc) | Delivered as a BCC recipient |
| `EveryEnvelopeRecipient_EndsUpInExactlyOneField` | Envelope spanning To + Cc + a blind address | To ∪ Cc ∪ Bcc reproduces the envelope exactly, no duplicates (the no-loss guarantee) |
| `SensitivityPrivate_SurvivesTheWholeChain` | `Sensitivity: Private` submitted over SMTP | MAPI `Integer 0x0036` = 2 on the translated message |
| `ReplyTo_SurvivesTheWholeChain_AndIsNotEnvelopeFiltered` | `Reply-To` address that is not an envelope recipient | Preserved with its display name — Reply-To is not a delivery target and must not be envelope-filtered |
| `ImportanceReceiptsAndSender_SurviveTheWholeChain` | High importance, `Sender:`, both receipt headers | Importance, `Sender`, `isReadReceiptRequested`, `isDeliveryReceiptRequested` all set |
| `ManyCustomHeaders_AreCappedSoTheMessageStaysDeliverable` | Nine `X-Scanner-*` headers submitted over SMTP | Capped at 5 — uncapped this message would be rejected with 400 and NDR'd |

---

### SMTP Relay — Basic Auth & TLS (`Smtp/SmtpRelayTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `PlainSmtp_NoAuthRequired_NoCredentials_AcceptsMail` | Plain SMTP, auth not required, no credentials | Mail accepted |
| `PlainSmtp_ValidCredentials_AcceptsMail` | Plain SMTP, valid credentials supplied | Mail accepted |
| `PlainSmtp_WrongCredentials_RejectsSubsequentMail` | Wrong password → `Auth:Failed` flag set | Subsequent `MAIL FROM` rejected with `SmtpCommandException` |
| `PlainSmtp_FailedThenSuccessfulAuthOnSameConnection_AcceptsMail` | Wrong password, then correct password on the SAME connection | Mail accepted (regression: the `Auth:Failed` flag is cleared by a successful re-authentication) |
| `PlainSmtp_AuthRequired_NoCredentials_RejectsMail` | Auth required, no credentials | `ServiceNotAuthenticatedException` |
| `PlainSmtp_AuthRequired_ValidCredentials_AcceptsMail` | Auth required, correct credentials | Mail accepted |
| `IpBlocking_AfterExceedingFailureThreshold_RejectsMail` | 3 failed auth attempts, threshold = 3 | Next `MAIL FROM` from same IP rejected |
| `StartTls_NoAuthRequired_NoCredentials_AcceptsMail` | STARTTLS, auth not required | Mail accepted over encrypted channel |
| `StartTls_ValidCredentials_AcceptsMail` | STARTTLS + valid credentials | Mail accepted |
| `ImplicitTls_NoAuthRequired_NoCredentials_AcceptsMail` | Implicit TLS (`SslOnConnect`), auth not required | Mail accepted |
| `ImplicitTls_ValidCredentials_AcceptsMail` | Implicit TLS + valid credentials | Mail accepted |

---

### SMTP Relay — IP & Address Filtering (`Smtp/SmtpFilterTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `IpWhitelist_ClientIpInWhitelist_AcceptsMail` | `127.0.0.1` in IP whitelist | Mail accepted |
| `IpWhitelist_ClientIpNotInWhitelist_RejectsMail` | Whitelist set to `10.0.0.1`; client is `127.0.0.1` | `MAIL FROM` rejected |
| `IpWhitelist_CidrInWhitelist_AcceptsMail` | Whitelist CIDR `127.0.0.0/8` covers `127.0.0.1` | Mail accepted |
| `IpBlacklist_ClientIpBlacklisted_RejectsMail` | `127.0.0.1` in IP blacklist | `MAIL FROM` rejected |
| `IpBlacklist_CidrCoversClientIp_RejectsMail` | Blacklist CIDR `127.0.0.0/8` covers `127.0.0.1` | `MAIL FROM` rejected |
| `IpBlacklist_OtherIpBlacklisted_AcceptsMail` | Only `10.0.0.1` blacklisted; client is `127.0.0.1` | Mail accepted |
| `SenderFilter_AllowedSenders_MatchingAddress_AcceptsMail` | `sender@example.com` on allowed-senders list | `MAIL FROM` accepted |
| `SenderFilter_AllowedSenders_NonMatchingAddress_RejectsMail` | Sender not on allowed-senders list | `MAIL FROM` rejected |
| `SenderFilter_BlockedSenders_MatchingAddress_RejectsMail` | Sender on blocked-senders list | `MAIL FROM` rejected |
| `SenderFilter_AllowedDomainWildcard_MatchingSender_AcceptsMail` | `@example.com` wildcard matches `sender@example.com` | `MAIL FROM` accepted |
| `SenderFilter_AllowedDomainWildcard_OtherDomain_RejectsMail` | `@example.com` wildcard, sender is `other@other.com` | `MAIL FROM` rejected |
| `RecipientFilter_AllowedRecipients_MatchingAddress_AcceptsMail` | `recipient@example.com` on allowed-recipients list | `RCPT TO` accepted |
| `RecipientFilter_AllowedRecipients_NonMatchingAddress_RejectsMail` | Recipient not on allowed-recipients list | `RCPT TO` rejected |
| `RecipientFilter_BlockedRecipients_MatchingAddress_RejectsMail` | Recipient on blocked-recipients list | `RCPT TO` rejected |
| `PerUserFromRestrictions_AllowedAddress_AcceptsMail` | Authenticated user sends from address in their `FromRestrictions` | `MAIL FROM` accepted |
| `PerUserFromRestrictions_ForbiddenAddress_RejectsMail` | Authenticated user sends from address outside their `FromRestrictions` | `MAIL FROM` rejected |
| `PerUserFromRestrictions_DomainWildcard_AllowedAddress_AcceptsMail` | `FromRestrictions` contains `@example.com`; user sends from `carol@example.com` | `MAIL FROM` accepted |
| `NullReversePath_MailFromEmpty_IsAcceptedAndQueued` | Raw SMTP session with `MAIL FROM:<>` (bounce/DSN sender, RFC 5321 §4.5.5) | 250 at MAIL FROM/RCPT/DATA; message lands in the queue (MailKit cannot send an empty reverse path, hence raw sockets) |

---

### SMTP Relay — TLS Certificate Fallback (`Smtp/SmtpCertificateFallbackTests.cs`)

> These tests document and verify the intentional security trade-off: when no certificate is found, the endpoint degrades to plain SMTP rather than refusing to start (see `SmtpRelayService.cs`). With `Certificate.FailClosed = true` the fallback is disabled — the listener is not started at all.

| Test | Scenario | Expected result |
|---|---|---|
| `StartTls_MissingCertificate_TlsRequiringClient_CannotConnect` | StartTLS mode, no cert; client uses `SecureSocketOptions.StartTls` | `ConnectAsync` throws (STARTTLS not advertised in EHLO) |
| `StartTls_MissingCertificate_PlainClient_CanConnectAndSend` | StartTLS mode, no cert; client uses plain SMTP | Mail accepted (endpoint degraded to plain) |
| `StartTls_MissingCertificate_OptionalTlsClient_ConnectsInPlain` | StartTLS mode, no cert; client uses `StartTlsWhenAvailable` | Connection succeeds but `client.IsSecure == false` (unencrypted — security risk) |
| `ImplicitTls_MissingCertificate_TlsClient_CannotConnect` | Implicit TLS mode, no cert; client uses `SslOnConnect` | `ConnectAsync` throws (TLS handshake fails against plain-text server) |
| `ImplicitTls_MissingCertificate_PlainClient_CanConnectAndSend` | Implicit TLS mode, no cert; client uses plain SMTP | Mail accepted (endpoint degraded to plain) |
| `StartTls_MissingCertificate_FailClosed_ListenerDoesNotStart` | StartTLS mode, no cert, `Certificate.FailClosed = true` | Port stays closed — `ConnectAsync` fails; no plain fallback |
| `StartTls_WithCertificate_FailClosed_ListenerStartsNormally` | StartTLS mode, cert present, `FailClosed = true` | STARTTLS works normally (`client.IsSecure == true`); fail-closed only bites when the cert is missing |

---

### SMTP Relay — Sender Validation (`Smtp/SmtpSenderValidationTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `ValidSender_IsAccepted` | Scripted directory returns `Valid` | Message accepted |
| `UnknownSender_IsRejectedAtMailFrom` | Scripted directory returns `Unknown` | `SmtpCommandException` (550) at MAIL FROM, nothing queued |
| `IndeterminateValidation_FailOpen_Accepts` | `Indeterminate`, `FailClosed=false` | Message accepted (fail-open) |
| `IndeterminateValidation_FailClosed_Rejects` | `Indeterminate`, `FailClosed=true` | `SmtpCommandException` at MAIL FROM |
| `ValidationDisabled_UnknownSender_IsAccepted` | Feature off, directory would reject | Message accepted — toggle wins |
| `KnownDomainSender_AcceptMailboxlessEnabled_IsAccepted` | `KnownDomain`, option on | Accepted — mail-enabled public folders have no Graph representation, only their domain |
| `KnownDomainSender_AcceptMailboxlessDisabled_IsRejected` | `KnownDomain`, option off (default) | `SmtpCommandException` — without the opt-in a directory miss stays a rejection |
| `SenderWithAnExplicitRoute_IsAccepted_EvenWhenTheDirectoryRejects` | Directory says `Unknown`, an explicit route covers the address | Accepted — the route is a deliberate statement that the sender exists |
| `SenderWithoutARoute_IsStillRejected_WhenTheDirectoryRejects` | Directory says `Unknown`, route covers a different address | `SmtpCommandException` — the exemption applies only where it is configured |

---

### SMTP Relay — Size Limit (`Smtp/SmtpSizeLimitTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `SizeLimit_MessageWithinLimit_AcceptsMail` | Server configured with 1 KB limit; message body = 100 bytes | Mail accepted |
| `SizeLimit_MessageExceedsLimit_RejectsMail` | Server configured with 1 KB limit; message body = 5 KB | `SmtpCommandException` (server rejects DATA) |
| `SizeLimit_Advertised_InEhloCapabilities` | Server configured with 1 KB limit; client reads EHLO | `SmtpCapabilities.Size` flag present; `client.MaxSize == 1024` |

---

### SMTP Relay — Session Tracking & Rejection Statistics (`Smtp/SmtpSessionTrackingTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Session_ClientQuits_RecordsCleanOutcomeWithQuitStage` | Client sends mail and disconnects with QUIT | `RecordSmtpSessionAsync` with `Outcome=Clean`, `LastStage=quit`, correct listener port and client IP |
| `Session_ClientDropsAfterAuth_RecordsAbortedWithAuthStage` | Client authenticates, then drops without QUIT (monitoring-probe pattern) | Session recorded as `Aborted` with `LastStage=auth` and `Authenticated=true` |
| `Session_OverStartTls_RecordsTlsFlag` | Clean session over STARTTLS | Session record has `Tls=true` |
| `BlacklistedIp_RecordsIpBlacklistRejection` | Client IP on the blacklist sends MAIL FROM | `RecordRejectionAsync("ip_blacklist", ip, port)` exactly once |
| `NotWhitelistedIp_RecordsIpNotWhitelistedRejection` | Whitelist configured that excludes the client | `RecordRejectionAsync("ip_not_whitelisted", …)` exactly once |
| `FailedAuth_RecordsAuthFailedRejection` | AUTH with wrong password | `RecordRejectionAsync("auth_failed", …)` recorded |
| `BlockedRecipient_RecordsBlockedRecipientRejection` | RCPT TO a blocked recipient | `RecordRejectionAsync("blocked_recipient", …)` exactly once |
| `ReceivedMail_RecordsListenerAuthAndTlsContext` | Authenticated mail on a plain listener | `ReceivedEmailEvent` carries listener port, client IP, `Authenticated=true`, the auth user and `Tls=false` |
| `AbortedSession_LogsSummaryWithOutcomeAndStage` | Authenticated client drops without QUIT | One Information log line `Session ended … outcome=aborted … last stage=auth` (the operator's in-log abort signal) |
| `Session_EveryLineCarriesTheSessionIdAndTheSummaryListsTheQueuedMessage` | One message sent over one connection | `Connection accepted`, `Queued` and `Session ended` carry the same `(session xxxxxxxx)` scope; the summary contains `messages=<queue id>` |
| `Session_NothingQueued_SummarySaysMessagesNone` | Connect and QUIT without a message | Summary contains `messages=none` |
| `Session_LogsSummaryWithClientAnnouncedHeloName` | Client greets with `LocalDomain = legacy-app.example.local` | Summary line contains `helo=legacy-app.example.local` (distinguishes clients behind one IP) |
| `Session_ClientNeverGreets_LogsSummaryWithHeloNone` | Raw client sends QUIT without HELO/EHLO | Summary line contains `helo=(none)` instead of an empty field |
| `OneSession_TwoMessagesToDifferentRecipients_BothQueued` | MailKit sends two messages on one connection, the second to two recipients | Two `.eml` in the queue; summary lists `MAIL,RCPT,DATA,MAIL,RCPT,RCPT,DATA,QUIT` |
| `Data_ContentThatIsNoMailMessage_IsRejectedWith554AndNotQueued` | Raw session whose DATA starts with a line that is no header | `554` after the final dot; queue empty |
| `MailFrom_LessFreeDiskSpaceThanTheReserve_IsRefusedWith452AndClientCanRetry` | `MinFreeDiskSpaceMb = int.MaxValue` | `452` at MAIL FROM; nothing queued |
| `OneSession_RsetBetweenTransactions_NextMessageQueued` | Raw client: MAIL, RSET, MAIL, RCPT, DATA | One message queued, outcome clean |
| `IdleClient_IsClosedAfterIdleTimeout_AndLoggedWithReason` | Idle timeout 2 s; client sends HELO + MAIL FROM, then waits | Server answers `421 4.4.2 … Timeout: no command for 2 seconds …` and closes; Information summary `outcome=cancelled`, `commands=HELO,MAIL`, `reason=idle timeout … 2 s` |
| `LongSession_IsEndedAtSessionTimeout_AndLoggedWithReason` | Session timeout 2 s, idle 30 s; client waits after MAIL FROM | Server answers `421 4.4.2 … Session time limit of 2 seconds reached …` (the library sent nothing); Information summary `outcome=cancelled … reason=session time limit of 2 s` |
| `SessionLimitDuringUpload_ClosesConnection_NoMessageQueued` | Session timeout 2 s; client stops mid-DATA | Connection closed without a reply, summary with the session-limit reason, nothing queued |
| `IdleAfterStartTls_ClientGets421OverTls` | StartTls listener, idle 2 s; client takes STARTTLS, sends EHLO over TLS, then only reads | `421 4.4.2 … Timeout: no command for 2 seconds …` arrives through TLS; summary `outcome=cancelled`, `tls=yes`, `reason=idle timeout` |
| `ImplicitTls_IdleAfterHandshake_ClientGets421` | Tls listener (implicit), idle 2 s; client does the handshake, EHLO, then only reads | The same `421 4.4.2` line arrives encrypted — the idle clock runs once the first command is done |
| `ImplicitTls_NoHandshake_ClosedAtSessionLimitWithoutPlainText` | Tls listener, session 2 s; raw TCP client never starts the handshake | Connection closed without any byte sent; log names `session time limit of 2 s` |
| `UnparsableRcpt_ThenTimeout_SummaryNamesTheErrorReply` | `RCPT TO:<a@…; b@…>` refused with 5xx, then the client waits (idle 2 s) | Summary contains `reason=idle timeout` (after the `421 4.4.2` reply) and `last error sent: 5…` — the refused line was logged nowhere before |
| `ActiveSession_WithinSessionTimeout_StaysOpen` | Session timeout 4 s; NOOP after 3 s | Session still answers `250` and quits cleanly |

---

### SMTP Relay — Connection Gate & Required STARTTLS (`Smtp/SmtpConnectionGateTests.cs`)

IP lists, the automatic block and the connection limits are applied the moment a client connects: a refused client gets one line and no session. Also covers listeners that require STARTTLS. These tests talk to a real listener over raw TCP or MailKit.

| Test | Scenario | Expected result |
|---|---|---|
| `BlacklistedAddress_IsRefusedWithOneLineBeforeAnySession` | `127.0.0.1` on the blacklist, raw TCP connect | First line starts with `554 `, then the server closes; `ip_blacklist` rejection recorded; no connection left counted |
| `AddressOutsideTheWhitelist_IsRefusedAtConnect` | Whitelist `10.99.0.0/16`, client on loopback | `554 ` at connect; `ip_not_whitelisted` rejection recorded |
| `WhitelistedAddress_IsGreetedAndCanSend` | Whitelist `127.0.0.0/8` | `220 ` greeting; a mail sent with MailKit lands in the queue |
| `AddressBlockedAfterFailedSignIns_IsRefusedAtTheNextConnect` | IP blocking threshold 3, failed AUTH attempts until the address is blocked | Next raw connect gets `554 `; `ip_blocked` rejection recorded |
| `ImplicitTlsListener_RefusedAddress_IsClosedWithoutPlainText` | Implicit-TLS listener, `127.0.0.1` blacklisted | Connection closed without any line — nothing readable may be sent before the TLS handshake |
| `PerAddressLimit_FurtherConnectionIsAskedToRetry_AndASlotFreedIsUsableAgain` | Per-address limit 2, third connection; then the first client drops without QUIT | Third gets `421 ` and is closed, `connection_limit_per_ip` recorded; after the drop the slot is freed and a fourth connection is greeted with `220 ` |
| `TotalLimit_FurtherConnectionIsAskedToRetry` | Total limit 1, per-address off, second connection | `421 `; `connection_limit` rejection recorded |
| `LimitsSwitchedOff_ManyConnectionsAtOnce_AreAllGreeted` | Both limits 0, 60 simultaneous connections | Every one greeted with `220 ` |
| `ManySessionsOneAfterAnother_NeverRunIntoTheLimit_AndLeaveNoSlotBehind` | Limits 2 / 2, 12 messages sent one after another | All 12 queued; active connections return to 0 — every way a session ends gives its slot back |
| `SessionEndedByTheIdleTimeout_GivesItsSlotBack` | Per-address limit 1, idle timeout 1 s, client connects and waits | Slot freed after the timeout; the next connection is greeted with `220 ` |
| `StartTlsRequired_MailWithoutStartTls_IsRefusedWith530` | STARTTLS listener with `RequireTls`, client sends without STARTTLS | Refused with `530` (`5.7.0 … STARTTLS`); nothing queued; `tls_required` rejection recorded once |
| `StartTlsRequired_MailAfterStartTls_IsAccepted` | Same listener, client upgrades with STARTTLS | Mail queued |
| `StartTlsOptional_MailWithoutStartTls_IsStillAccepted` | STARTTLS listener, `RequireTls = false`, plain send | Mail queued — the setting an upgraded installation keeps for listeners that were optional |
| `StartTlsRequired_ButNoCertificate_NeverAcceptsMailInTheClear` | STARTTLS listener with `RequireTls`, no certificate available | Send refused naming STARTTLS; nothing queued — "required" must not quietly fall back to plain text |
| `RequireTlsOnAPlainListener_HasNoEffect` | Plain listener with `RequireTls = true` left over | Mail queued — the flag only applies to STARTTLS listeners |

---

### MetricsService (`Infrastructure/Metrics/MetricsServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Constructor_CreatesDataDirectory` | Service constructed with a temp `BasePath` | `data/` directory is created |
| `RecordEmailReceivedAsync_Enabled_InsertsRow` | Metrics enabled; record email received | DB file exists; no exception |
| `RecordEmailSentAsync_Enabled_InsertsRow` | Metrics enabled; record email sent | No exception |
| `RecordEmailFailedAsync_Enabled_InsertsRow` | Metrics enabled; record email failed | No exception |
| `RecordEmailQueuedAsync_Enabled_InsertsRow` | Metrics enabled; record email queued | No exception |
| `RecordPerfMetricAsync_Enabled_InsertsRow` | Metrics enabled; record perf metric | No exception |
| `RecordEmailReceivedAsync_Disabled_DoesNotInsert` | `Enabled = false`; record email received | No exception (silently skipped) |
| `CleanupOldRecordsAsync_RemovesExpiredRows` | `RetentionDays = 0`; email/session/rejection rows recorded, then cleanup | All three tables are empty afterwards (bucket tables honour retention too) |
| `RecordEmailReceivedAsync_Enabled_StoresRecipientsAndSubject` | Metrics enabled; record with two recipients and a subject | `to_addrs` column contains comma-separated addresses; `subject` column contains the subject |
| `RecordEmailReceivedAsync_StoresReceptionContext` | Received event with IP, listener, TLS, auth user, CC/BCC and attachment data | All v2 reception columns (`client_ip`, `listener_port`, `tls`, `authenticated`, `auth_user`, `cc_count`, `bcc_count`, `attachment_count`, `attachment_bytes`) hold the values |
| `RecordEmailSentAsync_StoresDeliveryContext` | Sent event with retries, variant `draftUpload`, queue latency, attachments | v2 delivery columns (`retry_count`, `delivery_variant`, `queue_latency_ms`, `attachment_count`, `attachment_bytes`) hold the values |
| `RecordEmailFailedAsync_StoresRetryCountAndPermanentFlag` | Failed event with `retryCount = 2`, `permanent = true` | `retry_count` = 2 and `permanent` = 1 in the row |
| `RecordSmtpSessionAsync_SameBucketKey_IncrementsCountAndDuration` | Two sessions with the identical bucket key (IP/port/outcome/stage/TLS/auth) | One aggregate row with `count` = 2 and summed `total_duration_ms` (UPSERT) |
| `RecordSmtpSessionAsync_DifferentOutcome_CreatesSeparateBucketRow` | Same IP/port, one clean and one aborted session | Two separate aggregate rows |
| `RecordRejectionAsync_SameBucketKey_IncrementsCount` | `auth_failed` twice + `ip_blacklist` once from the same IP/port | `auth_failed` row has `count` = 2; `ip_blacklist` row has `count` = 1 |
| `GetAggregatesAsync_CountsByType_IgnoringQueued` | 2 received (1 with attachments), 1 queued, 2 sent (1 retried via upload), 1 failed | Received/Sent/Failed = 2/2/1; attachment, first-try/after-retry, upload and latency counters match; queued events not counted |
| `GetAggregatesAsync_CountsSessionsAndRejections` | 2 sessions (1 aborted, TLS+auth) and 5 rejections across the reason groups | Session totals/aborted/TLS/auth and the grouped rejection counters (IP/auth/sender/recipient/size) match |
| `GetAggregatesAsync_ExcludesEventsBeforeSince` | Event recorded, then aggregated with a `since` in the future | All counters zero — the watermark window is respected |
| `Constructor_FreshDb_StampsCurrentSchemaVersion` | New database created | `PRAGMA user_version` == `MetricsService.SchemaVersion` |
| `Constructor_OldDbWithoutClientIp_MigratesColumnAndStampsVersion` | Pre-versioning DB (no `client_ip`, `user_version` 0) | `client_ip` + v2 columns added by the migration; `user_version` stamped to current |
| `Constructor_V1Db_MigratesToV2KeepingExistingRows` | Exact v1-shaped DB with one row, `user_version` 1 | All v2 columns added, existing row kept with default values, session/rejection tables created, version stamped |
| `Constructor_V2Db_GainsTheMalwareTableAndStampsV3` | v2-shaped DB, `user_version` 2 | `malware_detections` created and version stamped to 3 |
| `RecordMalwareDetection_CountsBlockedAndAuditSeparately` | Two blocked findings and one audit finding | Counted apart — the audit figure is what shows an operator what enforcement *would* have stopped |
| `RecordMalwareDetection_DoesNotTouchTheRejectionStatistics` | One audit-mode finding | `smtp_rejection_stats` stays empty — the reason the table exists at all: an audit finding rejected nothing |
| `Constructor_V3Db_GainsTheRuleHitTableAndStampsV4` | v3-shaped DB, `user_version` 3 | `message_rule_hits` created and version stamped to 4 |
| `RecordRuleHit_InsertsThenIncrementsTheSameBucket` | Two Enforce hits and one Audit hit for the same rule | One row per mode, counted 2 and 1 (UPSERT) |
| `RecordRuleHit_CountsEachOutcomeSeparately` | modified / rejected / discarded / skipped | Four rows — merging them would hide whether a rule changes mail or refuses it |
| `RecordRuleHit_RuleNameIsStoredVerbatimAndNotInterpreted` | Rule named with an SQL fragment | Stored verbatim — rule names are operator-authored and always travel as a bound parameter |
| `RecordRuleHit_DoesNotTouchTheRejectionStatistics` | One rule hit with outcome `rejected` | `smtp_rejection_stats` stays empty — the store records the rejection separately, so the counters cannot double up |
| `CleanupOldRecords_PrunesExpiredRuleHits` | Rule hit aged past the retention window | Row deleted by the retention sweep |

---

### MetricsDatabase (`Infrastructure/Metrics/MetricsDatabaseTests.cs`)

A semicolon is legal in a Windows folder name, and the data directory can be moved
(`GRAPHMAILER_DATA_DIR`, `Metrics:BasePath`). The fixture's temp folder contains one on purpose.

| Test | Scenario | Expected result |
|---|---|---|
| `ConnectionString_PathWithSemicolon_KeepsTheWholePathAsDataSource` | Path with a `;` in a folder name | Parsed `DataSource` equals the full path — an interpolated `Data Source=…` would cut it at the semicolon |
| `ConnectionString_Default_OpensReadWriteCreate` | No `readOnly` argument | Mode `ReadWriteCreate` (the service creates the file on first use) |
| `ConnectionString_ReadOnly_OpensReadOnly` | `readOnly: true` | Mode `ReadOnly` (statistics pages and reports never modify the file) |
| `MetricsService_BasePathWithSemicolon_WritesEventsThatReadOnlyConnectionsCanRead` | `MetricsService` with a `BasePath` containing `;`, one received event | The event is written and read back through a read-only connection |

---

### MetricsQueries — shared statistics queries (`Infrastructure/Metrics/MetricsQueriesTests.cs`)

The read queries the weekly report, the Status page and the Metrics page share. Each test builds an
in-memory database with the real schema (`MetricsSchema.Apply`).

| Test | Scenario | Expected result |
|---|---|---|
| `ReadSummary_EventsInsideAndOutsideWindow_CountsOnlyTheWindow` | Received, sent and failed events in the window, one sent event the day before | Counts, volume, average and peak duration and distinct senders cover the window only; success rate 66.67 % |
| `ReadSummary_EmptyDatabase_ReturnsZerosAndNoDurations` | No events | All counts 0, durations and success rate `null` |
| `ReadSummary_ZeroDuration_LeftOutOfTheAverage` | Deliveries with 0 ms and 500 ms | Average 500 ms (0 means not measured) |
| `CountEvents_EventAtUpperBound_IsExcluded` | Event exactly at the window end | Not counted in `[from, to)`; counted in an open window |
| `TopSenders_MoreSendersThanLimit_ReturnsBusiestFirst` | Three senders and an empty sender, limit 2 | The two busiest, most first; empty sender ignored |
| `TopClientIps_ReceivedEvents_CountsPerAddress` | Received events from two addresses, one sent event | Counts per address from received events only |
| `TopClientIps_DatabaseWithoutClientIpColumn_ReturnsEmpty` | Table from an old build without `client_ip` | Empty list, no exception |
| `CountPermanentFailures_DatabaseWithoutPermanentColumn_ReturnsNull` | Table without `permanent` | `null`, no exception |
| `CountPermanentFailures_MixedFailures_CountsOnlyPermanent` | One permanent and one transient failure | 1 |
| `CountsPerBucket_Daily_GroupsSentAndFailedPerDay` | Sent and failed events on two days, one received | Two day keys with sent/failed counts; received ignored |
| `CountsPerBucket_Hourly_GroupsPerHour` | Events in two hours | Keys `yyyy-MM-ddTHH` with the counts per hour |
| `PerfStats_Samples_ReturnsAverageAndPeak` | Two memory samples and a CPU sample | Memory average 150, peak 200 |
| `PerfStats_NoSamples_ReturnsNulls` | No samples | `(null, null)` |
| `MalwareDetections_FindingsInsideAndOutsideWindow_SplitsBlockedAndAudited` | Findings in the window and on both sides of it | 2 blocked, 1 audited; buckets outside ignored |
| `MalwareDetections_DatabaseWithoutTable_ReturnsZeros` | No `malware_detections` table | Zeros, no exception |
| `LastSentUtc_SeveralDeliveries_ReturnsTheLatest` | Two deliveries and a later failure | Time of the later delivery |
| `LastSentUtc_NoDeliveries_ReturnsNull` | Only a failure | `null` |
| `FormatAgo_Minutes_UsesLargestWholeUnit` (Theory) | 0, 59, 60, 1439, 1440 and −5 minutes | `0m ago`, `59m ago`, `1h ago`, `23h ago`, `1d ago`, `0m ago` |
| `MetricsWindow_Bounds_UseStoredTimestampAndBucketFormats` | Window 05:00 to next midnight | Round-trip timestamp and hourly bucket strings; open window has no upper bound |

---

### AdminNotificationService (`Services/AdminNotificationServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `NotifyCertificateExpiring_Disabled_DoesNotSend` | `Enabled = false` | `SendHtmlNotificationAsync` not called |
| `NotifyCertificateExpiring_Enabled_SendsHtml` | Notifications enabled, cert expiring | `SendHtmlNotificationAsync` called with subject containing `"expiring"` and an HTML document body containing the cert subject |
| `NotifyCertificateExpired_Enabled_Sends` | Notifications enabled, cert expired | `SendHtmlNotificationAsync` called with subject containing `"Certificate expired"`, body contains the cert subject |
| `NotifyLowDiskSpace_Enabled_Sends` | Notifications enabled, low disk | `SendHtmlNotificationAsync` called with subject containing `"disk"`, body contains the drive |
| `NotifyGraphApiError_Enabled_Sends` | Notifications enabled, Graph API error | `SendHtmlNotificationAsync` called with subject containing `"Graph API"`, body contains the error |
| `NotifyGraphApiRestored_AfterOutage_Sends` | Outage reported first, then Graph API restored | `SendHtmlNotificationAsync` called with subject containing `"restored"` |
| `NotifyPortOutage_Enabled_Sends` | Notifications enabled, port 2525 down | `SendHtmlNotificationAsync` called with subject containing `"2525"`, body contains the reason |
| `NotifyPortRestored_AfterOutage_Sends` | Outage reported first, then port 2525 recovered | `SendHtmlNotificationAsync` called with subject containing `"2525"` and `"restored"` |
| `NotifyCertificateExpiring_NoSenderAddress_DoesNotSend` | `SenderAddress = null` | `SendHtmlNotificationAsync` not called (warning logged) |
| `NotifyIpBlocked_BelowThreshold_DoesNotSend` | 4 IP-blocked events; threshold = 5 | `SendHtmlNotificationAsync` not called |
| `NotifyEmailDeliveryFailed_Disabled_DoesNotQueue` | `EmailDeliveryFailed.Enabled = false` | Timer not started; Graph API not called |
| `NotifyEmailDeliveryFailed_FailuresFasterThanBatchDelay_SentWithinMaxBatchWait` | Failure every 300 ms, batch delay 1 s, `MaxBatchWait` 1.5 s | One mail during the stream (regression: the restarted delay postponed it for ever) |
| `FlushPending_FailureWaitingForBatch_IsSentAtOnce` | Batch delay 300 s, one failure, then `FlushPendingAsync` | One mail at once (service stop) |
| `FlushPending_NothingWaiting_SendsNothing` | Empty batches | Nothing sent |
| `NotifyEmailDeliveryFailed_BatchDueInsideAntiFloodGap_IsKeptNotDropped` | Second batch falls due inside the 60 s gap | Not sent then, sent by the next flush (regression: silently dropped) |
| `NotifyQueueStalled_ProblemChanges_IsReportedAgain` | Mail waiting twice, then processing stopped | 2 mails: same problem once, a new problem at once |
| `NotifyQueueRecovered_AfterStall_SendsRecovery` | Recovery without alert, alert, recovery | 2 mails: alert and recovery only |
| `NotifyQueueStalled_TypeDisabled_DoesNotSend` | `QueueStalled.Enabled = false` | Nothing sent |
| `NotifyBackupResult_Success_Sends_WithSucceededSubject` | Backup succeeded | `SendHtmlNotificationAsync` with subject containing `"backup succeeded"` and the file in the body |
| `NotifyBackupResult_Failure_Sends_WithFailedSubject` | Backup failed | Subject contains `"backup failed"`, body contains the reason |
| `NotifyBackupResult_TypeDisabled_DoesNotSend` | `BackupResult.Enabled = false` | `SendHtmlNotificationAsync` not called |
| `NotifyUpdateAvailable_DefaultOptions_DoesNotSend` | Admin notifications enabled, `UpdateAvailable` at its default | `SendHtmlNotificationAsync` not called (the type is opt-in) |
| `NotifyUpdateAvailable_TypeEnabled_Sends_WithVersionsAndUrl` | `UpdateAvailable.Enabled = true` | Subject contains `"Update available"` + latest version; body contains both versions and the release URL |
| `NotifyUpdateAvailable_MasterDisabled_DoesNotSend` | `Enabled = false`, type enabled | `SendHtmlNotificationAsync` not called |

**Uniform repeat/recovery cadence for state-based alerts** — the rule itself, covered once; the
rows above only check that each condition is wired into it.

| Test | Scenario | Expected result |
|---|---|---|
| `StateAlert_ConditionPersists_SendsOnlyOnceWithinRepeatInterval` | Same low-disk condition reported 5× within `RenotifyMinutes` | Exactly 1 mail |
| `StateAlert_RenotifyDisabled_SendsExactlyOncePerOccurrence` | `RenotifyMinutes = 0`, condition reported twice | Exactly 1 mail |
| `StateAlert_RecoveryWithoutPriorAlert_DoesNotSend` | Healthy state reported without a preceding alert | No mail — monitors report health on every check |
| `StateAlert_RecoveryDisabled_DoesNotSendAllClear` | `SendRecoveryNotification = false`, alert then recovery | Alert sent, all-clear suppressed |
| `StateAlert_RecoveredThenRecurs_AlertsAgainImmediately` | Alert → recovery → same condition again | Second alert fires without waiting out the repeat interval |
| `StateAlert_TypeDisabled_LeavesNoStateBehindForRecovery` | `LowDiskSpaceWarning.Enabled = false`, alert then recovery | Nothing sent — a suppressed alert must not produce an all-clear |
| `CertificateAlert_EscalatesFromExpiringToExpired_SendsBoth` | Expiring, then expired (same alert key) | 2 mails — an escalation is a changed condition, not a repeat |
| `CertificateAlert_RenewedAfterExpired_SendsOneAllClear` | Expiring → expired → renewed reported twice | Exactly 1 all-clear |
| `PortAlert_PortsTrackedIndependently` | Ports 25 and 587 down, then 25 repeated | 2 mails (one per port); the repeat is suppressed |
| `GraphPermissionsAlert_GapWidens_SendsAgainImmediately` | 1 missing role, then 2 missing roles | 2 mails — a different role set is a different condition |

---

### BlockedIpSnapshot (`Services/BlockedIpSnapshotTests.cs`)

> The file bridge that makes the service's in-memory IP blocks visible to the ConfigTool. Before it,
> the "Currently Blocked IPs" list was a stub that always showed nothing — while the help page
> described it as a live view. Written to `data\blocked-ips.json` when a block is set and when the
> sweep drops an expired one; readers filter by expiry because the file outlives what it lists.

| Test | Scenario | Expected result |
|---|---|---|
| `Save_ThenLoad_PreservesEveryDisplayedField` | Round-trip of one entry | IP, failure count, block start and expiry all survive |
| `TryLoad_MissingFile_ReturnsNull` | Service never blocked anything | `null` — not an error |
| `TryLoad_CorruptFile_ReturnsNullInsteadOfThrowing` | Truncated JSON | `null`, no exception |
| `Save_ReplacesTheEarlierSnapshot` | Two writes in a row | Only the newer content remains |
| `ActiveAt_DropsEntriesWhoseBlockHasRunOut` | One expired, one live entry | Only the live one |
| `ActiveAt_StaleFileFromAStoppedService_ShowsNothing` | File a week old, blocks long expired | Empty — a dead service must not look like it is blocking |
| `RecordFailure_ReachingTheThreshold_PublishesTheBlock` | Threshold reached | File written with the IP and the tripping failure count |
| `RecordFailure_BelowTheThreshold_WritesNothing` | One failure, threshold 3 | No file — only an actual block is worth reporting |
| `Sweep_AfterTheBlockExpired_PublishesTheEmptyList` | Clock advanced past expiry, then sweep | File rewritten empty |
| `Constructor_WithoutASnapshotPath_NeverTouchesTheDisk` | No path supplied (unit-test default) | Nothing written — publishing is opt-in |
| `AgeLabel_NoSnapshotYet_SaysSoRatherThanClaimingItIsCurrent` | No file | "The service has not reported any blocks yet." |
| `AgeLabel_NamesHowOldTheInformationIs` (Theory) | 0 / 5 min / 3 h / 3 d old | `just now` / `5 min ago` / `3 h ago` / `3 d ago` |

---

### AlertStateStore (`Services/AlertStateStoreTests.cs`)

> The single place that decides how often a lasting problem is reported. Every state-based monitor
> routes through it, so these tests pin the cadence that used to differ per monitor: some mailed on
> every check, others exactly once per process lifetime. State is persisted to
> `data\alert-state.json` so a service restart neither re-alerts nor loses an owed all-clear.

| Test | Scenario | Expected result |
|---|---|---|
| `ShouldNotify_FirstRaise_ReturnsTrue` | Condition seen for the first time | `true` |
| `ShouldNotify_SameConditionWithinInterval_ReturnsFalse` | Same key + detail, repeat interval not elapsed | `false` |
| `ShouldNotify_RenotifyIntervalElapsed_ReturnsTrue` | Manual clock stepped to 1439 min, then 1440 min | `false`, then `true` |
| `ShouldNotify_RenotifyDisabled_NeverRepeats` | `renotifyMinutes = 0`, reported three times | `true`, then `false`, `false` |
| `ShouldNotify_DetailChanged_ReportsImmediately` | Same key, detail `expiring:` → `expired:` | `true` — escalations do not wait out the interval |
| `Clear_ActiveAlert_ReturnsTrueOnceThenFalse` | Raise, then clear twice | `true`, then `false` |
| `Clear_NeverRaised_ReturnsFalse` | Clear a key that was never raised | `false` |
| `Clear_ThenRaiseAgain_ReportsImmediately` | Raise → clear → raise | `true` — a recurrence is a new occurrence |
| `ShouldNotify_SurvivesRestart_DoesNotRepeatAfterReload` | New store instance over the same state file | `false` — an ongoing condition must not re-alert after a restart |
| `Clear_SurvivesRestart_StillSendsRecovery` | Raise, new instance, clear | `true` — an outage that predates the restart still owes its all-clear |
| `ShouldNotify_KeysAreIndependent` | Ports 25 and 587 raised and cleared separately | Each tracked on its own |
| `Load_CorruptStateFile_StartsEmptyInsteadOfThrowing` | State file contains invalid JSON | Starts empty; the next raise returns `true` instead of failing the check |

---

### DiskSpaceMonitoringService (`Services/DiskSpaceMonitoringServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Check_AboveThreshold_ReportsRecoveredState` | Threshold 0 % (always satisfied) | `NotifyDiskSpaceRecoveredAsync` called, no low-space report |
| `Check_BelowThreshold_ReportsLowDiskSpace` | Threshold 100 % (never satisfied) | `NotifyLowDiskSpaceAsync` called, no recovery report |
| `Check_StillBelowThreshold_ReportsOnEveryCheck` | Two checks below threshold | 2 reports — deduplication belongs to the alert store, not the monitor |
| `Interval_OutOfRangeValues_AreClampedToAUsablePeriod` (Theory) | 0 / −5 / 60 / 99999 minutes | Clamped to 1 / 1 / 60 / 1440 min so a hand-edited value cannot kill the timer |

---

### PortMonitoringService (`Services/PortMonitoringServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Check_PortReachable_ReportsRestoredState` | Real loopback listener bound | `NotifyPortRestoredAsync` called even without a preceding outage |
| `Check_PortDownBelowOutageThreshold_ReportsNothing` | Closed port, threshold 10 min | Neither raise nor clear — a blip must not alert, but also must not resolve |
| `Check_PortDownPastOutageThreshold_ReportsOutageOnEveryCheck` | Closed port, threshold 0 min, two checks | 2 outage reports |
| `Check_PortRecovers_ReportsOutageThenRestored` | Closed port, then a listener bound on it | 1 outage report, then 1 restored report |
| `Interval_OutOfRangeValues_AreClampedToAUsablePeriod` (Theory) | 0 / 5 / 99999 minutes | Clamped to 1 / 5 / 1440 min |

---

### QueueMonitoringService (`Services/QueueMonitoringServiceTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Check_RecentActivityAndNoOldMail_ReportsRecovered` | Activity a minute ago, 5-minute-old mail | `NotifyQueueRecoveredAsync`, no alert |
| `Check_NoActivityForStallThreshold_ReportsProcessingStoppedWithError` | No activity for 21 minutes | `ProcessingStopped` reported and logged at Error |
| `Check_MailOlderThanLimit_ReportsMailWaiting` | One 90-minute-old and one fresh mail, limit 60 | `MailWaiting` with "1 message(s)" |
| `Check_MaxAgeZero_DoesNotCheckMailAge` | Two-day-old mail, limit 0 | No alert |
| `Check_SameProblemTwice_LogsErrorOnce` | Two checks with old mail | Reported twice (the alert store deduplicates), one Error line |

---

### NotificationFlushOnStop (`Services/NotificationFlushOnStopTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `StopAsync_ServiceStops_SendsWaitingBatches` | Start, then stop | `FlushPendingAsync` called on stop only |

---

### AdminNotificationService — NDR (`Services/AdminNotificationServiceNdrTests.cs`)

> NDRs are written to the service's own mail queue (with `IsNotification = true`) instead of
> being sent one-shot via Graph, so they inherit the queue processor's full retry schedule.

| Test | Scenario | Expected result |
|---|---|---|
| `SendNdrAsync_Disabled_QueuesNothing` | `NdrOptions.Enabled = false` | Nothing written to the mail queue |
| `SendNdrAsync_NotifySender_QueuesNdrToOriginalSender` | `NotifySender = true`, `NotifyAdmin = false` | One queued mail; recipient is original sender; subject contains `"Undeliverable"`; `IsNotification == true` |
| `SendNdrAsync_NotifyAdmin_QueuesNdrToAdminRecipients` | `NotifySender = false`, `NotifyAdmin = true` | One queued mail; recipient is admin address; `IsNotification == true` |
| `SendNdrAsync_BothEnabled_QueuesTwoMails` | `NotifySender = true`, `NotifyAdmin = true` | Exactly two queued mails (sender + admin) |
| `SendNdrAsync_EmptyFrom_SkipsSenderNdr` | `meta.From = ""` | Nothing queued (no valid sender address to notify) |
| `SendNdrAsync_FromEqualsAdminSender_SkipsSenderNdrToPreventLoop` | `meta.From == SenderAddress` | Nothing queued (loop prevention guard) |
| `SendNdrAsync_NoSenderAddress_QueuesNothing` | `AdminNotifications.SenderAddress = null` | Nothing queued; warning logged |
| `SendNdrAsync_QueuedNdrIsParseableEml` | NDR queued for the sender | The queued `.eml` is valid MIME (parseable by MimeKit) with the expected subject, body and From |
| `SendNdrAsync_QueuedNdrIsMultipartAlternative_WithHtmlAndTextBody` | NDR queued for the sender | The `.eml` is multipart/alternative: styled HTML part (`<!DOCTYPE html>`, reason, original From/Subject) **and** a plain-text fallback with reason + subject |

---

### CertificateMonitoringService (`Services/CertificateMonitoringServiceTests.cs`)

> Watches two independent certificates: the **TLS listener** certificate (expiring *and* expired
> alerts) and the **Graph client** certificate used for Entra auth (expiring only — once it lapses
> no Graph token can be had, so no email could carry the news).

| Test | Scenario | Expected result |
|---|---|---|
| `ExecuteAsync_Enabled_RunsTheCheckOnStartup` | Hosted service started with monitoring enabled | The check runs — awaited via the notification call itself, not a fixed delay, so a loaded agent cannot fail it |
| `ExecuteAsync_Disabled_DoesNotCheckCertificate` | `Enabled = false` | `ICertificateLoader.LoadCertificate` never called |
| `CheckAll_NoCertificate_DoesNotNotify` | No cert configured (loader returns null) | Neither `NotifyCertificateExpiringAsync` nor `NotifyCertificateExpiredAsync` called |
| `CheckAll_ExpiringCertificate_NotifiesExpiringSoon` | Self-signed cert expiring in 5 days; threshold = 14 days | `NotifyCertificateExpiringAsync` called |
| `CheckAll_ExpiredCertificate_NotifiesExpired` | Self-signed cert expired 1 day ago | `NotifyCertificateExpiredAsync` called |
| `CheckAll_HealthyCertificate_ReportsRenewedState` | Self-signed cert valid for 200 days; threshold = 14 days | `NotifyCertificateRenewedAsync` called (clears any prior alert), no expiring warning |
| `CheckAll_GraphUsesClientSecret_DoesNotWarnAboutTheGraphCertificate` | Graph configured with a client secret | `NotifyGraphCertificateExpiringAsync` never called — there is no certificate to expire |
| `CheckAll_GraphCertificateNotInStore_DoesNotNotifyAndDoesNotThrow` | Thumbprint that resolves to nothing | No notification, no exception — logged as an operator error, and the TLS check must still run |
| `CheckAll_TlsCertificateExpiring_StillWarnsWhileGraphUsesACertificate` | TLS cert expiring + Graph on certificate auth | `NotifyCertificateExpiringAsync` still called — the two certificates are independent |

> **Coverage gap (deliberate)**: the Graph certificate *expiring* and *expired* branches need a real
> certificate installed in the Windows store, which `GraphClientProvider.TryGetClientCertificate`
> reads directly. Only the not-configured and not-found paths are unit-testable; the warning path is
> covered by the shared resolution logic plus manual verification.

---

### GitHubUpdateChecker (`Services/UpdateCheck/GitHubUpdateCheckerTests.cs`)

Parses the GitHub `/releases/latest` response and compares the release tag (`v<FileVersion>`) against the running version.

| Test | Scenario | Expected result |
|---|---|---|
| `Evaluate_NewerRelease_UpdateAvailable` | Latest tag `v1.3.0.210`, running `1.2.0.196` | `Success`, `UpdateAvailable == true`, `LatestVersion == "1.3.0.210"` |
| `Evaluate_SameVersion_NoUpdate` | Latest tag equals the running version | `UpdateAvailable == false` |
| `Evaluate_OlderRelease_NoUpdate` | Running build newer than the latest release (dev build) | `UpdateAvailable == false` |
| `Evaluate_TagWithoutVPrefix_IsParsed` | Tag `2.0.0.300` without `v` prefix | Parsed and compared normally |
| `Evaluate_NewerBuildOfSameSemVer_IsAnUpdate` | Hotfix tag `v1.2.0.200` vs running `1.2.0.196` | `UpdateAvailable == true` (full four-part compare) |
| `Evaluate_ParsesUrlNameAndPublishedDate` | Full release JSON | `ReleaseUrl`, `ReleaseName`, `PublishedUtc` extracted |
| `Evaluate_UnparseableTag_IsError` | Tag `latest-stable` | Error result naming the tag |
| `Evaluate_MissingTagName_IsError` | Response without `tag_name` | Error result mentioning `tag_name` |
| `Evaluate_InvalidJson_IsError` | Malformed JSON body | Error result (`Invalid release response`) |
| `CheckAsync_SuccessResponse_ReturnsSuccess_AndSendsUserAgent` | Fake handler returns 200 + release JSON | Success result; request carries a `User-Agent` header and targets `api.github.com` |
| `CheckAsync_HttpErrorStatus_IsErrorResult` | Fake handler returns 404 | Error result containing the status code; no exception |
| `CheckAsync_NetworkFailure_IsErrorResult_NeverThrows` | Handler throws `HttpRequestException` | Error result with the exception message; never throws |

---

### Release link safety (`Services/UpdateCheck/ReleaseUrlSafetyTests.cs`)

The release URL travels from GitHub's release JSON through the service's status file into
`ShellExecute` in the **elevated** ConfigTool. Since the only page the application ever opens is a
release of its own repository, the filter is an allow-list of exactly that — https, host
`github.com` exactly, path inside `/debold/GraphMailer.NET` — and every way past it gets a test.

| Test | Scenario | Expected result |
|---|---|---|
| `SafeReleaseUrl_ReleasePageOfThisRepository_IsAccepted` | Real `https://github.com/debold/GraphMailer.NET/releases/tag/v…` | Returned unchanged — the normal case still works |
| `SafeReleaseUrl_RepositoryRootWithoutTrailingSlash_IsAccepted` | `/debold/GraphMailer.NET` with no trailing slash | Accepted — the repository page itself is inside the allow-list |
| `SafeReleaseUrl_OwnerAndRepoCasing_IsIgnored` | `GitHub.com/DeBold/graphmailer.net/…` | Accepted — GitHub resolves owner/repo case-insensitively |
| `SafeReleaseUrl_PlainHttp_IsRejected` | `http://` URL on the right host | `null` — GitHub never answers with http |
| `SafeReleaseUrl_LocalExecutablePath_IsRejected` | `C:\Windows\System32\cmd.exe` | `null` — `Uri.TryCreate` parses a drive path as scheme `file`; the scheme check is what stops it |
| `SafeReleaseUrl_UncPath_IsRejected` | `\\attacker\share\payload.exe` | `null` |
| `SafeReleaseUrl_OtherProtocolHandlers_AreRejected` (Theory) | `file://` / `ms-settings:` / `javascript:` / `ftp://` | `null` — the rule is "https", not a blocklist |
| `SafeReleaseUrl_LookAlikeHost_IsRejected` (Theory) | `example.org`, `github.com.example.org`, `notgithub.com`, `evil.github.com.example.org` | `null` — exact host equality; `EndsWith`/`Contains` would pass these |
| `SafeReleaseUrl_HostInUserInfoNotInAuthority_IsRejected` | `https://github.com@example.org/…` | `null` — everything before `@` is credentials; the real host is `example.org` |
| `SafeReleaseUrl_CredentialsOnTheRealHost_IsRejected` | `https://user:pw@github.com/…` | `null` — GitHub never sends credentials in a URL |
| `SafeReleaseUrl_NonDefaultPort_IsRejected` | `https://github.com:8443/…` | `null` |
| `SafeReleaseUrl_PathOutsideThisRepository_IsRejected` (Theory) | Another owner, `GraphMailer.NET.evil`, `/debold`, `/` | `null` — a valid GitHub page is still not *our* page |
| `SafeReleaseUrl_TraversalBackOutOfTheRepository_IsRejected` | `/debold/GraphMailer.NET/../../elsewhere` | `null` — pins that the check runs on the normalised path |
| `SafeReleaseUrl_MissingOrRelativeValue_IsRejected` (Theory) | `null`, empty, whitespace, relative path | `null` — the link stays hidden |

---

### SMTP session log id (`Infrastructure/Smtp/SmtpSessionLogTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Id_IsTheFirstEightHexDigitsOfTheSessionGuid` | Session GUID `3f2a9c1e-…` | `3f2a9c1e` |
| `Begin_OpensAScopeWithTheSessionSuffix` | Scope opened for that session | `BeginScope` with `SmtpSession = " (session 3f2a9c1e)"` |
| `QueuedMessages_NoneQueued_ReturnsNone` | Fresh session | `none` |
| `QueuedMessages_TwoQueued_ListsBothInOrder` | Two queue ids added | `aaa,bbb` |
| `FileOutputTemplate_KeepsTheLinePrefixTheLogReaderParses` | The log file template | Starts with `timestamp [LVL] message`, which the Configuration Tool's log reader parses |

---

### SMTP session watchdog (`Infrastructure/Smtp/SessionWatchdogTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Evaluate_FreshSession_DueAtTheIdleLimit` | Start of a session (300 / 600 s) | Nothing expired, due in 300 s |
| `Evaluate_IdleSinceLastCommand_ExpiresOnIdle` | Last command at 10 s, now 310 s | Idle limit reached |
| `Evaluate_RecentCommand_DueAtIdleFromThatCommand` | Last command at 80 s, now 100 s | Due in 280 s |
| `Evaluate_CommandRunning_IdleDoesNotCount` | Busy (DATA upload) at 500 s, last command at 10 s | Not expired, due at the session limit (100 s) |
| `Evaluate_SessionLimitReached_ExpiresOnSessionEvenWhenBusy` | 600 s, busy | Session limit reached |
| `Evaluate_IdleWouldOutlastTheSession_DueAtTheSessionLimit` | 450 s, last command 440 s | Due in 150 s (session limit comes first) |
| `Watchdog_NoActivity_FiresIdleOnce` | 100 ms idle, no activity | Callback once with `Idle`, not busy |
| `Watchdog_Busy_IgnoresIdleAndFiresSessionLimit` | Command started, 50 ms idle, 400 ms session | Nothing at 200 ms; then `Session`, busy |
| `Watchdog_Disposed_NeverFires` | Disposed right away | Callback never runs |

---

### SMTP timeout fields (`ConfigTool/SmtpTimeoutInputTests.cs`)

| Test | Scenario | Expected result |
|---|---|---|
| `Parse_ValidValues_AreKept` | 900 / 1800 | Kept |
| `Parse_InvalidValues_FallBackToDefaults` (Theory, 4 cases) | Empty, text, below and above range | 300 / 600 — nothing the page saves can fail `SmtpOptionsValidator` |
| `Parse_SessionBelowIdle_IsRaisedToIdle` | 1200 / 600 | 1200 / 1200 |

---

### List counter line — shared by the paged ConfigTool lists (`ConfigTool/ListCountLabelTests.cs`)

Logs and Messages both page their rows and cap what they scan, so the
counter next to their search box must never let a capped list read as a complete one.

| Test | Scenario | Expected result |
|---|---|---|
| `Build_AllRowsLoaded_ReportsPlainTotal` | 412 of 412 rows loaded, no filter | `412 events` — nothing was left out, so no qualifier |
| `Build_NoRows_IsEmpty` | Empty source, no filter | Empty string — the hint below the grid already covers it |
| `Build_MoreRowsAvailable_NamesShownAndPool` | 500 of 3,421 loaded, no filter | `newest 500 of 3,421` |
| `Build_FilteredAndFullyScanned_ReportsExactMatchCount` | Filter fully applied, 47 hits out of 3,421 | `47 matches of 3,421` |
| `Build_FilteredAndStoppedAtPageLimit_MarksCountAsALowerBound` | Filtered load filled the 500-row page | `500+ matches of 3,421` — `+` marks the count as a lower bound |
| `Build_NoMatches_StillNamesThePoolThatWasSearched` | Filter matched nothing | `0 matches of 3,421` — an empty result only means something next to what was searched |
| `Build_UnknownPoolWithMoreAvailable_OmitsTheTotalButKeepsTheQualifier` | Logs page: file count is not known up front | `newest 2,000 entries` — no invented total, cut-off still marked |
| `Build_UnknownPoolWhileFiltered_DropsTheOfClause` | Unknown pool with a filter | `47 matches` |
| `Build_WithNote_AppendsItAfterASeparator` | Scan cap note supplied | `12 matches of 900,000 · stopped after 25,000 events` |
| `Build_NoteOnAnEmptyLabel_HasNoLeadingSeparator` | Note but nothing else to say | The bare note, no leading `·` |
| `Build_WheneverRowsAreLeftOut_LabelIsNeverSilent` (Theory) | Page limit reached (with and without filter) and scan cap reached | Label is never empty — regression guard for the old silent cut-offs |

---

### UpdateCheckService (`Services/UpdateCheck/UpdateCheckServiceTests.cs`)

Weekly opt-in check scheduler: persists the cadence in `data\update-status.json`, honours the ConfigTool "check now" request file, and mails the admin once per new version.

| Test | Scenario | Expected result |
|---|---|---|
| `IsCheckDue_NoStatusFile_IsDue` | No status file yet | Due — the first check runs right after enabling |
| `IsCheckDue_NextCheckInFuture_IsNotDue` | Persisted `NextCheckUtc` 3 days ahead | Not due — a service restart within the weekly window does not re-check |
| `IsCheckDue_NextCheckPassed_IsDue` | Persisted `NextCheckUtc` in the past | Due |
| `RunCheck_Success_WritesStatus_WithWeeklyNextCheck` | Successful up-to-date check | Status file written (versions, no error); `NextCheckUtc ≈ now + 7 days` |
| `RunCheck_UpToDate_DoesNotNotify` | Latest equals running version | `NotifyUpdateAvailableAsync` not called |
| `RunCheck_UpdateAvailable_NotifiesOnce_AndPersistsNotifiedVersion` | Two weekly checks find the same new release | Exactly one notification; `LastNotifiedVersion` persisted |
| `RunCheck_EvenNewerRelease_NotifiesAgain` | A second, even newer release appears | One notification per distinct version |
| `ConsumeCheckRequest_FilePresent_ReturnsTrue_AndDeletesIt` | ConfigTool dropped `update-check.request` | Returns `true` once and removes the file (one-shot) |
| `RunCheck_Failure_KeepsPreviousResult_SetsError_RetriesTomorrow_NoMail` | Check fails after an earlier success | `LastError` set; previous release info and `LastNotifiedVersion` preserved; `NextCheckUtc ≈ now + 1 day`; no mail |

---

### ErrorReportCollector (`Services/Telemetry/ErrorReportCollectorTests.cs`)

Bounded, thread-safe aggregator between the Serilog telemetry sink and the daily heartbeat flush; dedupe by error-site fingerprint.

| Test | Scenario | Expected result |
|---|---|---|
| `Record_SameErrorTwice_AggregatesIntoOneReportWithCount2` | Identical error recorded twice | One report, `Count == 2`, no overflow |
| `Record_DifferentTemplates_ProduceSeparateReports` | Two distinct templates | Two reports |
| `ComputeFingerprint_SameInputs_IsStable_DifferentInputs_Differ` | Same vs. different top stack frame | Stable fingerprint for the same site (cross-install grouping); distinct sites differ |
| `Record_BeyondCap_OnlyIncrementsOverflow` | 57 distinct errors recorded (cap 50) | 50 reports kept, `Overflow == 7` — a log storm cannot grow memory or payload |
| `Record_KnownFingerprintAtCap_StillAggregates` | Collector at cap; a known fingerprint re-occurs | Aggregated into the existing report, no overflow |
| `Drain_ClearsCollector` | Drain after recording | Second drain returns nothing |
| `Restore_AfterFailedFlush_MergesWithNewOccurrences` | Drained reports restored while the same error re-occurred | Counts merged into one report |
| `Record_ReportContainsTemplateAndTypesOnly_NoRenderedValues` | Full record incl. Graph code + HTTP status | Report carries template placeholders, type names, code/status — no rendered values (PII guarantee) |

---

### TelemetrySink (`Services/Telemetry/TelemetrySinkTests.cs`)

Serilog sink feeding Error/Fatal events into the collector while `Telemetry.Enabled` — the PII boundary of the telemetry feature.

| Test | Scenario | Expected result |
|---|---|---|
| `Emit_BelowError_IsIgnored` (Theory ×3) | Warning / Information / Debug event | Nothing recorded |
| `Emit_TelemetryDisabled_RecordsNothing` | `Telemetry.Enabled = false`, Error event | Nothing recorded — while disabled no data is even collected |
| `Emit_ErrorOrFatal_IsRecorded` (Theory ×2) | Error / Fatal event | One report recorded |
| `Emit_CapturesTemplate_NeverRenderedPropertyValues` | Template with `{From}` bound to a real address | Report holds the raw template; the address never appears (PII guarantee) |
| `Emit_WithException_KeepsTypeAndStack_DropsMessage` | Exception whose message contains an address | Report holds type + stack frames; the message (and address) is dropped (PII guarantee) |
| `Emit_ODataErrorInInnerChain_ExtractsCodeAndStatus` | `ODataError` (404, `ErrorInvalidUser`) wrapped in an outer exception | `graphErrorCode`/`httpStatus` extracted; type chain lists both exceptions |
| `ExtractComponent_ParsesLoggingConventionPrefix` (Theory ×3) | `[SmtpRelay]` prefix / no prefix / empty brackets | Component name / `unknown` / `unknown` |

---

### TelemetryService (`Services/Telemetry/TelemetryServiceTests.cs`)

Daily opt-in heartbeat scheduler: persists cadence + install id + counter watermark in `data\telemetry-status.json`; failed transmissions retry hourly without losing data.

| Test | Scenario | Expected result |
|---|---|---|
| `IsHeartbeatDue_NoStatusFile_IsDue` | No status file yet | Due — the first heartbeat runs right after enabling |
| `IsHeartbeatDue_NextInFuture_IsNotDue` | Persisted `NextHeartbeatUtc` 12 h ahead | Not due — a restart within the daily window does not re-send |
| `IsHeartbeatDue_NextPassed_IsDue` | Persisted `NextHeartbeatUtc` in the past | Due |
| `RunHeartbeat_Success_WritesStatus_WithDailyNextAndAdvancedWatermark` | Successful send | Status file with GUID install id, no error, `NextHeartbeatUtc ≈ now + 24 h`, watermark advanced to now |
| `RunHeartbeat_InstallId_IsStableAcrossHeartbeats` | Two heartbeats | Same install id — required for distinct-counting the install base |
| `RunHeartbeat_SendsCountersAndConfigShape` | 3 listeners configured (1 disabled), aggregates with mail/session/rejection/delivery counters | Heartbeat carries `listenerCount = 2`, TLS/auth/archiving flags, env properties and all counter metrics (received/sent/failed, sessions, rejections, first-try/retry/upload, avg queue latency rounded); the hostname appears nowhere |
| `RunHeartbeat_SendsPendingErrorReports_AndDrainsCollector` | One pending error report | `TrackErrorReport` called with template + install id; collector empty afterwards |
| `RunHeartbeat_FlushFails_SetsError_RetriesHourly_KeepsWatermarkAndReports` | `FlushAsync` returns false | `LastError` set; `NextHeartbeatUtc ≈ now + 1 h`; watermark unchanged; error report restored for the retry |
| `RunHeartbeat_SenderThrows_IsHandled_AndRetriesHourly` | Sender throws | No exception escapes; `LastError` set; hourly retry scheduled |

---

### Config schema versioning (`Infrastructure/Config/ConfigSchemaTests.cs`, `ConfigServiceTests.cs`)

`ConfigSchema` / `ConfigMigrator` migrate `graphmailer.json` forward to the current schema version.

| Test | Scenario | Expected result |
|---|---|---|
| `ReadVersion_Absent_IsZero` | No `SchemaVersion` key | `0` (pre-versioning) |
| `ReadVersion_Present_IsValue` | `SchemaVersion = 3` | `3` |
| `Migrate_V0_RemovesObsoleteRetryKeys_AndStampsVersion` | v0 doc with `MailQueue.MaxRetries`/`RetryDelaySeconds` | Obsolete keys removed, unrelated keys kept, version stamped to current |
| `Migrate_V1_ToCurrent_IsAdditiveOnly_ContentUnchangedExceptVersion` | v1 doc (v2 only added `Certificate.FailClosed`) | Version stamped to current; existing content untouched; the absent key stays absent (binder default applies) |
| `Migrate_V2_ToV3_IsAdditiveOnly_ContentUnchangedExceptVersion` | v2 doc (v3 only added `UpdateCheck.Enabled` + the `UpdateAvailable` notification type) | Version stamped to current; existing content untouched; the absent keys stay absent (binder defaults apply) |
| `Migrate_V3_ToV4_IsAdditiveOnly_ContentUnchangedExceptVersion` | v3 doc (v4 only added `Telemetry.Enabled`) | Version stamped to current; existing content untouched; the absent key stays absent (binder default applies) |
| `Migrate_V4_ToV5_IsAdditiveOnly_ContentUnchangedExceptVersion` | v4 doc (v5 only added `Recommendations.Dismissed`) | Version stamped to current; existing content untouched; the absent key stays absent (binder default = nothing hidden) |
| `Migrate_V5_ToV6_MaterialisesAdminNotificationsEnabledFromTheRecipientCount` | v5 doc with recipients but no `Enabled` key | `AdminNotifications.Enabled == true` — the flag becomes authoritative without silently switching notifications off |
| `Migrate_V5_ToV6_NoRecipients_LeavesAdminNotificationsDisabled` | v5 doc with an empty recipient list | `Enabled == false` |
| `Migrate_V5_ToV6_ExistingEnabledFlag_IsNotOverwritten` | v5 doc with `Enabled: false` and recipients | Stays `false` — re-deriving would re-enable what somebody switched off |
| `Migrate_V5_ToV6_NoAdminNotificationsSection_IsLeftAlone` | v5 doc without the section | Section not created; unrelated content untouched |
| `Migrate_V6_ToV7_IsAdditiveOnly_ContentUnchangedExceptVersion` | v6 doc (v7 only added `GraphCertificateExpiringWarning`) | Version stamped to current; existing content untouched; the absent key stays absent (binder default = warning on) |
| `Migrate_V7_ToV8_AddsNoKeys_MaxRecipientsFallsBackToDefault` | v7 doc with an `Smtp` section but no `MaxRecipients` | Version stamped to current; the absent key stays absent (binder default = 500); `MaxSizeBytes`/`Banner` untouched |
| `Migrate_V7_ToV8_ZeroMaxSizeBytes_IsLiftedToExchangeCeiling` | v7 doc with `Smtp.MaxSizeBytes = 0`, written when 0 was documented as "no limit" | Raised to 157 286 400 (150 MB) — 0 fails the validator, so the listeners would never start after the upgrade |
| `Migrate_V7_ToV8_PositiveMaxSizeBytes_IsLeftAlone` | v7 doc with `MaxSizeBytes = 10 MB` | Unchanged — a configured size is the operator's decision |
| `Migrate_V7_ToV8_NoSmtpSection_IsLeftAlone` | v7 doc without an `Smtp` section | Section not created; version stamped to current |
| `Migrate_V8_ToV9_RemovesNotificationTypesThatNeverHadACaller` | v8 doc with `QueueProcessorFailure` + `PortMonitoringSustainedOutage` | Both removed; a real switch (`PortMonitoringAlert = false`) survives |
| `Migrate_V8_ToV9_RemovesUnreadPortAlertCooldown` | v8 doc with `PortMonitoring.AlertCooldownMinutes` | Removed (no code ever read it); `CheckIntervalMinutes` untouched |
| `Migrate_V8_ToV9_SilencedRecoveryToggle_CarriesOverToGlobalSwitch` | v8 doc with `PortMonitoringRecovery.Enabled = false` | `AdminNotifications.SendRecoveryNotification = false`; the per-type key removed — a silenced operator stays silenced |
| `Migrate_V8_ToV9_RecoveryTogglesLeftAtDefault_DoesNotWriteGlobalSwitch` | v8 doc with both recovery toggles at `true` | `SendRecoveryNotification` stays absent (binder default = on) |
| `Migrate_V8_ToV9_AddsNoKeys_RepeatSettingsFallBackToDefaults` | v8 doc with only `SubjectPrefix` | `RenotifyMinutes` stays absent (binder default = 1440); prefix untouched |
| `Migrate_V8_ToV9_NoAdminNotificationsSection_IsLeftAlone` | v8 doc without `AdminNotifications` | Section not created; version stamped to current |
| `Migrate_V11_ToV12_IsAdditiveOnly_ContentUnchangedExceptVersion` | v11 doc with `SenderValidation.Enabled` | Version stamped, existing content untouched, `SenderRouting` section not created (binder default = routing off) |
| `Migrate_V11_ToV12_LeavesTheNewSenderValidationFlagAbsent_SoItDefaultsToOff` | v11 doc with `SenderValidation.Enabled` | `AcceptMailboxlessSenders` stays absent — it needs an extra Graph permission, so an upgrade must never turn it on |
| `Migrate_V12_ToV13_IsAdditiveOnly_WritesNoRetentionKeys` | v12 doc with `Serilog.MinimumLevel` | Version stamped, existing content untouched, no `RetentionDays` / `ErrorRetentionDays` keys written (binder defaults = 7 / 30 days); `LogFiles` holds only the `MessageDetails` key from v18 |
| `Migrate_V13_ToV14_IsAdditiveOnly_LeavesTheSmtpTimeoutsAbsent` | v13 doc with `Smtp.MaxRecipients` | Version stamped, content untouched, timeout keys not created (binder defaults = 300 / 600 s) |
| `Migrate_AlreadyCurrent_IsNoOp` | Doc already at current version | `false` (no change) |
| `Migrate_Idempotent` | Migrate twice | First `true`, second `false` |
| `Migrate_NewerThanBuild_LeavesFileAlone` | `SchemaVersion = Current + 1` | `false`; version left untouched |
| `MigrateFile_OldFile_Migrates_BacksUp_AndStamps` | v0 file on disk | Migrated; original backed up to `config\backups\`; file stamped to current |
| `MigrateFile_CurrentFile_IsNoOp` | File already at current version | `Migrated == false` |
| `MigrateFile_NewerFile_IsIncompatible_AndUnchanged` | File from a newer build | `Incompatible == true`; file untouched |
| `MigrateFile_MissingFile_IsNoOp` | No file | `Migrated == false` |
| `MigrateFile_InvalidJson_IsLeftAlone` | Corrupt JSON | `Migrated == false`; file untouched |
| `QuarantineIfCorrupt_InvalidJson_MovesFileAsideAndReturnsPath` | Truncated JSON on disk | File moved to `graphmailer.json.corrupt-<ts>` (content preserved); config path free so startup succeeds |
| `QuarantineIfCorrupt_ValidJson_IsNoOp` | Valid JSON | `null`; file untouched |
| `QuarantineIfCorrupt_MissingFile_IsNoOp` | No file | `null` |
| `Migrate_V9_ToCurrent_LeavesMalwareScanAbsent` | v9 doc (v10 only added the `MalwareScan` section) | Version stamped to current; no key written — materialising a mode would be a policy decision the operator never made, and the binder default (Audit) is the safe one |
| `Migrate_V9_ToCurrent_PreservesAnExistingMalwareScanSection` | v9 doc that already carries a hand-written `MalwareScan` section | Section survives untouched |
| `Migrate_V10_ToCurrent_LeavesMessageRulesAbsent` | v10 doc without a `MessageRules` section | Version stamped, other keys kept, no section written — materialising it would suggest a policy the operator never configured |
| `Migrate_V10_ToCurrent_PreservesAnExistingMessageRulesSection` | v10 doc that already carries a `MessageRules` section | Section and its rules survive untouched |
| `Migrate_CurrentVersion_IsANoOp` | Document already at the current version | Reports no change |
| `PruneMigrationBackups_KeepsOnlyTheNewestTen` | 13 `.bak` files with staggered creation times | Oldest 3 deleted, newest 10 kept |
| `Save_StampsCurrentSchemaVersion` (ConfigServiceTests) | Save a document | Reloaded `doc.SchemaVersion == ConfigSchema.Current` |
| `Migrate_V14_StartTlsListenerWithRequiredSignIn_GetsRequireTls` | v14 doc with a StartTls listener, `AuthMode = Required` | `RequireTls = true` — a client there already needed TLS to sign in, so nothing changes |
| `Migrate_V14_EveryOtherListener_StaysOptional` (Theory) | v14 listener StartTls/Optional, StartTls/None, Plain/Required, Plain/None, Tls/Required, Tls/Optional | `RequireTls = false` — these took mail without STARTTLS before the upgrade and keep doing so |
| `Migrate_V14_OldListenerWithoutAuthMode_UsesTheAuthRequiredFlag` | Two StartTls listeners without `AuthMode` (one lower-case `starttls`), `AuthRequired` true / false | `RequireTls` true / false |
| `Migrate_V14_ListenerThatAlreadyHasRequireTls_IsLeftAlone` | v14 StartTls/Required listener that already has `RequireTls: false` | Stays `false` |
| `Migrate_V14_CaptureAlreadySwitchedOn_StaysOpenForAnotherDay` | v14 doc with one user armed for password capture, one not | Armed user gets `CaptureExpiresAt` ≈ now + 24 h; the other gets none and its `ENC[...]` password is unchanged |
| `Migrate_V14_WithoutServersOrUsers_OnlyStampsTheVersion` | v14 doc with only `Smtp.Banner` | Version stamped to current; no `MaxConnections` key written (defaults apply without it) |
| `Migrate_V16_AddsNoKeysForTheDiskReserveAndQueueMonitor` | v16 doc with `MailQueue.BatchSize` | Version current; no `MinFreeDiskSpaceMb` or `QueueMonitoring` keys written (defaults apply) |
| `Migrate_Current_IsNotMigratedAgain` | v18 doc with a StartTls/Required listener | `false`; no `RequireTls` added |
| `Migrate_V17_TurnsMessageDetailsOnSoTheLogStaysAsItWas` | v17 doc with `LogFiles.RetentionDays = 14` | Version 18; `LogFiles.MessageDetails = true`, retention kept — an updated installation keeps subject and recipients in its log |
| `Migrate_V17_WithoutLogFilesSection_CreatesItWithMessageDetailsOn` | v17 doc without `LogFiles` | `LogFiles.MessageDetails = true` |
| `Migrate_V17_HandWrittenMessageDetails_IsKept` | v17 doc with `LogFiles.MessageDetails = false` | Stays `false` |
| `Save_DocumentFromNewerVersion_ThrowsAndLeavesTheFileUnchanged` (ConfigServiceTests) | File and document at `Current + 1` with an unknown section | `ConfigSchemaTooNewException` with `Found = Current + 1`; file byte-for-byte unchanged — after a downgrade, saving would lose the newer version's settings |
| `Save_OlderDocumentOverNewerFile_IsAllowed` (ConfigServiceTests) | File at `Current + 1`, a new document saved | Saved and stamped current — restoring an older backup stays the way back |
| `MigrateTo16_EncryptedPassword_BecomesAHashOfTheSamePassword` | v15 user with an `ENC[...]` password, key ring available | Password replaced by a hash of the same password; version 16 — the device keeps signing in |
| `MigrateTo16_PasswordTypedIntoTheFile_IsHashedToo` | v15 user with a plaintext password | Hashed |
| `MigrateTo16_PasswordThatCannotBeDecrypted_IsLeftAsItIs` | One undecryptable `ENC[...]` password, one valid | Broken one unchanged (stays visible as undecryptable instead of a hash of nothing); valid one hashed |
| `MigrateTo16_WithoutAKeyRing_LeavesEncryptedPasswordsForTheNextSave` | v15 `ENC[...]` password, migration without protector | Password unchanged; version still stamped to 16 (the next ConfigTool save hashes it) |
| `MigrateTo16_UserWithoutPassword_AndAlreadyHashedOne_AreUntouched` | Users with `null`, `""` and an existing hash | All three unchanged |
| `MigrateFile_V15WithEncryptedPassword_KeepsTheOldValueInTheBackupOnly` | v15 file on disk with an `ENC[...]` password | Migrated to 16; file holds a hash and no `ENC[`; the backup still has the encrypted value — the way back to an older version |

---

### ConfigSchemaLoadTests (`Infrastructure/Config/ConfigSchemaLoadTests.cs`)

Verifies that every JSON key written by the service (`graphmailer.json`) is correctly read back into `ConfigDocument` by `ConfigService.Load()`, so ConfigTool can display and edit values without silently discarding them.

| Test | Scenario | Expected result |
|---|---|---|
| `Load_AdminNotifications_ConfigDecryptionErrorDisabled_AppearsInDocNotification` | `ConfigDecryptionError.Enabled = false` | `doc.Notification.NotifConfigDecryption == false` |
| `Load_AdminNotifications_ConfigDecryptionErrorAbsent_DefaultsToEnabled` | Key missing | `true` — the alert stays on by default |
| `Load_AdminNotifications_QueueStalledDisabled_AppearsInDocNotification` | `QueueStalled.Enabled = false` | `doc.Notification.NotifQueueStalled == false` |
| `Load_AdminNotifications_QueueStalledAbsent_DefaultsToEnabled` | Key missing | `true` |
| `Load_Certificate_FailClosed_AppearsInDocCertificateFailClosed` | `Certificate.FailClosed = true` in JSON | `doc.Certificate.FailClosed == true` |
| `Load_Certificate_FailClosedAbsent_DefaultsToFalse` | `Certificate` section without the key (pre-v2 config) | `doc.Certificate.FailClosed == false` |
| `Load_CertificateMonitoring_WarningThresholdDays_AppearsInDocMonitoringCertWarnDays` | `CertificateMonitoring.WarningThresholdDays = 7` in JSON | `doc.Monitoring.CertWarnDays == 7` |
| `Load_CertificateMonitoring_EnabledAndInterval_AppearInDocMonitoring` | `Enabled = false`, `CheckIntervalHours = 6` | Both surface in `doc.Monitoring` |
| `Load_DiskSpaceMonitoring_ThresholdPercent_AppearsInDocMonitoringDiskWarnPct` | `DiskSpaceMonitoring.ThresholdPercent = 25` | `doc.Monitoring.DiskWarnPct == 25` |
| `Load_DiskSpaceMonitoring_EnabledAndInterval_AppearInDocMonitoring` | `Enabled = false`, `CheckIntervalMinutes = 15` | Both surface in `doc.Monitoring` |
| `Load_PortMonitoring_CheckIntervalMinutes_AppearsInDocMonitoringPortCheckInterval` | `PortMonitoring.CheckIntervalMinutes = 3` | `doc.Monitoring.PortCheckIntervalMinutes == 3` |
| `Load_PortMonitoring_EnabledAndOutageThreshold_AppearInDocMonitoring` | `Enabled = false`, `OutageAlertThresholdMinutes = 30` | Both surface in `doc.Monitoring` |
| `Load_QueueMonitoring_AllKeys_AppearInDocMonitoring` | `Enabled = false`, interval 7, max age 120 | All three surface in `doc.Monitoring` |
| `Load_QueueMonitoring_Absent_UsesDefaults` | Section missing | `true`, 5, 60 |
| `Load_GraphApiMonitoring_CheckIntervalMinutes_AppearsInDocMonitoringGraphCheckInterval` | `GraphApiMonitoring.CheckIntervalMinutes = 30` | `doc.Monitoring.GraphCheckIntervalMinutes == 30` |
| `Load_GraphApiMonitoring_Enabled_AppearsInDocMonitoring` | `GraphApiMonitoring.Enabled = false` | `doc.Monitoring.GraphMonitoringEnabled == false` |
| `Load_Monitoring_AllSectionsAbsent_EveryMonitorDefaultsToEnabled` | No monitoring sections at all | All four monitors default to enabled |
| `Load_AdminNotifications_RepeatAndRecovery_AppearInDocNotification` | `RenotifyMinutes = 60`, `SendRecoveryNotification = false` | Both surface in `doc.Notification` |
| `Load_AdminNotifications_RepeatAndRecoveryAbsent_DefaultToDailyRepeatWithAllClear` | Neither key present | `RenotifyMinutes == 1440`, `SendRecoveryNotification == true` |
| `Load_AdminNotifications_RenotifyZero_IsPreservedAsReportOnce` | `RenotifyMinutes = 0` | Stays `0` — a real setting ("tell me once"), not an unset value |
| `Load_AdminNotifications_RecipientAddresses_AppearsInDocNotificationRecipientAddresses` | `RecipientAddresses: ["ops@corp.com"]` | `doc.Notification.RecipientAddresses` contains the address |
| `Load_AdminNotifications_SenderAddress_AppearsInDocNotificationNotifFrom` | `SenderAddress: "relay@corp.com"` | `doc.Notification.NotifFrom == "relay@corp.com"` |
| `Load_AdminNotifications_SubjectPrefix_AppearsInDocNotificationSubjectPrefix` | `SubjectPrefix: "[PROD]"` | `doc.Notification.SubjectPrefix == "[PROD]"` |
| `Load_AdminNotifications_IpBlockedAlert_Disabled_AppearsInDocNotifIpBlocked_False` | `IpBlockedAlert.Enabled = false` | `doc.Notification.NotifIpBlocked == false` |
| `Load_AdminNotifications_EmailDeliveryFailed_Disabled_AppearsInDocNotifDeliveryFailed_False` | `EmailDeliveryFailed.Enabled = false` | `doc.Notification.NotifDeliveryFailed == false` |
| `Load_AdminNotifications_CertificateExpiringWarning_Disabled_AppearsInDocNotifCertExpiring_False` | `CertificateExpiringWarning.Enabled = false` | `doc.Notification.NotifCertExpiring == false` |
| `Load_AdminNotifications_CertificateExpired_Disabled_AppearsInDocNotifCertExpired_False` | `CertificateExpired.Enabled = false` | `doc.Notification.NotifCertExpired == false` |
| `Load_AdminNotifications_LowDiskSpaceWarning_Disabled_AppearsInDocNotifDiskSpace_False` | `LowDiskSpaceWarning.Enabled = false` | `doc.Notification.NotifDiskSpace == false` |
| `Load_AdminNotifications_GraphApiConnectionError_Disabled_AppearsInDocNotifGraphDown_False` | `GraphApiConnectionError.Enabled = false` | `doc.Notification.NotifGraphDown == false` |
| `Load_AdminNotifications_PortMonitoringAlert_Disabled_AppearsInDocNotifPortDown_False` | `PortMonitoringAlert.Enabled = false` | `doc.Notification.NotifPortDown == false` |
| `Load_Server_AuthRequired_True_MapsToAuthMode_Required` | `AuthRequired: true` on server entry | `doc.Servers[0].AuthMode == "Required"` |
| `Load_Server_AuthMode_None_RoundTripsCorrectly` | `AuthMode: "None"`, `AuthRequired: false` | `doc.Servers[0].AuthMode == "None"` |
| `Load_AllMonitoringAndNotificationKeys_AllMappedToConfigDocument` | All monitoring + notification keys set | All matching `ConfigDocument` properties contain the written values |
| `Load_MailQueue_MailDir_AppearsInDocMailQueueMailDir` | `MailQueue.MailDir = "D:\MailStorage"` | `doc.MailQueue.MailDir == "D:\MailStorage"` |
| `Load_MailQueue_FailedEmailRetentionDays_AppearsInDocMailQueue` | `MailQueue.FailedEmailRetentionDays = 14` | `doc.MailQueue.FailedEmailRetentionDays == 14` |
| `Load_MailQueue_MinFreeDiskSpaceMb_AppearsInDocMailQueue` | `MailQueue.MinFreeDiskSpaceMb = 2048` | `doc.MailQueue.MinFreeDiskSpaceMb == 2048` |
| `Load_MailQueue_MinFreeDiskSpaceMbAbsent_DefaultsTo1024` | Key missing | `1024` |
| `Load_MailQueue_RetryPolicy_AppearsInDocMailQueue` | `MailQueue` transient/steady/expiration keys | `doc.MailQueue.{TransientRetryCount,TransientRetryIntervalSeconds,RetryIntervalSeconds,MessageExpirationHours}` match |
| `Load_Metrics_Enabled_False_AppearsInDocMetricsEnabled_False` | `Metrics.Enabled = false` | `doc.Metrics.Enabled == false` |
| `Load_Metrics_RetentionDays_AppearsInDocMetricsRetentionDays` | `Metrics.RetentionDays = 30` | `doc.Metrics.RetentionDays == 30` |
| `Load_LogFiles_RetentionDays_AppearInDocLogging` | `LogFiles.RetentionDays = 14`, `ErrorRetentionDays = 90` | `doc.Logging.RetentionDays == 14`, `ErrorRetentionDays == 90` |
| `Load_LogFiles_Absent_FallsBackToTheDefaults` | No `LogFiles` section | `doc.Logging.RetentionDays == 7`, `ErrorRetentionDays == 30`, `MessageDetails == false` |
| `Load_LogFiles_MessageDetails_AppearsInDocLogging` | `LogFiles.MessageDetails = true` | `doc.Logging.MessageDetails == true` |
| `Load_Metrics_CleanupIntervalHours_AppearsInDocMetricsCleanupIntervalHours` | `Metrics.CleanupIntervalHours = 12` | `doc.Metrics.CleanupIntervalHours == 12` |
| `Load_Metrics_PerformanceMetrics_Enabled_False_AppearsInDocMetricsPerfMetricsEnabled_False` | `Metrics.PerformanceMetrics.Enabled = false` | `doc.Metrics.PerfMetricsEnabled == false` |
| `Load_Metrics_PerformanceMetrics_MemoryIntervalSeconds_AppearsInDocMetricsPerfMemoryIntervalSeconds` | `PerformanceMetrics.MemoryIntervalSeconds = 120` | `doc.Metrics.PerfMemoryIntervalSeconds == 120` |
| `Load_Metrics_PerformanceMetrics_CpuIntervalSeconds_AppearsInDocMetricsPerfCpuIntervalSeconds` | `PerformanceMetrics.CpuIntervalSeconds = 30` | `doc.Metrics.PerfCpuIntervalSeconds == 30` |
| `Load_Metrics_PerformanceMetrics_DiskIntervalSeconds_AppearsInDocMetricsPerfDiskIntervalSeconds` | `PerformanceMetrics.DiskIntervalSeconds = 600` | `doc.Metrics.PerfDiskIntervalSeconds == 600` |
| `Load_Backup_AllFields_AppearInDocBackup` | Full `Backup` section in JSON (freq, time, day, max, dir, email) | All map to `doc.Backup.*` |
| `Load_AdminNotifications_BackupResult_Disabled_AppearsInDocNotifBackup_False` | `BackupResult.Enabled = false` | `doc.Notification.NotifBackup == false` |
| `Load_AdminNotifications_ScheduledReport_AllFields_AppearInDocNotification` | Full `AdminNotifications.ScheduledReport` section (enabled, frequency, time, day-of-week, day-of-month) | All map to `doc.Notification.Report*` |
| `Load_UpdateCheck_Enabled_AppearsInDocMonitoringUpdateCheckEnabled` | `UpdateCheck.Enabled = true` | `doc.Monitoring.UpdateCheckEnabled == true` |
| `Load_UpdateCheck_Absent_DefaultsToDisabled` | No `UpdateCheck` section (pre-v3 config) | `doc.Monitoring.UpdateCheckEnabled == false` |
| `Load_Telemetry_Enabled_AppearsInDocMonitoringTelemetryEnabled` | `Telemetry.Enabled = true` | `doc.Monitoring.TelemetryEnabled == true` |
| `Load_Telemetry_Absent_DefaultsToDisabled` | No `Telemetry` section (pre-v4 config) | `doc.Monitoring.TelemetryEnabled == false` — telemetry is strictly opt-in |
| `Load_AdminNotifications_UpdateAvailable_Enabled_AppearsInDocNotifUpdateAvailable_True` | `UpdateAvailable.Enabled = true` | `doc.Notification.NotifUpdateAvailable == true` |
| `Load_AdminNotifications_UpdateAvailable_Absent_DefaultsToDisabled` | `NotificationTypes` without `UpdateAvailable` | `doc.Notification.NotifUpdateAvailable == false` (opt-in) |
| `Load_AdminNotifications_GraphCertificateExpiringWarning_Disabled_AppearsInDocNotifGraphCertExpiring_False` | `GraphCertificateExpiringWarning.Enabled = false` | `doc.Notification.NotifGraphCertExpiring == false` |
| `Load_AdminNotifications_GraphCertificateExpiringWarning_Absent_DefaultsToEnabled` | Pre-v7 config without the key | `NotifGraphCertExpiring == true` — the last warning before Graph auth dies must not default to off |
| `Load_AdminNotifications_Enabled_AppearsInDocNotificationNotifEnabled` | `Enabled: false` with recipients present | `doc.Notification.NotifEnabled == false` — authoritative since v6, not derived |
| `Load_AdminNotifications_EnabledAbsentWithRecipients_FallsBackToTheDerivedValue` | Pre-v6 file: recipients, no `Enabled` key | `NotifEnabled == true` — restored backups that bypass the migration keep working |
| `Load_AdminNotifications_EnabledAbsentWithoutRecipients_IsDisabled` | Pre-v6 file: no recipients, no `Enabled` key | `NotifEnabled == false` |
| `Load_Server_AuthMode_AppearsInDocServerAuthMode` | `Servers[0].AuthMode = "None"` | `doc.Servers[0].AuthMode == "None"` |
| `Load_Recommendations_Dismissed_AppearsInDocRecommendationsDismissed` | `Recommendations.Dismissed: ["telemetry","log-level"]` | `doc.Recommendations.Dismissed` holds both ids in order |
| `Load_Recommendations_Absent_DefaultsToNothingDismissed` | No `Recommendations` section (pre-v5 config) | `doc.Recommendations.Dismissed` empty — every applicable hint is shown until hidden |
| `Load_Smtp_MaxRecipients_AppearsInDocSmtpMaxRecipients` | `Smtp.MaxRecipients = 800` | `doc.Smtp.MaxRecipients == 800` |
| `Load_Smtp_MaxRecipientsAbsent_DefaultsTo500` | `Smtp` section without the key (pre-v8 config) | `doc.Smtp.MaxRecipients == 500` — Exchange Online's own default for `RecipientLimits` |
| `Load_Smtp_Timeouts_AppearInDocSmtp` | `IdleTimeoutSeconds` 900, `SessionTimeoutSeconds` 1800 | Both on `doc.Smtp` |
| `Load_Smtp_TimeoutsAbsent_DefaultTo300And600` | `Smtp` section without the keys (pre-v14 config) | 300 and 600 |
| `Load_MalwareScan_Scalars_AppearInDoc` | Mode, timeout, max scan bytes, retention in JSON | All four surface in `doc.MalwareScan` |
| `Load_MalwareScan_Absent_DefaultsToAuditMode` | No `MalwareScan` section (pre-v10 config) | `Mode == "Audit"` — an upgrade must not start rejecting mail |
| `Load_MalwareScan_UnknownMode_FallsBackToAudit` | `Mode: "Enfroce"` (typo) | `"Audit"` — a typo must never resolve to the blocking mode |
| `Load_MalwareScan_AllowedContentHashes_AppearInDoc` | Two allowlist entries, one with a note | Both parsed, note preserved, missing note stays null |
| `Load_MalwareScan_HashEntryWithoutSha256_IsDropped` | Entry with only a note | Dropped — an entry without a hash matches nothing |
| `Load_MalwareScan_BypassLists_AppearInDoc` | Bypass user + two IP ranges | Both lists surface in order |
| `Load_MalwareScan_BypassIpComments_AppearInDoc` | Bypass address with a comment in the parallel map | Address and comment both surface |
| `Load_MalwareScan_BypassIpCommentsAbsent_DefaultsToEmpty` | Address without comments map | Comment map empty |
| `Load_MalwareScan_BypassListsAbsent_DefaultToEmpty` | No `MalwareScan` section | All three lists empty |
| `Load_MessageRules_SectionAbsent_UsesDefaults` | No `MessageRules` section in the file | Engine off, limits at their defaults, no rules — an upgrade must never start rewriting mail |
| `Load_MessageRules_ScalarsAppearInDoc` | All five scalars set | Each reaches the document |
| `Load_MessageRules_RuleWithConditionsAndActions_AppearsInDoc` | Full rule with two conditions and three actions | Every field parsed, including `Negate`, `CaseSensitive`, `HeaderName`, `Recipient`, `Html` and `SmtpCode` |
| `Load_MessageRules_PreservesRuleOrder` | Three rules in a deliberate order | Order preserved — the array order is the evaluation order |
| `Load_MessageRules_UnknownMode_FallsBackToAudit` | `"Mode": "Enfroce"` | Falls back to Audit — a typo must not silently start rewriting mail |
| `Load_MessageRules_UnknownMatch_FallsBackToAll` | `"Match": "Either"` | Falls back to All |
| `Load_MessageRules_ActionWithoutType_IsDropped` | Action object with no `Type` | Dropped; the valid action survives |
| `Load_MessageRules_RuleWithoutConditions_KeepsAnEmptyList` | Rule with no conditions | Empty list kept — a deliberate "apply to all"; `Enabled` defaults to true |

| `Load_SenderRouting_Enabled_AppearsInDocSrEnabled` | `SenderRouting.Enabled = true` | `doc.SenderRouting.SrEnabled == true` |
| `Load_SenderRouting_RelayMailbox_AppearsInDocSrRelayMailbox` | `RelayMailbox = "relay@corp.com"` | Value round-trips into the document |
| `Load_SenderRouting_RelayCacheMinutes_AppearsInDocSrRelayCacheMinutes` | `RelayCacheMinutes = 15` | `15` |
| `Load_SenderRouting_Routes_AppearInDocSrRoutes` | Two routes, exact address + `@domain` | Both read back in order with sender and mailbox |
| `Load_SenderRouting_RouteWithoutMailbox_IsDropped` | Routes missing `Sender` or `Mailbox` | Only the complete route survives — a half-filled route looks configured but does nothing |
| `Load_SenderValidation_AcceptMailboxlessSenders_AppearsInDocSvAcceptMailboxless` | `AcceptMailboxlessSenders = true` | `true` |
| `Load_SenderValidation_LegacySplitKeys_TurnTheMergedOptionOn` | Pre-release file with `IncludeGroups: true` | Merged option on — renaming a key must not silently switch a feature off |
| `Load_SenderValidation_LegacyAcceptTenantDomains_TurnsTheMergedOptionOn` | Pre-release file with `AcceptTenantDomains: true` | Merged option on |
| `Load_SenderValidation_LegacyKeyWins_UntilTheFileIsSavedOnce` | Merged key false (the appsettings default) next to a legacy true | On, and still on after a save — the ambiguity lasts one load |
| `Load_SenderValidation_NoLegacyKeys_HonoursAnExplicitOff` | Only the merged key, false | Off |
| `Save_SenderValidation_DropsTheLegacyKeys` | Pre-release file saved once | `IncludeGroups` / `AcceptTenantDomains` gone, merged key written |
| `Save_SenderRouting_DropsTheLegacyAutoFallbackKey` | Pre-release file with `AutoFallback` | Key gone — relaying is unconditional now |
---

### ConfigSchemaBindingTests (`Infrastructure/Config/ConfigSchemaBindingTests.cs`)

Verifies that `ConfigService.Save()` writes the correct JSON keys so that `Microsoft.Extensions.Configuration` binds them correctly into the service's `*Options` classes at runtime.

| Test | Scenario | Expected result |
|---|---|---|
| `Save_NotifConfigDecryption_False_BindsToConfigDecryptionErrorEnabled_False` | `NotifConfigDecryption = false` saved | Options bound: `AdminNotifications:NotificationTypes:ConfigDecryptionError:Enabled == false` |
| `Save_NotifQueueStalled_False_BindsToQueueStalledEnabled_False` | `NotifQueueStalled = false` saved | `NotificationTypes.QueueStalled.Enabled == false` |
| `Save_CertificateFailClosed_BindsToCertificateFailClosed` | `doc.Certificate.FailClosed = true` saved | Options bound: `Certificate:FailClosed == true` |
| `Save_FailedEmailRetentionDays_BindsToMailQueueFailedEmailRetentionDays` | `doc.MailQueue.FailedEmailRetentionDays = 14` saved | Options bound: `MailQueue:FailedEmailRetentionDays == 14` |
| `Save_MinFreeDiskSpaceMb_BindsToMailQueueMinFreeDiskSpaceMb` | `doc.MailQueue.MinFreeDiskSpaceMb = 0` saved | `MailQueue:MinFreeDiskSpaceMb == 0` |
| `Save_CertWarnDays_BindsToCertificateMonitoringWarningThresholdDays` | `doc.Monitoring.CertWarnDays = 7` saved | Options bound: `CertificateMonitoring:WarningThresholdDays == 7` |
| `Save_CertMonitoringEnabledAndInterval_BindToCertificateMonitoringOptions` | `CertMonitoringEnabled = false`, `CertCheckIntervalHours = 6` | `CertificateMonitoring:Enabled` + `:CheckIntervalHours` bind |
| `Save_DiskWarnPct_BindsToDiskSpaceMonitoringThresholdPercent` | `doc.Monitoring.DiskWarnPct = 25` saved | `DiskSpaceMonitoring:ThresholdPercent == 25` |
| `Save_DiskMonitoringEnabledAndInterval_BindToDiskSpaceMonitoringOptions` | `DiskMonitoringEnabled = false`, `DiskCheckIntervalMinutes = 15` | `DiskSpaceMonitoring:Enabled` + `:CheckIntervalMinutes` bind |
| `Save_PortCheckIntervalMinutes_BindsToPortMonitoringCheckIntervalMinutes` | `doc.Monitoring.PortCheckIntervalMinutes = 3` saved | `PortMonitoring:CheckIntervalMinutes == 3` |
| `Save_PortMonitoringEnabledAndOutageThreshold_BindToPortMonitoringOptions` | `PortMonitoringEnabled = false`, `PortOutageThresholdMinutes = 30` | `PortMonitoring:Enabled` + `:OutageAlertThresholdMinutes` bind |
| `Save_QueueMonitoring_BindsToQueueMonitoringOptions` | Queue monitor off, interval 7, max age 120 saved | All three bind to `QueueMonitoringOptions` |
| `Save_GraphCheckIntervalMinutes_BindsToGraphApiMonitoringCheckIntervalMinutes` | `doc.Monitoring.GraphCheckIntervalMinutes = 30` saved | `GraphApiMonitoring:CheckIntervalMinutes == 30` |
| `Save_GraphMonitoringEnabled_BindsToGraphApiMonitoringEnabled` | `GraphMonitoringEnabled = false` | `GraphApiMonitoring:Enabled == false` |
| `Save_RepeatAndRecovery_BindToAdminNotificationsOptions` | `RenotifyMinutes = 60`, `SendRecoveryNotification = false` | Both bind to `AdminNotificationsOptions` |
| `Save_RenotifyZero_BindsAsReportOnce` | `RenotifyMinutes = 0` | Binds as `0` — "report once until it clears", not "unset" |
| `Save_RecipientAddresses_BindToAdminNotificationsRecipientAddresses` | Master switch on + recipient address in doc | `AdminNotifications:RecipientAddresses[0]` matches, `Enabled == true` |
| `Save_MasterSwitchOff_DisablesAdminNotificationsButKeepsTheRecipients` | Master switch off, recipients present | `Enabled == false`, recipients preserved — since v6 the flag is authoritative, not derived |
| `Save_RecipientAddressesEmpty_DisablesAdminNotifications` | Empty recipient list | `AdminNotifications:Enabled == false` |
| `Save_NotifGraphCertExpiring_False_BindsToGraphCertificateExpiringWarningEnabled_False` | `NotifGraphCertExpiring = false` | `GraphCertificateExpiringWarning:Enabled == false` |
| `Save_Servers_AuthModeBindsToSmtpServerEntry` | Two listeners with AuthMode `None` / `Required` | `SmtpServerEntry.AuthMode` binds, and `AcceptsCredentials`/`IsPlaintext` reflect it |
| `Save_SmtpLimits_BindToSmtpOptions` | `doc.Smtp` with 50 MB / 800 recipients / banner `Relay` / idle 900 s / session 1800 s saved | `Smtp:MaxSizeBytes`, `Smtp:MaxRecipients`, `Smtp:Banner`, `Smtp:IdleTimeoutSeconds`, `Smtp:SessionTimeoutSeconds` all bind — a raised tenant `RecipientLimits` must reach the service, not just the ConfigTool |
| `Save_SubjectPrefix_BindsToAdminNotificationsSubjectPrefix` | `SubjectPrefix = "[PROD]"` | `AdminNotifications:SubjectPrefix == "[PROD]"` |
| `Save_ScheduledReport_BindsToAdminNotificationsScheduledReport` | `doc.Notification.Report*` set (Monthly, 08:30, Friday, day 5) saved | `AdminNotifications:ScheduledReport` binds to `ScheduledReportOptions` (Enabled, Frequency, TimeOfDay, DayOfWeek, DayOfMonth) |
| `Save_NotifIpBlocked_False_BindsToIpBlockedAlertEnabled_False` | `NotifIpBlocked = false` | `IpBlockedAlert:Enabled == false` |
| `Save_NotifDeliveryFailed_False_BindsToEmailDeliveryFailedEnabled_False` | `NotifDeliveryFailed = false` | `EmailDeliveryFailed:Enabled == false` |
| `Save_NotifCertExpiring_False_BindsToCertificateExpiringWarningEnabled_False` | `NotifCertExpiring = false` | `CertificateExpiringWarning:Enabled == false` |
| `Save_NotifCertExpired_False_BindsToCertificateExpiredEnabled_False` | `NotifCertExpired = false` | `CertificateExpired:Enabled == false` |
| `Save_NotifDiskSpace_False_BindsToLowDiskSpaceWarningEnabled_False` | `NotifDiskSpace = false` | `LowDiskSpaceWarning:Enabled == false` |
| `Save_NotifGraphDown_False_BindsToGraphApiConnectionErrorEnabled_False` | `NotifGraphDown = false` | `GraphApiConnectionError:Enabled == false` |
| `Save_NotifPortDown_False_BindsToPortMonitoringAlertEnabled_False` | `NotifPortDown = false` | `PortMonitoringAlert:Enabled == false` |
| `Save_AuthModeRequired_BindsToSmtpServerEntryAuthRequired_True` | `AuthMode = "Required"` | JSON entry has `AuthRequired: true` |
| `Save_AuthModeNone_BindsToSmtpServerEntryAuthRequired_False` | `AuthMode = "None"` | JSON entry has `AuthRequired: false` |
| `Save_AllMonitoringAndNotificationFields_BindCorrectlyAsServiceOptions` | All monitoring + notification fields set | All corresponding Options properties bound correctly |
| `Save_MailQueueMailDir_BindsToMailQueueOptionsMailDir` | `MailQueue.MailDir = "D:\MailStorage"` | `MailQueueOptions.MailDir == "D:\MailStorage"` |
| `Save_MailQueueRetryPolicy_BindsToMailQueueOptions` | `doc.MailQueue` transient/steady/expiration set | `MailQueueOptions.{TransientRetryCount,TransientRetryIntervalSeconds,RetryIntervalSeconds,MessageExpirationHours}` bind correctly |
| `Save_MetricsEnabled_False_BindsToMetricsOptionsEnabled_False` | `Metrics.Enabled = false` | `MetricsOptions.Enabled == false` |
| `Save_MetricsRetentionDays_BindsToMetricsOptionsRetentionDays` | `Metrics.RetentionDays = 30` | `MetricsOptions.RetentionDays == 30` |
| `Save_LoggingRetentionDays_BindsToLogFilesOptions` | `doc.Logging.RetentionDays = 21`, `ErrorRetentionDays = 120` saved | `LogFilesOptions.RetentionDays == 21`, `ErrorRetentionDays == 120` |
| `Save_LoggingMessageDetails_BindsToLogFilesOptions` | `doc.Logging.MessageDetails = true` saved | `LogFilesOptions.MessageDetails == true` |
| `Save_MetricsCleanupIntervalHours_BindsToMetricsOptionsCleanupIntervalHours` | `Metrics.CleanupIntervalHours = 12` | `MetricsOptions.CleanupIntervalHours == 12` |
| `Save_MetricsPerfEnabled_False_BindsToPerformanceMetricsOptionsEnabled_False` | `Metrics.PerfMetricsEnabled = false` | `PerformanceMetricsOptions.Enabled == false` |
| `Save_MetricsPerfMemoryIntervalSeconds_BindsToPerformanceMetricsOptionsMemoryIntervalSeconds` | `PerfMemoryIntervalSeconds = 120` | `PerformanceMetricsOptions.MemoryIntervalSeconds == 120` |
| `Save_MetricsPerfCpuIntervalSeconds_BindsToPerformanceMetricsOptionsCpuIntervalSeconds` | `PerfCpuIntervalSeconds = 30` | `PerformanceMetricsOptions.CpuIntervalSeconds == 30` |
| `Save_MetricsPerfDiskIntervalSeconds_BindsToPerformanceMetricsOptionsDiskIntervalSeconds` | `PerfDiskIntervalSeconds = 600` | `PerformanceMetricsOptions.DiskIntervalSeconds == 600` |
| `Save_DisabledUser_BindsToUserEntryEnabledFalse` | User saved with `Enabled = false` | Runtime `UserEntry.Enabled == false` (regression: flag was silently dropped) |
| `Backup_AllFields_BindToBackupOptions` | Full `Backup` section saved | `BackupOptions` bound: frequency (enum), time, day (enum), max, dir, email + recipients |
| `Backup_Password_IsWrittenEncrypted` | `Backup.Password` saved | JSON value is `ENC[...]` |
| `Recommendations_Dismissed_BindsToRecommendationOptions` | `Recommendations.Dismissed` saved with two ids | `RecommendationOptions.Dismissed` binds both ids in order |
| `Recommendations_NothingDismissed_BindsToAnEmptyList` | Default document saved | `RecommendationOptions.Dismissed` empty |
| `Save_NotifBackup_False_BindsToBackupResultEnabled_False` | `Notification.NotifBackup = false` | `AdminNotifications:NotificationTypes:BackupResult:Enabled == false` |
| `Save_UpdateCheckEnabled_BindsToUpdateCheckEnabled` | `doc.Monitoring.UpdateCheckEnabled = true` saved | Options bound: `UpdateCheck:Enabled == true` |
| `Save_TelemetryEnabled_BindsToTelemetryOptionsEnabled` | `doc.Monitoring.TelemetryEnabled = true` saved | Options bound: `Telemetry:Enabled == true` |
| `Save_TelemetryDisabled_BindsToTelemetryOptionsDisabled` | `doc.Monitoring.TelemetryEnabled = false` saved | Options bound: `Telemetry:Enabled == false` |
| `Save_NotifUpdateAvailable_True_BindsToUpdateAvailableEnabled_True` | `Notification.NotifUpdateAvailable = true` | `AdminNotifications:NotificationTypes:UpdateAvailable:Enabled == true` |
| `MalwareScan_Scalars_BindToMalwareScanOptions` | Mode, timeout, max scan bytes, retention saved | `MalwareScanOptions` bound; the mode string binds onto the enum |
| `MalwareScan_DefaultDocument_BindsToAuditMode` | Default document saved | `Mode == MalwareScanMode.Audit` — a freshly written config observes rather than rejects |
| `MalwareScan_AllowedContentHashes_BindToMalwareScanOptions` | Two allowlist entries saved | Hashes and note bind through the object array |
| `MalwareScan_BypassLists_BindToMalwareScanOptions` | Bypass user + two IP ranges saved | Both lists bind in order |
| `MalwareScan_BypassIpComment_SurvivesASaveLoadRoundTrip` | Address + comment saved, then loaded | Comment preserved (the reported defect: the dialog offered a comment that nothing persisted) |
| `MalwareScan_CommentForARemovedAddress_IsNotPersisted` | Comment map holds a key with no matching address | Orphan dropped on save, so it cannot reappear when the address is added again |
| `MalwareScan_BypassIpComments_DoNotReachTheRuntimeOptions` | Address + comment saved | `MalwareScanOptions.BypassIpAddresses` binds to the address alone — the notes must not disturb matching |
| `MalwareScan_EmptyBypassLists_BindToEmptyLists` | Default document saved | All three lists empty — array-merge guard: a default entry in `appsettings.json` would leak into a shorter user list by index |
| `Save_NotifMalwareDetected_False_BindsToMalwareDetectedEnabled_False` | `Notification.NotifMalwareDetected = false` | `AdminNotifications:NotificationTypes:MalwareDetected:Enabled == false` |
| `Save_NotifMalwareScanFailure_False_BindsToMalwareScanFailureEnabled_False` | `Notification.NotifMalwareScanFailure = false` | `AdminNotifications:NotificationTypes:MalwareScanFailure:Enabled == false` |
| `Save_MessageRules_ScalarsBindToMessageRulesOptions` | All five scalars saved | `MessageRulesOptions` bound |
| `Save_MessageRules_RuleBindsWithConditionsAndActions` | Full rule saved | Enums, nested condition and action lists all bind onto the runtime types |
| `Save_MessageRules_PreservesRuleOrderThroughBinding` | Three rules in a deliberate order | Order survives the round-trip through the configuration binder |
| `Save_MessageRules_EmptyRuleList_BindsToAnEmptyList` | Default document saved | Empty — array-merge guard: a default rule in `appsettings.json` would leak into a shorter user list by index |
| `Save_MessageRules_WritesOnlyThePropertiesAnActionUses` | PrefixSubject carrying a stray header name and reply code | Only `Value` written — the action schema decides what an action really carries |
| `Save_MessageRules_SubjectPrefixKeepsItsTrailingSpace` | Prefix `"[EXTERNAL] "` saved | The space survives the config file, a reload and the options binder |
| `Save_MessageRules_BodyTextKeepsItsWhitespace` | Body text with blank lines and indentation | Preserved through save and load |
| `Save_MessageRules_RoundTripsThroughLoad` | Rule saved and loaded again | Every field comes back unchanged |
| `Save_SenderRouting_BindsToSenderRoutingOptions` | Document with all four scalars set | `SenderRoutingOptions` binds every one |
| `Save_SenderRoutingRoutes_BindToSenderRouteOptions` | Two routes | Both bind to `SenderRouteOptions` in order |
| `Save_SenderRoutingWithoutRoutes_WritesAnEmptyArray` | Routing on, no routes | Empty — array defaults must never live in `appsettings.json` (index merge would leak trailing entries) |
| `Save_SenderValidationGroupAndDomainFlags_BindToSenderValidationOptions` | The new flag on | `AcceptMailboxlessSenders` binds |
