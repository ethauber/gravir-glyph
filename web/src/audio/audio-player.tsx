import { useEffect, useRef, useState } from "react";

interface AudioPlayerProps {
  src: string;
}

export function AudioPlayer({ src }: AudioPlayerProps) {
  const audioRef = useRef<HTMLAudioElement | null>(null);
  const [playing, setPlaying] = useState(false);
  const [slow, setSlow] = useState(false);
  const [progress, setProgress] = useState(0);
  const [listens, setListens] = useState(0);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const el = audioRef.current;
    if (!el) return;
    el.playbackRate = slow ? 0.75 : 1.0;
    if ("preservesPitch" in el) {
      el.preservesPitch = true;
    }
  }, [slow]);

  const togglePlay = async () => {
    const el = audioRef.current;
    if (!el) return;
    setError(null);
    if (playing) {
      el.pause();
      setPlaying(false);
      return;
    }
    try {
      el.currentTime = 0;
      el.playbackRate = slow ? 0.75 : 1.0;
      await el.play();
      setPlaying(true);
      setListens((n) => n + 1);
    } catch {
      setError("Tap Play again to unlock audio.");
      setPlaying(false);
    }
  };

  return (
    <div className="audio-player">
      <audio
        ref={audioRef}
        src={src}
        preload="auto"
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
      {error && <p className="error-inline">{error}</p>}
    </div>
  );
}
