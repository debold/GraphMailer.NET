using FluentAssertions;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.Tests.Unit.Services.Advisor;

/// <summary>
/// Contract tests for the shared recommendation catalog. Every rule gets an open/done pair,
/// because a rule that never fires is invisible and a rule that always fires trains operators to
/// ignore the whole feature.
///
/// The baseline (<see cref="Ideal"/>) is an installation that satisfies every rule, so a test
/// switching one thing off asserts against exactly one open hint — and the rest land in Done.
/// </summary>
public sealed class RecommendationEngineTests
{
    /// <summary>An installation nothing should be recommended for.</summary>
    private static RecommendationInput Ideal => new()
    {
        GraphConfigured = true,
        GraphUsesClientSecret = false,
        GraphUsesCertificate = true,
        EnabledListenerCount = 2,
        HasTlsListener = true,
        PlaintextAuthListeners = [],
        OptionalStartTlsListeners = [],
        SenderValidationEnabled = true,
        BackupEnabled = true,
        NdrEnabled = true,
        UpdateCheckEnabled = true,
        TelemetryEnabled = true,
        LogLevel = "Information",
        HasAdminNotificationRecipients = true,
        AdminNotificationsEnabled = true,
        DisabledCriticalNotifications = [],
        MalwareScanMode = "Enforce",
        MalwareScanProviderPresent = true,
    };

    /// <summary>Ids of the suggestions that currently ask for action.</summary>
    private static IReadOnlyList<string> IdsFor(RecommendationInput input)
        => [.. RecommendationEngine.Evaluate(input).Open.Select(r => r.Id)];

    /// <summary>Ids of the suggestions this installation already satisfies.</summary>
    private static IReadOnlyList<string> DoneIdsFor(RecommendationInput input)
        => [.. RecommendationEngine.Evaluate(input).Done.Select(r => r.Id)];

    [Fact]
    public void Evaluate_FullyConfiguredInstallation_HasNothingOpen()
        => RecommendationEngine.Evaluate(Ideal).Open.Should().BeEmpty();

    [Fact]
    public void Evaluate_FullyConfiguredInstallation_ReportsEveryRuleAsDone()
    {
        // The satisfied rules are kept rather than dropped, so the ConfigTool can show what was
        // suggested and already handled instead of an empty page.
        var summary = RecommendationEngine.Evaluate(Ideal);

        summary.Done.Select(r => r.Id).Should().BeEquivalentTo(
        [
            RecommendationIds.GraphClientCertificate,
            RecommendationIds.TlsListener,
            RecommendationIds.StartTlsRequired,
            RecommendationIds.SenderValidation,
            RecommendationIds.ConfigBackup,
            RecommendationIds.Ndr,
            RecommendationIds.LogLevel,
            RecommendationIds.AdminNotifications,
            RecommendationIds.CriticalNotifications,
            RecommendationIds.UpdateCheck,
            RecommendationIds.Telemetry,
            RecommendationIds.MalwareScanAudit,
            RecommendationIds.MalwareScanProvider,
        ]);
        summary.Done.Should().OnlyContain(r => r.State == RecommendationState.Done);
        summary.Dismissed.Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_DoneHint_CarriesTheSatisfiedWordingNotTheArgumentForIt()
    {
        // "Without it, a message …" reads wrong for something already switched on.
        var done = RecommendationEngine.Evaluate(Ideal).Done
            .Single(r => r.Id == RecommendationIds.Telemetry);

        done.DoneSummary.Should().Contain("is on");
        done.DoneSummary.Should().NotBe(done.Detail);
    }

    // ── Malware scan ─────────────────────────────────────────────────────────

    [Fact]
    public void Evaluate_AuditMode_RecommendsSwitchingToEnforce()
    {
        // Audit is the half-way state: it looks like a working filter but stops nothing, and an
        // installation left this way stays unprotected indefinitely.
        IdsFor(Ideal with { MalwareScanMode = "Audit" })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.MalwareScanAudit);
    }

    [Fact]
    public void Evaluate_ScanModeOff_IsNotNaggedAbout()
    {
        // Switching scanning off is a deliberate decision, not an oversight.
        IdsFor(Ideal with { MalwareScanMode = "Off" }).Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_NoAmsiProvider_RecommendsInstallingOne()
    {
        // Configured but inert: without a provider every message passes as if it had been
        // checked, and the scanner cannot report this on its own.
        IdsFor(Ideal with { MalwareScanProviderPresent = false })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.MalwareScanProvider);
    }

    [Fact]
    public void Evaluate_NoAmsiProvider_DoesNotAlsoAskToEnforce()
    {
        // Advising a mode change on a machine that cannot scan at all would be noise —
        // the missing provider is the thing to fix first.
        IdsFor(Ideal with { MalwareScanMode = "Audit", MalwareScanProviderPresent = false })
            .Should().NotContain(RecommendationIds.MalwareScanAudit);
    }

    [Fact]
    public void Evaluate_ScanModeOff_DoesNotAskForAProviderEither()
        => IdsFor(Ideal with { MalwareScanMode = "Off", MalwareScanProviderPresent = false })
            .Should().BeEmpty();

    // ── Windows Firewall ─────────────────────────────────────────────────────

    [Fact]
    public void Evaluate_FirewallRuleCoversPublicNetworks_RecommendsLimitingIt()
        => IdsFor(Ideal with { FirewallRuleCoversPublic = true })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.FirewallPublicProfile);

    [Fact]
    public void Evaluate_FirewallRuleLimited_IsListedAsDone()
    {
        var summary = RecommendationEngine.Evaluate(Ideal with { FirewallRuleCoversPublic = false });

        summary.Open.Should().BeEmpty();
        summary.Done.Select(r => r.Id).Should().Contain(RecommendationIds.FirewallPublicProfile);
    }

    [Fact]
    public void Evaluate_NoFirewallRuleFromSetup_SaysNothingAboutIt()
    {
        // Service registered by hand, or the rule removed: there is nothing to limit, and
        // "done" would claim a protection that is not there.
        var summary = RecommendationEngine.Evaluate(Ideal with { FirewallRuleCoversPublic = null });

        summary.All.Select(r => r.Id).Should().NotContain(RecommendationIds.FirewallPublicProfile);
    }

    // ── Service account ──────────────────────────────────────────────────────

    [Fact]
    public void Evaluate_ServiceRunsAsLocalSystem_RecommendsItsOwnAccount()
    {
        var open = RecommendationEngine.Evaluate(Ideal with { ServiceAccount = ServiceAccountKind.LocalSystem }).Open;

        open.Should().ContainSingle().Which.Id.Should().Be(RecommendationIds.ServiceAccount);
        open[0].Severity.Should().Be(RecommendationSeverity.Low);
        open[0].Target.Should().Be(RecommendationTarget.ServiceStatus);
    }

    [Fact]
    public void Evaluate_ServiceRunsUnderItsOwnAccount_IsListedAsDone()
    {
        var summary = RecommendationEngine.Evaluate(Ideal with { ServiceAccount = ServiceAccountKind.Virtual });

        summary.Open.Should().BeEmpty();
        summary.Done.Select(r => r.Id).Should().Contain(RecommendationIds.ServiceAccount);
    }

    [Theory]
    [InlineData("Unknown")]
    [InlineData("Other")]
    public void Evaluate_ServiceNotRegisteredOrAccountChosenByHand_SaysNothingAboutIt(string kind)
        => RecommendationEngine.Evaluate(Ideal with { ServiceAccount = Enum.Parse<ServiceAccountKind>(kind) })
            .All.Select(r => r.Id).Should().NotContain(RecommendationIds.ServiceAccount);

    [Fact]
    public void FromConfigDocument_PassesTheFirewallReadingThrough()
    {
        var doc = new ConfigDocument();

        RecommendationInput.FromConfigDocument(doc, amsiProviderPresent: true).FirewallRuleCoversPublic.Should().BeNull();
        RecommendationInput.FromConfigDocument(doc, amsiProviderPresent: true, firewallRuleCoversPublic: true)
            .FirewallRuleCoversPublic.Should().BeTrue();
    }

    // ── Security ─────────────────────────────────────────────────────────────

    [Fact]
    public void Evaluate_GraphUsesClientSecret_RecommendsCertificate()
        => IdsFor(Ideal with { GraphUsesClientSecret = true, GraphUsesCertificate = false })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.GraphClientCertificate);

    [Fact]
    public void Evaluate_GraphUsesBothSecretAndCertificate_DoesNotRecommendCertificate()
        => IdsFor(Ideal with { GraphUsesClientSecret = true, GraphUsesCertificate = true })
            .Should().BeEmpty("the certificate already takes precedence over the secret");

    [Fact]
    public void Evaluate_GraphNotConfigured_OmitsGraphRulesEntirely()
    {
        // A fresh install has neither a tenant id nor an auth method — advising on which of the
        // two auth flavours to use, or on sender validation, is noise before setup is done. They
        // must not show up as "done" either: that would claim something that was never checked.
        var summary = RecommendationEngine.Evaluate(Ideal with
        {
            GraphConfigured = false,
            GraphUsesClientSecret = true,
            GraphUsesCertificate = false,
            SenderValidationEnabled = false,
        });

        summary.All.Select(r => r.Id).Should()
            .NotContain(RecommendationIds.GraphClientCertificate)
            .And.NotContain(RecommendationIds.SenderValidation);
    }

    [Fact]
    public void Evaluate_PlaintextListenerAcceptsAuth_RecommendsTls()
        => IdsFor(Ideal with { PlaintextAuthListeners = ["SMTP (port 25)"] })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.TlsListener);

    [Fact]
    public void Evaluate_StartTlsOnlyOffered_RecommendsRequiringIt()
    {
        var open = RecommendationEngine.Evaluate(
            Ideal with { OptionalStartTlsListeners = ["Submission (port 587)"] }).Open;

        var hint = open.Should().ContainSingle().Which;
        hint.Id.Should().Be(RecommendationIds.StartTlsRequired);
        hint.Severity.Should().Be(RecommendationSeverity.Medium);
        hint.Detail.Should().Contain("Submission (port 587)");
    }

    [Fact]
    public void Evaluate_EveryStartTlsListenerRequiresIt_ReportsTheRuleAsDone()
        => DoneIdsFor(Ideal).Should().Contain(RecommendationIds.StartTlsRequired);

    [Fact]
    public void FromConfigDocument_StartTlsListeners_ListsOnlyTheOptionalEnabledOnes()
    {
        var doc = new ConfigDocument();
        doc.Servers.Add(new ConfigDocument.ServerEntry { Enabled = true, Name = "Optional", Port = 587, Mode = "StartTls", AuthMode = "Optional" });
        doc.Servers.Add(new ConfigDocument.ServerEntry { Enabled = true, Name = "Strict", Port = 2587, Mode = "StartTls", AuthMode = "Optional", RequireTls = true });
        doc.Servers.Add(new ConfigDocument.ServerEntry { Enabled = false, Name = "Off", Port = 3587, Mode = "StartTls", AuthMode = "Optional" });
        doc.Servers.Add(new ConfigDocument.ServerEntry { Enabled = true, Name = "Implicit", Port = 465, Mode = "Tls", AuthMode = "Optional" });
        doc.Servers.Add(new ConfigDocument.ServerEntry { Enabled = true, Name = "Plain", Port = 25, Mode = "Plain", AuthMode = "None" });

        RecommendationInput.FromConfigDocument(doc, amsiProviderPresent: true)
            .OptionalStartTlsListeners.Should().Equal("Optional (port 587)");
    }

    [Fact]
    public void Evaluate_PlaintextListenerWithoutAuth_DoesNotRecommendTls()
        // A plain listener with AuthMode "None" never sees a password, so there is nothing to
        // protect — the old rule fired on any plaintext listener and nagged such relays forever.
        => IdsFor(Ideal with { HasTlsListener = false, PlaintextAuthListeners = [] })
            .Should().BeEmpty();

    [Fact]
    public void Evaluate_PlaintextAuthListener_NamesTheAffectedListeners()
    {
        // The operator has to know which listener to change; "some listener" is not actionable.
        var detail = RecommendationEngine.Evaluate(
                Ideal with { PlaintextAuthListeners = ["SMTP (port 25)", "Legacy (port 2525)"] })
            .Open.Single(r => r.Id == RecommendationIds.TlsListener).Detail;

        detail.Should().Contain("SMTP (port 25)").And.Contain("Legacy (port 2525)");
    }

    [Fact]
    public void Evaluate_TlsRule_IsRatedHighBecauseCredentialsAreExposed()
        => RecommendationEngine.Evaluate(Ideal with { PlaintextAuthListeners = ["SMTP (port 25)"] })
            .Open.Single().Severity.Should().Be(RecommendationSeverity.High);

    [Fact]
    public void Evaluate_NoEnabledListener_OmitsTheTlsRuleEntirely()
        => RecommendationEngine.Evaluate(Ideal with
            {
                EnabledListenerCount = 0, HasTlsListener = false, PlaintextAuthListeners = [],
            })
            .All.Select(r => r.Id).Should().NotContain(RecommendationIds.TlsListener,
                "an install without any listener has a different problem, and calling it done would be a lie");

    // ── Reliability ──────────────────────────────────────────────────────────

    [Fact]
    public void Evaluate_SenderValidationOff_RecommendsSenderValidation()
        => IdsFor(Ideal with { SenderValidationEnabled = false })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.SenderValidation);

    [Fact]
    public void Evaluate_BackupOff_RecommendsBackup()
        => IdsFor(Ideal with { BackupEnabled = false })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.ConfigBackup);

    [Fact]
    public void Evaluate_NdrOff_RecommendsNdr()
        => IdsFor(Ideal with { NdrEnabled = false })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.Ndr);

    // ── Operations ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Verbose")]
    [InlineData("Debug")]
    [InlineData("Warning")]
    [InlineData("Error")]
    [InlineData("Fatal")]
    public void Evaluate_LogLevelOtherThanInformation_RecommendsInformation(string level)
        => IdsFor(Ideal with { LogLevel = level })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.LogLevel);

    [Fact]
    public void Evaluate_LogLevelInformationInAnyCasing_DoesNotRecommend()
        => IdsFor(Ideal with { LogLevel = "information" }).Should().BeEmpty();

    [Fact]
    public void Evaluate_VerboseLogLevel_ExplainsTheNoiseNotTheBlindSpot()
    {
        var detail = RecommendationEngine.Evaluate(Ideal with { LogLevel = "Debug" })
            .Open.Single(r => r.Id == RecommendationIds.LogLevel).Detail;

        detail.Should().Contain("Debug").And.Contain("fills the log directory");
    }

    [Fact]
    public void Evaluate_HighLogLevel_ExplainsTheBlindSpotNotTheNoise()
    {
        var detail = RecommendationEngine.Evaluate(Ideal with { LogLevel = "Error" })
            .Open.Single(r => r.Id == RecommendationIds.LogLevel).Detail;

        detail.Should().Contain("Error").And.Contain("never written");
    }

    [Fact]
    public void Evaluate_NoAdminRecipients_RecommendsAddingOne()
        => IdsFor(Ideal with { HasAdminNotificationRecipients = false })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.AdminNotifications);

    [Fact]
    public void Evaluate_CriticalNotificationsOff_RecommendsSwitchingThemOn()
        => IdsFor(Ideal with { DisabledCriticalNotifications = ["Low disk space"] })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.CriticalNotifications);

    [Fact]
    public void Evaluate_CriticalNotificationsHint_NamesTheDisabledAlerts()
    {
        var detail = RecommendationEngine.Evaluate(Ideal with
            {
                DisabledCriticalNotifications = ["Graph client certificate expiring", "Low disk space"],
            })
            .Open.Single(r => r.Id == RecommendationIds.CriticalNotifications).Detail;

        detail.Should().Contain("Graph client certificate expiring").And.Contain("Low disk space");
    }

    [Fact]
    public void Evaluate_CriticalNotificationsHint_IsRatedHighAndCallsOutTheGraphCertificate()
    {
        var hint = RecommendationEngine.Evaluate(
                Ideal with { DisabledCriticalNotifications = ["Graph client certificate expiring"] })
            .Open.Single();

        hint.Severity.Should().Be(RecommendationSeverity.High);
        hint.Impact.Should().Contain("can no longer send email",
            "the Graph certificate is the one alert whose absence cannot be recovered from");
    }

    [Theory]
    [InlineData(false, true)]   // master switch off
    [InlineData(true, false)]   // no recipients
    public void Evaluate_NotificationsCannotBeDelivered_OmitsTheCriticalNotificationsRule(
        bool masterOn, bool hasRecipients)
    {
        // The admin-notifications rule already covers this; repeating it as a second hint would
        // just be the same advice twice.
        var summary = RecommendationEngine.Evaluate(Ideal with
        {
            AdminNotificationsEnabled = masterOn,
            HasAdminNotificationRecipients = hasRecipients,
            DisabledCriticalNotifications = ["Low disk space"],
        });

        summary.All.Select(r => r.Id).Should().NotContain(RecommendationIds.CriticalNotifications);
    }

    [Fact]
    public void Evaluate_UpdateCheckOff_RecommendsUpdateCheck()
        => IdsFor(Ideal with { UpdateCheckEnabled = false })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.UpdateCheck);

    [Fact]
    public void Evaluate_TelemetryOff_RecommendsTelemetry()
        => IdsFor(Ideal with { TelemetryEnabled = false })
            .Should().ContainSingle().Which.Should().Be(RecommendationIds.Telemetry);

    // ── Ordering & metadata ──────────────────────────────────────────────────

    [Fact]
    public void Evaluate_MultipleHints_SortsBySeverityFirst()
    {
        var open = RecommendationEngine.Evaluate(Ideal with
        {
            GraphUsesClientSecret = true,   // High
            GraphUsesCertificate = false,
            BackupEnabled = false,          // Medium
            LogLevel = "Debug",             // Low
            TelemetryEnabled = false,       // Low
        }).Open;

        open.Select(r => r.Severity).Should().BeInAscendingOrder("High sorts before Medium before Low");
        open[0].Severity.Should().Be(RecommendationSeverity.High);
        open[^1].Severity.Should().Be(RecommendationSeverity.Low);
    }

    [Fact]
    public void Evaluate_SameSeverity_FallsBackToCategoryOrder()
    {
        var open = RecommendationEngine.Evaluate(Ideal with
        {
            SenderValidationEnabled = false,        // Medium · Reliability
            HasAdminNotificationRecipients = false, // Medium · Operations
        }).Open;

        open.Select(r => r.Id).Should().Equal(
            RecommendationIds.SenderValidation, RecommendationIds.AdminNotifications);
    }

    [Fact]
    public void Evaluate_EveryHint_ExplainsWhyItMatters()
    {
        // The severity rating has to be justified in words, not just asserted by a chip.
        var open = RecommendationEngine.Evaluate(new RecommendationInput
        {
            GraphConfigured = true,
            GraphUsesClientSecret = true,
            EnabledListenerCount = 1,
            PlaintextAuthListeners = ["SMTP (port 25)"],
            LogLevel = "Debug",
        }).Open;

        open.Should().OnlyContain(r => !string.IsNullOrWhiteSpace(r.Impact));
        open.Should().OnlyContain(r => r.Impact != r.Detail);
    }

    [Fact]
    public void Evaluate_EveryHint_CarriesATargetPageAndHelpPage()
    {
        // A hint the operator cannot act on is worse than no hint: both shortcuts must be filled.
        // Two inputs are needed because admin-notifications and critical-notifications are mutually
        // exclusive by design — the second only applies once notifications can be delivered.
        var unconfigured = RecommendationEngine.Evaluate(new RecommendationInput
        {
            GraphConfigured = true,
            GraphUsesClientSecret = true,
            EnabledListenerCount = 1,
            PlaintextAuthListeners = ["SMTP (port 25)"],
            OptionalStartTlsListeners = ["Submission (port 587)"],
            LogLevel = "Debug",
        }).Open;

        var withAlertsOff = RecommendationEngine.Evaluate(
            Ideal with { DisabledCriticalNotifications = ["Low disk space"] }).Open;

        // A third input for the same reason: the two malware-scan rules are mutually exclusive.
        // "Switch to Enforce" only applies where a provider exists, "install a provider" only
        // where none does, so no single installation can have both open.
        var withScanInAudit = RecommendationEngine.Evaluate(Ideal with { MalwareScanMode = "Audit" }).Open;

        // And a fourth: the firewall rule is machine state the other inputs leave unknown.
        var withOpenFirewallRule = RecommendationEngine.Evaluate(Ideal with { FirewallRuleCoversPublic = true }).Open;

        // And a fifth, machine state as well: the account of the service.
        var asLocalSystem = RecommendationEngine.Evaluate(Ideal with { ServiceAccount = ServiceAccountKind.LocalSystem }).Open;

        var all = unconfigured.Concat(withAlertsOff).Concat(withScanInAudit).Concat(withOpenFirewallRule)
            .Concat(asLocalSystem).ToList();

        unconfigured.Should().HaveCount(11);
        all.Select(r => r.Id).Distinct().Should().HaveCount(15, "the catalog has fifteen rules");
        all.Should().OnlyContain(r => !string.IsNullOrWhiteSpace(r.TargetPageName));
        all.Should().OnlyContain(r => r.HelpPage.EndsWith(".html"));
        all.Should().OnlyContain(r => File.Exists(HelpSource(r.HelpPage)), "every help link must name a page in docs/help");
        all.Should().OnlyContain(r => !string.IsNullOrWhiteSpace(r.DoneSummary));
        unconfigured.Select(r => r.Id).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Evaluate_EveryRelevantRule_LandsInExactlyOneSection()
    {
        var summary = RecommendationEngine.Evaluate(
            Ideal with { BackupEnabled = false, TelemetryEnabled = false },
            [RecommendationIds.Telemetry]);

        summary.All.Select(r => r.Id).Should().OnlyHaveUniqueItems();
        summary.Open.Should().ContainSingle().Which.Id.Should().Be(RecommendationIds.ConfigBackup);
        summary.Dismissed.Should().ContainSingle().Which.Id.Should().Be(RecommendationIds.Telemetry);
        summary.Done.Should().HaveCount(11);
    }

    // ── Dismissal ────────────────────────────────────────────────────────────

    [Fact]
    public void Evaluate_DismissedId_MovesTheHintOutOfTheOpenList()
    {
        var input = Ideal with { BackupEnabled = false, TelemetryEnabled = false };

        var summary = RecommendationEngine.Evaluate(input, [RecommendationIds.Telemetry]);

        summary.Open.Select(r => r.Id).Should().Equal(RecommendationIds.ConfigBackup);
        summary.Dismissed.Select(r => r.Id).Should().Equal(RecommendationIds.Telemetry);
        summary.Dismissed.Should().OnlyContain(r => r.State == RecommendationState.Dismissed);
    }

    [Fact]
    public void Evaluate_DismissedIdThatIsAlreadySatisfied_StaysInTheHiddenSection()
    {
        // Hiding wins over "done" so the hidden section is exactly the persisted list — that keeps
        // it the one place to review and undo a dismissal.
        var summary = RecommendationEngine.Evaluate(Ideal, [RecommendationIds.Telemetry]);

        summary.Dismissed.Select(r => r.Id).Should().Equal(RecommendationIds.Telemetry);
        summary.Done.Select(r => r.Id).Should().NotContain(RecommendationIds.Telemetry);
    }

    [Fact]
    public void Evaluate_UnknownDismissedId_IsIgnored()
    {
        // A config written by a newer build (or a rule that was removed) must never break evaluation.
        var summary = RecommendationEngine.Evaluate(
            Ideal with { BackupEnabled = false }, ["no-such-rule", ""]);

        summary.Open.Select(r => r.Id).Should().Equal(RecommendationIds.ConfigBackup);
        summary.Dismissed.Should().BeEmpty();
    }

    [Fact]
    public void Evaluate_NullDismissedList_ShowsEverythingAsOpenOrDone()
        => RecommendationEngine.Evaluate(Ideal with { BackupEnabled = false }, null)
            .Open.Should().ContainSingle();

    [Fact]
    public void Evaluate_DismissedIdInDifferentCasing_StillMatches()
        => RecommendationEngine.Evaluate(Ideal with { BackupEnabled = false }, ["CONFIG-BACKUP"])
            .Open.Should().BeEmpty();

    // ── ConfigTool adapter ───────────────────────────────────────────────────

    [Fact]
    public void FromConfigDocument_DefaultDocument_MapsTheOffSwitches()
    {
        // A default ConfigDocument is a brand-new install: no Graph, no listeners, everything off.
        var input = RecommendationInput.FromConfigDocument(new ConfigDocument());

        input.GraphConfigured.Should().BeFalse();
        input.EnabledListenerCount.Should().Be(0);
        input.SenderValidationEnabled.Should().BeFalse();
        input.BackupEnabled.Should().BeFalse();
        input.NdrEnabled.Should().BeFalse();
        input.UpdateCheckEnabled.Should().BeFalse();
        input.TelemetryEnabled.Should().BeFalse();
        input.HasAdminNotificationRecipients.Should().BeFalse();
        input.LogLevel.Should().Be("Information");
    }

    [Fact]
    public void FromConfigDocument_ConfiguredDocument_MatchesTheServiceSideSnapshot()
    {
        var doc = new ConfigDocument();
        doc.GraphApi.TenantId = "tenant";
        doc.GraphApi.ClientId = "client";
        doc.GraphApi.ClientCertificateThumbprint = "AABB";
        // The plain listener takes no credentials, so it is not a credential-exposure problem.
        doc.Servers.Add(new ConfigDocument.ServerEntry { Enabled = true, Name = "SMTP", Port = 25, Mode = "Plain", AuthMode = "None" });
        doc.Servers.Add(new ConfigDocument.ServerEntry { Enabled = true, Name = "Submission", Port = 587, Mode = "StartTls", AuthMode = "Required", RequireTls = true });
        doc.SenderValidation.SvEnabled = true;
        doc.Backup.BackupEnabled = true;
        doc.Ndr.NdrEnabled = true;
        doc.Monitoring.UpdateCheckEnabled = true;
        doc.Monitoring.TelemetryEnabled = true;
        doc.Notification.RecipientAddresses.Add("ops@corp.com");
        doc.MalwareScan.Mode = "Enforce";

        // Provider presence is machine state, not configuration — passed explicitly so the
        // result does not depend on whether the build agent happens to run an antivirus.
        var input = RecommendationInput.FromConfigDocument(doc, amsiProviderPresent: true);

        input.GraphConfigured.Should().BeTrue();
        input.GraphUsesCertificate.Should().BeTrue();
        input.GraphUsesClientSecret.Should().BeFalse();
        input.EnabledListenerCount.Should().Be(2);
        input.HasTlsListener.Should().BeTrue();
        RecommendationEngine.Evaluate(input).Open.Should().BeEmpty();
        DoneIdsFor(input).Should().HaveCount(12);
    }

    [Fact]
    public void FromConfigDocument_DisabledTlsListener_DoesNotCountAsTlsCoverage()
    {
        // A listener that exists but is switched off protects nothing.
        var doc = new ConfigDocument();
        doc.Servers.Add(new ConfigDocument.ServerEntry { Enabled = true, Name = "SMTP", Port = 25, Mode = "Plain", AuthMode = "Optional" });
        doc.Servers.Add(new ConfigDocument.ServerEntry { Enabled = false, Name = "SMTPS", Port = 465, Mode = "Ssl", AuthMode = "Optional" });

        var input = RecommendationInput.FromConfigDocument(doc);

        input.EnabledListenerCount.Should().Be(1);
        input.HasTlsListener.Should().BeFalse();
        input.PlaintextAuthListeners.Should().Equal("SMTP (port 25)");
        IdsFor(input).Should().Contain(RecommendationIds.TlsListener);
    }

    [Theory]
    [InlineData("Optional")]
    [InlineData("Required")]
    public void FromConfigDocument_PlainListenerAcceptingAuth_IsFlagged(string authMode)
    {
        var doc = new ConfigDocument();
        doc.Servers.Add(new ConfigDocument.ServerEntry
            { Enabled = true, Name = "Submission", Port = 587, Mode = "Plain", AuthMode = authMode });

        RecommendationInput.FromConfigDocument(doc).PlaintextAuthListeners
            .Should().Equal("Submission (port 587)");
    }

    [Fact]
    public void FromConfigDocument_PlainListenerWithoutAuth_IsNotFlagged()
    {
        // The default port-25 relay listener takes no credentials — TLS there is a choice, not a
        // credential-exposure problem, so it must not raise the High-severity hint.
        var doc = new ConfigDocument();
        doc.Servers.Add(new ConfigDocument.ServerEntry
            { Enabled = true, Name = "SMTP (Plain)", Port = 25, Mode = "Plain", AuthMode = "None" });

        RecommendationInput.FromConfigDocument(doc).PlaintextAuthListeners.Should().BeEmpty();
    }

    [Fact]
    public void FromConfigDocument_TlsListenerWithAuth_IsNotFlagged()
    {
        var doc = new ConfigDocument();
        doc.Servers.Add(new ConfigDocument.ServerEntry
            { Enabled = true, Name = "Submission", Port = 587, Mode = "StartTls", AuthMode = "Required" });

        RecommendationInput.FromConfigDocument(doc).PlaintextAuthListeners.Should().BeEmpty();
    }

    /// <summary>The Markdown source in docs/help that a help link (".html") is built from.</summary>
    private static string HelpSource(string htmlPage, [System.Runtime.CompilerServices.CallerFilePath] string here = "")
        => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "..", "docs", "help",
            Path.ChangeExtension(htmlPage, ".md")));
}
