import { describe, expect, it } from "vitest";
import { ascentPath, localDateIso, parseAscentNumber } from "./ascent-route";

describe("ascent-route", () => {
  it("parses valid /ascent/:number paths", () => {
    expect(parseAscentNumber("/ascent/1")).toBe(1);
    expect(parseAscentNumber("/ascent/42/")).toBe(42);
  });

  it("returns null for root and invalid paths", () => {
    expect(parseAscentNumber("/")).toBeNull();
    expect(parseAscentNumber("/ascent/0")).toBeNull();
    expect(parseAscentNumber("/ascent/abc")).toBeNull();
    expect(parseAscentNumber("/other/3")).toBeNull();
  });

  it("formats canonical ascent URLs", () => {
    expect(ascentPath(3)).toBe("/ascent/3");
  });

  it("formats local calendar date with zero-padded month and day", () => {
    expect(localDateIso(new Date(2026, 0, 5, 23, 59))).toBe("2026-01-05");
    expect(localDateIso(new Date(2026, 11, 12, 20, 5))).toBe("2026-12-12");
  });
});
