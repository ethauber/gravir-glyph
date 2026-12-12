import { useEffect, useMemo, useState } from "react";
import {
  api,
  type AnswerResponse,
  type ConsonantGlyph,
  type GlyphSetData,
  type SlotFeedback,
  type SlotInput,
  type TodayPuzzle,
  type VowelGlyph,
} from "./api/client";
import { AudioPlayer } from "./audio/audio-player";
import { HowToPlayModal } from "./components/how-to-play-modal";
import { NeumeStrip } from "./components/neume-strip";
import { computeAltitude } from "./game/altitude";
import { ConsonantSvg, VowelSvg } from "./glyphs/glyph-svg";

const HOWTO_STORAGE_KEY = "gg_howto_seen_v1";

type PartKey = "onset" | "nucleus" | "coda";

const PART_LABEL: Record<PartKey, string> = {
  onset: "Start",
  nucleus: "Vowel",
  coda: "End",
};

export function App() {
  const [glyphSet, setGlyphSet] = useState<GlyphSetData | null>(null);
  const [puzzle, setPuzzle] = useState<TodayPuzzle | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);

  const [slots, setSlots] = useState<SlotInput[]>([]);
  const [active, setActive] = useState<{ idx: number; part: PartKey }>({ idx: 0, part: "onset" });
  const [glyphHistory, setGlyphHistory] = useState<SlotFeedback[][]>([]);
  const [scoredGlyphCount, setScoredGlyphCount] = useState<number | null>(null);
  const [glyphError, setGlyphError] = useState<string | null>(null);
  const [decoderOpen, setDecoderOpen] = useState(false);
  const [showLegend, setShowLegend] = useState(false);
  const [showHowTo, setShowHowTo] = useState(() => {
    try {
      return !localStorage.getItem(HOWTO_STORAGE_KEY);
    } catch {
      return false;
    }
  });

  const [answerText, setAnswerText] = useState("");
  const [answerHistory, setAnswerHistory] = useState<AnswerResponse[]>([]);
  const [answerError, setAnswerError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  useEffect(() => {
    Promise.all([api.getGlyphSet(), api.getTodayPuzzle()])
      .then(([set, today]) => {
        setGlyphSet(set);
        setPuzzle(today);
        const count = Number(today.slotCount);
        setSlots(Array.from({ length: count }, () => ({ onset: null, nucleus: null, coda: null })));
      })
      .catch((err: unknown) => {
        setLoadError(err instanceof Error ? err.message : "Failed to load today's ascent.");
      });
  }, []);

  const consonantMap = useMemo(() => {
    const m = new Map<string, ConsonantGlyph>();
    glyphSet?.consonants.forEach((c) => m.set(c.id, c));
    return m;
  }, [glyphSet]);

  const vowelMap = useMemo(() => {
    const m = new Map<string, VowelGlyph>();
    glyphSet?.vowels.forEach((v) => m.set(v.id, v));
    return m;
  }, [glyphSet]);

  const solvedResponse = answerHistory.find((r) => r.solved) ?? null;
  const maxGlyphSubs = Number(puzzle?.maxGlyphSubmissions ?? 6);
  const latestFeedback = glyphHistory.length > 0 ? glyphHistory[glyphHistory.length - 1] : null;

  const closeHowTo = () => {
    setShowHowTo(false);
    try {
      localStorage.setItem(HOWTO_STORAGE_KEY, "1");
    } catch {
      // Ignore storage failures
    }
  };

  // Client-side progressive altitude (M1; becomes server-authoritative in M2).
  // Freezes pre-summit glyph checks once solved so post-summit decoder practice won't change score.
  const scoredGlyphHistory =
    scoredGlyphCount === null ? glyphHistory : glyphHistory.slice(0, scoredGlyphCount);
  const altitude = useMemo(
    () => (puzzle ? computeAltitude(Number(puzzle.slotCount), scoredGlyphHistory, answerHistory) : 0),
    [puzzle, scoredGlyphHistory, answerHistory]
  );

  const setPartValue = (value: string | null) => {
    setSlots((prev) =>
      prev.map((s, i) => (i === active.idx ? { ...s, [active.part]: value } : s))
    );
    // Advance cursor naturally: Start -> Vowel -> next syllable Start
    if (value !== null) {
      if (active.part === "onset") {
        setActive({ idx: active.idx, part: "nucleus" });
      } else if (active.part === "nucleus" && active.idx + 1 < slots.length) {
        setActive({ idx: active.idx + 1, part: "onset" });
      }
    }
  };

  const slotDraftPreview = (slot: SlotInput): string => {
    const parts: string[] = [];
    if (slot.onset) parts.push(consonantMap.get(slot.onset)?.hint ?? slot.onset);
    if (slot.nucleus) parts.push(vowelMap.get(slot.nucleus)?.hint ?? slot.nucleus);
    if (slot.coda) parts.push(consonantMap.get(slot.coda)?.hint ?? slot.coda);
    return parts.join("·");
  };

  const handleGlyphSubmit = async () => {
    if (!puzzle) return;
    if (!solvedResponse && glyphHistory.length >= maxGlyphSubs) return;
    setGlyphError(null);
    setSubmitting(true);
    try {
      const res = await api.submitGlyphs(slots);
      setGlyphHistory((prev) => [...prev, res.slots]);
    } catch (err: unknown) {
      setGlyphError(err instanceof Error ? err.message : "Could not check sounds.");
    } finally {
      setSubmitting(false);
    }
  };

  const handleAnswerSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!answerText.trim() || solvedResponse) return;
    setAnswerError(null);
    setSubmitting(true);
    try {
      const res = await api.submitAnswer(answerText.trim());
      if (res.solved && scoredGlyphCount === null) {
        setScoredGlyphCount(glyphHistory.length);
      }
      setAnswerHistory((prev) => [...prev, res]);
      setAnswerText("");
    } catch (err: unknown) {
      setAnswerError(err instanceof Error ? err.message : "Could not check answer.");
    } finally {
      setSubmitting(false);
    }
  };

  if (loadError) {
    return (
      <main className="shell">
        <header className="topbar">
          <h1>gravir-glyph</h1>
        </header>
        <section className="card">
          <p className="error-inline">{loadError}</p>
        </section>
      </main>
    );
  }

  if (!puzzle || !glyphSet) {
    return (
      <main className="shell">
        <header className="topbar">
          <h1>gravir-glyph</h1>
        </header>
        <p className="muted">Loading today&apos;s ascent…</p>
      </main>
    );
  }

  const isVowelPart = active.part === "nucleus";

  return (
    <main className="shell">
      <HowToPlayModal open={showHowTo} onClose={closeHowTo} />

      <header className="topbar">
        <div>
          <div className="title-row">
            <h1>gravir-glyph</h1>
            <button
              type="button"
              className="btn-help"
              onClick={() => setShowHowTo(true)}
              aria-label="How to play"
              title="How to play"
            >
              ?
            </button>
          </div>
          <p className="subtitle">
            Ascent #{puzzle.number} · {puzzle.date}
          </p>
        </div>
        <div className="altitude-box" aria-label={`Altitude ${altitude} metres`}>
          <div className="altitude-val">
            {solvedResponse ? "▲ " : ""}
            {altitude} m
          </div>
          <div className="altitude-bar">
            <div className="altitude-fill" style={{ width: `${Math.min(100, altitude / 10)}%` }} />
          </div>
        </div>
      </header>

      {/* Step 1: Écoute */}
      <section className="card">
        <div className="section-head">
          <h2>1. Écoute</h2>
          <span className="muted">Sounds French. Means English.</span>
        </div>
        <AudioPlayer src={puzzle.clipUrl} />
        <NeumeStrip rhythm={puzzle.rhythm} contour={puzzle.contour} />
      </section>

      {/* Step 2: Réponse (Required) */}
      <section className="card">
        <div className="section-head">
          <h2>2. Réponse</h2>
          <span className="muted">Guess the English phrase</span>
        </div>

        {solvedResponse ? (
          <div className="summit-banner">
            <div className="summit-title">▲ Summit reached — {altitude} m</div>
            <p className="summit-heard">
              Heard: <em>« {solvedResponse.heard} »</em>
            </p>
            <p className="summit-answer">Answer: {solvedResponse.answer}</p>
          </div>
        ) : (
          <form className="answer-form" onSubmit={handleAnswerSubmit}>
            <input
              id="answer-input"
              name="answer"
              type="text"
              value={answerText}
              onChange={(e) => setAnswerText(e.target.value)}
              placeholder="Type the English phrase you hear…"
              maxLength={120}
              autoComplete="off"
            />
            <button type="submit" className="btn-primary" disabled={submitting || !answerText.trim()}>
              Climb
            </button>
          </form>
        )}

        {answerError && <p className="error-inline">{answerError}</p>}

        {answerHistory.length > 0 && (
          <div className="word-history">
            {answerHistory.map((attempt, idx) => (
              <div key={idx} className="word-row">
                {attempt.words.map((w, wi) => (
                  <span key={wi} className={`word-chip word-${w.status}`}>
                    {w.word}
                  </span>
                ))}
              </div>
            ))}
          </div>
        )}
      </section>

      {/* Optional: Sound Decoder (placed after required steps) */}
      <section className="card card-optional">
        <div className="section-head">
          <div>
            <h2>Sound Decoder (optional)</h2>
            <p className="muted small">
              Stuck? Spell out each syllable by sound to unlock clues. Skipping never lowers your max score.
            </p>
          </div>
          <button
            type="button"
            className="btn-toggle"
            aria-expanded={decoderOpen}
            onClick={() => setDecoderOpen((v) => !v)}
          >
            {decoderOpen ? "Hide decoder" : "Open decoder"}
          </button>
        </div>

        {decoderOpen && (
          <>
            <p className="decoder-howto">
              <strong>How it works:</strong> Each card is 1 syllable (<strong>Start</strong> +{" "}
              <strong>Vowel</strong> + <strong>End</strong>; Start &amp; End can be left blank). Tap a
              slot, pick the sound you hear below, then click <strong>Check sounds</strong>.
            </p>

            <div
              className="slot-grid"
              style={{ gridTemplateColumns: `repeat(${slots.length}, minmax(0, 1fr))` }}
            >
              {slots.map((slot, idx) => {
                const fb = latestFeedback?.[idx];
                const draft = slotDraftPreview(slot);
                const isSlotActive = active.idx === idx;
                return (
                  <div
                    key={idx}
                    className={[
                      "slot-card",
                      isSlotActive ? "slot-active" : "",
                      fb?.solved ? "slot-solved" : "",
                    ].join(" ")}
                  >
                    <div className="slot-title">Syllable {idx + 1}</div>
                    <div className="slot-parts">
                      {(["onset", "nucleus", "coda"] as PartKey[]).map((part) => {
                        const val = slot[part];
                        const status = fb ? fb[part] : null;
                        const isSelected = active.idx === idx && active.part === part;
                        const cGlyph = part !== "nucleus" && val ? consonantMap.get(val) : null;
                        const vGlyph = part === "nucleus" && val ? vowelMap.get(val) : null;
                        return (
                          <button
                            key={part}
                            type="button"
                            className={[
                              "part-btn",
                              part === "nucleus" ? "part-nucleus" : "part-edge",
                              isSelected ? "selected" : "",
                              status ? `status-${status}` : "",
                            ].join(" ")}
                            onClick={() => setActive({ idx, part })}
                            title={`Syllable ${idx + 1} — ${PART_LABEL[part]} (${
                              part === "nucleus" ? "required vowel" : "optional consonant"
                            })`}
                          >
                            {cGlyph ? (
                              <ConsonantSvg glyph={cGlyph} size={26} />
                            ) : vGlyph ? (
                              <VowelSvg glyph={vGlyph} size={28} />
                            ) : (
                              <span className="part-placeholder">{PART_LABEL[part]}</span>
                            )}
                          </button>
                        );
                      })}
                    </div>
                    <div className="slot-hint">
                      {fb?.soundHint ? (
                        <span className="sound-pill">✓ “{fb.soundHint}”</span>
                      ) : draft ? (
                        <span>{draft}</span>
                      ) : (
                        <span className="muted">—</span>
                      )}
                    </div>
                  </div>
                );
              })}
            </div>

            <div className="palette-bar">
              <span className="muted small">
                Picking <strong>{PART_LABEL[active.part]}</strong> for{" "}
                <strong>Syllable {active.idx + 1}</strong> ({isVowelPart ? "vowel" : "consonant"})
              </span>
              <div className="palette-bar-actions">
                <button type="button" className="btn-link" onClick={() => setPartValue(null)}>
                  Clear slot
                </button>
                <button
                  type="button"
                  className="btn-link"
                  onClick={() => setShowLegend((v) => !v)}
                >
                  {showLegend ? "Hide shape key" : "Glyph shape key"}
                </button>
              </div>
            </div>

            {showLegend && (
              <div className="legend">
                <p>
                  <strong>Consonants (Visible Speech):</strong> shape = manner (bar=stop, wave=fricative,
                  loop=nasal, hook=liquid, arc=glide), orientation = place (left=lips, up=tip, right=back,
                  down=throat), dot = voiced (filled) vs voiceless (hollow).
                </p>
                <p>
                  <strong>Vowels (Chladni plates):</strong> round = rounded lips, square = unrounded;
                  line density = tongue height &amp; backness.
                </p>
              </div>
            )}

            <div className={`palette-grid ${isVowelPart ? "palette-vowels" : "palette-consonants"}`}>
              {isVowelPart
                ? glyphSet.vowels.map((v) => (
                    <button
                      key={v.id}
                      type="button"
                      className="glyph-tile"
                      onClick={() => setPartValue(v.id)}
                      title={`"${v.hint}" · IPA /${v.ipa}/ (${v.height} ${v.backness})`}
                    >
                      <VowelSvg glyph={v} size={30} />
                      <span className="tile-hint">{v.hint}</span>
                      <span className="tile-ipa">/{v.ipa}/</span>
                    </button>
                  ))
                : glyphSet.consonants.map((c) => (
                    <button
                      key={c.id}
                      type="button"
                      className="glyph-tile"
                      onClick={() => setPartValue(c.id)}
                      title={`"${c.hint}" · IPA /${c.ipa}/ (${c.place} ${c.manner})`}
                    >
                      <ConsonantSvg glyph={c} size={30} />
                      <span className="tile-hint">{c.hint}</span>
                      <span className="tile-ipa">/{c.ipa}/</span>
                    </button>
                  ))}
            </div>

            <div className="action-row">
              <button
                type="button"
                className="btn-primary"
                disabled={submitting || (!solvedResponse && glyphHistory.length >= maxGlyphSubs)}
                onClick={handleGlyphSubmit}
              >
                {solvedResponse
                  ? "Check sounds (practice)"
                  : `Check sounds (${glyphHistory.length}/${maxGlyphSubs})`}
              </button>
              <span className="muted small">Green = exact · Amber = similar sound · Gray = miss</span>
            </div>
            {glyphError && <p className="error-inline">{glyphError}</p>}
          </>
        )}
      </section>
    </main>
  );
}
