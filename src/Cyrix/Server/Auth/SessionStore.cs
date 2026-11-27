using System.Collections.Concurrent;
using System.Security.Cryptography;
using Cyrix.Shared;

namespace Cyrix.Server.Auth;

public sealed class LoginResult
{
    public LoginResponse? Response { get; private init; }

    public int StatusCode { get; private init; } = 200;

    public string? Error { get; private init; }

    public bool Success => Response is not null;

    public static LoginResult Ok(LoginResponse response) => new() { Response = response };

    public static LoginResult Fail(int statusCode, string error) => new() { StatusCode = statusCode, Error = error };
}

public sealed class SessionStore
{
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(12);
    private static readonly TimeSpan IdleLifetime = TimeSpan.FromMinutes(45);

    private readonly ConcurrentDictionary<string, PendingChallenge> _pending = new();
    private readonly ConcurrentDictionary<string, SessionEntry> _sessions = new();
    private readonly ConcurrentDictionary<string, ThrottleState> _throttles = new();

    public ChallengeResponse CreateChallenge(ChallengeRequest request, ServerConfig config)
    {
        Purge();

        var nonce = RandomNumberGenerator.GetBytes(32);
        var id = Guid.NewGuid().ToString("N");

        _pending[id] = new PendingChallenge
        {
            Username = NormalizeName(request.Username),
            Nonce = nonce,
            Expires = DateTimeOffset.UtcNow.Add(ChallengeLifetime),
        };

        return new ChallengeResponse
        {
            ChallengeId = id,
            Nonce = Convert.ToBase64String(nonce),
            Salt = config.PasswordSalt ?? string.Empty,
            Iterations = config.PasswordIterations,
            PasswordRequired = config.HasPassword,
        };
    }

    public LoginResult Login(LoginRequest request, ServerConfig config, string remoteAddress)
    {
        Purge();

        if (IsBlocked(remoteAddress))
        {
            return LoginResult.Fail(429, "Too many failed attempts. Try again in a couple of minutes.");
        }

        if (string.IsNullOrWhiteSpace(request.ChallengeId) ||
            !_pending.TryRemove(request.ChallengeId, out var pending) ||
            pending.Expires < DateTimeOffset.UtcNow)
        {
            return LoginResult.Fail(401, "The login challenge expired. Retry the connection.");
        }

        if (config.HasPassword)
        {
            byte[] response;
            try
            {
                response = Convert.FromBase64String(request.Response);
            }
            catch
            {
                response = Array.Empty<byte>();
            }

            var key = Convert.FromBase64String(config.PasswordKey!);

            if (response.Length == 0 || !AuthCrypto.VerifyResponse(key, pending.Nonce, response))
            {
                RecordFailure(remoteAddress);
                return LoginResult.Fail(401, "Incorrect password.");
            }
        }

        if (_sessions.Count >= config.MaxClients)
        {
            return LoginResult.Fail(429, "The server is at its client limit.");
        }

        var token = AuthCrypto.NewToken();
        var entry = new SessionEntry
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Username = pending.Username,
            RemoteAddress = remoteAddress,
            CreatedAt = DateTimeOffset.UtcNow,
            LastSeen = DateTimeOffset.UtcNow,
        };

        _sessions[AuthCrypto.HashToken(token)] = entry;
        RecordSuccess(remoteAddress);

        return LoginResult.Ok(new LoginResponse
        {
            Token = token,
            Username = entry.Username,
            ExpiresAt = entry.CreatedAt.Add(SessionLifetime),
        });
    }

    public SessionInfo? Validate(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var key = AuthCrypto.HashToken(token);
        if (!_sessions.TryGetValue(key, out var entry))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - entry.CreatedAt > SessionLifetime || now - entry.LastSeen > IdleLifetime)
        {
            _sessions.TryRemove(key, out _);
            return null;
        }

        entry.LastSeen = now;

        return new SessionInfo
        {
            Id = entry.Id,
            Username = entry.Username,
            RemoteAddress = entry.RemoteAddress,
            ConnectedAt = entry.CreatedAt,
            LastSeen = entry.LastSeen,
        };
    }

    public IReadOnlyList<SessionInfo> List()
    {
        Purge();

        return _sessions.Values
            .OrderBy(entry => entry.CreatedAt)
            .Select(entry => new SessionInfo
            {
                Id = entry.Id,
                Username = entry.Username,
                RemoteAddress = entry.RemoteAddress,
                ConnectedAt = entry.CreatedAt,
                LastSeen = entry.LastSeen,
            })
            .ToList();
    }

    public int Count => _sessions.Count;

    public bool Revoke(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        return _sessions.TryRemove(AuthCrypto.HashToken(token), out _);
    }

    public bool RevokeById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        foreach (var pair in _sessions)
        {
            if (string.Equals(pair.Value.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return _sessions.TryRemove(pair.Key, out _);
            }
        }

        return false;
    }

    public void RevokeAll() => _sessions.Clear();

    private static string NormalizeName(string? username)
    {
        var name = username?.Trim();
        return string.IsNullOrWhiteSpace(name) ? "client" : name[..Math.Min(name.Length, 32)];
    }

    private bool IsBlocked(string address)
    {
        if (!_throttles.TryGetValue(address, out var state))
        {
            return false;
        }

        lock (state)
        {
            return state.BlockedUntil > DateTimeOffset.UtcNow;
        }
    }

    private void RecordFailure(string address)
    {
        var state = _throttles.GetOrAdd(address, _ => new ThrottleState { FirstFailure = DateTimeOffset.UtcNow });

        lock (state)
        {
            var now = DateTimeOffset.UtcNow;

            if (now - state.FirstFailure > TimeSpan.FromMinutes(5))
            {
                state.Failures = 0;
                state.FirstFailure = now;
            }

            state.Failures++;

            if (state.Failures >= 5)
            {
                state.Failures = 0;
                state.BlockedUntil = now.AddMinutes(2);
            }
        }
    }

    private void RecordSuccess(string address) => _throttles.TryRemove(address, out _);

    private void Purge()
    {
        var now = DateTimeOffset.UtcNow;

        foreach (var pending in _pending)
        {
            if (pending.Value.Expires < now)
            {
                _pending.TryRemove(pending.Key, out _);
            }
        }

        foreach (var session in _sessions)
        {
            if (now - session.Value.CreatedAt > SessionLifetime || now - session.Value.LastSeen > IdleLifetime)
            {
                _sessions.TryRemove(session.Key, out _);
            }
        }
    }

    private sealed class PendingChallenge
    {
        public string Username { get; init; } = "client";

        public byte[] Nonce { get; init; } = Array.Empty<byte>();

        public DateTimeOffset Expires { get; init; }
    }

    private sealed class SessionEntry
    {
        public string Id { get; init; } = string.Empty;

        public string Username { get; init; } = string.Empty;

        public string RemoteAddress { get; init; } = string.Empty;

        public DateTimeOffset CreatedAt { get; init; }

        public DateTimeOffset LastSeen { get; set; }
    }

    private sealed class ThrottleState
    {
        public int Failures { get; set; }

        public DateTimeOffset FirstFailure { get; set; }

        public DateTimeOffset BlockedUntil { get; set; }
    }
}
