import { Injectable, inject, signal } from '@angular/core';
import { t } from '../i18n/i18n';
import { ContactView, ThreadSummary } from '../models/api.models';
import { KahlaRealtimeService } from './kahla-realtime.service';

export interface TypingIndicatorEntry {
  userId: string;
  displayName: string;
  expiresAt: number;
}

/**
 * Tracks live peer online presence and ephemeral per-thread typing indicators with auto-expiry.
 */
@Injectable({ providedIn: 'root' })
export class KahlaPresenceService {
  private readonly realtime = inject(KahlaRealtimeService);

  readonly peerPresence = signal<Record<string, boolean>>({});
  readonly typingByThread = signal<Record<number, TypingIndicatorEntry[]>>({});

  private typingCleanupTimer: ReturnType<typeof setTimeout> | null = null;
  private readonly lastTypingSentAt = new Map<number, number>();

  seedFromContacts(contacts: ContactView[]): void {
    const seed: Record<string, boolean> = { ...this.peerPresence() };
    for (const c of contacts) {
      if (typeof c.user.isOnline === 'boolean') {
        seed[c.user.id] = c.user.isOnline;
      }
    }
    this.peerPresence.set(seed);
  }

  seedFromThreads(threads: ThreadSummary[]): void {
    const seed: Record<string, boolean> = { ...this.peerPresence() };
    for (const th of threads) {
      if (th.peerUser && typeof th.peerUser.isOnline === 'boolean') {
        seed[th.peerUser.id] = th.peerUser.isOnline;
      }
    }
    this.peerPresence.set(seed);
  }

  setOnline(userId: string, isOnline: boolean): void {
    this.peerPresence.update((map) => ({
      ...map,
      [userId]: isOnline
    }));
  }

  isPeerOnline(thread: ThreadSummary | null | undefined): boolean {
    if (!thread?.isDirectMessage || !thread.peerUser) {
      return false;
    }
    return this.isUserOnline(thread.peerUser.id, thread.peerUser.isOnline);
  }

  isUserOnline(userId: string | null | undefined, fallback?: boolean | null): boolean {
    if (!userId) {
      return false;
    }
    const live = this.peerPresence()[userId];
    if (typeof live === 'boolean') {
      return live;
    }
    return Boolean(fallback);
  }

  sendTyping(threadId: number): void {
    if (this.realtime.connectionState() !== 'connected') {
      return;
    }
    const now = Date.now();
    const prev = this.lastTypingSentAt.get(threadId) ?? 0;
    if (now - prev < 2500) {
      return;
    }
    this.lastTypingSentAt.set(threadId, now);
    this.realtime.send({ type: 'typing', threadId });
  }

  recordIncomingTyping(threadId: number, userId: string, displayName?: string | null): void {
    const entry: TypingIndicatorEntry = {
      userId,
      displayName: displayName || t('common.someone', 'Someone'),
      expiresAt: Date.now() + 4500
    };
    this.typingByThread.update((map) => {
      const existing = map[threadId] ?? [];
      const filtered = existing.filter((e) => e.userId !== entry.userId);
      return { ...map, [threadId]: [...filtered, entry] };
    });
    this.scheduleTypingExpiry();
  }

  clearTypingSenders(threadId: number, senderIds: Set<string>): void {
    if (senderIds.size === 0) return;
    const current = this.typingByThread();
    const list = current[threadId];
    if (!list || list.length === 0) return;
    const kept = list.filter((e) => !senderIds.has(e.userId));
    if (kept.length === list.length) return;
    const next = { ...current };
    if (kept.length > 0) {
      next[threadId] = kept;
    } else {
      delete next[threadId];
    }
    this.typingByThread.set(next);
  }

  reset(): void {
    this.lastTypingSentAt.clear();
    if (this.typingCleanupTimer) {
      clearTimeout(this.typingCleanupTimer);
      this.typingCleanupTimer = null;
    }
    this.peerPresence.set({});
    this.typingByThread.set({});
  }

  private scheduleTypingExpiry(): void {
    if (this.typingCleanupTimer) {
      clearTimeout(this.typingCleanupTimer);
      this.typingCleanupTimer = null;
    }
    const current = this.typingByThread();
    let earliest = Number.POSITIVE_INFINITY;
    for (const entries of Object.values(current)) {
      for (const e of entries) {
        if (e.expiresAt < earliest) earliest = e.expiresAt;
      }
    }
    if (!Number.isFinite(earliest)) {
      return;
    }
    const delay = Math.max(100, earliest - Date.now() + 50);
    this.typingCleanupTimer = setTimeout(() => {
      const now = Date.now();
      const map = this.typingByThread();
      const next: Record<number, TypingIndicatorEntry[]> = {};
      let changed = false;
      for (const [tidStr, entries] of Object.entries(map)) {
        const kept = entries.filter((e) => e.expiresAt > now);
        if (kept.length !== entries.length) changed = true;
        if (kept.length > 0) next[Number(tidStr)] = kept;
      }
      if (changed) {
        this.typingByThread.set(next);
      }
      this.scheduleTypingExpiry();
    }, delay);
  }
}
