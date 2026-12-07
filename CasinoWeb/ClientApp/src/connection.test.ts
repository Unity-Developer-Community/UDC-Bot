import type { HubConnection } from '@microsoft/signalr';

import { HubConnectionState } from '@microsoft/signalr';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { ConnectionStatus } from '@/connection';

import { CasinoConnection, RECONNECT_DELAYS_MS } from '@/connection';

class FakeHub {
  closed: () => void = () => {};
  failNextStart = false;
  reconnected: () => void = () => {};
  invoke = vi.fn(async (_method: string, ..._args: unknown[]) => Promise.resolve('answer'));
  reconnecting: () => void = () => {};
  state = HubConnectionState.Disconnected;
  start = vi.fn(async () => {
    if (this.failNextStart) {
      this.failNextStart = false;
      throw new Error('negotiate failed');
    }
    this.state = HubConnectionState.Connected;
  });

  stop = vi.fn(async () => {
    this.state = HubConnectionState.Disconnected;
  });

  off = vi.fn();
  on = vi.fn();

  onclose(handler: () => void): void {
    this.closed = handler;
  }

  onreconnected(handler: () => void): void {
    this.reconnected = handler;
  }

  onreconnecting(handler: () => void): void {
    this.reconnecting = handler;
  }
}

function setup(isSessionLost: () => Promise<boolean> = async () => Promise.resolve(false)) {
  const hub = new FakeHub();
  const connection = new CasinoConnection(hub as unknown as HubConnection, isSessionLost);
  const seen: ConnectionStatus[] = [];
  connection.onStatus(status => seen.push(status));
  return { connection, hub, seen };
}

describe('casinoConnection', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('registers a pushed message on the hub and stops listening on request', () => {
    const { connection, hub } = setup();
    const handler = vi.fn();

    const stop = connection.on('TableUpdated', handler);
    stop();

    expect(hub.on).toHaveBeenCalledWith('TableUpdated', handler);
    expect(hub.off).toHaveBeenCalledWith('TableUpdated', handler);
  });

  it('goes from connecting to connected', async () => {
    const { connection, seen } = setup();

    await connection.start();

    expect(seen).toEqual(['connecting', 'connected']);
  });

  it('shows reconnecting while the library retries, then connected again', async () => {
    const { connection, hub, seen } = setup();
    await connection.start();

    hub.reconnecting();
    hub.reconnected();

    expect(seen.slice(2)).toEqual(['reconnecting', 'connected']);
  });

  it('tells the listeners when the library reconnects, and not on the first connect', async () => {
    const { connection, hub } = setup();
    const back = vi.fn();
    connection.onReconnected(back);

    await connection.start();
    expect(back).not.toHaveBeenCalled();
    hub.reconnecting();
    hub.reconnected();

    expect(back).toHaveBeenCalledTimes(1);
  });

  it('tells the listeners when the page starts the connection again after the library gave up', async () => {
    const { connection, hub } = setup();
    const back = vi.fn();
    const stop = connection.onReconnected(back);
    await connection.start();

    hub.state = HubConnectionState.Disconnected;
    hub.closed();
    await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)!);
    expect(back).toHaveBeenCalledTimes(1);

    stop();
    hub.state = HubConnectionState.Disconnected;
    hub.closed();
    await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)!);
    expect(back).toHaveBeenCalledTimes(1);
  });

  it('treats a start after a deliberate stop as a first connect', async () => {
    const { connection } = setup();
    const back = vi.fn();
    connection.onReconnected(back);
    await connection.start();

    await connection.stop();
    await connection.start();

    expect(back).not.toHaveBeenCalled();
  });

  it('still counts the connection as made when a listener throws', async () => {
    const { connection, hub } = setup();
    const back = vi.fn(() => {
      throw new Error('listener failed');
    });
    connection.onReconnected(back);
    await connection.start();
    hub.state = HubConnectionState.Disconnected;
    hub.closed();

    await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)!).catch(() => {});
    hub.state = HubConnectionState.Disconnected;
    hub.closed();
    await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)!).catch(() => {});

    expect(back.mock.calls.length).toBeGreaterThanOrEqual(2);
  });

  it('does not count a first connect that needed a retry as a reconnection', async () => {
    const { connection, hub } = setup();
    const back = vi.fn();
    connection.onReconnected(back);
    hub.failNextStart = true;

    await connection.start();
    await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)!);

    expect(connection.status).toBe('connected');
    expect(back).not.toHaveBeenCalled();
  });

  it('reports offline when the first connect fails and tries again later', async () => {
    const { connection, hub, seen } = setup();
    hub.failNextStart = true;

    await connection.start();
    expect(connection.status).toBe('offline');

    await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)!);
    expect(hub.start).toHaveBeenCalledTimes(2);
    expect(seen.at(-1)).toBe('connected');
  });

  it('starts over after the library gives up', async () => {
    const { connection, hub } = setup();
    await connection.start();

    hub.state = HubConnectionState.Disconnected;
    hub.closed();
    await vi.advanceTimersByTimeAsync(0);
    expect(connection.status).toBe('offline');

    await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)!);
    expect(connection.status).toBe('connected');
  });

  it('does not start a second time while connected', async () => {
    const { connection, hub } = setup();
    await connection.start();

    await connection.start();

    expect(hub.start).toHaveBeenCalledTimes(1);
    expect(connection.status).toBe('connected');
  });

  it('stays stopped when stop arrives during a pending start', async () => {
    const { connection, hub } = setup();
    let fail: () => void = () => {};
    hub.start.mockImplementationOnce(async () => new Promise<void>((_, reject) => {
      fail = () => reject(new Error('stopped'));
    }));
    const starting = connection.start();

    const stopping = connection.stop();
    fail();
    await Promise.all([starting, stopping]);
    await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)! * 2);

    expect(hub.start).toHaveBeenCalledTimes(1);
    expect(connection.status).toBe('idle');
  });

  it('does not retry after stop', async () => {
    const { connection, hub } = setup();
    await connection.start();

    await connection.stop();
    hub.closed();
    await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)! * 2);

    expect(hub.start).toHaveBeenCalledTimes(1);
    expect(connection.status).toBe('idle');
  });

  it('passes a hub call and its answer through', async () => {
    const { connection, hub } = setup();

    const answer = await connection.invoke<string>('GetState', 1, 'a');

    expect(answer).toBe('answer');
    expect(hub.invoke).toHaveBeenCalledWith('GetState', 1, 'a');
  });

  describe('when the login no longer holds', () => {
    it('reports it instead of retrying when the first connect fails', async () => {
      const { connection, hub } = setup(async () => Promise.resolve(true));
      const lost = vi.fn();
      connection.onSessionLost(lost);
      hub.failNextStart = true;

      await connection.start();
      await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)! * 2);

      expect(lost).toHaveBeenCalledTimes(1);
      expect(hub.start).toHaveBeenCalledTimes(1);
      expect(connection.status).toBe('idle');
    });

    it('reports it as soon as the server drops a connection, without waiting for the reconnect attempts', async () => {
      const { connection, hub } = setup(async () => Promise.resolve(true));
      const lost = vi.fn();
      connection.onSessionLost(lost);
      await connection.start();

      hub.reconnecting();
      await vi.advanceTimersByTimeAsync(0);

      expect(lost).toHaveBeenCalledTimes(1);
      expect(hub.stop).toHaveBeenCalled();
    });

    it('keeps retrying when the session is fine or cannot be checked', async () => {
      const { connection, hub } = setup(async () => Promise.reject(new Error('offline')));
      const lost = vi.fn();
      connection.onSessionLost(lost);
      hub.failNextStart = true;

      await connection.start();
      await vi.advanceTimersByTimeAsync(RECONNECT_DELAYS_MS.at(-1)!);

      expect(lost).not.toHaveBeenCalled();
      expect(hub.start).toHaveBeenCalledTimes(2);
    });

    it('reports a loss the hub announced once, and never starts again', async () => {
      const { connection, hub } = setup();
      const lost = vi.fn();
      connection.onSessionLost(lost);
      await connection.start();

      connection.reportSessionLost();
      connection.reportSessionLost();
      await connection.start();

      expect(lost).toHaveBeenCalledTimes(1);
      expect(hub.start).toHaveBeenCalledTimes(1);
    });
  });
});
