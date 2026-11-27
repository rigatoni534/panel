using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Client.Pages;

public partial class ConsolePage : UserControl, IClientPage
{
    private AgentConsoleSession? _session;
    private string? _jobId;
    private int _generation;

    public ConsolePage()
    {
        InitializeComponent();
    }

    public void OnActivated(AgentClient? client)
    {
        var generation = ++_generation;

        if (client is null)
        {
            SetStatus("not connected");
            SetControls(false, false);
            return;
        }

        SetStatus("opening console…");
        SetControls(false, false);
        _ = OpenAsync(client, generation);
    }

    public void Reset()
    {
        ConsoleOutput.Clear();
        _jobId = null;
        SetStatus("not connected");
    }

    public void OnDeactivated()
    {
        _generation++;
        _jobId = null;
        SetControls(false, false);

        var session = _session;
        _session = null;

        if (session is not null)
        {
            session.EventReceived -= OnConsoleEventReceived;
            session.Closed -= OnConsoleSessionClosed;
            _ = session.DisposeAsync().AsTask();
        }
    }

    private async Task OpenAsync(AgentClient client, int generation)
    {
        try
        {
            var session = await client.OpenConsoleAsync();

            if (generation != _generation)
            {
                await session.DisposeAsync();
                return;
            }

            session.EventReceived += OnConsoleEventReceived;
            session.Closed += OnConsoleSessionClosed;
            _session = session;
            SetStatus("ready");
            SetControls(true, false);
        }
        catch (Exception ex)
        {
            if (generation == _generation)
            {
                SetStatus("unavailable");
                Append($"[console unavailable] {ex.Message}");
            }
        }
    }

    private void OnConsoleEventReceived(ConsoleEvent consoleEvent) =>
        Dispatcher.BeginInvoke(() => HandleConsoleEvent(consoleEvent));

    private void OnConsoleSessionClosed(string reason) =>
        Dispatcher.BeginInvoke(() =>
        {
            if (_session is null)
            {
                return;
            }

            SetStatus("disconnected");
            SetControls(false, false);
            Append($"[console closed] {reason}");
            _session = null;
            _jobId = null;
        });

    private void HandleConsoleEvent(ConsoleEvent consoleEvent)
    {
        switch (consoleEvent.Type)
        {
            case "started":
                _jobId = consoleEvent.JobId;
                SetStatus($"running · {consoleEvent.JobId}");
                SetControls(false, true);
                break;

            case "output":
                Append(consoleEvent.Text);
                break;

            case "exit":
                Append($"[{consoleEvent.Status}{(consoleEvent.ExitCode is int code ? $", exit {code}" : string.Empty)}]");
                _jobId = null;
                SetStatus("ready");
                SetControls(true, false);
                break;

            case "error":
                Append($"[error] {consoleEvent.Text}");
                SetStatus("error");
                SetControls(true, false);
                break;
        }
    }

    private async Task RunAsync()
    {
        var session = _session;
        var command = CommandBox.Text.Trim();

        if (session is null || command.Length == 0 || _jobId is not null)
        {
            return;
        }

        var shell = ShellBox.SelectedIndex == 1 ? "powershell" : "cmd";

        Append($"> {command}");
        CommandBox.Clear();
        SetStatus("starting…");

        try
        {
            await session.RunAsync(shell, command);
        }
        catch (Exception ex)
        {
            Append($"[send failed] {ex.Message}");
            SetStatus("ready");
        }
    }

    private async void Run_Click(object sender, RoutedEventArgs e) => await RunAsync();

    private async void Stop_Click(object sender, RoutedEventArgs e)
    {
        var session = _session;
        var jobId = _jobId;

        if (session is null || jobId is null)
        {
            return;
        }

        SetStatus("stopping…");

        try
        {
            await session.StopAsync(jobId);
        }
        catch (Exception ex)
        {
            Append($"[stop failed] {ex.Message}");
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => ConsoleOutput.Clear();

    private void CommandBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = RunAsync();
        }
    }

    private void Append(string? line)
    {
        var text = Formats.CleanTerminal(line);

        if (text.Length == 0)
        {
            return;
        }

        ConsoleOutput.AppendText(text + Environment.NewLine);
        ConsoleOutput.ScrollToEnd();
    }

    private void SetStatus(string status)
    {
        StatusText.Text = status;

        var accent = status.StartsWith("running", StringComparison.Ordinal) ||
            status is "starting…" or "opening console…" or "stopping…";
        var warning = status is "error" or "unavailable";
        var success = status == "ready";

        StatusPill.Background = (Brush)FindResource(
            warning ? "WarningBackgroundBrush" : success ? "SuccessBackgroundBrush" : accent ? "AccentSoftBrush" : "SubtleFillBrush");
        StatusText.Foreground = (Brush)FindResource(
            warning ? "WarningBrush" : success ? "SuccessBrush" : accent ? "AccentBrush" : "TextSecondaryBrush");
    }

    private void SetControls(bool canRun, bool canStop)
    {
        RunButton.IsEnabled = canRun;
        StopButton.IsEnabled = canStop;
        CommandBox.IsEnabled = canRun;
    }
}
