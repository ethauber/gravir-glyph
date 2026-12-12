import { useEffect, useRef, useState } from "react";

interface AudioPlayerProps {
  src: string;
}

type AudioSessionNavigator = Navigator & {
  audioSession?: { type: string };
};

type SafariAudioElement = HTMLAudioElement & {
  webkitPreservesPitch?: boolean;
};

function applyRate(el: SafariAudioElement, slow: boolean) {
  el.playbackRate = slow ? 0.75 : 1.0;
  if ("preservesPitch" in el) el.preservesPitch = true;
  if ("webkitPreservesPitch" in el) el.webkitPreservesPitch = true;
}

export function AudioPlayer({ src }: AudioPlayerProps) {
  const audioRef = useRef<SafariAudioElement | null>(null);
  const [playing, setPlaying] = useState(false);
  const [slow, setSlow] = useState(false);
  const [progress, setProgress] = useState(0);
  const [listens, setListens] = useState(0);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const el = audioRef.current;
    if (!el || el.readyState === 0) return;
    applyRate(el, slow);
  }, [slow]);

  const togglePlay = () => {
    const el = audioRef.current;
    if (!el) return;
    setError(null);

    if (playing) {
      el.pause();
      setPlaying(false);
      return;
    }

    // iOS 17+ Safari: mark as playback session so audio plays even when the hardware silent switch is on.
    try {
      const nav = navigator as AudioSessionNavigator;
      if (nav.audioSession) nav.audioSession.type = "playback";
    } catch {
      // Ignore if unsupported
    }

    // iOS Safari throws InvalidStateError if currentTime is written before metadata loads (readyState === 0).
    if (el.readyState > 0 && el.currentTime > 0) {
      el.currentTime = 0;
    }

    const playPromise = el.play();
    if (playPromise !== undefined) {
      playPromise
        .then(() => {
          applyRate(el, slow);
          setPlaying(true);
          setListens((n) => n + 1);
        })
        .catch((err: unknown) => {
          const detail = err instanceof Error ? err.message : "playback blocked";
          setError(`Audio couldn't start (${detail}). Try tapping Play again or use the controls below.`);
          setPlaying(false);
        });
    }
  };

  return (
    <div className="audio-player">
      <audio
        ref={audioRef}
        src={src}
        preload="metadata"
        playsInline
        controls={!!error}
        onPlaying={(e) => applyRate(e.currentTarget as SafariAudioElement, slow)}
        onTimeUpdate={(e) => {
          const el = e.currentTarget;
          if (el.duration > 0) setProgress(el.currentTime / el.duration);
        }}
        onEnded={() => {
          setPlaying(false);
          setProgress(1);
          setTimeout(() => setProgress(0), 350);
        }}
        onError={() => {
          setPlaying(false);
          setError("Could not load audio clip.");
        }}
      />

      <button type="button" className="btn-primary play-btn" onClick={togglePlay}>
        {playing ? "■ Stop" : "▶ Play clip"}
      </button>

      <button
        type="button"
        className={`btn-toggle ${slow ? "active" : ""}`}
        onClick={() => setSlow((s) => !s)}
        aria-pressed={slow}
      >
        0.75× slow
      </button>

      <div className="progress-track" aria-hidden="true">
        <div className="progress-fill" style={{ width: `${Math.round(progress * 100)}%` }} />
      </div>

      <span className="listen-count">{listens === 1 ? "1 listen" : `${listens} listens`}</span>
      {error && <p className="error-inline audio-error">{error}</p>}
    </div>
  );
}
