using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Services;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Services;
using GraphMailer.Service.Services.Advisor;
namespace GraphMailer.ConfigTool.Views;

/// <summary>The Access Control sub-pages, one per navigation entry.</summary>
internal enum AccessSection { Users, Senders, Recipients, Validation, Routing }

public partial class AccessControlPage : UserControl, ISettingsPage
{
    private readonly Action _markDirty;
    private readonly Func<ConfigDocument?>? _liveConfig;
    private readonly Func<bool> _isServiceRunning;
    private readonly DispatcherTimer _syncStatusTimer;
    private readonly ObservableCollection<UserRow> _users = [];
    private readonly ObservableCollection<PatternRow> _senders = [];
    private readonly ObservableCollection<PatternRow> _blockedSenders = [];
    private readonly ObservableCollection<PatternRow> _recipients = [];
    private readonly ObservableCollection<PatternRow> _blockedRecipients = [];
    private readonly ObservableCollection<RouteRow> _routes = [];

    internal AccessControlPage(
        Action markDirty,
        Func<ConfigDocument?>? liveConfig = null,
        Func<bool>? isServiceRunning = null)
    {
        _markDirty = markDirty;
        _liveConfig = liveConfig;
        _isServiceRunning = isServiceRunning ?? (() => true);
        InitializeComponent();
        UsersGrid.ItemsSource = _users;
        SendersGrid.ItemsSource = _senders;
        BlockedSendersGrid.ItemsSource = _blockedSenders;
        RecipientsGrid.ItemsSource = _recipients;
        BlockedRecipientsGrid.ItemsSource = _blockedRecipients;
        RoutesGrid.ItemsSource = _routes;
        // A filled allow list changes the rule from "everyone" to "only these": say so above the list.
        _senders.CollectionChanged += (_, _) => SendersNote.IsOpen = _senders.Count > 0;
        _recipients.CollectionChanged += (_, _) => RecipientsNote.IsOpen = _recipients.Count > 0;
        // The route count decides whether the relay mailbox is required — re-evaluate on add/remove.
        _routes.CollectionChanged += (_, _) => UpdateRoutingAvailability(fromUser: false);

        // Directory sync status comes from a file the service maintains —
        // poll it only while the page is visible (pattern of Status/Metrics pages)
        _syncStatusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _syncStatusTimer.Tick += (_, _) => UpdateSyncStatus();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue) { UpdateSyncStatus(); _syncStatusTimer.Start(); }
            else _syncStatusTimer.Stop();
        };
    }

    // ── Sub-pages ─────────────────────────────────────────────────────────

    /// <summary>Shows one section, as the navigation's sub-page entry for it; returns the page.</summary>
    internal AccessControlPage Show(AccessSection section)
    {
        SectionUsers.Visibility = Vis(section == AccessSection.Users);
        SectionSenders.Visibility = Vis(section == AccessSection.Senders);
        SectionRecipients.Visibility = Vis(section == AccessSection.Recipients);
        SectionValidation.Visibility = Vis(section == AccessSection.Validation);
        SectionRouting.Visibility = Vis(section == AccessSection.Routing);
        Scroller.ScrollToTop();
        return this;

        static Visibility Vis(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
    }

    // ── Lists ─────────────────────────────────────────────────────────────

    /// <summary>Removes the rows a Remove command acts on (one or several).</summary>
    private void RemoveRows<T>(ObservableCollection<T> rows, IReadOnlyList<T> targets)
    {
        if (targets.Count == 0) return;
        foreach (var row in targets) rows.Remove(row);
        _markDirty();
    }

    private void EnableUsers_Click(object sender, RoutedEventArgs e) => SetUsersEnabled(sender, true);

    private void DisableUsers_Click(object sender, RoutedEventArgs e) => SetUsersEnabled(sender, false);

    /// <summary>Enable / Disable in the command bar: every selected user at once.</summary>
    private void SetUsersEnabled(object sender, bool enabled)
    {
        var changed = false;
        foreach (var user in ListSelection.Targets<UserRow>(sender, UsersGrid))
        {
            changed |= user.Enabled != enabled;
            user.Enabled = enabled;
        }
        if (changed) _markDirty();
    }

    /// <summary>A double-click on a row edits it, like the Edit command of its list.</summary>
    private void Grid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Only a click on a row: not on the header, the scroll bar or the empty area below.
        if (e.OriginalSource is not DependencyObject source
            || VisualTreeWalk.Ancestor<DataGridRow>(source) is not { } clickedRow) return;

        RoutedEventHandler? edit = sender switch
        {
            _ when sender == UsersGrid => EditUser_Click,
            _ when sender == SendersGrid => EditSender_Click,
            _ when sender == BlockedSendersGrid => EditBlockedSender_Click,
            _ when sender == RecipientsGrid => EditRecipient_Click,
            _ when sender == BlockedRecipientsGrid => EditBlockedRecipient_Click,
            _ when sender == RoutesGrid => EditRoute_Click,
            _ => null,
        };
        // The clicked row, not the selection: with several rows selected the double-click still
        // edits the one under the pointer.
        edit?.Invoke(clickedRow, e);
    }

    private Action? _openRecommendations;

    /// <summary>Badges the card that owns each open recommendation targeting this page; the badge
    /// links to the Recommendations page via <paramref name="openRecommendations"/>.</summary>
    internal void ApplyRecommendations(IReadOnlyList<Recommendation> open, Action openRecommendations)
    {
        _openRecommendations = openRecommendations;
        RecommendationBadgeStyle.ApplyLabel(SenderValidationRecBadge, SenderValidationRecBadgeText,
            [.. open.Where(r => r.Id == RecommendationIds.SenderValidation)]);
    }

    private void RecommendationBadge_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => _openRecommendations?.Invoke();

    // ── Sender validation sync status ─────────────────────────────────────

    private void UpdateSyncStatus()
    {
        if (SvSyncStatus is null) return;   // during InitializeComponent

        var status = SenderDirectoryStatus.TryLoad(SenderDirectoryStatus.StatusFilePath);
        var pending = File.Exists(SenderDirectoryStatus.SyncRequestFilePath);
        var serviceRunning = _isServiceRunning();

        // "Sync now" needs both: validation enabled AND a running service to pick it up
        SvSyncNow.IsEnabled = SvEnabled.IsChecked == true && serviceRunning;

        string text;
        if (status?.LastSyncUtc is null)
            text = "No directory sync yet. The service must be running with validation on.";
        else if (status.LastSyncSuccess)
            text = $"Last sync {status.LastSyncUtc.Value.ToLocalTime():HH:mm:ss}: " +
                   $"{status.UserCount} users, {status.GroupCount} groups, " +
                   $"{status.AddressCount} sender addresses, {status.DomainCount} mail domains" +
                   (status.NextSyncUtc is { } next ? $" · next sync {next.ToLocalTime():HH:mm:ss}" : "");
        else
            text = $"Sync at {status.LastSyncUtc.Value.ToLocalTime():HH:mm:ss} failed: {status.LastError}";

        if (!serviceRunning)
            text += "  · service not running";
        if (pending)
            text += "  · sync requested…";

        SvSyncStatus.Text = text;

        // A part of the sync was skipped for lack of a permission — almost always an option that
        // was switched on without re-running the Entra setup. Say so where the option lives.
        var warning = status?.LastWarning;
        SvSyncWarning.Message = warning ?? "";
        SvSyncWarning.IsOpen = !string.IsNullOrWhiteSpace(warning);
    }

    private void SvSyncNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SenderDirectoryStatus.SyncRequestFilePath)!);
            File.WriteAllText(SenderDirectoryStatus.SyncRequestFilePath, DateTime.UtcNow.ToString("O"));
            UpdateSyncStatus();
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("AccessControlPage", ex, "Sender directory sync request failed");
            SvSyncStatus.Text = $"Could not request sync: {ex.Message}";
        }
    }

    private void SvShowDirectory_Click(object sender, RoutedEventArgs e)
        => new SenderDirectoryWindow { Owner = Window.GetWindow(this) }.ShowDialog();

    /// <summary>True when at least one user has CaptureNextPassword active.</summary>
    internal bool HasPendingCaptures => _users.Any(u => u.CaptureNextPassword);

    /// <summary>True while at least one user's password is flagged as undecryptable.</summary>
    internal bool HasUndecryptablePassword => _users.Any(u => u.PasswordUndecryptable);

    /// <summary>Clears all undecryptable markers (e.g. after a save re-encrypts secrets).</summary>
    /// <summary>Whether sender validation is switched on here, unsaved edits included.</summary>
    internal bool SenderValidationOn => SvEnabled.IsChecked == true;

    /// <summary>
    /// Switches sender validation on as if the operator had flipped the switch: the page is
    /// marked changed and the setting is saved with the next Save. Used by the Entra setup.
    /// </summary>
    internal void EnableSenderValidation() => SvEnabled.IsChecked = true;

    /// <summary>Whether groups and public folders are accepted as senders, unsaved edits included.</summary>
    internal bool AcceptMailboxlessSendersOn => SvAcceptMailboxless.IsChecked == true;

    internal void ClearUndecryptableMarkers()
    {
        foreach (var u in _users) u.PasswordUndecryptable = false;
        UpdatePasswordWarningColumn();
    }

    /// <summary>
    /// The "Password unreadable" column takes 160 px; it only shows while a user needs it, so
    /// the other columns share the full width otherwise.
    /// </summary>
    private void UpdatePasswordWarningColumn() =>
        PasswordWarningColumn.Visibility = _users.Any(u => u.PasswordUndecryptable) ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Fills the page from a config document.
    ///
    /// Guarded, because every assignment below raises the control's change event, and those
    /// handlers re-evaluate the routing card. Mid-load that state is half-written: ticking
    /// "sender routing enabled" fires before the relay mailbox field has been filled, the card
    /// concludes there is no relay mailbox, and clears the "accept mailbox-less senders" flag the
    /// line above had just restored — so a saved, enabled option came back switched off. The
    /// evaluation therefore runs once, at the end, when every field is in place.
    /// </summary>
    internal void LoadFrom(ConfigDocument doc)
    {
        _loading = true;
        try
        {
            LoadFieldsFrom(doc);
        }
        finally
        {
            _loading = false;
        }

        UpdateRoutingAvailability(fromUser: false);
    }

    private bool _loading;

    private void LoadFieldsFrom(ConfigDocument doc)
    {
        _users.Clear();
        foreach (var u in doc.Access.Users)
            _users.Add(new UserRow { Enabled = u.Enabled, Username = u.Username, DisplayName = u.DisplayName, NewPassword = u.Password, CaptureNextPassword = u.CaptureNextPassword, CaptureExpiresAt = u.CaptureExpiresAt, FromRestrictions = [.. u.FromRestrictions] });

        // Flag users whose stored password could not be decrypted on load. The failure
        // paths use the same ordering as doc.Access.Users, so the index maps directly.
        foreach (var path in doc.DecryptionFailures)
            if (DecryptionFailureMap.UserPasswordIndex(path) is { } i && i < _users.Count)
                _users[i].PasswordUndecryptable = true;
        UpdatePasswordWarningColumn();

        _senders.Clear();
        foreach (var s in doc.Access.AllowedSenders)
            _senders.Add(new PatternRow { Pattern = s });

        _blockedSenders.Clear();
        foreach (var s in doc.Access.BlockedSenders)
            _blockedSenders.Add(new PatternRow { Pattern = s });

        _recipients.Clear();
        foreach (var r in doc.Access.AllowedRecipients)
            _recipients.Add(new PatternRow { Pattern = r });

        _blockedRecipients.Clear();
        foreach (var r in doc.Access.BlockedRecipients)
            _blockedRecipients.Add(new PatternRow { Pattern = r });

        SvEnabled.IsChecked = doc.SenderValidation.SvEnabled;
        SvRefreshInterval.Text = doc.SenderValidation.SvRefreshIntervalMinutes.ToString();
        SvFailClosed.IsChecked = doc.SenderValidation.SvFailClosed;
        SvAcceptMailboxless.IsChecked = doc.SenderValidation.SvAcceptMailboxless;

        SrEnabled.IsChecked = doc.SenderRouting.SrEnabled;
        SrRelayMailbox.Text = doc.SenderRouting.SrRelayMailbox;

        _routes.Clear();
        foreach (var route in doc.SenderRouting.SrRoutes)
            _routes.Add(new RouteRow { Sender = route.Sender, Mailbox = route.Mailbox });
    }

    /// <summary>
    /// Usernames as currently shown in the grid, including ones not saved yet. Read directly
    /// from the live rows so the Malware Scan page can offer them in its bypass dropdown without
    /// waiting for a save — and without either page having to collect into the document first.
    /// </summary>
    internal IReadOnlyList<string> ConfiguredUsernames =>
        [.. _users.Select(r => r.Username?.Trim() ?? string.Empty)
                  .Where(u => u.Length > 0)
                  .Distinct(StringComparer.OrdinalIgnoreCase)
                  .OrderBy(u => u, StringComparer.OrdinalIgnoreCase)];

    internal void CollectTo(ConfigDocument doc)
    {
        // The capture window starts when the setting is saved: that is when the service sees it.
        // Stamped once, so saving again for another reason does not extend an open window.
        var now = DateTimeOffset.UtcNow;
        foreach (var row in _users)
            row.CaptureExpiresAt = row.CaptureNextPassword
                ? row.CaptureExpiresAt ?? now + GraphMailer.Service.Infrastructure.Security.PasswordCapturePolicy.Window
                : null;

        doc.Access.Users = _users
            .Select(r => new ConfigDocument.UserEntry
            {
                Enabled = r.Enabled,
                Username = r.Username,
                DisplayName = r.DisplayName,
                Password = r.NewPassword,
                CaptureNextPassword = r.CaptureNextPassword,
                CaptureExpiresAt = r.CaptureExpiresAt,
                FromRestrictions = [.. r.FromRestrictions],
            }).ToList();

        doc.Access.AllowedSenders = _senders.Select(r => r.Pattern).ToList();
        doc.Access.BlockedSenders = _blockedSenders.Select(r => r.Pattern).ToList();
        doc.Access.AllowedRecipients = _recipients.Select(r => r.Pattern).ToList();
        doc.Access.BlockedRecipients = _blockedRecipients.Select(r => r.Pattern).ToList();

        doc.SenderValidation.SvEnabled = SvEnabled.IsChecked == true;
        if (int.TryParse(SvRefreshInterval.Text, out var refreshMinutes))
            doc.SenderValidation.SvRefreshIntervalMinutes = refreshMinutes;
        doc.SenderValidation.SvFailClosed = SvFailClosed.IsChecked == true;
        doc.SenderValidation.SvAcceptMailboxless = SvAcceptMailboxless.IsChecked == true;

        doc.SenderRouting.SrEnabled = SrEnabled.IsChecked == true;
        doc.SenderRouting.SrRelayMailbox = SrRelayMailbox.Text.Trim();
        doc.SenderRouting.SrRoutes = _routes
            .Select(r => new ConfigDocument.SenderRouteEntry { Sender = r.Sender, Mailbox = r.Mailbox })
            .ToList();
    }

    private void SvField_Changed(object sender, RoutedEventArgs e)
    {
        _markDirty();
        UpdateSyncStatus();             // toggling validation enables/disables "Sync now" immediately
        UpdateRoutingAvailability(fromUser: true);   // …and decides whether the routing options bite
    }
    private void SvText_Changed(object sender, TextChangedEventArgs e) => _markDirty();

    // ── Sender routing ───────────────────────────────────────────────────────

    private void SrField_Changed(object sender, RoutedEventArgs e)
    {
        _markDirty();
        UpdateRoutingAvailability(fromUser: true);
    }

    private void SrText_Changed(object sender, TextChangedEventArgs e)
    {
        _markDirty();
        UpdateRoutingAvailability(fromUser: true);
    }

    /// <summary>
    /// Keeps the routing card honest about what it can actually do.
    ///
    /// Routes and the relay mailbox are two independent ways: a routed sender goes through the
    /// route's own mailbox, the relay mailbox only catches senders without a route. So the relay
    /// mailbox is required only while there is no route at all. The "accept groups" option is the
    /// one setting that does depend on it: it lets a group or public folder through MAIL FROM, and
    /// without a relay to deliver it the message is then bounced by Graph with a 404 — an NDR
    /// where the operator would otherwise have got a clean 550. So it is gated on a usable relay
    /// mailbox and cleared when that goes away. The wording lives in SenderRoutingAdvisor.
    /// </summary>
    /// <param name="fromUser">
    /// False while loading a document — clearing a stale flag then must not raise the
    /// "unsaved changes" badge on a page the user has not touched.
    /// </param>
    private void UpdateRoutingAvailability(bool fromUser)
    {
        if (SrSummary is null) return;             // during InitializeComponent
        if (_loading) return;                      // half-filled page — LoadFrom calls this at the end

        var state = SenderRoutingAdvisor.Evaluate(
            routingOn: SrEnabled.IsChecked == true,
            relayMailbox: SrRelayMailbox.Text,
            routeCount: _routes.Count,
            validationOn: SvEnabled.IsChecked == true,
            acceptOn: SvAcceptMailboxless.IsChecked == true);

        SrRelayMailboxError.Message = state.RelayError ?? "";
        SrRelayMailboxError.IsOpen = state.RelayError is not null;

        SvAcceptMailboxless.IsEnabled = state.CanRelay;
        if (!state.CanRelay)
        {
            var cleared = SvAcceptMailboxless.IsChecked == true;
            SvAcceptMailboxless.IsChecked = false;
            if (cleared && fromUser) _markDirty();
        }

        SetChip(SrRelayChip, state.RelayStatus, state.RelayTone);
        SrAcceptHint.Text = state.AcceptHint;

        SrSummary.Children.Clear();
        var n = 0;
        foreach (var line in state.Summary)
        {
            var text = new TextBlock
            {
                Style = (Style)FindResource("Text.Body"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 3),
            };
            text.Inlines.Add(new Run($"{++n}. "));
            text.Inlines.Add(new Run(line.Lead) { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new Run(line.Outcome));
            SrSummary.Children.Add(text);
        }
    }

    private static void SetChip(StatusBadge chip, string label, RoutingTone tone)
    {
        chip.Severity = tone switch
        {
            // Design rule: only what needs attention is coloured; a working state stays grey.
            RoutingTone.Ok => Severity.Neutral,
            RoutingTone.Warn => Severity.Warning,
            RoutingTone.Error => Severity.Critical,
            _ => Severity.Neutral,
        };
        chip.Text = label;
    }

    private void AddRoute_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SenderRouteDialog("Add route", "", "", ValidateRoute)
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            _routes.Add(new RouteRow { Sender = dlg.Sender, Mailbox = dlg.Mailbox });
            _markDirty();
        }
    }

    private void EditRoute_Click(object sender, RoutedEventArgs e)
    {
        if (ListSelection.Single<RouteRow>(sender, RoutesGrid) is not { } row) return;

        var dlg = new SenderRouteDialog(
            "Edit route", row.Sender, row.Mailbox,
            (s, m) => ValidateRoute(s, m, ignore: row))
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            row.Sender = dlg.Sender;
            row.Mailbox = dlg.Mailbox;
            _markDirty();
        }
    }

    private void RemoveRoute_Click(object sender, RoutedEventArgs e)
    {
        RemoveRows(_routes, ListSelection.Targets<RouteRow>(sender, RoutesGrid));
    }

    private string? ValidateRoute(string senderPattern, string mailbox) => ValidateRoute(senderPattern, mailbox, null);

    private string? ValidateRoute(string senderPattern, string mailbox, RouteRow? ignore)
    {
        // The sender side accepts the same exact-address / @domain patterns as the allow lists.
        var patternError = AddressPatternValidator.Validate(
            senderPattern,
            [.. _routes.Where(r => r != ignore).Select(r => r.Sender)],
            null,
            isAllowList: true);
        if (patternError is not null) return patternError;

        if (mailbox.Length == 0)
            return "Enter the mailbox the message should be sent through.";
        if (!EmailValidation.IsValidRecipient(mailbox))
            return "Enter a valid mailbox address, for example relay@contoso.com.";

        return null;
    }

    private void SrGenerateScript_Click(object sender, RoutedEventArgs e)
    {
        var relay = SrRelayMailbox.Text.Trim();
        if (relay.Length == 0)
        {
            AppMessage.Show(
                Window.GetWindow(this),
                "Enter the relay mailbox first. The script grants SendAs to that mailbox.\n\n" +
                "Using routes only? Then grant each route's mailbox SendAs on its sender yourself:\n" +
                "Add-RecipientPermission -Identity <sender> -Trustee <route mailbox> -AccessRights SendAs",
                "Relay mailbox missing",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        new SendAsScriptDialog(relay, BuildInfo.FileVersion, _liveConfig)
        { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    /// <summary>
    /// Called when the config file changes on disk (e.g. service captured a password).
    /// Only updates Password + CaptureNextPassword for users that had CaptureNextPassword=true
    /// in memory. All other in-memory changes are left untouched.
    /// Returns true if at least one user was updated.
    /// </summary>
    internal bool MergeCapturedPasswords(ConfigDocument freshDoc)
    {
        bool anyMerged = false;
        foreach (var row in _users)
        {
            if (!row.CaptureNextPassword) continue;

            var fresh = freshDoc.Access.Users
                .FirstOrDefault(u => u.Username.Equals(row.Username, StringComparison.OrdinalIgnoreCase));

            if (fresh is null) continue;

            // Capture completed: flag cleared + password present in file
            if (!fresh.CaptureNextPassword && !string.IsNullOrEmpty(fresh.Password))
            {
                row.NewPassword = fresh.Password;   // the stored hash, as read from the file
                row.CaptureNextPassword = false;
                anyMerged = true;
            }
            // Window ended without a sign-in and the service switched capture off again. Only
            // for a window that was saved and has passed: a capture just switched on here is
            // not in the file yet and must not be cancelled by it.
            else if (!fresh.CaptureNextPassword
                     && row.CaptureExpiresAt is { } end && DateTimeOffset.UtcNow >= end)
            {
                row.CaptureNextPassword = false;
                anyMerged = true;
            }
        }
        return anyMerged;
    }

    // ── Users ─────────────────────────────────────────────────────────────

    private void AddUser_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new UserDialog { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            _users.Add(new UserRow
            {
                Enabled = dlg.ResultEnabled,
                Username = dlg.ResultUsername,
                DisplayName = dlg.ResultDisplayName,
                NewPassword = dlg.ResultPassword,
                CaptureNextPassword = dlg.ResultCaptureNextPassword,
                FromRestrictions = dlg.ResultFromRestrictions,
            });
            _markDirty();
        }
    }

    private void EditUser_Click(object sender, RoutedEventArgs e)
    {
        if (ListSelection.Single<UserRow>(sender, UsersGrid) is not { } row) return;

        // If capture is still pending, do a sync read before opening the dialog
        // so the user sees the captured password rather than the stale capture-mode state.
        if (row.CaptureNextPassword && _liveConfig is not null)
        {
            var fresh = _liveConfig();
            if (fresh is not null) MergeCapturedPasswords(fresh);
        }

        var dlg = new UserDialog(row) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        {
            row.Enabled = dlg.ResultEnabled;
            row.Username = dlg.ResultUsername;
            row.DisplayName = dlg.ResultDisplayName;
            row.NewPassword = dlg.ResultPassword;
            row.CaptureNextPassword = dlg.ResultCaptureNextPassword;
            // Confirming capture for a user whose window has already ended opens a new one.
            if (row.CaptureNextPassword && row.CaptureExpiresAt is { } ended && DateTimeOffset.UtcNow >= ended)
                row.CaptureExpiresAt = null;
            row.FromRestrictions = dlg.ResultFromRestrictions;
            // The user reviewed/changed this entry → clear the undecryptable marker.
            row.PasswordUndecryptable = false;
            UpdatePasswordWarningColumn();
            _markDirty();
        }
    }

    private void RemoveUser_Click(object sender, RoutedEventArgs e)
    {
        RemoveRows(_users, ListSelection.Targets<UserRow>(sender, UsersGrid));
        UpdatePasswordWarningColumn();
    }

    private void UserEnabled_Changed(object sender, RoutedEventArgs e) => _markDirty();

    // ── Senders ───────────────────────────────────────────────────────────

    private void AddSender_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new PatternDialog(
            title: "Add sender",
            description: "One address: user@contoso.com\nEvery address of a domain: @contoso.com",
            initialValue: "",
            validate: v => ValidatePattern(v, _senders, _blockedSenders, isAllowList: true),
            placeholder: "user@contoso.com or @contoso.com")
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            _senders.Add(new PatternRow { Pattern = dlg.Result });
            _markDirty();
        }
    }

    private void EditSender_Click(object sender, RoutedEventArgs e)
    {
        if (ListSelection.Single<PatternRow>(sender, SendersGrid) is not { } row) return;

        var dlg = new PatternDialog(
            title: "Edit sender",
            description: "One address: user@contoso.com\nEvery address of a domain: @contoso.com",
            initialValue: row.Pattern,
            validate: v => ValidatePattern(v, _senders.Where(x => x != row), _blockedSenders, isAllowList: true),
            placeholder: "user@contoso.com or @contoso.com")
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            row.Pattern = dlg.Result;
            _markDirty();
        }
    }

    private void RemoveSender_Click(object sender, RoutedEventArgs e)
    {
        RemoveRows(_senders, ListSelection.Targets<PatternRow>(sender, SendersGrid));
    }

    // ── Recipients ────────────────────────────────────────────────────────

    private void AddRecipient_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new PatternDialog(
            title: "Add recipient",
            description: "One address: user@contoso.com\nEvery address of a domain: @contoso.com",
            initialValue: "",
            validate: v => ValidatePattern(v, _recipients, _blockedRecipients, isAllowList: true),
            placeholder: "user@contoso.com or @contoso.com")
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            _recipients.Add(new PatternRow { Pattern = dlg.Result });
            _markDirty();
        }
    }

    private void EditRecipient_Click(object sender, RoutedEventArgs e)
    {
        if (ListSelection.Single<PatternRow>(sender, RecipientsGrid) is not { } row) return;

        var dlg = new PatternDialog(
            title: "Edit recipient",
            description: "One address: user@contoso.com\nEvery address of a domain: @contoso.com",
            initialValue: row.Pattern,
            validate: v => ValidatePattern(v, _recipients.Where(x => x != row), _blockedRecipients, isAllowList: true),
            placeholder: "user@contoso.com or @contoso.com")
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            row.Pattern = dlg.Result;
            _markDirty();
        }
    }

    private void RemoveRecipient_Click(object sender, RoutedEventArgs e)
    {
        RemoveRows(_recipients, ListSelection.Targets<PatternRow>(sender, RecipientsGrid));
    }

    // ── Blocked Senders ───────────────────────────────────────────────────

    private void AddBlockedSender_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new PatternDialog(
            title: "Block sender",
            description: "One address: user@contoso.com\nEvery address of a domain: @contoso.com",
            initialValue: "",
            validate: v => ValidatePattern(v, _blockedSenders, _senders, isAllowList: false),
            placeholder: "user@contoso.com or @contoso.com")
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            _blockedSenders.Add(new PatternRow { Pattern = dlg.Result });
            _markDirty();
        }
    }

    private void EditBlockedSender_Click(object sender, RoutedEventArgs e)
    {
        if (ListSelection.Single<PatternRow>(sender, BlockedSendersGrid) is not { } row) return;

        var dlg = new PatternDialog(
            title: "Edit blocked sender",
            description: "One address: user@contoso.com\nEvery address of a domain: @contoso.com",
            initialValue: row.Pattern,
            validate: v => ValidatePattern(v, _blockedSenders.Where(x => x != row), _senders, isAllowList: false),
            placeholder: "user@contoso.com or @contoso.com")
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            row.Pattern = dlg.Result;
            _markDirty();
        }
    }

    private void RemoveBlockedSender_Click(object sender, RoutedEventArgs e)
    {
        RemoveRows(_blockedSenders, ListSelection.Targets<PatternRow>(sender, BlockedSendersGrid));
    }

    // ── Blocked Recipients ────────────────────────────────────────────────

    private void AddBlockedRecipient_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new PatternDialog(
            title: "Block recipient",
            description: "One address: user@contoso.com\nEvery address of a domain: @contoso.com",
            initialValue: "",
            validate: v => ValidatePattern(v, _blockedRecipients, _recipients, isAllowList: false),
            placeholder: "user@contoso.com or @contoso.com")
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            _blockedRecipients.Add(new PatternRow { Pattern = dlg.Result });
            _markDirty();
        }
    }

    private void EditBlockedRecipient_Click(object sender, RoutedEventArgs e)
    {
        if (ListSelection.Single<PatternRow>(sender, BlockedRecipientsGrid) is not { } row) return;

        var dlg = new PatternDialog(
            title: "Edit blocked recipient",
            description: "One address: user@contoso.com\nEvery address of a domain: @contoso.com",
            initialValue: row.Pattern,
            validate: v => ValidatePattern(v, _blockedRecipients.Where(x => x != row), _recipients, isAllowList: false),
            placeholder: "user@contoso.com or @contoso.com")
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() == true)
        {
            row.Pattern = dlg.Result;
            _markDirty();
        }
    }

    private void RemoveBlockedRecipient_Click(object sender, RoutedEventArgs e)
    {
        RemoveRows(_blockedRecipients, ListSelection.Targets<PatternRow>(sender, BlockedRecipientsGrid));
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    private static string? ValidatePattern(
        string pattern,
        IEnumerable<PatternRow> sameList,
        IEnumerable<PatternRow>? oppositeList = null,
        bool isAllowList = true)
        => AddressPatternValidator.Validate(
            pattern,
            sameList.Select(r => r.Pattern).ToList(),
            oppositeList?.Select(r => r.Pattern).ToList(),
            isAllowList);

    // ── ISettingsPage ─────────────────────────────────────────────────────

    void ISettingsPage.LoadFrom(ConfigDocument doc) => LoadFrom(doc);
    void ISettingsPage.CollectTo(ConfigDocument doc) => CollectTo(doc);
}

// ── Data models ──────────────────────────────────────────────────────────────

public class UserRow : INotifyPropertyChanged
{
    private bool _enabled;
    private string _username = "";
    private string _displayName = "";
    private bool _captureNextPassword;
    private bool _passwordUndecryptable;
    public string? NewPassword { get; set; }
    private List<string> _fromRestrictions = [];

    public List<string> FromRestrictions
    {
        get => _fromRestrictions;
        set { _fromRestrictions = value; OnPropChanged(); OnPropChanged(nameof(MaySendAs)); OnPropChanged(nameof(MaySendAsAny)); }
    }

    /// <summary>The From addresses this account may use, for the list; empty when it may use any.</summary>
    public string MaySendAs => string.Join(", ", _fromRestrictions);

    /// <summary>No From restriction: the list shows an "Any address" pill.</summary>
    public bool MaySendAsAny => _fromRestrictions.Count == 0;

    /// <summary>
    /// True when this user's stored password could not be decrypted on load (shown blank).
    /// Drives an inline warning marker in the users grid.
    /// </summary>
    public bool PasswordUndecryptable
    {
        get => _passwordUndecryptable;
        set { _passwordUndecryptable = value; OnPropChanged(); OnPropChanged(nameof(PasswordWarningVisibility)); }
    }

    public Visibility PasswordWarningVisibility
        => _passwordUndecryptable ? Visibility.Visible : Visibility.Collapsed;

    public bool Enabled { get => _enabled; set { _enabled = value; OnPropChanged(); } }
    public string Username { get => _username; set { _username = value; OnPropChanged(); } }
    public string DisplayName { get => _displayName; set { _displayName = value; OnPropChanged(); } }
    public bool CaptureNextPassword
    {
        get => _captureNextPassword;
        set
        {
            // Switching capture on (again) opens a new window; it is stamped when saved.
            if (value != _captureNextPassword)
                _captureExpiresAt = null;
            _captureNextPassword = value;
            OnPropChanged(); OnPropChanged(nameof(CaptureLabel)); OnPropChanged(nameof(CaptureTooltip));
        }
    }

    /// <summary>End of the capture window (UTC); null until the setting is saved.</summary>
    public DateTimeOffset? CaptureExpiresAt
    {
        get => _captureExpiresAt;
        set { _captureExpiresAt = value; OnPropChanged(); OnPropChanged(nameof(CaptureLabel)); OnPropChanged(nameof(CaptureTooltip)); }
    }
    private DateTimeOffset? _captureExpiresAt;

    public string CaptureLabel => CaptureWindowText.Label(_captureNextPassword, _captureExpiresAt, DateTimeOffset.UtcNow);
    public string CaptureTooltip => CaptureWindowText.Tooltip(_captureNextPassword, _captureExpiresAt, DateTimeOffset.UtcNow,
        GraphMailer.Service.Infrastructure.Security.PasswordCapturePolicy.Window);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropChanged([System.Runtime.CompilerServices.CallerMemberName] string? p = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

public class PatternRow : INotifyPropertyChanged
{
    private string _pattern = "";

    public string Pattern
    {
        get => _pattern;
        set { _pattern = value; OnPropChanged(); OnPropChanged(nameof(Kind)); }
    }

    /// <summary>"Domain" for an @domain pattern, otherwise "Address" — a pill in the list.</summary>
    public string Kind => _pattern.StartsWith('@') ? "Domain" : "Address";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropChanged([System.Runtime.CompilerServices.CallerMemberName] string? p = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

/// <summary>One sender-routing override: which sender goes out through which mailbox.</summary>
public class RouteRow : INotifyPropertyChanged
{
    private string _sender = "";
    private string _mailbox = "";

    public string Sender
    {
        get => _sender;
        set { _sender = value; OnPropChanged(); }
    }

    public string Mailbox
    {
        get => _mailbox;
        set { _mailbox = value; OnPropChanged(); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropChanged([System.Runtime.CompilerServices.CallerMemberName] string? p = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}
