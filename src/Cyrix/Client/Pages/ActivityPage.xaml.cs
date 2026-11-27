using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Cyrix.Shared;

namespace Cyrix.Client.Pages;

public partial class ActivityPage : UserControl, IClientPage
{
    private readonly DispatcherTimer _timer;
    private AgentClient? _client;
    private bool _refreshing;
    private string? _selectedSessionId;
    private string _auditKey = string.Empty;

    public ActivityPage()
    {
        InitializeComponent();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) => _ = RefreshAsync();
    }

    public void OnActivated(AgentClient? client)
    {
        _client = client;

        if (client is null)
        {
            return;
        }

        _timer.Start();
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
            var sessions = await client.GetSessionsAsync();
            var audit = await client.GetAuditAsync(200);

            if (client != _client)
            {
                return;
            }

            var current = sessions.FirstOrDefault(session => session.Current);
            var rows = sessions
                .Select(session => new SessionRow(session, session.Current))
                .ToList();

            var selectedId = _selectedSessionId;
            SessionList.ItemsSource = rows;
            SessionCountText.Text = sessions.Count == 0 ? string.Empty : $"{sessions.Count}";
            NoSessionsText.Visibility = sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SessionList.Visibility = sessions.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            if (selectedId is not null)
            {
                SessionList.SelectedItem = rows.FirstOrDefault(row => row.Id == selectedId);
            }

            RevokeButton.IsEnabled = SessionList.SelectedItem is SessionRow { IsCurrent: false };

            var auditKey = audit.Count == 0 ? string.Empty : $"{audit[0].Id}:{audit.Count}";

            if (auditKey != _auditKey)
            {
                _auditKey = auditKey;
                AuditList.ItemsSource = audit.Select(entry => new AuditRow(entry)).ToList();
            }

            EmptyText.Visibility = audit.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AuditList.Visibility = audit.Count == 0 ? Visibility.Collapsed : Visibility.Visible;

            var currentName = current is null ? "client" : $"{current.Username} ({current.RemoteAddress})";
            StatusText.Text = $"Signed in as {currentName} · updated {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Could not read activity: {ex.Message}";
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void SessionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SessionList.SelectedItem is SessionRow row)
        {
            _selectedSessionId = row.Id;
            RevokeButton.IsEnabled = !row.IsCurrent;
        }
        else
        {
            _selectedSessionId = null;
            RevokeButton.IsEnabled = false;
        }
    }

    private async void Revoke_Click(object sender, RoutedEventArgs e)
    {
        var client = _client;

        if (client is null || SessionList.SelectedItem is not SessionRow row || row.IsCurrent)
        {
            return;
        }

        var answer = MessageBox.Show(
            Window.GetWindow(this),
            $"Disconnect '{row.Title}' ({row.Detail})?\n\nThat client loses access immediately, including any remote desktop stream.",
            "Disconnect client",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await client.RevokeSessionAsync(row.Id);
            _selectedSessionId = null;
            StatusText.Text = $"Disconnected {row.Title} · {DateTime.Now:HH:mm:ss}";
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                Window.GetWindow(this),
                ex.Message,
                "Could not disconnect the client",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private sealed class SessionRow
    {
        private readonly SessionInfo _session;

        public SessionRow(SessionInfo session, bool isCurrent)
        {
            _session = session;
            IsCurrent = isCurrent;
        }

        public string Id => _session.Id;

        public bool IsCurrent { get; }

        public string Title => $"{_session.Username}{(IsCurrent ? " (this client)" : string.Empty)}";

        public string Detail =>
            $"{_session.RemoteAddress} · connected {_session.ConnectedAt.LocalDateTime:yyyy-MM-dd HH:mm} · last seen {_session.LastSeen.LocalDateTime:HH:mm:ss}";
    }

    private sealed class AuditRow
    {
        public AuditRow(AuditEntry entry)
        {
            TimeText = entry.Timestamp.LocalDateTime.ToString("MM-dd HH:mm:ss");
            Category = entry.Category;
            Action = entry.Action;
            Detail = entry.Detail;
            Client = $"{entry.Username} · {entry.RemoteAddress}";
            Result = entry.Success ? "OK" : "Failed";
        }

        public string TimeText { get; }

        public string Category { get; }

        public string Action { get; }

        public string Detail { get; }

        public string Client { get; }

        public string Result { get; }
    }
}
