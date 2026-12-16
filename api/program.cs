using System.Net;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using GravirGlyph.Api.Db;
using GravirGlyph.Api.Endpoints;
using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Players;
using GravirGlyph.Api.Puzzles;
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
// Runs before SessionKey validation so CLI imports never require web session secrets.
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

// Strict by default: future puzzles are hidden unless explicitly opted in.
var allowFuturePuzzles = string.Equals(
    builder.Configuration["ALLOW_FUTURE_PUZZLES"],
    "true",
    StringComparison.OrdinalIgnoreCase);

// Local-only admin preview mode: NEVER enabled outside Development.
var localAdminMode = builder.Environment.IsDevelopment() && string.Equals(
    builder.Configuration["LOCAL_ADMIN_MODE"],
    "true",
    StringComparison.OrdinalIgnoreCase);
if (localAdminMode)
    allowFuturePuzzles = true;

// Strict numeric JSON emits pure `number` in OpenAPI 3.1 instead of `number | string`.
builder.Services.ConfigureHttpJsonOptions(o =>
    o.SerializerOptions.NumberHandling = JsonNumberHandling.Strict);

builder.Services.AddMemoryCache();
builder.Services.AddOpenApi();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(glyphSet);
builder.Services.AddSingleton(new ApiRuntimeOptions(sessionKey, allowFuturePuzzles, builder.Environment.IsDevelopment(), localAdminMode));
builder.Services.AddSingleton(new PlayerMintLimiter(permitLimitPerMinute: 40));

if (!string.IsNullOrWhiteSpace(connString))
{
    var dataSource = new NpgsqlDataSourceBuilder(connString).Build();
    await Migrator.ApplyAsync(dataSource, migrationsDir);
    builder.Services.AddSingleton(dataSource);
    builder.Services.AddSingleton<IGameRepo, PostgresGameRepo>();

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
    if (!builder.Environment.IsDevelopment())
        throw new InvalidOperationException("ConnectionStrings__Db is not set. In-memory fallback is only allowed in Development.");

    var puzzleStore = new PuzzleStore(manifestPath, glyphSet);
    builder.Services.AddSingleton<IGameRepo>(sp => new InMemoryGameRepo(puzzleStore, sp.GetRequiredService<TimeProvider>()));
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

static string ClientKey(HttpContext ctx) => PlayerAuth.RateLimitPartitionKey(ctx.Connection.RemoteIpAddress);

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientKey(ctx),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    o.AddPolicy("restore", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientKey(ctx),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    o.AddPolicy("player-write", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientKey(ctx),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 15, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));

    o.AddPolicy("answer", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            ClientKey(ctx),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

var app = builder.Build();

app.UseForwardedHeaders();
app.UseRateLimiter();

if (app.Environment.IsDevelopment() ||
    string.Equals(builder.Configuration["ENABLE_OPENAPI"], "true", StringComparison.OrdinalIgnoreCase))
{
    app.MapOpenApi();
}

if (app.Environment.IsDevelopment() && Directory.Exists(audioDir))
{
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(audioDir),
        RequestPath = "/audio"
    });
}

app.MapGravirGlyphEndpoints();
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

public partial class Program;
