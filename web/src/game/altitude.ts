import type { AnswerResponse, SlotFeedback } from "../api/client";

/**
 * Pure M1 altitude calculation (0..1000 m, monotonic):
 * - Glyphs: up to 400 m split evenly across slots, decaying x0.8 per attempt.
 * - Summit: up to 600 m decaying x0.85 per wrong answer; unclaimed slots credited at next-attempt rate.
 */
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
    const decay = Math.pow(0.8, attemptIdx);
    attempt.forEach((fb) => {
      const idx = Number(fb.index);
      if (fb.solved && !claimed.has(idx)) {
        claimed.add(idx);
        glyphMetres += perSlot * decay;
      }
    });
  });

  const solved = answerHistory.some((a) => a.solved);
  if (solved) {
    const unclaimedCount = slotCount - claimed.size;
    const nextDecay = Math.pow(0.8, glyphHistory.length);
    glyphMetres += unclaimedCount * perSlot * nextDecay;
    const wrongAnswers = answerHistory.filter((a) => !a.solved).length;
    const summitMetres = 600 * Math.pow(0.85, wrongAnswers);
    return Math.floor(glyphMetres + summitMetres);
  }

  return Math.floor(glyphMetres);
}
