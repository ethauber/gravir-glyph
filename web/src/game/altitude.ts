import type { AnswerResponse, SlotFeedback } from "../api/client";

/** Minimum multiplier for glyph credit so unlimited decoder checks have a bounded score impact. */
export const MIN_GLYPH_DECAY = 0.4;

/**
 * Pure M1 altitude calculation (0..1000 m, strictly monotonic):
 * - Glyphs: up to 400 m split evenly across slots, decaying x0.8 per attempt down to a 40% floor
 *   (unlimited checks allowed; score impact caps after 4 checks).
 * - Words (before summit): progressive climb based on exact (1.0) + present (0.45)
 *   word matches relative to targetWordCount, capped at 90% of that attempt's summit share.
 * - Summit: up to 600 m decaying x0.85 per wrong answer + unclaimed glyph credit at next attempt rate.
 *   Never drops below previously reached altitude.
 */
export function glyphDecayForAttempt(attemptIndex: number): number {
  return Math.max(MIN_GLYPH_DECAY, Math.pow(0.8, attemptIndex));
}

export function computeAltitude(
  slotCount: number,
  glyphHistory: SlotFeedback[][],
  answerHistory: AnswerResponse[]
): number {
  if (slotCount <= 0) return 0;

  const perSlot = 400 / slotCount;
  let glyphMetres = 0;
  const claimed = new Set<number>();

  glyphHistory.forEach((attempt, attemptIdx) => {
    const decay = glyphDecayForAttempt(attemptIdx);
    attempt.forEach((fb) => {
      const idx = Number(fb.index);
      if (fb.solved && !claimed.has(idx)) {
        claimed.add(idx);
        glyphMetres += perSlot * decay;
      }
    });
  });

  // Progressive climb from partial word guesses (takes best achieved so altitude never drops)
  let bestWordMetres = 0;
  let wrongCount = 0;
  let solved = false;

  for (const attempt of answerHistory) {
    if (attempt.solved) {
      solved = true;
      break;
    }
    const targetWords = Math.max(1, Number(attempt.targetWordCount) || attempt.words.length || 1);
    let exact = 0;
    let present = 0;
    for (const w of attempt.words) {
      if (w.status === "exact") exact++;
      else if (w.status === "present") present++;
    }
    const closeness = Math.min(0.9, (exact + 0.45 * present) / targetWords);
    const attemptPotential = 600 * Math.pow(0.85, wrongCount);
    bestWordMetres = Math.max(bestWordMetres, attemptPotential * closeness);
    wrongCount++;
  }

  const preSummitAltitude = Math.floor(glyphMetres + bestWordMetres);

  if (solved) {
    const unclaimedCount = slotCount - claimed.size;
    const nextDecay = glyphDecayForAttempt(glyphHistory.length);
    const totalGlyphMetres = glyphMetres + unclaimedCount * perSlot * nextDecay;
    const summitMetres = 600 * Math.pow(0.85, wrongCount);
    return Math.max(preSummitAltitude, Math.floor(totalGlyphMetres + summitMetres));
  }

  return preSummitAltitude;
}
