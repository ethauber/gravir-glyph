/**
 * Computes normalized [0.12..1.0] bar heights from raw audio PCM samples.
 */
export function computeWaveformBars(samples: Float32Array, barCount = 48): number[] {
  if (barCount <= 0) return [];
  if (samples.length === 0) return Array.from({ length: barCount }, () => 0.15);

  const chunkSize = Math.max(1, Math.floor(samples.length / barCount));
  const raw: number[] = [];
  let maxPeak = 0;

  for (let i = 0; i < barCount; i++) {
    const start = i * chunkSize;
    const end = i === barCount - 1 ? samples.length : Math.min(samples.length, start + chunkSize);
    let sumSq = 0;
    let count = 0;
    for (let j = start; j < end; j++) {
      const v = samples[j];
      sumSq += v * v;
      count++;
    }
    const rms = count > 0 ? Math.sqrt(sumSq / count) : 0;
    raw.push(rms);
    if (rms > maxPeak) maxPeak = rms;
  }

  if (maxPeak <= 1e-6) {
    return Array.from({ length: barCount }, () => 0.15);
  }

  return raw.map((v) => {
    const norm = Math.pow(v / maxPeak, 0.75); // gentle compression so quiet consonants stay visible
    return Number((0.12 + 0.88 * Math.min(1, norm)).toFixed(3));
  });
}

export interface SyllableSpan {
  index: number;
  start: number; // 0..1
  end: number;   // 0..1
  rhythm: string;
}

/**
 * Splits [0..1] into proportional syllable spans using rhythm weights ("long" > "short").
 */
export function buildSyllableSpans(rhythm: string[]): SyllableSpan[] {
  if (rhythm.length === 0) return [];
  const weights = rhythm.map((r) => (r === "long" ? 1.55 : 1.0));
  const total = weights.reduce((a, b) => a + b, 0);

  let cursor = 0;
  return rhythm.map((r, index) => {
    const width = weights[index] / total;
    const span: SyllableSpan = {
      index,
      start: cursor,
      end: index === rhythm.length - 1 ? 1 : cursor + width,
      rhythm: r,
    };
    cursor = span.end;
    return span;
  });
}

/** Returns the active syllable index for a normalized playback progress in [0..1], or -1 when idle. */
export function activeSyllableAt(progress: number, spans: SyllableSpan[]): number {
  if (spans.length === 0 || progress <= 0) return -1;
  const clamped = Math.min(1, Math.max(0, progress));
  for (const s of spans) {
    if (clamped >= s.start && clamped <= s.end) return s.index;
  }
  return spans.length - 1;
}
