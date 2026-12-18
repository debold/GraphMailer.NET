using GraphMailer.ConfigTool.Controls;
﻿using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using GraphMailer.ConfigTool.Helpers;
using GraphMailer.ConfigTool.Services;
using GraphMailer.Service.Services;

namespace GraphMailer.ConfigTool.Views;

// ── Step view-model ────────────────────────────────────────────────────────────

internal sealed class SetupStepViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private SetupStepState _state = SetupStepState.Pending;
    private string? _detail;
    private string? _loginUrl;
    private string? _countdown;
    private string? _decisionText;
    private bool _decisionPending;

    internal TaskCompletionSource<bool>? PendingDecision { get; set; }

    public string Label { get; init; } = string.Empty;

    public SetupStepState State
    {
        get => _state;
        set
        {
            _state = value;
            Notify();
            Notify(nameof(IconGeometry)); Notify(nameof(IconBrush));
            Notify(nameof(LabelBrush));
            Notify(nameof(ItemBorderBrush)); Notify(nameof(ExpandedVisibility));
            Notify(nameof(SummaryVisibility)); Notify(nameof(ExpandedDetailVisibility));
            Notify(nameof(CountdownVisibility)); Notify(nameof(LoginUrlPanelVisibility));
        }
    }

    public string? Detail
    {
        get => _detail;
        set { _detail = value; Notify(); Notify(nameof(SummaryVisibility)); Notify(nameof(ExpandedDetailVisibility)); }
    }

    public string? LoginUrl
    {
        get => _loginUrl;
        set { _loginUrl = value; Notify(); Notify(nameof(LoginUrlPanelVisibility)); }
    }

    public string? Countdown
    {
        get => _countdown;
        set { _countdown = value; Notify(); Notify(nameof(CountdownVisibility)); }
    }

    public string? DecisionText
    {
        get => _decisionText;
        set { _decisionText = value; Notify(); }
    }

    public bool DecisionPending
    {
        get => _decisionPending;
        set { _decisionPending = value; Notify(); Notify(nameof(DecisionVisibility)); }
    }

    // ── Icon and colours (Fluent theme brushes, looked up by key) ──────────────

    private static T Res<T>(string key) => (T)Application.Current.FindResource(key);

    public Geometry IconGeometry => Res<Geometry>(_state switch
    {
        SetupStepState.Running => "Icon.Sync",
        SetupStepState.Done => "Icon.Success",
        SetupStepState.Error => "Icon.Error",
        _ => "Icon.Timer",
    });

    public Brush IconBrush => Res<Brush>(_state switch
    {
        SetupStepState.Running => "AccentTextFillColorPrimaryBrush",
        SetupStepState.Done => "SystemFillColorSuccessBrush",
        SetupStepState.Error => "SystemFillColorCriticalBrush",
        _ => "TextFillColorTertiaryBrush",
    });

    public Brush LabelBrush => Res<Brush>(_state is SetupStepState.Pending or SetupStepState.Skipped
        ? "TextFillColorSecondaryBrush"
        : "TextFillColorPrimaryBrush");

    public Brush ItemBorderBrush => Res<Brush>(_state switch
    {
        SetupStepState.Running => "AccentFillColorDefaultBrush",
        SetupStepState.Error => "SystemFillColorCriticalBrush",
        _ => "CardStrokeColorDefaultBrush",
    });

    // ── Visibility ────────────────────────────────────────────────────────────

    public Visibility ExpandedVisibility =>
        _state is SetupStepState.Running or SetupStepState.Error
            ? Visibility.Visible : Visibility.Collapsed;

    public Visibility SummaryVisibility =>
        !string.IsNullOrWhiteSpace(_detail) &&
        _state is SetupStepState.Done or SetupStepState.Skipped
            ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ExpandedDetailVisibility =>
        !string.IsNullOrWhiteSpace(_detail) &&
        _state is SetupStepState.Running or SetupStepState.Error
            ? Visibility.Visible : Visibility.Collapsed;

    public Visibility CountdownVisibility =>
        _state == SetupStepState.Running && !string.IsNullOrEmpty(_countdown)
            ? Visibility.Visible : Visibility.Collapsed;

    public Visibility LoginUrlPanelVisibility =>
        _state == SetupStepState.Running && !string.IsNullOrWhiteSpace(_loginUrl)
            ? Visibility.Visible : Visibility.Collapsed;

    public Visibility DecisionVisibility =>
        _state == SetupStepState.Running && _decisionPending
            ? Visibility.Visible : Visibility.Collapsed;

    private void Notify([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

// ── Window ─────────────────────────────────────────────────────────────────────

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001",
    Justification = "WPF owns the Window lifetime; the cancellation source is disposed when the setup operation ends (Window_Loaded finally).")]
public partial class EntraSetupProgressWindow : ContentDialogWindow
{
    private readonly string _appName;

    private readonly CancellationTokenSource _cts = new();
    private readonly ObservableCollection<SetupStepViewModel> _steps = [];
    private readonly DispatcherTimer _countdownTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _countdownDeadline;
    private bool _operationRunning;

    /// <summary>Populated on successful completion; null if cancelled or failed.</summary>
    internal EntraSetupService.Result? SetupResult { get; private set; }

    // ── Constructor ───────────────────────────────────────────────────────────

    private readonly IReadOnlyList<GraphAppRole> _roles;

    /// <param name="roles">The Graph permissions to grant; null grants every one GraphMailer can use.</param>
    internal EntraSetupProgressWindow(string appName, IReadOnlyList<GraphAppRole>? roles = null)
    {
        _appName = appName;
        _roles = roles ?? GraphPermissions.All;
        InitializeComponent();
        SubtitleText.Text =
            "Sign in with an account that holds Application Administrator " +
            "or Global Administrator. The wizard will check for an existing " +
            "registration and reuse it if found.";
        foreach (var label in SetupSteps.Labels)
            _steps.Add(new SetupStepViewModel { Label = label });
        StepsList.ItemsSource = _steps;
        _countdownTimer.Tick += CountdownTimer_Tick;
    }

    // ── Window events ─────────────────────────────────────────────────────────

    /// <summary>False only for screenshots: shows the start state without signing in.</summary>
    internal bool StartOnLoad { get; init; } = true;

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (!StartOnLoad) return;
        _operationRunning = true;
        try
        {
            SetupResult = await EntraSetupService.RunAsync(
                _appName, _roles, Report, OnLoginUrl, OnCertDecision, _cts.Token);

            ShowResult("Completed successfully.", isError: false);
        }
        catch (OperationCanceledException)
        {
            MarkRunningStepsAsCancelled();
            ShowResult("Cancelled.", isError: false, cancelled: true);
        }
        catch (Exception ex)
        {
            ConfigToolLog.Error("EntraSetup", ex, "Entra setup wizard failed");
            MarkRunningStepsAsError(ex.Message);
            ShowResult(ex.Message, isError: true);
        }
        finally
        {
            _operationRunning = false;
            _countdownTimer.Stop();
            _cts.Dispose();
            CancelButton.Visibility = Visibility.Collapsed;
            CloseButton.Visibility = Visibility.Visible;
        }
    }

    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_operationRunning && !_cts.IsCancellationRequested)
        {
            _cts.Cancel();
            e.Cancel = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _cts.Cancel();
        CancelButton.IsEnabled = false;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    // ── Countdown ─────────────────────────────────────────────────────────────

    private void CountdownTimer_Tick(object? sender, EventArgs e)
    {
        if (_steps.Count == 0) return;
        var remaining = _countdownDeadline - DateTime.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            _steps[0].Countdown = null;
            _countdownTimer.Stop();
        }
        else
        {
            var m = (int)remaining.TotalMinutes;
            var s = remaining.Seconds;
            _steps[0].Countdown = $"⏱  {m}:{s:D2} remaining";
        }
    }

    // ── Login URL callback ────────────────────────────────────────────────────

    private void OnLoginUrl(Uri uri)
    {
        Dispatcher.Invoke(() =>
        {
            if (_steps.Count > 0)
                _steps[0].LoginUrl = uri.AbsoluteUri;
        });
    }

    // ── Certificate decision callback ─────────────────────────────────────────

    private Task<bool> OnCertDecision(string subject, string thumbprint, int daysRemaining, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>();

        // Cancel the TCS if the user presses Cancel.
        ct.Register(() => tcs.TrySetCanceled());

        Dispatcher.Invoke(() =>
        {
            var certStep = _steps.Count > SetupSteps.GenerateCert ? _steps[SetupSteps.GenerateCert] : null;
            if (certStep is null) { tcs.TrySetResult(false); return; }

            certStep.DecisionText = $"An existing certificate is still valid for {daysRemaining} days:\n" +
                                       $"{subject}\nThumbprint: {thumbprint}\n\n" +
                                       "Keep the existing certificate, or generate a new one?";
            certStep.PendingDecision = tcs;
            certStep.DecisionPending = true;
        });

        return tcs.Task;
    }

    // ── DataTemplate button handlers ──────────────────────────────────────────

    private void OpenBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string url && !string.IsNullOrEmpty(url))
        {
            try
            {
                Helpers.ExternalLink.Open(url);
            }
            catch (Exception ex)
            {
                // The address stays on screen with its Copy button.
                ConfigToolLog.Error("EntraSetup", ex, "Could not open the browser");
            }
        }
    }

    private void CopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string url && !string.IsNullOrEmpty(url))
            Clipboard.SetText(url);
    }

    private void KeepCert_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is SetupStepViewModel vm)
        {
            vm.DecisionPending = false;
            vm.PendingDecision?.TrySetResult(false);
        }
    }

    private void ReplaceCert_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is SetupStepViewModel vm)
        {
            vm.DecisionPending = false;
            vm.PendingDecision?.TrySetResult(true);
        }
    }

    // ── Step reporting ────────────────────────────────────────────────────────

    private void Report(int stepIndex, SetupStepState state, string? detail = null)
    {
        Dispatcher.Invoke(() =>
        {
            if (stepIndex < 0 || stepIndex >= _steps.Count) return;
            var step = _steps[stepIndex];
            step.State = state;
            step.Detail = detail;

            if (stepIndex == 0)
            {
                if (state == SetupStepState.Running)
                {
                    _countdownDeadline = DateTime.UtcNow.AddMinutes(EntraSetupService.SignInTimeoutMinutes);
                    _countdownTimer.Start();
                }
                else
                {
                    _countdownTimer.Stop();
                    step.Countdown = null;
                }
            }
        });
    }

    private void MarkRunningStepsAsCancelled()
    {
        foreach (var step in _steps)
            if (step.State == SetupStepState.Running)
            {
                step.DecisionPending = false;
                step.PendingDecision?.TrySetCanceled();
                step.State = SetupStepState.Error;
                step.Detail = "Cancelled.";
            }
    }

    private void MarkRunningStepsAsError(string message)
    {
        foreach (var step in _steps)
            if (step.State == SetupStepState.Running)
            {
                step.DecisionPending = false;
                step.PendingDecision?.TrySetCanceled();
                step.State = SetupStepState.Error;
                step.Detail = message;
            }
    }

    /// <summary>Screenshots only: the steps, to put them into a state without signing in.</summary>
    internal IReadOnlyList<SetupStepViewModel> Steps => _steps;

    /// <summary>Screenshots only: the end of a run as the user sees it.</summary>
    internal void ShowFinished(string message, bool isError)
    {
        ShowResult(message, isError);
        CancelButton.Visibility = Visibility.Collapsed;
        CloseButton.Visibility = Visibility.Visible;
    }

    private void ShowResult(string message, bool isError, bool cancelled = false)
    {
        ResultBar.Severity = isError ? Severity.Critical : cancelled ? Severity.Warning : Severity.Success;
        ResultBar.Message = message;
        ResultBar.IsOpen = true;
    }
}