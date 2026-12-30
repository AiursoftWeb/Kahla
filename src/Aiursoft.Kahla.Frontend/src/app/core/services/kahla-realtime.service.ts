import { Injectable, OnDestroy, signal } from '@angular/core';
import { Subject } from 'rxjs';
import { WsClientFrame, WsServerFrame } from '../models/api.models';

export type ConnectionState = 'connected' | 'connecting' | 'offline';

interface HeartbeatTestConfig {
  pingIntervalMs?: number;
  pongTimeoutMs?: number;
}

/**
 * Single user-level multiplexed WebSocket client connected to /api/ws.
 * Handles exponential backoff reconnect, browser online/offline transitions,
 * heartbeat pong deadline detection for half-open tunnel sockets, and foreground probes.
 */
@Injectable({ providedIn: 'root' })
export class KahlaRealtimeService implements OnDestroy {
  private static readonly PING_INTERVAL_MS = 25_000;
  private static readonly PONG_TIMEOUT_MS = 8_000;
  private static readonly VISIBILITY_PROBE_TIMEOUT_MS = 5_000;
  private static readonly VISIBILITY_STALE_MS = 10_000;

  private ws: WebSocket | null = null;
  private reconnectTimer: ReturnType<typeof setTimeout> | null = null;
  private pingTimer: ReturnType<typeof setInterval> | null = null;
  private pongTimer: ReturnType<typeof setTimeout> | null = null;
  private lastInboundAt = 0;
  private reconnectAttempt = 0;
  private stopped = true;

  readonly connectionState = signal<ConnectionState>('offline');
  readonly frames$ = new Subject<WsServerFrame>();
  readonly connected$ = new Subject<void>();
  readonly disconnected$ = new Subject<void>();

  private readonly handleOnline = () => {
    if (this.stopped) return;
    this.reconnectAttempt = 0;
    if (this.ws?.readyState === WebSocket.OPEN) {
      this.sendHeartbeatProbe(KahlaRealtimeService.VISIBILITY_PROBE_TIMEOUT_MS);
    } else if (this.connectionState() !== 'connected') {
      this.connect();
    }
  };

  private readonly handleOffline = () => {
    this.connectionState.set('offline');
    if (this.ws) {
      try {
        this.ws.close();
      } catch {
        // Ignore close errors while offline.
      }
    }
  };

  private readonly handleVisibilityChange = () => {
    if (this.stopped || typeof document === 'undefined' || document.visibilityState !== 'visible') {
      return;
    }
    if (this.connectionState() === 'offline' && (typeof navigator === 'undefined' || navigator.onLine !== false)) {
      this.reconnectAttempt = 0;
      this.connect();
    } else if (
      this.ws?.readyState === WebSocket.OPEN &&
      Date.now() - this.lastInboundAt >= KahlaRealtimeService.VISIBILITY_STALE_MS
    ) {
      this.sendHeartbeatProbe(KahlaRealtimeService.VISIBILITY_PROBE_TIMEOUT_MS);
    }
  };

  constructor() {
    if (typeof window !== 'undefined') {
      window.addEventListener('online', this.handleOnline);
      window.addEventListener('offline', this.handleOffline);
    }
    if (typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', this.handleVisibilityChange);
    }
  }

  start(): void {
    this.stopped = false;
    this.connect();
  }

  stop(): void {
    this.stopped = true;
    this.clearTimers();
    const hadSocket = this.ws !== null;
    if (this.ws) {
      try {
        this.ws.close();
      } catch {
        // Ignore close errors.
      }
      this.ws = null;
    }
    this.connectionState.set('offline');
    if (hadSocket) {
      this.disconnected$.next();
    }
  }

  send(frame: WsClientFrame): boolean {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN) {
      return false;
    }
    try {
      this.ws.send(JSON.stringify(frame));
      return true;
    } catch {
      return false;
    }
  }

  private getHeartbeatTimings(): { pingIntervalMs: number; pongTimeoutMs: number } {
    if (typeof window !== 'undefined') {
      const cfg = (window as { __kahlaWsHeartbeatMs?: HeartbeatTestConfig }).__kahlaWsHeartbeatMs;
      if (cfg) {
        return {
          pingIntervalMs: typeof cfg.pingIntervalMs === 'number' && cfg.pingIntervalMs > 0
            ? cfg.pingIntervalMs
            : KahlaRealtimeService.PING_INTERVAL_MS,
          pongTimeoutMs: typeof cfg.pongTimeoutMs === 'number' && cfg.pongTimeoutMs > 0
            ? cfg.pongTimeoutMs
            : KahlaRealtimeService.PONG_TIMEOUT_MS
        };
      }
    }
    return {
      pingIntervalMs: KahlaRealtimeService.PING_INTERVAL_MS,
      pongTimeoutMs: KahlaRealtimeService.PONG_TIMEOUT_MS
    };
  }

  private sendHeartbeatProbe(timeoutMs: number): void {
    if (!this.ws || this.ws.readyState !== WebSocket.OPEN || this.pongTimer) {
      return;
    }
    if (!this.send({ type: 'ping' })) {
      this.forceReconnectCurrentSocket();
      return;
    }
    this.pongTimer = setTimeout(() => {
      this.forceReconnectCurrentSocket();
    }, timeoutMs);
  }

  private forceReconnectCurrentSocket(): void {
    const socket = this.ws;
    this.ws = null;
    this.clearTimers();
    this.connectionState.set('offline');
    this.disconnected$.next();
    try {
      socket?.close(4000, 'Heartbeat timeout');
    } catch {
      // Ignore close errors on dead/half-open sockets.
    }
    if (!this.stopped) {
      this.reconnectAttempt = 0;
      this.scheduleReconnect();
    }
  }

  private connect(): void {
    if (this.stopped) return;
    if (typeof navigator !== 'undefined' && navigator.onLine === false) {
      this.connectionState.set('offline');
      return;
    }
    if (this.ws && (this.ws.readyState === WebSocket.OPEN || this.ws.readyState === WebSocket.CONNECTING)) {
      return;
    }

    this.clearTimers();
    this.connectionState.set('connecting');

    const protocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
    const wsUrl = `${protocol}//${window.location.host}/api/ws`;

    try {
      const socket = new WebSocket(wsUrl);
      this.ws = socket;

      socket.onopen = () => {
        if (this.ws !== socket) return;
        this.reconnectAttempt = 0;
        this.lastInboundAt = Date.now();
        this.connectionState.set('connected');
        const { pingIntervalMs, pongTimeoutMs } = this.getHeartbeatTimings();
        this.pingTimer = setInterval(() => {
          this.sendHeartbeatProbe(pongTimeoutMs);
        }, pingIntervalMs);
        this.connected$.next();
      };

      socket.onmessage = (event) => {
        this.lastInboundAt = Date.now();
        this.clearPongTimer();
        if (typeof event.data !== 'string') return;
        try {
          const parsed = JSON.parse(event.data) as WsServerFrame;
          this.frames$.next(parsed);
        } catch {
          // Ignore malformed frames.
        }
      };

      socket.onerror = () => {
        // Close handler schedules reconnect cleanly.
      };

      socket.onclose = () => {
        if (this.ws !== socket) return;
        this.ws = null;
        this.clearTimers();
        this.connectionState.set('offline');
        this.disconnected$.next();
        if (!this.stopped) {
          this.scheduleReconnect();
        }
      };
    } catch {
      this.connectionState.set('offline');
      this.scheduleReconnect();
    }
  }

  private scheduleReconnect(): void {
    if (this.stopped) return;
    if (typeof navigator !== 'undefined' && navigator.onLine === false) {
      return;
    }
    const baseDelayMs = Math.min(15000, 1000 * Math.pow(2, this.reconnectAttempt));
    const jitterFactor = 0.75 + Math.random() * 0.5;
    const delayMs = Math.min(18000, Math.round(baseDelayMs * jitterFactor));
    this.reconnectAttempt = Math.min(this.reconnectAttempt + 1, 5);
    this.reconnectTimer = setTimeout(() => this.connect(), delayMs);
  }

  private clearPongTimer(): void {
    if (this.pongTimer) {
      clearTimeout(this.pongTimer);
      this.pongTimer = null;
    }
  }

  private clearTimers(): void {
    if (this.reconnectTimer) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }
    if (this.pingTimer) {
      clearInterval(this.pingTimer);
      this.pingTimer = null;
    }
    this.clearPongTimer();
  }

  ngOnDestroy(): void {
    this.stop();
    if (typeof window !== 'undefined') {
      window.removeEventListener('online', this.handleOnline);
      window.removeEventListener('offline', this.handleOffline);
    }
    if (typeof document !== 'undefined') {
      document.removeEventListener('visibilitychange', this.handleVisibilityChange);
    }
  }
}
