import { useCallback, useEffect, useMemo, useState } from "react";
import {
  api,
  type AdminPuzzlePreview,
  type AnswerResponse,
  type ConsonantGlyph,
  type GiveUpResponse,
  type GlyphSetData,
  type PuzzleSummary,
  type SlotFeedback,
  type SlotInput,
  type TodayPuzzle,
  type VowelGlyph,
} from "./api/client";
import { AudioPlayer } from "./audio/audio-player";
import { playPhonemeSound } from "./audio/phoneme-synth";
import { HowToPlayModal } from "./components/how-to-play-modal";
import { LeaderboardModal } from "./components/leaderboard-modal";
import { LogbookModal } from "./components/logbook-modal";
import { ascentPath, localDateIso, parseAscentNumber } from "./game/ascent-route";
import { padAttemptWords, revealedWordCount } from "./game/word-progress";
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
  const [availablePuzzles, setAvailablePuzzles] = useState<PuzzleSummary[]>([]);
  const [selectedNumber, setSelectedNumber] = useState<number | null>(() =>
    parseAscentNumber(window.location.pathname)
  );
  const [reloadTick, setReloadTick] = useState(0);
  const [puzzle, setPuzzle] = useState<TodayPuzzle | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);

  const [slots, setSlots] = useState<SlotInput[]>([]);
  const [active, setActive] = useState<{ idx: number; part: PartKey }>({ idx: 0, part: "onset" });
  const [glyphHistory, setGlyphHistory] = useState<SlotFeedback[][]>([]);
  const [serverGlyphChecks, setServerGlyphChecks] = useState(0);
  const [glyphError, setGlyphError] = useState<string | null>(null);
  const [tileSoundOn, setTileSoundOn] = useState(true);

  const [altitude, setAltitude] = useState(0);
  const [answerText, setAnswerText] = useState("");
  const [answerHistory, setAnswerHistory] = useState<AnswerResponse[]>([]);
  const [gaveUpReveal, setGaveUpReveal] = useState<GiveUpResponse | null>(null);
  const [confirmGiveUp, setConfirmGiveUp] = useState(false);
  const [answerError, setAnswerError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  const [showBoard, setShowBoard] = useState(false);
  const [showLogbook, setShowLogbook] = useState(false);
  const [localAdmin, setLocalAdmin] = useState(false);
  const [adminPreview, setAdminPreview] = useState<AdminPuzzlePreview | null>(null);
  const [adminBusy, setAdminBusy] = useState(false);
  const [showHowTo, setShowHowTo] = useState(() => {
    try {
      return !localStorage.getItem(HOWTO_STORAGE_KEY);
    } catch {
      return false;
    }
  });

  // Read-only boot path: never mints cookies or consumes player-write rate limit on page load.
  useEffect(() => {
    Promise.all([api.getGlyphSet(), api.listPuzzles(), api.getHealth().catch(() => null)])
      .then(([set, list, health]) => {
        setGlyphSet(set);
        setAvailablePuzzles(list);
        setLocalAdmin(Boolean(health?.localAdmin));
      })
      .catch((err: unknown) => {
        setLoadError(err instanceof Error ? err.message : "Failed to initialize game.");
      });
  }, [reloadTick]);

  useEffect(() => {
    const onPopState = () => {
      setSelectedNumber(parseAscentNumber(window.location.pathname));
    };
    window.addEventListener("popstate", onPopState);
    return () => window.removeEventListener("popstate", onPopState);
  }, []);

  useEffect(() => {
    let cancelled = false;
    setLoadError(null);
    const loader = selectedNumber === null ? api.getTodayPuzzle() : api.getPuzzle(selectedNumber);
    loader
      .then((loaded) => {
        if (cancelled) return;
        setPuzzle(loaded);
        const count = loaded.slotCount;
        const emptySlots: SlotInput[] = Array.from({ length: count }, () => ({
          onset: null,
          nucleus: null,
          coda: null,
        }));
        setActive({ idx: 0, part: "onset" });
        setGlyphError(null);
        setAnswerText("");
        setAnswerError(null);
        setConfirmGiveUp(false);
        setAdminPreview(null);

        const sess = loaded.session;
        if (sess) {
          setAltitude(sess.altitude);
          setServerGlyphChecks(sess.glyphChecks);
          setGlyphHistory(sess.glyphHistory);
          setSlots(sess.lastSlots && sess.lastSlots.length === count ? sess.lastSlots : emptySlots);
          setAnswerHistory(sess.answers);
          setGaveUpReveal(
            sess.gaveUp && sess.heard && sess.answer
              ? { altitude: sess.altitude, heard: sess.heard, answer: sess.answer }
              : null
          );
        } else {
          setAltitude(0);
          setServerGlyphChecks(0);
          setGlyphHistory([]);
          setSlots(emptySlots);
          setAnswerHistory([]);
          setGaveUpReveal(null);
        }
      })
      .catch((err: unknown) => {
        if (cancelled) return;
        setLoadError(err instanceof Error ? err.message : "Failed to load ascent.");
      });
    return () => {
      cancelled = true;
    };
  }, [selectedNumber, reloadTick]);

  const navigateToAscent = useCallback((num: number) => {
    const nextPath = ascentPath(num);
    if (window.location.pathname !== nextPath) {
      window.history.pushState({}, "", nextPath);
    }
    setSelectedNumber(num);
  }, []);

  const closeHowTo = useCallback(() => {
    setShowHowTo(false);
    try {
      localStorage.setItem(HOWTO_STORAGE_KEY, "1");
    } catch {
      // Ignore storage failures
    }
  }, []);

  const closeBoard = useCallback(() => setShowBoard(false), []);
  const closeLogbook = useCallback(() => setShowLogbook(false), []);
  const handleRestored = useCallback(() => setReloadTick((t) => t + 1), []);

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
  const sessionEnded = !!solvedResponse || !!gaveUpReveal;
  const latestFeedback = glyphHistory.length > 0 ? glyphHistory[glyphHistory.length - 1] : null;
  const totalGlyphChecks = serverGlyphChecks;
  const wordCount = useMemo(() => revealedWordCount(answerHistory), [answerHistory]);

  const setPartValue = (value: string | null) => {
    if (value !== null && tileSoundOn) {
      playPhonemeSound(value);
    }
    setSlots((prev) =>
      prev.map((s, i) => (i === active.idx ? { ...s, [active.part]: value } : s))
    );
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
    setGlyphError(null);
    setSubmitting(true);
    try {
      const res = await api.submitGlyphsFor(puzzle.number, slots);
      setGlyphHistory((prev) => [...prev, res.slots]);
      setServerGlyphChecks((n) => n + 1);
      setAltitude(res.altitude);
    } catch (err: unknown) {
      setGlyphError(err instanceof Error ? err.message : "Could not check sounds.");
    } finally {
      setSubmitting(false);
    }
  };

  const handleAnswerSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!puzzle || !answerText.trim() || sessionEnded) return;
    setAnswerError(null);
    setConfirmGiveUp(false);
    setSubmitting(true);
    try {
      const res = await api.submitAnswerFor(puzzle.number, answerText.trim());
      setAnswerHistory((prev) => [...prev, res]);
      setAltitude(res.altitude);
      setAnswerText("");
    } catch (err: unknown) {
      setAnswerError(err instanceof Error ? err.message : "Could not check answer.");
    } finally {
      setSubmitting(false);
    }
  };

  const handleGiveUp = async () => {
    if (!puzzle || sessionEnded) return;
    if (!confirmGiveUp) {
      setConfirmGiveUp(true);
      return;
    }
    setConfirmGiveUp(false);
    setAnswerError(null);
    setSubmitting(true);
    try {
      const res = await api.giveUp(puzzle.number);
      setGaveUpReveal(res);
      setAltitude(res.altitude);
    } catch (err: unknown) {
      setAnswerError(err instanceof Error ? err.message : "Could not end ascent.");
    } finally {
      setSubmitting(false);
    }
  };

  const handleAdminPeek = async () => {
    if (!puzzle) return;
    if (adminPreview && adminPreview.number === puzzle.number) {
      setAdminPreview(null);
      return;
    }
    setAdminBusy(true);
    try {
      setAdminPreview(await api.adminPreviewPuzzle(puzzle.number));
    } catch (err: unknown) {
      setAnswerError(err instanceof Error ? err.message : "Could not load admin preview.");
    } finally {
      setAdminBusy(false);
    }
  };

  const handleAdminReset = async () => {
    if (!puzzle) return;
    setAdminBusy(true);
    try {
      await api.adminResetSession(puzzle.number);
      setAdminPreview(null);
      setReloadTick((t) => t + 1);
    } catch (err: unknown) {
      setAnswerError(err instanceof Error ? err.message : "Could not reset ascent.");
    } finally {
      setAdminBusy(false);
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

  const currentNumber = puzzle.number;
  const currentIdx = availablePuzzles.findIndex((p) => p.number === currentNumber);
  const prevPuzzle = currentIdx > 0 ? availablePuzzles[currentIdx - 1] : null;
  const nextPuzzle =
    currentIdx >= 0 && currentIdx < availablePuzzles.length - 1
      ? availablePuzzles[currentIdx + 1]
      : null;

  const todayIso = localDateIso();
  const maxAltitude = puzzle.maxAltitude || 1000;
  const isVowelPart = active.part === "nucleus";

  return (
    <main className="shell">
      <HowToPlayModal open={showHowTo} onClose={closeHowTo} />
      <LeaderboardModal open={showBoard} puzzleNumber={currentNumber} onClose={closeBoard} />
      <LogbookModal
        open={showLogbook}
        onRestored={handleRestored}
        onSelectAscent={navigateToAscent}
        onClose={closeLogbook}
      />

      {localAdmin && (
        <section className="admin-bar" aria-label="Local admin controls">
          <div className="admin-bar-row">
            <span className="admin-badge">
              🛠 Local Admin · {availablePuzzles.length} ascents unlocked
              {puzzle.date > todayIso ? " (future)" : ""}
            </span>
            <div className="admin-actions">
              <button
                type="button"
                className="btn-toggle"
                disabled={adminBusy}
                onClick={handleAdminPeek}
              >
                {adminPreview ? "Hide answer" : "Peek answer"}
              </button>
              <button
                type="button"
                className="btn-toggle"
                disabled={adminBusy}
                onClick={handleAdminReset}
              >
                Reset ascent
              </button>
            </div>
          </div>
          {adminPreview && (
            <div className="admin-preview">
              <div>
                <strong>Heard:</strong> « {adminPreview.heard} » · <strong>Answer:</strong>{" "}
                {adminPreview.answer}
              </div>
              <div className="muted small">
                Accepted: {adminPreview.accepted.join(", ")} · Slots:{" "}
                {adminPreview.slots
                  .map((s) =>
                    [s.onset, s.nucleus, s.coda].filter(Boolean).join("")
                  )
                  .join(" | ")}
              </div>
            </div>
          )}
        </section>
      )}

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
            <button
              type="button"
              className="btn-icon"
              onClick={() => setShowBoard(true)}
              aria-label="Leaderboard"
              title="Leaderboard"
            >
              🏆
            </button>
            <button
              type="button"
              className="btn-icon"
              onClick={() => setShowLogbook(true)}
              aria-label="Logbook"
              title="Logbook (Carnet)"
            >
              📓
            </button>
          </div>
          <div className="ascent-nav">
            {availablePuzzles.length > 1 ? (
              <>
                <button
                  type="button"
                  className="nav-step"
                  disabled={!prevPuzzle}
                  onClick={() => prevPuzzle && navigateToAscent(prevPuzzle.number)}
                  aria-label="Previous ascent"
                  title="Previous ascent"
                >
                  ←
                </button>
                <select
                  className="ascent-select"
                  aria-label="Select ascent"
                  value={currentNumber}
                  onChange={(e) => navigateToAscent(Number(e.target.value))}
                >
                  {availablePuzzles.map((p) => (
                    <option key={p.number} value={p.number}>
                      Ascent #{p.number}
                      {localAdmin ? ` · ${p.date}${p.date > todayIso ? " ★" : ""}` : ""}
                    </option>
                  ))}
                </select>
                <button
                  type="button"
                  className="nav-step"
                  disabled={!nextPuzzle}
                  onClick={() => nextPuzzle && navigateToAscent(nextPuzzle.number)}
                  aria-label="Next ascent"
                  title="Next ascent"
                >
                  →
                </button>
              </>
            ) : (
              <span className="subtitle">Ascent #{puzzle.number}</span>
            )}
            <span className="subtitle">· {puzzle.date}</span>
          </div>
        </div>
        <div className="altitude-box" aria-label={`Altitude ${altitude} of ${maxAltitude} metres`}>
          <div className="altitude-val">
            {solvedResponse ? "▲ " : gaveUpReveal ? "△ " : ""}
            {altitude} m
            <span className="altitude-peak"> / {maxAltitude} m</span>
          </div>
          <div className="altitude-bar">
            <div
              className="altitude-fill"
              style={{ width: `${Math.min(100, (altitude / maxAltitude) * 100)}%` }}
            />
          </div>
        </div>
      </header>

      {/* Step 1: Écoute */}
      <section className="card">
        <div className="section-head">
          <div className="title-row">
            <h2>1. Écoute</h2>
            <span className="sound-badge">🔊 Sound on</span>
          </div>
          <span className="muted">Sounds French. Means English.</span>
        </div>
        <AudioPlayer
          key={currentNumber}
          src={puzzle.clipUrl}
          rhythm={puzzle.rhythm}
          hasGuessed={answerHistory.length > 0 || totalGlyphChecks > 0}
          onListen={() => void api.recordListen(currentNumber)}
        />
      </section>

      {/* Step 2: Réponse (Required) */}
      <section className="card">
        <div className="section-head">
          <h2>2. Réponse</h2>
          <span className="muted">
            {wordCount
              ? `${wordCount} ${wordCount === 1 ? "word" : "words"}`
              : "Guess to reveal word count"}
          </span>
        </div>

        {solvedResponse ? (
          <div className="summit-banner">
            <div className="summit-head">
              <div>
                <div className="summit-title">▲ Summit reached — {altitude} m</div>
                <p className="summit-heard">
                  Heard: <em>« {solvedResponse.heard} »</em>
                </p>
                <p className="summit-answer">Answer: {solvedResponse.answer}</p>
              </div>
              <div className="summit-actions">
                <button type="button" className="btn-toggle" onClick={() => setShowBoard(true)}>
                  🏆 Leaderboard
                </button>
                {nextPuzzle && (
                  <button
                    type="button"
                    className="btn-primary"
                    onClick={() => navigateToAscent(nextPuzzle.number)}
                  >
                    Ascent #{nextPuzzle.number} →
                  </button>
                )}
              </div>
            </div>
          </div>
        ) : gaveUpReveal ? (
          <div className="giveup-banner">
            <div className="summit-head">
              <div>
                <div className="giveup-title">△ Ascent ended — {altitude} m kept</div>
                <p className="summit-heard">
                  Heard: <em>« {gaveUpReveal.heard} »</em>
                </p>
                <p className="summit-answer">Answer: {gaveUpReveal.answer}</p>
              </div>
              <div className="summit-actions">
                <button type="button" className="btn-toggle" onClick={() => setShowBoard(true)}>
                  🏆 Leaderboard
                </button>
                {nextPuzzle && (
                  <button
                    type="button"
                    className="btn-primary"
                    onClick={() => navigateToAscent(nextPuzzle.number)}
                  >
                    Ascent #{nextPuzzle.number} →
                  </button>
                )}
              </div>
            </div>
          </div>
        ) : (
          <>
            <form className="answer-form" onSubmit={handleAnswerSubmit}>
              <input
                id="answer-input"
                name="answer"
                type="text"
                value={answerText}
                onChange={(e) => setAnswerText(e.target.value)}
                placeholder={
                  wordCount
                    ? `Guess the ${wordCount}-word English phrase…`
                    : "Take a guess to reveal how many words…"
                }
                maxLength={120}
                autoComplete="off"
              />
              <button type="submit" className="btn-primary" disabled={submitting || !answerText.trim()}>
                Climb
              </button>
            </form>
            {(answerHistory.length > 0 || totalGlyphChecks > 0) && (
              <div className="giveup-row">
                {confirmGiveUp ? (
                  <div className="giveup-confirm">
                    <span className="muted small">End this ascent and reveal the answer?</span>
                    <button
                      type="button"
                      className="btn-toggle"
                      disabled={submitting}
                      onClick={handleGiveUp}
                    >
                      Confirm give up
                    </button>
                    <button
                      type="button"
                      className="btn-link"
                      onClick={() => setConfirmGiveUp(false)}
                    >
                      Cancel
                    </button>
                  </div>
                ) : (
                  <button
                    type="button"
                    className="btn-link muted-link"
                    disabled={submitting}
                    onClick={handleGiveUp}
                  >
                    Reveal answer &amp; keep {altitude} m
                  </button>
                )}
              </div>
            )}
          </>
        )}

        {answerError && <p className="error-inline">{answerError}</p>}

        {answerHistory.length > 0 && (
          <div className="word-history">
            {answerHistory.map((attempt, idx) => (
              <div key={idx} className="word-row">
                {padAttemptWords(attempt).map((tile, ti) => (
                  <span
                    key={ti}
                    className={`word-chip word-${tile.status}`}
                    aria-label={tile.word ?? `missing word ${ti + 1}`}
                  >
                    {tile.word ?? "___"}
                  </span>
                ))}
              </div>
            ))}
          </div>
        )}
      </section>

      {/* Optional: Sound Decoder (always open, below required steps) */}
      <section className="card card-optional" aria-labelledby="decoder-heading">
        <div className="section-head">
          <div>
            <h2 id="decoder-heading">Sound Decoder (optional)</h2>
            <p className="muted small">
              Stuck? Spell out each syllable by sound to unlock clues. Unlimited checks — score impact
              caps after 4 checks.
            </p>
          </div>
        </div>

        <p className="decoder-howto">
          <strong>How it works:</strong> Each card is 1 syllable (<strong>Start</strong> +{" "}
          <strong>Vowel</strong> + <strong>End</strong>; Start &amp; End can be left blank). Tap a
          slot, tap a sound tile below to hear &amp; place it, then tap <strong>Check sounds</strong>.
        </p>

        <div
          className="slot-grid"
          style={{ "--slot-count": slots.length } as React.CSSProperties}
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
                        aria-pressed={isSelected}
                        aria-label={`Syllable ${idx + 1} ${PART_LABEL[part]} (${
                          cGlyph?.hint ?? vGlyph?.hint ?? "empty"
                        })`}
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
            <button
              type="button"
              className={`btn-pill ${tileSoundOn ? "active" : ""}`}
              aria-pressed={tileSoundOn}
              onClick={() => setTileSoundOn((v) => !v)}
            >
              {tileSoundOn ? "🔊 Sound on" : "🔇 Muted"}
            </button>
            <button type="button" className="btn-link" onClick={() => setPartValue(null)}>
              Clear slot
            </button>
          </div>
        </div>

        <div className={`palette-grid ${isVowelPart ? "palette-vowels" : "palette-consonants"}`}>
          {isVowelPart
            ? glyphSet.vowels.map((v) => (
                <button
                  key={v.id}
                  type="button"
                  className="glyph-tile"
                  onClick={() => setPartValue(v.id)}
                  aria-label={`Vowel ${v.hint} (${v.ipa})`}
                  title={`"${v.hint}" · IPA /${v.ipa}/ (${v.height} ${v.backness})`}
                >
                  <span className="tile-label">
                    <span className="tile-hint">{v.hint}</span>
                    <span className="tile-ipa">/{v.ipa}/</span>
                  </span>
                  <VowelSvg glyph={v} size={26} />
                </button>
              ))
            : glyphSet.consonants.map((c) => (
                <button
                  key={c.id}
                  type="button"
                  className="glyph-tile"
                  onClick={() => setPartValue(c.id)}
                  aria-label={`Consonant ${c.hint} (${c.ipa})`}
                  title={`"${c.hint}" · IPA /${c.ipa}/ (${c.place} ${c.manner})`}
                >
                  <span className="tile-label">
                    <span className="tile-hint">{c.hint}</span>
                    <span className="tile-ipa">/{c.ipa}/</span>
                  </span>
                  <ConsonantSvg glyph={c} size={26} />
                </button>
              ))}
        </div>

        <div className="action-row">
          <button
            type="button"
            className="btn-primary check-sounds-btn"
            disabled={submitting}
            onClick={handleGlyphSubmit}
          >
            {sessionEnded
              ? "Check sounds (practice)"
              : totalGlyphChecks > 0
                ? `Check sounds (${totalGlyphChecks} ${totalGlyphChecks === 1 ? "check" : "checks"})`
                : "Check sounds"}
          </button>
          <span className="muted small">Green = exact · Amber = similar sound · Gray = miss</span>
        </div>
        {glyphError && <p className="error-inline">{glyphError}</p>}

        <aside className="legend-subtle" aria-label="Glyph shape key">
          <div className="legend-title">Glyph shape key</div>
          <p>
            <strong>Consonants (Visible Speech):</strong> shape = manner (bar=stop, wave=fricative,
            loop=nasal, hook=liquid, arc=glide) · direction = mouth place (← lips, ↑ tip, → back, ↓
            throat) · dot = voiced (●) vs voiceless (○).
          </p>
          <p>
            <strong>Vowels (Chladni plates):</strong> round = rounded lips, square = unrounded ·
            lines = tongue height &amp; backness.
          </p>
        </aside>
      </section>
    </main>
  );
}
