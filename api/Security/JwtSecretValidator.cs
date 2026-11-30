using System.Security.Cryptography;
using System.Text;

namespace SmartFactoryCMMS.Api.Security;

public static class JwtSecretValidator
{
    public const int MinimumKeyBytes = 32;

    // SHA-256 digest of the legacy development key previously committed to git history (7a71ab0).
    // Stored as a one-way digest so the leaked secret itself is never re-introduced into source code.
    private static readonly HashSet<string> KnownCompromisedKeyHashes = new(StringComparer.OrdinalIgnoreCase)
    {
        "a2afafff775253aa16dcac97de8feabe72b54c33a8465bba5868ce12505ff0e9"
    };

    private static readonly string[] DisallowedProductionSubstrings =
    [
        "changeme",
        "replace-me",
        "your-secret",
        "example-secret",
        "supersecretkey",
        "default-secret"
    ];

    public static void Validate(string? secretKey, bool isDevelopment)
    {
        if (string.IsNullOrWhiteSpace(secretKey))
        {
            throw new InvalidOperationException("JWT SecretKey is missing in configuration.");
        }

        var trimmed = secretKey.Trim();
        var byteCount = Encoding.UTF8.GetByteCount(trimmed);
        if (byteCount < MinimumKeyBytes)
        {
            throw new InvalidOperationException(
                $"JWT SecretKey must be at least {MinimumKeyBytes} bytes (256 bits) long. Current length: {byteCount} bytes.");
        }

        if (trimmed.Distinct().Count() < 8)
        {
            throw new InvalidOperationException("JWT SecretKey has insufficient character entropy.");
        }

        if (!isDevelopment)
        {
            var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(trimmed))).ToLowerInvariant();
            if (KnownCompromisedKeyHashes.Contains(digest))
            {
                throw new InvalidOperationException(
                    "Refusing to start in non-Development environment with a known compromised development JWT SecretKey. Set a freshly generated Jwt__SecretKey.");
            }

            if (DisallowedProductionSubstrings.Any(s => trimmed.Contains(s, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    "Refusing to start in non-Development environment with a placeholder JWT SecretKey.");
            }
        }
    }
}
