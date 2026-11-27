using System.Windows;
using Cyrix.Infrastructure;
using Wpf.Ui.Controls;

namespace Cyrix.Ui;

public partial class WelcomeWindow : FluentWindow
{
    public WelcomeWindow()
    {
        InitializeComponent();
        WindowSizing.FitToWorkArea(this);
    }

    public event EventHandler? ServerRequested;

    public event EventHandler? ClientRequested;

    private void Server_Click(object sender, RoutedEventArgs e) => ServerRequested?.Invoke(this, EventArgs.Empty);

    private void Client_Click(object sender, RoutedEventArgs e) => ClientRequested?.Invoke(this, EventArgs.Empty);
}
