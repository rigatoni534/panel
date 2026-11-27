using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Cyrix.Infrastructure;
using Cyrix.Server.Audit;
using Cyrix.Server.Auth;
using Cyrix.Server.Console;
using Cyrix.Server.Files;
using Cyrix.Server.Platform;
using Cyrix.Server.Remote;
using Cyrix.Server.Security;
using Cyrix.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Cyrix.Server;

public sealed class AgentHost : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();
    private WebApplication? _app;

    public AgentHost(ServerConfig config)
    {
        Config = config;
    }

    public ServerConfig Config { get; }

    public SessionStore Sessions { get; } = new();

    public ConsoleJobManager Jobs { get; } = new();

    public SystemProbe Probe { get; } = new();

    public AuditLog Audit { get; } = new();

    private readonly ConcurrentDictionary<string, SessionInfo> _desktopSessions = new();

    public IReadOnlyList<SessionInfo> DesktopSessions =>
        _desktopSessions.Values.OrderBy(session => session.ConnectedAt).ToList();

    public event Action<SessionInfo>? RemoteControlStarted;

    public event Action<SessionInfo>? RemoteControlStopped;

    public X509Certificate2? Certificate { get; private set; }

    public bool IsRunning => _app is not null;

    public string BaseUrl => Config.Url;

    public async Task StartAsync()
    {
        if (IsRunning)
        {
            return;
        }

        if (Config.UseHttps)
        {
            Certificate = CertificateManager.Load(Config)
                ?? throw new InvalidOperationException(
                    "HTTPS is enabled but no certificate is available. Re-run setup to generate one.");
        }

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = "Cyrix",
            EnvironmentName = "Production",
        });

        builder.Logging.ClearProviders();

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 1L * 1024 * 1024 * 1024;

            options.ListenAnyIP(Config.Port, listen =>
            {
                if (Config.UseHttps && Certificate is not null)
                {
                    listen.UseHttps(Certificate);
                }
            });
        });

        var app = builder.Build();

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

        app.Use(async (context, next) =>
        {
            var path = context.Request.Path;

            if (path.StartsWithSegments("/api/v1/hello") || path.StartsWithSegments("/api/v1/auth"))
            {
                await next();
                return;
            }

            var token = ReadToken(context);
            var session = token is null ? null : Sessions.Validate(token);

            if (session is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new ApiError { Error = "Authentication required." });
                return;
            }

            context.Items["session"] = session;
            context.Items["token"] = token;
            await next();
        });

        MapEndpoints(app);

        await app.StartAsync(_cts.Token);
        _app = app;

        Log.Info($"Agent listening on {BaseUrl}");
    }

    public async Task StopAsync()
    {
        var app = _app;
        _app = null;

        if (app is null)
        {
            return;
        }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(timeout.Token);
        }
        catch (Exception ex)
        {
            Log.Warn($"Agent stop was not clean: {ex.Message}");
        }

        try
        {
            await app.DisposeAsync();
        }
        catch
        {
            // Ignore.
        }

        Log.Info("Agent stopped");
    }

    private void MapEndpoints(WebApplication app)
    {
        app.MapGet("/api/v1/hello", () => Results.Json(new HelloResponse
        {
            Version = typeof(AgentHost).Assembly.GetName().Version?.ToString(3) ?? "0.5.0",
            MachineName = Environment.MachineName,
            DisplayName = Config.DisplayName,
            Os = RuntimeInformation.OSDescription,
            Port = Config.Port,
            Https = Config.UseHttps,
            PasswordRequired = Config.HasPassword,
            CertificateFingerprint = Certificate is null ? string.Empty : CertificateManager.Fingerprint(Certificate),
        }));

        app.MapPost("/api/v1/auth/challenge", async (HttpContext context) =>
        {
            var request = await context.Request.ReadFromJsonAsync<ChallengeRequest>() ?? new ChallengeRequest();
            return Results.Json(Sessions.CreateChallenge(request, Config));
        });

        app.MapPost("/api/v1/auth/login", async (HttpContext context) =>
        {
            var request = await context.Request.ReadFromJsonAsync<LoginRequest>() ?? new LoginRequest();
            var address = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var result = Sessions.Login(request, Config, address);

            if (!result.Success)
            {
                Log.Warn($"Login failed from {address}: {result.Error}");
                Audit.Record("Auth", "Sign-in failed", $"{address}: {result.Error}", success: false);
                return Results.Json(
                    new ApiError { Error = result.Error ?? "Login failed." },
                    statusCode: result.StatusCode);
            }

            Log.Info($"Client '{result.Response!.Username}' connected from {address}");
            Audit.Record("Auth", "Sign-in", $"Client '{result.Response!.Username}' connected from {address}");
            return Results.Json(result.Response);
        });

        app.MapGet("/api/v1/stats", () => Results.Json(Probe.Sample()));

        app.MapPost("/api/v1/session/logout", (HttpContext context) =>
        {
            var token = context.Items["token"] as string;
            var session = context.Items["session"] as SessionInfo;
            var revoked = token is not null && Sessions.Revoke(token);

            if (revoked)
            {
                Log.Info($"Client '{session?.Username}' disconnected ({session?.RemoteAddress})");
                Audit.Record("Auth", "Sign-out", $"Client '{session?.Username}' disconnected", session);
            }

            return Results.Ok();
        });

        app.MapGet("/api/v1/processes", () => Results.Json(ProcessProbe.List()));

        app.MapPost("/api/v1/processes/{pid:int}/kill", (int pid, HttpContext context) =>
        {
            if (pid is <= 4 || pid == Environment.ProcessId)
            {
                return Results.BadRequest(new ApiError { Error = "Cyrix will not end that process." });
            }

            var session = context.Items["session"] as SessionInfo;

            if (!ProcessProbe.TryKill(pid, out var name, out var error))
            {
                return Results.BadRequest(new ApiError { Error = error ?? "Could not end the process." });
            }

            Log.Info($"Process {name} ({pid}) ended by '{session?.Username}' ({session?.RemoteAddress})");
            Audit.Record("Processes", "End task", $"{name} (PID {pid})", session);
            return Results.Ok();
        });

        app.MapGet("/api/v1/console/jobs", () => Results.Json(Jobs.List()));

        app.MapPost("/api/v1/console/jobs", async (HttpContext context) =>
        {
            var request = await context.Request.ReadFromJsonAsync<ConsoleJobRequest>() ?? new ConsoleJobRequest();

            if (string.IsNullOrWhiteSpace(request.Command))
            {
                return Results.BadRequest(new ApiError { Error = "A command is required." });
            }

            var job = Jobs.Start(request.Shell, request.Command);
            var session = context.Items["session"] as SessionInfo;
            Log.Info($"Console job {job.Id} started ({job.Shell}): {request.Command}");
            Audit.Record("Console", "Run", $"{job.Shell}: {request.Command}", session);
            return Results.Json(job);
        });

        app.MapPost("/api/v1/console/jobs/{id}/stop", (string id, HttpContext context) =>
        {
            var job = Jobs.Find(id);

            if (!Jobs.Stop(id))
            {
                return Results.NotFound();
            }

            var session = context.Items["session"] as SessionInfo;
            Audit.Record("Console", "Stop", job is null ? id : $"{job.Shell}: {job.Command}", session);
            return Results.Ok();
        });

        app.MapGet("/api/v1/files", (string? path) =>
        {
            if (!Config.AllowFileAccess)
            {
                return Results.Json(
                    new ApiError { Error = "File access is disabled by the server." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            try
            {
                return Results.Json(FileBroker.List(path));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Results.BadRequest(new ApiError { Error = ex.Message });
            }
        });

        app.MapGet("/api/v1/files/download", (string? path, HttpContext context) =>
        {
            if (!Config.AllowFileAccess)
            {
                return Results.Json(
                    new ApiError { Error = "File access is disabled by the server." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            if (!FileBroker.TryResolve(path, out var fullPath, out var error))
            {
                return Results.BadRequest(new ApiError { Error = error });
            }

            if (!File.Exists(fullPath))
            {
                return Results.NotFound(new ApiError { Error = "That file no longer exists." });
            }

            var info = new FileInfo(fullPath);
            var session = context.Items["session"] as SessionInfo;
            Audit.Record("Files", "Download", $"{fullPath} ({info.Length} bytes)", session);
            return Results.File(fullPath, "application/octet-stream", info.Name, enableRangeProcessing: true);
        });

        app.MapPost("/api/v1/files/upload", async (HttpContext context) =>
        {
            if (!Config.AllowFileAccess)
            {
                return Results.Json(
                    new ApiError { Error = "File access is disabled by the server." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var path = context.Request.Query["path"].ToString();
            var overwrite = bool.TryParse(context.Request.Query["overwrite"].ToString(), out var parsed) && parsed;

            if (!FileBroker.TryResolveUpload(path, out var target, out var error))
            {
                return Results.BadRequest(new ApiError { Error = error });
            }

            if (Directory.Exists(target))
            {
                return Results.BadRequest(new ApiError { Error = "That name belongs to a folder." });
            }

            var directory = Path.GetDirectoryName(target);

            if (directory is null || !Directory.Exists(directory))
            {
                return Results.BadRequest(new ApiError { Error = "The target folder no longer exists." });
            }

            if (File.Exists(target) && !overwrite)
            {
                return Results.Json(
                    new ApiError { Error = "A file with that name already exists." },
                    statusCode: StatusCodes.Status409Conflict);
            }

            var temporary = Path.Combine(directory, $".{Guid.NewGuid():N}.cyrix-upload");

            try
            {
                await using (var stream = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    useAsync: true))
                {
                    await context.Request.Body.CopyToAsync(stream, context.RequestAborted);
                }

                File.Move(temporary, target, overwrite: true);
            }
                            catch (Exception ex)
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
                        // Leave the partial file for the next attempt.
                    }

                    Audit.Record("Files", "Upload failed", $"{target}: {ex.Message}", context.Items["session"] as SessionInfo, success: false);
                    return Results.BadRequest(new ApiError { Error = $"Upload failed: {ex.Message}" });
                }

            var size = new FileInfo(target).Length;
            var session = context.Items["session"] as SessionInfo;
            Audit.Record("Files", "Upload", $"{target} ({size} bytes)", session);
            return Results.Json(new FileUploadResult { Path = target, Size = size });
        });

        app.MapPost("/api/v1/power", async (HttpContext context) =>
        {
            if (!Config.AllowPowerActions)
            {
                return Results.Json(
                    new ApiError { Error = "Power actions are disabled by the server." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var request = await context.Request.ReadFromJsonAsync<PowerRequest>() ?? new PowerRequest();
            var session = context.Items["session"] as SessionInfo;
            var delay = Math.Clamp(request.DelaySeconds, 0, 600);

            if (!PowerManager.TryExecute(request.Action, delay, request.Force, out var error))
            {
                Audit.Record("Power", request.Action, error, session, success: false);
                return Results.BadRequest(new ApiError { Error = error });
            }

            var detail = delay > 0 ? $"{request.Action} in {delay} seconds" : request.Action;
            Audit.Record("Power", request.Action, detail + (request.Force ? " (forced)" : string.Empty), session);
            Log.Info($"Power action '{request.Action}' requested by '{session?.Username}' ({session?.RemoteAddress})");
            return Results.Ok();
        });

        app.MapGet("/api/v1/sessions", (HttpContext context) =>
        {
            var current = context.Items["session"] as SessionInfo;

            var sessions = Sessions.List()
                .Select(session => new SessionInfo
                {
                    Id = session.Id,
                    Username = session.Username,
                    RemoteAddress = session.RemoteAddress,
                    ConnectedAt = session.ConnectedAt,
                    LastSeen = session.LastSeen,
                    Current = session.Id == current?.Id,
                })
                .ToList();

            return Results.Json(sessions);
        });

        app.MapPost("/api/v1/sessions/{id}/revoke", (string id, HttpContext context) =>
        {
            var session = context.Items["session"] as SessionInfo;
            var target = Sessions.List().FirstOrDefault(item => item.Id == id);

            if (target is null)
            {
                return Results.NotFound(new ApiError { Error = "That client is no longer connected." });
            }

            Sessions.RevokeById(id);
            Audit.Record("Sessions", "Disconnect", $"{target.Username} ({target.RemoteAddress}) was disconnected", session);
            Log.Info($"Client '{target.Username}' ({target.RemoteAddress}) disconnected by '{session?.Username}'");
            return Results.Ok();
        });

        app.MapGet("/api/v1/audit", (int? limit) =>
            Results.Json(Audit.Recent(Math.Clamp(limit ?? 200, 1, 500))));

        app.Map("/ws/events", HandleEventsAsync);
        app.Map("/ws/console", HandleConsoleAsync);
        app.Map("/ws/desktop", HandleDesktopAsync);
    }

    private async Task HandleEventsAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, _cts.Token);
        var token = context.Items["token"] as string;

        try
        {
            while (!linked.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                // A connected client is activity: keep its session out of the
                // idle-expiry sweep while this channel is open.
                if (token is not null && Sessions.Validate(token) is null)
                {
                    break;
                }

                var payload = JsonSerializer.SerializeToUtf8Bytes(
                    new AgentEvent { Type = "stats", Stats = Probe.Sample() },
                    JsonFile.Options);

                await socket.SendAsync(payload, WebSocketMessageType.Text, true, linked.Token);
                await Task.Delay(1000, linked.Token);
            }
        }
        catch (OperationCanceledException)
        {
            // Client left.
        }
        catch (WebSocketException)
        {
            // Client left.
        }
    }

    private async Task HandleConsoleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, _cts.Token);
        using var sendLock = new SemaphoreSlim(1, 1);
        var subscriptions = new List<IDisposable>();

        async Task SendAsync(ConsoleEvent payload)
        {
            try
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonFile.Options);
                await sendLock.WaitAsync(linked.Token);
                try
                {
                    if (socket.State == WebSocketState.Open)
                    {
                        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, linked.Token);
                    }
                }
                finally
                {
                    sendLock.Release();
                }
            }
            catch
            {
                // The socket went away; the receive loop will notice.
            }
        }

        var buffer = new byte[16 * 1024];

        try
        {
            while (socket.State == WebSocketState.Open && !linked.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer.AsMemory(), linked.Token);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                if (result.MessageType != WebSocketMessageType.Text)
                {
                    continue;
                }

                ConsoleClientMessage? message;
                try
                {
                    message = JsonSerializer.Deserialize<ConsoleClientMessage>(
                        Encoding.UTF8.GetString(buffer, 0, result.Count),
                        JsonFile.Options);
                }
                catch
                {
                    continue;
                }

                if (message is null)
                {
                    continue;
                }

                switch (message.Op)
                {
                    case "run":
                    {
                        if (string.IsNullOrWhiteSpace(message.Command))
                        {
                            await SendAsync(new ConsoleEvent { Type = "error", Text = "A command is required." });
                            break;
                        }

                        foreach (var subscription in subscriptions)
                        {
                            subscription.Dispose();
                        }

                        subscriptions.Clear();

                        var job = Jobs.StartJob(message.Shell, message.Command);
                        subscriptions.Add(job.Subscribe(item => _ = SendAsync(item)));
                        await SendAsync(new ConsoleEvent
                        {
                            Type = "started",
                            JobId = job.Id,
                            Status = job.Status,
                        });

                        // The process may already have produced output before the
                        // subscription was attached, so replay the buffer once.
                        foreach (var item in job.Since(0))
                        {
                            await SendAsync(item);
                        }

                        break;
                    }

                    case "attach":
                    {
                        var job = Jobs.Find(message.JobId);

                        if (job is null)
                        {
                            await SendAsync(new ConsoleEvent { Type = "error", Text = "Job not found." });
                            break;
                        }

                        foreach (var item in job.Since(message.SinceSeq))
                        {
                            await SendAsync(item);
                        }

                        subscriptions.Add(job.Subscribe(consoleEvent => _ = SendAsync(consoleEvent)));
                        break;
                    }

                    case "stop":
                        Jobs.Stop(message.JobId);
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Client left.
        }
        catch (WebSocketException)
        {
            // Client left.
        }
        finally
        {
            foreach (var subscription in subscriptions)
            {
                subscription.Dispose();
            }

            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                }
            }
            catch
            {
                // Ignore.
            }
        }
    }

    private async Task HandleDesktopAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var session = context.Items["session"] as SessionInfo ?? new SessionInfo { Username = "client" };
        var token = context.Items["token"] as string;

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, _cts.Token);
        using var sendLock = new SemaphoreSlim(1, 1);

        CancellationTokenSource? streamCancellation = null;
        Task? streamTask = null;
        var registered = false;
        var pressedKeys = new HashSet<int>();
        var pressedButtons = new HashSet<string>();

        async Task StopStreamAsync()
        {
            var cancellation = streamCancellation;
            var task = streamTask;
            streamCancellation = null;
            streamTask = null;

            if (cancellation is null)
            {
                return;
            }

            try
            {
                cancellation.Cancel();
            }
            catch
            {
                // Ignore.
            }

            if (task is not null)
            {
                try
                {
                    await task;
                }
                catch
                {
                    // The stream already ended.
                }
            }

            cancellation.Dispose();
        }

        void ReleaseInputs()
        {
            foreach (var key in pressedKeys)
            {
                InputInjector.Key(key, false);
            }

            pressedKeys.Clear();

            foreach (var button in pressedButtons)
            {
                InputInjector.ReleaseButton(button);
            }

            pressedButtons.Clear();
        }

        void Unregister()
        {
            if (!registered)
            {
                return;
            }

            registered = false;

            if (_desktopSessions.TryRemove(session.Id, out var info))
            {
                Log.Info($"Remote desktop ended for '{info.Username}' ({info.RemoteAddress})");
                Audit.Record("Remote desktop", "Stop", $"{info.Username} ({info.RemoteAddress}) stopped viewing", info);
                RemoteControlStopped?.Invoke(info);
            }
        }

        try
        {
            await SendDesktopMessageAsync(socket, sendLock, new DesktopServerMessage
            {
                Type = "ready",
                InputEnabled = Config.AllowRemoteInput,
                Message = Config.AllowRemoteInput
                    ? "Remote input is enabled."
                    : "Remote input is disabled by the server.",
            }, linked.Token);

            var buffer = new byte[32 * 1024];

            while (socket.State == WebSocketState.Open && !linked.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                var type = WebSocketMessageType.Text;
                var closed = false;

                while (true)
                {
                    var result = await socket.ReceiveAsync(buffer.AsMemory(), linked.Token);

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        closed = true;
                        break;
                    }

                    message.Write(buffer, 0, result.Count);

                    if (result.EndOfMessage)
                    {
                        type = result.MessageType;
                        break;
                    }
                }

                if (closed)
                {
                    break;
                }

                if (type != WebSocketMessageType.Text)
                {
                    continue;
                }

                DesktopClientMessage? request;

                try
                {
                    request = JsonSerializer.Deserialize<DesktopClientMessage>(
                        Encoding.UTF8.GetString(message.ToArray()),
                        JsonFile.Options);
                }
                catch
                {
                    continue;
                }

                if (request is null)
                {
                    continue;
                }

                switch (request.Op)
                {
                    case "start":
                    {
                        await StopStreamAsync();

                        if (!registered)
                        {
                            _desktopSessions[session.Id] = session;
                            registered = true;
                            Log.Info($"Remote desktop started by '{session.Username}' ({session.RemoteAddress})");
                            Audit.Record("Remote desktop", "Start", $"{session.Username} ({session.RemoteAddress}) started viewing", session);
                            RemoteControlStarted?.Invoke(session);
                        }

                        await SendDesktopMessageAsync(socket, sendLock, new DesktopServerMessage
                        {
                            Type = "status",
                            InputEnabled = Config.AllowRemoteInput,
                            Message = Config.AllowRemoteInput
                                ? "Remote input is enabled. Click the screen to type."
                                : "Remote input is disabled by the server. This session is view-only.",
                        }, linked.Token);

                        streamCancellation = CancellationTokenSource.CreateLinkedTokenSource(linked.Token);
                        streamTask = StreamDesktopAsync(socket, sendLock, request, token, streamCancellation.Token);
                        break;
                    }

                    case "stop":
                        await StopStreamAsync();
                        ReleaseInputs();
                        Unregister();
                        await SendDesktopMessageAsync(socket, sendLock, new DesktopServerMessage
                        {
                            Type = "stopped",
                            InputEnabled = Config.AllowRemoteInput,
                        }, linked.Token);
                        break;

                    case "input":
                        if (Config.AllowRemoteInput && registered)
                        {
                            ApplyInput(request, pressedKeys, pressedButtons);
                        }

                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Client left or the agent stopped.
        }
        catch (WebSocketException)
        {
            // Client left.
        }
        finally
        {
            await StopStreamAsync();
            ReleaseInputs();
            Unregister();

            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                }
            }
            catch
            {
                // Ignore.
            }
        }
    }

    private async Task StreamDesktopAsync(
        WebSocket socket,
        SemaphoreSlim sendLock,
        DesktopClientMessage request,
        string? token,
        CancellationToken cancellationToken)
    {
        var maxWidth = Math.Clamp(request.MaxWidth, 640, 3840);
        var quality = Math.Clamp(request.Quality, 30, 90);
        var maxFps = Math.Clamp(request.MaxFps, 1, 20);
        var interval = TimeSpan.FromMilliseconds(1000.0 / maxFps);
        var captureErrorReported = false;

        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            if (token is not null && Sessions.Validate(token) is null)
            {
                break;
            }

            var started = Stopwatch.GetTimestamp();
            CapturedFrame? frame = null;

            try
            {
                frame = DesktopCapture.CaptureJpeg(maxWidth, quality);
            }
            catch (Exception ex)
            {
                Log.Warn($"Screen capture failed: {ex.Message}");
            }

            if (frame is null)
            {
                if (!captureErrorReported)
                {
                    captureErrorReported = true;
                    await SendDesktopMessageAsync(socket, sendLock, new DesktopServerMessage
                    {
                        Type = "error",
                        InputEnabled = Config.AllowRemoteInput,
                        Message = "Screen capture failed. The desktop may be locked or unavailable.",
                    }, cancellationToken);
                }
            }
            else
            {
                captureErrorReported = false;

                var payload = new byte[8 + frame.Jpeg.Length];
                BinaryPrimitives.WriteInt32LittleEndian(payload, frame.Width);
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), frame.Height);
                frame.Jpeg.CopyTo(payload.AsSpan(8));

                try
                {
                    await sendLock.WaitAsync(cancellationToken);
                    try
                    {
                        if (socket.State == WebSocketState.Open)
                        {
                            await socket.SendAsync(payload, WebSocketMessageType.Binary, true, cancellationToken);
                        }
                    }
                    finally
                    {
                        sendLock.Release();
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            var elapsed = Stopwatch.GetElapsedTime(started);
            var delay = interval - elapsed;

            if (delay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(delay, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static async Task SendDesktopMessageAsync(
        WebSocket socket,
        SemaphoreSlim sendLock,
        DesktopServerMessage message,
        CancellationToken cancellationToken)
    {
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonFile.Options);

            await sendLock.WaitAsync(cancellationToken);
            try
            {
                if (socket.State == WebSocketState.Open)
                {
                    await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
                }
            }
            finally
            {
                sendLock.Release();
            }
        }
        catch
        {
            // A closed socket makes further sends pointless.
        }
    }

    private static void ApplyInput(
        DesktopClientMessage input,
        HashSet<int> pressedKeys,
        HashSet<string> pressedButtons)
    {
        try
        {
            switch (input.Kind)
            {
                case "mousemove":
                    InputInjector.MoveTo(input.X, input.Y);
                    break;

                case "mousedown":
                    InputInjector.Button(input.Button, true, input.X, input.Y);
                    pressedButtons.Add(input.Button);
                    break;

                case "mouseup":
                    InputInjector.Button(input.Button, false, input.X, input.Y);
                    pressedButtons.Remove(input.Button);
                    break;

                case "wheel":
                    InputInjector.Wheel(input.Delta, input.X, input.Y);
                    break;

                case "keydown":
                    InputInjector.Key(input.VirtualKey, true);
                    pressedKeys.Add(input.VirtualKey);
                    break;

                case "keyup":
                    InputInjector.Key(input.VirtualKey, false);
                    pressedKeys.Remove(input.VirtualKey);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not inject remote input: {ex.Message}");
        }
    }

    private static string? ReadToken(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();

        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = header["Bearer ".Length..].Trim();
            return string.IsNullOrWhiteSpace(token) ? null : token;
        }

        return null;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        await StopAsync();
        Jobs.Dispose();
        Certificate?.Dispose();
        _cts.Dispose();
    }
}
