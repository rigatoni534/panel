using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using Cyrix.Infrastructure;
using Cyrix.Server.Platform;
using Cyrix.Server.Security;
using Cyrix.Shared;
using Wpf.Ui.Controls;

namespace Cyrix.Server.Ui;

public partial class ServerSetupWindow : FluentWindow
{
    private readonly ServerConfig? _existing;

    public ServerSetupWindow(ServerConfig? existing)
    {
        _existing = existing;
        InitializeComponent();
        WindowSizing.FitToWorkArea(this);

        AdminBar.Visibility = NativeMethods.IsUserAnAdmin() ? Visibility.Collapsed : Visibility.Visible;

        if (existing is not null)
        {
            HeadlineText.Text = "Cyrix server settings";
            InstallButton.Content = "Save and restart";
            PortBox.Text = existing.Port.ToString();
            HttpsToggle.IsChecked = existing.UseHttps;
            StartWithWindowsCheck.IsChecked = existing.StartWithWindows;
            AddToPathCheck.IsChecked = existing.AddToUserPath;
            RemoteInputToggle.IsChecked = existing.AllowRemoteInput;
            FileAccessToggle.IsChecked = existing.AllowFileAccess;
            PowerActionsToggle.IsChecked = existing.AllowPowerActions;
            EditPasswordHint.Visibility = Visibility.Visible;
            PasswordlessNotice.Visibility = Visibility.Collapsed;
        }

        PasswordInput.TextChanged += (_, _) => UpdatePasswordState();
        Loaded += (_, _) => UpdatePasswordState();
    }

    public event Action<ServerConfig>? SetupCompleted;

    private void UpdatePasswordState()
    {
        var passwordless = string.IsNullOrEmpty(PasswordInput.Password);

        if (_existing is not null)
        {
            PasswordlessNotice.Visibility = Visibility.Collapsed;
            return;
        }

        PasswordlessNotice.Visibility = passwordless ? Visibility.Visible : Visibility.Collapsed;

        if (!passwordless)
        {
            PasswordlessAck.IsChecked = false;
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        ErrorBar.Visibility = Visibility.Collapsed;
        WarningPanel.Visibility = Visibility.Collapsed;

        if (!int.TryParse(PortBox.Text.Trim(), out var port) || port is < 1024 or > 65535)
        {
            ShowError("Choose a port between 1024 and 65535.");
            return;
        }

        if (port != _existing?.Port && !IsPortFree(port))
        {
            ShowError($"Port {port} is already in use on this PC.");
            return;
        }

        var password = PasswordInput.Password;

        if (_existing is null && string.IsNullOrEmpty(password) && PasswordlessAck.IsChecked != true)
        {
            ShowError("Set a password, or acknowledge passwordless mode.");
            return;
        }

        InstallButton.IsEnabled = false;
        StatusText.Text = "Applying settings…";

        try
        {
            var config = ServerConfigStore.TryLoad() ?? new ServerConfig();
            config.Port = port;
            config.UseHttps = HttpsToggle.IsChecked == true;
            config.StartWithWindows = StartWithWindowsCheck.IsChecked == true;
            config.AddToUserPath = AddToPathCheck.IsChecked == true;
            config.DisplayName = Environment.MachineName;
            config.AllowRemoteInput = RemoteInputToggle.IsChecked == true;
            config.AllowFileAccess = FileAccessToggle.IsChecked == true;
            config.AllowPowerActions = PowerActionsToggle.IsChecked == true;

            if (!string.IsNullOrEmpty(password))
            {
                var (salt, key) = AuthCrypto.CreateVerifier(password);
                config.PasswordSalt = salt;
                config.PasswordKey = key;
                config.PasswordIterations = AuthCrypto.DefaultIterations;
            }
            else if (_existing is null)
            {
                config.PasswordSalt = null;
                config.PasswordKey = null;
            }

            if (config.UseHttps)
            {
                StatusText.Text = "Creating the HTTPS certificate…";
                CertificateManager.Ensure(config);
            }

            ServerConfigStore.Save(config);

            var warnings = new List<string>();

            if (config.StartWithWindows)
            {
                var elevated = NativeMethods.IsUserAnAdmin();
                var startup = StartupManager.Install(elevated);

                if (!startup.Ok)
                {
                    warnings.Add("Could not create the start-with-Windows task. Run setup as administrator.");
                }
            }
            else
            {
                StartupManager.Remove();
            }

            if (config.AddToUserPath)
            {
                PathManager.AddToUserPath(Paths.ExeDirectory);
            }

            if (FirewallCheck.IsChecked == true)
            {
                if (NativeMethods.IsUserAnAdmin())
                {
                    var firewall = FirewallManager.EnsureRule(port);

                    if (!firewall.Ok)
                    {
                        warnings.Add("Windows Firewall was not updated. Other devices may not be able to connect.");
                    }
                }
                else
                {
                    warnings.Add("Firewall rule skipped because Cyrix is not elevated.");
                }
            }

            if (warnings.Count > 0)
            {
                WarningText.Text = string.Join(Environment.NewLine, warnings);
                WarningPanel.Visibility = Visibility.Visible;
            }

            SummaryText.Text = $"Port {port} · {(config.UseHttps ? "HTTPS" : "HTTP")} · {(config.HasPassword ? "password set" : "passwordless")}";
            StatusText.Text = "Starting the agent…";

            SetupCompleted?.Invoke(config);
        }
        catch (Exception ex)
        {
            Log.Error("Setup failed", ex);
            ShowError(ex.Message);
            StatusText.Text = string.Empty;
            InstallButton.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (AppRuntime.Current.Host is null && AppRuntime.Current.Dashboard is null)
        {
            Application.Current.Shutdown();
            return;
        }

        Close();
    }

    private void RestartAdmin_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Paths.ExePath, "--setup")
            {
                UseShellExecute = true,
                Verb = "runas",
            });

            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            ShowError($"Could not restart elevated: {ex.Message}");
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBar.Visibility = Visibility.Visible;
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Any, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
