import { describe, expect, it } from "vitest";
import { padAttemptWords, revealedWordCount } from "./word-progress";
import type { AnswerResponse, WordFeedback } from "../api/client";

const guess = (words: WordFeedback[], targetWordCount = 3, solved = false): AnswerResponse => ({
  solved,
  words,
  targetWordCount,
  altitude: 0,
  heard: solved ? "Qu'eau fit, hors thé ?" : null,
  answer: solved ? "Coffee or tea?" : null,
});

describe("word-progress (Wordle-style per-row padding)", () => {
  it("hides word count before the first guess and reveals it after", () => {
    expect(revealedWordCount([])).toBeNull();
    expect(revealedWordCount([guess([{ word: "hello", status: "absent" }], 3)])).toBe(3);
  });

  it("pads short guesses with blank tiles up to targetWordCount", () => {
    const row = padAttemptWords(guess([{ word: "coffee", status: "exact" }], 3));
    expect(row).toEqual([
      { word: "coffee", status: "exact" },
      { word: null, status: "blank" },
      { word: null, status: "blank" },
    ]);
  });

  it("keeps each guess row independent so separate partial matches never look solved", () => {
    const row1 = padAttemptWords(guess([
      { word: "get", status: "exact" },
      { word: "milk", status: "absent" },
    ], 2));
    const row2 = padAttemptWords(guess([
      { word: "cat", status: "absent" },
      { word: "ready", status: "exact" },
    ], 2));

    expect(row1).toEqual([
      { word: "get", status: "exact" },
      { word: "milk", status: "absent" },
    ]);
    expect(row2).toEqual([
      { word: "cat", status: "absent" },
      { word: "ready", status: "exact" },
    ]);
  });

  it("preserves all words when a guess is longer than targetWordCount", () => {
    const row = padAttemptWords(guess([
      { word: "coffee", status: "exact" },
      { word: "or", status: "exact" },
      { word: "tea", status: "exact" },
      { word: "please", status: "exact" },
    ], 3, true));

    expect(row).toHaveLength(4);
    expect(row.every((t) => t.status === "exact")).toBe(true);
  });
});
