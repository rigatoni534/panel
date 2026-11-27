using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Client;

public sealed class AgentClient : IDisposable
{
    private HttpClient? _http;
    private ClientWebSocket? _events;
    private CancellationTokenSource? _eventsCancellation;
    private string _baseUrl = string.Empty;
    private string _token = string.Empty;
    private volatile bool _disconnecting;

    public event Action<SystemSnapshot>? StatsReceived;

    public event Action<string>? ConnectionLost;

    public string BaseUrl => _baseUrl;

    public string Token => _token;

    public HelloResponse? Hello { get; private set; }

    public DateTimeOffset ConnectedAt { get; private set; }

    public bool IsConnected => _http is not null && _events?.State == WebSocketState.Open;

    public async Task<HelloResponse> ConnectAsync(
        string address,
        string displayName,
        string password,
        Func<string, bool> confirmCertificate,
        CancellationToken cancellationToken = default)
    {
        Disconnect();

        var (host, port, explicitScheme) = ParseAddress(address);
        var schemes = explicitScheme is null
            ? new[] { "http", "https" }
            : new[] { explicitScheme };

        var trustedFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Exception? lastError = null;

        foreach (var scheme in schemes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var baseUrl = $"{scheme}://{host}:{port}";
            var handler = CreateHandler(fingerprint =>
            {
                lock (trustedFingerprints)
                {
                    if (trustedFingerprints.Contains(fingerprint))
                    {
                        return true;
                    }
                }

                var accepted = confirmCertificate(fingerprint);

                if (accepted)
                {
                    lock (trustedFingerprints)
                    {
                        trustedFingerprints.Add(fingerprint);
                    }
                }

                return accepted;
            });
            var http = new HttpClient(handler) { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(10) };

            try
            {
                var hello = await http.GetFromJsonAsync<HelloResponse>("/api/v1/hello", cancellationToken);

                if (hello is null)
                {
                    throw new InvalidOperationException("The server did not answer with a Cyrix hello message.");
                }

                var challengeResponse = await http.PostAsJsonAsync(
                    "/api/v1/auth/challenge",
                    new ChallengeRequest { Username = displayName },
                    cancellationToken);

                challengeResponse.EnsureSuccessStatusCode();

                var challenge = await challengeResponse.Content.ReadFromJsonAsync<ChallengeResponse>(cancellationToken)
                    ?? throw new InvalidOperationException("The server did not return a login challenge.");

                var response = string.Empty;

                if (challenge.PasswordRequired)
                {
                    if (string.IsNullOrEmpty(password))
                    {
                        throw new InvalidOperationException("This server requires a password.");
                    }

                    response = Convert.ToBase64String(AuthCrypto.Respond(
                        password,
                        challenge.Salt,
                        challenge.Iterations,
                        Convert.FromBase64String(challenge.Nonce)));
                }

                var loginResponse = await http.PostAsJsonAsync(
                    "/api/v1/auth/login",
                    new LoginRequest { ChallengeId = challenge.ChallengeId, Response = response },
                    cancellationToken);

                if (!loginResponse.IsSuccessStatusCode)
                {
                    var error = await TryReadErrorAsync(loginResponse, cancellationToken);
                    throw new InvalidOperationException(error);
                }

                var login = await loginResponse.Content.ReadFromJsonAsync<LoginResponse>(cancellationToken)
                    ?? throw new InvalidOperationException("The server did not return a session.");

                // Transfers can legitimately take minutes; per-request cancellation
                // tokens bound the interactive calls instead.
                http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;

                _http = http;
                _baseUrl = baseUrl;
                _token = login.Token;
                _disconnecting = false;

                await StartEventsAsync(cancellationToken);

                Hello = hello;
                ConnectedAt = DateTimeOffset.Now;

                return hello;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                http.Dispose();
                lastError = ex;
            }
        }

        throw new InvalidOperationException(
            lastError?.Message ?? "Could not reach the server.",
            lastError);
    }

    public async Task<SystemSnapshot> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/stats", null, cancellationToken);

        return await response.Content.ReadFromJsonAsync<SystemSnapshot>(cancellationToken)
            ?? throw new InvalidOperationException("The server did not return a system snapshot.");
    }

    public async Task<IReadOnlyList<ProcessSnapshot>> GetProcessesAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/processes", null, cancellationToken);
        var items = await response.Content.ReadFromJsonAsync<List<ProcessSnapshot>>(cancellationToken);
        return items ?? new List<ProcessSnapshot>();
    }

    public async Task KillProcessAsync(int pid, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/processes/{pid}/kill",
            null,
            cancellationToken);
    }

    public async Task<FileListing> GetFilesAsync(string? path, CancellationToken cancellationToken = default)
    {
        var query = string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : "?path=" + Uri.EscapeDataString(path);

        using var response = await SendAsync(HttpMethod.Get, "/api/v1/files" + query, null, cancellationToken);

        return await response.Content.ReadFromJsonAsync<FileListing>(cancellationToken)
            ?? throw new InvalidOperationException("The server did not return a folder listing.");
    }

    public async Task DownloadFileAsync(
        string remotePath,
        string localPath,
        IProgress<TransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Get,
            "/api/v1/files/download?path=" + Uri.EscapeDataString(remotePath),
            null,
            cancellationToken);

        var total = response.Content.Headers.ContentLength ?? -1;
        var directory = Path.GetDirectoryName(localPath);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // Write beside the destination and move into place only after the
        // whole file arrived, so a failed transfer never leaves a truncated file.
        var temporary = localPath + ".cyrix-part";

        try
        {
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var destination = new FileStream(
                temporary,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                81920,
                useAsync: true))
            {
                await CopyAsync(source, destination, total, progress, cancellationToken);
            }

            File.Move(temporary, localPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch
            {
                // The partial file is inert.
            }

            throw;
        }
    }

    public async Task UploadFileAsync(
        string localPath,
        string remotePath,
        bool overwrite,
        IProgress<TransferProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var http = _http ?? throw new InvalidOperationException("Not connected to a server.");
        var info = new FileInfo(localPath);

        using var content = new ProgressStreamContent(localPath, info.Length, progress);
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/v1/files/upload?path={Uri.EscapeDataString(remotePath)}&overwrite={(overwrite ? "true" : "false")}")
        {
            Content = content,
        };

        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(await TryReadErrorAsync(response, cancellationToken));
        }
    }

    public async Task RunPowerActionAsync(
        string action,
        int delaySeconds,
        bool force,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            "/api/v1/power",
            new PowerRequest { Action = action, DelaySeconds = delaySeconds, Force = force },
            cancellationToken);
    }

    public async Task<IReadOnlyList<SessionInfo>> GetSessionsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, "/api/v1/sessions", null, cancellationToken);
        var sessions = await response.Content.ReadFromJsonAsync<List<SessionInfo>>(cancellationToken);
        return sessions ?? new List<SessionInfo>();
    }

    public async Task RevokeSessionAsync(string id, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            $"/api/v1/sessions/{Uri.EscapeDataString(id)}/revoke",
            null,
            cancellationToken);
    }

    public async Task<IReadOnlyList<AuditEntry>> GetAuditAsync(int limit = 200, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Get,
            $"/api/v1/audit?limit={Math.Clamp(limit, 1, 500)}",
            null,
            cancellationToken);

        var entries = await response.Content.ReadFromJsonAsync<List<AuditEntry>>(cancellationToken);
        return entries ?? new List<AuditEntry>();
    }

    public Task<AgentConsoleSession> OpenConsoleAsync(CancellationToken cancellationToken = default)
    {
        if (_http is null || _token.Length == 0)
        {
            throw new InvalidOperationException("Connect to a server first.");
        }

        return AgentConsoleSession.ConnectAsync(_baseUrl, _token, cancellationToken);
    }

    public async Task SignOutAsync()
    {
        _disconnecting = true;

        var socket = _events;

        if (socket is not null)
        {
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", timeout.Token);
                }
            }
            catch
            {
                // The socket may already be gone.
            }
        }

        var http = _http;
        var token = _token;

        if (http is not null && token.Length > 0)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/session/logout");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                using var response = await http.SendAsync(request, timeout.Token);
            }
            catch
            {
                // Revocation is best effort; the server expires the session anyway.
            }
        }

        Disconnect();
    }

    public void Disconnect()
    {
        _disconnecting = true;

        try
        {
            _eventsCancellation?.Cancel();
        }
        catch
        {
            // Ignore.
        }

        try
        {
            _events?.Dispose();
        }
        catch
        {
            // Ignore.
        }

        _events = null;
        _eventsCancellation?.Dispose();
        _eventsCancellation = null;

        _http?.Dispose();
        _http = null;
        _baseUrl = string.Empty;
        _token = string.Empty;
        Hello = null;
        ConnectedAt = default;
    }

    public void Dispose() => Disconnect();

    internal static string ToWebSocketUrl(string baseUrl) =>
        baseUrl.Replace("http://", "ws://", StringComparison.OrdinalIgnoreCase)
            .Replace("https://", "wss://", StringComparison.OrdinalIgnoreCase);

    private async Task StartEventsAsync(CancellationToken cancellationToken)
    {
        var socketUri = new Uri(ToWebSocketUrl(_baseUrl) + "/ws/events");

        _events = new ClientWebSocket();
        _events.Options.SetRequestHeader("Authorization", "Bearer " + _token);

        await _events.ConnectAsync(socketUri, cancellationToken);

        _eventsCancellation = new CancellationTokenSource();
        _ = ReceiveEventsAsync(_events, _eventsCancellation.Token);
    }

    private async Task ReceiveEventsAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];

        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                WebSocketMessageType type;

                while (true)
                {
                    var result = await socket.ReceiveAsync(buffer.AsMemory(), cancellationToken);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        if (!_disconnecting)
                        {
                            ConnectionLost?.Invoke("The server closed the connection.");
                        }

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

                try
                {
                    var agentEvent = JsonSerializer.Deserialize<AgentEvent>(
                        Encoding.UTF8.GetString(message.ToArray()),
                        JsonFile.Options);

                    if (agentEvent?.Stats is not null)
                    {
                        StatsReceived?.Invoke(agentEvent.Stats);
                    }
                }
                catch
                {
                    // Ignore malformed events.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disconnected by the user.
        }
        catch (Exception ex)
        {
            if (!_disconnecting)
            {
                ConnectionLost?.Invoke(ex.Message);
            }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
    {
        var http = _http ?? throw new InvalidOperationException("Not connected to a server.");

        using var request = new HttpRequestMessage(method, path);

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonFile.Options);
        }

        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var message = await TryReadErrorAsync(response, cancellationToken);
            response.Dispose();
            throw new InvalidOperationException(message);
        }

        return response;
    }

    private static HttpClientHandler CreateHandler(Func<string, bool> confirmCertificate) =>
        new()
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
            {
                if (errors == SslPolicyErrors.None)
                {
                    return true;
                }

                if (certificate is null)
                {
                    return false;
                }

                return confirmCertificate(Fingerprint(certificate));
            },
        };

    private static string Fingerprint(X509Certificate certificate) =>
        string.Join(":", Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData())).Chunk(2).Select(chunk => new string(chunk)));

    private static (string Host, int Port, string? Scheme) ParseAddress(string address)
    {
        var value = address.Trim();

        if (value.Length == 0)
        {
            throw new InvalidOperationException("Enter the server address.");
        }

        string? scheme = null;
        var marker = value.IndexOf("://", StringComparison.Ordinal);

        if (marker >= 0)
        {
            scheme = value[..marker].ToLowerInvariant();
            value = value[(marker + 3)..];

            if (scheme is not ("http" or "https"))
            {
                throw new InvalidOperationException("Use an http(s) address, or just the host name.");
            }
        }

        value = value.TrimEnd('/');

        var host = value;
        var port = 6767;
        var colon = value.LastIndexOf(':');

        if (colon > 0 && !value.Contains(']'))
        {
            if (int.TryParse(value[(colon + 1)..], out var parsed) && parsed is > 0 and <= 65535)
            {
                host = value[..colon];
                port = parsed;
            }
        }

        if (host.Length == 0)
        {
            throw new InvalidOperationException("Enter the server address.");
        }

        return (host, port, scheme);
    }

    private static async Task CopyAsync(
        Stream source,
        Stream destination,
        long total,
        IProgress<TransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        long transferred = 0;
        int read;

        while ((read = await source.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            transferred += read;
            progress?.Report(new TransferProgress(transferred, total));
        }
    }

    private static async Task<string> TryReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ApiError>(cancellationToken);
            if (!string.IsNullOrWhiteSpace(error?.Error))
            {
                return error!.Error;
            }
        }
        catch
        {
            // Fall through.
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Incorrect password.",
            HttpStatusCode.TooManyRequests => "The server is busy or rate limiting attempts.",
            _ => $"The server answered {(int)response.StatusCode}.",
        };
    }

    private sealed class ProgressStreamContent : HttpContent
    {
        private readonly string _path;
        private readonly long _length;
        private readonly IProgress<TransferProgress>? _progress;

        public ProgressStreamContent(string path, long length, IProgress<TransferProgress>? progress)
        {
            _path = path;
            _length = length;
            _progress = progress;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await using var file = new FileStream(
                _path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                useAsync: true);

            var buffer = new byte[81920];
            long transferred = 0;
            int read;

            while ((read = await file.ReadAsync(buffer.AsMemory())) > 0)
            {
                await stream.WriteAsync(buffer.AsMemory(0, read));
                transferred += read;
                _progress?.Report(new TransferProgress(transferred, _length));
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }
}

public readonly record struct TransferProgress(long Transferred, long Total);
