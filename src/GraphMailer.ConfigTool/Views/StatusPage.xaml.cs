using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Infrastructure.Security;
using static GraphMailer.ConfigTool.Helpers.ServiceControl;

namespace GraphMailer.ConfigTool.Views;

public partial class StatusPage : UserControl
{
    private static string DbPath => Path.Combine(AppPaths.DataDir, "metrics.db");

    private readonly DispatcherTimer _timer;
    private bool _loadInProgress;

    private readonly Func<ConfigDocument>? _currentConfig;

    /// <summary>Raised after the service account was changed, so the recommendations can follow.</summary>
    internal event Action? ServiceAccountChanged;

    /// <param name="currentConfig">
    /// The configuration as last loaded or saved; the service account check reads from it which
    /// certificates and folders the service uses.
    /// </param>
    internal StatusPage(Func<ConfigDocument>? currentConfig = null)
    {
        _currentConfig = currentConfig;
        InitializeComponent();
        LoadData();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => LoadData();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue) { LoadData(); _timer.Start(); }
            else _timer.Stop();
        };
    }

    private async void LoadData()
    {
        // Prevent overlapping refreshes (slow port checks can outlast the 5s interval)
        if (_loadInProgress) return;
        _loadInProgress = true;
        try
        {
            await LoadDataAsync();
        }
        finally
        {
            _loadInProgress = false;
        }
    }

    private async Task LoadDataAsync()
    {
        // ── KPIs from SQLite (fast — keep on background thread) ──────────
        // Since midnight UTC, like the malware tile below.
        var today = new MetricsWindow(DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc));
        var now = DateTime.UtcNow;

        var settings = HealthCheckSettings.From(_currentConfig?.Invoke() ?? new ConfigDocument());
        var queueDir = Path.Combine(settings.MailDir, "queue");

        var (delivered, failed, queued, kpiErr) = await Task.Run(() =>
        {
            long d = 0, f = 0;
            int q = 0;
            bool err = false;
            if (File.Exists(DbPath))
            {
                try
                {
                    using var conn = new SqliteConnection(MetricsDatabase.ConnectionString(DbPath, readOnly: true));
                    conn.Open();
                    d = MetricsQueries.CountEvents(conn, MetricsQueries.Sent, today);
                    f = MetricsQueries.CountEvents(conn, MetricsQueries.Failed, today);
                }
                catch { err = true; }
            }
            try { q = Directory.Exists(queueDir) ? Directory.GetFiles(queueDir, "*.meta.json").Length : 0; }
            catch { }
            return (d, f, q, err);
        });

        if (kpiErr)
        {
            SetTile(KpiDelivered, "ERR", Severity.Critical, "The statistics could not be read.");
            SetTile(KpiFailed, "ERR", Severity.Critical, "The statistics could not be read.");
        }
        else if (!File.Exists(DbPath))
        {
            SetTile(KpiDelivered, "—", Severity.Neutral, "No data yet.");
            SetTile(KpiFailed, "—", Severity.Neutral, "No data yet.");
        }
        else
        {
            SetTile(KpiDelivered, delivered.ToString(), delivered > 0 ? Severity.Success : Severity.Neutral);
            SetTile(KpiFailed, failed.ToString(), failed > 0 ? Severity.Critical : Severity.Neutral);
        }

        SetTile(KpiQueued, queued.ToString(), queued > 0 ? Severity.Informational : Severity.Neutral);

        // Same UTC day as the other KPI cards.
        var malware = await Task.Run(() => ReadMalware(today));
        if (!File.Exists(DbPath))
        {
            SetTile(KpiMalware, "—", Severity.Neutral, "No data yet.");
        }
        else
        {
            // A bare count would read as "we blocked these" even when audit mode delivered every
            // one, so the colour carries the mode. Red only when something actually got through; a blocked finding means the filter
            // did its job, and colouring that as an alarm would train the operator to ignore it.
            // Blue = found and blocked, red = some got through (audit mode); the tooltip says which.
            var (severity, tip) = malware switch
            {
                { Any: false } => (Severity.Neutral, "No malware found since midnight (UTC)."),
                { Audited: 0 } => (Severity.Informational, $"{malware.Blocked} malware found and blocked since midnight (UTC)."),
                { Blocked: 0 } => (Severity.Critical, $"Malware found since midnight (UTC); all {malware.Audited} delivered because scanning is in Audit mode."),
                _ => (Severity.Critical, $"Malware found since midnight (UTC): {malware.Blocked} blocked, {malware.Audited} delivered (Audit mode)."),
            };
            SetTile(KpiMalware, malware.Total.ToString(), severity, tip);
        }

        var (uptimeText, uptimeSub) = await Task.Run(GetServiceUptime);
        bool hasUptime = uptimeSub.StartsWith("since ", StringComparison.Ordinal);
        SetTile(KpiUptime, hasUptime ? uptimeText : "Stopped",
            hasUptime ? Severity.Success : Severity.Neutral,
            hasUptime ? $"Service running {uptimeSub}" : $"Service {uptimeSub}");

        // ── Health rows (slow: sc.exe + TCP connect) — background thread ─
        var healthRows = await Task.Run(() => HealthChecks.Run(settings).ToList());

        // Appended separately: it is the only row that needs the network (an app-only token
        // request), so it must not hold up the ones that answer from disk.
        healthRows.Add(await HealthChecks.CheckGraphPermissionsHealthAsync());
        ShowHealth(healthRows);

        UpdateServiceStatus();
    }

    // ── System health ────────────────────────────────────────────────────

    /// <summary>A row of the problem list or of the folded "checks passed" list.</summary>
    private sealed record HealthItemView(
        string Title, string Name, string Detail, string? Fix, string AreaTitle, string? AreaHeader,
        Severity Severity, string? Target, string? TargetHint)
    {
        public bool IsCritical => Severity == Severity.Critical;
        public bool IsOk => Severity == Severity.Success;
    }

    private void ShowHealth(IReadOnlyList<HealthRow> rows)
    {
        var summary = HealthSummary.Build(rows.Select(r => new HealthCheckResult(r.Component, r.Status, r.Detail)));
        HealthCheckedText.Text = $"checked {DateTime.Now:HH:mm:ss}";

        foreach (var (tile, state) in new[] { HealthReception, HealthDelivery, HealthConfiguration, HealthServer }
                     .Zip(summary.Areas))
        {
            tile.Value = state.StateText;
            tile.Severity = state.Severity;
            tile.SetResourceReference(StatusTile.ValueIconProperty, state.Severity switch
            {
                Severity.Critical => "Icon.Error",
                Severity.Warning => "Icon.Warning",
                Severity.Success => "Icon.Success",
                _ => "Icon.Info",
            });
        }

        HealthProblems.ItemsSource = summary.Problems.Select(p => new HealthItemView(
            p.Headline, p.Name, p.Detail, p.Fix is null ? p.Detail : p.Detail.Length == 0 ? p.Fix : $"{p.Detail}\n{p.Fix}", HealthSummary.AreaTitle(p.Area), null,
            p.Severity, p.Target, TargetHint(p.Target))).ToList();

        HealthArea? lastArea = null;
        var passed = new List<HealthItemView>();
        foreach (var p in summary.Passed)
        {
            passed.Add(new HealthItemView(p.Name, p.Name, p.Detail, null, HealthSummary.AreaTitle(p.Area),
                lastArea == p.Area ? null : HealthSummary.AreaTitle(p.Area), p.Severity, null, null));
            lastArea = p.Area;
        }
        HealthPassedList.ItemsSource = passed;
        int ok = summary.Passed.Count(p => p.Severity == Severity.Success);
        int unknown = summary.Passed.Count - ok;
        HealthPassedTitle.Text = $"{ok} check{(ok == 1 ? "" : "s")} passed"
            + (unknown > 0 ? $", {unknown} not checked" : "");
        HealthPassed.Visibility = summary.Passed.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string? TargetHint(string? target) => target switch
    {
        null => null,
        HealthTargets.ServiceCard => "Go to the service controls above",
        "NavSmtpListeners" => "Open the listeners",
        "NavSmtpCertificate" => "Open the certificate",
        "NavGraphApi" => "Open Graph API",
        HealthTargets.FailedMessages => "Open the failed messages",
        HealthTargets.QueuedMessages => "Open the messages in the queue",
        _ => "Open the page",
    };

    private void Resolve_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not HealthItemView { Target: { } target }) return;
        // Keyboard users land on the first button they can use (Install, Start, …).
        GoTo(target);
    }

    /// <summary>
    /// Malware findings since <paramref name="window"/> began. Zeros when the database cannot be
    /// read: a service that has never scanned anything is the normal case, not an error.
    /// </summary>
    private static MalwareCounts ReadMalware(MetricsWindow window)
    {
        if (!File.Exists(DbPath)) return default;
        try
        {
            using var conn = new SqliteConnection(MetricsDatabase.ConnectionString(DbPath, readOnly: true));
            conn.Open();
            return MetricsQueries.MalwareDetections(conn, window);
        }
        catch (Exception)
        {
            return default;
        }
    }

    // ── Service Control ──────────────────────────────────────────────────
    // sc.exe invocation and queryex parsing live in Helpers.ServiceControl
    // (imported via "using static"), shared with the MainWindow status poller.
    private const string SvcName = ServiceName;

    private void UpdateServiceStatus()
    {
        var (state, exists) = QueryServiceState();
        bool running = state == "RUNNING";

        SvcStatusBadge.Text = state switch
        {
            "RUNNING" => "Running",
            "STOPPED" => "Stopped",
            "START_PENDING" => "Starting\u2026",
            "STOP_PENDING" => "Stopping\u2026",
            "Not Installed" => "Not Installed",
            "Pending Deletion" => "Pending Deletion",
            _ => state,
        };

        SvcStatusBadge.Severity = state switch
        {
            "RUNNING" => Severity.Success,
            "STOPPED" => Severity.Critical,
            "Not Installed" => Severity.Neutral,
            _ => Severity.Warning,
        };

        BtnStart.IsEnabled = !running && exists;
        BtnStop.IsEnabled = running;
        BtnRestart.IsEnabled = running;
        BtnInstall.IsEnabled = !exists;
        BtnUninstall.IsEnabled = exists;
        UpdateServiceAccount(exists);
        ShowSetup(exists, running);
    }

    // ── Get started ──────────────────────────────────────────────────────

    /// <summary>A step of the "Get started" card; the first open step gets the accent button.</summary>
    private sealed record SetupItemView(string Header, string Detail, bool Done, bool IsNext, string Target);

    private void ShowSetup(bool serviceInstalled, bool serviceRunning)
    {
        var steps = FirstSetup.Build(_currentConfig?.Invoke() ?? new ConfigDocument(), serviceInstalled, serviceRunning);
        if (!FirstSetup.AnyOpen(steps))
        {
            SetupSection.Visibility = Visibility.Collapsed;
            SetupList.ItemsSource = null;
            return;
        }
        var next = steps.First(s => !s.Done);
        var items = steps.Select((s, i) => new SetupItemView($"{i + 1}. {s.Title}", s.Detail, s.Done, ReferenceEquals(s, next), s.Target)).ToList();
        // Refreshed every 5 seconds: only rebind when something changed, so keyboard focus stays.
        if (SetupList.ItemsSource is not List<SetupItemView> shown || !shown.SequenceEqual(items))
            SetupList.ItemsSource = items;
        SetupSection.Visibility = Visibility.Visible;
    }

    private void KpiFailed_Click(object sender, RoutedEventArgs e) => GoTo(HealthTargets.FailedMessages);

    private void SetUp_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SetupItemView { Target: var target }) return;
        GoTo(target);
    }

    /// <summary>Opens a page, or for the service card scrolls to it and focuses its first usable button.</summary>
    private void GoTo(string target)
    {
        if (target == HealthTargets.ServiceCard)
        {
            ServiceCard.BringIntoView();
            VisualTreeWalk.Descendants<Button>(ServiceCard).FirstOrDefault(b => b.IsEnabled && b.IsVisible)?.Focus();
            return;
        }
        (Window.GetWindow(this) as MainWindow)?.OpenNavItem(target);
    }

    // ── Service account ──────────────────────────────────────────────────

    private bool _accountSwitchRunning;

    private void UpdateServiceAccount(bool serviceExists)
    {
        if (_accountSwitchRunning) return;

        var objectName = ServiceAccount.ReadObjectName();
        var kind = ServiceAccount.Classify(objectName);
        ServiceAccountCard.Visibility = serviceExists && kind != ServiceAccountKind.Unknown
            ? Visibility.Visible : Visibility.Collapsed;

        ServiceAccountText.Text = kind switch
        {
            ServiceAccountKind.LocalSystem =>
                "The service runs as LocalSystem, the account with full control over this server. " +
                "Under its own account it may only reach GraphMailer's data, keys and certificates.",
            ServiceAccountKind.Virtual =>
                $"The service runs under its own account ({ServiceAccount.VirtualAccountName}), which may only reach " +
                "GraphMailer's data, keys and certificates.",
            _ => $"The service runs as {objectName}. This account was set outside GraphMailer and is left as it is.",
        };
        BtnServiceAccount.Content = kind == ServiceAccountKind.Virtual ? "Back to LocalSystem\u2026" : "Use its own account\u2026";
        BtnServiceAccount.Visibility = kind is ServiceAccountKind.LocalSystem or ServiceAccountKind.Virtual
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void BtnServiceAccount_Click(object sender, RoutedEventArgs e)
    {
        var previous = ServiceAccount.Read();
        if (previous is not (ServiceAccountKind.LocalSystem or ServiceAccountKind.Virtual)) return;
        var target = previous == ServiceAccountKind.Virtual ? ServiceAccountKind.LocalSystem : ServiceAccountKind.Virtual;

        try
        {
            _accountSwitchRunning = true;
            SetSvcButtons(false);
            BtnServiceAccount.IsEnabled = false;

            string question;
            if (target == ServiceAccountKind.Virtual)
            {
                ShowFeedback("Checking what the service needs\u2026");
                var doc = _currentConfig?.Invoke() ?? new ConfigDocument();
                var items = await Task.Run(() => ServiceAccountReadiness.Prepare(doc));
                var report = ServiceAccountReadiness.Format(items);
                ConfigToolLog.Info("ServiceAccount", "Readiness: " + report.Replace(Environment.NewLine, " | "));
                ShowFeedback(string.Empty);

                if (!ServiceAccountReadiness.CanSwitch(items))
                {
                    AppMessage.Show(
                        "The service cannot run under its own account yet:\n\n" + report +
                        "\n\nNothing was changed about the service.",
                        "Service account", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                question =
                    "The service will be stopped, set to run as " + ServiceAccount.VirtualAccountName + " and started again. " +
                    "Mail reception is interrupted for about half a minute.\n\n" + report +
                    "\n\nIf the service does not start under the new account, it is set back to LocalSystem automatically.";
            }
            else
            {
                question =
                    "The service will be stopped, set to run as LocalSystem and started again. " +
                    "Mail reception is interrupted for about half a minute.\n\n" +
                    "LocalSystem has full control over this server.";
            }

            if (AppMessage.Show(question, "Change the service account?", MessageBoxButton.OKCancel, MessageBoxImage.Warning,
                    labels: new MessageLabels("Change account"))
                != MessageBoxResult.OK)
                return;

            ShowFeedback("Changing the service account\u2026");
            var result = await Task.Run(() => ServiceAccountSwitch.Run(new ScServiceAccountBackend(), target, previous));
            ConfigToolLog.Info("ServiceAccount",
                $"Switch {previous} \u2192 {target}: succeeded={result.Succeeded}, reverted={result.Reverted}, running={result.RunningAgain}");
            ShowFeedback(
                result.Succeeded ? result.Message : result.Message + " The details are in the Configuration Tool log.",
                isError: !result.Succeeded);
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("StatusPage", ex, "Changing the service account failed");
            ShowFeedback($"Unexpected error: {ex.Message}", true);
        }
        finally
        {
            _accountSwitchRunning = false;
            BtnServiceAccount.IsEnabled = true;
            UpdateServiceStatus();
            ServiceAccountChanged?.Invoke();
        }
    }

    private static string PollForState(string successState, string failState, int seconds)
    {
        for (int i = 0; i < seconds * 2; i++)
        {
            Thread.Sleep(500);
            var (s, _) = QueryServiceState();
            if (s == successState || s == failState) return s;
        }
        return QueryServiceState().state;
    }

    private static (string text, string sub) GetServiceUptime()
    {
        try
        {
            // sc.exe queryex gives us the PID when the service is RUNNING
            var (state, _, pid) = Query();
            if (state != "RUNNING") return ("—", "service stopped");
            if (pid == 0) return ("—", "not running");

            using var proc = Process.GetProcessById((int)pid);
            var elapsed = DateTime.Now - proc.StartTime;

            string text = elapsed.TotalDays >= 1
                ? $"{(int)elapsed.TotalDays}d {elapsed.Hours}h"
                : elapsed.TotalHours >= 1
                    ? $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m"
                    : $"{elapsed.Minutes}m {elapsed.Seconds}s";

            string sub = $"since {proc.StartTime:yyyy-MM-dd HH:mm}";
            return (text, sub);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return ("—", "start time unknown");
        }
        catch
        {
            return ("—", "service stopped");
        }
    }

    private static (string state, bool exists) QueryServiceState()
    {
        var (state, exists, _) = Query();
        return (state, exists);
    }

    private void SetSvcButtons(bool enabled) =>
        BtnStart.IsEnabled = BtnStop.IsEnabled = BtnRestart.IsEnabled =
        BtnInstall.IsEnabled = BtnUninstall.IsEnabled = enabled;

    private void ShowFeedback(string msg, bool isError = false)
    {
        if (string.IsNullOrEmpty(msg))
        {
            SvcFeedback.IsOpen = false;
            return;
        }
        SvcFeedback.Show(isError ? Severity.Critical : Severity.Informational, string.Empty, msg);
    }

    /// <summary>One Today tile: value, colour (stripe + value) and, when given, a new tooltip.</summary>
    private static void SetTile(StatusTile tile, string value, Severity severity, string? toolTip = null)
    {
        tile.Value = value;
        tile.Severity = severity;
        if (toolTip is not null) tile.ToolTip = toolTip;
    }

    private async void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetSvcButtons(false);
            ShowFeedback("Starting service\u2026");
            var (scOut, scExit) = await Task.Run(() => RunSc($"start \"{SvcName}\""));
            if (scExit != 0 && scExit != 1053)
            {
                ShowFeedback($"Start failed (exit {scExit}):\n{scOut.Trim()}", true);
                UpdateServiceStatus();
                return;
            }
            ShowFeedback("Waiting for service\u2026");
            var state = await Task.Run(() => PollForState("RUNNING", "STOPPED", 15));
            ShowFeedback(state == "RUNNING" ? "Service started." : "Service did not start. " + StartFailureHint(), state != "RUNNING");
            UpdateServiceStatus();
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("StatusPage", ex, "Service start failed");
            ShowFeedback($"Unexpected error: {ex.Message}", true);
            UpdateServiceStatus();
        }
    }

    /// <summary>
    /// A framework-dependent service exe cannot start without the .NET runtime \u2014
    /// point straight at the cause instead of the generic "check the log".
    /// </summary>
    private static string StartFailureHint()
        => DotNetRuntimeCheck.IsServiceRuntimeInstalled()
            ? "Check the log file for errors."
            : DotNetRuntimeCheck.MissingRuntimeHint;

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            SetSvcButtons(false);
            ShowFeedback("Stopping service\u2026");
            var (scOut, exit) = await Task.Run(() => RunSc($"stop \"{SvcName}\""));
            ShowFeedback(exit == 0 ? "Service stopped." : $"Stop failed (exit {exit}):\n{scOut.Trim()}", exit != 0);
            UpdateServiceStatus();
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("StatusPage", ex, "Service stop failed");
            ShowFeedback($"Unexpected error: {ex.Message}", true);
            UpdateServiceStatus();
        }
    }

    private async void BtnRestart_Click(object sender, RoutedEventArgs e)
    {
        // Every step is its own sc.exe call and none of them throws, so a restart that ends with
        // the service down would otherwise leave nothing to go on. The steps go to the ConfigTool
        // log; the operator gets the one sentence that says which stage failed.
        var trace = new List<string>();
        void Step(string text)
        {
            trace.Add(text);
            ConfigToolLog.Info("StatusPage", "Restart: " + text);
        }

        void Report(string message)
        {
            ShowFeedback(message + " The details are in the Configuration Tool log.", true);
            UpdateServiceStatus();
        }

        try
        {
            SetSvcButtons(false);
            ShowFeedback("Stopping service\u2026");

            // The PID has to be taken while the service is still running: it is the only way to
            // tell when the old process is really gone, and that is what the new one waits for.
            var (beforeState, _, pid) = ServiceControl.Query();
            Step($"begin, state={beforeState}, pid={pid}");

            var (stopOut, stopExit) = await Task.Run(() => RunSc($"stop \"{SvcName}\""));
            Step($"sc stop \u2192 exit {stopExit}; {Condense(stopOut)}");
            if (!ServiceControl.IsStopAccepted(stopExit))
            {
                Report($"Restart failed \u2014 the service could not be stopped (exit {stopExit}).");
                return;
            }

            var stopped = await Task.Run(() => WaitForStopped(30));
            Step($"waited for stop \u2192 state={stopped}");
            if (stopped != "STOPPED")
            {
                Report($"Restart failed \u2014 the service did not stop (state: {stopped}). It was left as it is.");
                return;
            }

            var exited = await Task.Run(() => WaitForProcessExit(pid, 60));
            Step($"waited for pid {pid} to exit \u2192 {(exited ? "gone" : "still running")}");

            ShowFeedback("Starting service\u2026");
            var (startOut, startExit) = await Task.Run(StartAfterStop);
            Step($"sc start \u2192 exit {startExit}; {Condense(startOut)}");
            if (!ServiceControl.IsStartAccepted(startExit))
            {
                Report($"The service was stopped but could not be started again (exit {startExit}).");
                return;
            }

            var state = await Task.Run(() => PollForState("RUNNING", "STOPPED", 15));
            Step($"waited for start \u2192 state={state}");

            if (state == "RUNNING")
            {
                ShowFeedback("Service restarted.");
                UpdateServiceStatus();
                return;
            }

            Report("The service was stopped but did not come back up. " + StartFailureHint());
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("StatusPage", ex,
                "Service restart failed after: " + string.Join(" | ", trace));
            ShowFeedback($"Unexpected error: {ex.Message}", true);
            UpdateServiceStatus();
        }
    }

    /// <summary>sc.exe output as a single line, so a trace step stays one line.</summary>
    private static string Condense(string output)
    {
        var text = string.Join(" ", output.Split('\n', '\r')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0));
        return text.Length == 0 ? "(no output)" : text;
    }

    /// <summary>
    /// Waits until the service reports STOPPED.
    ///
    /// Deliberately not <see cref="PollForState"/>: that one also returns on a "failure" state, and
    /// the only sensible failure state here would be RUNNING \u2014 which is exactly what the service
    /// still reports in the moment between accepting the stop and beginning to shut down. Treating
    /// it as failure aborts the restart right after the stop request, leaving the service down.
    /// RUNNING \u2192 STOP_PENDING \u2192 STOPPED all have to be waited through.
    /// </summary>
    /// <summary>
    /// Waits until the service's old process is really gone. Returns false on timeout.
    ///
    /// Windows reports STOPPED as soon as the service says it has shut down, but the process lives
    /// on for a moment afterwards — long enough to finish the "service stopping" admin mail, for
    /// one. GraphMailer takes a machine-wide single-instance lock before it can log anything, so a
    /// start into that window produces a process that blocks on the lock, never reaches the SCM,
    /// and leaves no trace whatsoever in the service log. The wait for the PID is what closes it.
    /// </summary>
    private static bool WaitForProcessExit(uint pid, int seconds)
    {
        if (pid == 0) return true;   // service was not running; nothing to wait for

        for (int i = 0; i < seconds * 4; i++)
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                if (process.HasExited) return true;
            }
            catch (ArgumentException)
            {
                return true;   // no such process — it is gone
            }
            catch (InvalidOperationException)
            {
                return true;   // exited between the lookup and the check
            }

            Thread.Sleep(250);
        }

        return false;
    }

    private static string WaitForStopped(int seconds)
    {
        for (int i = 0; i < seconds * 2; i++)
        {
            Thread.Sleep(500);
            var (state, _) = QueryServiceState();
            if (state is "STOPPED" or "Not Installed") return state;
        }
        return QueryServiceState().state;
    }

    /// <summary>
    /// Starts the service after a stop, retrying once on "already running".
    ///
    /// The SCM reports STOPPED as soon as the service has accepted the stop, which can be a moment
    /// before its process is actually gone. Starting into that window fails with
    /// ERROR_SERVICE_ALREADY_RUNNING \u2014 a race, not a real conflict, so give it a breath first and
    /// retry once if it happens anyway.
    /// </summary>
    private static (string Output, int ExitCode) StartAfterStop()
    {
        Thread.Sleep(1000);

        var result = RunSc($"start \"{SvcName}\"");
        if (result.ExitCode != ServiceControl.ErrorServiceAlreadyRunning) return result;

        ConfigToolLog.Info("StatusPage",
            $"Restart: first start returned {result.ExitCode} (already running) — retrying once");
        Thread.Sleep(2000);
        return RunSc($"start \"{SvcName}\"");
    }

    private async void BtnInstall_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // GraphMailer.exe must sit next to this executable (same build output folder)
            var svcExe = Path.Combine(AppContext.BaseDirectory, "GraphMailer.exe");

            if (!File.Exists(svcExe))
            {
                ShowFeedback($"GraphMailer.exe was not found in:\n{AppContext.BaseDirectory}\n\nRun the GraphMailer setup again.", true);
                return;
            }
            if (!DotNetRuntimeCheck.IsServiceRuntimeInstalled())
            {
                ShowFeedback("Cannot install the service: " + DotNetRuntimeCheck.MissingRuntimeHint, true);
                return;
            }
            SetSvcButtons(false);
            ShowFeedback("Installing service\u2026");
            var (phase, code, scMsg) = await Task.Run<(string phase, int code, string scMsg)>(() =>
            {
                var (createOut, createExit) = RunSc(ServiceRegistration.CreateArguments(svcExe));
                if (createExit != 0) return ("install_failed", createExit, createOut);
                RunSc(ServiceRegistration.DescriptionArguments);
                RunSc(ServiceRegistration.RecoveryArguments);
                var (startOut, startExit) = RunSc($"start \"{SvcName}\"");
                if (startExit != 0 && startExit != 1053) return ("start_failed", startExit, startOut);
                return ("starting", 0, "");
            });
            if (phase == "install_failed") { ShowFeedback($"Install failed (exit {code}):\n{scMsg.Trim()}", true); UpdateServiceStatus(); return; }
            if (phase == "start_failed") { ShowFeedback($"Installed, but start failed (exit {code}):\n{scMsg.Trim()}", true); UpdateServiceStatus(); return; }
            ShowFeedback("Waiting for service\u2026");
            var state = await Task.Run(() => PollForState("RUNNING", "STOPPED", 15));
            ShowFeedback(state == "RUNNING" ? "Service installed and started." : "Installed, but service did not start. " + StartFailureHint(), state != "RUNNING");
            UpdateServiceStatus();
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("StatusPage", ex, "Service install failed");
            ShowFeedback($"Unexpected error: {ex.Message}", true);
            UpdateServiceStatus();
        }
    }

    private async void BtnUninstall_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AppMessage.Show(
                "The GraphMailer service is stopped and removed. No mail is received until it is installed again.",
                "Uninstall the Windows service?",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning, labels: new MessageLabels("Uninstall", "Cancel")) != MessageBoxResult.Yes)
                return;
            SetSvcButtons(false);
            _timer.Stop();
            ShowFeedback("Uninstalling service\u2026");
            var (scOut, exit) = await Task.Run(() =>
            {
                RunSc($"stop \"{SvcName}\"");
                Thread.Sleep(1500);
                return RunSc($"delete \"{SvcName}\"");
            });
            if (exit != 0)
            {
                ShowFeedback($"Uninstall failed (exit {exit}):\n{scOut.Trim()}", true);
                _timer.Start();
                UpdateServiceStatus();
                return;
            }
            // sc delete succeeded — stop polling sc query for 3 s so the pending-deletion
            // handle can close and the service entry disappears from SCM.
            ShowFeedback("Waiting for service entry to be removed\u2026");
            await Task.Delay(3000);
            _timer.Start();
            var (finalState, _) = QueryServiceState();
            if (finalState == "Not Installed")
                ShowFeedback("Service removed.");
            else
                ShowFeedback("The service is marked for removal. Windows removes it after the next restart.", true);
            UpdateServiceStatus();
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("StatusPage", ex, "Service uninstall failed");
            ShowFeedback($"Unexpected error: {ex.Message}", true);
            _timer.Start();
            UpdateServiceStatus();
        }
    }
}
