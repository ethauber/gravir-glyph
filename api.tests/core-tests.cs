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
    public void GivesDynamicPeakOnImmediateSummitWithZeroGlyphChecks()
    {
        Assert.Equal(1000, AltitudeCalculator.Compute(3, [], [Eval(true, ("get", "exact"), ("ready", "exact"))]));
        Assert.Equal(1050, AltitudeCalculator.Compute(4, [], [Eval(true, ("coffee", "exact"), ("or", "exact"), ("tea", "exact"))]));
        Assert.Equal(1100, AltitudeCalculator.Compute(5, [], [Eval(true, ("follow", "exact"), ("the", "exact"), ("leader", "exact"))]));
        Assert.Equal(1150, AltitudeCalculator.Compute(6, [], [Eval(true)]));
        Assert.Equal(1150, AltitudeCalculator.Compute(8, [], [Eval(true)]));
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

        Assert.Equal(420, a1);
        Assert.Equal(420, a2);
        Assert.Equal(875, a3);
    }

    [Fact]
    public void FloorsGlyphDecayAt40PercentForUnlimitedChecks()
    {
        var empty = new[] { Slot(0, false), Slot(1, false), Slot(2, false), Slot(3, false) };
        var many = Enumerable.Repeat<IReadOnlyList<SlotFeedback>>(empty, 12).ToList();

        Assert.Equal(798, AltitudeCalculator.Compute(4, many, [Eval(true)]));
        many.Add([Slot(0, true), Slot(1, false), Slot(2, false), Slot(3, false)]);
        // 13 glyph checks also earns the 150 m attempt effort floor (<15s, 3+ attempts), exceeding raw 42 m
        Assert.Equal(150, AltitudeCalculator.Compute(4, many, []));
    }

    [Fact]
    public void AppliesDynamicListenAndSpeedPrecisionAtSummitWithCaps()
    {
        // 4 slots => 1050 m peak; 2 listens & 10s are free
        Assert.Equal(1050, AltitudeCalculator.Compute(4, [], [Eval(true)], elapsedMs: 10_000, listens: 2));
        // 4 listens (-16 m) + 22s elapsed (12s over 10s => -4 m) => 1030 m
        Assert.Equal(1030, AltitudeCalculator.Compute(4, [], [Eval(true)], elapsedMs: 22_000, listens: 4));
        // Extreme listens & time cap at -80 m and -60 m => 1050 - 140 = 910 m
        Assert.Equal(910, AltitudeCalculator.Compute(4, [], [Eval(true)], elapsedMs: 600_000, listens: 99));
    }

    [Fact]
    public void EffortFloorRewardsTimeAndGuessesUpTo250WhileKeepingInstantGiveUpAtZero()
    {
        // Immediate give-up (<15s, 0 or 1 quick attempt) stays 0 m
        Assert.Equal(0, AltitudeCalculator.ComputeEffortFloor(3_000, 0));
        Assert.Equal(0, AltitudeCalculator.ComputeEffortFloor(14_999, 1));

        // 15s+ gives 100 m + 50 m per attempt (up to 3 = 150 m) => max 250 m
        Assert.Equal(100, AltitudeCalculator.ComputeEffortFloor(15_000, 0));
        Assert.Equal(150, AltitudeCalculator.ComputeEffortFloor(15_000, 1));
        Assert.Equal(200, AltitudeCalculator.ComputeEffortFloor(15_000, 2));
        Assert.Equal(250, AltitudeCalculator.ComputeEffortFloor(15_000, 3));
        Assert.Equal(250, AltitudeCalculator.ComputeEffortFloor(120_000, 10));

        // Multiple quick attempts (<15s) earn 50 m each starting at 2 attempts (capped at 150 m)
        Assert.Equal(100, AltitudeCalculator.ComputeEffortFloor(5_000, 2));
        Assert.Equal(150, AltitudeCalculator.ComputeEffortFloor(5_000, 3));
        Assert.Equal(150, AltitudeCalculator.ComputeEffortFloor(5_000, 7));
    }

    [Fact]
    public void LegacyScoringVersionOneKeepsFlat1000PeakAndZeroEffortFloor()
    {
        Assert.Equal(1000, AltitudeCalculator.MaxAltitudeForSlots(5, AltitudeCalculator.LegacyVersion));
        Assert.Equal(1000, AltitudeCalculator.Compute(4, [], [Eval(true)], elapsedMs: 60_000, listens: 10, scoringVersion: AltitudeCalculator.LegacyVersion));
        Assert.Equal(0, AltitudeCalculator.Compute(4, [], [Eval(false), Eval(false), Eval(false)], elapsedMs: 30_000, scoringVersion: AltitudeCalculator.LegacyVersion));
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

            // Reveal rule: unauthenticated or uncompleted past puzzle (#1) returns null (404)
            Assert.Null(await repo.GetArchiveRevealAsync(1, today, null));
            Assert.Null(await repo.GetArchiveRevealAsync(2, today, null));

            // Player plays yesterday + today, sets name, issues recovery code, restores
            var player = await repo.EnsurePlayerAsync(null);
            Assert.Null(await repo.GetArchiveRevealAsync(1, today, player.Id));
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

            // Now that player completed yesterday (#1), archive reveals #1 for player, still 404 for other player
            Assert.NotNull(await repo.GetArchiveRevealAsync(1, today, player.Id));
            Assert.Null(await repo.GetArchiveRevealAsync(1, today, other.Id));

            var ans2 = await repo.SubmitAnswerAsync(player.Id, p2!, "The shadow");
            Assert.True(ans2.Solved);
            Assert.Equal(1000, ans2.Altitude);
            // Today (#2) STILL does not reveal via archive even after solving
            Assert.Null(await repo.GetArchiveRevealAsync(2, today, player.Id));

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

            // Gave-up sessions are recorded on the per-ascent leaderboard with Summited = false
            var board = await repo.GetLeaderboardAsync(2, player.Id);
            var row = Assert.Single(board.Top);
            Assert.Equal(200, row.Altitude);
            Assert.False(row.Summited);
            Assert.True(row.IsYou);

            // Re-saving display name and submitting the right answer after give-up never overrides give-up
            Assert.Equal(DisplayNameStatus.Ok, (await repo.SetDisplayNameAsync(player.Id, "Hannah")).Status);
            var afterAnswer = await repo.SubmitAnswerAsync(player.Id, p2, "The shadow");
            Assert.False(afterAnswer.Solved);
            Assert.Equal(200, afterAnswer.Altitude);

            var boardAfter = await repo.GetLeaderboardAsync(2, player.Id);
            Assert.Equal("Hannah", boardAfter.Top[0].DisplayName);
            Assert.False(boardAfter.Top[0].Summited);
            Assert.Equal(200, boardAfter.Top[0].Altitude);
        }
        finally
        {
            File.Delete(tmp);
        }
    }

    [Fact]
    public async Task OverallLeaderboardAggregatesElevationAndInProgressHistoryDoesNotSpoilPastAscents()
    {
        var (repo, tmp) = CreateRepo();
        try
        {
            var today = new DateOnly(2026, 12, 12);
            var p1 = (await repo.GetPuzzleByNumberAsync(1, today, allowFuture: false))!;
            var p2 = (await repo.GetPuzzleByNumberAsync(2, today, allowFuture: false))!;

            var alice = await repo.EnsurePlayerAsync(null);
            await repo.SetDisplayNameAsync(alice.Id, "Alice");
            await repo.SubmitAnswerAsync(alice.Id, p1, "Coffee or tea?");
            await repo.SubmitAnswerAsync(alice.Id, p2, "The shadow");

            var bob = await repo.EnsurePlayerAsync(null);
            await repo.SetDisplayNameAsync(bob.Id, "Bob");
            await repo.SubmitAnswerAsync(bob.Id, p1, "wrong one"); // in-progress on past puzzle #1
            await repo.SubmitAnswerAsync(bob.Id, p2, "wrong two");
            await repo.SubmitAnswerAsync(bob.Id, p2, "wrong three");
            await repo.GiveUpAsync(bob.Id, p2); // 100 m effort floor from 2 attempts

            // In-progress past ascent (#1) MUST NOT reveal answer in Bob's history
            var bobHist = await repo.GetHistoryAsync(bob.Id, today, null, 10);
            var p1Hist = bobHist.Entries.Single(e => e.Number == 1);
            Assert.Null(p1Hist.Answer);
            Assert.Null(p1Hist.Heard);

            // Overall leaderboard ranks Alice (#1, 2000 m, 2 summits) ahead of Bob (#2, 100 m, 0 summits)
            var overall = await repo.GetOverallLeaderboardAsync(bob.Id);
            Assert.Equal(2, overall.Top.Count);
            Assert.Equal("Alice", overall.Top[0].DisplayName);
            Assert.Equal(2000, overall.Top[0].TotalElevation);
            Assert.Equal(2, overall.Top[0].Summits);
            Assert.Equal(2, overall.Top[0].AscentsPlayed);

            Assert.Equal("Bob", overall.Top[1].DisplayName);
            Assert.Equal(100, overall.Top[1].TotalElevation);
            Assert.Equal(0, overall.Top[1].Summits);
            Assert.Equal(1, overall.Top[1].AscentsPlayed);
            Assert.True(overall.Top[1].IsYou);
            Assert.Equal(2, overall.Caller?.Rank);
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

    [Fact]
    public async Task DuplicateJunkChecksAndGuessesDoNotFarmEffortFloor()
    {
        var (repo, tmp) = CreateRepo();
        try
        {
            var glyphSet = LoadRepoGlyphSet();
            var today = new DateOnly(2026, 12, 12);
            var p2 = (await repo.GetPuzzleByNumberAsync(2, today, allowFuture: false))!;
            var player = await repo.EnsurePlayerAsync(null);

            // Submitting the exact same junk glyph input 5 times in <15s counts as 1 distinct attempt => 0 m!
            var junk = new[] { new SlotInput("p", "i", null), new SlotInput(null, null, null) };
            for (var i = 0; i < 5; i++)
            {
                var r = await repo.SubmitGlyphsAsync(player.Id, p2, junk, glyphSet);
                Assert.Equal(0, r.Altitude);
            }

            // Repeating the same wrong answer text 4 times adds only 1 more distinct attempt (total 2 => 100 m, not 150 m)
            for (var i = 0; i < 4; i++)
            {
                var r = await repo.SubmitAnswerAsync(player.Id, p2, "not even close");
                Assert.Equal(100, r.Altitude);
            }

            // A 3rd distinct attempt raises the floor to 150 m
            var third = await repo.SubmitAnswerAsync(player.Id, p2, "something else");
            Assert.Equal(150, third.Altitude);
        }
        finally
        {
            File.Delete(tmp);
        }
    }
}
