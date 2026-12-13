using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Players;
using GravirGlyph.Api.Puzzles;
using GravirGlyph.Api.Scoring;
using Xunit;

namespace GravirGlyph.Api.Tests;

public class AnswerMatcherTests
{
    [Fact]
    public void NormalizesCasePunctuationAndContractions()
    {
        Assert.Equal("it is not ready", AnswerMatcher.Normalize("It's NOT ready?!"));
        Assert.Equal("coffee or tea", AnswerMatcher.Normalize("  Coffee, or   tea? "));
    }

    [Fact]
    public void AcceptsAlternateAnswers()
    {
        var eval = AnswerMatcher.Evaluate("Coffee or tea, please!", "Coffee or tea?", ["coffee or tea", "coffee or tea please"]);
        Assert.True(eval.Solved);
        Assert.All(eval.Words, w => Assert.Equal("exact", w.Status));
    }

    [Fact]
    public void GivesWordleStylePerWordFeedback()
    {
        var eval = AnswerMatcher.Evaluate("tea or milk", "Coffee or tea?", ["coffee or tea"]);
        Assert.False(eval.Solved);
        Assert.Equal(3, eval.TargetWordCount);
        Assert.Equal(3, eval.Words.Count);
        Assert.Equal(("tea", "present"), (eval.Words[0].Word, eval.Words[0].Status));
        Assert.Equal(("or", "exact"), (eval.Words[1].Word, eval.Words[1].Status));
        Assert.Equal(("milk", "absent"), (eval.Words[2].Word, eval.Words[2].Status));
    }
}

public class GlyphSetTests
{
    private static GlyphSet LoadRepoGlyphSet()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "glyphs", "glyph-set.json"));
        return GlyphSet.LoadFromFile(path);
    }

    [Fact]
    public void MatchesExactFamilyAndWrongFeatures()
    {
        var set = LoadRepoGlyphSet();

        Assert.Equal("exact", set.CompareConsonant("p", "p"));
        Assert.Equal("family", set.CompareConsonant("p", "b")); // same place + manner
        Assert.Equal("family", set.CompareConsonant("p", "f")); // same place (lips)
        Assert.Equal("family", set.CompareConsonant("p", "t")); // same manner (stop)
        Assert.Equal("wrong", set.CompareConsonant("p", "l"));  // tip + liquid

        Assert.Equal("exact", set.CompareVowel("i", "i"));
        Assert.Equal("family", set.CompareVowel("i", "u")); // same height
        Assert.Equal("family", set.CompareVowel("i", "e")); // same backness
        Assert.Equal("wrong", set.CompareVowel("i", "o"));  // mid + back
    }

    [Fact]
    public void RevealsEnglishSoundHintOnlyWhenSlotSolved()
    {
        var set = LoadRepoGlyphSet();

        var wrong = set.EvaluateSlot(0, "k", "o", null, new SlotInput("k", "i", null));
        Assert.False(wrong.Solved);
        Assert.Null(wrong.SoundHint);

        var solved = set.EvaluateSlot(0, "k", "o", null, new SlotInput("k", "o", null));
        Assert.True(solved.Solved);
        Assert.Equal("koh", solved.SoundHint);
    }
}

public class PuzzleStoreTests
{
    private static GlyphSet LoadRepoGlyphSet()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "glyphs", "glyph-set.json"));
        return GlyphSet.LoadFromFile(path);
    }

    [Fact]
    public void SelectsExactDateOrCyclesDeterministically()
    {
        var tmp = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tmp, """
                {
                  "glyphSetVersion": 1,
                  "scoringVersion": 1,
                  "puzzles": [
                    {
                      "number": 1,
                      "publishDate": "2026-12-12",
                      "heard": "Qu'eau fit, hors thé ?",
                      "answer": "Coffee or tea?",
                      "accepted": ["coffee or tea"],
                      "clipId": "abc123",
                      "slots": [{ "onset": "k", "nucleus": "o", "rhythm": "long", "contour": 0.5 }]
                    },
                    {
                      "number": 2,
                      "publishDate": "2026-12-13",
                      "heard": "Deux chats d'eau.",
                      "answer": "The shadow",
                      "accepted": ["the shadow"],
                      "clipId": "def456",
                      "slots": [{ "onset": "d", "nucleus": "o", "rhythm": "short", "contour": 0.4 }]
                    }
                  ]
                }
                """);

            var store = new PuzzleStore(tmp, LoadRepoGlyphSet());
            Assert.Equal(2, store.Count);
            Assert.Equal(1, store.GetForDate(new DateOnly(2026, 12, 12))!.Number);
            Assert.Equal(2, store.GetForDate(new DateOnly(2026, 12, 13))!.Number);
            // Any future date still resolves cleanly via cyclic fallback
            Assert.NotNull(store.GetForDate(new DateOnly(2027, 1, 1)));

            // Playtest mode exposes all puzzles; strict daily hides future dates
            Assert.Equal(2, store.GetAvailable(new DateOnly(2026, 12, 12), allowFuture: true).Count);
            Assert.Single(store.GetAvailable(new DateOnly(2026, 12, 12), allowFuture: false));
            Assert.NotNull(store.GetByNumber(2, new DateOnly(2026, 12, 12), allowFuture: true));
            Assert.Null(store.GetByNumber(2, new DateOnly(2026, 12, 12), allowFuture: false));
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    [Fact]
    public void RejectsUnknownGlyphIdInManifest()
    {
        var tmp = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tmp, """
                {
                  "glyphSetVersion": 1,
                  "scoringVersion": 1,
                  "puzzles": [
                    {
                      "number": 1,
                      "publishDate": "2026-12-12",
                      "heard": "Test",
                      "answer": "Test",
                      "accepted": ["test"],
                      "clipId": "abc123",
                      "slots": [{ "onset": "INVALID", "nucleus": "o", "rhythm": "long", "contour": 0.5 }]
                    }
                  ]
                }
                """);

            Assert.Throws<InvalidOperationException>(() => new PuzzleStore(tmp, LoadRepoGlyphSet()));
        }
        finally
        {
            File.Delete(tmp);
        }
    }
}

public class DateWindowTests
{
    [Fact]
    public void AcceptsLocalDateWithinRealEarthTimezones()
    {
        // 2026-12-13 02:05 UTC is still 2026-12-12 20:05 in US Central (-06:00)
        var utcNow = new DateTime(2026, 12, 13, 2, 5, 0, DateTimeKind.Utc);
        Assert.Equal(new DateOnly(2026, 12, 12), DateWindow.ResolveClientDate("2026-12-12", utcNow));
        Assert.Equal(new DateOnly(2026, 12, 13), DateWindow.ResolveClientDate("2026-12-13", utcNow));

        // 2026-12-12 18:00 UTC is already 2026-12-13 in UTC+14
        var utcEvening = new DateTime(2026, 12, 12, 18, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateOnly(2026, 12, 13), DateWindow.ResolveClientDate("2026-12-13", utcEvening));
    }

    [Fact]
    public void ClampsSpoofedDatesAndFallsBackToUtcOnInvalidInput()
    {
        var utcNow = new DateTime(2026, 12, 13, 2, 5, 0, DateTimeKind.Utc);
        Assert.Equal(new DateOnly(2026, 12, 13), DateWindow.ResolveClientDate("2099-01-01", utcNow));
        Assert.Equal(new DateOnly(2026, 12, 12), DateWindow.ResolveClientDate("2020-01-01", utcNow));
        Assert.Equal(new DateOnly(2026, 12, 13), DateWindow.ResolveClientDate(null, utcNow));
        Assert.Equal(new DateOnly(2026, 12, 13), DateWindow.ResolveClientDate("not-a-date", utcNow));
    }
}

public class AltitudeCalculatorTests
{
    private static SlotFeedback Slot(int idx, bool solved) =>
        new(idx, solved ? "exact" : "wrong", solved ? "exact" : "wrong", null, solved, solved ? "ko" : null);

    private static AnswerEvaluation Eval(bool solved, params (string word, string status)[] words) =>
        new(solved, words.Select(w => new WordFeedback(w.word, w.status)).ToList(), 3);

    [Fact]
    public void GivesFull1000OnImmediateSummitWithZeroGlyphChecks()
    {
        var alt = AltitudeCalculator.Compute(4, [], [Eval(true, ("coffee", "exact"), ("or", "exact"), ("tea", "exact"))]);
        Assert.Equal(1000, alt);
    }

    [Fact]
    public void ClimbsProgressivelyAndNeverDecreases()
    {
        var g1 = Eval(false, ("coffee", "exact"), ("or", "exact"), ("sea", "absent"));
        var g2 = Eval(false, ("tea", "present"), ("coffee", "present"), ("or", "present"));
        var g3 = Eval(true, ("coffee", "exact"), ("or", "exact"), ("tea", "exact"));

        var a1 = AltitudeCalculator.Compute(4, [], [g1]);
        var a2 = AltitudeCalculator.Compute(4, [], [g1, g2]);
        var a3 = AltitudeCalculator.Compute(4, [], [g1, g2, g3]);

        Assert.Equal(400, a1);
        Assert.Equal(400, a2);
        Assert.Equal(833, a3);
    }

    [Fact]
    public void FloorsGlyphDecayAt40PercentForUnlimitedChecks()
    {
        var empty = new[] { Slot(0, false), Slot(1, false), Slot(2, false), Slot(3, false) };
        var many = Enumerable.Repeat<IReadOnlyList<SlotFeedback>>(empty, 12).ToList();

        Assert.Equal(760, AltitudeCalculator.Compute(4, many, [Eval(true)]));
        many.Add([Slot(0, true), Slot(1, false), Slot(2, false), Slot(3, false)]);
        Assert.Equal(40, AltitudeCalculator.Compute(4, many, []));
    }
}

public class PlayerAuthTests
{
    [Fact]
    public void SignsAndVerifiesCookieAndRejectsTampering()
    {
        var id = Guid.NewGuid();
        var key = "super-secret-session-key-for-tests";
        var signed = PlayerAuth.SignCookieValue(id, key);

        Assert.True(PlayerAuth.TryVerifyCookieValue(signed, key, out var verified));
        Assert.Equal(id, verified);

        Assert.False(PlayerAuth.TryVerifyCookieValue(signed + "x", key, out _));
        Assert.False(PlayerAuth.TryVerifyCookieValue(signed, "wrong-key", out _));
        Assert.False(PlayerAuth.TryVerifyCookieValue("not-a-cookie", key, out _));
    }

    [Fact]
    public void GeneratesHighEntropyRecoveryCodeWithTypoTolerantHashing()
    {
        var code1 = PlayerAuth.GenerateRecoveryCode();
        var code2 = PlayerAuth.GenerateRecoveryCode();

        Assert.NotEqual(code1, code2);
        Assert.Equal(30, code1.Length); // 26 base32 chars + 4 hyphens

        var hashA = PlayerAuth.HashRecoveryCode(code1);
        var hashB = PlayerAuth.HashRecoveryCode(code1.ToLowerInvariant().Replace("-", " "));
        Assert.Equal(32, hashA.Length);
        Assert.Equal(hashA, hashB);
    }

    [Fact]
    public void ValidatesDisplayNames()
    {
        Assert.True(PlayerAuth.TryNormalizeDisplayName("  Alpiniste 42 ", out var clean));
        Assert.Equal("Alpiniste 42", clean);
        Assert.False(PlayerAuth.TryNormalizeDisplayName("   ", out _));
        Assert.False(PlayerAuth.TryNormalizeDisplayName(new string('a', 25), out _));
    }
}
