using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Cyrix.Infrastructure;
using Cyrix.Shared;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace Cyrix.Server.Ui;

public partial class ServerDashboardWindow : FluentWindow
{
    private readonly DispatcherTimer _timer;
    private IDisposable? _subscription;
    private string? _jobId;
    private string? _sessionKey;
    private string _auditKey = string.Empty;
    private long _lastSequence;

    public ServerDashboardWindow()
    {
        InitializeComponent();
        WindowSizing.FitToWorkArea(this);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Refresh();

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                _timer.Start();
                Refresh();
            }
            else
            {
                _timer.Stop();
            }
        };

        Refresh();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AppRuntime.Current.IsShuttingDown)
        {
            e.Cancel = true;
            Hide();
            AppRuntime.Current.NotifyHidden();
            return;
        }

        _timer.Stop();
        _subscription?.Dispose();
        base.OnClosing(e);
    }

    private void Refresh()
    {
        var runtime = AppRuntime.Current;
        var config = runtime.Config;
        var host = runtime.Host;

        StatusDot.Fill = (Brush)FindResource(host is { IsRunning: true } ? "SuccessBrush" : "DangerBrush");

        if (config is null)
        {
            UrlText.Text = "Not configured";
            return;
        }

        UrlText.Text = config.Url;
        AddressHint.Text = config.HasPassword ? "Password required" : "Passwordless - anyone who can reach this port can control this PC";
        SummaryText.Text = $"{(config.UseHttps ? "HTTPS" : "HTTP")} · port {config.Port} · v{typeof(ServerDashboardWindow).Assembly.GetName().Version?.ToString(3) ?? "0.5.0"}";

        if (host is null || !host.IsRunning)
        {
            StatusText.Text = "Stopped";
            ToggleAgentButton.Content = "Start";
            ConsoleStatus.Text = "agent stopped";
            RemoteText.Text = "Remote desktop: offline";
            return;
        }

        StatusText.Text = "Running";
        ToggleAgentButton.Content = "Stop";

        var snapshot = host.Probe.Sample();

        CpuValue.Text = $"{snapshot.CpuPercent:0}%";
        CpuBar.Value = snapshot.CpuPercent;
        CpuDetail.Text = string.IsNullOrWhiteSpace(snapshot.CpuName) ? "Processor" : snapshot.CpuName;

        MemoryValue.Text = $"{snapshot.MemoryPercent:0}%";
        MemoryBar.Value = snapshot.MemoryPercent;
        MemoryDetail.Text = $"{Formats.Bytes(snapshot.TotalMemoryBytes - snapshot.AvailableMemoryBytes)} of {Formats.Bytes(snapshot.TotalMemoryBytes)} used";

        NetworkValue.Text = $"{Formats.Bytes(snapshot.DownloadBytesPerSecond)}/s";
        NetworkDetail.Text = $"Up {Formats.Bytes(snapshot.UploadBytesPerSecond)}/s";

        UptimeValue.Text = Formats.Uptime(snapshot.UptimeSeconds);

        var systemDisk = snapshot.Disks.FirstOrDefault();
        DiskValue.Text = systemDisk is null
            ? "No fixed disks"
            : $"{systemDisk.Name} · {Formats.Bytes(systemDisk.FreeBytes)} free of {Formats.Bytes(systemDisk.TotalBytes)}";

        var sessions = host.Sessions.List();
        ClientCountText.Text = sessions.Count.ToString();
        ClientsText.Text = sessions.Count == 0 ? "No clients connected." : string.Empty;
        ClientsText.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var sessionKey = string.Join(",", sessions.Select(session => session.Id));

        if (sessionKey != _sessionKey)
        {
            _sessionKey = sessionKey;
            var selectedId = (SessionList.SelectedItem as SessionRow)?.Id;
            var rows = sessions.Select(session => new SessionRow(session)).ToList();
            SessionList.ItemsSource = rows;

            if (selectedId is not null)
            {
                SessionList.SelectedItem = rows.FirstOrDefault(row => row.Id == selectedId);
            }
        }

        RevokeClientButton.IsEnabled = SessionList.SelectedItem is SessionRow;

        var desktops = host.DesktopSessions;
        RemoteText.Text = desktops.Count == 0
            ? $"Remote desktop: idle · input {(config.AllowRemoteInput ? "enabled" : "view-only")}"
            : $"Remote desktop: {desktops.Count} active — {string.Join(", ", desktops.Select(desktop => desktop.Username))}";

        var recent = host.Audit.Recent(14);
        var auditKey = recent.Count == 0 ? string.Empty : $"{recent[0].Id}:{recent.Count}";

        if (auditKey != _auditKey)
        {
            _auditKey = auditKey;
            AuditOutput.Text = recent.Count == 0
                ? "No activity recorded yet."
                : string.Join(
                    Environment.NewLine,
                    recent.Select(entry =>
                        $"{entry.Timestamp:MM-dd HH:mm:ss}  {(entry.Success ? "OK " : "ERR")}  {entry.Category,-15} {entry.Action,-10} {entry.Detail}  [{entry.Username} @ {entry.RemoteAddress}]"));
            AuditOutput.ScrollToHome();
        }

        SystemText.Text = string.Join(
            Environment.NewLine,
            new[]
            {
                snapshot.HostName,
                $"{snapshot.OsName} {snapshot.OsVersion}".Trim(),
                snapshot.UserName + (snapshot.IsElevated ? " (elevated)" : " (standard rights)"),
                $"Agent v{snapshot.AgentVersion}",
                config.AllowRemoteInput ? "Remote input: enabled" : "Remote input: view-only (locked)",
                config.AllowFileAccess ? "File access: enabled" : "File access: disabled",
                config.AllowPowerActions ? "Power actions: enabled" : "Power actions: disabled",
                string.Join(", ", snapshot.IpAddresses),
            }.Where(line => !string.IsNullOrWhiteSpace(line)));
    }

    private void CopyAddress_Click(object sender, RoutedEventArgs e)
    {
        if (AppRuntime.Current.Config is null)
        {
            return;
        }

        try
        {
            Clipboard.SetText(AppRuntime.Current.Config.Url);
            StatusText.Text = "Address copied";
        }
        catch
        {
            // Clipboard may be busy.
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Paths.DataRoot}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not open the data folder: {ex.Message}");
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) =>
        AppRuntime.Current.ShowServerSetup(AppRuntime.Current.Config);

    private void Theme_Click(object sender, RoutedEventArgs e) => ThemeService.Toggle();

    private void Exit_Click(object sender, RoutedEventArgs e) => AppRuntime.Current.Shutdown();

    private async void ToggleAgent_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (AppRuntime.Current.Host is { IsRunning: true })
            {
                await AppRuntime.Current.StopAgentAsync();
            }
            else
            {
                await AppRuntime.Current.StartAgentAsync(showDashboard: false);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Could not change the agent state", ex);
            MessageBox.Show(ex.Message, "Cyrix", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        Refresh();
    }

    private void RunCommand_Click(object sender, RoutedEventArgs e)
    {
        var host = AppRuntime.Current.Host;

        if (host is null || !host.IsRunning)
        {
            ConsoleStatus.Text = "agent stopped";
            return;
        }

        var command = CommandBox.Text.Trim();

        if (command.Length == 0)
        {
            return;
        }

        var shell = ShellBox.SelectedIndex == 1 ? "powershell" : "cmd";
        var job = host.Jobs.StartJob(shell, command);
        var subscription = job.Subscribe(consoleEvent => Dispatcher.BeginInvoke(() => AppendOutput(consoleEvent)));

        _subscription?.Dispose();
        _subscription = subscription;
        _jobId = job.Id;
        _lastSequence = 0;

        foreach (var item in job.Since(0))
        {
            AppendOutput(item);
        }

        ConsoleOutput.AppendText($"> {command}{Environment.NewLine}");
        ConsoleStatus.Text = $"running · {job.Id}";
        CommandBox.Clear();
    }

    private void StopCommand_Click(object sender, RoutedEventArgs e)
    {
        var host = AppRuntime.Current.Host;

        if (host is null || _jobId is null)
        {
            return;
        }

        host.Jobs.Stop(_jobId);
        ConsoleStatus.Text = "stopping…";
    }

    private void ClearConsole_Click(object sender, RoutedEventArgs e) => ConsoleOutput.Clear();

    private void SessionList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RevokeClientButton.IsEnabled = SessionList.SelectedItem is SessionRow;

    private void RevokeClient_Click(object sender, RoutedEventArgs e)
    {
        var host = AppRuntime.Current.Host;

        if (host is null || SessionList.SelectedItem is not SessionRow row)
        {
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"Disconnect '{row.Username}' ({row.RemoteAddress})?\n\nThat client loses access immediately, including any remote desktop stream.",
            "Disconnect client",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        if (host.Sessions.RevokeById(row.Id))
        {
            host.Audit.Record("Sessions", "Disconnect", $"{row.Username} ({row.RemoteAddress}) was disconnected from the dashboard");
            Log.Info($"Client '{row.Username}' ({row.RemoteAddress}) disconnected from the dashboard");
            SessionList.SelectedItem = null;
            _sessionKey = null;
        }

        Refresh();
    }

    private void OpenAudit_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var target = File.Exists(Paths.AuditFile) ? $"/select,\"{Paths.AuditFile}\"" : $"\"{Paths.DataRoot}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not open the audit log: {ex.Message}");
        }
    }

    private void AppendOutput(ConsoleEvent consoleEvent)
    {
        if (consoleEvent.Seq <= _lastSequence)
        {
            return;
        }

        _lastSequence = consoleEvent.Seq;

        switch (consoleEvent.Type)
        {
            case "output":
                ConsoleOutput.AppendText((consoleEvent.Text ?? string.Empty) + Environment.NewLine);
                break;
            case "exit":
                ConsoleOutput.AppendText(
                    $"[{consoleEvent.Status}{(consoleEvent.ExitCode is int exitCode ? $", exit {exitCode}" : string.Empty)}]{Environment.NewLine}");
                ConsoleStatus.Text = "idle";
                _jobId = null;
                break;
        }

        ConsoleOutput.ScrollToEnd();
    }

    private sealed class SessionRow
    {
        public SessionRow(SessionInfo session)
        {
            Id = session.Id;
            Username = session.Username;
            RemoteAddress = session.RemoteAddress;
            Detail = $"{session.RemoteAddress} · connected {session.ConnectedAt.LocalDateTime:HH:mm:ss} · {session.Id}";
        }

        public string Id { get; }

        public string Username { get; }

        public string RemoteAddress { get; }

        public string Title => Username;

        public string Detail { get; }
    }
}
