import { describe, expect, it } from "vitest";
import { buildWordProgress } from "./word-progress";
import type { AnswerResponse, WordFeedback } from "../api/client";

const guess = (words: WordFeedback[], targetWordCount = 3, solved = false): AnswerResponse => ({
  solved,
  words,
  targetWordCount,
  heard: solved ? "Qu'eau fit, hors thé ?" : null,
  answer: solved ? "Coffee or tea?" : null,
});

describe("buildWordProgress", () => {
  it("hides word count before the first guess", () => {
    expect(buildWordProgress([])).toBeNull();
  });

  it("reveals blank placeholders for all target words after first guess", () => {
    const progress = buildWordProgress([guess([{ word: "hello", status: "absent" }], 3)]);
    expect(progress).toEqual({
      wordCount: 3,
      slots: [
        { index: 0, word: null },
        { index: 1, word: null },
        { index: 2, word: null },
      ],
    });
  });

  it("accumulates exact words across attempts while keeping unsolved slots blank", () => {
    const progress = buildWordProgress([
      guess([
        { word: "coffee", status: "exact" },
        { word: "and", status: "absent" },
      ], 3),
      guess([
        { word: "tea", status: "present" },
        { word: "or", status: "exact" },
        { word: "milk", status: "absent" },
      ], 3),
    ]);

    expect(progress).toEqual({
      wordCount: 3,
      slots: [
        { index: 0, word: "coffee" },
        { index: 1, word: "or" },
        { index: 2, word: null },
      ],
    });
  });
});
