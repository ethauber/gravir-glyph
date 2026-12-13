export interface VowelAcoustic {
  kind: "vowel";
  f1: number;
  f2: number;
}

export interface ConsonantAcoustic {
  kind: "stop" | "fricative" | "nasal" | "glide";
  voiced: boolean;
  /** Primary noise/burst or resonance center frequency (Hz) */
  freq: number;
  /** Optional glide target F2 frequency (Hz) */
  f2End?: number;
  /** Q factor for noise/burst filter */
  q: number;
}

export type PhonemeAcoustic = VowelAcoustic | ConsonantAcoustic;

export const PHONEME_ACOUSTICS: Record<string, PhonemeAcoustic> = {
  // Vowels (F1, F2 formants in Hz)
  i: { kind: "vowel", f1: 270, f2: 2300 },
  e: { kind: "vowel", f1: 400, f2: 2050 },
  "ɛ": { kind: "vowel", f1: 560, f2: 1800 },
  y: { kind: "vowel", f1: 280, f2: 1850 },
  "ə": { kind: "vowel", f1: 500, f2: 1500 },
  a: { kind: "vowel", f1: 750, f2: 1350 },
  "ɑ": { kind: "vowel", f1: 700, f2: 1050 },
  "ɔ": { kind: "vowel", f1: 560, f2: 880 },
  o: { kind: "vowel", f1: 420, f2: 780 },
  u: { kind: "vowel", f1: 300, f2: 720 },

  // Consonants
  p: { kind: "stop", voiced: false, freq: 700, q: 1.8 },
  b: { kind: "stop", voiced: true, freq: 700, q: 1.8 },
  t: { kind: "stop", voiced: false, freq: 3400, q: 2.2 },
  d: { kind: "stop", voiced: true, freq: 3200, q: 2.2 },
  k: { kind: "stop", voiced: false, freq: 1700, q: 2.5 },
  g: { kind: "stop", voiced: true, freq: 1600, q: 2.5 },
  f: { kind: "fricative", voiced: false, freq: 2100, q: 0.9 },
  v: { kind: "fricative", voiced: true, freq: 2000, q: 1.0 },
  s: { kind: "fricative", voiced: false, freq: 6200, q: 2.6 },
  z: { kind: "fricative", voiced: true, freq: 5800, q: 2.6 },
  "ʃ": { kind: "fricative", voiced: false, freq: 2700, q: 2.4 },
  "ʁ": { kind: "fricative", voiced: true, freq: 720, q: 2.0 },
  m: { kind: "nasal", voiced: true, freq: 950, q: 3.5 },
  n: { kind: "nasal", voiced: true, freq: 1750, q: 3.5 },
  l: { kind: "glide", voiced: true, freq: 1200, f2End: 1650, q: 3.0 },
  w: { kind: "glide", voiced: true, freq: 620, f2End: 1400, q: 3.0 },
};

type AudioSessionNavigator = Navigator & { audioSession?: { type: string } };
type WebkitWindow = Window & { webkitAudioContext?: typeof AudioContext };

let sharedCtx: AudioContext | null = null;
let noiseBuffer: AudioBuffer | null = null;

function getContext(): AudioContext | null {
  if (typeof window === "undefined") return null;
  const Ctx = window.AudioContext ?? (window as WebkitWindow).webkitAudioContext;
  if (!Ctx) return null;
  if (!sharedCtx) sharedCtx = new Ctx();
  if (sharedCtx.state === "suspended") {
    void sharedCtx.resume();
  }
  try {
    const nav = navigator as AudioSessionNavigator;
    if (nav.audioSession) nav.audioSession.type = "playback";
  } catch {
    // Ignore on browsers without AudioSession API
  }
  return sharedCtx;
}

function getNoiseBuffer(ctx: AudioContext): AudioBuffer {
  if (noiseBuffer && noiseBuffer.sampleRate === ctx.sampleRate) return noiseBuffer;
  const length = Math.floor(ctx.sampleRate * 0.4);
  const buf = ctx.createBuffer(1, length, ctx.sampleRate);
  const data = buf.getChannelData(0);
  for (let i = 0; i < length; i++) {
    data[i] = Math.random() * 2 - 1;
  }
  noiseBuffer = buf;
  return buf;
}

function playVoicedFormants(
  ctx: AudioContext,
  start: number,
  duration: number,
  f1: number,
  f2: number,
  peakGain: number,
  f2End?: number
) {
  const osc = ctx.createOscillator();
  osc.type = "sawtooth";
  osc.frequency.setValueAtTime(145, start);
  osc.frequency.exponentialRampToValueAtTime(128, start + duration);

  const filter1 = ctx.createBiquadFilter();
  filter1.type = "bandpass";
  filter1.frequency.setValueAtTime(f1, start);
  filter1.Q.setValueAtTime(5.5, start);

  const filter2 = ctx.createBiquadFilter();
  filter2.type = "bandpass";
  filter2.frequency.setValueAtTime(f2, start);
  if (f2End) filter2.frequency.exponentialRampToValueAtTime(f2End, start + duration);
  filter2.Q.setValueAtTime(6.5, start);

  const gain1 = ctx.createGain();
  gain1.gain.value = 0.75;
  const gain2 = ctx.createGain();
  gain2.gain.value = 0.45;

  const env = ctx.createGain();
  env.gain.setValueAtTime(0.0001, start);
  env.gain.linearRampToValueAtTime(peakGain, start + 0.02);
  env.gain.setValueAtTime(peakGain, start + Math.max(0.03, duration - 0.04));
  env.gain.exponentialRampToValueAtTime(0.0001, start + duration);

  osc.connect(filter1).connect(gain1).connect(env);
  osc.connect(filter2).connect(gain2).connect(env);
  env.connect(ctx.destination);

  osc.start(start);
  osc.stop(start + duration + 0.02);
}

function playFilteredNoise(
  ctx: AudioContext,
  start: number,
  duration: number,
  freq: number,
  q: number,
  peakGain: number
) {
  const src = ctx.createBufferSource();
  src.buffer = getNoiseBuffer(ctx);

  const bp = ctx.createBiquadFilter();
  bp.type = "bandpass";
  bp.frequency.setValueAtTime(freq, start);
  bp.Q.setValueAtTime(q, start);

  const env = ctx.createGain();
  env.gain.setValueAtTime(0.0001, start);
  env.gain.linearRampToValueAtTime(peakGain, start + 0.012);
  env.gain.exponentialRampToValueAtTime(0.0001, start + duration);

  src.connect(bp).connect(env).connect(ctx.destination);
  src.start(start);
  src.stop(start + duration + 0.02);
}

/** Synthesizes a brief (~160–220ms) vocal-formant preview for a glyph ID. */
export function playPhonemeSound(glyphId: string): void {
  const spec = PHONEME_ACOUSTICS[glyphId];
  if (!spec) return;
  const ctx = getContext();
  if (!ctx) return;

  const now = ctx.currentTime + 0.005;

  if (spec.kind === "vowel") {
    playVoicedFormants(ctx, now, 0.22, spec.f1, spec.f2, 0.24);
    return;
  }

  if (spec.kind === "stop") {
    // Plosive burst + brief schwa release so p/b/t/d/k/g are clearly distinguishable
    playFilteredNoise(ctx, now, 0.055, spec.freq, spec.q, spec.voiced ? 0.16 : 0.24);
    if (spec.voiced) {
      playVoicedFormants(ctx, now, 0.16, 460, spec.freq * 0.7 + 400, 0.2);
    } else {
      playVoicedFormants(ctx, now + 0.045, 0.11, 500, 1450, 0.13);
    }
    return;
  }

  if (spec.kind === "fricative") {
    playFilteredNoise(ctx, now, 0.2, spec.freq, spec.q, spec.voiced ? 0.14 : 0.2);
    if (spec.voiced) {
      playVoicedFormants(ctx, now, 0.2, 340, Math.min(2200, spec.freq), 0.18);
    }
    return;
  }

  if (spec.kind === "nasal") {
    playVoicedFormants(ctx, now, 0.2, 260, spec.freq, 0.24);
    return;
  }

  // Liquid / glide (l, w)
  playVoicedFormants(ctx, now, 0.22, 340, spec.freq, 0.22, spec.f2End);
}
