using System.Net;
using System.Threading.RateLimiting;
using GravirGlyph.Api.Db;
using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Players;
using GravirGlyph.Api.Puzzles;
using GravirGlyph.Api.Scoring;
using Microsoft.AspNetCore.Http.HttpResults;

namespace GravirGlyph.Api.Endpoints;

public sealed record ApiRuntimeOptions(string SessionKey, bool AllowFuturePuzzles, bool IsDevelopment, bool LocalAdminMode = false);

/// <summary>
/// Rate-limits minting brand-new anonymous player rows per IP /64 so cookieless clients
/// cannot flood the players/sessions tables via gameplay endpoints, without affecting returning players.
/// </summary>
public sealed class PlayerMintLimiter(int permitLimitPerMinute) : IDisposable
{
    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(key =>
        RateLimitPartition.GetFixedWindowLimiter(
            key,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimitPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    public bool TryAcquire(HttpContext ctx)
    {
        var key = PlayerAuth.RateLimitPartitionKey(ctx.Connection.RemoteIpAddress);
        using var lease = _limiter.AttemptAcquire(key);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}

public static class CookieAuth
{
    public static Guid? TryGetPlayerId(HttpContext ctx, ApiRuntimeOptions opts)
    {
        var raw = ctx.Request.Cookies[PlayerAuth.CookieName];
        return PlayerAuth.TryVerifyCookieValue(raw, opts.SessionKey, out var id) ? id : null;
    }

    public static void SetPlayerCookie(HttpContext ctx, Guid playerId, ApiRuntimeOptions opts)
    {
        ctx.Response.Cookies.Append(
            PlayerAuth.CookieName,
            PlayerAuth.SignCookieValue(playerId, opts.SessionKey),
            new CookieOptions
            {
                HttpOnly = true,
                Secure = !opts.IsDevelopment || ctx.Request.IsHttps,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                MaxAge = TimeSpan.FromDays(365),
                IsEssential = true
            });
    }

    public static async Task<(PlayerProfile? Profile, bool RateLimited)> TryEnsurePlayerCookieAsync(
        HttpContext ctx,
        IGameRepo repo,
        ApiRuntimeOptions opts,
        PlayerMintLimiter mintLimiter)
    {
        var existing = TryGetPlayerId(ctx, opts);
        if (existing is { } id)
        {
            var found = await repo.FindPlayerAsync(id);
            if (found is not null)
            {
                SetPlayerCookie(ctx, found.Id, opts);
                return (found, false);
            }
        }

        if (!mintLimiter.TryAcquire(ctx))
            return (null, true);

        var profile = await repo.EnsurePlayerAsync(null);
        SetPlayerCookie(ctx, profile.Id, opts);
        return (profile, false);
    }
}

public static class ApiEndpointExtensions
{
    private static DateOnly ResolveDay(string? date, TimeProvider clock) =>
        DateWindow.ResolveClientDate(date, clock.GetUtcNow().UtcDateTime);
    private static DateOnly ResolveRevealCutoff(string? date, TimeProvider clock) =>
        DateWindow.ResolveRevealCutoff(date, clock.GetUtcNow().UtcDateTime);

    private static TodayPuzzleResponse ToPuzzleResponse(PuzzleRecord puzzle, SessionSnapshot? session, DateOnly? overrideDate = null) =>
        new(
            puzzle.Number,
            (overrideDate ?? puzzle.PublishDate).ToString("yyyy-MM-dd"),
            $"/audio/{puzzle.ClipId}.m4a",
            puzzle.Slots.Count,
            AltitudeCalculator.MaxAltitudeForSlots(puzzle.Slots.Count),
            puzzle.Slots.Select(s => s.Rhythm).ToList(),
            puzzle.Slots.Select(s => s.Contour).ToList(),
            session
        );

    private static Task<PuzzleRecord?> ResolvePuzzleAsync(IGameRepo repo, int? number, string? date, ApiRuntimeOptions opts, TimeProvider clock) =>
        number is { } n
            ? repo.GetPuzzleByNumberAsync(n, ResolveDay(date, clock), opts.AllowFuturePuzzles)
            : repo.GetPuzzleForDateAsync(ResolveDay(date, clock));

    public static WebApplication MapGravirGlyphEndpoints(this WebApplication app)
    {
        app.MapHealthAndGlyphEndpoints();
        app.MapPlayerEndpoints();
        app.MapPuzzleEndpoints();
        app.MapLogbookEndpoints();
        app.MapLocalAdminEndpoints();
        return app;
    }

    private static bool IsLoopbackRequest(HttpContext ctx)
    {
        var ip = ctx.Connection.RemoteIpAddress;
        // WebApplicationFactory TestServer leaves RemoteIpAddress null in-process.
        return ip is null || IPAddress.IsLoopback(ip);
    }

    private static void MapHealthAndGlyphEndpoints(this WebApplication app)
    {
        app.MapGet("/api/health", async (HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts) =>
            TypedResults.Ok(new HealthResponse(
                "ok",
                await repo.GetPuzzleCountAsync(),
                repo.StorageKind,
                opts.IsDevelopment && opts.LocalAdminMode && IsLoopbackRequest(ctx))))
            .WithName("GetHealth");

        app.MapGet("/api/glyphs/set", (GlyphSet set) =>
            TypedResults.Ok(set.Data))
            .WithName("GetGlyphSet");
    }

    private static void MapPlayerEndpoints(this WebApplication app)
    {
        app.MapPost("/api/player/recovery", async Task<Results<Ok<RecoveryCodeResponse>, ProblemHttpResult>> (
            HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, PlayerMintLimiter mintLimiter) =>
        {
            var (profile, limited) = await CookieAuth.TryEnsurePlayerCookieAsync(ctx, repo, opts, mintLimiter);
            if (limited || profile is null)
                return TypedResults.Problem("Too many new sessions — please wait a minute.", statusCode: StatusCodes.Status429TooManyRequests);
            return TypedResults.Ok(new RecoveryCodeResponse(await repo.IssueRecoveryCodeAsync(profile.Id)));
        }).RequireRateLimiting("player-write").WithName("IssueRecoveryCode");

        app.MapPost("/api/player/restore", async Task<Results<Ok<PlayerProfile>, ProblemHttpResult>> (
            RestoreRequest req, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts) =>
        {
            if (string.IsNullOrWhiteSpace(req.Code))
                return TypedResults.Problem("Recovery code is required.", statusCode: StatusCodes.Status400BadRequest);

            var restoredId = await repo.RestorePlayerByRecoveryCodeAsync(req.Code);
            if (restoredId is null)
                return TypedResults.Problem("Invalid recovery code.", statusCode: StatusCodes.Status404NotFound);

            var profile = await repo.EnsurePlayerAsync(restoredId.Value);
            CookieAuth.SetPlayerCookie(ctx, profile.Id, opts);
            return TypedResults.Ok(profile);
        }).RequireRateLimiting("restore").WithName("RestorePlayer");

        app.MapPut("/api/player/name", async Task<Results<Ok<PlayerProfile>, ProblemHttpResult>> (
            DisplayNameRequest req, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, PlayerMintLimiter mintLimiter) =>
        {
            var (profile, limited) = await CookieAuth.TryEnsurePlayerCookieAsync(ctx, repo, opts, mintLimiter);
            if (limited || profile is null)
                return TypedResults.Problem("Too many new sessions — please wait a minute.", statusCode: StatusCodes.Status429TooManyRequests);

            var result = await repo.SetDisplayNameAsync(profile.Id, req.DisplayName ?? string.Empty);
            if (result.Status != DisplayNameStatus.Ok)
            {
                var status = result.Status == DisplayNameStatus.Taken
                    ? StatusCodes.Status409Conflict
                    : StatusCodes.Status400BadRequest;
                return TypedResults.Problem(result.Error ?? "Invalid display name.", statusCode: status);
            }

            return TypedResults.Ok(await repo.EnsurePlayerAsync(profile.Id));
        }).RequireRateLimiting("player-write").WithName("SetDisplayName");
    }

    private static void MapPuzzleEndpoints(this WebApplication app)
    {
        app.MapGet("/api/puzzles", async (string? date, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
            TypedResults.Ok(await repo.ListAvailablePuzzlesAsync(ResolveDay(date, clock), opts.AllowFuturePuzzles)))
            .WithName("ListPuzzles");

        async Task<Results<Ok<TodayPuzzleResponse>, ProblemHttpResult>> HandleGetPuzzle(
            int? number, string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock)
        {
            var day = ResolveDay(date, clock);
            var puzzle = await ResolvePuzzleAsync(repo, number, date, opts, clock);
            if (puzzle is null)
            {
                return number is null
                    ? TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable)
                    : TypedResults.Problem("Puzzle not found.", statusCode: StatusCodes.Status404NotFound);
            }

            var playerId = CookieAuth.TryGetPlayerId(ctx, opts);
            var session = playerId is { } pid ? await repo.GetSessionSnapshotAsync(pid, puzzle) : null;
            return TypedResults.Ok(ToPuzzleResponse(puzzle, session, number is null ? day : null));
        }

        async Task<Results<Ok<GlyphSubmissionResponse>, ProblemHttpResult>> HandleSubmitGlyphs(
            int? number, string? date, GlyphSubmissionRequest req, HttpContext ctx, IGameRepo repo, GlyphSet set, ApiRuntimeOptions opts, PlayerMintLimiter mintLimiter, TimeProvider clock)
        {
            var puzzle = await ResolvePuzzleAsync(repo, number, date, opts, clock);
            if (puzzle is null)
            {
                return number is null
                    ? TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable)
                    : TypedResults.Problem("Puzzle not found.", statusCode: StatusCodes.Status404NotFound);
            }

            if (req.Slots is null || req.Slots.Count != puzzle.Slots.Count)
                return TypedResults.Problem($"Expected {puzzle.Slots.Count} slots.", statusCode: StatusCodes.Status400BadRequest);

            if (!req.Slots.Any(s => s.Onset is not null || s.Nucleus is not null || s.Coda is not null))
                return TypedResults.Problem("Select at least one sound before checking.", statusCode: StatusCodes.Status400BadRequest);

            var (player, limited) = await CookieAuth.TryEnsurePlayerCookieAsync(ctx, repo, opts, mintLimiter);
            if (limited || player is null)
                return TypedResults.Problem("Too many new sessions — please wait a minute.", statusCode: StatusCodes.Status429TooManyRequests);

            return TypedResults.Ok(await repo.SubmitGlyphsAsync(player.Id, puzzle, req.Slots, set));
        }

        async Task<Results<Ok<AnswerResponse>, ProblemHttpResult>> HandleSubmitAnswer(
            int? number, string? date, AnswerRequest req, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, PlayerMintLimiter mintLimiter, TimeProvider clock)
        {
            var puzzle = await ResolvePuzzleAsync(repo, number, date, opts, clock);
            if (puzzle is null)
            {
                return number is null
                    ? TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable)
                    : TypedResults.Problem("Puzzle not found.", statusCode: StatusCodes.Status404NotFound);
            }

            if (string.IsNullOrWhiteSpace(req.Text) || req.Text.Length > 120)
                return TypedResults.Problem("Answer must be 1-120 characters.", statusCode: StatusCodes.Status400BadRequest);

            var (player, limited) = await CookieAuth.TryEnsurePlayerCookieAsync(ctx, repo, opts, mintLimiter);
            if (limited || player is null)
                return TypedResults.Problem("Too many new sessions — please wait a minute.", statusCode: StatusCodes.Status429TooManyRequests);

            return TypedResults.Ok(await repo.SubmitAnswerAsync(player.Id, puzzle, req.Text));
        }

        async Task<Results<Ok<GiveUpResponse>, ProblemHttpResult>> HandleGiveUp(
            int? number, string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock)
        {
            var puzzle = await ResolvePuzzleAsync(repo, number, date, opts, clock);
            if (puzzle is null)
            {
                return number is null
                    ? TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable)
                    : TypedResults.Problem("Puzzle not found.", statusCode: StatusCodes.Status404NotFound);
            }

            var playerId = CookieAuth.TryGetPlayerId(ctx, opts);
            if (playerId is null)
                return TypedResults.Problem("Make at least one guess or sound check before giving up.", statusCode: StatusCodes.Status400BadRequest);

            var attempt = await repo.GiveUpAsync(playerId.Value, puzzle);
            if (!attempt.Allowed || attempt.Response is null)
                return TypedResults.Problem(attempt.Error ?? "Cannot give up yet.", statusCode: StatusCodes.Status400BadRequest);

            return TypedResults.Ok(attempt.Response);
        }

        app.MapGet("/api/puzzle/today", (string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
            HandleGetPuzzle(null, date, ctx, repo, opts, clock)).WithName("GetTodayPuzzle");

        app.MapGet("/api/puzzles/{number:int}", (int number, string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
            HandleGetPuzzle(number, date, ctx, repo, opts, clock)).WithName("GetPuzzleByNumber");

        app.MapPost("/api/listen", async Task<Results<NoContent, ProblemHttpResult>> (
            string? date, int? number, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, PlayerMintLimiter mintLimiter, TimeProvider clock) =>
        {
            var puzzle = await ResolvePuzzleAsync(repo, number, date, opts, clock);
            if (puzzle is null)
                return TypedResults.Problem("Puzzle not found.", statusCode: StatusCodes.Status404NotFound);

            var (player, limited) = await CookieAuth.TryEnsurePlayerCookieAsync(ctx, repo, opts, mintLimiter);
            if (limited || player is null)
                return TypedResults.Problem("Too many new sessions — please wait a minute.", statusCode: StatusCodes.Status429TooManyRequests);

            await repo.RecordListenAsync(player.Id, puzzle);
            return TypedResults.NoContent();
        }).WithName("RecordListen");

        app.MapPost("/api/glyphs", (string? date, GlyphSubmissionRequest req, HttpContext ctx, IGameRepo repo, GlyphSet set, ApiRuntimeOptions opts, PlayerMintLimiter mintLimiter, TimeProvider clock) =>
            HandleSubmitGlyphs(null, date, req, ctx, repo, set, opts, mintLimiter, clock)).WithName("SubmitGlyphs");

        app.MapPost("/api/puzzles/{number:int}/glyphs", (int number, string? date, GlyphSubmissionRequest req, HttpContext ctx, IGameRepo repo, GlyphSet set, ApiRuntimeOptions opts, PlayerMintLimiter mintLimiter, TimeProvider clock) =>
            HandleSubmitGlyphs(number, date, req, ctx, repo, set, opts, mintLimiter, clock)).WithName("SubmitGlyphsByNumber");

        app.MapPost("/api/answer", (string? date, AnswerRequest req, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, PlayerMintLimiter mintLimiter, TimeProvider clock) =>
            HandleSubmitAnswer(null, date, req, ctx, repo, opts, mintLimiter, clock)).RequireRateLimiting("answer").WithName("SubmitAnswer");

        app.MapPost("/api/puzzles/{number:int}/answer", (int number, string? date, AnswerRequest req, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, PlayerMintLimiter mintLimiter, TimeProvider clock) =>
            HandleSubmitAnswer(number, date, req, ctx, repo, opts, mintLimiter, clock)).RequireRateLimiting("answer").WithName("SubmitAnswerByNumber");

        app.MapPost("/api/give-up", (string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
            HandleGiveUp(null, date, ctx, repo, opts, clock)).WithName("GiveUp");

        app.MapPost("/api/puzzles/{number:int}/give-up", (int number, string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
            HandleGiveUp(number, date, ctx, repo, opts, clock)).WithName("GiveUpByNumber");
    }

    private static void MapLogbookEndpoints(this WebApplication app)
    {
        async Task<Results<Ok<LeaderboardResponse>, ProblemHttpResult>> HandleLeaderboard(
            int? number, string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock)
        {
            var puzzle = await ResolvePuzzleAsync(repo, number, date, opts, clock);
            if (puzzle is null)
            {
                return number is null
                    ? TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable)
                    : TypedResults.Problem("Puzzle not found.", statusCode: StatusCodes.Status404NotFound);
            }

            return TypedResults.Ok(await repo.GetLeaderboardAsync(puzzle.Number, CookieAuth.TryGetPlayerId(ctx, opts)));
        }

        app.MapGet("/api/leaderboard/today", (string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
            HandleLeaderboard(null, date, ctx, repo, opts, clock)).WithName("GetTodayLeaderboard");

        app.MapGet("/api/leaderboard/overall", async (HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts) =>
            TypedResults.Ok(await repo.GetOverallLeaderboardAsync(CookieAuth.TryGetPlayerId(ctx, opts))))
            .WithName("GetOverallLeaderboard");

        app.MapGet("/api/puzzles/{number:int}/leaderboard", (int number, string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
            HandleLeaderboard(number, date, ctx, repo, opts, clock)).WithName("GetLeaderboardByNumber");

        // Read endpoints never mint new player rows.
        app.MapGet("/api/me", async (string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
        {
            var playerId = CookieAuth.TryGetPlayerId(ctx, opts);
            if (playerId is null || await repo.FindPlayerAsync(playerId.Value) is null)
                return TypedResults.Ok(new MeProfileResponse("Anonymous climber", false, 0, 0, 0, 0));

            return TypedResults.Ok(await repo.GetMeProfileAsync(playerId.Value, ResolveDay(date, clock)));
        }).WithName("GetMe");

        app.MapGet("/api/me/history", async (string? date, int? before, int? limit, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
        {
            var playerId = CookieAuth.TryGetPlayerId(ctx, opts);
            if (playerId is null || await repo.FindPlayerAsync(playerId.Value) is null)
                return TypedResults.Ok(new HistoryResponse([], null));

            return TypedResults.Ok(await repo.GetHistoryAsync(playerId.Value, ResolveRevealCutoff(date, clock), before, limit ?? 30));
        }).WithName("GetMyHistory");

        app.MapGet("/api/archive/{number:int}", async Task<Results<Ok<ArchiveRevealResponse>, NotFound>> (
            int number, string? date, HttpContext ctx, IGameRepo repo, ApiRuntimeOptions opts, TimeProvider clock) =>
        {
            var reveal = await repo.GetArchiveRevealAsync(number, ResolveRevealCutoff(date, clock), CookieAuth.TryGetPlayerId(ctx, opts));
            return reveal is null ? TypedResults.NotFound() : TypedResults.Ok(reveal);
        }).WithName("GetArchiveReveal");
    }

    private static void MapLocalAdminEndpoints(this WebApplication app)
    {
        var opts = app.Services.GetRequiredService<ApiRuntimeOptions>();
        if (!opts.IsDevelopment || !opts.LocalAdminMode)
            return;

        app.MapGet("/api/admin/puzzles/{number:int}", async Task<Results<Ok<AdminPuzzlePreview>, NotFound>> (
            int number, HttpContext ctx, IGameRepo repo, TimeProvider clock) =>
        {
            if (!IsLoopbackRequest(ctx))
                return TypedResults.NotFound();

            var puzzle = await repo.GetPuzzleByNumberAsync(number, ResolveDay(null, clock), allowFuture: true);
            if (puzzle is null)
                return TypedResults.NotFound();

            return TypedResults.Ok(new AdminPuzzlePreview(
                puzzle.Number,
                puzzle.PublishDate.ToString("yyyy-MM-dd"),
                puzzle.Heard,
                puzzle.Answer,
                puzzle.Accepted,
                puzzle.Slots
            ));
        }).WithName("AdminPreviewPuzzle");

        app.MapPost("/api/admin/puzzles/{number:int}/reset", async Task<Results<NoContent, NotFound>> (
            int number, HttpContext ctx, IGameRepo repo) =>
        {
            if (!IsLoopbackRequest(ctx))
                return TypedResults.NotFound();

            var playerId = CookieAuth.TryGetPlayerId(ctx, opts);
            if (playerId is { } pid)
                await repo.ResetSessionAsync(pid, number);

            return TypedResults.NoContent();
        }).WithName("AdminResetSession");
    }
}
