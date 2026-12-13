import { describe, expect, it } from "vitest";
import { activeSyllableAt, buildSyllableSpans, computeWaveformBars } from "./waveform";

describe("waveform utilities", () => {
  it("normalizes PCM audio into bounded bar heights", () => {
    const samples = new Float32Array([0, 0, 0.5, -0.5, 1.0, -1.0, 0.25, -0.25]);
    const bars = computeWaveformBars(samples, 4);
    expect(bars).toHaveLength(4);
    expect(bars[0]).toBeCloseTo(0.12, 2); // silence floor
    expect(bars[2]).toBeCloseTo(1.0, 2);  // peak bar
    expect(bars[1]).toBeGreaterThan(bars[3]);
  });

  it("handles empty or silent buffers safely", () => {
    expect(computeWaveformBars(new Float32Array(0), 6)).toHaveLength(6);
    const silent = computeWaveformBars(new Float32Array(100), 5);
    expect(silent.every((b) => b === 0.15)).toBe(true);
  });

  it("maps progress across rhythm-weighted syllable spans", () => {
    const spans = buildSyllableSpans(["long", "short", "short", "long"]);
    expect(spans).toHaveLength(4);
    expect(spans[0].start).toBe(0);
    expect(spans[3].end).toBe(1);
    expect(spans[0].end - spans[0].start).toBeGreaterThan(spans[1].end - spans[1].start);

    expect(activeSyllableAt(0, spans)).toBe(-1);
    expect(activeSyllableAt(0.1, spans)).toBe(0);
    expect(activeSyllableAt(0.45, spans)).toBe(1);
    expect(activeSyllableAt(0.95, spans)).toBe(3);
  });
});
