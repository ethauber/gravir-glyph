using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GravirGlyph.Api.Db;
using GravirGlyph.Api.Glyphs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace GravirGlyph.Api.Tests;

internal sealed class TestRemoteIpStartupFilter(IPAddress? remoteIp) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (ctx, nextMiddleware) =>
        {
            ctx.Connection.RemoteIpAddress = remoteIp;
            await nextMiddleware();
        });
        next(app);
    };
}

internal sealed class AdjustableTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public DateTimeOffset Current { get; set; } = utcNow;
    public override DateTimeOffset GetUtcNow() => Current;
    public void Advance(TimeSpan delta) => Current = Current.Add(delta);
}

public sealed class ApiTestFixture : IDisposable
{
    public string TempManifestPath { get; }
    public WebApplicationFactory<Program> Factory { get; }
    // Fixed at 2026-12-12 12:00 UTC so UTC+14 is deterministically 2026-12-13 regardless of wall clock.
    public DateTimeOffset FixedUtcNow { get; } = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    public DateOnly UtcToday { get; } = new(2026, 12, 12);
    internal AdjustableTimeProvider Clock { get; }

    public ApiTestFixture(bool localAdminMode = false, IPAddress? remoteIp = null, bool useNullRemoteIp = false)
    {
        var effectiveIp = useNullRemoteIp ? null : (remoteIp ?? IPAddress.Loopback);
        Clock = new AdjustableTimeProvider(FixedUtcNow);
        TempManifestPath = Path.GetTempFileName();
        var yesterday = UtcToday.AddDays(-1).ToString("yyyy-MM-dd");
        var today = UtcToday.ToString("yyyy-MM-dd");
        var tomorrow = UtcToday.AddDays(1).ToString("yyyy-MM-dd");

        File.WriteAllText(TempManifestPath, $$"""
            {
              "glyphSetVersion": 1,
              "scoringVersion": 1,
              "puzzles": [
                {
                  "number": 1,
                  "publishDate": "{{yesterday}}",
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
                  "publishDate": "{{today}}",
                  "heard": "Deux chats d'eau.",
                  "answer": "The shadow",
                  "accepted": ["the shadow"],
                  "clipId": "clip2",
                  "slots": [
                    { "onset": "d", "nucleus": "ə", "rhythm": "short", "contour": 0.40 },
                    { "onset": "ʃ", "nucleus": "a", "rhythm": "long", "contour": 0.75 }
                  ]
                },
                {
                  "number": 3,
                  "publishDate": "{{tomorrow}}",
                  "heard": "Guette, raie dit !",
                  "answer": "Get ready!",
                  "accepted": ["get ready"],
                  "clipId": "clip3",
                  "slots": [
                    { "onset": "g", "nucleus": "ɛ", "coda": "t", "rhythm": "short", "contour": 0.50 },
                    { "onset": "ʁ", "nucleus": "e", "rhythm": "long", "contour": 0.78 }
                  ]
                }
              ]
            }
            """);

        var glyphPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "glyphs", "glyph-set.json"));

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            builder.UseSetting("ConnectionStrings:Db", "");
            builder.UseSetting("SessionKey", "endpoint-test-session-key-1234567890");
            builder.UseSetting("GLYPH_SET_PATH", glyphPath);
            builder.UseSetting("PUZZLES_PATH", TempManifestPath);
            builder.UseSetting("ALLOW_FUTURE_PUZZLES", "false");
            builder.UseSetting("LOCAL_ADMIN_MODE", localAdminMode ? "true" : "false");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<TimeProvider>();
                services.AddSingleton<TimeProvider>(Clock);
                services.AddSingleton<IStartupFilter>(new TestRemoteIpStartupFilter(effectiveIp));
            });
        });
    }

    public HttpClient CreateCookieClient() =>
        Factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true,
            AllowAutoRedirect = false,
        });

    public void Dispose()
    {
        Factory.Dispose();
        if (File.Exists(TempManifestPath)) File.Delete(TempManifestPath);
    }
}

public class EndpointIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task StrictDefaultHidesFuturePuzzlesAndGiveUpRequiresAttempt()
    {
        using var fx = new ApiTestFixture();
        using var client = fx.CreateCookieClient();

        // Future puzzle (#3) is hidden under strict default
        var futureGet = await client.GetAsync("/api/puzzles/3");
        Assert.Equal(HttpStatusCode.NotFound, futureGet.StatusCode);

        var futureGiveUp = await client.PostAsync("/api/puzzles/3/give-up", null);
        Assert.Equal(HttpStatusCode.NotFound, futureGiveUp.StatusCode);

        // Give-up on today's puzzle (#2) with zero attempts is rejected (400 ProblemDetails)
        var zeroGiveUp = await client.PostAsync("/api/puzzles/2/give-up", null);
        Assert.Equal(HttpStatusCode.BadRequest, zeroGiveUp.StatusCode);
        var problemBody = await zeroGiveUp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("shadow", problemBody, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SpoofedFutureDateAndUnplayedArchiveCannotLeakAnswers()
    {
        using var fx = new ApiTestFixture();
        using var client = fx.CreateCookieClient();
        var tomorrow = fx.UtcToday.AddDays(1).ToString("yyyy-MM-dd");

        // Unplayed past puzzle (#1) MUST return 404 so overall/past leaderboards cannot be farmed
        var unplayedArchive = await client.GetAsync("/api/archive/1");
        Assert.Equal(HttpStatusCode.NotFound, unplayedArchive.StatusCode);

        // In-progress past puzzle (#1) STILL returns 404
        await client.PostAsJsonAsync("/api/puzzles/1/answer", new AnswerRequest("wrong guess"));
        var inProgressArchive = await client.GetAsync("/api/archive/1");
        Assert.Equal(HttpStatusCode.NotFound, inProgressArchive.StatusCode);

        // Once completed (summited or gave up), past puzzle (#1) reveals normally
        var solvePast = await client.PostAsJsonAsync("/api/puzzles/1/answer", new AnswerRequest("Coffee or tea?"));
        Assert.Equal(HttpStatusCode.OK, solvePast.StatusCode);
        var pastReveal = await client.GetAsync("/api/archive/1");
        Assert.Equal(HttpStatusCode.OK, pastReveal.StatusCode);

        // Today (#2) MUST stay 404 even when caller spoofs ?date=<tomorrow> (+14h bypass attempt)
        var spoofedArchive = await client.GetAsync($"/api/archive/2?date={tomorrow}");
        Assert.Equal(HttpStatusCode.NotFound, spoofedArchive.StatusCode);

        // Make a wrong guess on today (#2), then inspect /api/me/history?date=<tomorrow>
        var guessRes = await client.PostAsJsonAsync("/api/puzzles/2/answer", new AnswerRequest("wrong guess"));
        Assert.Equal(HttpStatusCode.OK, guessRes.StatusCode);

        var histRes = await client.GetAsync($"/api/me/history?date={tomorrow}");
        Assert.Equal(HttpStatusCode.OK, histRes.StatusCode);
        var hist = await histRes.Content.ReadFromJsonAsync<HistoryResponse>(JsonOpts);
        Assert.NotNull(hist);
        var entry = hist!.Entries.Single(e => e.Number == 2);
        Assert.Null(entry.Answer);
        Assert.Null(entry.Heard);
    }

    [Fact]
    public async Task ReadEndpointsDoNotMintCookiesAndReloadHydratesGlyphFeedback()
    {
        using var fx = new ApiTestFixture();
        using var client = fx.CreateCookieClient();

        // Cookieless GET /api/me does NOT set gg_player cookie
        var meRes = await client.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.OK, meRes.StatusCode);
        Assert.False(meRes.Headers.Contains("Set-Cookie"));

        // Submit glyphs on today (#2) -> sets cookie & computes altitude
        var glyphReq = new GlyphSubmissionRequest([
            new SlotInput("d", "ə", null),
            new SlotInput("p", "i", null),
        ]);
        var subRes = await client.PostAsJsonAsync("/api/puzzles/2/glyphs", glyphReq);
        Assert.Equal(HttpStatusCode.OK, subRes.StatusCode);
        var subBody = await subRes.Content.ReadFromJsonAsync<GlyphSubmissionResponse>(JsonOpts);
        Assert.Equal(200, subBody!.Altitude);

        // Reload GET /api/puzzles/2 -> hydrates full glyphHistory and lastSlots
        var reload = await client.GetFromJsonAsync<TodayPuzzleResponse>("/api/puzzles/2", JsonOpts);
        Assert.NotNull(reload?.Session);
        Assert.Equal(200, reload!.Session!.Altitude);
        Assert.Equal(1, reload.Session.GlyphChecks);
        Assert.Single(reload.Session.GlyphHistory);
        Assert.True(reload.Session.GlyphHistory[0][0].Solved);
        Assert.Equal("duh", reload.Session.GlyphHistory[0][0].SoundHint);
        Assert.NotNull(reload.Session.LastSlots);
        Assert.Equal("d", reload.Session.LastSlots![0].Onset);
        Assert.Equal("ə", reload.Session.LastSlots[0].Nucleus);
    }

    [Fact]
    public async Task RestoreEndpointHasDedicatedTightRateLimit()
    {
        using var fx = new ApiTestFixture();
        using var client = fx.CreateCookieClient();

        // 5/min on /api/player/restore: first 5 reach handler (404), 6th hits 429
        for (var i = 0; i < 5; i++)
        {
            var r = await client.PostAsJsonAsync("/api/player/restore", new RestoreRequest("AAAAA-BBBBB-CCCCC-DDDDD-EEEEEE"));
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        }

        var sixth = await client.PostAsJsonAsync("/api/player/restore", new RestoreRequest("AAAAA-BBBBB-CCCCC-DDDDD-EEEEEE"));
        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.StatusCode);

        // Normal read endpoints still succeed (global 120/min unaffected by restore bucket)
        var puzzles = await client.GetAsync("/api/puzzles");
        Assert.Equal(HttpStatusCode.OK, puzzles.StatusCode);
    }

    [Fact]
    public async Task RejectsEmptyGlyphSubmissionAndCapsSnapshotGlyphHistory()
    {
        using var fx = new ApiTestFixture();
        using var client = fx.CreateCookieClient();

        // All-empty glyph check is rejected (400) and cannot satisfy give-up guard
        var emptyReq = new GlyphSubmissionRequest([
            new SlotInput(null, null, null),
            new SlotInput(null, null, null),
        ]);
        var emptyRes = await client.PostAsJsonAsync("/api/puzzles/2/glyphs", emptyReq);
        Assert.Equal(HttpStatusCode.BadRequest, emptyRes.StatusCode);

        var stillBlocked = await client.PostAsync("/api/puzzles/2/give-up", null);
        Assert.Equal(HttpStatusCode.BadRequest, stillBlocked.StatusCode);

        // Submit 14 valid checks -> snapshot caps GlyphHistory at 10 while keeping full GlyphChecks count
        var validReq = new GlyphSubmissionRequest([
            new SlotInput("d", "ə", null),
            new SlotInput("p", "i", null),
        ]);
        for (var i = 0; i < 14; i++)
        {
            var r = await client.PostAsJsonAsync("/api/puzzles/2/glyphs", validReq);
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        }

        var reload = await client.GetFromJsonAsync<TodayPuzzleResponse>("/api/puzzles/2", JsonOpts);
        Assert.NotNull(reload?.Session);
        Assert.Equal(14, reload!.Session!.GlyphChecks);
        Assert.Equal(PostgresGameRepo.MaxSnapshotGlyphHistory, reload.Session.GlyphHistory.Count);
    }

    [Fact]
    public async Task GiveUpRecordsEffortOnLeaderboardAndSavingNameCannotUnlockPerfectScore()
    {
        using var fx = new ApiTestFixture();
        using var client = fx.CreateCookieClient();

        // Player tries 3 guesses over 20 seconds, then gives up -> 250 m effort floor
        await client.PostAsJsonAsync("/api/puzzles/2/answer", new AnswerRequest("wrong one"));
        fx.Clock.Advance(TimeSpan.FromSeconds(20));
        await client.PostAsJsonAsync("/api/puzzles/2/answer", new AnswerRequest("wrong two"));
        await client.PostAsJsonAsync("/api/puzzles/2/answer", new AnswerRequest("wrong three"));

        var giveUpRes = await client.PostAsync("/api/puzzles/2/give-up", null);
        Assert.Equal(HttpStatusCode.OK, giveUpRes.StatusCode);
        var giveUpBody = await giveUpRes.Content.ReadFromJsonAsync<GiveUpResponse>(JsonOpts);
        Assert.Equal(250, giveUpBody!.Altitude);

        // Saving climber name keeps the same player & recorded gave-up score
        var nameRes = await client.PutAsJsonAsync("/api/player/name", new DisplayNameRequest("ClimberJane"));
        Assert.Equal(HttpStatusCode.OK, nameRes.StatusCode);

        // Submitting the revealed correct answer after saving name MUST NOT summit or change altitude
        var replayRes = await client.PostAsJsonAsync("/api/puzzles/2/answer", new AnswerRequest("The shadow"));
        Assert.Equal(HttpStatusCode.OK, replayRes.StatusCode);
        var replayBody = await replayRes.Content.ReadFromJsonAsync<AnswerResponse>(JsonOpts);
        Assert.False(replayBody!.Solved);
        Assert.Equal(250, replayBody.Altitude);

        // Recorded on both per-ascent and overall leaderboards as ended (250 m)
        var board = await client.GetFromJsonAsync<LeaderboardResponse>("/api/puzzles/2/leaderboard", JsonOpts);
        var entry = Assert.Single(board!.Top);
        Assert.Equal("ClimberJane", entry.DisplayName);
        Assert.Equal(250, entry.Altitude);
        Assert.False(entry.Summited);

        var overall = await client.GetFromJsonAsync<OverallLeaderboardResponse>("/api/leaderboard/overall", JsonOpts);
        var ovEntry = Assert.Single(overall!.Top);
        Assert.Equal("ClimberJane", ovEntry.DisplayName);
        Assert.Equal(250, ovEntry.TotalElevation);
        Assert.Equal(0, ovEntry.Summits);
        Assert.Equal(1, ovEntry.AscentsPlayed);
    }

    [Fact]
    public async Task LocalAdminModeDisabledByDefaultAndWorksLocallyWhenEnabled()
    {
        // Default fixture: local admin mode is OFF
        using (var normalFx = new ApiTestFixture(localAdminMode: false))
        using (var client = normalFx.CreateCookieClient())
        {
            var health = await client.GetFromJsonAsync<HealthResponse>("/api/health", JsonOpts);
            Assert.False(health!.LocalAdmin);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/admin/puzzles/3")).StatusCode);
        }

        // Non-loopback remote IP MUST be rejected (fail-closed) even when LOCAL_ADMIN_MODE=true
        using (var remoteFx = new ApiTestFixture(localAdminMode: true, remoteIp: IPAddress.Parse("203.0.113.10")))
        using (var client = remoteFx.CreateCookieClient())
        {
            var health = await client.GetFromJsonAsync<HealthResponse>("/api/health", JsonOpts);
            Assert.False(health!.LocalAdmin);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/admin/puzzles/3")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/admin/puzzles/3/reset", null)).StatusCode);
        }

        // Null RemoteIpAddress MUST also fail closed
        using (var nullIpFx = new ApiTestFixture(localAdminMode: true, useNullRemoteIp: true))
        using (var client = nullIpFx.CreateCookieClient())
        {
            var health = await client.GetFromJsonAsync<HealthResponse>("/api/health", JsonOpts);
            Assert.False(health!.LocalAdmin);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/admin/puzzles/3")).StatusCode);
        }

        // Local admin fixture on loopback IP: unlocks future puzzle #3, preview, and reset
        using (var adminFx = new ApiTestFixture(localAdminMode: true))
        using (var client = adminFx.CreateCookieClient())
        {
            var health = await client.GetFromJsonAsync<HealthResponse>("/api/health", JsonOpts);
            Assert.True(health!.LocalAdmin);

            var list = await client.GetFromJsonAsync<List<PuzzleSummary>>("/api/puzzles", JsonOpts);
            Assert.Equal(3, list!.Count);

            var preview = await client.GetFromJsonAsync<AdminPuzzlePreview>("/api/admin/puzzles/3", JsonOpts);
            Assert.Equal("Get ready!", preview!.Answer);

            await client.PostAsJsonAsync("/api/puzzles/3/answer", new AnswerRequest("Get ready!"));
            var solved = await client.GetFromJsonAsync<TodayPuzzleResponse>("/api/puzzles/3", JsonOpts);
            Assert.True(solved!.Session!.Summited);

            var reset = await client.PostAsync("/api/admin/puzzles/3/reset", null);
            Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

            var cleared = await client.GetFromJsonAsync<TodayPuzzleResponse>("/api/puzzles/3", JsonOpts);
            Assert.False(cleared!.Session!.Summited);
            Assert.Equal(0, cleared.Session.Altitude);
        }
    }
}
