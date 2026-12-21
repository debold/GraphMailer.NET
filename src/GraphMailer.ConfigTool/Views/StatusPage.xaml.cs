using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using GraphMailer.ConfigTool.Controls;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Services;
using GraphMailer.Service.Configuration;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Infrastructure.Config;
using GraphMailer.Service.Infrastructure.Encryption;
using GraphMailer.Service.Infrastructure.Metrics;
using GraphMailer.Service.Services;
using GraphMailer.Service.Infrastructure.Security;
using static GraphMailer.ConfigTool.Helpers.ServiceControl;

namespace GraphMailer.ConfigTool.Views;

public partial class StatusPage : UserControl
{
    private static string DbPath => Path.Combine(AppPaths.DataDir, "metrics.db");
    private static string QueueDir => Path.Combine(AppPaths.MailDir, "queue");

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
        var today = DateTime.UtcNow.Date.ToString("O");
        var now = DateTime.UtcNow;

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
                    d = QueryScalar(conn, "SELECT COUNT(*) FROM email_events WHERE event_type='sent'   AND occurred_at >= $d", today);
                    f = QueryScalar(conn, "SELECT COUNT(*) FROM email_events WHERE event_type='failed' AND occurred_at >= $d", today);
                }
                catch { err = true; }
            }
            try { q = Directory.Exists(QueueDir) ? Directory.GetFiles(QueueDir, "*.meta.json").Length : 0; }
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
        var malware = await Task.Run(() => MalwareStatsReader.Read(DbPath, DateTime.UtcNow.Date));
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
        var healthRows = await Task.Run(() => BuildHealthRows().ToList());

        // Appended separately: it is the only row that needs the network (an app-only token
        // request), so it must not hold up the ones that answer from disk.
        healthRows.Add(await CheckGraphPermissionsHealthAsync());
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
        "NavMessages" => "Open Messages",
        _ => "Open the page",
    };

    private void Resolve_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not HealthItemView { Target: { } target }) return;
        if (target == HealthTargets.ServiceCard)
        {
            ServiceCard.BringIntoView();
            // Keyboard users land on the first button they can use (Install, Start, …).
            VisualTreeWalk.Descendants<Button>(ServiceCard).FirstOrDefault(b => b.IsEnabled && b.IsVisible)?.Focus();
            return;
        }
        (Window.GetWindow(this) as MainWindow)?.OpenNavItem(target);
    }

    private static long QueryScalar(SqliteConnection conn, string sql, string param)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$d", param);
        var result = cmd.ExecuteScalar();
        return result is long l ? l : 0;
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
                var (createOut, createExit) = RunSc($"create \"{SvcName}\" binPath= \"{svcExe}\" start= auto DisplayName= \"GraphMailer SMTP Relay\"");
                if (createExit != 0) return ("install_failed", createExit, createOut);
                RunSc($"description \"{SvcName}\" \"Receives mail over SMTP and delivers it through Microsoft Graph.\"");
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

    private static IEnumerable<HealthRow> BuildHealthRows()
    {
        var now = DateTime.UtcNow;
        var checkTime = now.ToLocalTime().ToString("HH:mm:ss");
        // Query service state once and share it with checks that need it
        var (svcState, _) = QueryServiceState();
        return
        [
            CheckSmtpServiceHealth(svcState, checkTime),
            CheckSecretsHealth(checkTime),
            CheckCertHealth(checkTime),
            CheckPortsHealth(svcState, checkTime),
            CheckDiskHealth(checkTime),
            CheckQueueHealth(checkTime),
            CheckGraphApiHealth(now, checkTime),
        ];
    }

    private static HealthRow CheckSmtpServiceHealth(string svcState, string checkTime)
    {
        return svcState switch
        {
            "RUNNING" => new HealthRow("SMTP Service", "OK", "Running", checkTime),
            "Not Installed" => new HealthRow("SMTP Service", "Error", "Not installed", checkTime),
            _ => new HealthRow("SMTP Service", "Warning", svcState, checkTime),
        };
    }

    private const string SecretsComponent = "Config Secrets";

    // Config protector shares the service's Data Protection key ring; build it once.
    private static IDataProtector? _configProtector;
    private static bool _configProtectorTried;

    private static IDataProtector? GetConfigProtector()
    {
        if (_configProtectorTried) return _configProtector;
        _configProtectorTried = true;
        try
        {
            _configProtector = DataProtectionExtensions.BuildConfigProtector();
        }
        catch
        {
            _configProtector = null; // registry/key ring not accessible
        }
        return _configProtector;
    }

    /// <summary>
    /// Verifies that every <c>ENC[...]</c> value in graphmailer.json can be decrypted with the
    /// current Data Protection key ring. Runs independently of the service, so an operator can
    /// spot a key-ring/config mismatch (e.g. after a restore) before the service is even started.
    /// </summary>
    private static HealthRow CheckSecretsHealth(string checkTime)
    {
        try
        {
            if (!File.Exists(AppPaths.ConfigFilePath))
                return new HealthRow(SecretsComponent, "Unknown", "No configuration file", checkTime);

            var protector = GetConfigProtector();
            if (protector is null)
                return new HealthRow(SecretsComponent, "Unknown", "Data Protection key ring not accessible", checkTime);

            var json = File.ReadAllText(AppPaths.ConfigFilePath);

            SecretIntegrityChecker.SecretScanResult scan;
            try
            {
                scan = SecretIntegrityChecker.Scan(json, protector);
            }
            catch (JsonException)
            {
                return new HealthRow(SecretsComponent, "Unknown", "Configuration is not valid JSON", checkTime);
            }

            if (scan.TotalEncrypted == 0)
                return new HealthRow(SecretsComponent, "Unknown", "No encrypted secrets configured", checkTime);

            if (scan.Undecryptable.Count == 0)
                return new HealthRow(SecretsComponent, "OK",
                    $"{scan.TotalEncrypted} encrypted secret(s) decryptable", checkTime);

            return new HealthRow(SecretsComponent, "Error",
                "Cannot decrypt: " + string.Join(", ", scan.Undecryptable), checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Secrets health check failed");
            return new HealthRow(SecretsComponent, "Unknown", ex.Message, checkTime);
        }
    }

    private static HealthRow CheckCertHealth(string checkTime)
    {
        try
        {
            string? subjectName = null;
            if (File.Exists(AppPaths.ConfigFilePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.ConfigFilePath));
                if (doc.RootElement.TryGetProperty("Certificate", out var certSec) &&
                    certSec.TryGetProperty("SubjectName", out var sn))
                    subjectName = sn.GetString();
            }

            if (string.IsNullOrEmpty(subjectName))
                return new HealthRow("TLS Certificate", "Unknown", "SubjectName not configured", checkTime);

            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadOnly);
            var cert = store.Certificates
                .Cast<X509Certificate2>()
                .Where(c => c.Subject.Contains(subjectName, StringComparison.OrdinalIgnoreCase)
                         || c.GetNameInfo(X509NameType.DnsName, false)
                              .Contains(subjectName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.NotAfter)
                .FirstOrDefault();

            if (cert is null)
                return new HealthRow("TLS Certificate", "Error", $"No cert found for '{subjectName}'", checkTime);

            var daysLeft = (cert.NotAfter.ToUniversalTime() - DateTime.UtcNow).TotalDays;
            var detail = $"{subjectName} — expires {cert.NotAfter:yyyy-MM-dd} ({(int)daysLeft}d)";
            return daysLeft < 0 ? new HealthRow("TLS Certificate", "Error", "EXPIRED: " + detail, checkTime)
                 : daysLeft < 14 ? new HealthRow("TLS Certificate", "Warning", detail, checkTime)
                                 : new HealthRow("TLS Certificate", "OK", detail, checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "TLS certificate health check failed");
            return new HealthRow("TLS Certificate", "Unknown", ex.Message, checkTime);
        }
    }

    private static HealthRow CheckPortsHealth(string svcState, string checkTime)
    {
        try
        {
            // Read SMTP server ports from graphmailer.json
            var ports = new List<(int port, string name)>();
            if (File.Exists(AppPaths.ConfigFilePath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(AppPaths.ConfigFilePath));
                if (doc.RootElement.TryGetProperty("Servers", out var servers) &&
                    servers.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in servers.EnumerateArray())
                    {
                        var port = entry.TryGetProperty("Port", out var p) ? p.GetInt32() : 2525;
                        var name = entry.TryGetProperty("Name", out var n) ? n.GetString() ?? "SMTP" : "SMTP";
                        ports.Add((port, name));
                    }
                }
            }

            if (ports.Count == 0)
            {
                // Fall back to appsettings.json (bundled defaults next to the service exe)
                var appSettings = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
                if (File.Exists(appSettings))
                {
                    using var doc2 = JsonDocument.Parse(File.ReadAllText(appSettings));
                    if (doc2.RootElement.TryGetProperty("Servers", out var servers2) &&
                        servers2.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var entry in servers2.EnumerateArray())
                        {
                            var port = entry.TryGetProperty("Port", out var p) ? p.GetInt32() : 2525;
                            var name = entry.TryGetProperty("Name", out var n) ? n.GetString() ?? "SMTP" : "SMTP";
                            ports.Add((port, name));
                        }
                    }
                }
            }

            if (ports.Count == 0)
                return new HealthRow("SMTP Ports", "Unknown", "No SMTP servers configured", checkTime);

            var results = new List<string>();
            bool anyFailed = false;
            bool anyConflict = false;

            // Resolve port → owning process name via netstat + Process.GetProcessById.
            // IPGlobalProperties.GetActiveTcpListeners() only gives endpoints, not PIDs,
            // so we parse "netstat -ano" (no extra packages, no P/Invoke).
            var portOwner = GetListeningPortOwners();

            bool serviceRunning = svcState == "RUNNING";

            foreach (var (port, name) in ports)
            {
                if (portOwner.TryGetValue(port, out var ownerName))
                {
                    bool ownedByUs = ownerName.Equals("GraphMailer", StringComparison.OrdinalIgnoreCase);
                    if (ownedByUs)
                        results.Add($"{name}:{port} OK");
                    else
                    {
                        results.Add($"{name}:{port} occupied by '{ownerName}'");
                        anyConflict = true;
                    }
                }
                else
                {
                    results.Add($"{name}:{port} not listening");
                    anyFailed = true;
                }
            }

            var detail = string.Join(", ", results);
            if (anyConflict)
                return new HealthRow("SMTP Ports", "Warning", detail, checkTime);
            // If service is not running, port being down is expected — show Warning not Error
            if (anyFailed && !serviceRunning)
                return new HealthRow("SMTP Ports", "Warning", detail + " (service stopped)", checkTime);
            return anyFailed
                ? new HealthRow("SMTP Ports", "Error", detail, checkTime)
                : new HealthRow("SMTP Ports", "OK", detail, checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "SMTP ports health check failed");
            return new HealthRow("SMTP Ports", "Unknown", ex.Message, checkTime);
        }
    }

    /// <summary>
    /// Returns a dictionary mapping TCP LISTEN port → owning process name.
    /// Uses P/Invoke <c>GetExtendedTcpTable</c> (iphlpapi.dll) — locale-independent,
    /// no text parsing, no child process, no external package.
    /// Falls back to an empty dictionary on any error.
    /// </summary>
    private static Dictionary<int, string> GetListeningPortOwners()
    {
        var result = new Dictionary<int, string>();
        try
        {
            // TCP_TABLE_OWNER_PID_LISTENER = 3  →  only LISTEN rows + PID
            const int AF_INET = 2;
            const int tableClass = 3;

            // Size probe: with no buffer the call is expected to fail (ERROR_INSUFFICIENT_BUFFER)
            // and only fills bufLen. The real call below checks its result.
            int bufLen = 0;
            _ = NativeMethods.GetExtendedTcpTable(IntPtr.Zero, ref bufLen, false, AF_INET, tableClass, 0);
            if (bufLen <= 0)
                return result;

            var buf = System.Runtime.InteropServices.Marshal.AllocHGlobal(bufLen);
            try
            {
                if (NativeMethods.GetExtendedTcpTable(buf, ref bufLen, false, AF_INET, tableClass, 0) != 0)
                    return result;

                int rowCount = System.Runtime.InteropServices.Marshal.ReadInt32(buf);
                int offset = 4; // skip dwNumEntries

                for (int i = 0; i < rowCount; i++)
                {
                    // MIB_TCPROW_OWNER_PID: dwState(4) + dwLocalAddr(4) + dwLocalPort(4) + dwRemoteAddr(4) + dwRemotePort(4) + dwOwningPid(4)
                    int localPortNetOrder = System.Runtime.InteropServices.Marshal.ReadInt32(buf, offset + 8);
                    int pid = System.Runtime.InteropServices.Marshal.ReadInt32(buf, offset + 20);
                    offset += 24;

                    // Port is stored as a DWORD in network byte order in the low 16 bits
                    // e.g. port 25 (0x0019) is stored as bytes 0x19,0x00,0x00,0x00 → ReadInt32 = 0x1900
                    int port = System.Net.IPAddress.NetworkToHostOrder((short)(localPortNetOrder & 0xFFFF)) & 0xFFFF;
                    if (result.ContainsKey(port)) continue;

                    try { result[port] = Process.GetProcessById(pid).ProcessName; }
                    catch { result[port] = $"PID {pid}"; }
                }
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(buf);
            }
        }
        catch { /* best-effort */ }
        return result;
    }

    private static class NativeMethods
    {
        /// <summary>
        /// <c>iphlpapi.dll</c> is not a KnownDLL, so the default probing order would search the
        /// application directory first — a planted copy would load into this elevated process.
        /// Pinned to <c>System32</c>.
        /// </summary>
        [System.Runtime.InteropServices.DllImport("iphlpapi.dll", SetLastError = true)]
        [System.Runtime.InteropServices.DefaultDllImportSearchPaths(
            System.Runtime.InteropServices.DllImportSearchPath.System32)]
        internal static extern uint GetExtendedTcpTable(
            IntPtr pTcpTable, ref int dwOutBufLen, bool sort,
            int ipVersion, int tableClass, int reserved);
    }

    private static HealthRow CheckDiskHealth(string checkTime)
    {
        try
        {
            var dir = Directory.Exists(AppPaths.MailDir) ? AppPaths.MailDir : AppPaths.BaseDir;
            var root = Path.GetPathRoot(Path.GetFullPath(dir)) ?? dir;
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
                return new HealthRow("Disk Space", "Warning", $"Drive {root} not ready", checkTime);

            var freePct = drive.AvailableFreeSpace * 100.0 / drive.TotalSize;
            var freeGb = drive.AvailableFreeSpace / 1_073_741_824.0;
            var detail = $"{freeGb:F1} GB free ({freePct:F1}%) on {root}";
            return freePct < 5 ? new HealthRow("Disk Space", "Error", detail, checkTime)
                 : freePct < 10 ? new HealthRow("Disk Space", "Warning", detail, checkTime)
                                : new HealthRow("Disk Space", "OK", detail, checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Disk space health check failed");
            return new HealthRow("Disk Space", "Unknown", ex.Message, checkTime);
        }
    }

    private static HealthRow CheckQueueHealth(string checkTime)
    {
        try
        {
            var queueDir = Path.Combine(AppPaths.MailDir, "queue");
            var failedDir = Path.Combine(AppPaths.MailDir, "failed");
            var queued = Directory.Exists(queueDir) ? Directory.GetFiles(queueDir, "*.meta.json").Length : 0;
            var failed = Directory.Exists(failedDir) ? Directory.GetFiles(failedDir, "*.meta.json").Length : 0;
            var detail = $"{queued} queued, {failed} failed";
            return failed > 0
                ? new HealthRow("Mail Queue", "Warning", detail, checkTime)
                : new HealthRow("Mail Queue", "OK", detail, checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Mail queue health check failed");
            return new HealthRow("Mail Queue", "Unknown", ex.Message, checkTime);
        }
    }

    private static HealthRow CheckGraphApiHealth(DateTime now, string checkTime)
    {
        try
        {
            if (!File.Exists(DbPath))
                return new HealthRow("Graph API", "Unknown", "No delivery data", checkTime);

            using var conn = new SqliteConnection(MetricsDatabase.ConnectionString(DbPath, readOnly: true));
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT MAX(occurred_at) FROM email_events WHERE event_type='sent'";
            var result = cmd.ExecuteScalar();

            if (result is null or DBNull)
                return new HealthRow("Graph API", "Unknown", "No deliveries recorded", checkTime);

            var lastSent = DateTime.Parse((string)result, null,
                System.Globalization.DateTimeStyles.RoundtripKind);
            var ago = now - lastSent;
            var agoStr = ago.TotalDays >= 1 ? $"{(int)ago.TotalDays}d ago"
                       : ago.TotalHours >= 1 ? $"{(int)ago.TotalHours}h ago"
                                             : $"{(int)ago.TotalMinutes}m ago";
            return new HealthRow("Graph API", "OK", $"Last delivery: {agoStr}", checkTime);
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Graph API health check failed");
            return new HealthRow("Graph API", "Unknown", ex.Message, checkTime);
        }
    }

    private const string GraphPermissionsComponent = "Graph Permissions";

    /// <summary>
    /// Reports whether the app registration grants every Graph permission the current
    /// configuration needs — the same check the service runs before it mails the admin about a
    /// gap. Without this row the ConfigTool had no answer to that mail: the Graph API row below
    /// only reports when mail last went out, which stays green while a directory permission is
    /// missing.
    /// </summary>
    private static async Task<HealthRow> CheckGraphPermissionsHealthAsync()
    {
        var checkTime = DateTime.Now.ToString("HH:mm:ss");
        try
        {
            var protector = GetConfigProtector();
            if (protector is null)
                return new HealthRow(GraphPermissionsComponent, "Unknown",
                    "Data Protection key ring not accessible", checkTime);

            if (!File.Exists(AppPaths.ConfigFilePath))
                return new HealthRow(GraphPermissionsComponent, "Unknown",
                    "No configuration file", checkTime);

            var doc = new ConfigService(AppPaths.ConfigFilePath, protector).Load();
            var g = doc.GraphApi;

            var result = await GraphPermissionCheckService.CheckAsync(
                g.TenantId, g.ClientId, g.ClientSecret, g.ClientCertificateThumbprint,
                new SenderValidationOptions
                {
                    Enabled = doc.SenderValidation.SvEnabled,
                    AcceptMailboxlessSenders = doc.SenderValidation.SvAcceptMailboxless,
                },
                CancellationToken.None, g.MailAccessScopedInExchange);

            return result.State switch
            {
                GraphPermissionState.Complete => new HealthRow(GraphPermissionsComponent, "OK",
                    "All required permissions granted", checkTime),

                // Error, not Warning: mail that needs a missing permission fails, and the service
                // has already raised a critical notification for the same condition.
                GraphPermissionState.Incomplete => new HealthRow(GraphPermissionsComponent, "Error",
                    $"Missing: {GraphPermissions.NameList(result.Missing)} — re-run the Entra setup "
                    + "wizard on the Graph API page", checkTime),

                _ => new HealthRow(GraphPermissionsComponent, "Unknown", result.Reason ?? "Not checked", checkTime),
            };
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("StatusPage", ex, "Graph permission health check failed");
            return new HealthRow(GraphPermissionsComponent, "Unknown", ex.Message, checkTime);
        }
    }

    private record HealthRow(string Component, string Status, string Detail, string LastCheck)
    {
        public Severity Severity => Status switch
        {
            "OK" => Severity.Success,
            "Warning" => Severity.Warning,
            "Error" => Severity.Critical,
            _ => Severity.Neutral,
        };
    }
}
