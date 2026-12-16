using System.Net;
using System.Threading.RateLimiting;
using GravirGlyph.Api.Db;
using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Players;
using GravirGlyph.Api.Puzzles;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.FileProviders;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var glyphPath = ResolvePath(
    builder.Configuration["GLYPH_SET_PATH"],
    "/app/glyphs/glyph-set.json",
    Path.Combine(builder.Environment.ContentRootPath, "..", "glyphs", "glyph-set.json")
);
var manifestPath = ResolvePath(
    builder.Configuration["PUZZLES_PATH"],
    "/srv/content/puzzles.json",
    Path.Combine(builder.Environment.ContentRootPath, "..", "content", "puzzles.json")
);
var migrationsDir = ResolveDir(
    builder.Configuration["MIGRATIONS_DIR"],
    "/app/migrations",
    Path.Combine(AppContext.BaseDirectory, "migrations"),
    Path.Combine(builder.Environment.ContentRootPath, "migrations")
);
var audioDir = ResolveDir(
    builder.Configuration["AUDIO_DIR"],
    "/srv/audio",
    Path.Combine(builder.Environment.ContentRootPath, "..", "content", "audio")
);

var connString = builder.Configuration.GetConnectionString("Db");
var glyphSet = GlyphSet.LoadFromFile(glyphPath);

// CLI subcommand: `dotnet GravirGlyph.Api.dll import <path|-> [--fix] [--skip-audio-check]`
// Runs before SessionKey validation so local/CLI imports never require web session secrets.
if (args.Length >= 1 && string.Equals(args[0], "import", StringComparison.OrdinalIgnoreCase))
{
    if (string.IsNullOrWhiteSpace(connString))
    {
        Console.Error.WriteLine("ConnectionStrings__Db must be set for `import`.");
        Environment.ExitCode = 1;
        return;
    }

    var target = args.Length >= 2 && !args[1].StartsWith("--") ? args[1] : "-";
    var allowFix = args.Contains("--fix", StringComparer.OrdinalIgnoreCase);
    var skipAudio = args.Contains("--skip-audio-check", StringComparer.OrdinalIgnoreCase);
    var json = target == "-"
        ? await Console.In.ReadToEndAsync()
        : await File.ReadAllTextAsync(target);

    await using var importDs = new NpgsqlDataSourceBuilder(connString).Build();
    await Migrator.ApplyAsync(importDs, migrationsDir);

    var manifest = PuzzleImporter.ParseManifest(json);
    var result = await PuzzleImporter.ImportAsync(
        importDs,
        manifest,
        glyphSet,
        DateTime.UtcNow,
        skipAudio ? null : audioDir,
        allowFix,
        requireAudioDir: !skipAudio);

    Console.WriteLine($"Imported: {result.ImportedCount}, Fixed: {result.FixedCount}");
    if (result.MissingUpcomingDates.Count > 0)
    {
        Console.Error.WriteLine(
            $"Warning: {result.MissingUpcomingDates.Count} upcoming day(s) in the next 14 have no puzzle: " +
            string.Join(", ", result.MissingUpcomingDates.Select(d => d.ToString("yyyy-MM-dd"))));
    }
    return;
}

var sessionKey = builder.Configuration["SessionKey"];
if (string.IsNullOrWhiteSpace(sessionKey))
{
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException("SessionKey is not set.");
    sessionKey = "dev-local-session-key-do-not-use-in-prod";
}

builder.Services.AddMemoryCache();
builder.Services.AddOpenApi();
builder.Services.AddSingleton(glyphSet);

if (!string.IsNullOrWhiteSpace(connString))
{
    var dataSource = new NpgsqlDataSourceBuilder(connString).Build();
    await Migrator.ApplyAsync(dataSource, migrationsDir);
    builder.Services.AddSingleton(dataSource);
    builder.Services.AddSingleton<IGameRepo, PostgresGameRepo>();

    // Seamless M1 -> M2 transition: if DB has no puzzles yet and a manifest exists on disk, bootstrap it once.
    await using var countCmd = dataSource.CreateCommand("SELECT COUNT(*)::int FROM puzzles;");
    var existingCount = (int)(await countCmd.ExecuteScalarAsync() ?? 0);
    if (existingCount == 0 && File.Exists(manifestPath))
    {
        var bootstrapJson = await File.ReadAllTextAsync(manifestPath);
        var manifest = PuzzleImporter.ParseManifest(bootstrapJson);
        if (!Directory.Exists(audioDir))
            Console.Error.WriteLine($"Warning: audio directory '{audioDir}' missing during startup bootstrap; skipping clip existence check.");
        await PuzzleImporter.ImportAsync(
            dataSource,
            manifest,
            glyphSet,
            DateTime.UtcNow,
            Directory.Exists(audioDir) ? audioDir : null);
    }
}
else
{
    var puzzleStore = new PuzzleStore(manifestPath, glyphSet);
    builder.Services.AddSingleton<IGameRepo>(new InMemoryGameRepo(puzzleStore));
}

// Trust Caddy on private Docker bridge networks so per-IP rate limits see real client IPs.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 2;
    o.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("10.0.0.0"), 8));
    o.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("172.16.0.0"), 12));
    o.KnownIPNetworks.Add(new System.Net.IPNetwork(IPAddress.Parse("192.168.0.0"), 16));
});

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientIp(ctx),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    o.AddPolicy("restore", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientIp(ctx),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    o.AddPolicy("player-write", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientIp(ctx),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 15,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    o.AddPolicy("answer", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientIp(ctx),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseRateLimiter();

if (app.Environment.IsDevelopment() ||
    string.Equals(builder.Configuration["ENABLE_OPENAPI"], "true", StringComparison.OrdinalIgnoreCase))
{
    app.MapOpenApi();
}

// Local dev convenience: serve audio clips directly when Caddy isn't in front.
if (app.Environment.IsDevelopment() && Directory.Exists(audioDir))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(audioDir),
        RequestPath = "/audio"
    });
}

static DateOnly ResolveDay(string? date) => DateWindow.ResolveClientDate(date, DateTime.UtcNow);
static DateOnly ResolveRevealCutoff(string? date) => DateWindow.ResolveRevealCutoff(date, DateTime.UtcNow);
static string ClientIp(HttpContext ctx) => PlayerAuth.RateLimitPartitionKey(ctx.Connection.RemoteIpAddress);

// Strict by default: future puzzles are hidden unless explicitly opted in (e.g. local dev).
var allowFuturePuzzles = string.Equals(
    builder.Configuration["ALLOW_FUTURE_PUZZLES"],
    "true",
    StringComparison.OrdinalIgnoreCase);

bool IsSecureCookie(HttpContext ctx) => !app.Environment.IsDevelopment() || ctx.Request.IsHttps;

Guid? TryGetPlayerId(HttpContext ctx)
{
    var raw = ctx.Request.Cookies[PlayerAuth.CookieName];
    return PlayerAuth.TryVerifyCookieValue(raw, sessionKey, out var id) ? id : null;
}

void SetPlayerCookie(HttpContext ctx, Guid playerId)
{
    ctx.Response.Cookies.Append(PlayerAuth.CookieName, PlayerAuth.SignCookieValue(playerId, sessionKey), new CookieOptions
    {
        HttpOnly = true,
        Secure = IsSecureCookie(ctx),
        SameSite = SameSiteMode.Lax,
        Path = "/",
        MaxAge = TimeSpan.FromDays(365),
        IsEssential = true
    });
}

async Task<PlayerProfile> EnsurePlayerCookieAsync(HttpContext ctx, IGameRepo gameRepo)
{
    var existing = TryGetPlayerId(ctx);
    var profile = await gameRepo.EnsurePlayerAsync(existing);
    SetPlayerCookie(ctx, profile.Id);
    return profile;
}

static TodayPuzzleResponse ToPuzzleResponse(PuzzleRecord puzzle, SessionSnapshot? session, DateOnly? overrideDate = null) =>
    new(
        puzzle.Number,
        (overrideDate ?? puzzle.PublishDate).ToString("yyyy-MM-dd"),
        $"/audio/{puzzle.ClipId}.m4a",
        puzzle.Slots.Count,
        puzzle.Slots.Select(s => s.Rhythm).ToList(),
        puzzle.Slots.Select(s => s.Contour).ToList(),
        MaxGlyphSubmissions: 6,
        session
    );

// --- Health & Glyph Set ---

app.MapGet("/api/health", async (IGameRepo gameRepo) =>
    TypedResults.Ok(new HealthResponse("ok", await gameRepo.GetPuzzleCountAsync(), gameRepo.StorageKind)))
    .WithName("GetHealth");

app.MapGet("/api/glyphs/set", (GlyphSet set) =>
    TypedResults.Ok(set.Data))
    .WithName("GetGlyphSet");

// --- Player Identity ---

app.MapPost("/api/player", async (HttpContext ctx, IGameRepo gameRepo) =>
{
    var profile = await EnsurePlayerCookieAsync(ctx, gameRepo);
    return TypedResults.Ok(profile);
}).RequireRateLimiting("player-write").WithName("EnsurePlayer");

app.MapPost("/api/player/recovery", async (HttpContext ctx, IGameRepo gameRepo) =>
{
    var profile = await EnsurePlayerCookieAsync(ctx, gameRepo);
    var code = await gameRepo.IssueRecoveryCodeAsync(profile.Id);
    return TypedResults.Ok(new RecoveryCodeResponse(code));
}).RequireRateLimiting("player-write").WithName("IssueRecoveryCode");

app.MapPost("/api/player/restore", async Task<Results<Ok<PlayerProfile>, ProblemHttpResult>> (
    RestoreRequest req,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    if (string.IsNullOrWhiteSpace(req.Code))
        return TypedResults.Problem("Recovery code is required.", statusCode: StatusCodes.Status400BadRequest);

    var restoredId = await gameRepo.RestorePlayerByRecoveryCodeAsync(req.Code);
    if (restoredId is null)
        return TypedResults.Problem("Invalid recovery code.", statusCode: StatusCodes.Status404NotFound);

    var profile = await gameRepo.EnsurePlayerAsync(restoredId.Value);
    SetPlayerCookie(ctx, profile.Id);
    return TypedResults.Ok(profile);
}).RequireRateLimiting("restore").WithName("RestorePlayer");

app.MapPut("/api/player/name", async Task<Results<Ok<PlayerProfile>, ProblemHttpResult>> (
    DisplayNameRequest req,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var profile = await EnsurePlayerCookieAsync(ctx, gameRepo);
    var result = await gameRepo.SetDisplayNameAsync(profile.Id, req.DisplayName ?? string.Empty);
    if (result.Status != DisplayNameStatus.Ok)
    {
        var code = result.Status == DisplayNameStatus.Taken
            ? StatusCodes.Status409Conflict
            : StatusCodes.Status400BadRequest;
        return TypedResults.Problem(result.Error ?? "Invalid display name.", statusCode: code);
    }

    var updated = await gameRepo.EnsurePlayerAsync(profile.Id);
    return TypedResults.Ok(updated);
}).RequireRateLimiting("player-write").WithName("SetDisplayName");

// --- Puzzles & Gameplay ---

app.MapGet("/api/puzzles", async (string? date, IGameRepo gameRepo) =>
    TypedResults.Ok(await gameRepo.ListAvailablePuzzlesAsync(ResolveDay(date), allowFuturePuzzles)))
    .WithName("ListPuzzles");

app.MapGet("/api/puzzle/today", async Task<Results<Ok<TodayPuzzleResponse>, ProblemHttpResult>> (
    string? date,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var today = ResolveDay(date);
    var puzzle = await gameRepo.GetPuzzleForDateAsync(today);
    if (puzzle is null)
        return TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable);

    var playerId = TryGetPlayerId(ctx);
    var session = playerId is { } pid ? await gameRepo.GetSessionSnapshotAsync(pid, puzzle) : null;
    return TypedResults.Ok(ToPuzzleResponse(puzzle, session, today));
}).WithName("GetTodayPuzzle");

app.MapGet("/api/puzzles/{number:int}", async Task<Results<Ok<TodayPuzzleResponse>, NotFound>> (
    int number,
    string? date,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var puzzle = await gameRepo.GetPuzzleByNumberAsync(number, ResolveDay(date), allowFuturePuzzles);
    if (puzzle is null) return TypedResults.NotFound();

    var playerId = TryGetPlayerId(ctx);
    var session = playerId is { } pid ? await gameRepo.GetSessionSnapshotAsync(pid, puzzle) : null;
    return TypedResults.Ok(ToPuzzleResponse(puzzle, session));
}).WithName("GetPuzzleByNumber");

app.MapPost("/api/listen", async Task<Results<NoContent, ProblemHttpResult>> (
    string? date,
    int? number,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var day = ResolveDay(date);
    var puzzle = number is { } n
        ? await gameRepo.GetPuzzleByNumberAsync(n, day, allowFuturePuzzles)
        : await gameRepo.GetPuzzleForDateAsync(day);
    if (puzzle is null)
        return TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable);

    var player = await EnsurePlayerCookieAsync(ctx, gameRepo);
    await gameRepo.RecordListenAsync(player.Id, puzzle);
    return TypedResults.NoContent();
}).WithName("RecordListen");

app.MapPost("/api/puzzles/{number:int}/glyphs", async Task<Results<Ok<GlyphSubmissionResponse>, BadRequest<string>, NotFound>> (
    int number,
    string? date,
    GlyphSubmissionRequest req,
    HttpContext ctx,
    IGameRepo gameRepo,
    GlyphSet set) =>
{
    var puzzle = await gameRepo.GetPuzzleByNumberAsync(number, ResolveDay(date), allowFuturePuzzles);
    if (puzzle is null) return TypedResults.NotFound();
    if (req.Slots is null || req.Slots.Count != puzzle.Slots.Count)
        return TypedResults.BadRequest($"Expected {puzzle.Slots.Count} slots.");

    var player = await EnsurePlayerCookieAsync(ctx, gameRepo);
    return TypedResults.Ok(await gameRepo.SubmitGlyphsAsync(player.Id, puzzle, req.Slots, set));
}).WithName("SubmitGlyphsByNumber");

app.MapPost("/api/glyphs", async Task<Results<Ok<GlyphSubmissionResponse>, BadRequest<string>, ProblemHttpResult>> (
    string? date,
    GlyphSubmissionRequest req,
    HttpContext ctx,
    IGameRepo gameRepo,
    GlyphSet set) =>
{
    var puzzle = await gameRepo.GetPuzzleForDateAsync(ResolveDay(date));
    if (puzzle is null)
        return TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable);
    if (req.Slots is null || req.Slots.Count != puzzle.Slots.Count)
        return TypedResults.BadRequest($"Expected {puzzle.Slots.Count} slots.");

    var player = await EnsurePlayerCookieAsync(ctx, gameRepo);
    return TypedResults.Ok(await gameRepo.SubmitGlyphsAsync(player.Id, puzzle, req.Slots, set));
}).WithName("SubmitGlyphs");

app.MapPost("/api/puzzles/{number:int}/answer", async Task<Results<Ok<AnswerResponse>, BadRequest<string>, NotFound>> (
    int number,
    string? date,
    AnswerRequest req,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var puzzle = await gameRepo.GetPuzzleByNumberAsync(number, ResolveDay(date), allowFuturePuzzles);
    if (puzzle is null) return TypedResults.NotFound();
    if (string.IsNullOrWhiteSpace(req.Text) || req.Text.Length > 120)
        return TypedResults.BadRequest("Answer must be 1-120 characters.");

    var player = await EnsurePlayerCookieAsync(ctx, gameRepo);
    return TypedResults.Ok(await gameRepo.SubmitAnswerAsync(player.Id, puzzle, req.Text));
}).RequireRateLimiting("answer").WithName("SubmitAnswerByNumber");

app.MapPost("/api/answer", async Task<Results<Ok<AnswerResponse>, BadRequest<string>, ProblemHttpResult>> (
    string? date,
    AnswerRequest req,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var puzzle = await gameRepo.GetPuzzleForDateAsync(ResolveDay(date));
    if (puzzle is null)
        return TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable);
    if (string.IsNullOrWhiteSpace(req.Text) || req.Text.Length > 120)
        return TypedResults.BadRequest("Answer must be 1-120 characters.");

    var player = await EnsurePlayerCookieAsync(ctx, gameRepo);
    return TypedResults.Ok(await gameRepo.SubmitAnswerAsync(player.Id, puzzle, req.Text));
}).RequireRateLimiting("answer").WithName("SubmitAnswer");

app.MapPost("/api/puzzles/{number:int}/give-up", async Task<Results<Ok<GiveUpResponse>, ProblemHttpResult>> (
    int number,
    string? date,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var puzzle = await gameRepo.GetPuzzleByNumberAsync(number, ResolveDay(date), allowFuturePuzzles);
    if (puzzle is null)
        return TypedResults.Problem("Puzzle not found.", statusCode: StatusCodes.Status404NotFound);

    var playerId = TryGetPlayerId(ctx);
    if (playerId is null)
        return TypedResults.Problem("Make at least one guess or sound check before giving up.", statusCode: StatusCodes.Status400BadRequest);

    var attempt = await gameRepo.GiveUpAsync(playerId.Value, puzzle);
    if (!attempt.Allowed || attempt.Response is null)
        return TypedResults.Problem(attempt.Error ?? "Cannot give up yet.", statusCode: StatusCodes.Status400BadRequest);

    return TypedResults.Ok(attempt.Response);
}).WithName("GiveUpByNumber");

app.MapPost("/api/give-up", async Task<Results<Ok<GiveUpResponse>, ProblemHttpResult>> (
    string? date,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var puzzle = await gameRepo.GetPuzzleForDateAsync(ResolveDay(date));
    if (puzzle is null)
        return TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable);

    var playerId = TryGetPlayerId(ctx);
    if (playerId is null)
        return TypedResults.Problem("Make at least one guess or sound check before giving up.", statusCode: StatusCodes.Status400BadRequest);

    var attempt = await gameRepo.GiveUpAsync(playerId.Value, puzzle);
    if (!attempt.Allowed || attempt.Response is null)
        return TypedResults.Problem(attempt.Error ?? "Cannot give up yet.", statusCode: StatusCodes.Status400BadRequest);

    return TypedResults.Ok(attempt.Response);
}).WithName("GiveUp");

// --- Leaderboard, Logbook & Archive ---

app.MapGet("/api/leaderboard/today", async Task<Results<Ok<LeaderboardResponse>, ProblemHttpResult>> (
    string? date,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var puzzle = await gameRepo.GetPuzzleForDateAsync(ResolveDay(date));
    if (puzzle is null)
        return TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable);

    return TypedResults.Ok(await gameRepo.GetLeaderboardAsync(puzzle.Number, TryGetPlayerId(ctx)));
}).WithName("GetTodayLeaderboard");

app.MapGet("/api/puzzles/{number:int}/leaderboard", async Task<Results<Ok<LeaderboardResponse>, NotFound>> (
    int number,
    string? date,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var puzzle = await gameRepo.GetPuzzleByNumberAsync(number, ResolveDay(date), allowFuturePuzzles);
    if (puzzle is null) return TypedResults.NotFound();

    return TypedResults.Ok(await gameRepo.GetLeaderboardAsync(puzzle.Number, TryGetPlayerId(ctx)));
}).WithName("GetLeaderboardByNumber");

// Read endpoints never mint new player rows: cookieless visitors receive an empty anonymous summary.
app.MapGet("/api/me", async (string? date, HttpContext ctx, IGameRepo gameRepo) =>
{
    var playerId = TryGetPlayerId(ctx);
    if (playerId is null || await gameRepo.FindPlayerAsync(playerId.Value) is null)
        return TypedResults.Ok(new MeProfileResponse("Anonymous climber", false, 0, 0, 0, 0));

    return TypedResults.Ok(await gameRepo.GetMeProfileAsync(playerId.Value, ResolveDay(date)));
}).WithName("GetMe");

app.MapGet("/api/me/history", async (string? date, int? before, int? limit, HttpContext ctx, IGameRepo gameRepo) =>
{
    var playerId = TryGetPlayerId(ctx);
    if (playerId is null || await gameRepo.FindPlayerAsync(playerId.Value) is null)
        return TypedResults.Ok(new HistoryResponse([], null));

    // Reveal cutoff never exceeds server UTC today so +14h client dates cannot unlock today's answer.
    return TypedResults.Ok(await gameRepo.GetHistoryAsync(playerId.Value, ResolveRevealCutoff(date), before, limit ?? 30));
}).WithName("GetMyHistory");

app.MapGet("/api/archive/{number:int}", async Task<Results<Ok<ArchiveRevealResponse>, NotFound>> (
    int number,
    string? date,
    HttpContext ctx,
    IGameRepo gameRepo) =>
{
    var reveal = await gameRepo.GetArchiveRevealAsync(number, ResolveRevealCutoff(date), TryGetPlayerId(ctx));
    return reveal is null ? TypedResults.NotFound() : TypedResults.Ok(reveal);
}).WithName("GetArchiveReveal");

app.Run();

static string ResolvePath(string? configured, params string[] candidates)
{
    if (!string.IsNullOrWhiteSpace(configured)) return configured;
    foreach (var path in candidates)
    {
        var full = Path.GetFullPath(path);
        if (File.Exists(full)) return full;
    }
    return Path.GetFullPath(candidates[0]);
}

static string ResolveDir(string? configured, params string[] candidates)
{
    if (!string.IsNullOrWhiteSpace(configured)) return configured;
    foreach (var dir in candidates)
    {
        var full = Path.GetFullPath(dir);
        if (Directory.Exists(full)) return full;
    }
    return Path.GetFullPath(candidates[0]);
}
