using System.Text.Json;
using System.Text.Json.Serialization;

namespace GravirGlyph.Api.Glyphs;

public sealed record GlyphSetData(
    int Version,
    IReadOnlyList<ConsonantGlyph> Consonants,
    IReadOnlyList<VowelGlyph> Vowels
);

public sealed record ConsonantGlyph(
    string Id,
    string Ipa,
    string Place,
    string Manner,
    bool Voiced,
    string Hint,
    int Row,
    int Col
);

public sealed record VowelGlyph(
    string Id,
    string Ipa,
    string Height,
    string Backness,
    bool Rounded,
    int[] Chladni,
    string Hint,
    int Row,
    int Col
);

public sealed record SlotInput(string? Onset, string? Nucleus, string? Coda);

public sealed record SlotFeedback(
    int Index,
    string? Onset,
    string Nucleus,
    string? Coda,
    bool Solved,
    string? SoundHint
);

public sealed class GlyphSet
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public GlyphSetData Data { get; }
    private readonly Dictionary<string, ConsonantGlyph> _consonants;
    private readonly Dictionary<string, VowelGlyph> _vowels;

    public GlyphSet(GlyphSetData data)
    {
        Data = data;
        _consonants = data.Consonants.ToDictionary(c => c.Id, StringComparer.Ordinal);
        _vowels = data.Vowels.ToDictionary(v => v.Id, StringComparer.Ordinal);
    }

    public static GlyphSet LoadFromFile(string path)
    {
        var json = File.ReadAllText(path);
        var data = JsonSerializer.Deserialize<GlyphSetData>(json, JsonOpts)
            ?? throw new InvalidOperationException($"Failed to parse glyph set at {path}");
        return new GlyphSet(data);
    }

    public bool HasConsonant(string? id) => id is not null && _consonants.ContainsKey(id);
    public bool HasVowel(string? id) => id is not null && _vowels.ContainsKey(id);

    public string CompareConsonant(string? targetId, string? guessId)
    {
        if (targetId is null && guessId is null) return "exact";
        if (targetId is null || guessId is null) return "wrong";
        if (targetId == guessId) return "exact";
        if (!_consonants.TryGetValue(targetId, out var target) ||
            !_consonants.TryGetValue(guessId, out var guess))
            return "wrong";

        return target.Place == guess.Place || target.Manner == guess.Manner
            ? "family"
            : "wrong";
    }

    public string CompareVowel(string targetId, string? guessId)
    {
        if (guessId is null) return "wrong";
        if (targetId == guessId) return "exact";
        if (!_vowels.TryGetValue(targetId, out var target) ||
            !_vowels.TryGetValue(guessId, out var guess))
            return "wrong";

        return target.Height == guess.Height || target.Backness == guess.Backness
            ? "family"
            : "wrong";
    }

    public SlotFeedback EvaluateSlot(int index, string? targetOnset, string targetNucleus, string? targetCoda, SlotInput guess)
    {
        var onsetResult = targetOnset is null && guess.Onset is null
            ? null
            : CompareConsonant(targetOnset, guess.Onset);
        var nucleusResult = CompareVowel(targetNucleus, guess.Nucleus);
        var codaResult = targetCoda is null && guess.Coda is null
            ? null
            : CompareConsonant(targetCoda, guess.Coda);

        var solved =
            (onsetResult is null or "exact") &&
            nucleusResult == "exact" &&
            (codaResult is null or "exact");

        string? soundHint = null;
        if (solved)
        {
            var parts = new List<string>(3);
            if (targetOnset is not null && _consonants.TryGetValue(targetOnset, out var o)) parts.Add(o.Hint);
            if (_vowels.TryGetValue(targetNucleus, out var v)) parts.Add(v.Hint);
            if (targetCoda is not null && _consonants.TryGetValue(targetCoda, out var c)) parts.Add(c.Hint);
            soundHint = string.Concat(parts);
        }

        return new SlotFeedback(index, onsetResult, nucleusResult, codaResult, solved, soundHint);
    }
}
