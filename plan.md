# gravir-glyph — Plan

Daily Franglais listening puzzle on one Hetzner Cloud box (`github.com/ethauber/gravir-glyph`, hosted at `gravir-glyph.audiet.dev`).
Use `gravir-glyph` / `gravir_glyph` everywhere; no `daily-puzzle` references.

---

## 1. Game Design

Each day has one **ascent**: a short audio clip spoken like French whose pronunciation is a homophone of an everyday **English** phrase.
- Example: *« Qu'eau fit, hors thé ? »* `/ko fi ɔʁ te/` → **"Coffee or tea?"**

### Loop (3 steps)
1. **Écoute (Listen):** Play clip + `0.75×` slow mode, backed by a client-decoded scrubbable PCM waveform and clickable `#1..#N` syllable markers.
2. **Transcription (optional Sound Decoder):** Fill each syllable slot (Start consonant, Vowel, optional End consonant) from a shared glyph palette. Unlimited checks (score decay floors at 40% after 4 checks). Feedback per slot/part: `exact`, `same family` (same place or manner), or `wrong`. Correct slots show their English sound hint.
3. **Réponse (Answer):** Type the English phrase. Case/punctuation/contraction-normalized + alternate accepted answers. Wordle-style per-word feedback (right place / wrong place / absent).

### Glyphs (`glyphs/glyph-set.json`)
- Single versioned source of truth shared by API, web client, and content tools (`glyph_set_version` stored per puzzle).
- ~16 consonants (Visible Speech SVG strokes: manner = shape, place = orientation, voicing = filled/hollow dot) and ~10 vowels (Chladni pattern: mode `(m,n)` = height/backness, round/square plate = rounding). Generated programmatically from features.

### Altitude Scoring (v2: dynamic peak 1000–1150 m, monotonic)
- **Dynamic peak:** `1000 m` for ≤3 syllables, `+50 m` per extra syllable up to `1150 m` (legacy `scoring_version = 1` sessions keep their `1000 m` scale and coexist on cumulative leaderboards; existing v1 puzzles #1–#4 are 3–4 slots).
- **Glyphs (40% of peak):** Split evenly across slots; credited immediately on match (`×0.8` per submission, floored at `40%` so unlimited decoder checks have bounded impact).
- **Summit (60% of peak):** `answerPool × 0.85^(wrong answers) × hint factors` (Sonogramme `×0.8`, Oscillo `×0.75`; Cadran reveals 1 slot for `0 m`). Unclaimed glyphs are credited at next-submission rate on solve.
- **Summit precision (v2):** First 2 listens free (`-8 m` per extra listen, max `-80 m`; listens are client-reported / honor-system); first 10s free (`-1 m` per 3s after 10s, max `-60 m`).
- **Effort floor (v2, up to 250 m):** Immediate give-up (`<15s` with `<2` distinct attempts) stays `0 m`. Spending `≥15s` earns `+100 m`, plus `+50 m` per **distinct** wrong guess or glyph input (up to 3 = `+150 m`).
- **Give-up & leaderboards:** Giving up requires at least one guess or sound check, locks the session, keeps earned metres (including effort floor), and records the run on both the per-ascent board (`△ ended`, ranked by `altitude DESC, summited DESC, solve_ms ASC`) and the **Overall** cumulative elevation board (`GET /api/leaderboard/overall`, 60s cached).
- Constants live in one versioned file (`scoring_version` stored per puzzle and per session, honored on in-progress sessions).
- **Known casual-game limits:** Anonymous cookie identity means a determined cheater could give up in one browser session and replay the answer in another, and distinct nonsense guesses + waiting 15s can still earn the 250 m effort floor (identical repeats are collapsed); accepted for a casual daily puzzle without accounts. Local-midnight rollover (`UTC-12..UTC+14`) also means tomorrow's UTC puzzle becomes playable up to 14 hours early in eastern timezones (archive/history reveals remain capped at server UTC today AND gated on a completed session). Streaks count distinct summited puzzle dates (including past archive summits).

---

## 2. Architecture

- **Single Hetzner box:** Caddy (`:80/:443`, TLS, same-origin) serves `/` (static web app), `/audio/*` (immutable cached clips), and proxies `/api/*` → API container. Postgres 17 runs on the internal Docker network only (no published ports).
- **Web (`web/`):** Vite + React + TypeScript (Web Audio API + programmatic SVG glyphs). Generate TS API types from the `.NET` OpenAPI spec so client and server stay in sync.
- **API (`api/`):** C# / `.NET 10` minimal API + Npgsql, server-authoritative sessions and scoring (low RAM on a small VPS; models/skills transfer directly to Unity/Godot).
- **Content (`tools/`):** Skip Python for M1 — hand-author 5 puzzles and drop in 5 audio clips. Add offline Python/ffmpeg tooling later (M4) only when scaling content.
- **Audio format:** Encode as `.m4a` (AAC) or `.mp3` for reliable iOS Safari `decodeAudioData` support (avoid raw `.opus`).

### Spoiler & Content Rules
- Repo is public; `content/` and `build/` are gitignored. Never commit puzzle answers or audio.
- Audio files use random 128-bit IDs (`/audio/<hex>.m4a`).
- `make publish`: rsync `build/audio/` to `/opt/app/data/content/audio/`, then stream `build/manifest.json` over SSH stdin to `api import -` (manifest never lands on server disk).
- **Reveal rule:** `publish_date < CURRENT_DATE` (UTC) AND a completed caller session (`summited OR gave_up`) enforced directly in SQL. Requesting today's, future, or uncompleted past puzzles via `/api/archive/{number}` returns `404`.
- `/api/puzzle/today` never returns glyph IDs, answers, or hint clip URLs (hint URLs return only after unlock).

---

## 3. Data Model (Postgres 17)

Managed via numbered SQL files in `api/migrations/` applied in a transaction at startup (`schema_migrations` table).

- `puzzles (number PK, publish_date UNIQUE, heard, answer, accepted text[], clip_id, glyph_set_version, scoring_version, created_at, updated_at)`
- `puzzle_slots (puzzle_number FK, idx, onset, nucleus, coda, rhythm, contour, PK(puzzle_number, idx))`
- `puzzle_hints (puzzle_number FK, kind, clip_id, slot_idx, PK(puzzle_number, kind))`
- `players (id uuid PK, display_name UNIQUE CI nullable, recovery_hash bytea nullable, created_at)`
- `sessions (id uuid PK, player_id FK, puzzle_number FK, started_at, ended_at, summited, gave_up, scoring_version, altitude, solve_ms, listens, glyph_checks, UNIQUE(player_id, puzzle_number))` with partial leaderboard indexes (`sessions_completed_leaderboard_idx`, `sessions_overall_leaderboard_idx`)
- `events (id bigserial PK, session_id FK, kind, payload jsonb, altitude_after, at)`

**Import rules:** Validate glyph IDs + audio existence on `/srv/audio`, upsert in one transaction, reject edits where `publish_date <= CURRENT_DATE` unless `--fix` (alternates only), warn on gaps in the next 14 days.

---

## 4. API & Auth

- **Anonymous identity:** Signed `gg_player` cookie (`HttpOnly; Secure; SameSite=Lax`, 1-year rolling). Optional 128-bit recovery code (shown once, stored as SHA-256 hash) to link another device. Optional display name (defaults to `Grimpeur #<id>`). No emails, passwords, or stored IPs.
- **Rate limits (per IP, IPv6 `/64`-bucketed):** 120/min global, 5/min on `/api/player/restore`, 15/min on player write routes (`/api/player/recovery`, `/api/player/name`), 40/min for minting new cookieless players, 20/min on `/api/answer`. **Must configure ASP.NET `UseForwardedHeaders()` trusting Caddy's Docker network** so clients aren't all rate-limited under Caddy's IP. Read endpoints never mint player rows.

| Method | Path | Purpose |
|---|---|---|
| GET | `/api/health` | Liveness |
| POST | `/api/player/recovery` | Issue new recovery code (invalidates previous) |
| POST | `/api/player/restore` | `{code}` → attach cookie to existing player |
| PUT | `/api/player/name` | Set display name |
| GET | `/api/glyphs/set` | Public glyph set |
| GET | `/api/puzzle/today` | Clip URL, rhythm, contour, hints catalogue, session state |
| POST | `/api/listen` | Record listen (stats only) |
| POST | `/api/glyphs` | Submit slots → per-part feedback + altitude delta (unlimited; 40% decay floor) |
| POST | `/api/hint/{name}` | Unlock hint → clip URL (+ slot index for Cadran) |
| POST | `/api/answer` | `{text}` → per-word feedback, summit on solve |
| POST | `/api/give-up` | Freeze session, keep earned altitude |
| GET | `/api/leaderboard/today` | Per-ascent Top 20 + caller rank (summits + ended runs) |
| GET | `/api/leaderboard/overall` | Overall cumulative elevation Top 20 + caller rank (60s cached) |
| GET | `/api/me` | Profile, streaks, total elevation, summits |
| GET | `/api/me/history` | Paginated logbook (`before`, `limit=30`) + reveals for completed past ascents |
| GET | `/api/puzzles` | Available ascents list |
| GET | `/api/puzzles/{number}` | Playable puzzle snapshot |
| GET | `/api/archive/{number}` | Past puzzle reveal + stats (`404` if not past or caller hasn't completed it) |
| GET/POST | `/api/admin/puzzles/{number}[/reset]` | Local-only dev preview & session reset (`Development` + `LOCAL_ADMIN_MODE=true` + loopback IP only) |

---

## 5. Infrastructure (Hetzner + Terraform)

- **Firewall:** Only `22` (locked to explicit `ssh_allowed_ips`, remove `0.0.0.0/0` default), `80`, `443`.
- **Secrets:** Never in Terraform, `tfvars`, or `user_data`. Pass Hetzner token via `HCLOUD_TOKEN` env var (remove `hcloud_token` var). Cloud-init generates `db_password` and `session_key` on first boot (guarded by `[ -f ]`) into root-only files on the data volume and mounts them via Docker Compose `secrets:` (`/run/secrets/*`). `templatefile()` receives only `domain`, `repo_url`, `volume_id`.
- **Persistence:** 10 GB `hcloud_volume` (`lifecycle { prevent_destroy = true }`) mounted at `/opt/app/data` holding `secrets/`, `pgdata/`, `caddy/`, `content/`. Rebuilding the server preserves DB, secrets, and TLS certs.
- **State & backups:** Remote Terraform state with locking + committed `.terraform.lock.hcl`. Nightly `pg_dump` to off-box storage.
- **Deploys:** Prefer prebuilt container images (GHCR) or non-root deploy user over building `.NET` + `Vite` as `root` directly on a small prod box.

---

## 6. Milestones (Iterative — Ship Early)

- **M0 — Repo cleanup:** Rename `daily-puzzle` → `gravir-glyph` / `gravir_glyph` in `infra/`, `docker-compose.yml`, `.gitignore`; clear deleted `daily-puzzle` files from git.
- **M1 — Minimal playable v1, live on Hetzner:**
  - `glyphs/glyph-set.json` v1 + 5 hand-authored puzzles & `.m4a`/`.mp3` clips (no Python pipeline yet).
  - C# `.NET 10` minimal API (`/api/health`, `/api/glyphs/set`, `/api/puzzle/today`, `/api/glyphs`, `/api/answer`, OpenAPI spec, `UseForwardedHeaders()` + rate limits).
  - Vite + React + TypeScript web app (listen → transcribe → answer loop + SVG glyphs, typed via OpenAPI).
  - Deploy on Hetzner (`infra/` + Caddy TLS + Docker Compose) so v1 is playable online right away. Playtest with 3 people before expanding scope.
- **M2 — Persistence, players & leaderboard:** Postgres migrations, `api import -`, full altitude scoring, anonymous `gg_player` cookie + recovery codes, leaderboard, logbook/archive, xUnit + Testcontainers tests (scoring, UTC rollover, reveal `404`, immutability, recovery restore).
- **M3 — Infra hardening & ops:** Remote Terraform state + lockfile, persistent `hcloud_volume` (`/opt/app/data`), Docker Compose `secrets:`, nightly `pg_dump`, `terraform apply -replace` rebuild test, GHCR/non-root deploys.
- **M4 — Content pipeline:** Offline `tools/` for audio normalization, syllable/contour extraction, manifest build, `pytest` fixtures, `make content` & `make publish`.
- **M5 — Hints & polish (post-MVP):**
  - Hints: **Sonogramme** (spectrogram image via ISTFT + live `AnalyserNode`), **Oscillo** (stereo X/Y Lissajous scope), **Cadran** (DTMF tone + optional decoder).
  - Polish: Chladni share card, glyph primer, keyboard/reduced-motion support, unranked archive replay, CI checks (`terraform validate`, `tflint`, `trivy`, `gitleaks`).

---

## 7. Open Decisions

1. **Voice:** French TTS (e.g. Piper) or own recordings?
2. **Terraform state (M3):** Hetzner Object Storage (adds monthly fee; verify S3 lockfile support) or HCP Terraform free tier ($0)?
