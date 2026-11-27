using System.Drawing;
using System.Windows.Forms;
using Cyrix.Infrastructure;

namespace Cyrix.Server.Ui;

public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _statusItem;
    private ServerConfig? _config;

    public TrayIcon(Action open, Action exit)
    {
        _statusItem = new ToolStripMenuItem("Status: starting") { Enabled = false };

        var menu = new ContextMenuStrip();
        menu.Items.Add(new ToolStripMenuItem("Open Cyrix", null, (_, _) => open()));
        menu.Items.Add(new ToolStripMenuItem("Copy server address", null, (_, _) => CopyAddress()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => exit()));

        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Cyrix",
            Visible = true,
            ContextMenuStrip = menu,
        };

        _icon.DoubleClick += (_, _) => open();
    }

    public void Update(ServerConfig? config, bool running)
    {
        _config = config;

        var status = running && config is not null
            ? $"Running on port {config.Port}"
            : "Stopped";

        _statusItem.Text = $"Status: {status}";

        var tooltip = running && config is not null ? $"Cyrix - running ({config.Port})" : "Cyrix - stopped";

        try
        {
            _icon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        }
        catch
        {
            // NotifyIcon text limits vary.
        }
    }

    public void ShowBalloon(string title, string message)
    {
        try
        {
            _icon.ShowBalloonTip(3000, title, message, ToolTipIcon.Info);
        }
        catch
        {
            // Balloons are best effort.
        }
    }

    private void CopyAddress()
    {
        if (_config is null)
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(_config.Url);
        }
        catch
        {
            // Clipboard may be busy.
        }
    }

    private static Icon LoadIcon()
    {
        try
        {
            return Icon.ExtractAssociatedIcon(Paths.ExePath) ?? SystemIcons.Application;
        }
        catch
        {
            return SystemIcons.Application;
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
