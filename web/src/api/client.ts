import { localDateIso } from "../game/ascent-route";
import type { components } from "./schema";

export type HealthResponse = components["schemas"]["HealthResponse"];
export type GlyphSetData = components["schemas"]["GlyphSetData"];
export type ConsonantGlyph = components["schemas"]["ConsonantGlyph"];
export type VowelGlyph = components["schemas"]["VowelGlyph"];
export type PuzzleSummary = components["schemas"]["PuzzleSummary"];
export type TodayPuzzle = components["schemas"]["TodayPuzzleResponse"];
export type SessionSnapshot = components["schemas"]["SessionSnapshot"];
export type SlotInput = components["schemas"]["SlotInput"];
export type SlotFeedback = components["schemas"]["SlotFeedback"];
export type GlyphSubmissionResponse = components["schemas"]["GlyphSubmissionResponse"];
export type AnswerResponse = components["schemas"]["AnswerResponse"];
export type WordFeedback = components["schemas"]["WordFeedback"];
export type GiveUpResponse = components["schemas"]["GiveUpResponse"];
export type PlayerProfile = components["schemas"]["PlayerProfile"];
export type RecoveryCodeResponse = components["schemas"]["RecoveryCodeResponse"];
export type LeaderboardResponse = components["schemas"]["LeaderboardResponse"];
export type OverallLeaderboardResponse = components["schemas"]["OverallLeaderboardResponse"];
export type AdminPuzzlePreview = components["schemas"]["AdminPuzzlePreview"];
export type MeProfileResponse = components["schemas"]["MeProfileResponse"];
export type HistoryResponse = components["schemas"]["HistoryResponse"];
export type ArchiveRevealResponse = components["schemas"]["ArchiveRevealResponse"];

export class ApiError extends Error {
  readonly status: number;

  constructor(status: number, message: string) {
    super(message);
    this.name = "ApiError";
    this.status = status;
  }
}

async function parseErrorMessage(res: Response): Promise<string> {
  const contentType = res.headers.get("content-type") ?? "";
  if (contentType.includes("json")) {
    try {
      const body = (await res.json()) as { detail?: string; title?: string } | string;
      if (typeof body === "string" && body.trim()) return body;
      if (typeof body === "object" && body !== null) {
        if (body.detail) return body.detail;
        if (body.title) return body.title;
      }
    } catch {
      // Fall through to status text
    }
  } else {
    const text = await res.text().catch(() => "");
    if (text.trim()) return text.trim();
  }
  return res.status === 429 ? "Too many requests — please wait a moment." : res.statusText || `HTTP ${res.status}`;
}

async function requestJson<T>(url: string, init?: RequestInit): Promise<T> {
  const res = await fetch(url, {
    credentials: "same-origin",
    headers: { "Content-Type": "application/json" },
    ...init,
  });
  if (!res.ok) {
    throw new ApiError(res.status, await parseErrorMessage(res));
  }
  return (await res.json()) as T;
}

const dateParam = () => `date=${encodeURIComponent(localDateIso())}`;

export const api = {
  getHealth: () => requestJson<HealthResponse>("/api/health"),
  getGlyphSet: () => requestJson<GlyphSetData>("/api/glyphs/set"),
  issueRecoveryCode: () => requestJson<RecoveryCodeResponse>("/api/player/recovery", { method: "POST" }),
  restorePlayer: (code: string) =>
    requestJson<PlayerProfile>("/api/player/restore", {
      method: "POST",
      body: JSON.stringify({ code }),
    }),
  setDisplayName: (displayName: string) =>
    requestJson<PlayerProfile>("/api/player/name", {
      method: "PUT",
      body: JSON.stringify({ displayName }),
    }),

  listPuzzles: () => requestJson<PuzzleSummary[]>(`/api/puzzles?${dateParam()}`),
  getTodayPuzzle: () => requestJson<TodayPuzzle>(`/api/puzzle/today?${dateParam()}`),
  getPuzzle: (number: number) => requestJson<TodayPuzzle>(`/api/puzzles/${number}?${dateParam()}`),
  recordListen: (number: number) =>
    fetch(`/api/listen?${dateParam()}&number=${number}`, {
      method: "POST",
      credentials: "same-origin",
    }).catch(() => undefined),

  submitGlyphsFor: (number: number, slots: SlotInput[]) =>
    requestJson<GlyphSubmissionResponse>(`/api/puzzles/${number}/glyphs?${dateParam()}`, {
      method: "POST",
      body: JSON.stringify({ slots }),
    }),
  submitAnswerFor: (number: number, text: string) =>
    requestJson<AnswerResponse>(`/api/puzzles/${number}/answer?${dateParam()}`, {
      method: "POST",
      body: JSON.stringify({ text }),
    }),
  giveUp: (number: number) =>
    requestJson<GiveUpResponse>(`/api/puzzles/${number}/give-up?${dateParam()}`, {
      method: "POST",
    }),

  getLeaderboard: (number: number) =>
    requestJson<LeaderboardResponse>(`/api/puzzles/${number}/leaderboard?${dateParam()}`),
  getOverallLeaderboard: () => requestJson<OverallLeaderboardResponse>("/api/leaderboard/overall"),
  getMe: () => requestJson<MeProfileResponse>(`/api/me?${dateParam()}`),
  getHistory: (before?: number, limit = 30) => {
    const q = before ? `&before=${before}&limit=${limit}` : `&limit=${limit}`;
    return requestJson<HistoryResponse>(`/api/me/history?${dateParam()}${q}`);
  },
  getArchiveReveal: (number: number) =>
    requestJson<ArchiveRevealResponse>(`/api/archive/${number}?${dateParam()}`),
  adminPreviewPuzzle: (number: number) =>
    requestJson<AdminPuzzlePreview>(`/api/admin/puzzles/${number}`),
  adminResetSession: async (number: number) => {
    const res = await fetch(`/api/admin/puzzles/${number}/reset`, {
      method: "POST",
      credentials: "same-origin",
    });
    if (!res.ok) throw new ApiError(res.status, await parseErrorMessage(res));
  },
};
