interface NeumeStripProps {
  rhythm: string[];
  contour: (number | string)[];
}

export function NeumeStrip({ rhythm, contour }: NeumeStripProps) {
  const count = rhythm.length;
  if (count === 0) return null;

  const width = count * 100;
  const height = 56;
  const points = contour.map((raw, i) => {
    const val = Math.max(0, Math.min(1, Number(raw)));
    const x = i * 100 + 50;
    const y = height - 10 - val * (height - 20);
    return { x, y };
  });

  // Smooth cubic curve through syllable pitch points
  let d = `M ${points[0].x} ${points[0].y}`;
  for (let i = 1; i < points.length; i++) {
    const prev = points[i - 1];
    const curr = points[i];
    const cx = (prev.x + curr.x) / 2;
    d += ` C ${cx} ${prev.y}, ${cx} ${curr.y}, ${curr.x} ${curr.y}`;
  }

  return (
    <div className="neume-strip" aria-label={`${count} syllables`}>
      <svg viewBox={`0 0 ${width} ${height}`} className="neume-svg" preserveAspectRatio="none">
        <path d={d} fill="none" stroke="var(--accent)" strokeWidth="2.5" strokeLinecap="round" />
        {points.map((pt, i) => (
          <circle key={i} cx={pt.x} cy={pt.y} r="4" fill="var(--accent)" />
        ))}
      </svg>
      <div className="rhythm-row" style={{ gridTemplateColumns: `repeat(${count}, minmax(0, 1fr))` }}>
        {rhythm.map((r, i) => (
          <div key={i} className="rhythm-cell" title={`Syllable ${i + 1}: ${r}`}>
            <span className={r === "long" ? "rhythm-dash" : "rhythm-dot"} />
          </div>
        ))}
      </div>
    </div>
  );
}
