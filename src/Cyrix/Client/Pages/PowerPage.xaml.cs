using System.Windows;
using System.Windows.Controls;
using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Client.Pages;

public partial class PowerPage : UserControl, IClientPage
{
    private AgentClient? _client;

    public PowerPage()
    {
        InitializeComponent();
    }

    public void OnActivated(AgentClient? client)
    {
        _client = client;
        StatusText.Text = client is null ? "Not connected." : "Ready. Choose an action.";
    }

    public void OnDeactivated()
    {
        _client = null;
    }

    private async void Action_Click(object sender, RoutedEventArgs e)
    {
        var client = _client;

        if (client is null || sender is not FrameworkElement { Tag: string action })
        {
            return;
        }

        var delay = SelectedDelay();
        var force = ForceCheck.IsChecked == true && action is "restart" or "shutdown";

        if (action == "lock" || action == "sleep" || action == "cancel")
        {
            delay = 0;
        }

        if (MessageBox.Show(
                Window.GetWindow(this),
                ConfirmMessage(action, delay, force),
                "Confirm power action",
                MessageBoxButton.YesNo,
                action == "lock" || action == "cancel" ? MessageBoxImage.Question : MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await client.RunPowerActionAsync(action, delay, force);
            StatusText.Text = $"{Label(action)} sent · {DateTime.Now:HH:mm:ss}";
            Log.Info($"Sent power action '{action}' to the remote PC");
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Power action failed: {ex.Message}";
            MessageBox.Show(
                Window.GetWindow(this),
                ex.Message,
                "Could not run the power action",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private int SelectedDelay() =>
        DelayBox.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var seconds)
            ? seconds
            : 0;

    private static string Label(string action) => action switch
    {
        "lock" => "Lock",
        "sleep" => "Sleep",
        "restart" => "Restart",
        "shutdown" => "Shut down",
        "logoff" => "Sign out",
        "cancel" => "Cancel pending shutdown",
        _ => action,
    };

    private static string ConfirmMessage(string action, int delay, bool force)
    {
        var countdown = delay > 0 ? $" in {delay} seconds" : " now";
        var forced = force ? " Apps will be closed without saving." : " Apps may block the action.";

        return action switch
        {
            "lock" => "Lock the remote PC now?",
            "sleep" => "Put the remote PC to sleep now?",
            "restart" => $"Restart the remote PC{countdown}?{forced}",
            "shutdown" => $"Shut down the remote PC{countdown}?{forced}",
            "logoff" => "Sign the current user out of the remote PC now? Unsaved work will be lost.",
            "cancel" => "Cancel a pending restart or shut down on the remote PC?",
            _ => $"Run {action} on the remote PC?",
        };
    }

}
