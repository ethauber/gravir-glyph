-- Backwards-compatible indexes for per-ascent leaderboards (summits + give-ups)
-- and the overall cumulative elevation leaderboard.
-- Existing scoring_version = 1 sessions remain untouched and valid.

DROP INDEX IF EXISTS sessions_leaderboard_idx;

CREATE INDEX IF NOT EXISTS sessions_completed_leaderboard_idx
    ON sessions (puzzle_number, altitude DESC, summited DESC, solve_ms ASC NULLS LAST)
    WHERE summited = true OR gave_up = true;

CREATE INDEX IF NOT EXISTS sessions_overall_leaderboard_idx
    ON sessions (player_id)
    INCLUDE (altitude, summited, solve_ms)
    WHERE summited = true OR gave_up = true;
