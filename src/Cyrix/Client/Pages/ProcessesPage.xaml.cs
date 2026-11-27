using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Client.Pages;

public partial class ProcessesPage : UserControl, IClientPage
{
    private readonly List<ProcessRow> _all = new();
    private readonly DispatcherTimer _timer;
    private AgentClient? _client;
    private bool _refreshing;

    public ProcessesPage()
    {
        InitializeComponent();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += (_, _) => _ = RefreshAsync();
    }

    public void OnActivated(AgentClient? client)
    {
        _client = client;

        if (client is null)
        {
            return;
        }

        if (AutoRefreshCheck.IsChecked == true)
        {
            _timer.Start();
        }

        _ = RefreshAsync();
    }

    public void OnDeactivated()
    {
        _timer.Stop();
        _client = null;
    }

    private async Task RefreshAsync()
    {
        var client = _client;

        if (client is null || _refreshing)
        {
            return;
        }

        _refreshing = true;

        try
        {
            var processes = await client.GetProcessesAsync();

            if (client != _client)
            {
                return;
            }

            _all.Clear();
            _all.AddRange(processes.Select(process => new ProcessRow(process)));
            ApplyFilter();
            FooterText.Text = $"{_all.Count} processes · updated {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            FooterText.Text = $"Could not read processes: {ex.Message}";
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void ApplyFilter()
    {
        if (ProcessList is null || CountText is null)
        {
            return;
        }

        var filter = FilterBox.Text.Trim();
        var rows = filter.Length == 0
            ? _all
            : _all.Where(row =>
                row.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                row.Pid.ToString().Contains(filter, StringComparison.Ordinal)).ToList();

        ProcessList.ItemsSource = rows;
        CountText.Text = filter.Length == 0
            ? $"{_all.Count} processes"
            : $"{rows.Count} of {_all.Count}";
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void ProcessList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        EndButton.IsEnabled = ProcessList.SelectedItem is ProcessRow;

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private void AutoRefresh_Changed(object sender, RoutedEventArgs e)
    {
        if (_client is null)
        {
            return;
        }

        if (AutoRefreshCheck.IsChecked == true)
        {
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }

    private async void EndTask_Click(object sender, RoutedEventArgs e)
    {
        var client = _client;

        if (client is null || ProcessList.SelectedItem is not ProcessRow row)
        {
            return;
        }

        var result = MessageBox.Show(
            Window.GetWindow(this),
            $"End '{row.Name}' (PID {row.Pid}) on the remote PC?\n\nUnsaved work in that process will be lost.",
            "End task",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await client.KillProcessAsync(row.Pid);
            Log.Info($"Ended remote process {row.Name} ({row.Pid})");
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Window.GetWindow(this),
                ex.Message,
                "Could not end the process",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private sealed class ProcessRow
    {
        private readonly ProcessSnapshot _snapshot;

        public ProcessRow(ProcessSnapshot snapshot) => _snapshot = snapshot;

        public string Name => _snapshot.Name;

        public int Pid => _snapshot.Pid;

        public string MemoryText => Formats.Bytes(_snapshot.MemoryBytes);

        public int Threads => _snapshot.Threads;

        public string StartedText => _snapshot.StartedAt?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "—";

        public string StatusText => _snapshot.Responding ? "Running" : "Not responding";
    }
}
