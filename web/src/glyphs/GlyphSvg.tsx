import type { ConsonantGlyph, VowelGlyph } from "../api/client";

const PLACE_ROTATION: Record<string, number> = {
  lips: 180,
  tip: 0,
  back: 90,
  throat: 270,
};

function mannerPath(manner: string): string {
  switch (manner) {
    case "stop":
      // Closed bar / bracket pointing upward before place rotation
      return "M 14 28 L 14 14 L 34 14 L 34 28";
    case "fricative":
      // Wave
      return "M 12 24 Q 18 11, 24 20 T 36 16";
    case "nasal":
      // Closed loop on stem
      return "M 24 35 L 24 23 M 24 23 A 8 8 0 1 1 24.01 23 Z";
    case "liquid":
      // Curved hook
      return "M 16 33 L 16 18 A 8 8 0 0 1 32 18";
    case "glide":
    default:
      // Open arc
      return "M 13 28 A 11 11 0 0 1 35 28";
  }
}

export function ConsonantSvg({ glyph, size = 34 }: { glyph: ConsonantGlyph; size?: number }) {
  const angle = PLACE_ROTATION[glyph.place] ?? 0;
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 48 48"
      className="glyph-svg"
      aria-label={`/${glyph.ipa}/ (${glyph.place} ${glyph.manner})`}
    >
      <g transform={`rotate(${angle} 24 24)`}>
        <path
          d={mannerPath(glyph.manner)}
          fill="none"
          stroke="currentColor"
          strokeWidth="3.2"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
        {/* Voicing dot: filled = voiced, hollow = voiceless */}
        <circle
          cx="24"
          cy="34"
          r="3.2"
          fill={glyph.voiced ? "currentColor" : "none"}
          stroke="currentColor"
          strokeWidth="2.4"
        />
      </g>
    </svg>
  );
}

export function VowelSvg({ glyph, size = 34 }: { glyph: VowelGlyph; size?: number }) {
  const m = Number(glyph.chladni[0] ?? 1);
  const n = Number(glyph.chladni[1] ?? 1);
  const lines: React.ReactElement[] = [];

  // Programmatic Chladni-style nodal lines inside the plate
  for (let i = 1; i <= m; i++) {
    const x = 10 + (28 * i) / (m + 1);
    lines.push(
      <path
        key={`v-${i}`}
        d={`M ${x} 10 Q ${24 + (x - 24) * 0.55} 24, ${x} 38`}
        fill="none"
        stroke="currentColor"
        strokeWidth="1.9"
        strokeLinecap="round"
      />
    );
  }
  for (let j = 1; j <= n; j++) {
    const y = 10 + (28 * j) / (n + 1);
    lines.push(
      <path
        key={`h-${j}`}
        d={`M 10 ${y} Q 24 ${24 + (y - 24) * 0.55}, 38 ${y}`}
        fill="none"
        stroke="currentColor"
        strokeWidth="1.9"
        strokeLinecap="round"
      />
    );
  }

  const clipId = `plate-${glyph.id}-${glyph.rounded ? "r" : "s"}`;

  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 48 48"
      className="glyph-svg"
      aria-label={`/${glyph.ipa}/ (${glyph.height} ${glyph.backness})`}
    >
      <defs>
        <clipPath id={clipId}>
          {glyph.rounded ? (
            <circle cx="24" cy="24" r="16" />
          ) : (
            <rect x="8" y="8" width="32" height="32" rx="4" />
          )}
        </clipPath>
      </defs>
      <g clipPath={`url(#${clipId})`}>{lines}</g>
      {glyph.rounded ? (
        <circle cx="24" cy="24" r="16" fill="none" stroke="currentColor" strokeWidth="2.6" />
      ) : (
        <rect x="8" y="8" width="32" height="32" rx="4" fill="none" stroke="currentColor" strokeWidth="2.6" />
      )}
    </svg>
  );
}
