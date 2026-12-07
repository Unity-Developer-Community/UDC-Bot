import { CallRefusedError } from '@/casinoApi';

/** The words for a call the server refused on purpose, or `fallback` for a failure of the connection itself. */
export function refusalMessage(error: unknown, fallback: string): string {
  if (error instanceof CallRefusedError) {
    switch (error.code) {
      case 'casino-closed':
        return 'The casino is closed right now.';
      case 'session-expired':
        return 'Your login ended.';
      case 'slow-down':
        return 'Slow down: try again in a moment.';
      case 'unknown-game':
        return 'That game has no leaderboard.';
    }
  }
  return fallback;
}
