using System.Text.Json;
using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Players;
using GravirGlyph.Api.Puzzles;
using GravirGlyph.Api.Scoring;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace GravirGlyph.Api.Db;

public sealed class PostgresGameRepo(
    NpgsqlDataSource db,
    IMemoryCache cache,
    ILogger<PostgresGameRepo> logger) : IGameRepo
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private const string OverallBoardCacheKey = "overall-leaderboard:ranked";
    public const int MaxStoredGlyphEvents = 50;
    public const int MaxSnapshotGlyphHistory = 10;

    public string StorageKind => "postgres";

    public async Task<int> GetPuzzleCountAsync()
    {
        await using var cmd = db.CreateCommand("SELECT COUNT(*)::int FROM puzzles;");
        var result = await cmd.ExecuteScalarAsync();
        return result is int c ? c : 0;
    }

    public async Task<IReadOnlyList<PuzzleSummary>> ListAvailablePuzzlesAsync(DateOnly day, bool allowFuture)
    {
        var sql = allowFuture
            ? "SELECT number, publish_date FROM puzzles ORDER BY number ASC;"
            : "SELECT number, publish_date FROM puzzles WHERE publish_date <= $1 ORDER BY number ASC;";

        await using var cmd = db.CreateCommand(sql);
        if (!allowFuture) cmd.Parameters.AddWithValue(day);

        var list = new List<PuzzleSummary>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
            list.Add(new PuzzleSummary(r.GetInt32(0), r.GetFieldValue<DateOnly>(1).ToString("yyyy-MM-dd")));
        return list;
    }

    public async Task<PuzzleRecord?> GetPuzzleForDateAsync(DateOnly day)
    {
        await using var conn = await db.OpenConnectionAsync();

        int? puzzleNum = null;
        await using (var exactCmd = new NpgsqlCommand(
            "SELECT number FROM puzzles WHERE publish_date = $1 LIMIT 1;", conn))
        {
            exactCmd.Parameters.AddWithValue(day);
            var scalar = await exactCmd.ExecuteScalarAsync();
            if (scalar is int n) puzzleNum = n;
        }

        if (puzzleNum is null)
        {
            var allNums = new List<int>();
            await using var allCmd = new NpgsqlCommand("SELECT number FROM puzzles ORDER BY number ASC;", conn);
            await using var r = await allCmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) allNums.Add(r.GetInt32(0));
            if (allNums.Count == 0) return null;
            var idx = ((day.DayNumber % allNums.Count) + allNums.Count) % allNums.Count;
            puzzleNum = allNums[idx];
            logger.LogWarning(
                "No puzzle scheduled for {Date}; falling back cyclically to puzzle #{PuzzleNumber}.",
                day.ToString("yyyy-MM-dd"),
                puzzleNum.Value);
        }

        return await LoadPuzzleAsync(conn, puzzleNum.Value);
    }

    public async Task<PuzzleRecord?> GetPuzzleByNumberAsync(int number, DateOnly day, bool allowFuture)
    {
        await using var conn = await db.OpenConnectionAsync();
        var puzzle = await LoadPuzzleAsync(conn, number);
        if (puzzle is null) return null;
        if (!allowFuture && puzzle.PublishDate > day) return null;
        return puzzle;
    }

    public async Task<PlayerProfile?> FindPlayerAsync(Guid playerId)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT display_name, recovery_hash IS NOT NULL FROM players WHERE id = $1;", conn);
        cmd.Parameters.AddWithValue(playerId);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        var name = r.IsDBNull(0) ? PlayerAuth.DefaultDisplayName(playerId) : r.GetString(0);
        return new PlayerProfile(playerId, name, r.GetBoolean(1));
    }

    public async Task<PlayerProfile> EnsurePlayerAsync(Guid? existingId)
    {
        if (existingId is { } id)
        {
            var found = await FindPlayerAsync(id);
            if (found is not null) return found;
        }

        await using var conn = await db.OpenConnectionAsync();
        var newId = Guid.NewGuid();
        await using (var ins = new NpgsqlCommand("INSERT INTO players (id) VALUES ($1);", conn))
        {
            ins.Parameters.AddWithValue(newId);
            await ins.ExecuteNonQueryAsync();
        }

        return new PlayerProfile(newId, PlayerAuth.DefaultDisplayName(newId), false);
    }

    public async Task<string> IssueRecoveryCodeAsync(Guid playerId)
    {
        var code = PlayerAuth.GenerateRecoveryCode();
        var hash = PlayerAuth.HashRecoveryCode(code);

        await using var cmd = db.CreateCommand("UPDATE players SET recovery_hash = $2 WHERE id = $1;");
        cmd.Parameters.AddWithValue(playerId);
        cmd.Parameters.AddWithValue(hash);
        await cmd.ExecuteNonQueryAsync();
        return code;
    }

    public async Task<Guid?> RestorePlayerByRecoveryCodeAsync(string code)
    {
        var hash = PlayerAuth.HashRecoveryCode(code);
        await using var cmd = db.CreateCommand("SELECT id FROM players WHERE recovery_hash = $1 LIMIT 1;");
        cmd.Parameters.AddWithValue(hash);
        var res = await cmd.ExecuteScalarAsync();
        return res is Guid id ? id : null;
    }

    public async Task<DisplayNameResult> SetDisplayNameAsync(Guid playerId, string displayName)
    {
        var check = PlayerAuth.ValidateDisplayName(displayName);
        if (check.Status != DisplayNameStatus.Ok || check.Normalized is null)
            return check;

        try
        {
            await using var cmd = db.CreateCommand("UPDATE players SET display_name = $2 WHERE id = $1;");
            cmd.Parameters.AddWithValue(playerId);
            cmd.Parameters.AddWithValue(check.Normalized);
            await cmd.ExecuteNonQueryAsync();
            cache.Remove(OverallBoardCacheKey);
            return check;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new DisplayNameResult(DisplayNameStatus.Taken, Error: "That display name is already taken.");
        }
    }

    public async Task<SessionSnapshot> GetSessionSnapshotAsync(Guid playerId, PuzzleRecord puzzle)
    {
        await using var conn = await db.OpenConnectionAsync();
        var session = await FindSessionAsync(conn, playerId, puzzle.Number);
        if (session is null)
            return new SessionSnapshot(0, false, false, 0, [], null, [], null, null);

        var state = await ReplaySessionEventsAsync(conn, session.Id, puzzle);
        var revealed = session.Summited || session.GaveUp;
        return new SessionSnapshot(
            session.Altitude,
            session.Summited,
            session.GaveUp,
            Math.Max(session.GlyphChecks, state.TotalGlyphChecks),
            state.AllGlyphFeedback,
            state.LastSlots,
            state.Answers,
            revealed ? puzzle.Heard : null,
            revealed ? puzzle.Answer : null
        );
    }

    public async Task RecordListenAsync(Guid playerId, PuzzleRecord puzzle)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var session = await EnsureSessionAsync(conn, tx, playerId, puzzle.Number);
        await using (var upd = new NpgsqlCommand(
            "UPDATE sessions SET listens = listens + 1 WHERE id = $1;", conn, tx))
        {
            upd.Parameters.AddWithValue(session.Id);
            await upd.ExecuteNonQueryAsync();
        }
        await tx.CommitAsync();
    }

    public async Task<GlyphSubmissionResponse> SubmitGlyphsAsync(
        Guid playerId,
        PuzzleRecord puzzle,
        IReadOnlyList<SlotInput> slots,
        GlyphSet glyphSet)
    {
        var feedback = new List<SlotFeedback>(puzzle.Slots.Count);
        for (var i = 0; i < puzzle.Slots.Count; i++)
        {
            var target = puzzle.Slots[i];
            feedback.Add(glyphSet.EvaluateSlot(i, target.Onset, target.Nucleus, target.Coda, slots[i]));
        }

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var session = await EnsureSessionAsync(conn, tx, playerId, puzzle.Number, forUpdate: true);
        var state = await ReplaySessionEventsAsync(conn, session.Id, puzzle, tx);
        var payloadJson = JsonSerializer.Serialize(new StoredGlyphPayload(slots, feedback), JsonOpts);

        int newAltitude;
        if (session.Summited || session.GaveUp)
        {
            newAltitude = session.Altitude;
        }
        else
        {
            var preChecks = new List<IReadOnlyList<SlotFeedback>>(state.PreSummitGlyphChecks) { feedback };
            var nextGlyphChecks = Math.Max(session.GlyphChecks, state.TotalGlyphChecks) + 1;
            var glyphSig = AltitudeCalculator.GlyphInputSignature(slots);
            var distinctGlyphs = state.DistinctGlyphInputs.Count + (state.DistinctGlyphInputs.Contains(glyphSig) ? 0 : 1);
            var distinctAttempts = distinctGlyphs + state.DistinctWrongAnswers.Count;
            newAltitude = Math.Max(
                session.Altitude,
                AltitudeCalculator.Compute(
                    puzzle.Slots.Count,
                    preChecks,
                    state.AnswerEvals,
                    session.ElapsedMs,
                    session.Listens,
                    nextGlyphChecks,
                    distinctAttempts,
                    session.ScoringVersion));

            await using var upd = new NpgsqlCommand(
                "UPDATE sessions SET altitude = $2, glyph_checks = glyph_checks + 1 WHERE id = $1;", conn, tx);
            upd.Parameters.AddWithValue(session.Id);
            upd.Parameters.AddWithValue(newAltitude);
            await upd.ExecuteNonQueryAsync();
        }

        // Cap persisted glyph rows per session at MaxStoredGlyphEvents; once at cap, overwrite the latest
        // glyph event so `lastSlots` and latest feedback still survive reload without unbounded DB growth.
        if (!session.Summited && !session.GaveUp)
        {
            if (state.TotalGlyphChecks < MaxStoredGlyphEvents)
            {
                await InsertEventAsync(conn, tx, session.Id, "glyphs", payloadJson, newAltitude);
            }
            else
            {
                await using var replaceLatest = new NpgsqlCommand("""
                    UPDATE events
                    SET payload = $2, altitude_after = $3, at = now()
                    WHERE id = (
                        SELECT id FROM events
                        WHERE session_id = $1 AND kind = 'glyphs'
                        ORDER BY id DESC
                        LIMIT 1
                    );
                    """, conn, tx);
                replaceLatest.Parameters.AddWithValue(session.Id);
                replaceLatest.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = payloadJson });
                replaceLatest.Parameters.AddWithValue(newAltitude);
                await replaceLatest.ExecuteNonQueryAsync();
            }
        }
        await tx.CommitAsync();

        return new GlyphSubmissionResponse(feedback, feedback.All(f => f.Solved), newAltitude);
    }

    public async Task<AnswerResponse> SubmitAnswerAsync(Guid playerId, PuzzleRecord puzzle, string text)
    {
        var eval = AnswerMatcher.Evaluate(text, puzzle.Answer, puzzle.Accepted);

        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var session = await EnsureSessionAsync(conn, tx, playerId, puzzle.Number, forUpdate: true);
        if (session.Summited || session.GaveUp)
        {
            await tx.CommitAsync();
            return new AnswerResponse(
                session.Summited,
                eval.Words,
                eval.TargetWordCount,
                session.Altitude,
                puzzle.Heard,
                puzzle.Answer
            );
        }

        var state = await ReplaySessionEventsAsync(conn, session.Id, puzzle, tx);
        var evals = new List<AnswerEvaluation>(state.AnswerEvals) { eval };
        var glyphChecks = Math.Max(session.GlyphChecks, state.TotalGlyphChecks);
        var normAnswer = AnswerMatcher.Normalize(text);
        var extraWrong = !eval.Solved && !string.IsNullOrEmpty(normAnswer) && !state.DistinctWrongAnswers.Contains(normAnswer) ? 1 : 0;
        var distinctAttempts = state.DistinctGlyphInputs.Count + state.DistinctWrongAnswers.Count + extraWrong;
        var newAltitude = Math.Max(
            session.Altitude,
            AltitudeCalculator.Compute(
                puzzle.Slots.Count,
                state.PreSummitGlyphChecks,
                evals,
                session.ElapsedMs,
                session.Listens,
                glyphChecks,
                distinctAttempts,
                session.ScoringVersion));

        var payloadJson = JsonSerializer.Serialize(new StoredAnswerPayload(text, eval.Solved, eval.Words, eval.TargetWordCount), JsonOpts);
        await InsertEventAsync(conn, tx, session.Id, "answer", payloadJson, newAltitude);

        if (eval.Solved)
        {
            // Compute solve_ms purely in Postgres using DB clock so app/DB clock skew cannot happen.
            await using var upd = new NpgsqlCommand("""
                UPDATE sessions
                SET altitude = $2,
                    summited = true,
                    ended_at = now(),
                    solve_ms = GREATEST(0, (EXTRACT(EPOCH FROM (now() - started_at)) * 1000)::bigint)::int
                WHERE id = $1;
                """, conn, tx);
            upd.Parameters.AddWithValue(session.Id);
            upd.Parameters.AddWithValue(newAltitude);
            await upd.ExecuteNonQueryAsync();
        }
        else
        {
            await using var upd = new NpgsqlCommand("UPDATE sessions SET altitude = $2 WHERE id = $1;", conn, tx);
            upd.Parameters.AddWithValue(session.Id);
            upd.Parameters.AddWithValue(newAltitude);
            await upd.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        if (eval.Solved)
            cache.Remove(OverallBoardCacheKey);

        return new AnswerResponse(
            eval.Solved,
            eval.Words,
            eval.TargetWordCount,
            newAltitude,
            eval.Solved ? puzzle.Heard : null,
            eval.Solved ? puzzle.Answer : null
        );
    }

    public async Task<GiveUpAttemptResult> GiveUpAsync(Guid playerId, PuzzleRecord puzzle)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        var existing = await FindSessionAsync(conn, playerId, puzzle.Number, tx, forUpdate: true);
        if (existing is null)
        {
            await tx.RollbackAsync();
            return new GiveUpAttemptResult(false, null, "Make at least one guess or sound check before giving up.");
        }

        var finalAltitude = existing.Altitude;
        var updatedGiveUp = false;
        if (!existing.Summited && !existing.GaveUp)
        {
            var state = await ReplaySessionEventsAsync(conn, existing.Id, puzzle, tx);
            var totalAttempts = Math.Max(existing.GlyphChecks, state.TotalGlyphChecks) + state.AnswerEvals.Count;
            if (totalAttempts == 0)
            {
                await tx.RollbackAsync();
                return new GiveUpAttemptResult(false, null, "Make at least one guess or sound check before giving up.");
            }

            if (existing.ScoringVersion > AltitudeCalculator.LegacyVersion)
            {
                var distinctAttempts = state.DistinctGlyphInputs.Count + state.DistinctWrongAnswers.Count;
                finalAltitude = Math.Max(
                    existing.Altitude,
                    AltitudeCalculator.ComputeEffortFloor(existing.ElapsedMs, distinctAttempts));
            }

            await using (var upd = new NpgsqlCommand("""
                UPDATE sessions
                SET altitude = $2, gave_up = true, ended_at = now()
                WHERE id = $1;
                """, conn, tx))
            {
                upd.Parameters.AddWithValue(existing.Id);
                upd.Parameters.AddWithValue(finalAltitude);
                await upd.ExecuteNonQueryAsync();
            }

            await InsertEventAsync(conn, tx, existing.Id, "give_up", "{}", finalAltitude);
            updatedGiveUp = true;
        }

        await tx.CommitAsync();
        if (updatedGiveUp)
            cache.Remove(OverallBoardCacheKey);
        return new GiveUpAttemptResult(true, new GiveUpResponse(finalAltitude, puzzle.Heard, puzzle.Answer), null);
    }

    public async Task<LeaderboardResponse> GetLeaderboardAsync(int puzzleNumber, Guid? viewerId)
    {
        await using var conn = await db.OpenConnectionAsync();

        var top = new List<LeaderboardEntry>();
        await using (var topCmd = new NpgsqlCommand("""
            SELECT
                RANK() OVER (ORDER BY s.altitude DESC, s.summited DESC, s.solve_ms ASC NULLS LAST)::int AS rnk,
                s.player_id,
                p.display_name,
                s.altitude,
                s.solve_ms,
                s.summited
            FROM sessions s
            JOIN players p ON p.id = s.player_id
            WHERE s.puzzle_number = $1 AND (s.summited = true OR s.gave_up = true)
            ORDER BY s.altitude DESC, s.summited DESC, s.solve_ms ASC NULLS LAST
            LIMIT 20;
            """, conn))
        {
            topCmd.Parameters.AddWithValue(puzzleNumber);
            await using var r = await topCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var pid = r.GetGuid(1);
                var name = r.IsDBNull(2) ? PlayerAuth.DefaultDisplayName(pid) : r.GetString(2);
                top.Add(new LeaderboardEntry(
                    r.GetInt32(0),
                    name,
                    r.GetInt32(3),
                    r.IsDBNull(4) ? null : r.GetInt32(4),
                    viewerId is { } v && v == pid,
                    r.GetBoolean(5)
                ));
            }
        }

        LeaderboardEntry? caller = null;
        if (viewerId is { } vid)
        {
            caller = top.FirstOrDefault(e => e.IsYou);
            if (caller is null)
            {
                await using var selfCmd = new NpgsqlCommand("""
                    WITH ranked AS (
                        SELECT
                            RANK() OVER (ORDER BY s.altitude DESC, s.summited DESC, s.solve_ms ASC NULLS LAST)::int AS rnk,
                            s.player_id,
                            p.display_name,
                            s.altitude,
                            s.solve_ms,
                            s.summited
                        FROM sessions s
                        JOIN players p ON p.id = s.player_id
                        WHERE s.puzzle_number = $1 AND (s.summited = true OR s.gave_up = true)
                    )
                    SELECT rnk, player_id, display_name, altitude, solve_ms, summited
                    FROM ranked
                    WHERE player_id = $2
                    LIMIT 1;
                    """, conn);
                selfCmd.Parameters.AddWithValue(puzzleNumber);
                selfCmd.Parameters.AddWithValue(vid);
                await using var r = await selfCmd.ExecuteReaderAsync();
                if (await r.ReadAsync())
                {
                    var pid = r.GetGuid(1);
                    var name = r.IsDBNull(2) ? PlayerAuth.DefaultDisplayName(pid) : r.GetString(2);
                    caller = new LeaderboardEntry(
                        r.GetInt32(0),
                        name,
                        r.GetInt32(3),
                        r.IsDBNull(4) ? null : r.GetInt32(4),
                        true,
                        r.GetBoolean(5)
                    );
                }
            }
        }

        return new LeaderboardResponse(puzzleNumber, top, caller);
    }

    public async Task<OverallLeaderboardResponse> GetOverallLeaderboardAsync(Guid? viewerId)
    {
        // Cache ranked overall standings for 60s (invalidated on summit, give-up, name change, or reset)
        // so opening the Leaderboard modal never triggers repeated full-table GROUP BY scans.
        var ranked = await cache.GetOrCreateAsync(OverallBoardCacheKey, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60);
            await using var conn = await db.OpenConnectionAsync();
            var list = new List<CachedOverallRow>();
            await using var cmd = new NpgsqlCommand("""
                WITH totals AS (
                    SELECT
                        s.player_id,
                        p.display_name,
                        SUM(s.altitude)::int AS total_elevation,
                        COUNT(*) FILTER (WHERE s.summited)::int AS summits,
                        COUNT(*)::int AS ascents_played,
                        AVG(s.solve_ms) FILTER (WHERE s.summited) AS avg_solve_ms
                    FROM sessions s
                    JOIN players p ON p.id = s.player_id
                    WHERE s.summited = true OR s.gave_up = true
                    GROUP BY s.player_id, p.display_name
                )
                SELECT
                    RANK() OVER (ORDER BY total_elevation DESC, summits DESC, avg_solve_ms ASC NULLS LAST)::int AS rnk,
                    player_id,
                    display_name,
                    total_elevation,
                    summits,
                    ascents_played
                FROM totals
                ORDER BY total_elevation DESC, summits DESC, avg_solve_ms ASC NULLS LAST;
                """, conn);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var pid = r.GetGuid(1);
                var name = r.IsDBNull(2) ? PlayerAuth.DefaultDisplayName(pid) : r.GetString(2);
                list.Add(new CachedOverallRow(
                    r.GetInt32(0),
                    pid,
                    name,
                    r.GetInt32(3),
                    r.GetInt32(4),
                    r.GetInt32(5)
                ));
            }
            return list;
        }) ?? [];

        var top = ranked
            .Take(20)
            .Select(x => new OverallLeaderboardEntry(
                x.Rank, x.DisplayName, x.TotalElevation, x.Summits, x.AscentsPlayed, viewerId is { } v && v == x.PlayerId))
            .ToList();

        OverallLeaderboardEntry? caller = null;
        if (viewerId is { } vid)
        {
            var found = ranked.FirstOrDefault(x => x.PlayerId == vid);
            if (found is not null)
            {
                caller = new OverallLeaderboardEntry(
                    found.Rank, found.DisplayName, found.TotalElevation, found.Summits, found.AscentsPlayed, true);
            }
        }

        return new OverallLeaderboardResponse(top, caller);
    }

    public async Task ResetSessionAsync(Guid playerId, int puzzleNumber)
    {
        await using var conn = await db.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "DELETE FROM sessions WHERE player_id = $1 AND puzzle_number = $2;", conn);
        cmd.Parameters.AddWithValue(playerId);
        cmd.Parameters.AddWithValue(puzzleNumber);
        await cmd.ExecuteNonQueryAsync();
        cache.Remove(OverallBoardCacheKey);
    }

    public async Task<MeProfileResponse> GetMeProfileAsync(Guid playerId, DateOnly today)
    {
        await using var conn = await db.OpenConnectionAsync();

        var displayName = PlayerAuth.DefaultDisplayName(playerId);
        var hasRecovery = false;
        await using (var pCmd = new NpgsqlCommand(
            "SELECT display_name, recovery_hash IS NOT NULL FROM players WHERE id = $1;", conn))
        {
            pCmd.Parameters.AddWithValue(playerId);
            await using var r = await pCmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                if (!r.IsDBNull(0)) displayName = r.GetString(0);
                hasRecovery = r.GetBoolean(1);
            }
        }

        var totalElevation = 0;
        var summitCount = 0;
        var summitDates = new List<DateOnly>();

        await using (var sCmd = new NpgsqlCommand("""
            SELECT s.altitude, s.summited, p.publish_date
            FROM sessions s
            JOIN puzzles p ON p.number = s.puzzle_number
            WHERE s.player_id = $1
            ORDER BY p.publish_date DESC;
            """, conn))
        {
            sCmd.Parameters.AddWithValue(playerId);
            await using var r = await sCmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                totalElevation += r.GetInt32(0);
                if (r.GetBoolean(1))
                {
                    summitCount++;
                    summitDates.Add(r.GetFieldValue<DateOnly>(2));
                }
            }
        }

        var (currentStreak, bestStreak) = ComputeStreaks(summitDates, today);
        return new MeProfileResponse(displayName, hasRecovery, currentStreak, bestStreak, totalElevation, summitCount);
    }

    public async Task<HistoryResponse> GetHistoryAsync(Guid playerId, DateOnly revealCutoff, int? beforeNumber, int limit)
    {
        var capped = Math.Clamp(limit, 1, 50);
        await using var conn = await db.OpenConnectionAsync();

        // Fetch limit + 1 so nextBefore never emits a trailing empty page.
        await using var cmd = new NpgsqlCommand("""
            SELECT
                p.number,
                p.publish_date,
                s.altitude,
                s.summited,
                s.gave_up,
                GREATEST(s.glyph_checks, (SELECT COUNT(*)::int FROM events e WHERE e.session_id = s.id AND e.kind = 'glyphs')) AS glyph_checks,
                (SELECT COUNT(*)::int FROM events e WHERE e.session_id = s.id AND e.kind = 'answer' AND COALESCE((e.payload->>'solved')::boolean, false) = false) AS wrong_answers,
                s.solve_ms,
                CASE WHEN p.publish_date < $2 AND (s.summited OR s.gave_up) THEN p.heard ELSE NULL END AS revealed_heard,
                CASE WHEN p.publish_date < $2 AND (s.summited OR s.gave_up) THEN p.answer ELSE NULL END AS revealed_answer
            FROM sessions s
            JOIN puzzles p ON p.number = s.puzzle_number
            WHERE s.player_id = $1
              AND ($3::int IS NULL OR p.number < $3)
            ORDER BY p.number DESC
            LIMIT $4;
            """, conn);

        cmd.Parameters.AddWithValue(playerId);
        cmd.Parameters.AddWithValue(revealCutoff);
        cmd.Parameters.AddWithValue((object?)beforeNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue(capped + 1);

        var rows = new List<HistoryEntry>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            rows.Add(new HistoryEntry(
                r.GetInt32(0),
                r.GetFieldValue<DateOnly>(1).ToString("yyyy-MM-dd"),
                r.GetInt32(2),
                r.GetBoolean(3),
                r.GetBoolean(4),
                r.GetInt32(5),
                r.GetInt32(6),
                r.IsDBNull(7) ? null : r.GetInt32(7),
                r.IsDBNull(8) ? null : r.GetString(8),
                r.IsDBNull(9) ? null : r.GetString(9)
            ));
        }

        var hasMore = rows.Count > capped;
        var page = hasMore ? rows.Take(capped).ToList() : rows;
        int? nextBefore = hasMore ? page[^1].Number : null;
        return new HistoryResponse(page, nextBefore);
    }

    public async Task<ArchiveRevealResponse?> GetArchiveRevealAsync(int puzzleNumber, DateOnly revealCutoff, Guid? viewerId)
    {
        // Gate archive reveal on the caller having a completed session (summited or gave_up)
        // so past puzzle answers cannot be fetched unplayed to farm past or overall leaderboards.
        if (viewerId is not { } vid)
            return null;

        await using var conn = await db.OpenConnectionAsync();

        // Enforce both revealCutoff and completed caller session directly in SQL.
        PuzzleRecord? puzzle = null;
        int? yourAlt = null;
        bool? yourSummited = null;
        await using (var pCmd = new NpgsqlCommand("""
            SELECT p.number, p.publish_date, p.heard, p.answer, p.accepted, p.clip_id, s.altitude, s.summited
            FROM puzzles p
            JOIN sessions s ON s.puzzle_number = p.number AND s.player_id = $3
            WHERE p.number = $1
              AND p.publish_date < $2
              AND (s.summited = true OR s.gave_up = true);
            """, conn))
        {
            pCmd.Parameters.AddWithValue(puzzleNumber);
            pCmd.Parameters.AddWithValue(revealCutoff);
            pCmd.Parameters.AddWithValue(vid);
            await using var r = await pCmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return null;

            puzzle = new PuzzleRecord(
                r.GetInt32(0),
                r.GetFieldValue<DateOnly>(1),
                r.GetString(2),
                r.GetString(3),
                r.GetFieldValue<string[]>(4),
                r.GetString(5),
                []
            );
            yourAlt = r.GetInt32(6);
            yourSummited = r.GetBoolean(7);
        }

        var slots = await LoadSlotsAsync(conn, puzzleNumber);

        // Cache community stats per puzzle for 60s to avoid repeated PERCENTILE_CONT scans.
        var stats = await cache.GetOrCreateAsync($"archive-stats:{puzzleNumber}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60);
            await using var statCmd = new NpgsqlCommand("""
                SELECT
                    COUNT(*)::int,
                    COALESCE(100.0 * COUNT(*) FILTER (WHERE summited) / NULLIF(COUNT(*), 0), 0)::double precision,
                    PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY altitude)::int
                FROM sessions
                WHERE puzzle_number = $1;
                """, conn);
            statCmd.Parameters.AddWithValue(puzzleNumber);
            await using var r = await statCmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                return new ArchiveStats(
                    r.GetInt32(0),
                    Math.Round(r.GetDouble(1), 1),
                    r.IsDBNull(2) ? null : r.GetInt32(2)
                );
            }
            return new ArchiveStats(0, 0.0, null);
        }) ?? new ArchiveStats(0, 0.0, null);

        return new ArchiveRevealResponse(
            puzzle.Number,
            puzzle.PublishDate.ToString("yyyy-MM-dd"),
            puzzle.Heard,
            puzzle.Answer,
            $"/audio/{puzzle.ClipId}.m4a",
            slots,
            stats.TotalPlayers,
            stats.SummitPercent,
            stats.MedianAltitude,
            yourAlt,
            yourSummited
        );
    }

    public static (int CurrentStreak, int BestStreak) ComputeStreaks(IReadOnlyList<DateOnly> summitDates, DateOnly today)
    {
        if (summitDates.Count == 0) return (0, 0);
        var distinct = summitDates.Distinct().OrderByDescending(d => d).ToList();

        var best = 1;
        var run = 1;
        for (var i = 1; i < distinct.Count; i++)
        {
            if (distinct[i - 1].AddDays(-1) == distinct[i])
            {
                run++;
                if (run > best) best = run;
            }
            else
            {
                run = 1;
            }
        }

        var current = 0;
        if (distinct[0] == today || distinct[0] == today.AddDays(-1))
        {
            current = 1;
            for (var i = 1; i < distinct.Count; i++)
            {
                if (distinct[i - 1].AddDays(-1) == distinct[i]) current++;
                else break;
            }
        }

        return (current, best);
    }

    private static async Task<PuzzleRecord?> LoadPuzzleAsync(NpgsqlConnection conn, int number)
    {
        PuzzleRecord? header = null;
        await using (var cmd = new NpgsqlCommand("""
            SELECT number, publish_date, heard, answer, accepted, clip_id
            FROM puzzles
            WHERE number = $1;
            """, conn))
        {
            cmd.Parameters.AddWithValue(number);
            await using var r = await cmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return null;

            header = new PuzzleRecord(
                r.GetInt32(0),
                r.GetFieldValue<DateOnly>(1),
                r.GetString(2),
                r.GetString(3),
                r.GetFieldValue<string[]>(4),
                r.GetString(5),
                []
            );
        }

        var slots = await LoadSlotsAsync(conn, number);
        return header with { Slots = slots };
    }

    private static async Task<IReadOnlyList<PuzzleSlot>> LoadSlotsAsync(NpgsqlConnection conn, int puzzleNumber)
    {
        var slots = new List<PuzzleSlot>();
        await using var cmd = new NpgsqlCommand("""
            SELECT onset, nucleus, coda, rhythm, contour
            FROM puzzle_slots
            WHERE puzzle_number = $1
            ORDER BY idx ASC;
            """, conn);
        cmd.Parameters.AddWithValue(puzzleNumber);
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            slots.Add(new PuzzleSlot(
                r.IsDBNull(0) ? null : r.GetString(0),
                r.GetString(1),
                r.IsDBNull(2) ? null : r.GetString(2),
                r.GetString(3),
                r.GetFloat(4)
            ));
        }
        return slots;
    }

    private static async Task<SessionRow?> FindSessionAsync(
        NpgsqlConnection conn,
        Guid playerId,
        int puzzleNumber,
        NpgsqlTransaction? tx = null,
        bool forUpdate = false)
    {
        var suffix = forUpdate ? " FOR UPDATE" : "";
        await using var cmd = new NpgsqlCommand($"""
            SELECT id, started_at, summited, gave_up, altitude, glyph_checks, listens, scoring_version,
                   GREATEST(0, (EXTRACT(EPOCH FROM (now() - started_at)) * 1000)::bigint) AS elapsed_ms
            FROM sessions
            WHERE player_id = $1 AND puzzle_number = $2{suffix};
            """, conn, tx);
        cmd.Parameters.AddWithValue(playerId);
        cmd.Parameters.AddWithValue(puzzleNumber);
        await using var r = await cmd.ExecuteReaderAsync();
        if (!await r.ReadAsync()) return null;
        return new SessionRow(r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1), r.GetBoolean(2), r.GetBoolean(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt64(8));
    }

    private static async Task<SessionRow> EnsureSessionAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid playerId,
        int puzzleNumber,
        bool forUpdate = false)
    {
        var newId = Guid.NewGuid();
        await using (var ins = new NpgsqlCommand("""
            INSERT INTO sessions (id, player_id, puzzle_number, scoring_version)
            VALUES ($1, $2, $3, $4)
            ON CONFLICT (player_id, puzzle_number) DO NOTHING;
            """, conn, tx))
        {
            ins.Parameters.AddWithValue(newId);
            ins.Parameters.AddWithValue(playerId);
            ins.Parameters.AddWithValue(puzzleNumber);
            ins.Parameters.AddWithValue(AltitudeCalculator.CurrentVersion);
            await ins.ExecuteNonQueryAsync();
        }

        var suffix = forUpdate ? " FOR UPDATE" : "";
        await using var sel = new NpgsqlCommand($"""
            SELECT id, started_at, summited, gave_up, altitude, glyph_checks, listens, scoring_version,
                   GREATEST(0, (EXTRACT(EPOCH FROM (now() - started_at)) * 1000)::bigint) AS elapsed_ms
            FROM sessions
            WHERE player_id = $1 AND puzzle_number = $2{suffix};
            """, conn, tx);
        sel.Parameters.AddWithValue(playerId);
        sel.Parameters.AddWithValue(puzzleNumber);
        await using var r = await sel.ExecuteReaderAsync();
        await r.ReadAsync();
        return new SessionRow(r.GetGuid(0), r.GetFieldValue<DateTimeOffset>(1), r.GetBoolean(2), r.GetBoolean(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetInt32(7), r.GetInt64(8));
    }

    private static async Task InsertEventAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        Guid sessionId,
        string kind,
        string payloadJson,
        int altitudeAfter)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO events (session_id, kind, payload, altitude_after)
            VALUES ($1, $2, $3, $4);
            """, conn, tx);
        cmd.Parameters.AddWithValue(sessionId);
        cmd.Parameters.AddWithValue(kind);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = payloadJson });
        cmd.Parameters.AddWithValue(altitudeAfter);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<ReplayedSession> ReplaySessionEventsAsync(
        NpgsqlConnection conn,
        Guid sessionId,
        PuzzleRecord puzzle,
        NpgsqlTransaction? tx = null)
    {
        var preChecks = new List<IReadOnlyList<SlotFeedback>>();
        var allFeedback = new List<IReadOnlyList<SlotFeedback>>();
        var distinctGlyphInputs = new HashSet<string>(StringComparer.Ordinal);
        var distinctWrongAnswers = new HashSet<string>(StringComparer.Ordinal);
        IReadOnlyList<SlotInput>? lastSlots = null;
        var totalChecks = 0;
        var evals = new List<AnswerEvaluation>();
        var responses = new List<AnswerResponse>();
        var finished = false;

        await using var cmd = new NpgsqlCommand("""
            SELECT kind, payload::text, altitude_after
            FROM events
            WHERE session_id = $1 AND kind IN ('glyphs', 'answer', 'give_up')
            ORDER BY id ASC;
            """, conn, tx);
        cmd.Parameters.AddWithValue(sessionId);

        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            var kind = r.GetString(0);
            var payload = r.GetString(1);
            var altAfter = r.GetInt32(2);

            if (kind == "glyphs")
            {
                totalChecks++;
                var stored = JsonSerializer.Deserialize<StoredGlyphPayload>(payload, JsonOpts);
                if (stored?.Feedback is not null)
                {
                    allFeedback.Add(stored.Feedback);
                    if (!finished) preChecks.Add(stored.Feedback);
                }
                if (stored?.Input is not null)
                {
                    lastSlots = stored.Input;
                    if (!finished) distinctGlyphInputs.Add(AltitudeCalculator.GlyphInputSignature(stored.Input));
                }
            }
            else if (kind == "answer")
            {
                var stored = JsonSerializer.Deserialize<StoredAnswerPayload>(payload, JsonOpts);
                if (stored is not null)
                {
                    evals.Add(new AnswerEvaluation(stored.Solved, stored.Words, stored.TargetWordCount));
                    responses.Add(new AnswerResponse(
                        stored.Solved,
                        stored.Words,
                        stored.TargetWordCount,
                        altAfter,
                        stored.Solved ? puzzle.Heard : null,
                        stored.Solved ? puzzle.Answer : null
                    ));
                    if (!stored.Solved && !finished)
                    {
                        var norm = AnswerMatcher.Normalize(stored.Text);
                        if (!string.IsNullOrEmpty(norm))
                            distinctWrongAnswers.Add(norm);
                    }
                    if (stored.Solved) finished = true;
                }
            }
            else if (kind == "give_up")
            {
                finished = true;
            }
        }

        var recentHistory = allFeedback.Count > MaxSnapshotGlyphHistory
            ? allFeedback.Skip(allFeedback.Count - MaxSnapshotGlyphHistory).ToList()
            : allFeedback;
        return new ReplayedSession(
            preChecks,
            recentHistory,
            lastSlots,
            totalChecks,
            evals,
            responses,
            distinctGlyphInputs,
            distinctWrongAnswers);
    }

    private sealed record SessionRow(Guid Id, DateTimeOffset StartedAt, bool Summited, bool GaveUp, int Altitude, int GlyphChecks, int Listens, int ScoringVersion, long ElapsedMs);
    private sealed record CachedOverallRow(int Rank, Guid PlayerId, string DisplayName, int TotalElevation, int Summits, int AscentsPlayed);
    private sealed record ArchiveStats(int TotalPlayers, double SummitPercent, int? MedianAltitude);
    private sealed record StoredGlyphPayload(IReadOnlyList<SlotInput>? Input, IReadOnlyList<SlotFeedback> Feedback);
    private sealed record StoredAnswerPayload(string Text, bool Solved, IReadOnlyList<WordFeedback> Words, int TargetWordCount);
    private sealed record ReplayedSession(
        IReadOnlyList<IReadOnlyList<SlotFeedback>> PreSummitGlyphChecks,
        IReadOnlyList<IReadOnlyList<SlotFeedback>> AllGlyphFeedback,
        IReadOnlyList<SlotInput>? LastSlots,
        int TotalGlyphChecks,
        IReadOnlyList<AnswerEvaluation> AnswerEvals,
        IReadOnlyList<AnswerResponse> Answers,
        IReadOnlySet<string> DistinctGlyphInputs,
        IReadOnlySet<string> DistinctWrongAnswers
    );
}
