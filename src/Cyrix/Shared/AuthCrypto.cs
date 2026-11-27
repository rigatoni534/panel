using System.Security.Cryptography;

namespace Cyrix.Shared;

public static class AuthCrypto
{
    public const int DefaultIterations = 200_000;

    private const int KeyBytes = 32;

    public static byte[] DeriveKey(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeyBytes);

    public static (string Salt, string Key) CreateVerifier(string password, int iterations = DefaultIterations)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return (Convert.ToBase64String(salt), Convert.ToBase64String(DeriveKey(password, salt, iterations)));
    }

    public static byte[] Respond(string password, string saltBase64, int iterations, byte[] nonce) =>
        HMACSHA256.HashData(DeriveKey(password, Convert.FromBase64String(saltBase64), iterations), nonce);

    public static bool VerifyResponse(byte[] key, byte[] nonce, byte[] response) =>
        CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, nonce), response);

    public static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
