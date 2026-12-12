import { describe, expect, it } from "vitest";
import { computeAltitude } from "./altitude";
import type { AnswerResponse, SlotFeedback } from "../api/client";

const slot = (index: number, solved: boolean): SlotFeedback => ({
  index,
  onset: solved ? "exact" : "wrong",
  nucleus: solved ? "exact" : "wrong",
  coda: null,
  solved,
  soundHint: solved ? "ko" : null,
});

const answer = (solved: boolean): AnswerResponse => ({
  solved,
  words: [],
  heard: solved ? "Qu'eau fit" : null,
  answer: solved ? "Coffee or tea?" : null,
});

describe("computeAltitude", () => {
  it("gives full 1000m on immediate summit with zero glyph submissions", () => {
    expect(computeAltitude(4, [], [answer(true)])).toBe(1000);
  });

  it("never decreases across submissions", () => {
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
    // 400 glyph credit at next attempt (0 -> 1.0) + 600 * 0.85 = 910
    expect(alt).toBe(910);
  });
});
