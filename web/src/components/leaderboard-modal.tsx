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
  const ascentTabRef = useRef<HTMLButtonElement | null>(null);
  const overallTabRef = useRef<HTMLButtonElement | null>(null);
  useModalFocus(open, cardRef, onClose);

  const [tab, setTab] = useState<BoardTab>("ascent");
  const [board, setBoard] = useState<LeaderboardResponse | null>(null);
  const [ascentLoading, setAscentLoading] = useState(false);
  const [ascentError, setAscentError] = useState<string | null>(null);

  const [overall, setOverall] = useState<OverallLeaderboardResponse | null>(null);
  const [overallLoading, setOverallLoading] = useState(false);
  const [overallError, setOverallError] = useState<string | null>(null);

  const [nameInput, setNameInput] = useState("");
  const [nameMsg, setNameMsg] = useState<string | null>(null);
  const [savingName, setSavingName] = useState(false);

  // Reset to Ascent tab and fetch per-ascent board + /me independently on open / puzzle switch.
  useEffect(() => {
    if (!open) return;
    let cancelled = false;
    setTab("ascent");
    setBoard(null);
    setAscentLoading(true);
    setAscentError(null);
    setOverall(null);
    setOverallLoading(false);
    setOverallError(null);
    setNameMsg(null);

    api
      .getLeaderboard(puzzleNumber)
      .then((b) => {
        if (!cancelled) setBoard(b);
      })
      .catch((err: unknown) => {
        if (!cancelled) setAscentError(err instanceof Error ? err.message : "Could not load leaderboard.");
      })
      .finally(() => {
        if (!cancelled) setAscentLoading(false);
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

  // Lazy-load the Overall leaderboard only when the Overall tab is selected.
  useEffect(() => {
    if (!open || tab !== "overall" || overall !== null) return;
    let cancelled = false;
    setOverallLoading(true);
    setOverallError(null);

    api
      .getOverallLeaderboard()
      .then((ov) => {
        if (!cancelled) setOverall(ov);
      })
      .catch((err: unknown) => {
        if (!cancelled) setOverallError(err instanceof Error ? err.message : "Could not load overall leaderboard.");
      })
      .finally(() => {
        if (!cancelled) setOverallLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [open, tab, overall]);

  if (!open) return null;

  const handleTabKeyDown = (e: React.KeyboardEvent<HTMLButtonElement>) => {
    if (e.key !== "ArrowLeft" && e.key !== "ArrowRight") return;
    e.preventDefault();
    const next: BoardTab = tab === "ascent" ? "overall" : "ascent";
    setTab(next);
    (next === "ascent" ? ascentTabRef : overallTabRef).current?.focus();
  };

  const saveName = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!nameInput.trim()) return;
    setSavingName(true);
    setNameMsg(null);
    try {
      const updated = await api.setDisplayName(nameInput.trim());
      setNameInput(updated.displayName);
      setNameMsg("Saved!");

      // Refresh each board independently so one failure never blanks the other.
      const [ascentRes, overallRes] = await Promise.allSettled([
        api.getLeaderboard(puzzleNumber),
        overall !== null || tab === "overall" ? api.getOverallLeaderboard() : Promise.resolve(null),
      ]);
      if (ascentRes.status === "fulfilled") {
        setBoard(ascentRes.value);
        setAscentError(null);
      }
      if (overallRes.status === "fulfilled" && overallRes.value !== null) {
        setOverall(overallRes.value);
        setOverallError(null);
      }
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
            ref={ascentTabRef}
            id="tab-ascent"
            type="button"
            role="tab"
            aria-selected={tab === "ascent"}
            aria-controls="panel-ascent"
            tabIndex={tab === "ascent" ? 0 : -1}
            className={`board-tab ${tab === "ascent" ? "active" : ""}`}
            onClick={() => setTab("ascent")}
            onKeyDown={handleTabKeyDown}
          >
            Ascent #{puzzleNumber}
          </button>
          <button
            ref={overallTabRef}
            id="tab-overall"
            type="button"
            role="tab"
            aria-selected={tab === "overall"}
            aria-controls="panel-overall"
            tabIndex={tab === "overall" ? 0 : -1}
            className={`board-tab ${tab === "overall" ? "active" : ""}`}
            onClick={() => setTab("overall")}
            onKeyDown={handleTabKeyDown}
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

        {tab === "ascent" && (
          <div id="panel-ascent" role="tabpanel" aria-labelledby="tab-ascent">
            {ascentError && <p className="error-inline">{ascentError}</p>}
            {ascentLoading && <p className="muted small">Loading leaderboard…</p>}

            {!ascentLoading && board && board.top.length === 0 && (
              <p className="muted">No completed ascents on Ascent #{puzzleNumber} yet — be the first!</p>
            )}

            {!ascentLoading && board && board.top.length > 0 && (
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

            {!ascentLoading && board?.caller && !board.top.some((r) => r.isYou) && (
              <div className="board-caller">
                Your rank: <strong>#{board.caller.rank}</strong> · {board.caller.altitude} m{" "}
                {board.caller.summited ? `(${formatSolveMs(board.caller.solveMs)})` : "(ended)"}
              </div>
            )}
          </div>
        )}

        {tab === "overall" && (
          <div id="panel-overall" role="tabpanel" aria-labelledby="tab-overall">
            {overallError && <p className="error-inline">{overallError}</p>}
            {overallLoading && <p className="muted small">Loading overall leaderboard…</p>}

            {!overallLoading && overall && overall.top.length === 0 && (
              <p className="muted">No climbs recorded yet — complete today&apos;s ascent to take the lead!</p>
            )}

            {!overallLoading && overall && overall.top.length > 0 && (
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

            {!overallLoading && overall?.caller && !overall.top.some((r) => r.isYou) && (
              <div className="board-caller">
                Your overall rank: <strong>#{overall.caller.rank}</strong> ·{" "}
                {overall.caller.totalElevation.toLocaleString()} m ({overall.caller.summits}▲ /{" "}
                {overall.caller.ascentsPlayed})
              </div>
            )}
          </div>
        )}
      </div>
    </div>
  );
}
