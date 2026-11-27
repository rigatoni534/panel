using System.Windows;
using System.Windows.Controls;
using Cyrix.Shared;

namespace Cyrix.Client.Pages;

public partial class DevicesPage : UserControl, IClientPage
{
    private readonly DeviceProfileStore _store;
    private DeviceProfile? _editing;
    private bool _populating;

    public DevicesPage(DeviceProfileStore store)
    {
        _store = store;
        InitializeComponent();

        RefreshList(null);

        var last = _store.Devices.FirstOrDefault(device => device.Id == _store.LastDeviceId)
            ?? _store.Devices.FirstOrDefault();

        if (last is not null)
        {
            DeviceList.SelectedItem = last;
        }
        else
        {
            StartNewDevice();
        }
    }

    public event Func<DeviceProfile, string, bool, Task>? ConnectRequested;

    public event Func<Task>? DisconnectRequested;

    public void OnActivated(AgentClient? client)
    {
        RefreshList(_editing is not null && _store.Devices.Contains(_editing) ? _editing.Id : null);

        if (client is not null)
        {
            var name = string.IsNullOrWhiteSpace(client.Hello?.DisplayName)
                ? client.Hello?.MachineName ?? "the server"
                : client.Hello!.DisplayName;

            ConnectedText.Text = $"Connected to {name} · {client.BaseUrl}";
            ConnectedBar.Visibility = Visibility.Visible;
            ConnectButton.Content = "Reconnect";
            StatusText.Text = "Connected";
        }
        else
        {
            ConnectedBar.Visibility = Visibility.Collapsed;
            ConnectButton.Content = "Connect";
        }
    }

    public void OnDeactivated()
    {
    }

    public void SetConnected(HelloResponse? hello)
    {
        ConnectedBar.Visibility = hello is null ? Visibility.Collapsed : Visibility.Visible;
        ConnectButton.Content = hello is null ? "Connect" : "Reconnect";

        if (hello is not null)
        {
            var name = string.IsNullOrWhiteSpace(hello.DisplayName) ? hello.MachineName : hello.DisplayName;
            ConnectedText.Text = $"Connected to {name}";
        }
    }

    public void SetBusy(bool busy, string? status)
    {
        ConnectButton.IsEnabled = !busy;
        SaveButton.IsEnabled = !busy;
        RemoveButton.IsEnabled = !busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;

        if (status is not null)
        {
            StatusText.Text = status;
        }
    }

    public void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBar.Visibility = Visibility.Visible;
        StatusText.Text = string.Empty;
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        DeviceList.SelectedItem = null;
        StartNewDevice();
    }

    private void StartNewDevice()
    {
        _populating = true;
        _editing = new DeviceProfile();
        FormTitle.Text = "New device";
        LabelBox.Text = string.Empty;
        AddressBox.Text = string.Empty;
        NameBox.Text = Environment.UserName;
        PasswordInput.Password = string.Empty;
        RememberCheck.IsChecked = false;
        FingerprintText.Text = "No certificate pinned yet. Cyrix asks before trusting a self-signed certificate.";
        RemoveButton.Visibility = Visibility.Collapsed;
        ErrorBar.Visibility = Visibility.Collapsed;
        StatusText.Text = string.Empty;
        _populating = false;
    }

    private void DeviceList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_populating || DeviceList.SelectedItem is not DeviceProfile profile)
        {
            return;
        }

        _editing = profile;
        _populating = true;

        FormTitle.Text = "Connection";
        LabelBox.Text = profile.Label;
        AddressBox.Text = profile.Address;
        NameBox.Text = profile.Username;
        RememberCheck.IsChecked = profile.RememberPassword && profile.ProtectedPassword is not null;
        PasswordInput.Password = _store.ReadPassword(profile) ?? string.Empty;
        FingerprintText.Text = string.IsNullOrWhiteSpace(profile.CertificateFingerprint)
            ? "No certificate pinned yet. Cyrix asks before trusting a self-signed certificate."
            : $"Pinned certificate · {profile.CertificateFingerprint}";
        RemoveButton.Visibility = _store.Devices.Contains(profile) ? Visibility.Visible : Visibility.Collapsed;
        ErrorBar.Visibility = Visibility.Collapsed;
        StatusText.Text = string.Empty;

        _populating = false;
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (!TryApplyForm(out var profile, out var password))
        {
            return;
        }

        if (ConnectRequested is null)
        {
            return;
        }

        ErrorBar.Visibility = Visibility.Collapsed;
        StatusText.Text = "Connecting…";
        await ConnectRequested(profile, password, RememberCheck.IsChecked == true);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!TryApplyForm(out var profile, out _))
        {
            return;
        }

        if (RememberCheck.IsChecked != true)
        {
            DeviceProfileStore.ForgetPassword(profile);
        }

        _store.Upsert(profile);
        RefreshList(profile.Id);
        FormTitle.Text = "Connection";
        UpdateFingerprintText(profile);
        RemoveButton.Visibility = Visibility.Visible;
        StatusText.Text = "Saved";
        ErrorBar.Visibility = Visibility.Collapsed;
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (DisconnectRequested is not null)
        {
            await DisconnectRequested();
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (_editing is null || !_store.Devices.Contains(_editing))
        {
            return;
        }

        var owner = Window.GetWindow(this);

        var result = MessageBox.Show(
            owner,
            $"Remove '{_editing.Title}' from this PC?\n\nThe saved password and pinned certificate are deleted.",
            "Remove device",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        _store.Remove(_editing);
        RefreshList(null);
        StartNewDevice();
    }

    private bool TryApplyForm(out DeviceProfile profile, out string password)
    {
        profile = _editing ?? new DeviceProfile();
        password = PasswordInput.Password;

        var address = AddressBox.Text.Trim();
        var username = NameBox.Text.Trim();

        if (address.Length == 0)
        {
            ShowError("Enter the server address.");
            return false;
        }

        if (username.Length == 0)
        {
            ShowError("Choose the display name this server should see.");
            return false;
        }

        profile.Address = address;
        profile.Username = username;
        profile.Label = LabelBox.Text.Trim();
        profile.RememberPassword = RememberCheck.IsChecked == true;
        _editing = profile;

        return true;
    }

    private void RefreshList(string? selectId)
    {
        _populating = true;

        DeviceList.ItemsSource = null;
        DeviceList.ItemsSource = _store.Devices;
        EmptyText.Visibility = _store.Devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (selectId is not null)
        {
            DeviceList.SelectedItem = _store.Devices.FirstOrDefault(device => device.Id == selectId);
        }

        _populating = false;
    }

    private void UpdateFingerprintText(DeviceProfile profile) =>
        FingerprintText.Text = string.IsNullOrWhiteSpace(profile.CertificateFingerprint)
            ? "No certificate pinned yet. Cyrix asks before trusting a self-signed certificate."
            : $"Pinned certificate · {profile.CertificateFingerprint}";
}
