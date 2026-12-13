import { localDateIso } from "../game/ascent-route";
import type { components } from "./schema";

export type GlyphSetData = components["schemas"]["GlyphSetData"];
export type ConsonantGlyph = components["schemas"]["ConsonantGlyph"];
export type VowelGlyph = components["schemas"]["VowelGlyph"];
export type PuzzleSummary = components["schemas"]["PuzzleSummary"];
export type TodayPuzzle = components["schemas"]["TodayPuzzleResponse"];
export type SlotInput = components["schemas"]["SlotInput"];
export type SlotFeedback = components["schemas"]["SlotFeedback"];
export type GlyphSubmissionResponse = components["schemas"]["GlyphSubmissionResponse"];
export type AnswerResponse = components["schemas"]["AnswerResponse"];
export type WordFeedback = components["schemas"]["WordFeedback"];

async function requestJson<T>(url: string, init?: RequestInit): Promise<T> {
  const res = await fetch(url, {
    headers: { "Content-Type": "application/json" },
    ...init,
  });
  if (!res.ok) {
    const msg = await res.text().catch(() => res.statusText);
    throw new Error(msg || `HTTP ${res.status}`);
  }
  return (await res.json()) as T;
}

export const api = {
  getGlyphSet: () => requestJson<GlyphSetData>("/api/glyphs/set"),
  listPuzzles: () => requestJson<PuzzleSummary[]>(`/api/puzzles?date=${encodeURIComponent(localDateIso())}`),
  getTodayPuzzle: () => requestJson<TodayPuzzle>(`/api/puzzle/today?date=${encodeURIComponent(localDateIso())}`),
  getPuzzle: (number: number) =>
    requestJson<TodayPuzzle>(`/api/puzzles/${number}?date=${encodeURIComponent(localDateIso())}`),
  submitGlyphsFor: (number: number, slots: SlotInput[]) =>
    requestJson<GlyphSubmissionResponse>(`/api/puzzles/${number}/glyphs?date=${encodeURIComponent(localDateIso())}`, {
      method: "POST",
      body: JSON.stringify({ slots }),
    }),
  submitAnswerFor: (number: number, text: string) =>
    requestJson<AnswerResponse>(`/api/puzzles/${number}/answer?date=${encodeURIComponent(localDateIso())}`, {
      method: "POST",
      body: JSON.stringify({ text }),
    }),
};
