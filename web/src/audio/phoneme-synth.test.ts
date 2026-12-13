import { describe, expect, it } from "vitest";
import glyphSet from "../../../glyphs/glyph-set.json";
import { PHONEME_ACOUSTICS } from "./phoneme-synth";

describe("phoneme-synth acoustic map", () => {
  it("defines an acoustic profile for every consonant and vowel in glyph-set.json", () => {
    for (const c of glyphSet.consonants) {
      const spec = PHONEME_ACOUSTICS[c.id];
      expect(spec, `missing consonant acoustic for ${c.id}`).toBeDefined();
      expect(spec.kind).not.toBe("vowel");
    }

    for (const v of glyphSet.vowels) {
      const spec = PHONEME_ACOUSTICS[v.id];
      expect(spec, `missing vowel acoustic for ${v.id}`).toBeDefined();
      expect(spec.kind).toBe("vowel");
    }
  });
});
