import { describe, expect, it, vi } from 'vitest';

import type { HubCaller } from '@/casinoApi';

import { CallRefusedError, CasinoApi } from '@/casinoApi';

function setup(invoke: HubCaller['invoke'] = vi.fn(async () => Promise.resolve(undefined as never))) {
  const stop = vi.fn();
  const on = vi.fn(() => stop);
  const reportSessionLost = vi.fn();
  const onReconnected = vi.fn(() => stop);
  return { api: new CasinoApi({ invoke, on, onReconnected, reportSessionLost }), invoke, on, onReconnected, reportSessionLost, stop };
}

describe('casino API token calls', () => {
  it('calls the gift, history and search methods of the hub with their arguments', async () => {
    const { api, invoke } = setup();

    await api.membersSearch('bob');
    await api.giftTokens('987654321098765432', 25);
    await api.history(null);
    await api.history(40);

    expect(vi.mocked(invoke).mock.calls).toEqual([
      ['MembersSearch', 'bob'],
      ['GiftTokens', '987654321098765432', 25],
      ['History', null],
      ['History', 40],
    ]);
  });

  it('calls the statistics and leaderboard methods of the hub with their arguments', async () => {
    const { api, invoke } = setup();

    await api.statistics();
    await api.tokenLeaderboard();
    await api.gameLeaderboard(null);
    await api.gameLeaderboard('Texas Hold\'em');

    expect(vi.mocked(invoke).mock.calls).toEqual([
      ['Statistics'],
      ['TokenLeaderboard'],
      ['GameLeaderboard', null],
      ['GameLeaderboard', 'Texas Hold\'em'],
    ]);
  });

  it('turns the refusal of an unknown game filter into a CallRefusedError', async () => {
    const { api } = setup(async () => Promise.reject(new Error('An unexpected error occurred invoking \'GameLeaderboard\': unknown-game')));

    await expect(api.gameLeaderboard('Roulette')).rejects.toMatchObject({ code: 'unknown-game' });
  });

  it('listens to the balance push under its hub name', () => {
    const { api, on } = setup();
    const handler = vi.fn();

    api.onBalanceChanged(handler);

    expect(on).toHaveBeenCalledWith('BalanceChanged', handler);
  });
});

describe('casino API poker calls', () => {
  it('calls the table methods of the hub with their arguments', async () => {
    const { api, invoke } = setup();

    await api.tablesList();
    await api.tableCreate('poker', 10);
    await api.tableCreate('blackjack', 50);
    await api.tableWatch(3);
    await api.tableSit(3, null);
    await api.tableAddAi();
    await api.tableRemoveAi();
    await api.pokerAct('raise', 40);
    await api.blackjackTableAct('doubleDown');
    await api.tableUnwatch();
    await api.tableLeave();

    expect(vi.mocked(invoke).mock.calls).toEqual([
      ['TablesList'],
      ['TableCreate', 'poker', 10],
      ['TableCreate', 'blackjack', 50],
      ['TableWatch', 3],
      ['TableSit', 3, null],
      ['TableAddAi'],
      ['TableRemoveAi'],
      ['PokerAct', 'raise', 40],
      ['BlackjackTableAct', 'doubleDown'],
      ['TableUnwatch'],
      ['TableLeave'],
    ]);
  });

  it('listens to the pushes under their hub names and returns the way to stop', () => {
    const { api, on, stop } = setup();
    const handler = vi.fn();

    const stopTables = api.onTablesChanged(handler);
    api.onTableUpdated(handler);

    expect(on).toHaveBeenCalledWith('TablesChanged', handler);
    expect(on).toHaveBeenCalledWith('TableUpdated', handler);
    stopTables();
    expect(stop).toHaveBeenCalledTimes(1);
  });

  it('listens to the connection coming back and returns the way to stop', () => {
    const { api, onReconnected, stop } = setup();
    const handler = vi.fn();

    api.onReconnected(handler)();

    expect(onReconnected).toHaveBeenCalledWith(handler);
    expect(stop).toHaveBeenCalledTimes(1);
  });

  it('turns a refusal of the hub into a CallRefusedError and reports a lost session', async () => {
    const { api, reportSessionLost } = setup(async () => Promise.reject(new Error('An unexpected error occurred invoking \'TableSit\': session-expired')));

    await expect(api.tableSit(1, null)).rejects.toBeInstanceOf(CallRefusedError);
    expect(reportSessionLost).toHaveBeenCalledTimes(1);
  });
});
