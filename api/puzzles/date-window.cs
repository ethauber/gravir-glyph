using System.Globalization;

namespace GravirGlyph.Api.Puzzles;

public static class DateWindow
{
    /// <summary>
    /// Resolves a client-supplied local date (YYYY-MM-DD), clamped to real Earth timezones
    /// (UTC-12 through UTC+14) so puzzles roll over at local midnight without allowing clock spoofing.
    /// Falls back to UTC today if missing or malformed.
    /// </summary>
    public static DateOnly ResolveClientDate(string? requestedDate, DateTime utcNow)
    {
        var utcToday = DateOnly.FromDateTime(utcNow);
        if (string.IsNullOrWhiteSpace(requestedDate))
            return utcToday;

        if (!DateOnly.TryParseExact(
                requestedDate.Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var parsed))
        {
            return utcToday;
        }

        var minDate = DateOnly.FromDateTime(utcNow.AddHours(-12));
        var maxDate = DateOnly.FromDateTime(utcNow.AddHours(14));

        if (parsed < minDate) return minDate;
        if (parsed > maxDate) return maxDate;
        return parsed;
    }

    /// <summary>
    /// Upper bound for archive/history reveal rules (`publish_date &lt; cutoff`).
    /// Never advances past server UTC today, so a +14h client date cannot unlock today's UTC answer.
    /// </summary>
    public static DateOnly ResolveRevealCutoff(string? requestedDate, DateTime utcNow)
    {
        var clientDate = ResolveClientDate(requestedDate, utcNow);
        var utcToday = DateOnly.FromDateTime(utcNow);
        return clientDate < utcToday ? clientDate : utcToday;
    }

    /// <summary>
    /// Immutability boundary for imports: any puzzle already live in UTC+14 is frozen.
    /// </summary>
    public static DateOnly FreezeCutoffDate(DateTime utcNow) =>
        DateOnly.FromDateTime(utcNow.AddHours(14));
}
