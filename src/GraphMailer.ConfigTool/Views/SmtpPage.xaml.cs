using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Infrastructure.Certificates;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Infrastructure.Security;
using GraphMailer.Service.Services.Advisor;

namespace GraphMailer.ConfigTool.Views;

/// <summary>The Servers &amp; TLS sub-pages in the navigation.</summary>
internal enum SmtpSection { Listeners, Certificate }

public partial class SmtpPage : UserControl, ISettingsPage
{
    private readonly Action _markDirty;
    private readonly ObservableCollection<ListenerRow> _listeners = [];

    /// <summary>
    /// Ports of the enabled listeners, for pages that need to offer a real listener rather than a
    /// typed number — currently the rule tester. Read live from the grid, so a port added here is
    /// selectable there without saving in between.
    /// </summary>
    internal IReadOnlyList<int> ConfiguredListenerPorts =>
        [.. _listeners.Where(r => r.Enabled && r.Port > 0)
                      .Select(r => r.Port)
                      .Distinct()
                      .OrderBy(p => p)];

    public SmtpPage(Action markDirty)
    {
        _markDirty = markDirty;
        InitializeComponent();
        ListenersGrid.ItemsSource = _listeners;
        LoadServerCertificates();
    }

    /// <summary>Shows one sub-page (the sidebar entry under Servers &amp; TLS).</summary>
    internal SmtpPage Show(SmtpSection section)
    {
        SectionListeners.Visibility = section == SmtpSection.Listeners ? Visibility.Visible : Visibility.Collapsed;
        SectionCertificate.Visibility = section == SmtpSection.Certificate ? Visibility.Visible : Visibility.Collapsed;
        Scroller.ScrollToTop();
        return this;
    }

    private void LoadServerCertificates()
    {
        LoadCertificates(TlsCertList);
        TlsCertEmpty.Visibility = TlsCertList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private Action? _openRecommendations;

    /// <summary>Badges the card that owns each open recommendation targeting this page; the badge
    /// links to the Recommendations page via <paramref name="openRecommendations"/>.</summary>
    internal void ApplyRecommendations(IReadOnlyList<Recommendation> open, Action openRecommendations)
    {
        _openRecommendations = openRecommendations;
        RecommendationBadgeStyle.ApplyLabel(TlsListenerRecBadge, TlsListenerRecBadgeText,
            [.. open.Where(r => r.Id is RecommendationIds.TlsListener or RecommendationIds.StartTlsRequired)]);
        RecommendationBadgeStyle.ApplyLabel(FirewallRecBadge, FirewallRecBadgeText,
            [.. open.Where(r => r.Id == RecommendationIds.FirewallPublicProfile)]);
    }

    /// <summary>
    /// The installer's firewall rule as last read; null when there is none. The main window
    /// feeds it to the recommendations, so the badge and this card always agree.
    /// </summary>
    internal FirewallRuleState? FirewallRule { get; private set; }

    /// <summary>Raised after the rule was changed here, so the recommendations are evaluated again.</summary>
    internal event Action? FirewallRuleChanged;

    /// <summary>
    /// Reads the rule off the UI thread (Windows Firewall lists every rule of the machine) and
    /// shows it. Called once at start.
    /// </summary>
    internal async void LoadFirewallRule()
    {
        try
        {
            ShowFirewallRule(await Task.Run(InstallerFirewallRule.Read));
            FirewallRuleChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("SmtpPage", ex, "Reading the firewall rule failed");
        }
    }

    private void ShowFirewallRule(FirewallRuleState? rule)
    {
        FirewallRule = rule;
        FirewallSection.Visibility = rule is null ? Visibility.Collapsed : Visibility.Visible;
        if (rule is null) return;

        FirewallRuleText.Text = FirewallRuleText_For(rule);
        FirewallRestrictButton.Visibility = rule.CoversPublic ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>The card's description for a rule state.</summary>
    internal static string FirewallRuleText_For(FirewallRuleState rule)
    {
        const string name = "“" + InstallerFirewallRule.RuleName + "”";
        if (!rule.Enabled)
            return $"The rule {name} is switched off. Listeners are reachable only where another rule allows it.";
        return rule.CoversPublic
            ? $"The rule {name} lets connections to every listener in on these networks: {rule.Describe()}. "
              + "Public covers networks Windows does not know."
            : $"The rule {name} lets connections to every listener in on these networks: {rule.Describe()}.";
    }

    private async void FirewallRestrict_Click(object sender, RoutedEventArgs e)
    {
        var answer = AppMessage.Show(
            "The rule will apply to domain and private networks only.\n\n" +
            "If Windows classifies this server's network as public, devices can no longer reach the listeners " +
            "afterwards. Check with Get-NetConnectionProfile in PowerShell which profile is active.\n\n" +
            "The change takes effect immediately and is kept by later updates.",
            "Limit the firewall rule?", MessageBoxButton.OKCancel, MessageBoxImage.Warning,
            labels: new MessageLabels("Limit rule"));
        if (answer != MessageBoxResult.OK) return;

        try
        {
            // Off the UI thread: Windows walks every firewall rule of the machine, about a second.
            FirewallRestrictButton.IsEnabled = false;
            ShowFirewallRule(await Task.Run(InstallerFirewallRule.RestrictToDomainAndPrivate));
            FirewallRuleChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("SmtpPage", ex, "Limiting the firewall rule failed");
            AppMessage.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            FirewallRestrictButton.IsEnabled = true;
        }
    }

    private void RecommendationBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => _openRecommendations?.Invoke();

    internal void LoadFrom(ConfigDocument doc)
    {
        _listeners.Clear();
        // When the user config has no listeners, fall back to the SAME shared defaults the
        // service seeds on a fresh install (DefaultConfiguration), so the tool shows exactly what
        // the service runs instead of carrying its own divergent hard-coded defaults.
        var servers = doc.Servers.Count > 0 ? doc.Servers : DefaultConfiguration.Servers();
        foreach (var s in servers)
            _listeners.Add(new ListenerRow
            {
                Enabled = s.Enabled,
                Description = s.Name,
                Port = s.Port,
                TlsMode = ModeToTlsDisplay(s.Mode, s.RequireTls),
                AuthMode = s.AuthMode,
            });

        MaxSizeMb.Text = (doc.Smtp.MaxSizeBytes / 1_048_576).ToString();
        MaxRecipients.Text = doc.Smtp.MaxRecipients.ToString();
        IdleTimeoutSeconds.Text = doc.Smtp.IdleTimeoutSeconds.ToString();
        SessionTimeoutSeconds.Text = doc.Smtp.SessionTimeoutSeconds.ToString();
        MaxConnections.Text = doc.Smtp.MaxConnections.ToString();
        MaxConnectionsPerIp.Text = doc.Smtp.MaxConnectionsPerIp.ToString();
        SmtpBanner.Text = string.IsNullOrWhiteSpace(doc.Smtp.Banner) ? "GraphMailer" : doc.Smtp.Banner;

        // Re-select saved TLS certificate by CN
        TlsCertList.SelectedItem = null;
        if (!string.IsNullOrWhiteSpace(doc.Certificate.SubjectName))
        {
            foreach (var item in TlsCertList.Items.OfType<CertItem>())
            {
                if (string.Equals(item.Subject, doc.Certificate.SubjectName, StringComparison.OrdinalIgnoreCase))
                { TlsCertList.SelectedItem = item; break; }
            }
        }

        TlsFailClosed.IsChecked = doc.Certificate.FailClosed;
    }

    internal void CollectTo(ConfigDocument doc)
    {
        doc.Servers = _listeners
            .Select(r => new ConfigDocument.ServerEntry
            {
                Enabled = r.Enabled,
                Name = r.Description,
                Port = r.Port,
                Mode = TlsDisplayToMode(r.TlsMode),
                RequireTls = r.TlsMode == StartTlsRequiredDisplay,
                AuthMode = r.AuthMode,
            }).ToList();

        // A size of 0 would fail SmtpOptionsValidator and keep the listeners down, so the
        // field is bounded at 1 MB — there is no "unlimited" setting.
        doc.Smtp.MaxSizeBytes = long.TryParse(MaxSizeMb.Text, out var mb) && mb >= 1
            ? mb * 1_048_576
            : 26_214_400;
        doc.Smtp.MaxRecipients = int.TryParse(MaxRecipients.Text, out var rcpt) && rcpt is >= 1 and <= 1000
            ? rcpt
            : 500;
        (doc.Smtp.IdleTimeoutSeconds, doc.Smtp.SessionTimeoutSeconds) =
            SmtpTimeoutInput.Parse(IdleTimeoutSeconds.Text, SessionTimeoutSeconds.Text);
        (doc.Smtp.MaxConnections, doc.Smtp.MaxConnectionsPerIp) =
            SmtpConnectionLimitInput.Parse(MaxConnections.Text, MaxConnectionsPerIp.Text);
        doc.Smtp.Banner = string.IsNullOrWhiteSpace(SmtpBanner.Text) ? "GraphMailer" : SmtpBanner.Text.Trim();

        if (TlsCertList.SelectedItem is CertItem cert)
        {
            doc.Certificate.SubjectName = cert.Subject;
            doc.Certificate.Issuer = cert.Issuer;
        }
        else
        {
            doc.Certificate.SubjectName = null;
            doc.Certificate.Issuer = null;
        }

        doc.Certificate.FailClosed = TlsFailClosed.IsChecked == true;
    }

    private const string StartTlsRequiredDisplay = "STARTTLS (required)";

    /// <summary>
    /// "Required" is the listener's own <c>RequireTls</c> setting. Up to 1.7 it was derived from
    /// the sign-in mode and nothing enforced it; choosing it in the dialog was not even saved.
    /// </summary>
    private static string ModeToTlsDisplay(string mode, bool requireTls)
        => mode.Equals("StartTls", StringComparison.OrdinalIgnoreCase)
               ? (requireTls ? StartTlsRequiredDisplay : "STARTTLS (optional)")
        : mode.Equals("Tls", StringComparison.OrdinalIgnoreCase)
               ? "Implicit TLS"
        : "None";

    private static string TlsDisplayToMode(string display) => display switch
    {
        "STARTTLS (optional)" => "StartTls",
        "STARTTLS (required)" => "StartTls",
        "Implicit TLS" => "Tls",
        _ => "Plain",
    };

    private void AddListener_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new ListenerDialog(
            validatePort: p => _listeners.Any(r => r.Port == p) ? $"Port {p} is already used by another listener." : null)
        { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            _listeners.Add(new ListenerRow
            {
                Enabled = dlg.ResultEnabled,
                Description = dlg.ResultDescription,
                Port = dlg.ResultPort,
                TlsMode = dlg.ResultTlsMode,
                AuthMode = dlg.ResultAuthMode
            });
            _markDirty();
        }
    }

    private void EditListener_Click(object sender, RoutedEventArgs e)
    {
        if (ListSelection.Single<ListenerRow>(sender, ListenersGrid) is not { } row) return;
        var dlg = new ListenerDialog(
            existing: row,
            validatePort: p => _listeners.Any(r => r != row && r.Port == p) ? $"Port {p} is already used by another listener." : null)
        { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            row.Enabled = dlg.ResultEnabled; row.Description = dlg.ResultDescription;
            row.Port = dlg.ResultPort; row.TlsMode = dlg.ResultTlsMode; row.AuthMode = dlg.ResultAuthMode;
            _markDirty();
        }
    }

    private void RemoveListener_Click(object sender, RoutedEventArgs e)
    {
        var targets = ListSelection.Targets<ListenerRow>(sender, ListenersGrid);
        if (targets.Count == 0) return;
        foreach (var row in targets) _listeners.Remove(row);
        _markDirty();
    }

    private void EnableListeners_Click(object sender, RoutedEventArgs e) => SetListenersEnabled(sender, true);

    private void DisableListeners_Click(object sender, RoutedEventArgs e) => SetListenersEnabled(sender, false);

    /// <summary>Enable / Disable in the command bar: every selected listener at once.</summary>
    private void SetListenersEnabled(object sender, bool enabled)
    {
        var changed = false;
        foreach (var row in ListSelection.Targets<ListenerRow>(sender, ListenersGrid))
        {
            changed |= row.Enabled != enabled;
            row.Enabled = enabled;
        }
        if (changed) _markDirty();
    }

    private void ListenersGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Only a click on a row: not on the header, the scroll bar or the empty area below.
        if (e.OriginalSource is DependencyObject source && VisualTreeWalk.Ancestor<DataGridRow>(source) is { } row)
            EditListener_Click(row, e);
    }

    private void ListenerEnabled_Changed(object sender, RoutedEventArgs e) => _markDirty();

    private void TlsFailClosed_Changed(object sender, RoutedEventArgs e) => _markDirty();

    private void TlsCertList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TlsCertList.SelectedItem is CertItem) _markDirty();
    }

    private void RefreshTlsCerts_Click(object sender, RoutedEventArgs e)
        => LoadServerCertificates();

    private async void CreateSmtpCert_Click(object sender, RoutedEventArgs e)
    {
        var btn = (Controls.AppBarButton)sender;
        btn.IsEnabled = false;
        btn.Label = "Creating\u2026";
        try
        {
            var subject = await Task.Run(SelfSignedSmtpCertificate.CreateAndInstall);

            LoadServerCertificates();
            foreach (var item in TlsCertList.Items.OfType<CertItem>())
            {
                if (string.Equals(item.Subject, subject, StringComparison.OrdinalIgnoreCase))
                { TlsCertList.SelectedItem = item; break; }
            }

            var msg = $"The certificate {subject} is now in the computer store, and the applications on this server trust it.\n\n" +
                      "As LocalSystem the GraphMailer service can use it right away. " +
                      "Under another account, give that account read access to the private key: in certlm.msc, " +
                      "right-click the certificate, then All Tasks and Manage Private Keys.";

            AppMessage.Show(msg, "Certificate created", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("SmtpPage", ex, "Self-signed certificate creation failed");
            AppMessage.Show(ex.Message, "The certificate could not be created", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            btn.IsEnabled = true;
            btn.Label = "Create self-signed";
        }
    }

    private void AnyField_Changed(object sender, TextChangedEventArgs e)
        => _markDirty();

    internal static void LoadCertificates(ListBox listBox)
        => LoadCertificatesByEku(listBox, "1.3.6.1.5.5.7.3.1"); // Server Authentication

    internal static void LoadClientAuthCertificates(ListBox listBox)
        => LoadCertificatesByEku(listBox, "1.3.6.1.5.5.7.3.2"); // Client Authentication

    private static void LoadCertificatesByEku(ListBox listBox, string ekuOid)
    {
        var items = new List<CertItem>();
        try
        {
            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly);
            foreach (var cert in store.Certificates)
            {
                // Must have a private key – without it SslStream cannot perform the TLS handshake
                if (!cert.HasPrivateKey) continue;

                var eku = cert.Extensions.OfType<X509EnhancedKeyUsageExtension>().FirstOrDefault();
                bool matches = eku?.EnhancedKeyUsages
                    .Cast<Oid>()
                    .Any(o => o.Value == ekuOid) ?? false;
                if (!matches) continue;

                // Verify the private key is actually accessible from the current process.
                // A certificate with an inaccessible key will cause 0x80090327 at runtime.
                if (!IsPrivateKeyAccessible(cert)) continue;

                items.Add(new CertItem(cert));
            }
        }
        catch { /* insufficient permissions — show empty list */ }

        listBox.ItemsSource = items.OrderByDescending(c => c.NotAfter).ToList();
    }

    /// <summary>
    /// Returns true when the certificate's private key can be opened from the current process.
    /// Certificates in LocalMachine\My may have ACLs that deny access to non-SYSTEM accounts.
    /// </summary>
    private static bool IsPrivateKeyAccessible(X509Certificate2 cert)
    {
        try
        {
            // Try the most common key types; success means the key store ACL allows access
            using var rsa = cert.GetRSAPrivateKey();
            if (rsa != null) { rsa.ExportParameters(false); return true; }

            using var ecdsa = cert.GetECDsaPrivateKey();
            if (ecdsa != null) { ecdsa.ExportParameters(false); return true; }

            return false; // No recognisable key type
        }
        catch (CryptographicException)
        {
            return false; // Key exists but access is denied
        }
    }

    // ── ISettingsPage ─────────────────────────────────────────────────────

    void ISettingsPage.LoadFrom(ConfigDocument doc) => LoadFrom(doc);
    void ISettingsPage.CollectTo(ConfigDocument doc) => CollectTo(doc);
}

// ── Data models ──────────────────────────────────────────────────────────────

public class ListenerRow : INotifyPropertyChanged
{
    private bool _enabled;
    private string _description = "";
    private int _port;
    private string _tlsMode = "None";
    private string _authMode = "None";

    public bool Enabled { get => _enabled; set { _enabled = value; OnPropChanged(); } }
    public string Description { get => _description; set { _description = value; OnPropChanged(); } }
    public int Port { get => _port; set { _port = value; OnPropChanged(); } }
    public string TlsMode
    {
        get => _tlsMode;
        set { _tlsMode = value; OnPropChanged(); OnPropChanged(nameof(EncryptionText)); OnPropChanged(nameof(EncryptionSeverity)); }
    }
    public string AuthMode { get => _authMode; set { _authMode = value; OnPropChanged(); OnPropChanged(nameof(SignInText)); } }

    /// <summary>Encryption pill: only "No encryption" is a deviation (Caution).</summary>
    public string EncryptionText => _tlsMode == "None" ? "No encryption" : _tlsMode;
    public Controls.Severity EncryptionSeverity => _tlsMode == "None" ? Controls.Severity.Warning : Controls.Severity.Neutral;

    /// <summary>Sign-in pill text ("Required", "Optional", "No sign-in").</summary>
    public string SignInText => _authMode == "None" ? "No sign-in" : _authMode;

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropChanged([System.Runtime.CompilerServices.CallerMemberName] string? p = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

public class CertItem
{
    public CertItem(X509Certificate2 cert)
    {
        Subject = cert.GetNameInfo(X509NameType.SimpleName, false);
        Issuer = cert.GetNameInfo(X509NameType.SimpleName, true);
        Thumbprint = cert.Thumbprint;
        NotAfter = cert.NotAfter;
        ExpiryText = NotAfter < DateTime.Now
            ? $"Expired {NotAfter:yyyy-MM-dd}"
            : $"Expires {NotAfter:yyyy-MM-dd}";
        IsExpired = NotAfter < DateTime.Now;
    }

    public string Subject { get; }
    public string Issuer { get; }
    public string Thumbprint { get; }
    public DateTime NotAfter { get; }
    public string ExpiryText { get; }
    public bool IsExpired { get; }

    /// <summary>Second line in the certificate list.</summary>
    public string IssuerText => $"Issued by {Issuer}";

    /// <summary>Expiry pill: expired = Critical, within 30 days = Caution, else Neutral.</summary>
    public Controls.Severity ExpirySeverity =>
        IsExpired ? Controls.Severity.Critical
        : NotAfter < DateTime.Now.AddDays(30) ? Controls.Severity.Warning
        : Controls.Severity.Neutral;
}
