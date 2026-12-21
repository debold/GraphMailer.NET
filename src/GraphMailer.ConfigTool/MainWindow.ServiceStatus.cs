using System.Windows;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.Service.Infrastructure;
using GraphMailer.Service.Services.UpdateCheck;

namespace GraphMailer.ConfigTool;

/// <summary>Main window: service state in the title bar and the restart badge.</summary>
public partial class MainWindow
{
    // ── Service status ────────────────────────────────────────────────────

    private async void RefreshServiceStatus()
    {
        // sc.exe can block while the SCM is busy (e.g. a wedged service in
        // STOP_PENDING) — keep the spawn off the UI thread.
        var state = await Task.Run(QueryServiceState);
        ApplyServiceState(state);
    }

    private static (string Label, string Sub, string DotBrushKey, uint Pid) QueryServiceState()
    {
        try
        {
            var (state, _, pid) = ServiceControl.Query();
            return state switch
            {
                "RUNNING"          => ("Service running",   "GraphMailer",                  "SystemFillColorSuccessBrush", pid),
                "STOPPED"          => ("Service stopped",   "Start it on the Status page",   "SystemFillColorCriticalBrush", 0u),
                "START_PENDING"    => ("Service starting…", "",                             "SystemFillColorCautionBrush", 0u),
                "STOP_PENDING"     => ("Service stopping…", "",                             "SystemFillColorCautionBrush", 0u),
                "Not Installed"    => ("Not installed",     "Install it on the Status page", "SystemFillColorNeutralBrush", 0u),
                "Pending Deletion" => ("Pending deletion",  "Removed after the next restart",    "SystemFillColorNeutralBrush", 0u),
                _                  => ("Unknown",           "The service state could not be read",        "SystemFillColorNeutralBrush", 0u),
            };
        }
        catch (Exception ex)
        {
            ConfigToolLog.ErrorOnChange("MainWindow", ex, "Service status query failed");
            return ("Error", ex.Message, "SystemFillColorNeutralBrush", 0);
        }
    }

    private void ApplyServiceState((string Label, string Sub, string DotBrushKey, uint Pid) state)
    {
        bool isNowRunning = state.Label == "Service running";
        bool isDefinitive = isNowRunning
            || state.Label is "Service stopped" or "Not installed" or "Pending deletion";

        // Transient results (pending states, sc.exe errors) must not touch the
        // restart bookkeeping: a single failed poll between two RUNNING polls
        // would otherwise look like a completed restart.
        if (isDefinitive)
        {
            if (_restartRequired && isNowRunning)
            {
                // Slow restart: STOPPED state was observed between polls.
                // Fast restart: STOPPED was missed but the PID changed while running.
                if (!_serviceWasRunning ||
                    (state.Pid != 0 && _lastServicePid != 0 && state.Pid != _lastServicePid))
                    OnServiceRestartDetected();
            }

            _serviceWasRunning = isNowRunning;
            _lastServicePid = isNowRunning && state.Pid != 0 ? state.Pid : 0;
        }

        ServiceStatusText.Text = state.Label;
        ServiceSinceText.Text = state.Sub;
        ServiceStatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, state.DotBrushKey);

        RefreshUpdateBadge();
    }

    /// <summary>
    /// Shows the green update pill in the sidebar header while data\update-status.json
    /// reports a newer release (written by the service's weekly update check).
    /// Piggybacks on the 5s status poller — the read is a tiny local file.
    /// </summary>
    private void RefreshUpdateBadge()
    {
        var status = UpdateCheckStatus.TryLoad(UpdateCheckStatus.StatusFilePath);
        if (status is { UpdateAvailable: true, LatestVersion: not null })
        {
            UpdateBadgeText.Text = $"↑ {status.LatestVersion}";
            UpdateBadge.ToolTip =
                $"Update available: {status.LatestVersion} (installed: {BuildInfo.FileVersion}).\n" +
                "Click for details on the About page.";
            UpdateBadge.Visibility = Visibility.Visible;
        }
        else
        {
            UpdateBadge.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateRestartBadge()
    {
        _restartRequired = _restartForced || _diskSnapshot != _serviceSnapshot;
        RestartBadge.Visibility = _restartRequired ? Visibility.Visible : Visibility.Collapsed;
        UpdateSaveBar();
    }

    private void OnServiceRestartDetected()
    {
        // The service has (re)started and now runs the config saved on disk.
        _restartForced = false;
        _serviceSnapshot = _diskSnapshot;
        UpdateRestartBadge();
    }

    /// <summary>
    /// Called after a backup is restored: reloads the UI from the new config and forces
    /// the restart badge — a restore replaces the entire configuration, so the running
    /// service is always out of date until it is restarted.
    /// </summary>
    private void OnConfigRestored()
    {
        ReloadPagesFromDisk();
        _restartForced = true;
        UpdateRestartBadge();
    }
}
