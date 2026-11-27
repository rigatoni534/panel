using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Cyrix.Client.Pages;
using Cyrix.Infrastructure;
using Cyrix.Shared;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace Cyrix.Client;

public partial class ClientShellWindow : FluentWindow
{
    private readonly DeviceProfileStore _store = DeviceProfileStore.Load();
    private readonly DevicesPage _devices;
    private readonly OverviewPage _overview;
    private readonly RemoteDesktopPage _remoteDesktop;
    private readonly FilesPage _files;
    private readonly ConsolePage _console;
    private readonly ProcessesPage _processes;
    private readonly ActivityPage _activity;
    private readonly PowerPage _power;

    private AgentClient? _client;
    private DeviceProfile? _activeProfile;
    private IClientPage? _currentPage;
    private bool _connecting;
    private bool _navigating;
    private bool _closing;
    private bool _closeApproved;

    public ClientShellWindow()
    {
        InitializeComponent();
        WindowSizing.FitToWorkArea(this);

        PreviewKeyDown += Shell_PreviewKeyDown;

        _devices = new DevicesPage(_store);
        _overview = new OverviewPage();
        _remoteDesktop = new RemoteDesktopPage();
        _files = new FilesPage();
        _console = new ConsolePage();
        _processes = new ProcessesPage();
        _activity = new ActivityPage();
        _power = new PowerPage();

        _devices.ConnectRequested += ConnectAsync;
        _devices.DisconnectRequested += () => DisconnectAsync(revoke: true);
        _overview.DisconnectRequested += () => DisconnectAsync(revoke: true);

        VersionText.Text = $"Cyrix {typeof(ClientShellWindow).Assembly.GetName().Version?.ToString(3) ?? "0.5.0"} · client";

        Navigate("devices");
        UpdateConnectionUi();
    }

    private async Task ConnectAsync(DeviceProfile profile, string password, bool remember)
    {
        if (_connecting)
        {
            return;
        }

        _connecting = true;

        if (_client is not null)
        {
            await DisconnectAsync(revoke: true);
        }

        _devices.SetBusy(true, "Connecting…");
        HideBanner();

        var client = new AgentClient();

        try
        {
            var hello = await client.ConnectAsync(
                profile.Address,
                profile.Username,
                password,
                fingerprint => ConfirmCertificate(profile, fingerprint));

            _client = client;
            _activeProfile = profile;
            client.ConnectionLost += OnConnectionLost;

            if (remember && password.Length > 0)
            {
                _store.RememberPassword(profile, password);
            }
            else
            {
                DeviceProfileStore.ForgetPassword(profile);
            }

            profile.LastConnectedAt = DateTimeOffset.Now;
            profile.LastServerName = string.IsNullOrWhiteSpace(hello.DisplayName) ? hello.MachineName : hello.DisplayName;

            if (string.IsNullOrWhiteSpace(profile.Label))
            {
                profile.Label = profile.LastServerName;
            }

            if (!string.IsNullOrWhiteSpace(hello.CertificateFingerprint))
            {
                profile.CertificateFingerprint = hello.CertificateFingerprint;
            }

            _store.Upsert(profile);

            _devices.SetConnected(hello);
            UpdateConnectionUi();
            Navigate("overview");
            Log.Info($"Client connected to {hello.MachineName} at {client.BaseUrl}");
        }
        catch (Exception ex)
        {
            Log.Warn($"Client connection failed: {ex.Message}");
            client.Dispose();
            _devices.SetConnected(null);
            _devices.ShowError(ex.Message);
            UpdateConnectionUi();
        }
        finally
        {
            _connecting = false;
            _devices.SetBusy(false, null);
        }
    }

    private async Task DisconnectAsync(bool revoke)
    {
        var client = _client;
        _client = null;
        _activeProfile = null;

        if (client is not null)
        {
            client.ConnectionLost -= OnConnectionLost;

            try
            {
                if (revoke)
                {
                    await client.SignOutAsync();
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Client sign-out was not clean: {ex.Message}");
            }

            client.Dispose();
            _console.Reset();
            Log.Info("Client disconnected");
        }

        _devices.SetConnected(null);
        UpdateConnectionUi();
    }

    private void OnConnectionLost(string reason)
    {
        Dispatcher.BeginInvoke(async () =>
        {
            if (_closing || _client is null)
            {
                return;
            }

            await DisconnectAsync(revoke: false);
            ShowBanner($"Connection lost: {reason}");
            Log.Warn($"Client connection lost: {reason}");
        });
    }

    private bool ConfirmCertificate(DeviceProfile profile, string fingerprint)
    {
        if (DeviceProfileStore.MatchesFingerprint(profile.CertificateFingerprint, fingerprint))
        {
            return true;
        }

        if (!Dispatcher.CheckAccess())
        {
            return Dispatcher.Invoke(() => ConfirmCertificate(profile, fingerprint));
        }

        var result = MessageBox.Show(
            this,
            $"This server uses a self-signed certificate.\n\nSHA-256 fingerprint:\n{fingerprint}\n\nOnly trust it if it matches the fingerprint shown on the server's Cyrix dashboard. The fingerprint is pinned to this saved device.",
            "Trust this server?",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
        {
            return false;
        }

        profile.CertificateFingerprint = fingerprint;
        _store.Upsert(profile);
        return true;
    }

    private void Navigate(string tag)
    {
        if (tag != "devices" && _client is null)
        {
            tag = "devices";
        }

        var (view, page) = tag switch
        {
            "overview" => ((FrameworkElement)_overview, (IClientPage)_overview),
            "remote" => ((FrameworkElement)_remoteDesktop, (IClientPage)_remoteDesktop),
            "files" => ((FrameworkElement)_files, (IClientPage)_files),
            "console" => ((FrameworkElement)_console, (IClientPage)_console),
            "processes" => ((FrameworkElement)_processes, (IClientPage)_processes),
            "activity" => ((FrameworkElement)_activity, (IClientPage)_activity),
            "power" => ((FrameworkElement)_power, (IClientPage)_power),
            _ => ((FrameworkElement)_devices, (IClientPage)_devices),
        };

        if (!ReferenceEquals(PageHost.Content, view))
        {
            _currentPage?.OnDeactivated();
            _currentPage = page;
            PageHost.Content = view;
            view.BeginAnimation(
                UIElement.OpacityProperty,
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
            _currentPage.OnActivated(_client);
        }

        SetNavChecked(tag);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_navigating || sender is not RadioButton { Tag: string tag })
        {
            return;
        }

        Navigate(tag);
    }

    private void SetNavChecked(string tag)
    {
        _navigating = true;

        try
        {
            OverviewNav.IsChecked = tag == "overview";
            RemoteDesktopNav.IsChecked = tag == "remote";
            FilesNav.IsChecked = tag == "files";
            ConsoleNav.IsChecked = tag == "console";
            ProcessesNav.IsChecked = tag == "processes";
            ActivityNav.IsChecked = tag == "activity";
            PowerNav.IsChecked = tag == "power";
            DevicesNav.IsChecked = tag == "devices";
        }
        finally
        {
            _navigating = false;
        }
    }

    private void UpdateConnectionUi()
    {
        var connected = _client is not null;

        OverviewNav.IsEnabled = connected;
        RemoteDesktopNav.IsEnabled = connected;
        FilesNav.IsEnabled = connected;
        ConsoleNav.IsEnabled = connected;
        ProcessesNav.IsEnabled = connected;
        ActivityNav.IsEnabled = connected;
        PowerNav.IsEnabled = connected;
        SessionCard.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;

        if (connected)
        {
            SessionName.Text = _activeProfile?.Title ?? _client?.Hello?.MachineName ?? "Connected";
            SessionAddress.Text = _activeProfile?.Address ?? _client?.BaseUrl ?? string.Empty;
            return;
        }

        if (PageHost.Content is not DevicesPage)
        {
            Navigate("devices");
        }
        else
        {
            SetNavChecked("devices");
        }
    }

    private void ShowBanner(string message)
    {
        Banner.Message = message;
        Banner.IsOpen = true;
    }

    private void HideBanner() => Banner.IsOpen = false;

    private void Theme_Click(object sender, RoutedEventArgs e) => ThemeService.Toggle();

    private void Shell_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control)
        {
            return;
        }

        var tag = e.Key switch
        {
            Key.D1 => "overview",
            Key.D2 => "remote",
            Key.D3 => "files",
            Key.D4 => "console",
            Key.D5 => "processes",
            Key.D6 => "activity",
            Key.D7 => "power",
            Key.D8 => "devices",
            _ => null,
        };

        if (tag is null)
        {
            return;
        }

        Navigate(tag);
        e.Handled = true;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (!_closeApproved && _client is not null)
        {
            e.Cancel = true;
            _closing = true;
            _devices.SetBusy(true, "Disconnecting…");
            await DisconnectAsync(revoke: true);
            _devices.SetBusy(false, null);
            _closeApproved = true;
            Close();
            return;
        }

        _closing = true;
        base.OnClosing(e);
    }
}
