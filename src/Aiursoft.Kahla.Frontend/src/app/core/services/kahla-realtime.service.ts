import { Injectable, OnDestroy, signal } from '@angular/core';
import { Subject } from 'rxjs';
import { WsClientFrame, WsServerFrame } from '../models/api.models';

export type ConnectionState = 'connected' | 'connecting' | 'offline';

/**
 * Single user-level multiplexed WebSocket client connected to /api/ws.
 * Handles exponential backoff reconnect, browser online/offline transitions, and heartbeat pings.
 */
@Injectable({ providedIn: 'root' })
export class KahlaRealtimeService implements OnDestroy {
  private ws: WebSocket | null = null;
  private reconnectTimer: ReturnType<typeof setTimeout> | null = null;
  private pingTimer: ReturnType<typeof setInterval> | null = null;
  private reconnectAttempt = 0;
  private stopped = false;

  readonly connectionState = signal<ConnectionState>('offline');
  readonly frames$ = new Subject<WsServerFrame>();
  readonly connected$ = new Subject<void>();
  readonly disconnected$ = new Subject<void>();

  private readonly handleOnline = () => {
    this.reconnectAttempt = 0;
    if (this.connectionState() !== 'connected') {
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

  constructor() {
    if (typeof window !== 'undefined') {
      window.addEventListener('online', this.handleOnline);
      window.addEventListener('offline', this.handleOffline);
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
        this.connectionState.set('connected');
        this.pingTimer = setInterval(() => {
          this.send({ type: 'ping' });
        }, 25000);
        this.connected$.next();
      };

      socket.onmessage = (event) => {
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
    const delayMs = Math.min(15000, 1000 * Math.pow(2, this.reconnectAttempt));
    this.reconnectAttempt = Math.min(this.reconnectAttempt + 1, 5);
    this.reconnectTimer = setTimeout(() => this.connect(), delayMs);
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
  }

  ngOnDestroy(): void {
    this.stop();
    if (typeof window !== 'undefined') {
      window.removeEventListener('online', this.handleOnline);
      window.removeEventListener('offline', this.handleOffline);
    }
  }
}
