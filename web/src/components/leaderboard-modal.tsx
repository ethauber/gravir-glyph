import { useEffect, useRef, useState } from "react";
import {
  api,
  type LeaderboardResponse,
  type OverallLeaderboardResponse,
} from "../api/client";
import { useModalFocus } from "./use-modal-focus";

interface LeaderboardModalProps {
  open: boolean;
  puzzleNumber: number;
  onClose: () => void;
}

type BoardTab = "ascent" | "overall";

function formatSolveMs(ms: number | null | undefined): string {
  if (ms === null || ms === undefined) return "—";
  const sec = Math.max(0, Math.round(ms / 1000));
  const m = Math.floor(sec / 60);
  const s = sec % 60;
  return m > 0 ? `${m}m ${s}s` : `${s}s`;
}

export function LeaderboardModal({ open, puzzleNumber, onClose }: LeaderboardModalProps) {
  const cardRef = useRef<HTMLDivElement | null>(null);
  useModalFocus(open, cardRef, onClose);

  const [tab, setTab] = useState<BoardTab>("ascent");
  const [board, setBoard] = useState<LeaderboardResponse | null>(null);
  const [overall, setOverall] = useState<OverallLeaderboardResponse | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [nameInput, setNameInput] = useState("");
  const [nameMsg, setNameMsg] = useState<string | null>(null);
  const [savingName, setSavingName] = useState(false);

  // Only reset & fetch when opening or switching puzzleNumber (never on parent re-renders).
  useEffect(() => {
    if (!open) return;
    let cancelled = false;
    setBoard(null);
    setOverall(null);
    setLoading(true);
    setError(null);
    setNameMsg(null);

    // Fetch per-ascent and overall boards in parallel; /me independently for name prefill.
    Promise.all([api.getLeaderboard(puzzleNumber), api.getOverallLeaderboard()])
      .then(([b, ov]) => {
        if (!cancelled) {
          setBoard(b);
          setOverall(ov);
        }
      })
      .catch((err: unknown) => {
        if (!cancelled) setError(err instanceof Error ? err.message : "Could not load leaderboard.");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    api
      .getMe()
      .then((me) => {
        if (!cancelled) setNameInput(me.displayName === "Anonymous climber" ? "" : me.displayName);
      })
      .catch(() => {
        // Non-fatal: /me only prefills the climber name input.
      });

    return () => {
      cancelled = true;
    };
  }, [open, puzzleNumber]);

  if (!open) return null;

  const saveName = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!nameInput.trim()) return;
    setSavingName(true);
    setNameMsg(null);
    try {
      const updated = await api.setDisplayName(nameInput.trim());
      setNameInput(updated.displayName);
      setNameMsg("Saved!");
      const [refreshed, refreshedOverall] = await Promise.all([
        api.getLeaderboard(puzzleNumber),
        api.getOverallLeaderboard(),
      ]);
      setBoard(refreshed);
      setOverall(refreshedOverall);
    } catch (err: unknown) {
      setNameMsg(err instanceof Error ? err.message : "Could not update name.");
    } finally {
      setSavingName(false);
    }
  };

  return (
    <div
      className="modal-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="board-title"
      onClick={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div ref={cardRef} className="modal-card modal-wide" tabIndex={-1}>
        <div className="modal-head">
          <h2 id="board-title">
            {tab === "ascent" ? `Ascent #${puzzleNumber} Leaderboard` : "Overall Leaderboard"}
          </h2>
          <button type="button" className="modal-close" onClick={onClose} aria-label="Close">
            ✕
          </button>
        </div>

        <div className="board-tabs" role="tablist" aria-label="Leaderboard view">
          <button
            type="button"
            role="tab"
            aria-selected={tab === "ascent"}
            className={`board-tab ${tab === "ascent" ? "active" : ""}`}
            onClick={() => setTab("ascent")}
          >
            Ascent #{puzzleNumber}
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={tab === "overall"}
            className={`board-tab ${tab === "overall" ? "active" : ""}`}
            onClick={() => setTab("overall")}
          >
            Overall
          </button>
        </div>

        <form className="inline-form" onSubmit={saveName}>
          <input
            id="display-name-input"
            name="displayName"
            type="text"
            value={nameInput}
            onChange={(e) => setNameInput(e.target.value)}
            maxLength={24}
            placeholder="Set your climber name…"
          />
          <button type="submit" className="btn-toggle" disabled={savingName || !nameInput.trim()}>
            Save name
          </button>
        </form>
        {nameMsg && <p className="muted small">{nameMsg}</p>}

        {error && <p className="error-inline">{error}</p>}
        {loading && <p className="muted small">Loading leaderboard…</p>}

        {!loading && tab === "ascent" && board && board.top.length === 0 && (
          <p className="muted">No completed ascents on Ascent #{puzzleNumber} yet — be the first!</p>
        )}

        {!loading && tab === "ascent" && board && board.top.length > 0 && (
          <ol className="board-list">
            {board.top.map((row, idx) => (
              <li
                key={`${row.rank}-${idx}`}
                className={`board-row ${row.isYou ? "is-you" : ""} ${!row.summited ? "row-ended" : ""}`}
              >
                <span className="board-rank">#{row.rank}</span>
                <span className="board-name">
                  <span aria-hidden="true">{row.summited ? "▲ " : "△ "}</span>
                  {row.displayName} {row.isYou && <em className="you-tag">(you)</em>}
                </span>
                <span className="board-meta">
                  <strong>{row.altitude} m</strong> · {row.summited ? formatSolveMs(row.solveMs) : "ended"}
                </span>
              </li>
            ))}
          </ol>
        )}

        {!loading && tab === "ascent" && board?.caller && !board.top.some((r) => r.isYou) && (
          <div className="board-caller">
            Your rank: <strong>#{board.caller.rank}</strong> · {board.caller.altitude} m{" "}
            {board.caller.summited ? `(${formatSolveMs(board.caller.solveMs)})` : "(ended)"}
          </div>
        )}

        {!loading && tab === "overall" && overall && overall.top.length === 0 && (
          <p className="muted">No climbs recorded yet — complete today&apos;s ascent to take the lead!</p>
        )}

        {!loading && tab === "overall" && overall && overall.top.length > 0 && (
          <ol className="board-list">
            {overall.top.map((row, idx) => (
              <li key={`${row.rank}-${idx}`} className={`board-row ${row.isYou ? "is-you" : ""}`}>
                <span className="board-rank">#{row.rank}</span>
                <span className="board-name">
                  {row.displayName} {row.isYou && <em className="you-tag">(you)</em>}
                </span>
                <span className="board-meta">
                  <strong>{row.totalElevation.toLocaleString()} m</strong> · {row.summits}▲ / {row.ascentsPlayed}
                </span>
              </li>
            ))}
          </ol>
        )}

        {!loading && tab === "overall" && overall?.caller && !overall.top.some((r) => r.isYou) && (
          <div className="board-caller">
            Your overall rank: <strong>#{overall.caller.rank}</strong> ·{" "}
            {overall.caller.totalElevation.toLocaleString()} m ({overall.caller.summits}▲ /{" "}
            {overall.caller.ascentsPlayed})
          </div>
        )}
      </div>
    </div>
  );
}
