import { useEffect } from "react";

interface HowToPlayModalProps {
  open: boolean;
  onClose: () => void;
}

export function HowToPlayModal({ open, onClose }: HowToPlayModalProps) {
  useEffect(() => {
    if (!open) return;
    const onKeyDown = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
    };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [open, onClose]);

  if (!open) return null;

  return (
    <div
      className="modal-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="howto-title"
      onClick={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div className="modal-card">
        <div className="modal-head">
          <div className="title-row">
            <h2 id="howto-title">How To Play</h2>
            <span className="sound-badge">🔊 Sound on</span>
          </div>
          <button type="button" className="modal-close" onClick={onClose} aria-label="Close">
            ✕
          </button>
        </div>

        <p className="modal-lead">
          Hear a <strong>&ldquo;French&rdquo;</strong> clip. Guess the everyday{" "}
          <strong>English</strong> phrase it sounds like.
        </p>

        <ul className="modal-list">
          <li>
            <strong>Listen:</strong> Play the clip (<code>0.75×</code> slows it down). Drag the
            waveform or tap a syllable marker to scrub any part.
          </li>
          <li>
            <strong>Climb (0 → 1000 m):</strong> Take a first guess to reveal the word count as blank
            slots. Every matched word raises your altitude immediately.
          </li>
          <li>
            <strong>Stuck?</strong> Use the optional <strong>Sound Decoder</strong> below to spell out
            syllable sounds for clues — unlimited checks.
          </li>
        </ul>

        <div className="modal-example">
          <div className="modal-example-label">Example</div>
          <p className="modal-heard">
            Heard: <em>« Lait, mie, in ! »</em> → <strong>“Let me in!”</strong>
          </p>
          <div className="word-row">
            <span className="word-chip word-exact">let</span>
            <span className="word-chip word-present">in</span>
            <span className="word-chip word-absent">now</span>
          </div>
          <p className="modal-key">
            <strong>Green</strong> = right word &amp; spot · <strong>Amber</strong> = right word, wrong
            spot · <strong>Gray</strong> = not in phrase
          </p>
        </div>

        <button type="button" className="btn-primary modal-cta" onClick={onClose}>
          Start climbing
        </button>
      </div>
    </div>
  );
}
