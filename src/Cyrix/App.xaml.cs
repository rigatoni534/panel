using System.Windows;
using Cyrix.Cli;
using Cyrix.Infrastructure;
using Cyrix.Server;
using Cyrix.Ui;

namespace Cyrix;

public partial class App : Application
{
    private SingleInstance? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled UI exception", args.Exception);
            MessageBox.Show(args.Exception.Message, "Cyrix", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        var options = CommandLine.Parse(e.Args);

        if (options.ShowHelp || options.ShowVersion)
        {
            ConsoleBridge.Attach();

            if (options.ShowVersion)
            {
                ConsoleBridge.WriteLine($"Cyrix {typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.5.0"}");
            }
            else
            {
                PrintHelp();
            }

            ConsoleBridge.Detach();
            Shutdown();
            return;
        }

        _instance = new SingleInstance();

        if (!_instance.IsFirstInstance)
        {
            var command = options.Mode == AppMode.Client ? "show-client" : "show";

            if (!SingleInstance.TrySend(command))
            {
                MessageBox.Show(
                    "Cyrix is already running but did not respond. Open it from the notification area.",
                    "Cyrix",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            Shutdown();
            return;
        }

        _instance.CommandReceived += OnIpcCommand;

        ThemeService.Initialize();
        AppRuntime.Current.Initialize();

        if (options.Setup)
        {
            AppRuntime.Current.ShowServerSetup(ServerConfigStore.TryLoad());
            return;
        }

        if (options.Mode == AppMode.Client)
        {
            AppRuntime.Current.ShowClient();
            return;
        }

        var config = ServerConfigStore.TryLoad();

        if (config is null)
        {
            AppRuntime.Current.ShowWelcome();
            return;
        }

        AppRuntime.Current.Config = config;
        _ = StartServerAsync(showDashboard: options.Gui);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        AppRuntime.Current.Dispose();
        base.OnExit(e);
    }

    private async Task StartServerAsync(bool showDashboard)
    {
        try
        {
            await AppRuntime.Current.StartAgentAsync(showDashboard);
        }
        catch (Exception ex)
        {
            Log.Error("Could not start the agent", ex);
            AppRuntime.Current.ShowDashboard();
            MessageBox.Show(ex.Message, "Cyrix could not start", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnIpcCommand(string command)
    {
        Dispatcher.Invoke(() =>
        {
            switch (command.Trim().ToLowerInvariant())
            {
                case "show":
                    AppRuntime.Current.ShowDashboard();
                    break;
                case "show-client":
                    AppRuntime.Current.ShowClient();
                    break;
                case "exit":
                    AppRuntime.Current.Shutdown();
                    break;
            }
        });
    }

    private static void PrintHelp()
    {
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.5.0";

        ConsoleBridge.WriteLine($"Cyrix {version} - remote management for Windows devices");
        ConsoleBridge.WriteLine();
        ConsoleBridge.WriteLine("Usage: cyrix [options]");
        ConsoleBridge.WriteLine();
        ConsoleBridge.WriteLine("  --gui          Open the Cyrix window for the running instance");
        ConsoleBridge.WriteLine("  --server       Run the server agent (tray only)");
        ConsoleBridge.WriteLine("  --client       Open the client shell");
        ConsoleBridge.WriteLine("  --setup        Open the server setup window");
        ConsoleBridge.WriteLine("  --version      Show the version");
        ConsoleBridge.WriteLine("  --help         Show this help");
        ConsoleBridge.WriteLine();
        ConsoleBridge.WriteLine("First launch asks whether this PC is a server or a client.");
    }
}
