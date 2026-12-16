using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace GravirGlyph.Api.Players;

public enum DisplayNameStatus
{
    Ok,
    Invalid,
    Reserved,
    Taken
}

public sealed record DisplayNameResult(DisplayNameStatus Status, string? Normalized = null, string? Error = null);

public static class PlayerAuth
{
    public const string CookieName = "gg_player";
    private const string CrockfordAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    private const string ReservedPrefix = "grimpeur #";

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
                bitBuffer &= (1 << bitsLeft) - 1;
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

    public static DisplayNameResult ValidateDisplayName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new DisplayNameResult(DisplayNameStatus.Invalid, Error: "Display name must be 1-24 characters.");

        // Reject control, format (zero-width/bidi), and non-ASCII space characters before NFKC folds them.
        foreach (var rawRune in raw.EnumerateRunes())
        {
            var rawCat = Rune.GetUnicodeCategory(rawRune);
            if (rawCat is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned)
            {
                return new DisplayNameResult(DisplayNameStatus.Invalid, Error: "Display name contains disallowed characters.");
            }
            if (rawCat == UnicodeCategory.SpaceSeparator && rawRune.Value != ' ')
                return new DisplayNameResult(DisplayNameStatus.Invalid, Error: "Display name may only use standard spaces.");
        }

        var nfkc = raw.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(nfkc.Length);
        var prevSpace = true;

        foreach (var rune in nfkc.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(rune);
            if (cat is UnicodeCategory.Control
                or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.PrivateUse
                or UnicodeCategory.OtherNotAssigned)
            {
                return new DisplayNameResult(DisplayNameStatus.Invalid, Error: "Display name contains disallowed characters.");
            }

            if (cat == UnicodeCategory.SpaceSeparator)
            {
                if (rune.Value != ' ')
                    return new DisplayNameResult(DisplayNameStatus.Invalid, Error: "Display name may only use standard spaces.");
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
                continue;
            }

            sb.Append(rune.ToString());
            prevSpace = false;
        }

        var clean = sb.ToString().Trim();
        var graphemeCount = new StringInfo(clean).LengthInTextElements;
        if (graphemeCount is < 1 or > 24)
            return new DisplayNameResult(DisplayNameStatus.Invalid, Error: "Display name must be 1-24 characters.");

        if (clean.StartsWith(ReservedPrefix, StringComparison.OrdinalIgnoreCase))
            return new DisplayNameResult(DisplayNameStatus.Reserved, Error: "Names starting with 'Grimpeur #' are reserved.");

        return new DisplayNameResult(DisplayNameStatus.Ok, clean);
    }

    /// <summary>
    /// Buckets IPv6 addresses to their /64 network prefix so a single IPv6 allocation cannot bypass per-IP rate limits.
    /// </summary>
    public static string RateLimitPartitionKey(IPAddress? ip)
    {
        if (ip is null) return "unknown";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = ip.GetAddressBytes();
            for (var i = 8; i < 16; i++) bytes[i] = 0;
            return $"{new IPAddress(bytes)}/64";
        }
        return ip.ToString();
    }

    private static string ComputeHmac(string payload, string key)
    {
        var keyBytes = Encoding.UTF8.GetBytes(key);
        var dataBytes = Encoding.UTF8.GetBytes(payload);
        var hash = HMACSHA256.HashData(keyBytes, dataBytes);
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
