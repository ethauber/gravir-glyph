import { useEffect, useState } from "react";
import {
  api,
  type ArchiveRevealResponse,
  type HistoryResponse,
  type MeProfileResponse,
} from "../api/client";

interface LogbookModalProps {
  open: boolean;
  onRestored: () => void;
  onSelectAscent: (number: number) => void;
  onClose: () => void;
}

export function LogbookModal({ open, onRestored, onSelectAscent, onClose }: LogbookModalProps) {
  const [me, setMe] = useState<MeProfileResponse | null>(null);
  const [history, setHistory] = useState<HistoryResponse | null>(null);
  const [reveal, setReveal] = useState<ArchiveRevealResponse | null>(null);
  const [error, setError] = useState<string | null>(null);

  const [issuedCode, setIssuedCode] = useState<string | null>(null);
  const [restoreCode, setRestoreCode] = useState("");
  const [syncMsg, setSyncMsg] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const loadData = () => {
    setError(null);
    Promise.all([api.getMe(), api.getHistory()])
      .then(([profile, hist]) => {
        setMe(profile);
        setHistory(hist);
      })
      .catch((err: unknown) => setError(err instanceof Error ? err.message : "Could not load logbook."));
  };

  useEffect(() => {
    if (!open) return;
    setReveal(null);
    setIssuedCode(null);
    setSyncMsg(null);
    loadData();

    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [open, onClose]);

  if (!open) return null;

  const handleGenerateCode = async () => {
    setBusy(true);
    setSyncMsg(null);
    try {
      const res = await api.issueRecoveryCode();
      setIssuedCode(res.code);
      setSyncMsg("Save this code somewhere safe — it is only shown once.");
    } catch (err: unknown) {
      setSyncMsg(err instanceof Error ? err.message : "Could not generate code.");
    } finally {
      setBusy(false);
    }
  };

  const handleRestore = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!restoreCode.trim()) return;
    setBusy(true);
    setSyncMsg(null);
    try {
      await api.restorePlayer(restoreCode.trim());
      setRestoreCode("");
      setSyncMsg("Account linked to this browser!");
      loadData();
      onRestored();
    } catch (err: unknown) {
      setSyncMsg(err instanceof Error ? err.message : "Invalid recovery code.");
    } finally {
      setBusy(false);
    }
  };

  const inspectPastAscent = async (num: number) => {
    try {
      const res = await api.getArchiveReveal(num);
      setReveal(res);
    } catch {
      onClose();
      onSelectAscent(num);
    }
  };

  return (
    <div
      className="modal-backdrop"
      role="dialog"
      aria-modal="true"
      aria-labelledby="logbook-title"
      onClick={(e) => {
        if (e.target === e.currentTarget) onClose();
      }}
    >
      <div className="modal-card modal-wide">
        <div className="modal-head">
          <div>
            <h2 id="logbook-title">Carnet (Logbook)</h2>
            {me && <p className="muted small">{me.displayName}</p>}
          </div>
          <button type="button" className="modal-close" onClick={onClose} aria-label="Close">
            ✕
          </button>
        </div>

        {error && <p className="error-inline">{error}</p>}

        {me && (
          <div className="stats-grid">
            <div className="stat-box">
              <div className="stat-num">{me.currentStreak}</div>
              <div className="stat-label">Streak</div>
            </div>
            <div className="stat-box">
              <div className="stat-num">{me.bestStreak}</div>
              <div className="stat-label">Best</div>
            </div>
            <div className="stat-box">
              <div className="stat-num">{me.summitCount}</div>
              <div className="stat-label">Summits</div>
            </div>
            <div className="stat-box">
              <div className="stat-num">{me.totalElevation} m</div>
              <div className="stat-label">Total climb</div>
            </div>
          </div>
        )}

        {reveal && (
          <div className="reveal-box">
            <div className="section-head">
              <strong>
                Ascent #{reveal.number} ({reveal.date})
              </strong>
              <button type="button" className="btn-link" onClick={() => setReveal(null)}>
                Close
              </button>
            </div>
            <p className="summit-heard">
              Heard: <em>« {reveal.heard} »</em>
            </p>
            <p className="summit-answer">Answer: {reveal.answer}</p>
            <p className="muted small">
              {reveal.totalPlayers} climbers · {reveal.summitPercent}% summited
              {reveal.medianAltitude !== null ? ` · median ${reveal.medianAltitude} m` : ""}
            </p>
          </div>
        )}

        {history && (
          <div className="history-section">
            <div className="legend-title">Recent ascents</div>
            {history.entries.length === 0 ? (
              <p className="muted small">No ascents recorded yet. Make a guess to start your logbook!</p>
            ) : (
              <div className="history-list">
                {history.entries.map((entry) => (
                  <button
                    key={String(entry.number)}
                    type="button"
                    className="history-row"
                    onClick={() => inspectPastAscent(Number(entry.number))}
                  >
                    <span>
                      {entry.summited ? "▲" : "△"} <strong>#{entry.number}</strong>{" "}
                      <span className="muted small">{entry.date}</span>
                    </span>
                    <span className="history-right">
                      {entry.answer && <span className="muted small">{entry.answer} · </span>}
                      <strong>{entry.altitude} m</strong>
                    </span>
                  </button>
                ))}
              </div>
            )}
          </div>
        )}

        <div className="sync-section">
          <div className="legend-title">Sync to another device (no email needed)</div>
          <div className="action-row">
            <button type="button" className="btn-toggle" disabled={busy} onClick={handleGenerateCode}>
              {me?.hasRecoveryCode ? "Regenerate recovery code" : "Generate recovery code"}
            </button>
          </div>
          {issuedCode && (
            <div className="code-box">
              <code>{issuedCode}</code>
              <button
                type="button"
                className="btn-link"
                onClick={() => void navigator.clipboard?.writeText(issuedCode)}
              >
                Copy
              </button>
            </div>
          )}
          <form className="inline-form" onSubmit={handleRestore}>
            <input
              id="recovery-code-input"
              name="recoveryCode"
              type="text"
              value={restoreCode}
              onChange={(e) => setRestoreCode(e.target.value)}
              placeholder="Paste recovery code to restore…"
              autoComplete="off"
            />
            <button type="submit" className="btn-toggle" disabled={busy || !restoreCode.trim()}>
              Restore
            </button>
          </form>
          {syncMsg && <p className="muted small">{syncMsg}</p>}
        </div>
      </div>
    </div>
  );
}
