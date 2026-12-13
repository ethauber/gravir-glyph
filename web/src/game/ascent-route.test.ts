import { describe, expect, it } from "vitest";
import { ascentPath, parseAscentNumber } from "./ascent-route";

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
});
