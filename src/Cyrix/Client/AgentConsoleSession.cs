using System.Net.WebSockets;
using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Client;

public sealed class AgentConsoleSession : IAsyncDisposable
{
    private readonly ClientWebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _receiveTask;
    private int _disposed;

    private AgentConsoleSession(ClientWebSocket socket)
    {
        _socket = socket;
        _receiveTask = ReceiveLoopAsync();
    }

    public event Action<ConsoleEvent>? EventReceived;

    public event Action<string>? Closed;

    public static async Task<AgentConsoleSession> ConnectAsync(
        string baseUrl,
        string token,
        CancellationToken cancellationToken = default)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);

        var uri = new Uri(AgentClient.ToWebSocketUrl(baseUrl) + "/ws/console");

        try
        {
            await socket.ConnectAsync(uri, cancellationToken);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new AgentConsoleSession(socket);
    }

    public Task RunAsync(string shell, string command, CancellationToken cancellationToken = default) =>
        SendAsync(new ConsoleClientMessage { Op = "run", Shell = shell, Command = command }, cancellationToken);

    public Task StopAsync(string jobId, CancellationToken cancellationToken = default) =>
        SendAsync(new ConsoleClientMessage { Op = "stop", JobId = jobId }, cancellationToken);

    public Task AttachAsync(string jobId, long sinceSeq, CancellationToken cancellationToken = default) =>
        SendAsync(new ConsoleClientMessage { Op = "attach", JobId = jobId, SinceSeq = sinceSeq }, cancellationToken);

    private async Task SendAsync(ConsoleClientMessage message, CancellationToken cancellationToken)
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
        var buffer = new byte[16 * 1024];

        try
        {
            while (_socket.State == WebSocketState.Open && !_cts.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                WebSocketMessageType type;

                while (true)
                {
                    var result = await _socket.ReceiveAsync(buffer.AsMemory(), _cts.Token);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        Closed?.Invoke("The console channel closed.");
                        return;
                    }

                    message.Write(buffer, 0, result.Count);

                    if (result.EndOfMessage)
                    {
                        type = result.MessageType;
                        break;
                    }
                }

                if (type != WebSocketMessageType.Text)
                {
                    continue;
                }

                ConsoleEvent? consoleEvent;

                try
                {
                    consoleEvent = JsonSerializer.Deserialize<ConsoleEvent>(
                        Encoding.UTF8.GetString(message.ToArray()),
                        JsonFile.Options);
                }
                catch
                {
                    continue;
                }

                if (consoleEvent is not null)
                {
                    EventReceived?.Invoke(consoleEvent);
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
