using System.Net;
using System.Threading.RateLimiting;
using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Puzzles;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();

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

var glyphSet = GlyphSet.LoadFromFile(glyphPath);
var puzzleStore = new PuzzleStore(manifestPath, glyphSet);

builder.Services.AddSingleton(glyphSet);
builder.Services.AddSingleton(puzzleStore);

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
                PermitLimit = 60,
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
if (app.Environment.IsDevelopment())
{
    var localAudioDir = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "content", "audio"));
    if (Directory.Exists(localAudioDir))
    {
        app.UseStaticFiles(new StaticFileOptions
        {
            FileProvider = new PhysicalFileProvider(localAudioDir),
            RequestPath = "/audio"
        });
    }
}

static DateOnly ResolveDay(string? date) => DateWindow.ResolveClientDate(date, DateTime.UtcNow);
static string ClientIp(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

var allowFuturePuzzles = !string.Equals(
    builder.Configuration["STRICT_DAILY_ONLY"],
    "true",
    StringComparison.OrdinalIgnoreCase);

static TodayPuzzleResponse ToPuzzleResponse(PuzzleRecord puzzle, DateOnly? overrideDate = null) =>
    new(
        puzzle.Number,
        (overrideDate ?? puzzle.PublishDate).ToString("yyyy-MM-dd"),
        $"/audio/{puzzle.ClipId}.m4a",
        puzzle.Slots.Count,
        puzzle.Slots.Select(s => s.Rhythm).ToList(),
        puzzle.Slots.Select(s => s.Contour).ToList(),
        MaxGlyphSubmissions: 6
    );

static Results<Ok<GlyphSubmissionResponse>, BadRequest<string>> EvaluateGlyphsFor(
    PuzzleRecord puzzle,
    GlyphSubmissionRequest req,
    GlyphSet set)
{
    if (req.Slots is null || req.Slots.Count != puzzle.Slots.Count)
        return TypedResults.BadRequest($"Expected {puzzle.Slots.Count} slots.");

    var feedback = new List<SlotFeedback>(puzzle.Slots.Count);
    for (var i = 0; i < puzzle.Slots.Count; i++)
    {
        var target = puzzle.Slots[i];
        var guess = req.Slots[i];
        feedback.Add(set.EvaluateSlot(i, target.Onset, target.Nucleus, target.Coda, guess));
    }

    return TypedResults.Ok(new GlyphSubmissionResponse(feedback, feedback.All(f => f.Solved)));
}

static Results<Ok<AnswerResponse>, BadRequest<string>> EvaluateAnswerFor(
    PuzzleRecord puzzle,
    AnswerRequest req)
{
    if (string.IsNullOrWhiteSpace(req.Text) || req.Text.Length > 120)
        return TypedResults.BadRequest("Answer must be 1-120 characters.");

    var eval = AnswerMatcher.Evaluate(req.Text, puzzle.Answer, puzzle.Accepted);
    return TypedResults.Ok(new AnswerResponse(
        eval.Solved,
        eval.Words,
        eval.TargetWordCount,
        eval.Solved ? puzzle.Heard : null,
        eval.Solved ? puzzle.Answer : null
    ));
}

app.MapGet("/api/health", (PuzzleStore store) =>
    TypedResults.Ok(new HealthResponse("ok", store.Count)))
    .WithName("GetHealth");

app.MapGet("/api/glyphs/set", (GlyphSet set) =>
    TypedResults.Ok(set.Data))
    .WithName("GetGlyphSet");

app.MapGet("/api/puzzles", (string? date, PuzzleStore store) =>
    TypedResults.Ok(
        store.GetAvailable(ResolveDay(date), allowFuturePuzzles)
            .Select(p => new PuzzleSummary(p.Number, p.PublishDate.ToString("yyyy-MM-dd")))
            .ToList()
    )).WithName("ListPuzzles");

app.MapGet("/api/puzzles/{number:int}", Results<Ok<TodayPuzzleResponse>, NotFound> (int number, string? date, PuzzleStore store) =>
{
    var puzzle = store.GetByNumber(number, ResolveDay(date), allowFuturePuzzles);
    return puzzle is null ? TypedResults.NotFound() : TypedResults.Ok(ToPuzzleResponse(puzzle));
}).WithName("GetPuzzleByNumber");

app.MapGet("/api/puzzle/today", Results<Ok<TodayPuzzleResponse>, ProblemHttpResult> (string? date, PuzzleStore store) =>
{
    var today = ResolveDay(date);
    var puzzle = store.GetForDate(today);
    if (puzzle is null)
        return TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable);

    return TypedResults.Ok(ToPuzzleResponse(puzzle, today));
}).WithName("GetTodayPuzzle");

app.MapPost("/api/puzzles/{number:int}/glyphs", Results<Ok<GlyphSubmissionResponse>, BadRequest<string>, NotFound> (
    int number,
    string? date,
    GlyphSubmissionRequest req,
    PuzzleStore store,
    GlyphSet set) =>
{
    var puzzle = store.GetByNumber(number, ResolveDay(date), allowFuturePuzzles);
    if (puzzle is null) return TypedResults.NotFound();
    return EvaluateGlyphsFor(puzzle, req, set).Result switch
    {
        Ok<GlyphSubmissionResponse> ok => ok,
        BadRequest<string> bad => bad,
        _ => TypedResults.BadRequest("Invalid submission.")
    };
}).WithName("SubmitGlyphsByNumber");

app.MapPost("/api/glyphs", Results<Ok<GlyphSubmissionResponse>, BadRequest<string>, ProblemHttpResult> (
    string? date,
    GlyphSubmissionRequest req,
    PuzzleStore store,
    GlyphSet set) =>
{
    var puzzle = store.GetForDate(ResolveDay(date));
    if (puzzle is null)
        return TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable);

    return EvaluateGlyphsFor(puzzle, req, set).Result switch
    {
        Ok<GlyphSubmissionResponse> ok => ok,
        BadRequest<string> bad => bad,
        _ => TypedResults.BadRequest("Invalid submission.")
    };
}).WithName("SubmitGlyphs");

app.MapPost("/api/puzzles/{number:int}/answer", Results<Ok<AnswerResponse>, BadRequest<string>, NotFound> (
    int number,
    string? date,
    AnswerRequest req,
    PuzzleStore store) =>
{
    var puzzle = store.GetByNumber(number, ResolveDay(date), allowFuturePuzzles);
    if (puzzle is null) return TypedResults.NotFound();
    return EvaluateAnswerFor(puzzle, req).Result switch
    {
        Ok<AnswerResponse> ok => ok,
        BadRequest<string> bad => bad,
        _ => TypedResults.BadRequest("Invalid answer.")
    };
}).RequireRateLimiting("answer").WithName("SubmitAnswerByNumber");

app.MapPost("/api/answer", Results<Ok<AnswerResponse>, BadRequest<string>, ProblemHttpResult> (
    string? date,
    AnswerRequest req,
    PuzzleStore store) =>
{
    var puzzle = store.GetForDate(ResolveDay(date));
    if (puzzle is null)
        return TypedResults.Problem("No puzzles loaded.", statusCode: StatusCodes.Status503ServiceUnavailable);

    return EvaluateAnswerFor(puzzle, req).Result switch
    {
        Ok<AnswerResponse> ok => ok,
        BadRequest<string> bad => bad,
        _ => TypedResults.BadRequest("Invalid answer.")
    };
}).RequireRateLimiting("answer").WithName("SubmitAnswer");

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

public sealed record HealthResponse(string Status, int PuzzlesLoaded);
public sealed record PuzzleSummary(int Number, string Date);

public sealed record TodayPuzzleResponse(
    int Number,
    string Date,
    string ClipUrl,
    int SlotCount,
    IReadOnlyList<string> Rhythm,
    IReadOnlyList<double> Contour,
    int MaxGlyphSubmissions
);

public sealed record GlyphSubmissionRequest(IReadOnlyList<SlotInput>? Slots);
public sealed record GlyphSubmissionResponse(IReadOnlyList<SlotFeedback> Slots, bool AllSolved);

public sealed record AnswerRequest(string? Text);
public sealed record AnswerResponse(
    bool Solved,
    IReadOnlyList<WordFeedback> Words,
    int TargetWordCount,
    string? Heard,
    string? Answer
);
