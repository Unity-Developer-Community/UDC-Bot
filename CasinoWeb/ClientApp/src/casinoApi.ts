import type { BalanceChanged, BlackjackAction, BlackjackPlay, DailyClaim, GameLeaderboard, GameStatistic, GiftResult, HistoryPage, HubErrorCode, HubState, Member, PokerActionKind, RpsChoice, SlotsHold, SlotsPlay, TableCall, TableKind, TableSummary, TableUpdate, TokenLeaderboard } from '@/protocol';

import { hubErrorCode } from '@/protocol';

/** A call the server refused on purpose, as opposed to a connection that failed. */
export class CallRefusedError extends Error {
  readonly code: HubErrorCode;

  constructor(code: HubErrorCode) {
    super(code);
    this.code = code;
  }
}

/** The part of the connection the games use; `CasinoConnection` provides it. */
export interface HubCaller {
  invoke: <T>(method: string, ...args: unknown[]) => Promise<T>;
  /** Listens to a message the server pushes; returns the function that stops listening. */
  on: <A extends unknown[]>(method: string, handler: (...args: A) => void) => () => void;
  /** Calls the handler each time the connection comes back after it was lost; returns the function that stops listening. */
  onReconnected: (handler: () => void) => () => void;
  reportSessionLost: () => void;
}

/** The hub methods the games call, with the server's refusals turned into `CallRefusedError`. */
export class CasinoApi {
  private readonly hub: HubCaller;

  constructor(hub: HubCaller) {
    this.hub = hub;
  }

  async blackjackAct(action: BlackjackAction): Promise<BlackjackPlay> {
    return this.call('BlackjackAct', action);
  }

  /** Acts at the blackjack table the member sits at; a double down takes a second bet first. */
  async blackjackTableAct(action: BlackjackAction): Promise<TableCall> {
    return this.call('BlackjackTableAct', action);
  }

  async blackjackDeal(bet: number): Promise<BlackjackPlay> {
    return this.call('BlackjackDeal', bet);
  }

  /** Claims the daily reward; `notYet` when the last claim, here or in Discord, is too recent. */
  async claimDailyReward(): Promise<DailyClaim> {
    return this.call('ClaimDailyReward');
  }

  /**
   * The best scores for one game, or for every game when `game` is `null`. The server refuses a name outside the five it
   * knows (`LEADERBOARD_GAMES`).
   */
  async gameLeaderboard(game: string | null): Promise<GameLeaderboard> {
    return this.call('GameLeaderboard', game);
  }

  async getState(): Promise<HubState> {
    return this.call('GetState');
  }

  /** Gifts tokens to a member the search lists; the server refuses anyone else. */
  async giftTokens(recipientId: string, amount: number): Promise<GiftResult> {
    return this.call('GiftTokens', recipientId, amount);
  }

  /** The token history, newest first, 20 rows a page; `beforeId` is the id of the last row already shown. */
  async history(beforeId: number | null): Promise<HistoryPage> {
    return this.call('History', beforeId);
  }

  /** Up to 10 members whose name contains `text` (2 to 32 characters; the server finds nobody for another length). */
  async membersSearch(text: string): Promise<Member[]> {
    return this.call('MembersSearch', text);
  }

  /** Calls `handler` when the balance changed because of someone else, as when a gift arrives. */
  onBalanceChanged(handler: (change: BalanceChanged) => void): () => void {
    return this.hub.on('BalanceChanged', handler);
  }

  /** Calls `handler` each time the connection comes back after it was lost: what the server kept per connection is gone then. */
  onReconnected(handler: () => void): () => void {
    return this.hub.onReconnected(handler);
  }

  /** Calls `handler` with the lobby rows each time a table opens, fills or closes. */
  onTablesChanged(handler: (tables: TableSummary[]) => void): () => void {
    return this.hub.on('TablesChanged', handler);
  }

  /** Calls `handler` with the member's own view each time the table they sit at or watch changes. */
  onTableUpdated(handler: (update: TableUpdate) => void): () => void {
    return this.hub.on('TableUpdated', handler);
  }

  /** Acts at the table; `amount` is the total of the player's bet in this street, for a bet or a raise. */
  async pokerAct(action: PokerActionKind, amount: number): Promise<TableCall> {
    return this.call('PokerAct', action, amount);
  }

  /** Chooses at the Rock Paper Scissors table the member sits at; the choice stays secret until both have chosen. */
  async rpsChoose(choice: RpsChoice): Promise<TableCall> {
    return this.call('RpsChoose', choice);
  }

  async slotsRespin(offerId: number): Promise<SlotsPlay> {
    return this.call('SlotsRespin', offerId);
  }

  async slotsSpin(bet: number): Promise<SlotsPlay> {
    return this.call('SlotsSpin', bet);
  }

  /** The held reels after the flip, or `null` when the offer is gone. */
  async slotsToggleHold(offerId: number, reel: number): Promise<SlotsHold | null> {
    return this.call('SlotsToggleHold', offerId, reel);
  }

  /** The member's results per game, the most played first. */
  async statistics(): Promise<GameStatistic[]> {
    return this.call('Statistics');
  }

  async tableAddAi(): Promise<TableCall> {
    return this.call('TableAddAi');
  }

  /** Opens a table of the game with the stakes preset of this big blind (or bet) and seats the member at it. */
  async tableCreate(kind: TableKind, stake: number): Promise<TableCall> {
    return this.call('TableCreate', kind, stake);
  }

  async tableLeave(): Promise<TableCall> {
    return this.call('TableLeave');
  }

  async tableRemoveAi(): Promise<TableCall> {
    return this.call('TableRemoveAi');
  }

  /** Sits at the seat, or the first free one when `seat` is `null`. */
  async tableSit(tableId: number, seat: number | null): Promise<TableCall> {
    return this.call('TableSit', tableId, seat);
  }

  async tablesList(): Promise<TableSummary[]> {
    return this.call('TablesList');
  }

  async tableUnwatch(): Promise<void> {
    return this.call('TableUnwatch');
  }

  /** Follows a table with public information only. */
  async tableWatch(tableId: number): Promise<TableCall> {
    return this.call('TableWatch', tableId);
  }

  /** The 15 richest members, and the member's own row when outside them. */
  async tokenLeaderboard(): Promise<TokenLeaderboard> {
    return this.call('TokenLeaderboard');
  }

  private async call<T>(method: string, ...args: unknown[]): Promise<T> {
    try {
      return await this.hub.invoke<T>(method, ...args);
    }
    catch (error) {
      const code = hubErrorCode(error);
      if (code === undefined)
        throw error;
      if (code === 'session-expired')
        this.hub.reportSessionLost();
      throw new CallRefusedError(code);
    }
  }
}
