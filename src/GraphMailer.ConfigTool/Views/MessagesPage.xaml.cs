using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Data;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Services;
using GraphMailer.Service.Infrastructure;

namespace GraphMailer.ConfigTool.Views;

/// <summary>
/// The Messages page: recent messages on the left, the selected one's details and timeline on
/// the right. The list combines the message history the service records in <c>metrics.db</c>
/// (every step since 1.6.0, kept for the metrics retention) with the mail folders (queue, failed,
/// sent), so messages from before the history existed still show up, with a reduced timeline.
/// The history is shown as soon as it is read; on the first opening the folder half can follow a
/// moment later. Refreshes every 5 seconds while visible, re-reading only changed folder entries.
/// The one write is "Retry delivery": failed messages go back to the queue (see FailedMailRequeue).
/// Not part of the config load/save cycle.
/// </summary>
public partial class MessagesPage : UserControl
{
    // "All" first and preselected: the merged view is the useful default, the rest are drill-downs.
    private static readonly (string Label, MessageListFilter Filter)[] Filters =
    [
        ("All", MessageListFilter.All),
        ("Queue", MessageListFilter.Queue),
        ("Delayed", MessageListFilter.Delayed),
        ("Failed", MessageListFilter.Failed),
        ("Rejected", MessageListFilter.Rejected),
        ("Sent", MessageListFilter.Sent),
    ];

    // Live view of the relevant Mail Queue settings (MailDir, ArchiveSentEmails)
    private readonly Func<(string? MailDir, bool ArchiveSent)> _queueSettings;
    private readonly Func<string> _dataDir;
    // Live Monitoring setting: the service records message history only while metrics are on.
    private readonly Func<bool> _metricsEnabled;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _searchDebounce;
    private readonly DispatcherTimer _copyConfirm;
    // One per page: the 5 s refresh reads only new or changed sidecars (see MailFolderCache).
    private readonly MailFolderCache _folderCache = new();
    private bool _loadInProgress;
    // Set while Render puts the extra rows of a multi-selection back: one details read per refresh.
    private bool _restoringSelection;
    private int _limit = MailFolderReader.PageSize;
    private string _copyText = string.Empty;

    internal MessagesPage(
        Func<(string? MailDir, bool ArchiveSent)> queueSettings, Func<string> dataDir, Func<bool> metricsEnabled)
    {
        _queueSettings = queueSettings;
        _dataDir = dataDir;
        _metricsEnabled = metricsEnabled;

        // Built before InitializeComponent(): the search box raises TextChanged while the XAML
        // is being parsed, and the handler must not find a null timer.
        _searchDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _searchDebounce.Tick += (_, _) =>
        {
            _searchDebounce.Stop();
            _limit = MailFolderReader.PageSize;   // a new search starts at the first page
            LoadData();
        };

        _copyConfirm = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _copyConfirm.Tick += (_, _) => { _copyConfirm.Stop(); CopyConfirm.Visibility = Visibility.Collapsed; };

        InitializeComponent();

        FolderSelect.ItemsSource = Filters.Select(f => f.Label).ToList();
        FolderSelect.SelectedIndex = 0;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => LoadData();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue) { LoadData(); _timer.Start(); }
            else _timer.Stop();
        };
    }

    private string DbPath => Path.Combine(_dataDir(), "metrics.db");

    /// <summary>Selects a list filter by its label ("Failed", "Queue"); used by Resolve on the Status page.</summary>
    internal void ShowFolder(string label)
    {
        var index = Array.FindIndex(Filters, f => f.Label.Equals(label, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) FolderSelect.SelectedIndex = index;
    }

    private void Folder_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;   // ignore the initial selection during construction
        _limit = MailFolderReader.PageSize;   // a different filter starts at the first page
        LoadData();
    }

    private void Search_Changed(object sender, RoutedEventArgs e)
    {
        // Restart the window: only the last keystroke of a burst re-reads the data
        _searchDebounce.Stop();
        _searchDebounce.Start();
    }

    /// <summary>
    /// Pages in another block. The raised limit survives the 5 s auto-refresh and is reset only by
    /// a filter change or a new search term.
    /// </summary>
    private void LoadMore_Click(object sender, RoutedEventArgs e)
    {
        _limit += MailFolderReader.PageSize;
        LoadData();
    }

    private async void LoadData()
    {
        // Prevent overlapping refreshes (a slow disk can outlast the 5 s interval)
        if (_loadInProgress) return;
        _loadInProgress = true;
        try
        {
            var (mailDir, archiveSent) = _queueSettings();
            var filter = Filters[Math.Max(0, FolderSelect.SelectedIndex)].Filter;
            var baseDir = AppPaths.ResolveMailDir(mailDir);
            var search = SearchBox.Text.Trim();
            var limit = _limit;
            var dbPath = DbPath;
            var metricsEnabled = _metricsEnabled();
            var firstLoad = MessagesGrid.ItemsSource is null;
            var watch = Stopwatch.StartNew();

            // The history in metrics.db answers in milliseconds; the mail folders can take seconds
            // the first time (one sidecar per message, see MailFolderCache). Both start at once.
            var recordedTask = Task.Run(() =>
            {
                var traced = MessageTraceReader.ReadList(dbPath, filter, search, limit, out var traceError);
                // Messages from before 1.6.0 have no history, only their receipt/delivery metrics.
                // Without archived mail those rows are the only trace of them left.
                var legacy = MessageTraceReader.ReadMetricsList(dbPath, filter, search, limit, out var legacyError);
                return new RecordedList(
                    [.. traced.Rows, .. legacy.Rows], traced.Total + legacy.Total,
                    traced.HasMore || legacy.HasMore, traceError ?? legacyError, File.Exists(dbPath),
                    watch.Elapsed);
            });
            string[] directories =
            [
                Path.Combine(baseDir, "queue"),
                Path.Combine(baseDir, "failed"),
                Path.Combine(baseDir, "sent"),
            ];
            var folderTask = Task.Run(() =>
            {
                var rows = _folderCache.Read(directories, out var stats);
                return (Rows: rows, Stats: stats);
            });

            var recorded = await recordedTask;

            // First opening with a cold folder cache: show the recorded history right away rather
            // than an empty grid. The folder half (envelope icons, live queue state) follows.
            if (firstLoad && !folderTask.IsCompleted)
                await Show([], folderPending: true);

            var folders = await folderTask;
            await Show(folders.Rows, folderPending: false);

            // One line per slow load, so a report like "the page takes 15 s" can be checked in the
            // ConfigTool log. Fast refreshes stay out of it.
            if (firstLoad || watch.Elapsed > SlowLoad)
            {
                var (history, folderTime) = (recorded.Elapsed.TotalMilliseconds, folders.Stats.Elapsed.TotalMilliseconds);
                ConfigToolLog.Info("MessagesPage", string.Create(CultureInfo.InvariantCulture,
                    $"Messages loaded in {watch.ElapsedMilliseconds} ms: history {history:F0} ms, mail folders {folderTime:F0} ms ({folders.Stats.Files} sidecars, {folders.Stats.Parsed} read from disk)"));
            }

            async Task Show(List<MessageRow> folderRows, bool folderPending)
            {
                var (rows, total, hasMore) = await Task.Run(() =>
                {
                    var merged = MessageTimeline.Merge(recorded.Rows, recorded.Total, folderRows, filter, search, limit,
                        out var mergedTotal, out var mergedHasMore);
                    return (merged, mergedTotal, mergedHasMore || recorded.HasMore);
                });
                Render(rows, total, hasMore, search, filter, archiveSent, metricsEnabled, recorded, folderPending);
            }
        }
        finally
        {
            _loadInProgress = false;
        }
    }

    // A load slower than this is logged even after the first one.
    private static readonly TimeSpan SlowLoad = TimeSpan.FromSeconds(2);

    /// <summary>What metrics.db contributed to one load.</summary>
    private sealed record RecordedList(
        List<MessageRow> Rows, int Total, bool HasMore, string? ReadError, bool DbExists, TimeSpan Elapsed);

    private void Render(List<MessageRow> rows, int total, bool hasMore, string search, MessageListFilter filter,
        bool archiveSent, bool metricsEnabled, RecordedList recorded, bool folderPending)
    {
        // Replacing the ItemsSource must not throw away user-resized column
        // widths or the current selection (the details panel depends on it).
        using var keep = ListKeyboard.KeepFocus(MessagesGrid);
        var widths = MessagesGrid.Columns.Select(c => c.Width).ToList();
        var selectedId = (MessagesGrid.SelectedItem as MessageRow)?.MessageId;
        var alsoSelected = MessagesGrid.SelectedItems.OfType<MessageRow>()
            .Select(r => r.MessageId).Where(id => id != selectedId).ToHashSet(StringComparer.Ordinal);

        MessagesGrid.ItemsSource = rows;

        for (int i = 0; i < widths.Count; i++)
            MessagesGrid.Columns[i].Width = widths[i];

        if (selectedId is not null)
        {
            var restored = rows.FirstOrDefault(r => r.MessageId == selectedId);
            if (restored is not null)
                MessagesGrid.SelectedItem = restored;
        }

        // The rest of a Ctrl/Shift selection, so the 5 s refresh does not undo it before Retry.
        if (alsoSelected.Count > 0)
        {
            _restoringSelection = true;
            try
            {
                foreach (var row in rows.Where(r => alsoSelected.Contains(r.MessageId)))
                    MessagesGrid.SelectedItems.Add(row);
            }
            finally
            {
                _restoringSelection = false;
            }
        }
        UpdateRetryButtons();

        CountText.Text = ListCountLabel.Build(rows.Count, total, "messages", search.Length > 0, hasMore)
            + (folderPending ? " · reading mail folders…" : string.Empty);

        LoadMoreButton.Content = $"Load {MailFolderReader.PageSize:N0} more";
        LoadMoreButton.Visibility = hasMore && !folderPending ? Visibility.Visible : Visibility.Collapsed;

        // An empty list is not "no mail" while the folders are still being read.
        var hint = folderPending
            ? (rows.Count == 0 ? "Reading the mail folders…" : null)
            : MessageListHint.Build(rows.Count, search.Length > 0, filter, archiveSent,
                metricsEnabled, recorded.DbExists, recorded.ReadError);
        EmptyHint.Text = hint ?? string.Empty;
        EmptyHint.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
    }

    // ── Details panel ─────────────────────────────────────────────────────────

    /// <summary>
    /// Closes the details panel. Dropping the selection is what hides it — keeping the
    /// row selected while the panel is gone would re-open it on the next refresh.
    /// </summary>
    private void MessageDetailsClose_Click(object sender, RoutedEventArgs e) => MessagesGrid.UnselectAll();

    private async void MessagesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_restoringSelection) return;
        UpdateRetryButtons();

        // Details for exactly one message (list/details pattern); a multi-selection keeps the
        // full list with its Retry command instead.
        if (MessagesGrid.SelectedItems.Count != 1 || MessagesGrid.SelectedItem is not MessageRow row)
        {
            ShowDetailsPane(false);
            return;
        }

        ShowDetailsPane(true);

        DetailSubjectValue.Text = Show(row.Subject);
        DetailSubjectValue.ToolTip = row.Subject;
        DetailStatus.Text = row.StatusLabel;
        DetailStatus.Severity = row.StatusSeverity;
        DetailReceived.Text = row.ReceivedAt.ToString("yyyy-MM-dd HH:mm:ss");
        DetailFrom.Text = Show(row.From);
        DetailTo.Text = Show(row.To);
        DetailSent.Text = Show(row.SentAt?.ToString("yyyy-MM-dd HH:mm:ss"));
        DetailClientIp.Text = Show(row.ClientIp);
        DetailAttempts.Text = Show(row.Attempts);
        DetailNextRetry.Text = Show(row.NextRetryAt?.ToString("yyyy-MM-dd HH:mm:ss"));
        DetailMessageId.Text = Show(row.SmtpMessageId);
        DetailQueueId.Text = Show(row.MessageId);
        DetailFile.Text = row.EmlPath ?? "Not stored. Only the recorded details are kept.";
        OpenFileButton.Visibility = row.HasFile ? Visibility.Visible : Visibility.Collapsed;

        // The history is read on every selection change (also by the 5 s refresh restoring the
        // selection), so a message still being retried shows its newest attempt.
        var dbPath = DbPath;
        var messageId = row.MessageId;
        var (events, receipt) = await Task.Run(() =>
        {
            var ev = MessageTraceReader.ReadEvents(dbPath, messageId);
            return (ev, ev.Count == 0 ? MessageTraceReader.ReadReceipt(dbPath, messageId) : null);
        });

        // The user may have moved on while the read was running.
        if (!ReferenceEquals(MessagesGrid.SelectedItem, row)) return;

        var summary = MessageTimeline.Summarize(row, events);
        DetailSummaryBar.Message = summary;
        DetailSummaryBar.Severity = row.StatusSeverity == Severity.Neutral ? Severity.Success : row.StatusSeverity;
        _copyText = MessageTimeline.BuildCopyText(row, summary);
        HistoryHint.IsOpen = events.Count == 0;
        TimelineList.ItemsSource = MessageTimeline.Build(row, events, receipt);
    }

    // ── Retry delivery ────────────────────────────────────────────────────────

    /// <summary>The selected rows that can go back to the queue.</summary>
    private List<MessageRow> RetryableSelection()
        => MessagesGrid.SelectedItems.OfType<MessageRow>().Where(FailedMailRequeue.CanRetry).ToList();

    /// <summary>
    /// The toolbar button counts the retryable rows of the selection; the details button stands
    /// for the message shown there.
    /// </summary>
    private void UpdateRetryButtons()
    {
        var count = RetryableSelection().Count;
        RetryButton.Label = count == 1 ? "Retry delivery" : $"Retry delivery ({count})";
        RetryButton.Visibility = count > 0 && MessageDetails.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;

        DetailRetryButton.Visibility = MessagesGrid.SelectedItem is MessageRow shown && FailedMailRequeue.CanRetry(shown)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void Retry_Click(object sender, RoutedEventArgs e) => RetryAsync(RetryableSelection());

    private void DetailRetry_Click(object sender, RoutedEventArgs e)
    {
        if (MessagesGrid.SelectedItem is MessageRow row && FailedMailRequeue.CanRetry(row))
            RetryAsync([row]);
    }

    private async void RetryAsync(List<MessageRow> targets)
    {
        if (targets.Count == 0) return;

        var what = targets.Count == 1 ? "this failed message" : $"{targets.Count} failed messages";
        var subject = targets.Count == 1 && !string.IsNullOrWhiteSpace(targets[0].Subject)
            ? $"Subject: {targets[0].Subject}\n\n"
            : string.Empty;
        var confirm = AppMessage.Show(
            subject + "The service tries to deliver " + (targets.Count == 1 ? "it" : "them") + " again within a few seconds, " +
            "with the full retry period. Do this once the cause of the failure is fixed.\n\n" +
            "The sender has already received a non-delivery report. If the delivery works now, the " +
            "recipients get the message anyway. If it fails again, the sender gets another report.",
            $"Send {what} back to the queue?", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No,
            new MessageLabels("Retry delivery", "Cancel"));
        if (confirm != MessageBoxResult.Yes) return;

        RetryButton.IsEnabled = DetailRetryButton.IsEnabled = false;
        try
        {
            var user = Environment.UserName;
            var result = await Task.Run(() => FailedMailRequeue.Requeue(targets, user, DateTime.UtcNow));

            ConfigToolLog.Info("MessagesPage",
                $"Retry delivery: {result.Requeued} of {targets.Count} failed message(s) sent back to the queue"
                + (result.Problems.Count > 0 ? " — " + string.Join(" | ", result.Problems) : string.Empty));

            if (result.Problems.Count > 0)
            {
                const int shown = 10;
                var lines = result.Problems.Take(shown).ToList();
                if (result.Problems.Count > shown) lines.Add($"… and {result.Problems.Count - shown} more (see the Configuration Tool log).");
                AppMessage.Show(
                    (result.Requeued > 0 ? $"{Plural.Of(result.Requeued, "message", "messages")} went back to the queue. " : string.Empty)
                    + (result.Problems.Count == 1 ? "This one stayed where it was:" : "These stayed where they were:")
                    + "\n\n" + string.Join("\n", lines),
                    "Not every message could be retried", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("MessagesPage", ex, "Retry delivery failed");
            AppMessage.Show(ex.Message,
                "The messages could not be sent back to the queue", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            RetryButton.IsEnabled = DetailRetryButton.IsEnabled = true;
            LoadData();   // the rows now read "Queued"
        }
    }

    private void CopySummary_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_copyText)) return;
        try
        {
            Clipboard.SetText(_copyText);
            CopyConfirm.Visibility = Visibility.Visible;
            _copyConfirm.Stop();
            _copyConfirm.Start();
        }
        catch (Exception ex)
        {
            // The clipboard can be locked by another process — never take down the page for it
            ConfigToolLog.ErrorOnChange("MessagesPage", ex, "Could not copy the message summary to the clipboard");
        }
    }

    /// <summary>
    /// Shows or hides the details pane. While it is open the list drops From, To and Attempts
    /// (the pane shows them), so status, time and subject stay readable next to it.
    /// </summary>
    private void ShowDetailsPane(bool show)
    {
        MessageDetails.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        // The pane carries its own Retry; the count would squeeze the search field.
        CountText.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        FitLayout();
        UpdateRetryButtons();
    }

    // Widths the list keeps in every layout: check box, Status and Subject at their minimum,
    // plus the grid's frame and vertical scroll bar. Received comes on top when there is room.
    private const double ListCoreWidth = 56 + 100 + 140 + 20;
    private const double PaneGap = 12, PaneMinWidth = 320, PaneMaxWidth = 440;
    /// <summary>Below this the list without pane drops Attempts, so From, To and Subject keep their minimum.</summary>
    private const double AttemptsMinListWidth = ListCoreWidth + 140 + 100 + 100 + 90;

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) FitLayout();
    }

    /// <summary>
    /// Shares the width between list and details pane. With the pane open the list drops From,
    /// To and Attempts (the pane shows them), and in a narrow window Received too, while the pane
    /// shrinks from 440 to 320. Without the pane only Attempts gives way in a narrow window.
    /// </summary>
    private void FitLayout()
    {
        var width = RootGrid.ActualWidth;
        if (width <= 0) return;
        var paneOpen = MessageDetails.Visibility == Visibility.Visible;
        if (paneOpen)
        {
            FromColumn.Visibility = ToColumn.Visibility = AttemptsColumn.Visibility = Visibility.Collapsed;
            var withReceived = width - PaneGap - ListCoreWidth - ReceivedColumn.MinWidth;
            ReceivedColumn.Visibility = withReceived >= PaneMinWidth ? Visibility.Visible : Visibility.Collapsed;
            var room = ReceivedColumn.Visibility == Visibility.Visible ? withReceived : width - PaneGap - ListCoreWidth;
            MessageDetails.Width = Math.Clamp(room, PaneMinWidth, PaneMaxWidth);
        }
        else
        {
            ReceivedColumn.Visibility = FromColumn.Visibility = ToColumn.Visibility = Visibility.Visible;
            AttemptsColumn.Visibility = width >= AttemptsMinListWidth ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>Shows the stored message file in Explorer, selected.</summary>
    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (MessagesGrid.SelectedItem is not MessageRow { EmlPath: { } path } || !File.Exists(path)) return;
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("MessagesPage", ex, "Could not open the message file location");
        }
    }

    /// <summary>Empty fields become an em dash, so every row keeps its place in the raster.</summary>
    private static string Show(string? value) => string.IsNullOrEmpty(value) ? "—" : value;

    /// <summary>Context-menu copy, shared by the values worth pasting elsewhere.</summary>
    private void DetailCopy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Parent: ContextMenu { PlacementTarget: TextBlock target } }) return;
        if (string.IsNullOrEmpty(target.Text) || target.Text == "—") return;

        try { Clipboard.SetText(target.Text); }
        catch (Exception ex)
        {
            // The clipboard can be locked by another process — never take down the page for it
            ConfigToolLog.ErrorOnChange("MessagesPage", ex, "Could not copy the message detail to the clipboard");
        }
    }
}
