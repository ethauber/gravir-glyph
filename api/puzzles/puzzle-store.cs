using System.Text.Json;
using GravirGlyph.Api.Glyphs;

namespace GravirGlyph.Api.Puzzles;

public sealed record PuzzleSlot(
    string? Onset,
    string Nucleus,
    string? Coda,
    string Rhythm,
    double Contour
);

public sealed record PuzzleRecord(
    int Number,
    DateOnly PublishDate,
    string Heard,
    string Answer,
    IReadOnlyList<string> Accepted,
    string ClipId,
    IReadOnlyList<PuzzleSlot> Slots
);

public sealed record PuzzleManifest(
    int GlyphSetVersion,
    int ScoringVersion,
    IReadOnlyList<PuzzleRecord> Puzzles
);

public sealed class PuzzleStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly string _manifestPath;
    private readonly GlyphSet _glyphSet;
    private readonly object _lock = new();
    private DateTime _lastWriteUtc;
    private IReadOnlyList<PuzzleRecord> _puzzles = [];

    public PuzzleStore(string manifestPath, GlyphSet glyphSet)
    {
        _manifestPath = manifestPath;
        _glyphSet = glyphSet;
        ReloadIfChanged();
    }

    public int Count
    {
        get
        {
            ReloadIfChanged();
            return _puzzles.Count;
        }
    }

    public PuzzleRecord? GetForDate(DateOnly utcToday)
    {
        ReloadIfChanged();
        var list = _puzzles;
        if (list.Count == 0) return null;

        var exact = list.FirstOrDefault(p => p.PublishDate == utcToday);
        if (exact is not null) return exact;

        // M1 fallback: cycle deterministically through starter puzzles so the box always has an active ascent.
        var idx = ((utcToday.DayNumber % list.Count) + list.Count) % list.Count;
        return list[idx];
    }

    public IReadOnlyList<PuzzleRecord> GetAvailable(DateOnly utcToday, bool allowFuture)
    {
        ReloadIfChanged();
        return allowFuture
            ? _puzzles
            : _puzzles.Where(p => p.PublishDate <= utcToday).ToList();
    }

    public PuzzleRecord? GetByNumber(int number, DateOnly utcToday, bool allowFuture)
    {
        ReloadIfChanged();
        var match = _puzzles.FirstOrDefault(p => p.Number == number);
        if (match is null) return null;
        if (!allowFuture && match.PublishDate > utcToday) return null;
        return match;
    }

    private void ReloadIfChanged()
    {
        if (!File.Exists(_manifestPath)) return;
        var writeTime = File.GetLastWriteTimeUtc(_manifestPath);
        if (writeTime == _lastWriteUtc && _puzzles.Count > 0) return;

        lock (_lock)
        {
            writeTime = File.GetLastWriteTimeUtc(_manifestPath);
            if (writeTime == _lastWriteUtc && _puzzles.Count > 0) return;

            var json = File.ReadAllText(_manifestPath);
            var manifest = JsonSerializer.Deserialize<PuzzleManifest>(json, JsonOpts)
                ?? throw new InvalidOperationException($"Failed to parse puzzle manifest at {_manifestPath}");

            foreach (var p in manifest.Puzzles)
            {
                foreach (var s in p.Slots)
                {
                    if (s.Onset is not null && !_glyphSet.HasConsonant(s.Onset))
                        throw new InvalidOperationException($"Puzzle #{p.Number}: unknown onset glyph '{s.Onset}'");
                    if (!_glyphSet.HasVowel(s.Nucleus))
                        throw new InvalidOperationException($"Puzzle #{p.Number}: unknown nucleus glyph '{s.Nucleus}'");
                    if (s.Coda is not null && !_glyphSet.HasConsonant(s.Coda))
                        throw new InvalidOperationException($"Puzzle #{p.Number}: unknown coda glyph '{s.Coda}'");
                }
            }

            _puzzles = manifest.Puzzles.OrderBy(p => p.Number).ToList();
            _lastWriteUtc = writeTime;
        }
    }
}
