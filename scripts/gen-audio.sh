#!/usr/bin/env bash
# Generate .m4a audio clips + puzzles.json from a private puzzle source JSON.
# Usage: ./scripts/gen-audio.sh [content/source.json]
#
# Audio source precedence per puzzle number N:
#   1. content/recordings/N.wav (or .m4a) — drop in your own voice recording
#   2. macOS `say -v "${TTS_VOICE:-Thomas}"` — French TTS fallback
#
# Output (gitignored under content/):
#   content/audio/<random-128bit-hex>.m4a  (mono 64k AAC, loudness-normalized)
#   content/puzzles.json                   (ready for API / rsync to Hetzner)
set -euo pipefail

SOURCE="${1:-content/source.json}"
OUT_DIR="content"
AUDIO_DIR="${OUT_DIR}/audio"
REC_DIR="${OUT_DIR}/recordings"
VOICE="${TTS_VOICE:-Thomas}"
RATE="${TTS_RATE:-155}"

[[ -f "$SOURCE" ]] || { echo "Missing $SOURCE (see scripts/source.example.json)" >&2; exit 1; }
command -v ffmpeg >/dev/null || { echo "ffmpeg is required" >&2; exit 1; }

mkdir -p "$AUDIO_DIR"
rm -f "$AUDIO_DIR"/*.m4a

python3 - "$SOURCE" "$AUDIO_DIR" "$REC_DIR" "$OUT_DIR/puzzles.json" "$VOICE" "$RATE" <<'PY'
import json, pathlib, secrets, subprocess, sys, tempfile

src_path, audio_dir, rec_dir, out_json, voice, rate = sys.argv[1:7]
data = json.loads(pathlib.Path(src_path).read_text())
audio_dir = pathlib.Path(audio_dir)
rec_dir = pathlib.Path(rec_dir)

out_puzzles = []
with tempfile.TemporaryDirectory() as tmp:
    tmp_dir = pathlib.Path(tmp)
    for p in data["puzzles"]:
        num = p["number"]
        clip_id = secrets.token_hex(16)
        out_m4a = audio_dir / f"{clip_id}.m4a"

        rec_wav = rec_dir / f"{num}.wav"
        rec_m4a = rec_dir / f"{num}.m4a"
        if rec_wav.exists():
            in_audio = rec_wav
            origin = f"recording ({rec_wav.name})"
        elif rec_m4a.exists():
            in_audio = rec_m4a
            origin = f"recording ({rec_m4a.name})"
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

        entry = dict(p)
        entry["clipId"] = clip_id
        out_puzzles.append(entry)
        print(f"  #{num:03d} [{origin}] -> {out_m4a.name} ({out_m4a.stat().st_size} bytes)")

manifest = {
    "glyphSetVersion": data.get("glyphSetVersion", 1),
    "scoringVersion": data.get("scoringVersion", 1),
    "puzzles": out_puzzles,
}
pathlib.Path(out_json).write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n")
print(f"Wrote {out_json} ({len(out_puzzles)} puzzles)")
PY
