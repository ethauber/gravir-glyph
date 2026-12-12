import { describe, expect, it } from "vitest";
import glyphSet from "../../../glyphs/glyph-set.json";

describe("glyph-set.json contract", () => {
  it("has unique consonant IDs and visually distinct (place, manner, voiced) tuples", () => {
    const ids = new Set<string>();
    const visuals = new Set<string>();
    for (const c of glyphSet.consonants) {
      expect(ids.has(c.id)).toBe(false);
      ids.add(c.id);
      const key = `${c.place}:${c.manner}:${c.voiced}`;
      expect(visuals.has(key)).toBe(false);
      visuals.add(key);
    }
    expect(glyphSet.consonants.length).toBeGreaterThanOrEqual(12);
  });

  it("has unique vowel IDs and visually distinct (chladni, rounded) tuples", () => {
    const ids = new Set<string>();
    const visuals = new Set<string>();
    for (const v of glyphSet.vowels) {
      expect(ids.has(v.id)).toBe(false);
      ids.add(v.id);
      const key = `${v.chladni.join("x")}:${v.rounded}`;
      expect(visuals.has(key)).toBe(false);
      visuals.add(key);
    }
    expect(glyphSet.vowels.length).toBeGreaterThanOrEqual(8);
  });
});
