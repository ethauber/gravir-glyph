using System.Net;
using GravirGlyph.Api.Db;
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

    [Fact]
    public void RevealCutoffNeverExceedsServerUtcToday()
    {
        // At 12:00 UTC on 2026-12-12, UTC+14 is already 2026-12-13, so ResolveClientDate allows 2026-12-13...
        var utcNoon = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(new DateOnly(2026, 12, 13), DateWindow.ResolveClientDate("2026-12-13", utcNoon));
        // ...but ResolveRevealCutoff clamps to server UTC today (2026-12-12) so today's answer cannot leak!
        Assert.Equal(new DateOnly(2026, 12, 12), DateWindow.ResolveRevealCutoff("2026-12-13", utcNoon));
        // And FreezeCutoffDate uses UTC+14 so already-live puzzles are frozen
        Assert.Equal(new DateOnly(2026, 12, 13), DateWindow.FreezeCutoffDate(utcNoon));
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
    public void ValidatesDisplayNamesAndHardensUnicodeAndPrefix()
    {
        var ok = PlayerAuth.ValidateDisplayName("  Alpiniste   42 ");
        Assert.Equal(DisplayNameStatus.Ok, ok.Status);
        Assert.Equal("Alpiniste 42", ok.Normalized);

        // NFKC normalizes fullwidth ASCII
        var nfkc = PlayerAuth.ValidateDisplayName("Ａｌｐｉｎｅ");
        Assert.Equal(DisplayNameStatus.Ok, nfkc.Status);
        Assert.Equal("Alpine", nfkc.Normalized);

        // Rejects empty, too-long, zero-width/bidi format chars, non-ASCII space, reserved prefix
        Assert.Equal(DisplayNameStatus.Invalid, PlayerAuth.ValidateDisplayName("   ").Status);
        Assert.Equal(DisplayNameStatus.Invalid, PlayerAuth.ValidateDisplayName(new string('a', 25)).Status);
        Assert.Equal(DisplayNameStatus.Invalid, PlayerAuth.ValidateDisplayName("Bob\u200B").Status);
        Assert.Equal(DisplayNameStatus.Invalid, PlayerAuth.ValidateDisplayName("Bob\u202E").Status);
        Assert.Equal(DisplayNameStatus.Invalid, PlayerAuth.ValidateDisplayName("Bob\u00A0Smith").Status);
        Assert.Equal(DisplayNameStatus.Reserved, PlayerAuth.ValidateDisplayName("Grimpeur #AB12").Status);
        Assert.Equal(DisplayNameStatus.Reserved, PlayerAuth.ValidateDisplayName("grimpeur #9999").Status);
    }

    [Fact]
    public void BucketsIpv6AddressesToSlash64Prefix()
    {
        var a = PlayerAuth.RateLimitPartitionKey(IPAddress.Parse("2001:db8:abcd:12::1"));
        var b = PlayerAuth.RateLimitPartitionKey(IPAddress.Parse("2001:db8:abcd:12:ffff::99"));
        Assert.Equal(a, b);
        Assert.Equal("2001:db8:abcd:12::/64", a);
        Assert.Equal("203.0.113.7", PlayerAuth.RateLimitPartitionKey(IPAddress.Parse("203.0.113.7")));
    }
}

public class GameRepoBehaviorTests
{
    private static GlyphSet LoadRepoGlyphSet()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "glyphs", "glyph-set.json"));
        return GlyphSet.LoadFromFile(path);
    }

    private static (InMemoryGameRepo Repo, string TempFile) CreateRepo()
    {
        var tmp = Path.GetTempFileName();
        File.WriteAllText(tmp, """
            {
              "glyphSetVersion": 1,
              "scoringVersion": 1,
              "puzzles": [
                {
                  "number": 1,
                  "publishDate": "2026-12-11",
                  "heard": "Qu'eau fit, hors thé ?",
                  "answer": "Coffee or tea?",
                  "accepted": ["coffee or tea"],
                  "clipId": "clip1",
                  "slots": [
                    { "onset": "k", "nucleus": "o", "rhythm": "long", "contour": 0.45 },
                    { "onset": "f", "nucleus": "i", "rhythm": "short", "contour": 0.55 }
                  ]
                },
                {
                  "number": 2,
                  "publishDate": "2026-12-12",
                  "heard": "Deux chats d'eau.",
                  "answer": "The shadow",
                  "accepted": ["the shadow"],
                  "clipId": "clip2",
                  "slots": [
                    { "onset": "d", "nucleus": "ə", "rhythm": "short", "contour": 0.40 },
                    { "onset": "ʃ", "nucleus": "a", "rhythm": "long", "contour": 0.75 }
                  ]
                }
              ]
            }
            """);
        return (new InMemoryGameRepo(new PuzzleStore(tmp, LoadRepoGlyphSet())), tmp);
    }

    [Fact]
    public async Task EnforcesRevealRuleAndTracksRecoveryAndLeaderboard()
    {
        var (repo, tmp) = CreateRepo();
        try
        {
            var today = new DateOnly(2026, 12, 12);
            var p1 = await repo.GetPuzzleByNumberAsync(1, today, allowFuture: false);
            var p2 = await repo.GetPuzzleByNumberAsync(2, today, allowFuture: false);
            Assert.NotNull(p1);
            Assert.NotNull(p2);

            // Reveal rule: yesterday (#1) is revealed; today (#2) returns null (404)
            Assert.NotNull(await repo.GetArchiveRevealAsync(1, today, null));
            Assert.Null(await repo.GetArchiveRevealAsync(2, today, null));

            // Player plays yesterday + today, sets name, issues recovery code, restores
            var player = await repo.EnsurePlayerAsync(null);
            var nameRes = await repo.SetDisplayNameAsync(player.Id, "Alpiniste");
            Assert.Equal(DisplayNameStatus.Ok, nameRes.Status);

            var code = await repo.IssueRecoveryCodeAsync(player.Id);
            var restored = await repo.RestorePlayerByRecoveryCodeAsync(code);
            Assert.Equal(player.Id, restored);

            // Duplicate display name rejected case-insensitively with typed status
            var other = await repo.EnsurePlayerAsync(null);
            var dupRes = await repo.SetDisplayNameAsync(other.Id, "alpiniste");
            Assert.Equal(DisplayNameStatus.Taken, dupRes.Status);

            // Solve both days -> 2-day streak, 2000m total, on leaderboard
            var ans1 = await repo.SubmitAnswerAsync(player.Id, p1!, "Coffee or tea?");
            Assert.True(ans1.Solved);
            Assert.Equal(1000, ans1.Altitude);

            var ans2 = await repo.SubmitAnswerAsync(player.Id, p2!, "The shadow");
            Assert.True(ans2.Solved);
            Assert.Equal(1000, ans2.Altitude);

            var me = await repo.GetMeProfileAsync(player.Id, today);
            Assert.Equal("Alpiniste", me.DisplayName);
            Assert.Equal(2, me.CurrentStreak);
            Assert.Equal(2, me.BestStreak);
            Assert.Equal(2000, me.TotalElevation);
            Assert.Equal(2, me.SummitCount);

            // History reveals yesterday (#1) but hides today (#2)
            var history = await repo.GetHistoryAsync(player.Id, today, null, 30);
            Assert.Equal(2, history.Entries.Count);
            var todayEntry = history.Entries.Single(e => e.Number == 2);
            var pastEntry = history.Entries.Single(e => e.Number == 1);
            Assert.Null(todayEntry.Answer);
            Assert.Equal("Coffee or tea?", pastEntry.Answer);

            // Leaderboard includes caller at rank 1
            var board = await repo.GetLeaderboardAsync(2, player.Id);
            Assert.Single(board.Top);
            Assert.Equal("Alpiniste", board.Top[0].DisplayName);
            Assert.Equal(1, board.Caller?.Rank);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    [Fact]
    public async Task GiveUpPreservesGlyphAltitudeAndRevealsAnswer()
    {
        var (repo, tmp) = CreateRepo();
        try
        {
            var glyphSet = LoadRepoGlyphSet();
            var today = new DateOnly(2026, 12, 12);
            var p2 = (await repo.GetPuzzleByNumberAsync(2, today, allowFuture: false))!;
            var player = await repo.EnsurePlayerAsync(null);

            // Give-up with zero attempts is rejected server-side
            var rejected = await repo.GiveUpAsync(player.Id, p2);
            Assert.False(rejected.Allowed);
            Assert.Null(rejected.Response);

            var g = await repo.SubmitGlyphsAsync(player.Id, p2, [new SlotInput("d", "ə", null), new SlotInput(null, "i", null)], glyphSet);
            Assert.Equal(200, g.Altitude);

            var gaveUp = await repo.GiveUpAsync(player.Id, p2);
            Assert.True(gaveUp.Allowed);
            Assert.Equal(200, gaveUp.Response!.Altitude);
            Assert.Equal("The shadow", gaveUp.Response.Answer);

            var snap = await repo.GetSessionSnapshotAsync(player.Id, p2);
            Assert.True(snap.GaveUp);
            Assert.False(snap.Summited);
            Assert.Equal(200, snap.Altitude);

            // Gave-up sessions do not place on the summit leaderboard
            var board = await repo.GetLeaderboardAsync(2, player.Id);
            Assert.Empty(board.Top);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    [Fact]
    public void ComputesStreaksAccurately()
    {
        var today = new DateOnly(2026, 12, 12);
        var (cur, best) = PostgresGameRepo.ComputeStreaks([
            new DateOnly(2026, 12, 12),
            new DateOnly(2026, 12, 11),
            new DateOnly(2026, 12, 9),
            new DateOnly(2026, 12, 8),
            new DateOnly(2026, 12, 7),
        ], today);

        Assert.Equal(2, cur);
        Assert.Equal(3, best);
    }

    [Fact]
    public async Task HistoryPaginationDoesNotReturnTrailingEmptyPage()
    {
        var (repo, tmp) = CreateRepo();
        try
        {
            var today = new DateOnly(2026, 12, 12);
            var p1 = (await repo.GetPuzzleByNumberAsync(1, today, allowFuture: false))!;
            var p2 = (await repo.GetPuzzleByNumberAsync(2, today, allowFuture: false))!;
            var player = await repo.EnsurePlayerAsync(null);

            await repo.SubmitAnswerAsync(player.Id, p1, "Coffee or tea?");
            await repo.SubmitAnswerAsync(player.Id, p2, "The shadow");

            // Exact page size (2 of 2) -> nextBefore must be null
            var fullPage = await repo.GetHistoryAsync(player.Id, today, null, limit: 2);
            Assert.Equal(2, fullPage.Entries.Count);
            Assert.Null(fullPage.NextBefore);

            // Smaller page size (1 of 2) -> nextBefore points to puzzle 2
            var firstPage = await repo.GetHistoryAsync(player.Id, today, null, limit: 1);
            Assert.Single(firstPage.Entries);
            Assert.Equal(2, firstPage.NextBefore);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    [Fact]
    public void ImporterFailsWhenAudioDirIsRequiredAndMissing()
    {
        var set = LoadRepoGlyphSet();
        var manifest = PuzzleImporter.ParseManifest("""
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
                  "clipId": "nonexistent_clip",
                  "slots": [{ "onset": "t", "nucleus": "e", "rhythm": "short", "contour": 0.5 }]
                }
              ]
            }
            """);

        Assert.Throws<DirectoryNotFoundException>(() =>
            PuzzleImporter.ValidateManifest(manifest, set, "/tmp/definitely-missing-gravir-audio-dir", requireAudioDir: true));
    }

    [Fact]
    public void MigrationChecksumNormalizesCrlfAndLfLineEndings()
    {
        var lf = "CREATE TABLE t (\n  id int\n);\n";
        var crlf = "CREATE TABLE t (\r\n  id int\r\n);\r\n";
        Assert.Equal(Migrator.ComputeChecksum(lf), Migrator.ComputeChecksum(crlf));
    }

    [Fact]
    public async Task PreservesCheckCountAndLatestSlotsBeyondStoredEventCap()
    {
        var (repo, tmp) = CreateRepo();
        try
        {
            var glyphSet = LoadRepoGlyphSet();
            var today = new DateOnly(2026, 12, 12);
            var p2 = (await repo.GetPuzzleByNumberAsync(2, today, allowFuture: false))!;
            var player = await repo.EnsurePlayerAsync(null);

            var filler = new[] { new SlotInput("p", "i", null), new SlotInput("p", "i", null) };
            for (var i = 0; i < 54; i++)
                await repo.SubmitGlyphsAsync(player.Id, p2, filler, glyphSet);

            // 55th check uses different slots and matches slot 0
            var finalSlots = new[] { new SlotInput("d", "ə", null), new SlotInput("k", "o", null) };
            await repo.SubmitGlyphsAsync(player.Id, p2, finalSlots, glyphSet);

            var snap = await repo.GetSessionSnapshotAsync(player.Id, p2);
            Assert.Equal(55, snap.GlyphChecks);
            Assert.Equal(PostgresGameRepo.MaxSnapshotGlyphHistory, snap.GlyphHistory.Count);
            Assert.Equal("d", snap.LastSlots![0].Onset);
            Assert.Equal("duh", snap.GlyphHistory[^1][0].SoundHint);
        }
        finally
        {
            File.Delete(tmp);
        }
    }
}
