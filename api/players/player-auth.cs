using System.Security.Cryptography;
using System.Text;

namespace GravirGlyph.Api.Players;

public static class PlayerAuth
{
    public const string CookieName = "gg_player";
    private const string CrockfordAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    public static string SignCookieValue(Guid playerId, string sessionKey)
    {
        var idStr = playerId.ToString("D");
        var sig = ComputeHmac(idStr, sessionKey);
        return $"{idStr}.{sig}";
    }

    public static bool TryVerifyCookieValue(string? raw, string sessionKey, out Guid playerId)
    {
        playerId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var dot = raw.IndexOf('.');
        if (dot <= 0 || dot == raw.Length - 1) return false;

        var idPart = raw[..dot];
        var sigPart = raw[(dot + 1)..];

        if (!Guid.TryParseExact(idPart, "D", out var parsed)) return false;

        var expected = ComputeHmac(idPart, sessionKey);
        var actualBytes = Encoding.ASCII.GetBytes(sigPart);
        var expectedBytes = Encoding.ASCII.GetBytes(expected);

        if (actualBytes.Length != expectedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes))
        {
            return false;
        }

        playerId = parsed;
        return true;
    }

    /// <summary>Generates a 128-bit high-entropy Crockford Base32 recovery code (26 chars, hyphen-grouped).</summary>
    public static string GenerateRecoveryCode()
    {
        var bytes = RandomNumberGenerator.GetBytes(16);
        var chars = new char[26];
        var bitBuffer = 0;
        var bitsLeft = 0;
        var outIdx = 0;

        foreach (var b in bytes)
        {
            bitBuffer = (bitBuffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                bitsLeft -= 5;
                chars[outIdx++] = CrockfordAlphabet[(bitBuffer >> bitsLeft) & 31];
            }
        }
        if (bitsLeft > 0)
            chars[outIdx++] = CrockfordAlphabet[(bitBuffer << (5 - bitsLeft)) & 31];

        var raw = new string(chars);
        return $"{raw[..5]}-{raw[5..10]}-{raw[10..15]}-{raw[15..20]}-{raw[20..]}";
    }

    public static byte[] HashRecoveryCode(string code)
    {
        var normalized = NormalizeRecoveryCode(code);
        return SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
    }

    public static string NormalizeRecoveryCode(string code)
    {
        var sb = new StringBuilder(code.Length);
        foreach (var ch in code.ToUpperInvariant())
        {
            if (char.IsWhiteSpace(ch) || ch == '-') continue;
            // Crockford Base32 typo tolerances
            sb.Append(ch switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                _ => ch
            });
        }
        return sb.ToString();
    }

    public static string DefaultDisplayName(Guid playerId) =>
        $"Grimpeur #{playerId.ToString("N")[..4].ToUpperInvariant()}";

    public static bool TryNormalizeDisplayName(string? raw, out string normalized)
    {
        normalized = (raw ?? string.Empty).Trim();
        if (normalized.Length is < 1 or > 24) return false;
        return normalized.All(c => !char.IsControl(c));
    }

    private static string ComputeHmac(string payload, string key)
    {
        var keyBytes = Encoding.UTF8.GetBytes(key);
        var dataBytes = Encoding.UTF8.GetBytes(payload);
        var hash = HMACSHA256.HashData(keyBytes, dataBytes);
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
