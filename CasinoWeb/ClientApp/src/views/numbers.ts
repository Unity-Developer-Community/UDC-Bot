import { formatTokens } from '@/games/slots/slotsGame';

/** A whole amount with its sign, as the Discord casino words a profit: `+1,200`, `-30` or `0`. */
export function signedAmount(value: number): string {
  if (value > 0)
    return `+${formatTokens(value)}`;
  return value < 0 ? `-${formatTokens(-value)}` : '0';
}

/** A signed average with one decimal: `+5.0`, `-0.5` or `0.0`. */
export function signedAverage(value: number): string {
  if (value > 0)
    return `+${value.toFixed(1)}`;
  return value < 0 ? `-${(-value).toFixed(1)}` : '0.0';
}

/** A rate from 0 to 100 with one decimal: `75.0%`. */
export function percentText(value: number): string {
  return `${value.toFixed(1)}%`;
}
