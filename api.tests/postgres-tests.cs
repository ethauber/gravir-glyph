using GravirGlyph.Api.Db;
using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Players;
using GravirGlyph.Api.Puzzles;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace GravirGlyph.Api.Tests;

public sealed class DockerFactAttribute : FactAttribute
{
    private static readonly Lazy<bool> DockerUp = new(CheckDocker);

    public DockerFactAttribute()
    {
        var required = string.Equals(Environment.GetEnvironmentVariable("REQUIRE_DOCKER_TESTS"), "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Environment.GetEnvironmentVariable("REQUIRE_DOCKER_TESTS"), "true", StringComparison.OrdinalIgnoreCase);

        if (!required && !DockerUp.Value)
        {
            Skip = "Docker daemon is not running (set REQUIRE_DOCKER_TESTS=1 to fail instead of skipping).";
        }
    }

    public static bool IsDockerAvailable() => DockerUp.Value;

    private static bool CheckDocker()
    {
        try
        {
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "docker",
                Arguments = "info --format '{{.ServerVersion}}'",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            if (proc is null) return false;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(5000))
            {
                try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return false;
            }
            Task.WaitAll([outTask, errTask], 1000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Full Postgres 17 integration tests via Testcontainers (migrations, advisory lock concurrency,
/// importer UTC+14 freeze &amp; --fix audit, SQL reveal rule, session glyph replay, and leaderboard).
/// Visibly skipped locally when Docker is down; hard-fails in CI when REQUIRE_DOCKER_TESTS=1.
/// </summary>
public class PostgresIntegrationTests
{
    private static string RepoPath(params string[] parts) =>
        Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", .. parts]));

    [DockerFact]
    public async Task MigrationsImporterAndPostgresGameRepoEndToEnd()
    {
        // When REQUIRE_DOCKER_TESTS=1, DockerFact never skips and Testcontainers connects directly to Docker
        // (failing loudly if the daemon is unavailable without a flaky CLI subprocess timeout).
        await using var pg = new PostgreSqlBuilder("postgres:17-alpine").Build();
        await pg.StartAsync();

        await using var ds = new NpgsqlDataSourceBuilder(pg.GetConnectionString()).Build();
        var migrationsDir = RepoPath("api", "migrations");
        var glyphSet = GlyphSet.LoadFromFile(RepoPath("glyphs", "glyph-set.json"));

        // 1. Concurrent Migrator calls serialize cleanly via pg_advisory_lock (applies 001 + 002)
        var m1 = Migrator.ApplyAsync(ds, migrationsDir);
        var m2 = Migrator.ApplyAsync(ds, migrationsDir);
        var results = await Task.WhenAll(m1, m2);
        Assert.Equal(2, results[0].Count + results[1].Count);
        Assert.Empty(await Migrator.ApplyAsync(ds, migrationsDir));

        // 1b. Editing an already-applied migration triggers a loud checksum mismatch error
        var driftedDir = Directory.CreateTempSubdirectory("gg-mig-drift");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(driftedDir.FullName, "001_init.sql"), "-- modified");
            await Assert.ThrowsAsync<InvalidOperationException>(() => Migrator.ApplyAsync(ds, driftedDir.FullName));
        }
        finally
        {
            driftedDir.Delete(recursive: true);
        }

        // 2. Import 2 puzzles (yesterday + today in UTC)
        var utcNow = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);
        var manifest = PuzzleImporter.ParseManifest("""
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
                  "publishDate": "2026-12-13",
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

        var imp = await PuzzleImporter.ImportAsync(ds, manifest, glyphSet, utcNow, audioDir: null);
        Assert.Equal(2, imp.ImportedCount);

        // 3. At 12:00 UTC on 2026-12-12, UTC+14 is already 2026-12-13, so puzzle #2 is FROZEN!
        // Editing slots on frozen puzzle #2 fails loudly
        var slotEdit = manifest with
        {
            Puzzles = [manifest.Puzzles[0], manifest.Puzzles[1] with { Slots = [manifest.Puzzles[1].Slots[0]] }]
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PuzzleImporter.ImportAsync(ds, slotEdit, glyphSet, utcNow, audioDir: null, allowFix: true));

        // Editing accepted on frozen puzzle #2 fails without --fix, succeeds with --fix + writes audit row
        var altEdit = manifest with
        {
            Puzzles = [manifest.Puzzles[0], manifest.Puzzles[1] with { Accepted = ["the shadow", "a shadow"] }]
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PuzzleImporter.ImportAsync(ds, altEdit, glyphSet, utcNow, audioDir: null, allowFix: false));

        var fixedRes = await PuzzleImporter.ImportAsync(ds, altEdit, glyphSet, utcNow, audioDir: null, allowFix: true);
        Assert.Equal(1, fixedRes.FixedCount);

        await using (var auditCmd = ds.CreateCommand("SELECT COUNT(*)::int FROM import_audit WHERE puzzle_number = 2;"))
        {
            Assert.Equal(1, (int)(await auditCmd.ExecuteScalarAsync() ?? 0));
        }

        // 4. Full PostgresGameRepo gameplay, glyph reload, recovery restore, SQL reveal & leaderboard
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var repo = new PostgresGameRepo(ds, cache, NullLogger<PostgresGameRepo>.Instance);

        var today = new DateOnly(2026, 12, 12);
        var p1 = (await repo.GetPuzzleByNumberAsync(1, today, allowFuture: false))!;
        var player = await repo.EnsurePlayerAsync(null);
        Assert.Equal(DisplayNameStatus.Ok, (await repo.SetDisplayNameAsync(player.Id, "Montagnard")).Status);

        var code = await repo.IssueRecoveryCodeAsync(player.Id);
        Assert.Equal(player.Id, await repo.RestorePlayerByRecoveryCodeAsync(code));

        // Glyph submission persists input + feedback for full reload hydration
        var gRes = await repo.SubmitGlyphsAsync(player.Id, p1, [new SlotInput("k", "o", null), new SlotInput("p", "i", null)], glyphSet);
        Assert.Equal(200, gRes.Altitude);
        var snap = await repo.GetSessionSnapshotAsync(player.Id, p1);
        Assert.Single(snap.GlyphHistory);
        Assert.Equal("koh", snap.GlyphHistory[0][0].SoundHint);
        Assert.Equal("k", snap.LastSlots![0].Onset);

        // Solve -> SQL solve_ms populated, appears on leaderboard
        var solved = await repo.SubmitAnswerAsync(player.Id, p1, "Coffee or tea?");
        Assert.True(solved.Solved);
        Assert.Equal(960, solved.Altitude); // 200 (slot 0 on check 0) + 200*0.8 (unclaimed slot 1) + 600 = 960

        var board = await repo.GetLeaderboardAsync(1, player.Id);
        Assert.Single(board.Top);
        Assert.Equal("Montagnard", board.Top[0].DisplayName);
        Assert.NotNull(board.Top[0].SolveMs);

        // SQL reveal rule: puzzle #1 (2026-12-11) reveals for player who completed it,
        // returns null for anonymous/unplayed caller, and puzzle #2 (2026-12-13) returns null
        Assert.NotNull(await repo.GetArchiveRevealAsync(1, today, player.Id));
        Assert.Null(await repo.GetArchiveRevealAsync(1, today, null));
        Assert.Null(await repo.GetArchiveRevealAsync(2, today, player.Id));

        // 5. Glyph cap boundary in Postgres: checks beyond 50 keep exact count & latest slots without growing events
        var p2 = (await repo.GetPuzzleByNumberAsync(2, new DateOnly(2026, 12, 13), allowFuture: false))!;
        var capPlayer = await repo.EnsurePlayerAsync(null);
        Assert.Null(await repo.GetArchiveRevealAsync(1, today, capPlayer.Id));
        var filler = new[] { new SlotInput("p", "i", null), new SlotInput("p", "i", null) };
        for (var i = 0; i < 51; i++)
            await repo.SubmitGlyphsAsync(capPlayer.Id, p2, filler, glyphSet);
        await repo.SubmitGlyphsAsync(capPlayer.Id, p2, [new SlotInput("d", "ə", null), new SlotInput("k", "o", null)], glyphSet);

        var capSnap = await repo.GetSessionSnapshotAsync(capPlayer.Id, p2);
        Assert.Equal(52, capSnap.GlyphChecks);
        Assert.Equal(PostgresGameRepo.MaxSnapshotGlyphHistory, capSnap.GlyphHistory.Count);
        Assert.Equal("d", capSnap.LastSlots![0].Onset);
        Assert.Equal("duh", capSnap.GlyphHistory[^1][0].SoundHint);

        await using (var cntCmd = ds.CreateCommand("SELECT COUNT(*)::int FROM events e JOIN sessions s ON s.id = e.session_id WHERE s.player_id = $1 AND e.kind = 'glyphs';"))
        {
            cntCmd.Parameters.AddWithValue(capPlayer.Id);
            Assert.Equal(PostgresGameRepo.MaxStoredGlyphEvents, (int)(await cntCmd.ExecuteScalarAsync() ?? 0));
        }

        var hist = await repo.GetHistoryAsync(capPlayer.Id, today, null, 10);
        Assert.Single(hist.Entries);
        Assert.Equal(52, hist.Entries[0].GlyphChecks);

        // 6. Backwards compatibility with legacy scoring_version = 1 rows + gave-up + overall leaderboard
        var legacyPlayer = await repo.EnsurePlayerAsync(null);
        await repo.SetDisplayNameAsync(legacyPlayer.Id, "LegacyV1");
        await using (var v1Cmd = ds.CreateCommand("""
            INSERT INTO sessions (id, player_id, puzzle_number, started_at, ended_at, summited, gave_up, altitude, solve_ms, scoring_version)
            VALUES ($1, $2, 1, now() - interval '30 seconds', now(), true, false, 1000, 12000, 1);
            """))
        {
            v1Cmd.Parameters.AddWithValue(Guid.NewGuid());
            v1Cmd.Parameters.AddWithValue(legacyPlayer.Id);
            await v1Cmd.ExecuteNonQueryAsync();
        }

        // capPlayer gives up on #2 after 51 identical filler checks + 1 distinct match (slot 0 at 0.4 decay = 80 m;
        // duplicate fillers count as 1 distinct attempt, so 2 distinct attempts earn 100 m effort floor -> exact 100 m)
        var giveUpRes = await repo.GiveUpAsync(capPlayer.Id, p2);
        Assert.True(giveUpRes.Allowed);
        Assert.Equal(100, giveUpRes.Response!.Altitude);

        var p2Board = await repo.GetLeaderboardAsync(2, capPlayer.Id);
        var p2Row = Assert.Single(p2Board.Top);
        Assert.False(p2Row.Summited);
        Assert.Equal(100, p2Row.Altitude);

        var overall = await repo.GetOverallLeaderboardAsync(player.Id);
        Assert.Equal(3, overall.Top.Count);
        Assert.Equal("LegacyV1", overall.Top[0].DisplayName);
        Assert.Equal(1000, overall.Top[0].TotalElevation);
        Assert.Equal("Montagnard", overall.Top[1].DisplayName);
        Assert.Equal(960, overall.Top[1].TotalElevation);
        Assert.Equal(1, overall.Top[1].Summits);
        Assert.Equal(0, overall.Top[2].Summits);
        Assert.Equal(1, overall.Top[2].AscentsPlayed);

        // Local admin reset clears session & invalidates cached overall leaderboard
        await repo.ResetSessionAsync(capPlayer.Id, 2);
        var afterReset = await repo.GetSessionSnapshotAsync(capPlayer.Id, p2);
        Assert.Equal(0, afterReset.Altitude);
        Assert.False(afterReset.GaveUp);
        var overallAfterReset = await repo.GetOverallLeaderboardAsync(player.Id);
        Assert.Equal(2, overallAfterReset.Top.Count);
    }
}
