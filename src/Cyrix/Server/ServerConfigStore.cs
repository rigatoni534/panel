using Cyrix.Infrastructure;
using Cyrix.Shared;

namespace Cyrix.Server;

public static class ServerConfigStore
{
    public static ServerConfig? TryLoad()
    {
        var config = JsonFile.Read<ServerConfig>(Paths.ServerConfig);
        if (config is null)
        {
            return null;
        }

        Normalize(config);
        return config;
    }

    public static void Save(ServerConfig config)
    {
        Normalize(config);
        Paths.Ensure();
        JsonFile.Write(Paths.ServerConfig, config);
        Log.Info($"Server configuration saved (port {config.Port}, https {config.UseHttps}, password {config.HasPassword})");
    }

    private static void Normalize(ServerConfig config)
    {
        if (config.Port is < 1 or > 65535)
        {
            config.Port = 6767;
        }

        if (config.PasswordIterations < 10_000)
        {
            config.PasswordIterations = AuthCrypto.DefaultIterations;
        }

        if (config.MaxClients is < 1 or > 64)
        {
            config.MaxClients = 8;
        }

        if (string.IsNullOrWhiteSpace(config.DisplayName))
        {
            config.DisplayName = Environment.MachineName;
        }
    }
}
