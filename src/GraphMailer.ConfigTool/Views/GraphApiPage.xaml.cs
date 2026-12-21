using GraphMailer.ConfigTool.Controls;
﻿using System.Net.Mail;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Services;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Services;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.ConfigTool.Views;

public partial class GraphApiPage : UserControl, ISettingsPage
{
    private readonly Action _markDirty;
    private readonly Action<bool> _setOwnerSuppressDirty;
    private readonly Func<string?>? _subjectPrefix;
    private bool _suppressDirty;

    /// <summary>Prefix from the last loaded config — used when no live callback is wired.</summary>
    private string? _savedSubjectPrefix;

    private const string AppRegistrationName = "GraphMailer.NET";

    /// <param name="subjectPrefix">
    /// Live notification subject prefix from the Notifications page, so the test mail uses the
    /// prefix currently shown there (including unsaved edits) rather than one of its own.
    /// </param>
    /// <param name="senderValidationOn">Whether sender validation is switched on right now (Senders page, unsaved edits included).</param>
    /// <param name="enableSenderValidation">Switches it on there, as if the operator had; saved with everything else.</param>
    public GraphApiPage(Action markDirty, Action<bool> setOwnerSuppressDirty, Func<string?>? subjectPrefix = null,
                        Func<bool>? senderValidationOn = null, Action? enableSenderValidation = null,
                        Func<bool>? acceptMailboxlessSendersOn = null)
    {
        _acceptMailboxlessSendersOn = acceptMailboxlessSendersOn;
        _senderValidationOn = senderValidationOn;
        _enableSenderValidation = enableSenderValidation;
        _markDirty = markDirty;
        _setOwnerSuppressDirty = setOwnerSuppressDirty;
        _subjectPrefix = subjectPrefix;
        InitializeComponent();
        SmtpPage.LoadClientAuthCertificates(ManualCertList);
    }

    private readonly Func<bool>? _senderValidationOn;
    private readonly Action? _enableSenderValidation;
    private readonly Func<bool>? _acceptMailboxlessSendersOn;

    private Action? _openRecommendations;

    /// <summary>Badges the card that owns each open recommendation targeting this page; the badge
    /// links to the Recommendations page via <paramref name="openRecommendations"/>.</summary>
    internal void ApplyRecommendations(IReadOnlyList<Recommendation> open, Action openRecommendations)
    {
        _openRecommendations = openRecommendations;
        RecommendationBadgeStyle.ApplyLabel(GraphCertRecBadge, GraphCertRecBadgeText,
            [.. open.Where(r => r.Id == RecommendationIds.GraphClientCertificate)]);
    }

    private void RecommendationBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => _openRecommendations?.Invoke();

    internal void LoadFrom(ConfigDocument doc)
    {
        _savedSubjectPrefix = doc.Notification.SubjectPrefix;
        var g = doc.GraphApi;
        TenantId.Text = g.TenantId ?? string.Empty;
        ClientId.Text = g.ClientId ?? string.Empty;
        MailAccessScoped.IsChecked = g.MailAccessScopedInExchange;

        bool useCert = !string.IsNullOrWhiteSpace(g.ClientCertificateThumbprint)
                    || !string.IsNullOrWhiteSpace(g.ClientCertificateSubjectName);
        UseCertificate = useCert;

        // Secret panel
        ClientSecretBox.Password = g.ClientSecret ?? string.Empty;

        // Certificate panel: select by thumbprint
        ManualCertList.SelectedItem = null;
        if (!string.IsNullOrWhiteSpace(g.ClientCertificateThumbprint))
        {
            foreach (var item in ManualCertList.Items.OfType<CertItem>())
            {
                if (string.Equals(item.Thumbprint, g.ClientCertificateThumbprint, StringComparison.OrdinalIgnoreCase))
                { ManualCertList.SelectedItem = item; break; }
            }
        }

        // Show the setup-info panel when the config already contains auto-setup values
        bool hasAutoConfig = !string.IsNullOrWhiteSpace(g.TenantId)
                          && !string.IsNullOrWhiteSpace(g.ClientId)
                          && !string.IsNullOrWhiteSpace(g.ClientCertificateThumbprint);
        if (hasAutoConfig)
        {
            InfoAppName.Text = AppRegistrationName;
            InfoTenantId.Text = g.TenantId;
            InfoClientId.Text = g.ClientId;
            InfoCertSubject.Text = g.ClientCertificateSubjectName ?? string.Empty;
            InfoThumbprint.Text = FormatThumbprint(g.ClientCertificateThumbprint);

            using var certStore = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            certStore.Open(OpenFlags.ReadOnly);
            var match = certStore.Certificates
                .Find(X509FindType.FindByThumbprint, g.ClientCertificateThumbprint!, false)
                .OfType<X509Certificate2>().FirstOrDefault();
            if (match is not null)
            {
                var days = (int)(match.NotAfter.Date - DateTime.UtcNow.Date).TotalDays;
                InfoValidUntil.Text = $"{match.NotAfter:yyyy-MM-dd}  (in {days} days)";
            }
            else
            {
                InfoValidUntil.Text = "(certificate not in the computer store)";
            }

            SetupInfoPanel.Visibility = Visibility.Visible;
        }
        else
        {
            SetupInfoPanel.Visibility = Visibility.Collapsed;
        }

        _senderValidation = doc.SenderValidation;
        StartPermissionCheck(g, doc.SenderValidation);

        // Flag the secret field when its ENC[...] value could not be decrypted on load.
        SetSecretUndecryptable(
            DecryptionFailureMap.HasGraphApiFailure(doc.DecryptionFailures));
    }

    // ── Registration / permission state ───────────────────────────────────────

    /// <summary>Cancels a check still in flight when a newer one starts or the window closes —
    /// otherwise a slow token request could overwrite the result of a later, faster one.</summary>
    private CancellationTokenSource? _permissionCheckCts;

    /// <summary>Sender-validation flags from the last loaded config — they decide which
    /// permissions are required, and the page needs them again after a wizard run.</summary>
    private ConfigDocument.SenderValidationSection _senderValidation = new();

    /// <summary>
    /// Verifies in the background that the app registration really grants every permission the
    /// current configuration needs, and reports the outcome in the state box. Fire-and-forget:
    /// the page stays usable while the token request runs.
    /// </summary>
    private void StartPermissionCheck(
        ConfigDocument.GraphApiSection graph,
        ConfigDocument.SenderValidationSection senderValidation)
    {
        _permissionCheckCts?.Cancel();
        _permissionCheckCts?.Dispose();
        _permissionCheckCts = null;

        bool configured = !string.IsNullOrWhiteSpace(graph.TenantId)
                       && !string.IsNullOrWhiteSpace(graph.ClientId)
                       && (!string.IsNullOrWhiteSpace(graph.ClientSecret)
                        || !string.IsNullOrWhiteSpace(graph.ClientCertificateThumbprint));

        if (!configured)
        {
            RegistrationStateBar.IsOpen = false;
            return;
        }

        ShowRegistrationState(
            Severity.Informational, "The Entra ID app registration is active.",
            "Checking the granted Graph permissions…");

        // The service reads these two flags to decide which permissions it needs, so the check
        // has to use the saved values — not whatever an unsaved edit on the Sender Validation
        // page currently shows.
        var options = new SenderValidationOptions
        {
            Enabled = senderValidation.SvEnabled,
            AcceptMailboxlessSenders = senderValidation.SvAcceptMailboxless,
        };

        var cts = new CancellationTokenSource();
        _permissionCheckCts = cts;

        _ = RunPermissionCheckAsync(graph, options, cts);
    }

    private async Task RunPermissionCheckAsync(
        ConfigDocument.GraphApiSection graph,
        SenderValidationOptions senderValidation,
        CancellationTokenSource cts)
    {
        try
        {
            var result = await GraphPermissionCheckService.CheckAsync(
                graph.TenantId, graph.ClientId, graph.ClientSecret,
                graph.ClientCertificateThumbprint, senderValidation, cts.Token,
                graph.MailAccessScopedInExchange);

            if (cts.IsCancellationRequested) return;
            ApplyPermissionResult(result);
        }
        catch (OperationCanceledException)
        {
            // superseded by a newer check — the newer one owns the box
        }
        finally
        {
            if (ReferenceEquals(_permissionCheckCts, cts))
            {
                _permissionCheckCts = null;
                cts.Dispose();
            }
        }
    }

    private void ApplyPermissionResult(GraphPermissionCheckResult result)
    {
        switch (result.State)
        {
            case GraphPermissionState.Complete:
                ShowRegistrationState(
                    Severity.Success, "The Entra ID app registration is active.",
                    "All Graph permissions this configuration needs are granted.");
                break;

            case GraphPermissionState.Incomplete:
                // Named individually, and with the reason each is needed: the operator has to
                // recognise them in the Entra portal, and "some permissions are missing" would
                // leave them exactly as stuck as the notification mail alone did.
                ShowRegistrationState(
                    Severity.Warning, "Graph permissions are missing from the app registration.",
                    $"Not granted: {GraphPermissions.DetailList(result.Missing)}. "
                    + "Select Sign in and set up above. It keeps the registration and the certificate "
                    + "and only adds what is missing. Granting them in the Entra portal works too. "
                    + "Both need admin consent.");
                break;

            default:
                ShowRegistrationState(
                    Severity.Informational, "The Entra ID app registration is active.",
                    $"The granted Graph permissions could not be checked: {result.Reason}");
                break;
        }
    }

    private void ShowRegistrationState(Severity severity, string headline, string? detail)
    {
        RegistrationStateBar.Severity = severity;
        RegistrationStateBar.Title = headline;
        RegistrationStateBar.Message = detail ?? string.Empty;
        RegistrationStateBar.IsOpen = true;
    }

    private void SetSecretUndecryptable(bool on)
        => SecretWarning.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>True while the client secret is flagged as undecryptable.</summary>
    internal bool HasUndecryptableSecret => SecretWarning.Visibility == Visibility.Visible;

    /// <summary>Clears the undecryptable marker (e.g. after a save re-encrypts secrets).</summary>
    internal void ClearUndecryptableMarker() => SetSecretUndecryptable(false);

    internal void CollectTo(ConfigDocument doc)
    {
        var g = doc.GraphApi;
        g.TenantId = NullIfEmpty(TenantId.Text);
        g.ClientId = NullIfEmpty(ClientId.Text);
        g.MailAccessScopedInExchange = MailAccessScoped.IsChecked == true;

        if (!UseCertificate)
        {
            g.ClientSecret = NullIfEmpty(ClientSecretBox.Password);
            g.ClientCertificateThumbprint = null;
            g.ClientCertificateSubjectName = null;
            g.ClientCertificateIssuer = null;
        }
        else
        {
            g.ClientSecret = null;
            if (ManualCertList.SelectedItem is CertItem cert)
            {
                g.ClientCertificateThumbprint = cert.Thumbprint;
                g.ClientCertificateSubjectName = cert.Subject;
                g.ClientCertificateIssuer = cert.Issuer;
            }
        }
    }

    private static string? NullIfEmpty(string? v)
        => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    // ── Automatic setup ───────────────────────────────────────────────────────

    private void RunSetup_Click(object sender, RoutedEventArgs e)
    {
        // Asked first: the answer decides which permissions the setup grants.
        OfferSenderValidation();
        var roles = GraphPermissions.Required(new SenderValidationOptions
        {
            Enabled = _senderValidationOn?.Invoke() == true,
            AcceptMailboxlessSenders = _acceptMailboxlessSendersOn?.Invoke() == true,
        });

        var dlg = new EntraSetupProgressWindow(AppRegistrationName, roles)
        {
            Owner = Window.GetWindow(this),
        };

        // Suppress dirty-marking on ALL pages for the entire dialog lifecycle.
        // When the dialog closes WPF fires focus-restore events (SelectionChanged,
        // TextChanged, Checked, …) on the owner window's controls — including
        // controls on other pages. These all flow through MainWindow.MarkDirty()
        // which respects MainWindow._suppressDirty, so we toggle that flag here.
        // BeginInvoke at ContextIdle (priority 3) releases the flag only after
        // all higher-priority queued events (Input=5, Render=7, Normal=9 …)
        // have already been dispatched while the flag was still true.
        _suppressDirty = true;
        _setOwnerSuppressDirty(true);
        dlg.ShowDialog();
        var capturedResult = dlg.SetupResult;
        Dispatcher.BeginInvoke(() =>
        {
            _suppressDirty = false;
            _setOwnerSuppressDirty(false);
            if (capturedResult is not null)
            {
                ApplySetupResult(capturedResult);
            }
        }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void MailboxScope_Click(object sender, RoutedEventArgs e)
    {
        var clientId = ClientId.Text.Trim();
        if (clientId.Length == 0)
        {
            AppMessage.Show("Set up the app registration first: the script needs its client ID.",
                "Limit the app to the sending mailboxes", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        new MailboxScopeScriptDialog(clientId, BuildInfo.FileVersion) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void MailAccessScoped_Changed(object sender, RoutedEventArgs e)
    {
        if (!_suppressDirty) _markDirty();
    }

    /// <summary>
    /// Sender validation needs Graph, so a new installation cannot start with it. The setup is
    /// the first moment at which it can be switched on, and the answer decides whether the app
    /// is given the right to read the tenant's directory at all.
    /// </summary>
    private void OfferSenderValidation()
    {
        if (_enableSenderValidation is null || _senderValidationOn?.Invoke() != false)
            return;

        var answer = AppMessage.Show(
            "With sender validation, mail is accepted only from sender addresses that exist in your " +
            "Microsoft 365 tenant. Every other sender is rejected with 550. A device that sends from " +
            "an address without a mailbox, group or alias then no longer gets mail through.\n\n" +
            "The setup then also lets the app read the users and domains of the tenant. It takes " +
            "effect when you save, and you can change it any time on the Sender validation page.",
            "Turn on sender validation?", MessageBoxButton.YesNo, MessageBoxImage.Question,
            labels: new MessageLabels("Turn on", "Not now"));
        if (answer == MessageBoxResult.Yes)
            _enableSenderValidation();
    }

    private void ApplySetupResult(EntraSetupService.Result result)
    {
        bool changed =
            !string.Equals(TenantId.Text.Trim(), result.TenantId, StringComparison.Ordinal) ||
            !string.Equals(ClientId.Text.Trim(), result.ClientId, StringComparison.Ordinal) ||
            !UseCertificate ||
            ManualCertList.SelectedItem is not CertItem sel ||
            !string.Equals(sel.Thumbprint, result.CertThumbprint, StringComparison.OrdinalIgnoreCase);

        // Only write to input controls when something actually changed.
        // Writing values (even identical ones) can trigger TextChanged / SelectionChanged
        // events that arrive after _suppressDirty is restored and would set the dirty flag
        // incorrectly.
        if (changed)
        {
            _suppressDirty = true;
            try
            {
                TenantId.Text = result.TenantId;
                ClientId.Text = result.ClientId;
                UseCertificate = true;

                SmtpPage.LoadClientAuthCertificates(ManualCertList);
                foreach (var item in ManualCertList.Items.OfType<CertItem>())
                {
                    if (string.Equals(item.Thumbprint, result.CertThumbprint, StringComparison.OrdinalIgnoreCase))
                    { ManualCertList.SelectedItem = item; break; }
                }
            }
            finally
            {
                _suppressDirty = false;
            }
            _markDirty();
        }

        // Always refresh the display panel — display-only TextBlocks, no change events.
        ShowSetupInfo(AppRegistrationName, result.TenantId, result.ClientId,
                      result.CertSubject, result.CertThumbprint, result.CertNotAfter);

        // The wizard just granted whatever was missing — re-check so the box turns green now
        // instead of after the next config reload.
        StartPermissionCheck(
            new ConfigDocument.GraphApiSection
            {
                TenantId = result.TenantId,
                ClientId = result.ClientId,
                ClientCertificateThumbprint = result.CertThumbprint,
            },
            _senderValidation);
    }

    // ── Test email ────────────────────────────────────────────────────────────

    private void TestField_Changed(object sender, TextChangedEventArgs e)
    {
        if (TestSendButton is null) return; // before InitializeComponent

        bool fromValid = IsValidEmail(TestFrom.Text);
        bool toValid = IsValidEmail(TestTo.Text);

        TestFromHint.Visibility = !string.IsNullOrWhiteSpace(TestFrom.Text) && !fromValid
            ? Visibility.Visible : Visibility.Collapsed;
        TestToHint.Visibility = !string.IsNullOrWhiteSpace(TestTo.Text) && !toValid
            ? Visibility.Visible : Visibility.Collapsed;

        TestSendButton.IsEnabled = fromValid && toValid;
    }

    private static bool IsValidEmail(string? text)
        => !string.IsNullOrWhiteSpace(text) && MailAddress.TryCreate(text.Trim(), out _);

    private async void TestSend_Click(object sender, RoutedEventArgs e)
    {
        var tenantId = NullIfEmpty(TenantId.Text);
        var clientId = NullIfEmpty(ClientId.Text);
        var from = NullIfEmpty(TestFrom.Text);
        var to = NullIfEmpty(TestTo.Text);

        if (tenantId is null || clientId is null)
        {
            ShowTestWarn("Enter the tenant ID and the client ID under Manual configuration first.");
            return;
        }

        string? clientSecret = null;
        string? certThumbprint = null;

        if (UseCertificate)
        {
            certThumbprint = ManualCertList.SelectedItem is CertItem c ? c.Thumbprint : null;
            if (certThumbprint is null)
            {
                ShowTestWarn("Select a certificate under Manual configuration first.");
                return;
            }
        }
        else
        {
            clientSecret = NullIfEmpty(ClientSecretBox.Password);
            if (clientSecret is null)
            {
                ShowTestWarn("Enter a client secret under Manual configuration first.");
                return;
            }
        }

        TestSendButton.IsEnabled = false;
        HideTestBoxes();
        ShowTestInfo("Signing in to Microsoft Entra ID…");

        try
        {
            await GraphApiTestService.SendAsync(
                tenantId, clientId, clientSecret, certThumbprint,
                from!, to!,
                _subjectPrefix?.Invoke() ?? _savedSubjectPrefix,
                System.Threading.CancellationToken.None);

            ShowTestOk($"Test email sent to {to}.");
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("GraphApiPage", ex, "Graph API test send failed");
            ShowTestWarn($"The test email could not be sent: {ex.Message}");
        }
        finally
        {
            TestSendButton.IsEnabled = IsValidEmail(TestFrom.Text) && IsValidEmail(TestTo.Text);
        }
    }

    private void HideTestBoxes() => TestResultBar.IsOpen = false;

    private void ShowTestResult(Severity severity, string msg)
    {
        TestResultBar.Severity = severity;
        TestResultBar.Message = msg;
        TestResultBar.IsOpen = true;
    }

    private void ShowTestInfo(string msg) => ShowTestResult(Severity.Informational, msg);
    private void ShowTestOk(string msg) => ShowTestResult(Severity.Success, msg);
    private void ShowTestWarn(string msg) => ShowTestResult(Severity.Warning, msg);

    // ── UI helpers ────────────────────────────────────────────────────────────

    private static string FormatThumbprint(string? thumb) =>
        thumb?.Length == 40
            ? $"{thumb[..8]} {thumb[8..16]} {thumb[16..24]} {thumb[24..32]} {thumb[32..]}"
            : thumb ?? string.Empty;

    private void ShowSetupInfo(string appName, string tenantId, string clientId,
                               string certSubject, string thumbprint, DateTime validUntil)
    {
        InfoAppName.Text = appName;
        InfoTenantId.Text = tenantId;
        InfoClientId.Text = clientId;
        InfoCertSubject.Text = certSubject;
        InfoThumbprint.Text = FormatThumbprint(thumbprint);

        var days = (int)(validUntil.Date - DateTime.UtcNow.Date).TotalDays;
        InfoValidUntil.Text = $"{validUntil:yyyy-MM-dd}  (in {days} days)";

        SetupInfoPanel.Visibility = Visibility.Visible;
    }

    // ── Manual configuration ──────────────────────────────────────────────────

    private void ManualCertList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SelectedThumbprintText.Text = ManualCertList.SelectedItem is CertItem c
            ? $"Thumbprint: {c.Thumbprint}"
            : string.Empty;
        if (!_suppressDirty) _markDirty();
    }

    private void RefreshManualCerts_Click(object sender, RoutedEventArgs e)
        => SmtpPage.LoadClientAuthCertificates(ManualCertList);

    private void AnyField_Changed(object sender, TextChangedEventArgs e)
    { if (!_suppressDirty) _markDirty(); }

    /// <summary>Sign-in method chosen in Manual configuration: certificate (true) or client secret.</summary>
    private bool UseCertificate
    {
        get => AuthMethodBox.SelectedIndex == 1;
        set => AuthMethodBox.SelectedIndex = value ? 1 : 0;
    }

    private void AuthMethod_Changed(object sender, RoutedEventArgs e)
    {
        if (SecretPanel is null) return; // called before InitializeComponent
        bool useSecret = !UseCertificate;
        SecretPanel.Visibility = useSecret ? Visibility.Visible : Visibility.Collapsed;
        CertPanel.Visibility = useSecret ? Visibility.Collapsed : Visibility.Visible;
        if (!_suppressDirty) _markDirty();
    }

    private void ClientSecret_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressDirty) return;   // programmatic load, not a user edit
        // The user typed a new secret → it is no longer the undecryptable one.
        // Clear before _markDirty so the owner's badge refresh sees the cleared state.
        if (ClientSecretBox.Password.Length > 0) SetSecretUndecryptable(false);
        _markDirty();
    }

    // ── ISettingsPage ─────────────────────────────────────────────────────

    void ISettingsPage.LoadFrom(ConfigDocument doc) => LoadFrom(doc);
    void ISettingsPage.CollectTo(ConfigDocument doc) => CollectTo(doc);
}
