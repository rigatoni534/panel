using System.Windows;
using System.Windows.Controls;
using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Client.Pages;

public partial class OverviewPage : UserControl, IClientPage
{
    private AgentClient? _client;
    private bool _loading;

    public OverviewPage()
    {
        InitializeComponent();
    }

    public event Func<Task>? DisconnectRequested;

    public void OnActivated(AgentClient? client)
    {
        _client = client;

        if (client is null)
        {
            LoadingRing.Visibility = Visibility.Collapsed;
            return;
        }

        LoadingRing.Visibility = Visibility.Visible;

        var name = string.IsNullOrWhiteSpace(client.Hello?.DisplayName)
            ? client.Hello?.MachineName ?? "Device"
            : client.Hello!.DisplayName;

        DeviceTitle.Text = name;
        ConnectionText.Text = $"{client.BaseUrl} · {(client.Hello?.Https == true ? "HTTPS" : "HTTP")} · connected {client.ConnectedAt:HH:mm}";
        SessionText.Text = string.Join(
            Environment.NewLine,
            new[]
            {
                name,
                client.BaseUrl,
                client.Hello?.Https == true ? "HTTPS with pinned certificate" : "HTTP (unencrypted)",
                $"Agent {client.Hello?.Version ?? "unknown"}",
                $"Connected since {client.ConnectedAt:HH:mm:ss}",
            }.Where(line => !string.IsNullOrWhiteSpace(line)));

        client.StatsReceived += OnStatsReceived;
        _ = LoadAsync();
    }

    public void OnDeactivated()
    {
        if (_client is not null)
        {
            _client.StatsReceived -= OnStatsReceived;
        }

        _client = null;
    }

    private void OnStatsReceived(SystemSnapshot snapshot) => Dispatcher.BeginInvoke(() => Apply(snapshot));

    private async Task LoadAsync()
    {
        var client = _client;

        if (client is null || _loading)
        {
            return;
        }

        _loading = true;

        try
        {
            Apply(await client.GetStatsAsync());
        }
        catch (Exception ex)
        {
            LoadingRing.Visibility = Visibility.Collapsed;
            ConnectionText.Text = $"Telemetry unavailable: {ex.Message}";
        }
        finally
        {
            _loading = false;
        }
    }

    private void Apply(SystemSnapshot snapshot)
    {
        LoadingRing.Visibility = Visibility.Collapsed;

        CpuValue.Text = $"{snapshot.CpuPercent:0}%";
        CpuBar.Value = snapshot.CpuPercent;
        CpuDetail.Text = string.IsNullOrWhiteSpace(snapshot.CpuName) ? "Processor" : snapshot.CpuName;

        MemoryValue.Text = $"{snapshot.MemoryPercent:0}%";
        MemoryBar.Value = snapshot.MemoryPercent;
        MemoryDetail.Text = $"{Formats.Bytes(snapshot.TotalMemoryBytes - snapshot.AvailableMemoryBytes)} of {Formats.Bytes(snapshot.TotalMemoryBytes)} used";

        NetworkValue.Text = $"{Formats.Bytes(snapshot.DownloadBytesPerSecond)}/s";
        NetworkDetail.Text = $"Up {Formats.Bytes(snapshot.UploadBytesPerSecond)}/s";

        UptimeValue.Text = Formats.Uptime(snapshot.UptimeSeconds);
        UptimeDetail.Text = snapshot.HasBattery
            ? $"Battery {snapshot.BatteryPercent}%{(snapshot.BatteryCharging ? " · charging" : string.Empty)}"
            : "No battery reported";

        var lines = new List<string>
        {
            snapshot.HostName,
            $"{snapshot.OsName} {snapshot.OsVersion}".Trim(),
        };

        if (!string.IsNullOrWhiteSpace(snapshot.CpuName))
        {
            lines.Add(snapshot.CpuName);
        }

        lines.Add(snapshot.UserName + (snapshot.IsElevated ? " (elevated)" : " (standard rights)"));

        if (snapshot.IpAddresses.Count > 0)
        {
            lines.Add(string.Join(", ", snapshot.IpAddresses));
        }

        SystemText.Text = string.Join(Environment.NewLine, lines.Where(line => !string.IsNullOrWhiteSpace(line)));

        var disks = snapshot.Disks
            .Select(disk => $"{disk.Name} · {Formats.Bytes(disk.FreeBytes)} free of {Formats.Bytes(disk.TotalBytes)}")
            .ToList();

        DiskList.ItemsSource = disks;
        DiskList.Visibility = disks.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        DiskEmptyText.Visibility = disks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (DisconnectRequested is not null)
        {
            await DisconnectRequested();
        }
    }
}
