using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Windows.Media.Imaging;
using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Client;

public sealed class RemoteDesktopSession : IAsyncDisposable
{
    private readonly ClientWebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _receiveTask;
    private int _disposed;

    private RemoteDesktopSession(ClientWebSocket socket)
    {
        _socket = socket;
        _receiveTask = ReceiveLoopAsync();
    }

    public event Action<BitmapSource>? FrameReceived;

    public event Action<DesktopServerMessage>? StatusReceived;

    public event Action<string>? Closed;

    public static async Task<RemoteDesktopSession> ConnectAsync(
        string baseUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);

        var uri = new Uri(AgentClient.ToWebSocketUrl(baseUrl) + "/ws/desktop");

        try
        {
            await socket.ConnectAsync(uri, cancellationToken);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new RemoteDesktopSession(socket);
    }

    public Task StartAsync(int maxWidth, int quality, int maxFps, CancellationToken cancellationToken = default) =>
        SendAsync(new DesktopClientMessage
        {
            Op = "start",
            MaxWidth = maxWidth,
            Quality = quality,
            MaxFps = maxFps,
        }, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken = default) =>
        SendAsync(new DesktopClientMessage { Op = "stop" }, cancellationToken);

    public Task SendInputAsync(DesktopClientMessage message, CancellationToken cancellationToken = default) =>
        SendAsync(message, cancellationToken);

    private async Task SendAsync(DesktopClientMessage message, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonFile.Options);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);

        try
        {
            await _sendLock.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, linked.Token);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[64 * 1024];

        try
        {
            while (_socket.State == WebSocketState.Open && !_cts.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                var type = WebSocketMessageType.Text;

                while (true)
                {
                    var result = await _socket.ReceiveAsync(buffer.AsMemory(), _cts.Token);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        Closed?.Invoke("The remote desktop channel closed.");
                        return;
                    }

                    message.Write(buffer, 0, result.Count);

                    if (message.Length > 16 * 1024 * 1024)
                    {
                        Closed?.Invoke("The server sent a frame that is too large.");
                        return;
                    }

                    if (result.EndOfMessage)
                    {
                        type = result.MessageType;
                        break;
                    }
                }

                if (type == WebSocketMessageType.Text)
                {
                    try
                    {
                        var status = JsonSerializer.Deserialize<DesktopServerMessage>(
                            Encoding.UTF8.GetString(message.ToArray()),
                            JsonFile.Options);

                        if (status is not null)
                        {
                            StatusReceived?.Invoke(status);
                        }
                    }
                    catch
                    {
                        // Ignore malformed status messages.
                    }

                    continue;
                }

                if (type != WebSocketMessageType.Binary)
                {
                    continue;
                }

                var payload = message.ToArray();

                if (payload.Length < 9)
                {
                    continue;
                }

                var frame = Decode(payload, 8);

                if (frame is not null)
                {
                    FrameReceived?.Invoke(frame);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Closed on purpose.
        }
        catch (Exception ex)
        {
            if (!_cts.IsCancellationRequested)
            {
                Closed?.Invoke(ex.Message);
            }
        }
    }

    private static BitmapSource? Decode(byte[] payload, int offset)
    {
        try
        {
            using var stream = new MemoryStream(payload, offset, payload.Length - offset, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _cts.Cancel();

        try
        {
            if (_socket.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token);
            }
        }
        catch
        {
            // The socket may already be gone.
        }

        try
        {
            await _receiveTask.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Best effort.
        }

        _socket.Dispose();
        _cts.Dispose();
        _sendLock.Dispose();
    }
}
