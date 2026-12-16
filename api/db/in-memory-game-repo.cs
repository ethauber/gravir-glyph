using System.Collections.Concurrent;
using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Players;
using GravirGlyph.Api.Puzzles;
using GravirGlyph.Api.Scoring;

namespace GravirGlyph.Api.Db;

/// <summary>
/// Lightweight in-memory fallback used only when ConnectionStrings__Db is omitted (local dev without Postgres).
/// Production / Docker Compose always runs PostgresGameRepo.
/// </summary>
public sealed class InMemoryGameRepo(PuzzleStore store) : IGameRepo
{
    private readonly ConcurrentDictionary<Guid, PlayerState> _players = new();
    private readonly ConcurrentDictionary<(Guid PlayerId, int PuzzleNumber), SessionState> _sessions = new();

    public string StorageKind => "memory";

    public Task<int> GetPuzzleCountAsync() => Task.FromResult(store.Count);

    public Task<IReadOnlyList<PuzzleSummary>> ListAvailablePuzzlesAsync(DateOnly day, bool allowFuture) =>
        Task.FromResult<IReadOnlyList<PuzzleSummary>>(
            store.GetAvailable(day, allowFuture)
                .Select(p => new PuzzleSummary(p.Number, p.PublishDate.ToString("yyyy-MM-dd")))
                .ToList()
        );

    public Task<PuzzleRecord?> GetPuzzleForDateAsync(DateOnly day) =>
        Task.FromResult(store.GetForDate(day));

    public Task<PuzzleRecord?> GetPuzzleByNumberAsync(int number, DateOnly day, bool allowFuture) =>
        Task.FromResult(store.GetByNumber(number, day, allowFuture));

    public Task<PlayerProfile?> FindPlayerAsync(Guid playerId)
    {
        if (!_players.TryGetValue(playerId, out var existing))
            return Task.FromResult<PlayerProfile?>(null);
        return Task.FromResult<PlayerProfile?>(new PlayerProfile(
            playerId,
            existing.DisplayName ?? PlayerAuth.DefaultDisplayName(playerId),
            existing.RecoveryHash is not null));
    }

    public Task<PlayerProfile> EnsurePlayerAsync(Guid? existingId)
    {
        if (existingId is { } id && _players.TryGetValue(id, out var existing))
            return Task.FromResult(new PlayerProfile(id, existing.DisplayName ?? PlayerAuth.DefaultDisplayName(id), existing.RecoveryHash is not null));

        var newId = Guid.NewGuid();
        var created = new PlayerState(newId);
        _players[newId] = created;
        return Task.FromResult(new PlayerProfile(newId, PlayerAuth.DefaultDisplayName(newId), false));
    }

    public Task<string> IssueRecoveryCodeAsync(Guid playerId)
    {
        var player = _players.GetOrAdd(playerId, id => new PlayerState(id));
        var code = PlayerAuth.GenerateRecoveryCode();
        player.RecoveryHash = PlayerAuth.HashRecoveryCode(code);
        return Task.FromResult(code);
    }

    public Task<Guid?> RestorePlayerByRecoveryCodeAsync(string code)
    {
        var hash = PlayerAuth.HashRecoveryCode(code);
        var match = _players.Values.FirstOrDefault(p => p.RecoveryHash is not null && p.RecoveryHash.SequenceEqual(hash));
        return Task.FromResult(match?.Id);
    }

    public Task<DisplayNameResult> SetDisplayNameAsync(Guid playerId, string displayName)
    {
        var check = PlayerAuth.ValidateDisplayName(displayName);
        if (check.Status != DisplayNameStatus.Ok || check.Normalized is null)
            return Task.FromResult(check);

        var taken = _players.Values.Any(p =>
            p.Id != playerId &&
            p.DisplayName is not null &&
            string.Equals(p.DisplayName, check.Normalized, StringComparison.OrdinalIgnoreCase));
        if (taken)
            return Task.FromResult(new DisplayNameResult(DisplayNameStatus.Taken, Error: "That display name is already taken."));

        var player = _players.GetOrAdd(playerId, id => new PlayerState(id));
        player.DisplayName = check.Normalized;
        return Task.FromResult(check);
    }

    public Task<SessionSnapshot> GetSessionSnapshotAsync(Guid playerId, PuzzleRecord puzzle)
    {
        if (!_sessions.TryGetValue((playerId, puzzle.Number), out var s))
            return Task.FromResult(new SessionSnapshot(0, false, false, 0, [], null, [], null, null));

        lock (s)
        {
            var revealed = s.Summited || s.GaveUp;
            var recentHistory = s.AllGlyphFeedback.Count > PostgresGameRepo.MaxSnapshotGlyphHistory
                ? s.AllGlyphFeedback.Skip(s.AllGlyphFeedback.Count - PostgresGameRepo.MaxSnapshotGlyphHistory).ToList()
                : s.AllGlyphFeedback.ToList();
            return Task.FromResult(new SessionSnapshot(
                s.Altitude,
                s.Summited,
                s.GaveUp,
                s.TotalGlyphChecks,
                recentHistory,
                s.LastSlots,
                s.Answers.ToList(),
                revealed ? puzzle.Heard : null,
                revealed ? puzzle.Answer : null
            ));
        }
    }

    public Task RecordListenAsync(Guid playerId, PuzzleRecord puzzle)
    {
        var s = _sessions.GetOrAdd((playerId, puzzle.Number), _ => new SessionState(puzzle.PublishDate));
        lock (s) { s.Listens++; }
        return Task.CompletedTask;
    }

    public Task<GlyphSubmissionResponse> SubmitGlyphsAsync(
        Guid playerId,
        PuzzleRecord puzzle,
        IReadOnlyList<SlotInput> slots,
        GlyphSet glyphSet)
    {
        var feedback = new List<SlotFeedback>(puzzle.Slots.Count);
        for (var i = 0; i < puzzle.Slots.Count; i++)
        {
            var t = puzzle.Slots[i];
            feedback.Add(glyphSet.EvaluateSlot(i, t.Onset, t.Nucleus, t.Coda, slots[i]));
        }

        var s = _sessions.GetOrAdd((playerId, puzzle.Number), _ => new SessionState(puzzle.PublishDate));
        lock (s)
        {
            s.LastSlots = slots.ToList();
            if (!s.Summited && !s.GaveUp)
            {
                s.TotalGlyphChecks++;
                if (s.AllGlyphFeedback.Count < PostgresGameRepo.MaxStoredGlyphEvents)
                {
                    s.AllGlyphFeedback.Add(feedback);
                    s.PreSummitGlyphChecks.Add(feedback);
                }
                else
                {
                    s.AllGlyphFeedback[^1] = feedback;
                    s.PreSummitGlyphChecks[^1] = feedback;
                }
                s.Altitude = Math.Max(s.Altitude, AltitudeCalculator.Compute(puzzle.Slots.Count, s.PreSummitGlyphChecks, s.AnswerEvals));
            }
            return Task.FromResult(new GlyphSubmissionResponse(feedback, feedback.All(f => f.Solved), s.Altitude));
        }
    }

    public Task<AnswerResponse> SubmitAnswerAsync(Guid playerId, PuzzleRecord puzzle, string text)
    {
        var eval = AnswerMatcher.Evaluate(text, puzzle.Answer, puzzle.Accepted);
        var s = _sessions.GetOrAdd((playerId, puzzle.Number), _ => new SessionState(puzzle.PublishDate));
        lock (s)
        {
            if (s.Summited || s.GaveUp)
            {
                return Task.FromResult(new AnswerResponse(
                    s.Summited,
                    eval.Words,
                    eval.TargetWordCount,
                    s.Altitude,
                    puzzle.Heard,
                    puzzle.Answer
                ));
            }

            s.AnswerEvals.Add(eval);
            s.Altitude = Math.Max(s.Altitude, AltitudeCalculator.Compute(puzzle.Slots.Count, s.PreSummitGlyphChecks, s.AnswerEvals));
            var resp = new AnswerResponse(
                eval.Solved,
                eval.Words,
                eval.TargetWordCount,
                s.Altitude,
                eval.Solved ? puzzle.Heard : null,
                eval.Solved ? puzzle.Answer : null
            );
            s.Answers.Add(resp);

            if (eval.Solved)
            {
                s.Summited = true;
                s.SolveMs = (int)Math.Clamp((DateTimeOffset.UtcNow - s.StartedAt).TotalMilliseconds, 0, int.MaxValue);
            }

            return Task.FromResult(resp);
        }
    }

    public Task<GiveUpAttemptResult> GiveUpAsync(Guid playerId, PuzzleRecord puzzle)
    {
        if (!_sessions.TryGetValue((playerId, puzzle.Number), out var s))
            return Task.FromResult(new GiveUpAttemptResult(false, null, "Make at least one guess or sound check before giving up."));

        lock (s)
        {
            if (!s.Summited && !s.GaveUp)
            {
                if (s.TotalGlyphChecks == 0 && s.AnswerEvals.Count == 0)
                    return Task.FromResult(new GiveUpAttemptResult(false, null, "Make at least one guess or sound check before giving up."));
                s.GaveUp = true;
            }
            return Task.FromResult(new GiveUpAttemptResult(true, new GiveUpResponse(s.Altitude, puzzle.Heard, puzzle.Answer), null));
        }
    }

    public Task<LeaderboardResponse> GetLeaderboardAsync(int puzzleNumber, Guid? viewerId)
    {
        var rows = _sessions
            .Where(kv => kv.Key.PuzzleNumber == puzzleNumber && kv.Value.Summited)
            .Select(kv =>
            {
                var pid = kv.Key.PlayerId;
                var name = _players.TryGetValue(pid, out var p) && p.DisplayName is not null
                    ? p.DisplayName
                    : PlayerAuth.DefaultDisplayName(pid);
                return (pid, name, kv.Value.Altitude, kv.Value.SolveMs);
            })
            .OrderByDescending(x => x.Altitude)
            .ThenBy(x => x.SolveMs ?? int.MaxValue)
            .Select((x, idx) => new LeaderboardEntry(idx + 1, x.name, x.Altitude, x.SolveMs, viewerId is { } v && v == x.pid))
            .ToList();

        var top = rows.Take(20).ToList();
        var caller = viewerId is { } vid ? rows.FirstOrDefault(r => r.IsYou) : null;
        return Task.FromResult(new LeaderboardResponse(puzzleNumber, top, caller));
    }

    public Task<MeProfileResponse> GetMeProfileAsync(Guid playerId, DateOnly today)
    {
        var p = _players.GetOrAdd(playerId, id => new PlayerState(id));
        var mine = _sessions.Where(kv => kv.Key.PlayerId == playerId).Select(kv => kv.Value).ToList();
        var total = mine.Sum(s => s.Altitude);
        var summits = mine.Where(s => s.Summited).Select(s => s.PublishDate).ToList();
        var (cur, best) = PostgresGameRepo.ComputeStreaks(summits, today);
        return Task.FromResult(new MeProfileResponse(
            p.DisplayName ?? PlayerAuth.DefaultDisplayName(playerId),
            p.RecoveryHash is not null,
            cur,
            best,
            total,
            summits.Count
        ));
    }

    public Task<HistoryResponse> GetHistoryAsync(Guid playerId, DateOnly today, int? beforeNumber, int limit)
    {
        var capped = Math.Clamp(limit, 1, 50);
        var rows = _sessions
            .Where(kv => kv.Key.PlayerId == playerId && (beforeNumber is null || kv.Key.PuzzleNumber < beforeNumber))
            .OrderByDescending(kv => kv.Key.PuzzleNumber)
            .Take(capped + 1)
            .Select(kv =>
            {
                var p = store.GetByNumber(kv.Key.PuzzleNumber, today, allowFuture: true);
                var s = kv.Value;
                var isPast = p is not null && p.PublishDate < today;
                return new HistoryEntry(
                    kv.Key.PuzzleNumber,
                    (p?.PublishDate ?? s.PublishDate).ToString("yyyy-MM-dd"),
                    s.Altitude,
                    s.Summited,
                    s.GaveUp,
                    s.TotalGlyphChecks,
                    s.AnswerEvals.Count(e => !e.Solved),
                    s.SolveMs,
                    isPast ? p!.Heard : null,
                    isPast ? p!.Answer : null
                );
            })
            .ToList();

        var hasMore = rows.Count > capped;
        var page = hasMore ? rows.Take(capped).ToList() : rows;
        int? nextBefore = hasMore ? page[^1].Number : null;
        return Task.FromResult(new HistoryResponse(page, nextBefore));
    }

    public Task<ArchiveRevealResponse?> GetArchiveRevealAsync(int puzzleNumber, DateOnly today, Guid? viewerId)
    {
        var puzzle = store.GetByNumber(puzzleNumber, today, allowFuture: true);
        if (puzzle is null || puzzle.PublishDate >= today)
            return Task.FromResult<ArchiveRevealResponse?>(null);

        var all = _sessions.Where(kv => kv.Key.PuzzleNumber == puzzleNumber).Select(kv => kv.Value).ToList();
        var total = all.Count;
        var pct = total == 0 ? 0.0 : Math.Round(100.0 * all.Count(s => s.Summited) / total, 1);
        int? median = null;
        if (total > 0)
        {
            var sorted = all.Select(s => s.Altitude).OrderBy(a => a).ToList();
            median = sorted[sorted.Count / 2];
        }

        int? yourAlt = null;
        bool? yourSummited = null;
        if (viewerId is { } vid && _sessions.TryGetValue((vid, puzzleNumber), out var own))
        {
            yourAlt = own.Altitude;
            yourSummited = own.Summited;
        }

        return Task.FromResult<ArchiveRevealResponse?>(new ArchiveRevealResponse(
            puzzle.Number,
            puzzle.PublishDate.ToString("yyyy-MM-dd"),
            puzzle.Heard,
            puzzle.Answer,
            $"/audio/{puzzle.ClipId}.m4a",
            puzzle.Slots,
            total,
            pct,
            median,
            yourAlt,
            yourSummited
        ));
    }

    private sealed class PlayerState(Guid id)
    {
        public Guid Id { get; } = id;
        public string? DisplayName { get; set; }
        public byte[]? RecoveryHash { get; set; }
    }

    private sealed class SessionState(DateOnly publishDate)
    {
        public DateOnly PublishDate { get; } = publishDate;
        public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
        public bool Summited { get; set; }
        public bool GaveUp { get; set; }
        public int Altitude { get; set; }
        public int Listens { get; set; }
        public int TotalGlyphChecks { get; set; }
        public int? SolveMs { get; set; }
        public List<IReadOnlyList<SlotFeedback>> PreSummitGlyphChecks { get; } = [];
        public List<IReadOnlyList<SlotFeedback>> AllGlyphFeedback { get; } = [];
        public IReadOnlyList<SlotInput>? LastSlots { get; set; }
        public List<AnswerEvaluation> AnswerEvals { get; } = [];
        public List<AnswerResponse> Answers { get; } = [];
    }
}
