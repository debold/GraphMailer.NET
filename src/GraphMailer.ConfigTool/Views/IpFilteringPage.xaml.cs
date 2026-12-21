using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Services;

namespace GraphMailer.ConfigTool.Views;

public partial class IpFilteringPage : UserControl, ISettingsPage
{
    private readonly Action _markDirty;
    private readonly ObservableCollection<IpEntryRow> _whitelist = [];
    private readonly ObservableCollection<IpEntryRow> _blacklist = [];
    private readonly ObservableCollection<BlockedIpRow> _blocked = [];

    public IpFilteringPage(Action markDirty)
    {
        _markDirty = markDirty;
        InitializeComponent();
        WhitelistGrid.ItemsSource = _whitelist;
        // The allow-list note: once an entry exists, every other address is rejected.
        _whitelist.CollectionChanged += (_, _) => WhitelistNote.IsOpen = _whitelist.Count > 0;
        BlacklistGrid.ItemsSource = _blacklist;
        BlockedGrid.ItemsSource = _blocked;

        // Runtime data, not configuration: re-read every time the page is opened, so the list is
        // current without the user having to press Refresh first.
        IsVisibleChanged += (_, e) => { if ((bool)e.NewValue) LoadBlocked(); };
    }

    internal void LoadFrom(ConfigDocument doc)
    {
        _whitelist.Clear();
        foreach (var e in doc.Access.IpWhitelist)
            _whitelist.Add(new IpEntryRow { Entry = e, Comment = doc.Access.IpWhitelistComments.GetValueOrDefault(e, "") });

        _blacklist.Clear();
        foreach (var e in doc.Access.IpBlacklist)
            _blacklist.Add(new IpEntryRow { Entry = e, Comment = doc.Access.IpBlacklistComments.GetValueOrDefault(e, "") });

        WhitelistNote.IsOpen = _whitelist.Count > 0;
        MaxFailures.Text = doc.IpBlocking.FailureThreshold.ToString();
        WindowMinutes.Text = (doc.IpBlocking.TimeframeSeconds / 60).ToString();
        BlockMinutes.Text = (doc.IpBlocking.BlockDurationSeconds / 60).ToString();
    }

    internal void CollectTo(ConfigDocument doc)
    {
        doc.Access.IpWhitelist         = _whitelist.Select(r => r.Entry).ToList();
        doc.Access.IpWhitelistComments = _whitelist
            .Where(r => !string.IsNullOrEmpty(r.Comment))
            .ToDictionary(r => r.Entry, r => r.Comment);
        doc.Access.IpBlacklist         = _blacklist.Select(r => r.Entry).ToList();
        doc.Access.IpBlacklistComments = _blacklist
            .Where(r => !string.IsNullOrEmpty(r.Comment))
            .ToDictionary(r => r.Entry, r => r.Comment);

        doc.IpBlocking.FailureThreshold = int.TryParse(MaxFailures.Text, out var mf) ? mf : 10;
        doc.IpBlocking.TimeframeSeconds = (int.TryParse(WindowMinutes.Text, out var wm) ? wm : 10) * 60;
        doc.IpBlocking.BlockDurationSeconds = (int.TryParse(BlockMinutes.Text, out var bm) ? bm : 10) * 60;
    }

    // ── Adding from elsewhere ─────────────────────────────────────────────

    /// <summary>
    /// Adds an address the operator picked out of a log entry. Routed through this page rather
    /// than handled at the call site so the entry passes the same dialog, the same validation and
    /// the same duplicate check as one typed here — and so the operator lands on the list they
    /// just changed, where the pending entry is visible and still unsaved.
    /// </summary>
    /// <returns>The list the address went into, or null when the dialog was cancelled.</returns>
    internal string? AddFromLog(string ipAddress, bool blacklist)
    {
        var list = blacklist ? _blacklist : _whitelist;
        var name = blacklist ? "blocked" : "allowed";

        var existing = list.FirstOrDefault(r => r.Entry == ipAddress);
        if (existing is not null)
        {
            // Already covered — select it instead of opening a dialog that could only be
            // dismissed with a duplicate error.
            var grid = blacklist ? BlacklistGrid : WhitelistGrid;
            grid.SelectedItem = existing;
            grid.ScrollIntoView(existing);
            return null;
        }

        var dlg = new IpEntryDialog(
            title: blacklist ? "Block address" : "Allow address",
            description: blacklist
                ? "Connections from blocked addresses are always rejected. The address comes from the log entry. Enter a range "
                  + "to cover the whole network. Applies once you save."
                : "While the allowed list has entries, only these addresses may connect. The address comes from the log entry. "
                  + "Applies once you save.",
            initialEntry: ipAddress,
            extraValidate: v => list.Any(r => r.Entry == v) ? $"{v} is already {name}." : null)
        { Owner = Window.GetWindow(this) };

        if (dlg.ShowDialog() != true) return null;

        var row = new IpEntryRow { Entry = dlg.ResultEntry, Comment = dlg.ResultComment };
        list.Add(row);
        _markDirty();

        var target = blacklist ? BlacklistGrid : WhitelistGrid;
        target.SelectedItem = row;
        target.ScrollIntoView(row);
        return name;
    }

    // ── Whitelist ─────────────────────────────────────────────────────────

    private void AddWhitelist_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new IpEntryDialog(
            title: "Allow address",
            description: "While the allowed list has entries, only these addresses may connect.",
            extraValidate: v => _whitelist.Any(r => r.Entry == v) ? $"{v} is already allowed." : null)
        { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        { _whitelist.Add(new IpEntryRow { Entry = dlg.ResultEntry, Comment = dlg.ResultComment }); _markDirty(); }
    }

    private void EditWhitelist_Click(object sender, RoutedEventArgs e)
    {
        if (ListSelection.Single<IpEntryRow>(sender, WhitelistGrid) is not { } row) return;
        var dlg = new IpEntryDialog(
            title: "Edit allowed address",
            description: "While the allowed list has entries, only these addresses may connect.",
            initialEntry: row.Entry,
            initialComment: row.Comment,
            extraValidate: v => _whitelist.Any(r => r != row && r.Entry == v) ? $"{v} is already allowed." : null)
        { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        { row.Entry = dlg.ResultEntry; row.Comment = dlg.ResultComment; _markDirty(); }
    }

    private void RemoveWhitelist_Click(object sender, RoutedEventArgs e)
    {
        var targets = ListSelection.Targets<IpEntryRow>(sender, WhitelistGrid);
        if (targets.Count == 0) return;
        foreach (var r in targets) _whitelist.Remove(r);
        _markDirty();
    }

    private void Grid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // Only a click on a row: not on the header, the scroll bar or the empty area below.
        if (e.OriginalSource is not DependencyObject source
            || VisualTreeWalk.Ancestor<DataGridRow>(source) is not { } row) return;
        if (sender == WhitelistGrid) EditWhitelist_Click(row, e);
        else if (sender == BlacklistGrid) EditBlacklist_Click(row, e);
    }

    // ── Blacklist ─────────────────────────────────────────────────────────

    private void AddBlacklist_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new IpEntryDialog(
            title: "Block address",
            description: "Connections from blocked addresses are always rejected.",
            extraValidate: v => _blacklist.Any(r => r.Entry == v) ? $"{v} is already blocked." : null)
        { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        { _blacklist.Add(new IpEntryRow { Entry = dlg.ResultEntry, Comment = dlg.ResultComment }); _markDirty(); }
    }

    private void EditBlacklist_Click(object sender, RoutedEventArgs e)
    {
        if (ListSelection.Single<IpEntryRow>(sender, BlacklistGrid) is not { } row) return;
        var dlg = new IpEntryDialog(
            title: "Edit blocked address",
            description: "Connections from blocked addresses are always rejected.",
            initialEntry: row.Entry,
            initialComment: row.Comment,
            extraValidate: v => _blacklist.Any(r => r != row && r.Entry == v) ? $"{v} is already blocked." : null)
        { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() == true)
        { row.Entry = dlg.ResultEntry; row.Comment = dlg.ResultComment; _markDirty(); }
    }

    private void RemoveBlacklist_Click(object sender, RoutedEventArgs e)
    {
        var targets = ListSelection.Targets<IpEntryRow>(sender, BlacklistGrid);
        if (targets.Count == 0) return;
        foreach (var r in targets) _blacklist.Remove(r);
        _markDirty();
    }

    // ── Settings ──────────────────────────────────────────────────────────

    private void AnyField_Changed(object sender, TextChangedEventArgs e) => _markDirty();


    // ── Blocked (runtime) ─────────────────────────────────────────────────

    /// <summary>
    /// Reads the snapshot the running service publishes. Blocking happens in the service process,
    /// and the two only talk through files — so an absent or stale file is the normal way to learn
    /// that nothing is being blocked, not an error.
    /// </summary>
    private void RefreshBlocked_Click(object sender, RoutedEventArgs e) => LoadBlocked();

    internal void LoadBlocked()
    {
        _blocked.Clear();

        var snapshot = BlockedIpSnapshot.TryLoad(BlockedIpSnapshot.FilePath);
        var now = DateTime.UtcNow;

        // Expired entries survive in the file until the next write — and a file left behind by a
        // stopped service would otherwise show blocks that are long gone.
        foreach (var entry in snapshot?.ActiveAt(now) ?? [])
        {
            _blocked.Add(new BlockedIpRow(
                entry.Ip,
                entry.Failures,
                entry.BlockedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
                entry.ExpiresAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")));
        }

        BlockedAgeText.Text = BlockedAgeLabel(snapshot?.WrittenAtUtc, now);

        NoBlockedText.Text = snapshot is null
            ? "No address is blocked right now. The service has not reported any blocks yet."
            : "No address is blocked right now.";
        NoBlockedText.Visibility = _blocked.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// States how current the list is. The service writes only when a block appears or expires, so
    /// "no news" is normal — but the user still has to be able to tell fresh from forgotten.
    /// </summary>
    internal static string BlockedAgeLabel(DateTime? writtenAtUtc, DateTime nowUtc)
    {
        if (writtenAtUtc is null) return "The service has not reported any blocks yet.";

        var age = nowUtc - writtenAtUtc.Value;
        var when = age switch
        {
            { TotalMinutes: < 1 } => "just now",
            { TotalMinutes: < 60 } => $"{(int)age.TotalMinutes} min ago",
            { TotalHours: < 24 } => $"{(int)age.TotalHours} h ago",
            _ => $"{(int)age.TotalDays} d ago",
        };

        return $"Last reported by the service {when}.";
    }

    // ── ISettingsPage ─────────────────────────────────────────────────────

    void ISettingsPage.LoadFrom(ConfigDocument doc) => LoadFrom(doc);
    void ISettingsPage.CollectTo(ConfigDocument doc) => CollectTo(doc);
}

// ── Data models ──────────────────────────────────────────────────────────────

public class IpEntryRow : INotifyPropertyChanged
{
    private string _entry = "";
    private string _comment = "";

    public string Entry { get => _entry; set { _entry = value; OnPropChanged(); OnPropChanged(nameof(Kind)); } }

    /// <summary>Type pill: one address, or a range in CIDR notation.</summary>
    public string Kind => _entry.Contains('/') ? "Range" : "Address";
    public string Comment { get => _comment; set { _comment = value; OnPropChanged(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropChanged([System.Runtime.CompilerServices.CallerMemberName] string? p = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

public record BlockedIpRow(string IpAddress, int Failures, string BlockedAt, string UnblocksAt);
