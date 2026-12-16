import { describe, expect, it } from "vitest";
import { shouldShowAudioNudge } from "./audio-nudge";

describe("shouldShowAudioNudge", () => {
  it("stays hidden on a single tap or spaced-out taps", () => {
    expect(shouldShowAudioNudge([10_000], false, false, 11_000)).toBe(false);
    expect(shouldShowAudioNudge([1_000, 12_000], false, false, 13_000)).toBe(false);
  });

  it("triggers when Play is tapped 2+ times within 8 seconds without guessing", () => {
    expect(shouldShowAudioNudge([10_000, 14_000], false, false, 14_500)).toBe(true);
    expect(shouldShowAudioNudge([10_000, 12_000, 15_000], false, false, 15_100)).toBe(true);
  });

  it("stays hidden if the player has already guessed or dismissed the nudge", () => {
    expect(shouldShowAudioNudge([10_000, 12_000], true, false, 12_500)).toBe(false);
    expect(shouldShowAudioNudge([10_000, 12_000], false, true, 12_500)).toBe(false);
  });
});
