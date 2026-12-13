import { describe, expect, it } from "vitest";
import { computeAltitude } from "./altitude";
import type { AnswerResponse, SlotFeedback, WordFeedback } from "../api/client";

const slot = (index: number, solved: boolean): SlotFeedback => ({
  index,
  onset: solved ? "exact" : "wrong",
  nucleus: solved ? "exact" : "wrong",
  coda: null,
  solved,
  soundHint: solved ? "ko" : null,
});

const answer = (solved: boolean, words: WordFeedback[] = [], targetWordCount = 3): AnswerResponse => ({
  solved,
  words,
  targetWordCount,
  altitude: 0,
  heard: solved ? "Qu'eau fit" : null,
  answer: solved ? "Coffee or tea?" : null,
});

describe("computeAltitude", () => {
  it("gives full 1000m on immediate summit with zero glyph submissions", () => {
    expect(computeAltitude(4, [], [answer(true)])).toBe(1000);
  });

  it("climbs progressively on partial word guesses before solving", () => {
    const guess1 = answer(false, [
      { word: "coffee", status: "exact" },
      { word: "or", status: "absent" },
      { word: "milk", status: "absent" },
    ], 3);
    const guess2 = answer(false, [
      { word: "coffee", status: "exact" },
      { word: "or", status: "exact" },
      { word: "sea", status: "absent" },
    ], 3);
    const guess3 = answer(true, [
      { word: "coffee", status: "exact" },
      { word: "or", status: "exact" },
      { word: "tea", status: "exact" },
    ], 3);

    const a1 = computeAltitude(4, [], [guess1]);
    const a2 = computeAltitude(4, [], [guess1, guess2]);
    const a3 = computeAltitude(4, [], [guess1, guess2, guess3]);

    expect(a1).toBe(200); // 1/3 of 600
    expect(a2).toBe(340); // 2/3 of 510
    expect(a3).toBe(833); // 400 + 600 * 0.85^2
    expect(a1).toBeGreaterThan(0);
    expect(a2).toBeGreaterThan(a1);
    expect(a3).toBeGreaterThan(a2);
  });

  it("never decreases when a later guess is worse than an earlier guess", () => {
    const goodGuess = answer(false, [
      { word: "coffee", status: "exact" },
      { word: "or", status: "exact" },
      { word: "sea", status: "absent" },
    ], 3);
    const worseGuess = answer(false, [
      { word: "tea", status: "present" },
      { word: "coffee", status: "present" },
      { word: "or", status: "present" },
    ], 3);

    const a1 = computeAltitude(4, [], [goodGuess]);
    const a2 = computeAltitude(4, [], [goodGuess, worseGuess]);

    expect(a1).toBe(400);
    expect(a2).toBe(400);
  });

  it("never decreases across glyph submissions", () => {
    const step1 = computeAltitude(4, [[slot(0, true), slot(1, false), slot(2, false), slot(3, false)]], []);
    const step2 = computeAltitude(
      4,
      [
        [slot(0, true), slot(1, false), slot(2, false), slot(3, false)],
        [slot(0, false), slot(1, true), slot(2, false), slot(3, false)],
      ],
      []
    );
    expect(step1).toBe(100);
    expect(step2).toBe(180); // 100 + 100*0.8
    expect(step2).toBeGreaterThanOrEqual(step1);
  });

  it("reduces summit gain on wrong answer attempts while crediting unclaimed slots", () => {
    const alt = computeAltitude(4, [], [answer(false), answer(true)]);
    expect(alt).toBe(910); // 400 + 600 * 0.85
  });

  it("caps glyph score decay at the 40% floor for unlimited decoder checks", () => {
    const emptyAttempt = [slot(0, false), slot(1, false), slot(2, false), slot(3, false)];
    const manyChecks = Array.from({ length: 12 }, () => emptyAttempt);
    // Even after 12 decoder checks, solving immediately still earns 400 * 0.4 + 600 = 760 m
    expect(computeAltitude(4, manyChecks, [answer(true)])).toBe(760);
    // And matching a slot on check #13 still earns 40% of its 100 m share = 40 m
    const withMatch = [...manyChecks, [slot(0, true), slot(1, false), slot(2, false), slot(3, false)]];
    expect(computeAltitude(4, withMatch, [])).toBe(40);
  });
});
