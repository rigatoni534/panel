using System.Windows;
using Cyrix.Client;
using Cyrix.Infrastructure;
using Cyrix.Server;
using Cyrix.Server.Ui;
using Cyrix.Ui;

namespace Cyrix;

public sealed class AppRuntime
{
    private bool _disposed;

    public static AppRuntime Current { get; } = new();

    public ServerConfig? Config { get; set; }

    public AgentHost? Host { get; private set; }

    public TrayIcon? Tray { get; private set; }

    public ServerDashboardWindow? Dashboard { get; private set; }

    public ClientShellWindow? ClientShell { get; private set; }

    public bool IsShuttingDown { get; private set; }

    public void Initialize()
    {
        Paths.Ensure();
        Log.Info("Cyrix started");
    }

    public async Task StartAgentAsync(bool showDashboard)
    {
        if (Config is null)
        {
            throw new InvalidOperationException("Cyrix has not been set up on this PC yet.");
        }

        if (Host is { IsRunning: true })
        {
            if (showDashboard)
            {
                ShowDashboard();
            }

            return;
        }

        await StopAgentAsync();

        var host = new AgentHost(Config);

        host.RemoteControlStarted += session =>
        {
            var dispatcher = Application.Current?.Dispatcher;
            dispatcher?.BeginInvoke(() =>
                Tray?.ShowBalloon(
                    "Remote desktop active",
                    Config?.AllowRemoteInput == false
                        ? $"{session.Username} can see this PC (view-only)."
                        : $"{session.Username} can see and control this PC."));
        };

        try
        {
            await host.StartAsync();
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }

        Host = host;
        EnsureTray();
        Tray?.Update(Config, true);

        if (showDashboard)
        {
            ShowDashboard();
        }
    }

    public async Task StopAgentAsync()
    {
        var host = Host;
        Host = null;

        if (host is not null)
        {
            await host.DisposeAsync();
        }

        Tray?.Update(Config, false);
    }

    public async Task ApplyConfigAsync(ServerConfig config)
    {
        await StopAgentAsync();

        Config = config;
        Tray?.Update(Config, false);

        try
        {
            await StartAgentAsync(showDashboard: true);
        }
        catch (Exception ex)
        {
            Log.Error("Could not start the agent with the new settings", ex);
            ShowDashboard();
            MessageBox.Show(ex.Message, "Cyrix could not start", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    public void ShowWelcome()
    {
        var welcome = new WelcomeWindow();
        var chosen = false;

        welcome.ServerRequested += (_, _) =>
        {
            chosen = true;
            welcome.Close();
            ShowServerSetup(null);
        };

        welcome.ClientRequested += (_, _) =>
        {
            chosen = true;
            welcome.Close();
            ShowClient();
        };

        welcome.Closed += (_, _) =>
        {
            if (!chosen)
            {
                Shutdown();
            }
        };

        welcome.Show();
    }

    public void ShowServerSetup(ServerConfig? existing)
    {
        var window = new ServerSetupWindow(existing);

        window.SetupCompleted += async config =>
        {
            window.Close();
            await ApplyConfigAsync(config);
        };

        window.Show();
        window.Activate();
    }

    public void ShowClient()
    {
        if (ClientShell is not null)
        {
            ClientShell.Show();

            if (ClientShell.WindowState == WindowState.Minimized)
            {
                ClientShell.WindowState = WindowState.Normal;
            }

            ClientShell.Activate();
            return;
        }

        ClientShell = new ClientShellWindow();

        ClientShell.Closed += (_, _) =>
        {
            ClientShell = null;

            if (Host is null)
            {
                Shutdown();
            }
        };

        ClientShell.Show();
        ClientShell.Activate();
    }

    public void ShowDashboard()
    {
        if (Dashboard is not null)
        {
            Dashboard.Show();

            if (Dashboard.WindowState == WindowState.Minimized)
            {
                Dashboard.WindowState = WindowState.Normal;
            }

            Dashboard.Activate();
            return;
        }

        Dashboard = new ServerDashboardWindow();
        Dashboard.Closed += (_, _) => Dashboard = null;
        Dashboard.Show();
        Dashboard.Activate();
    }

    public void NotifyHidden()
    {
        Tray?.ShowBalloon("Cyrix is still running", "Open it again with cyrix --gui.");
    }

    public void ShowStartupError(string message)
    {
        MessageBox.Show(message, "Cyrix", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public void Shutdown()
    {
        if (IsShuttingDown)
        {
            return;
        }

        IsShuttingDown = true;

        try
        {
            Tray?.Dispose();
            Tray = null;
        }
        catch
        {
            // Ignore.
        }

        var host = Host;
        Host = null;

        if (host is not null)
        {
            try
            {
                host.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
            }
            catch
            {
                // Ignore.
            }
        }

        Log.Info("Cyrix shutting down");
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Tray?.Dispose();
        Tray = null;

        try
        {
            Host?.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Ignore.
        }

        Host = null;
    }

    private void EnsureTray()
    {
        Tray ??= new TrayIcon(ShowDashboard, Shutdown);
    }
}
