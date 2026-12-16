import { useEffect, useMemo, useRef, useState } from "react";
import { shouldShowAudioNudge } from "./audio-nudge";
import { activeSyllableAt, buildSyllableSpans, computeWaveformBars } from "./waveform";

interface AudioPlayerProps {
  src: string;
  rhythm: string[];
  hasGuessed?: boolean;
  onListen?: () => void;
}

type AudioSessionNavigator = Navigator & {
  audioSession?: { type: string };
};

type SafariAudioElement = HTMLAudioElement & {
  webkitPreservesPitch?: boolean;
};

type WebkitWindow = Window & {
  webkitOfflineAudioContext?: typeof OfflineAudioContext;
};

const BAR_COUNT = 48;

function applyRate(el: SafariAudioElement, slow: boolean) {
  el.playbackRate = slow ? 0.75 : 1.0;
  if ("preservesPitch" in el) el.preservesPitch = true;
  if ("webkitPreservesPitch" in el) el.webkitPreservesPitch = true;
}

function formatTime(sec: number): string {
  if (!Number.isFinite(sec) || sec <= 0) return "0.0s";
  return `${sec.toFixed(1)}s`;
}

export function AudioPlayer({ src, rhythm, hasGuessed = false, onListen }: AudioPlayerProps) {
  const audioRef = useRef<SafariAudioElement | null>(null);
  const rafRef = useRef<number | null>(null);

  const [playing, setPlaying] = useState(false);
  const [slow, setSlow] = useState(false);
  const [progress, setProgress] = useState(0);
  const [duration, setDuration] = useState(0);
  const [listens, setListens] = useState(0);
  const playTimesRef = useRef<number[]>([]);
  const [nudgeLatched, setNudgeLatched] = useState(false);
  const [nudgeDismissed, setNudgeDismissed] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [bars, setBars] = useState<number[]>(() =>
    Array.from({ length: BAR_COUNT }, (_, i) => 0.25 + 0.25 * Math.sin(i * 0.45) ** 2)
  );

  const spans = useMemo(() => buildSyllableSpans(rhythm), [rhythm]);
  const activeSyllable = activeSyllableAt(progress, spans);

  // Decode actual audio PCM on the frontend to render a real waveform (no user gesture needed via OfflineAudioContext).
  useEffect(() => {
    let cancelled = false;
    async function loadWaveform() {
      try {
        const res = await fetch(src);
        if (!res.ok) return;
        const buf = await res.arrayBuffer();
        const OfflineCtx = window.OfflineAudioContext ?? (window as WebkitWindow).webkitOfflineAudioContext;
        if (!OfflineCtx) return;
        const offline = new OfflineCtx(1, 1, 44100);
        const decoded = await offline.decodeAudioData(buf);
        if (cancelled) return;
        setBars(computeWaveformBars(decoded.getChannelData(0), BAR_COUNT));
        if (decoded.duration > 0) setDuration((d) => (d > 0 ? d : decoded.duration));
      } catch {
        // Keep gentle fallback waveform if decode fails
      }
    }
    void loadWaveform();
    return () => {
      cancelled = true;
    };
  }, [src]);

  useEffect(() => {
    const el = audioRef.current;
    if (!el || el.readyState === 0) return;
    applyRate(el, slow);
  }, [slow]);

  // 60fps smooth playhead sync while playing
  useEffect(() => {
    if (!playing) {
      if (rafRef.current !== null) cancelAnimationFrame(rafRef.current);
      rafRef.current = null;
      return;
    }

    const tick = () => {
      const el = audioRef.current;
      if (el && el.duration > 0) {
        setProgress(Math.min(1, el.currentTime / el.duration));
      }
      rafRef.current = requestAnimationFrame(tick);
    };
    rafRef.current = requestAnimationFrame(tick);

    return () => {
      if (rafRef.current !== null) cancelAnimationFrame(rafRef.current);
      rafRef.current = null;
    };
  }, [playing]);

  const startPlayback = (fromRatio?: number) => {
    const el = audioRef.current;
    if (!el) return;
    setError(null);

    try {
      const nav = navigator as AudioSessionNavigator;
      if (nav.audioSession) nav.audioSession.type = "playback";
    } catch {
      // Ignore if unsupported
    }

    if (el.readyState > 0 && el.duration > 0) {
      if (fromRatio !== undefined) {
        el.currentTime = Math.max(0, Math.min(el.duration - 0.02, fromRatio * el.duration));
      } else if (el.currentTime >= el.duration - 0.05) {
        el.currentTime = 0;
      }
    }

    const playPromise = el.play();
    if (playPromise !== undefined) {
      playPromise
        .then(() => {
          applyRate(el, slow);
          setPlaying(true);
          if (fromRatio === undefined) {
            setListens((n) => n + 1);
            const now = Date.now();
            playTimesRef.current = [...playTimesRef.current.slice(-4), now];
            if (!nudgeLatched && shouldShowAudioNudge(playTimesRef.current, hasGuessed, nudgeDismissed, now)) {
              setNudgeLatched(true);
            }
            onListen?.();
          }
        })
        .catch((err: unknown) => {
          const detail = err instanceof Error ? err.message : "playback blocked";
          setError(`Audio couldn't start (${detail}). Try tapping Play again or use the controls below.`);
          setPlaying(false);
        });
    }
  };

  const togglePlay = () => {
    const el = audioRef.current;
    if (!el) return;
    if (playing) {
      el.pause();
      setPlaying(false);
      return;
    }
    startPlayback();
  };

  const seekTo = (ratio: number) => {
    const clamped = Math.max(0, Math.min(1, ratio));
    setProgress(clamped);
    const el = audioRef.current;
    if (el && el.readyState > 0 && el.duration > 0) {
      el.currentTime = clamped * el.duration;
    }
  };

  const currentSec = duration > 0 ? progress * duration : 0;
  // Once latched, keep visible until the player guesses or dismisses it (never vanishes mid-read).
  const showNudge = nudgeLatched && !hasGuessed && !nudgeDismissed;

  return (
    <div className="audio-player">
      <audio
        ref={audioRef}
        src={src}
        preload="metadata"
        playsInline
        controls={!!error}
        onLoadedMetadata={(e) => {
          const d = e.currentTarget.duration;
          if (Number.isFinite(d) && d > 0) setDuration(d);
        }}
        onPlaying={(e) => applyRate(e.currentTarget as SafariAudioElement, slow)}
        onTimeUpdate={(e) => {
          const el = e.currentTarget;
          if (!playing && el.duration > 0) setProgress(el.currentTime / el.duration);
        }}
        onEnded={() => {
          setPlaying(false);
          setProgress(1);
        }}
        onError={() => {
          setPlaying(false);
          setError("Could not load audio clip.");
        }}
      />

      {/* Synced interactive waveform + scrubber */}
      <div className="waveform-wrap">
        <div className="waveform-bars" aria-hidden="true">
          {bars.map((h, i) => {
            const barPos = (i + 0.5) / bars.length;
            const filled = progress > 0 && barPos <= progress;
            return (
              <span
                key={i}
                className={`waveform-bar ${filled ? "filled" : ""}`}
                style={{ height: `${Math.round(h * 100)}%` }}
              />
            );
          })}
          {progress > 0 && (
            <span className="waveform-playhead" style={{ left: `${progress * 100}%` }} />
          )}
        </div>
        <input
          type="range"
          className="waveform-scrubber"
          min={0}
          max={1000}
          value={Math.round(progress * 1000)}
          aria-label="Scrub audio clip"
          onChange={(e) => seekTo(Number(e.target.value) / 1000)}
        />
      </div>

      {/* Synced syllable jump strip */}
      {spans.length > 0 && (
        <div
          className="syllable-strip"
          style={{
            gridTemplateColumns: spans
              .map((s) => `${(s.end - s.start).toFixed(4)}fr`)
              .join(" "),
          }}
        >
          {spans.map((s) => (
            <button
              key={s.index}
              type="button"
              className={`syllable-seg ${activeSyllable === s.index ? "active" : ""}`}
              onClick={() => startPlayback(s.start)}
              title={`Jump to syllable ${s.index + 1}`}
            >
              #{s.index + 1}
            </button>
          ))}
        </div>
      )}

      {/* Controls cleanly below the waveform */}
      <div className="audio-controls">
        <button type="button" className="btn-primary play-btn" onClick={togglePlay}>
          {playing ? "■ Pause" : progress >= 0.98 ? "↻ Replay" : "▶ Play clip"}
        </button>

        <button
          type="button"
          className={`btn-toggle ${slow ? "active" : ""}`}
          onClick={() => setSlow((s) => !s)}
          aria-pressed={slow}
        >
          0.75× slow
        </button>

        <span className="audio-meta">
          {formatTime(currentSec)} / {formatTime(duration)} ·{" "}
          {listens === 1 ? "1 listen" : `${listens} listens`}
        </span>
      </div>

      {showNudge && (
        <div className="audio-nudge" role="status">
          <span>Can&apos;t hear it? Turn up your volume or check mute.</span>
          <button
            type="button"
            className="nudge-dismiss"
            onClick={() => setNudgeDismissed(true)}
            aria-label="Dismiss audio hint"
          >
            ✕
          </button>
        </div>
      )}

      {error && <p className="error-inline audio-error">{error}</p>}
    </div>
  );
}
