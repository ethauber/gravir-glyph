/**
 * Determines whether to show a subtle audio volume/mute nudge:
 * triggers when the player taps Play repeatedly (2+ taps within 8s) before making any guess.
 */
export function shouldShowAudioNudge(
  playTimestampsMs: number[],
  hasGuessed: boolean,
  dismissed: boolean,
  nowMs: number = Date.now(),
  windowMs = 8000
): boolean {
  if (hasGuessed || dismissed) return false;
  const recent = playTimestampsMs.filter((t) => nowMs - t <= windowMs);
  return recent.length >= 2;
}
