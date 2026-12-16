#!/usr/bin/env bash
# Generate .m4a audio clips + puzzles.json from a private puzzle source JSON.
# Usage: ./scripts/gen-audio.sh [content/source.json]
#
# Incremental & frozen-puzzle safe:
#   - Preserves existing clipId + .m4a for unchanged puzzles in content/puzzles.json
#     so already-published/frozen puzzles are never mutated.
#   - Validates all glyph slot IDs against glyphs/glyph-set.json before generating.
#
# Audio source precedence per puzzle number N:
#   1. content/recordings/N.wav (or .m4a) — drop in your own voice recording
#   2. macOS `say -v "${TTS_VOICE:-Thomas}"` — French TTS fallback
#
# Output (gitignored under content/):
#   content/audio/<random-128bit-hex>.m4a  (mono 64k AAC, loudness-normalized)
#   content/puzzles.json                   (ready for API / make publish)
set -euo pipefail

SOURCE="${1:-content/source.json}"
OUT_DIR="content"
AUDIO_DIR="${OUT_DIR}/audio"
REC_DIR="${OUT_DIR}/recordings"
GLYPH_SET="${GLYPH_SET:-glyphs/glyph-set.json}"
VOICE="${TTS_VOICE:-Thomas}"
RATE="${TTS_RATE:-155}"
FORCE_REGEN="${FORCE_REGEN:-0}"

[[ -f "$SOURCE" ]] || { echo "Missing $SOURCE (see scripts/source.example.json)" >&2; exit 1; }
[[ -f "$GLYPH_SET" ]] || { echo "Missing $GLYPH_SET" >&2; exit 1; }
command -v ffmpeg >/dev/null || { echo "ffmpeg is required" >&2; exit 1; }

mkdir -p "$AUDIO_DIR"

python3 - "$SOURCE" "$AUDIO_DIR" "$REC_DIR" "$OUT_DIR/puzzles.json" "$GLYPH_SET" "$VOICE" "$RATE" "$FORCE_REGEN" <<'PY'
import datetime, json, pathlib, secrets, subprocess, sys, tempfile

src_path, audio_dir, rec_dir, out_json, glyph_path, voice, rate, force_regen = sys.argv[1:9]
force = force_regen in ("1", "true", "yes")
data = json.loads(pathlib.Path(src_path).read_text())
glyph_set = json.loads(pathlib.Path(glyph_path).read_text())
audio_dir = pathlib.Path(audio_dir)
rec_dir = pathlib.Path(rec_dir)
out_json_path = pathlib.Path(out_json)

valid_c = {c["id"] for c in glyph_set["consonants"]}
valid_v = {v["id"] for v in glyph_set["vowels"]}

# Validate entire source manifest before touching any audio files
seen_nums = set()
seen_dates = set()
errors = []
for p in data["puzzles"]:
    num = p.get("number")
    pdate = p.get("publishDate", "")
    if not isinstance(num, int) or num <= 0:
        errors.append(f"Invalid number: {num}")
    elif num in seen_nums:
        errors.append(f"Duplicate puzzle number: {num}")
    seen_nums.add(num)

    try:
        datetime.date.fromisoformat(pdate)
    except ValueError:
        errors.append(f"#{num}: invalid publishDate '{pdate}'")
    if pdate in seen_dates:
        errors.append(f"#{num}: duplicate publishDate '{pdate}'")
    seen_dates.add(pdate)

    for field in ("heard", "answer"):
        if not str(p.get(field, "")).strip():
            errors.append(f"#{num}: missing {field}")
    slots = p.get("slots") or []
    if not slots:
        errors.append(f"#{num}: empty slots")
    for idx, s in enumerate(slots):
        if s.get("onset") and s["onset"] not in valid_c:
            errors.append(f"#{num} slot {idx}: unknown onset '{s['onset']}'")
        if s.get("nucleus") not in valid_v:
            errors.append(f"#{num} slot {idx}: unknown nucleus '{s.get('nucleus')}'")
        if s.get("coda") and s["coda"] not in valid_c:
            errors.append(f"#{num} slot {idx}: unknown coda '{s['coda']}'")
        if s.get("rhythm") not in ("short", "long"):
            errors.append(f"#{num} slot {idx}: invalid rhythm '{s.get('rhythm')}'")
        c = s.get("contour")
        if not isinstance(c, (int, float)) or not (0.0 <= c <= 1.0):
            errors.append(f"#{num} slot {idx}: contour out of [0,1]: {c}")

if errors:
    for e in errors:
        print(f"ERROR: {e}", file=sys.stderr)
    sys.exit(1)

existing_by_num = {}
if out_json_path.exists():
    prev = json.loads(out_json_path.read_text())
    for ep in prev.get("puzzles", []):
        existing_by_num[ep["number"]] = ep

out_puzzles = []
kept_clips = set()
reused = 0
generated = 0

with tempfile.TemporaryDirectory() as tmp:
    tmp_dir = pathlib.Path(tmp)
    for p in data["puzzles"]:
        num = p["number"]
        rec_wav = rec_dir / f"{num}.wav"
        rec_m4a = rec_dir / f"{num}.m4a"
        rec_file = rec_wav if rec_wav.exists() else (rec_m4a if rec_m4a.exists() else None)

        prev = existing_by_num.get(num)
        prev_clip_id = prev.get("clipId") if prev else None
        prev_m4a = (audio_dir / f"{prev_clip_id}.m4a") if prev_clip_id else None

        can_reuse = (
            not force
            and prev is not None
            and prev_m4a is not None
            and prev_m4a.exists()
            and prev.get("heard") == p["heard"]
            and (rec_file is None or rec_file.stat().st_mtime <= prev_m4a.stat().st_mtime)
        )

        if can_reuse:
            clip_id = prev_clip_id
            kept_clips.add(f"{clip_id}.m4a")
            entry = dict(p)
            entry["clipId"] = clip_id
            out_puzzles.append(entry)
            reused += 1
            continue

        clip_id = secrets.token_hex(16)
        out_m4a = audio_dir / f"{clip_id}.m4a"

        if rec_file is not None:
            in_audio = rec_file
            origin = f"recording ({rec_file.name})"
        else:
            in_audio = tmp_dir / f"{num}.aiff"
            subprocess.run(
                ["say", "-v", voice, "-r", rate, "-o", str(in_audio), p["heard"]],
                check=True,
            )
            origin = f"say -v {voice} -r {rate}"

        subprocess.run(
            [
                "ffmpeg", "-y", "-loglevel", "error",
                "-i", str(in_audio),
                "-af", "loudnorm=I=-16:TP=-1.5:LRA=11",
                "-ac", "1", "-ar", "44100",
                "-c:a", "aac", "-b:a", "64k",
                "-movflags", "+faststart",
                str(out_m4a),
            ],
            check=True,
        )

        kept_clips.add(out_m4a.name)
        entry = dict(p)
        entry["clipId"] = clip_id
        out_puzzles.append(entry)
        generated += 1
        print(f"  #{num:03d} [{origin}] -> {out_m4a.name} ({out_m4a.stat().st_size} bytes)")

manifest = {
    "glyphSetVersion": data.get("glyphSetVersion", 1),
    "scoringVersion": data.get("scoringVersion", 1),
    "puzzles": out_puzzles,
}
out_json_path.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")

# Prune orphan .m4a files not referenced by puzzles.json
pruned = 0
for f in audio_dir.glob("*.m4a"):
    if f.name not in kept_clips:
        f.unlink()
        pruned += 1

print(f"Wrote {out_json} ({len(out_puzzles)} puzzles: {reused} reused, {generated} generated, {pruned} orphans pruned)")
PY
