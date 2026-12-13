CREATE TABLE puzzles (
    number            int PRIMARY KEY,
    publish_date      date UNIQUE NOT NULL,
    heard             text NOT NULL,
    answer            text NOT NULL,
    accepted          text[] NOT NULL,
    clip_id           text NOT NULL,
    glyph_set_version int NOT NULL,
    scoring_version   int NOT NULL,
    created_at        timestamptz NOT NULL DEFAULT now(),
    updated_at        timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE puzzle_slots (
    puzzle_number int NOT NULL REFERENCES puzzles (number) ON DELETE CASCADE,
    idx           smallint NOT NULL,
    onset         text NULL,
    nucleus       text NOT NULL,
    coda          text NULL,
    rhythm        text NOT NULL CHECK (rhythm IN ('short', 'long')),
    contour       real NOT NULL,
    PRIMARY KEY (puzzle_number, idx)
);

CREATE TABLE puzzle_hints (
    puzzle_number int NOT NULL REFERENCES puzzles (number) ON DELETE CASCADE,
    kind          text NOT NULL CHECK (kind IN ('cadran', 'sonogramme', 'oscillo')),
    clip_id       text NOT NULL,
    slot_idx      smallint NULL,
    PRIMARY KEY (puzzle_number, kind)
);

CREATE TABLE players (
    id            uuid PRIMARY KEY,
    display_name  text NULL,
    recovery_hash bytea NULL,
    created_at    timestamptz NOT NULL DEFAULT now()
);

CREATE UNIQUE INDEX players_display_name_ci
    ON players (lower(display_name))
    WHERE display_name IS NOT NULL;

CREATE UNIQUE INDEX players_recovery_hash_uq
    ON players (recovery_hash)
    WHERE recovery_hash IS NOT NULL;

CREATE TABLE sessions (
    id            uuid PRIMARY KEY,
    player_id     uuid NOT NULL REFERENCES players (id) ON DELETE CASCADE,
    puzzle_number int NOT NULL REFERENCES puzzles (number) ON DELETE CASCADE,
    started_at    timestamptz NOT NULL DEFAULT now(),
    ended_at      timestamptz NULL,
    summited      boolean NOT NULL DEFAULT false,
    gave_up       boolean NOT NULL DEFAULT false,
    altitude      int NOT NULL DEFAULT 0,
    UNIQUE (player_id, puzzle_number)
);

CREATE TABLE events (
    id             bigserial PRIMARY KEY,
    session_id     uuid NOT NULL REFERENCES sessions (id) ON DELETE CASCADE,
    kind           text NOT NULL CHECK (kind IN ('listen', 'glyphs', 'hint', 'answer', 'give_up')),
    payload        jsonb NOT NULL,
    altitude_after int NOT NULL,
    at             timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX events_session_id_idx ON events (session_id, id);

CREATE TABLE scores (
    session_id    uuid PRIMARY KEY REFERENCES sessions (id) ON DELETE CASCADE,
    puzzle_number int NOT NULL REFERENCES puzzles (number) ON DELETE CASCADE,
    player_id     uuid NOT NULL REFERENCES players (id) ON DELETE CASCADE,
    altitude      int NOT NULL,
    solve_ms      int NULL
);

CREATE INDEX scores_board_idx
    ON scores (puzzle_number, altitude DESC, solve_ms ASC NULLS LAST);

CREATE TABLE import_audit (
    id            bigserial PRIMARY KEY,
    puzzle_number int NOT NULL,
    note          text NOT NULL,
    at            timestamptz NOT NULL DEFAULT now()
);
