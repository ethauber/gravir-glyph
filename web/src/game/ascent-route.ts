/** Extracts a positive ascent number from paths like `/ascent/3` or `/ascent/3/`, or null for `/`. */
export function parseAscentNumber(pathname: string): number | null {
  const match = /^\/ascent\/(\d+)\/?$/.exec(pathname.trim());
  if (!match) return null;
  const num = Number(match[1]);
  return Number.isSafeInteger(num) && num > 0 ? num : null;
}

export function ascentPath(number: number): string {
  return `/ascent/${number}`;
}

/** Formats the user's local calendar date as YYYY-MM-DD (never UTC). */
export function localDateIso(now: Date = new Date()): string {
  const year = now.getFullYear();
  const month = String(now.getMonth() + 1).padStart(2, "0");
  const day = String(now.getDate()).padStart(2, "0");
  return `${year}-${month}-${day}`;
}
