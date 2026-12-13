import type { AnswerResponse, WordFeedback } from "../api/client";

export interface DisplayWordTile {
  word: string | null;
  status: "exact" | "present" | "absent" | "blank";
}

/** Returns the revealed target word count after at least one guess, or null before guessing. */
export function revealedWordCount(answerHistory: AnswerResponse[]): number | null {
  if (answerHistory.length === 0) return null;
  const latest = answerHistory[answerHistory.length - 1];
  return Math.max(1, Number(latest.targetWordCount) || latest.words.length || 1);
}

/**
 * Pads a single guess row with blank placeholder tiles up to targetWordCount
 * so every row reflects its own evaluation (Wordle-style) without cross-row contradictions.
 */
export function padAttemptWords(attempt: AnswerResponse): DisplayWordTile[] {
  const targetCount = Math.max(1, Number(attempt.targetWordCount) || attempt.words.length || 1);
  const tiles: DisplayWordTile[] = attempt.words.map((w: WordFeedback) => ({
    word: w.word,
    status: (w.status === "exact" || w.status === "present" ? w.status : "absent"),
  }));

  while (tiles.length < targetCount) {
    tiles.push({ word: null, status: "blank" });
  }

  return tiles;
}
