using GravirGlyph.Api.Glyphs;
using GravirGlyph.Api.Players;
using GravirGlyph.Api.Puzzles;

namespace GravirGlyph.Api.Db;

public sealed record HealthResponse(string Status, int PuzzlesLoaded, string Storage, bool LocalAdmin = false);
public sealed record PuzzleSummary(int Number, string Date);

public sealed record PlayerProfile(Guid Id, string DisplayName, bool HasRecoveryCode);
public sealed record RecoveryCodeResponse(string Code);
public sealed record RestoreRequest(string? Code);
public sealed record DisplayNameRequest(string? DisplayName);

public sealed record SessionSnapshot(
    int Altitude,
    bool Summited,
    bool GaveUp,
    int GlyphChecks,
    IReadOnlyList<IReadOnlyList<SlotFeedback>> GlyphHistory,
    IReadOnlyList<SlotInput>? LastSlots,
    IReadOnlyList<AnswerResponse> Answers,
    string? Heard,
    string? Answer
);

public sealed record TodayPuzzleResponse(
    int Number,
    string Date,
    string ClipUrl,
    int SlotCount,
    int MaxAltitude,
    IReadOnlyList<string> Rhythm,
    IReadOnlyList<double> Contour,
    SessionSnapshot? Session
);

public sealed record GlyphSubmissionRequest(IReadOnlyList<SlotInput>? Slots);
public sealed record GlyphSubmissionResponse(
    IReadOnlyList<SlotFeedback> Slots,
    bool AllSolved,
    int Altitude
);

public sealed record AnswerRequest(string? Text);
public sealed record AnswerResponse(
    bool Solved,
    IReadOnlyList<WordFeedback> Words,
    int TargetWordCount,
    int Altitude,
    string? Heard,
    string? Answer
);

public sealed record GiveUpResponse(int Altitude, string Heard, string Answer);
public sealed record GiveUpAttemptResult(bool Allowed, GiveUpResponse? Response, string? Error);

public sealed record LeaderboardEntry(int Rank, string DisplayName, int Altitude, int? SolveMs, bool IsYou, bool Summited = true);
public sealed record LeaderboardResponse(
    int PuzzleNumber,
    IReadOnlyList<LeaderboardEntry> Top,
    LeaderboardEntry? Caller
);

public sealed record OverallLeaderboardEntry(
    int Rank,
    string DisplayName,
    int TotalElevation,
    int Summits,
    int AscentsPlayed,
    bool IsYou
);
public sealed record OverallLeaderboardResponse(
    IReadOnlyList<OverallLeaderboardEntry> Top,
    OverallLeaderboardEntry? Caller
);

public sealed record AdminPuzzlePreview(
    int Number,
    string Date,
    string Heard,
    string Answer,
    IReadOnlyList<string> Accepted,
    IReadOnlyList<PuzzleSlot> Slots
);

public sealed record MeProfileResponse(
    string DisplayName,
    bool HasRecoveryCode,
    int CurrentStreak,
    int BestStreak,
    int TotalElevation,
    int SummitCount
);

public sealed record HistoryEntry(
    int Number,
    string Date,
    int Altitude,
    bool Summited,
    bool GaveUp,
    int GlyphChecks,
    int WrongAnswers,
    int? SolveMs,
    string? Heard,
    string? Answer
);

public sealed record HistoryResponse(IReadOnlyList<HistoryEntry> Entries, int? NextBefore);

public sealed record ArchiveRevealResponse(
    int Number,
    string Date,
    string Heard,
    string Answer,
    string ClipUrl,
    IReadOnlyList<PuzzleSlot> Slots,
    int TotalPlayers,
    double SummitPercent,
    int? MedianAltitude,
    int? YourAltitude,
    bool? YourSummited
);

public interface IGameRepo
{
    string StorageKind { get; }
    Task<int> GetPuzzleCountAsync();
    Task<IReadOnlyList<PuzzleSummary>> ListAvailablePuzzlesAsync(DateOnly day, bool allowFuture);
    Task<PuzzleRecord?> GetPuzzleForDateAsync(DateOnly day);
    Task<PuzzleRecord?> GetPuzzleByNumberAsync(int number, DateOnly day, bool allowFuture);

    Task<PlayerProfile> EnsurePlayerAsync(Guid? existingId);
    Task<PlayerProfile?> FindPlayerAsync(Guid playerId);
    Task<string> IssueRecoveryCodeAsync(Guid playerId);
    Task<Guid?> RestorePlayerByRecoveryCodeAsync(string code);
    Task<DisplayNameResult> SetDisplayNameAsync(Guid playerId, string displayName);

    Task<SessionSnapshot> GetSessionSnapshotAsync(Guid playerId, PuzzleRecord puzzle);
    Task RecordListenAsync(Guid playerId, PuzzleRecord puzzle);
    Task<GlyphSubmissionResponse> SubmitGlyphsAsync(Guid playerId, PuzzleRecord puzzle, IReadOnlyList<SlotInput> slots, GlyphSet glyphSet);
    Task<AnswerResponse> SubmitAnswerAsync(Guid playerId, PuzzleRecord puzzle, string text);
    Task<GiveUpAttemptResult> GiveUpAsync(Guid playerId, PuzzleRecord puzzle);

    Task<LeaderboardResponse> GetLeaderboardAsync(int puzzleNumber, Guid? viewerId);
    Task<OverallLeaderboardResponse> GetOverallLeaderboardAsync(Guid? viewerId);
    Task<MeProfileResponse> GetMeProfileAsync(Guid playerId, DateOnly today);
    Task<HistoryResponse> GetHistoryAsync(Guid playerId, DateOnly today, int? beforeNumber, int limit);
    Task<ArchiveRevealResponse?> GetArchiveRevealAsync(int puzzleNumber, DateOnly today, Guid? viewerId);
    Task ResetSessionAsync(Guid playerId, int puzzleNumber);
}
