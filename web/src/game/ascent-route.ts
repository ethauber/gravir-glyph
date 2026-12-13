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
