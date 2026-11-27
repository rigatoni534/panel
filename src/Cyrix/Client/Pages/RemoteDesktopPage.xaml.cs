using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cyrix.Shared;

namespace Cyrix.Client.Pages;

public partial class RemoteDesktopPage : UserControl, IClientPage
{
    private readonly DispatcherTimer _statsTimer;
    private readonly Stopwatch _moveClock = Stopwatch.StartNew();
    private readonly HashSet<int> _pressedKeys = new();

    private AgentClient? _client;
    private RemoteDesktopSession? _session;
    private BitmapSource? _pendingFrame;
    private int _renderQueued;
    private int _generation;
    private int _frameWidth;
    private int _frameHeight;
    private int _frames;
    private long _lastMoveAt;
    private double _lastX;
    private double _lastY;
    private string? _pressedButton;
    private bool _inputEnabled;
    private bool _streaming;

    public RemoteDesktopPage()
    {
        InitializeComponent();

        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statsTimer.Tick += (_, _) => UpdateStats();
    }

    public void OnActivated(AgentClient? client)
    {
        _client = client;

        if (client is null)
        {
            return;
        }

        _statsTimer.Start();
        _ = StartStreamAsync();
    }

    public void OnDeactivated()
    {
        _generation++;
        _statsTimer.Stop();
        ReleaseSessionInputs();
        _client = null;
        _streaming = false;
        _pendingFrame = null;
        _frameWidth = 0;
        _frameHeight = 0;

        var session = _session;
        _session = null;

        if (session is not null)
        {
            Detach(session);
            _ = session.DisposeAsync().AsTask();
        }

        if (Mouse.Captured == ScreenSurface)
        {
            ScreenSurface.ReleaseMouseCapture();
        }

        ScreenImage.Source = null;
        StatsText.Text = string.Empty;
        ViewOnlyBar.Visibility = Visibility.Collapsed;
        StartButton.Content = "Start";
        StartButton.IsEnabled = true;
        StatusText.Text = "Idle · not connected";
        OverlayTitle.Text = "Remote desktop";
        OverlayText.Text = "Open Remote desktop to start a new session.";
        Overlay.Visibility = Visibility.Visible;
    }

    private async Task StartStreamAsync()
    {
        var client = _client;

        if (client is null || _session is not null)
        {
            return;
        }

        var generation = _generation;

        _inputEnabled = false;
        ViewOnlyBar.Visibility = Visibility.Collapsed;
        StartButton.IsEnabled = false;
        Overlay.Visibility = Visibility.Visible;
        OverlayTitle.Text = "Connecting…";
        OverlayText.Text = $"Opening a remote desktop session with {client.Hello?.MachineName ?? "the server"}.";
        StatusText.Text = "Connecting…";

        try
        {
            var session = await RemoteDesktopSession.ConnectAsync(client.BaseUrl, client.Token);

            if (generation != _generation)
            {
                await session.DisposeAsync();
                return;
            }

            session.FrameReceived += OnFrameReceived;
            session.StatusReceived += OnStatusReceived;
            session.Closed += OnSessionClosed;
            _session = session;
            _streaming = true;
            StartButton.Content = "Stop";

            var preset = CurrentPreset();
            await session.StartAsync(preset.MaxWidth, preset.Quality, preset.MaxFps);
            StatusText.Text = "Waiting for the first frame…";
        }
        catch (Exception ex)
        {
            if (generation == _generation)
            {
                var failed = _session;
                _session = null;

                if (failed is not null)
                {
                    Detach(failed);
                    _ = failed.DisposeAsync().AsTask();
                }

                OverlayTitle.Text = "Could not start remote desktop";
                OverlayText.Text = ex.Message;
                StatusText.Text = "Error";
                _streaming = false;
                StartButton.Content = "Start";
            }
        }
        finally
        {
            if (generation == _generation)
            {
                StartButton.IsEnabled = true;
            }
        }
    }

    private async Task StopStreamAsync(bool showOverlay)
    {
        ReleaseSessionInputs();
        _streaming = false;

        var session = _session;
        _session = null;

        if (session is not null)
        {
            Detach(session);

            try
            {
                await session.StopAsync();
            }
            catch
            {
                // Closing is best effort.
            }

            await session.DisposeAsync();
        }

        if (Mouse.Captured == ScreenSurface)
        {
            ScreenSurface.ReleaseMouseCapture();
        }

        StatsText.Text = string.Empty;
        StartButton.Content = "Start";
        StartButton.IsEnabled = true;

        if (showOverlay)
        {
            StatusText.Text = "Stopped";
            OverlayTitle.Text = "Stream stopped";
            OverlayText.Text = "Click Start to resume viewing this PC.";
            Overlay.Visibility = Visibility.Visible;
        }
    }

    private void Detach(RemoteDesktopSession session)
    {
        session.FrameReceived -= OnFrameReceived;
        session.StatusReceived -= OnStatusReceived;
        session.Closed -= OnSessionClosed;
    }

    private (int MaxWidth, int Quality, int MaxFps) CurrentPreset() =>
        QualityBox.SelectedIndex switch
        {
            0 => (1024, 45, 5),
            2 => (3840, 75, 12),
            _ => (1600, 60, 8),
        };

    private async void StartStop_Click(object sender, RoutedEventArgs e)
    {
        if (_session is null)
        {
            await StartStreamAsync();
        }
        else
        {
            await StopStreamAsync(showOverlay: true);
        }
    }

    private void Quality_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || _session is null)
        {
            return;
        }

        _ = RestartAsync();
    }

    private async Task RestartAsync()
    {
        await StopStreamAsync(showOverlay: false);

        if (_client is not null)
        {
            await StartStreamAsync();
        }
    }

    private void OnFrameReceived(BitmapSource frame)
    {
        _pendingFrame = frame;

        if (Interlocked.Exchange(ref _renderQueued, 1) != 0)
        {
            return;
        }

        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(RenderPendingFrame));
    }

    private void RenderPendingFrame()
    {
        Volatile.Write(ref _renderQueued, 0);

        var frame = Interlocked.Exchange(ref _pendingFrame, null);

        if (frame is null)
        {
            return;
        }

        ScreenImage.Source = frame;
        _frameWidth = frame.PixelWidth;
        _frameHeight = frame.PixelHeight;
        _frames++;
        Overlay.Visibility = Visibility.Collapsed;
        StatusText.Text = $"Live · {_frameWidth}×{_frameHeight}";
    }

    private void OnStatusReceived(DesktopServerMessage message) =>
        Dispatcher.BeginInvoke(() =>
        {
            _inputEnabled = message.InputEnabled;
            ViewOnlyBar.Visibility = _inputEnabled ? Visibility.Collapsed : Visibility.Visible;

            if (message.Type == "error")
            {
                StatusText.Text = message.Message;

                if (_frameWidth == 0)
                {
                    OverlayTitle.Text = "Waiting for the screen";
                    OverlayText.Text = message.Message;
                    Overlay.Visibility = Visibility.Visible;
                }

                return;
            }

            if (_frameWidth == 0 && message.Message.Length > 0)
            {
                OverlayText.Text = message.Message;
            }
        });

    private void OnSessionClosed(string reason) =>
        Dispatcher.BeginInvoke(() =>
        {
            var session = _session;

            if (session is null)
            {
                return;
            }

            _session = null;
            _streaming = false;
            _pressedKeys.Clear();
            _pressedButton = null;
            Detach(session);
            _ = session.DisposeAsync().AsTask();

            _inputEnabled = false;
            ViewOnlyBar.Visibility = Visibility.Collapsed;
            StartButton.Content = "Start";
            StartButton.IsEnabled = true;
            StatusText.Text = "Disconnected";
            OverlayTitle.Text = "Session ended";
            OverlayText.Text = reason;
            Overlay.Visibility = Visibility.Visible;
        });

    private void UpdateStats()
    {
        if (!_streaming)
        {
            return;
        }

        var frames = _frames;
        _frames = 0;
        StatsText.Text = _frameWidth == 0
            ? "waiting for frames…"
            : $"{_frameWidth}×{_frameHeight} · {frames} fps";
    }

    private bool CanSendInput() => _session is not null && _streaming && _inputEnabled;

    private void ReleaseSessionInputs()
    {
        var session = _session;
        var button = _pressedButton;

        if (session is not null && _inputEnabled)
        {
            foreach (var virtualKey in _pressedKeys)
            {
                _ = SendInputCoreAsync(session, new DesktopClientMessage
                {
                    Op = "input",
                    Kind = "keyup",
                    VirtualKey = virtualKey,
                });
            }

            if (button is not null)
            {
                _ = SendInputCoreAsync(session, new DesktopClientMessage
                {
                    Op = "input",
                    Kind = "mouseup",
                    Button = button,
                    X = _lastX,
                    Y = _lastY,
                });
            }
        }

        _pressedKeys.Clear();
        _pressedButton = null;
    }

    private void SendInputMessage(DesktopClientMessage message)
    {
        var session = _session;

        if (session is null || !_inputEnabled)
        {
            return;
        }

        _ = SendInputCoreAsync(session, message);
    }

    private static async Task SendInputCoreAsync(RemoteDesktopSession session, DesktopClientMessage message)
    {
        try
        {
            await session.SendInputAsync(message);
        }
        catch
        {
            // Input is best effort; a closed session is reported by the receive loop.
        }
    }

    private void ScreenSurface_MouseMove(object sender, MouseEventArgs e)
    {
        if (!CanSendInput())
        {
            return;
        }

        var now = _moveClock.ElapsedMilliseconds;

        if (now - _lastMoveAt < 16)
        {
            return;
        }

        _lastMoveAt = now;

        if (!TryNormalize(e.GetPosition(ScreenSurface), out var x, out var y))
        {
            return;
        }

        _lastX = x;
        _lastY = y;
        SendInputMessage(new DesktopClientMessage { Op = "input", Kind = "mousemove", X = x, Y = y });
    }

    private void ScreenSurface_MouseDown(object sender, MouseButtonEventArgs e)
    {
        ScreenSurface.Focus();

        if (!CanSendInput() || _pressedButton is not null)
        {
            return;
        }

        var button = e.ChangedButton switch
        {
            MouseButton.Left => "left",
            MouseButton.Right => "right",
            MouseButton.Middle => "middle",
            _ => null,
        };

        if (button is null || !TryNormalize(e.GetPosition(ScreenSurface), out var x, out var y))
        {
            return;
        }

        _pressedButton = button;
        _lastX = x;
        _lastY = y;
        ScreenSurface.CaptureMouse();

        SendInputMessage(new DesktopClientMessage
        {
            Op = "input",
            Kind = "mousedown",
            Button = button,
            X = x,
            Y = y,
        });

        e.Handled = true;
    }

    private void ScreenSurface_MouseUp(object sender, MouseButtonEventArgs e)
    {
        var button = _pressedButton;

        if (button is null)
        {
            return;
        }

        _pressedButton = null;

        if (TryNormalize(e.GetPosition(ScreenSurface), out var x, out var y))
        {
            _lastX = x;
            _lastY = y;
        }

        if (Mouse.Captured == ScreenSurface)
        {
            ScreenSurface.ReleaseMouseCapture();
        }

        SendInputMessage(new DesktopClientMessage
        {
            Op = "input",
            Kind = "mouseup",
            Button = button,
            X = _lastX,
            Y = _lastY,
        });

        e.Handled = true;
    }

    private void ScreenSurface_LostMouseCapture(object sender, MouseEventArgs e)
    {
        var button = _pressedButton;

        if (button is null)
        {
            return;
        }

        _pressedButton = null;

        SendInputMessage(new DesktopClientMessage
        {
            Op = "input",
            Kind = "mouseup",
            Button = button,
            X = _lastX,
            Y = _lastY,
        });
    }

    private void ScreenSurface_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!CanSendInput() || !TryNormalize(e.GetPosition(ScreenSurface), out var x, out var y))
        {
            return;
        }

        SendInputMessage(new DesktopClientMessage
        {
            Op = "input",
            Kind = "wheel",
            Delta = e.Delta,
            X = x,
            Y = y,
        });

        e.Handled = true;
    }

    private void ScreenSurface_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!CanSendInput())
        {
            return;
        }

        if (e.IsRepeat)
        {
            e.Handled = true;
            return;
        }

        var virtualKey = VirtualKey(e);

        if (virtualKey == 0)
        {
            return;
        }

        _pressedKeys.Add(virtualKey);
        SendInputMessage(new DesktopClientMessage { Op = "input", Kind = "keydown", VirtualKey = virtualKey });
        e.Handled = true;
    }

    private void ScreenSurface_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (!CanSendInput())
        {
            return;
        }

        var virtualKey = VirtualKey(e);

        if (virtualKey == 0)
        {
            return;
        }

        _pressedKeys.Remove(virtualKey);
        SendInputMessage(new DesktopClientMessage { Op = "input", Kind = "keyup", VirtualKey = virtualKey });
        e.Handled = true;
    }

    private void ScreenSurface_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        ReleaseSessionInputs();

    private static int VirtualKey(KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            _ => e.Key,
        };

        return KeyInterop.VirtualKeyFromKey(key);
    }

    private bool TryNormalize(Point point, out double x, out double y)
    {
        x = 0;
        y = 0;

        if (_frameWidth <= 0 || _frameHeight <= 0)
        {
            return false;
        }

        var width = ScreenImage.ActualWidth;
        var height = ScreenImage.ActualHeight;

        if (width <= 0 || height <= 0)
        {
            return false;
        }

        var scale = Math.Min(width / _frameWidth, height / _frameHeight);
        var displayedWidth = _frameWidth * scale;
        var displayedHeight = _frameHeight * scale;
        var left = (width - displayedWidth) / 2;
        var top = (height - displayedHeight) / 2;

        var normalizedX = (point.X - left) / displayedWidth;
        var normalizedY = (point.Y - top) / displayedHeight;

        if (normalizedX is < 0 or > 1 || normalizedY is < 0 or > 1)
        {
            return false;
        }

        x = normalizedX;
        y = normalizedY;
        return true;
    }
}
