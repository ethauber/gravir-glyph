import type { AnswerResponse } from "../api/client";

export interface WordSlotState {
  index: number;
  word: string | null;
}

export interface WordProgress {
  wordCount: number;
  slots: WordSlotState[];
}

/**
 * After the player's first guess, reveals the target word count as blank placeholders
 * and locks in any exact word positions discovered across attempts.
 */
export function buildWordProgress(answerHistory: AnswerResponse[]): WordProgress | null {
  if (answerHistory.length === 0) return null;

  const latest = answerHistory[answerHistory.length - 1];
  const wordCount = Math.max(1, Number(latest.targetWordCount) || latest.words.length || 1);
  const slots: WordSlotState[] = Array.from({ length: wordCount }, (_, index) => ({
    index,
    word: null,
  }));

  for (const attempt of answerHistory) {
    attempt.words.forEach((w, idx) => {
      if (idx < wordCount && w.status === "exact") {
        slots[idx] = { index: idx, word: w.word };
      }
    });
  }

  return { wordCount, slots };
}
