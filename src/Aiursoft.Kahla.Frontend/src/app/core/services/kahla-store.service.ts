import { Injectable, computed, inject, signal } from '@angular/core';
import { clearAppShellCache, t } from '../i18n/i18n';
import {
  BlockView,
  ChatMessageCommit,
  ContactView,
  OutboxCommit,
  SessionMe,
  ThreadSummary,
  UserPreferences,
  WsServerFrame
} from '../models/api.models';
import {
  MessageEnvelopeV2,
  encodeMessageEnvelope,
  generateUuidV4
} from '../protocol/message-protocol';
import { KahlaIndexedDbService } from '../storage/kahla-idb';
import { normalizeThemeId } from '../theme/kahla-themes';
import { KahlaApiService } from './kahla-api.service';
import { KahlaPresenceService, TypingIndicatorEntry } from './kahla-presence.service';
import { KahlaPushService } from './kahla-push.service';
import { KahlaRealtimeService } from './kahla-realtime.service';
import { KahlaThemeService } from './kahla-theme.service';
import { MediaUrlCacheService } from './media-url-cache.service';

export type { TypingIndicatorEntry };

export interface BeforeInstallPromptEvent extends Event {
  prompt(): Promise<void>;
  userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>;
}

/**
 * Coordinates offline-first IndexedDB hydration, real-time thread/message synchronization,
 * and Double-Pointer optimistic outbox delivery. Delegates media URL signing, theming,
 * Web Push registration, and presence/typing state to focused sibling services.
 */
@Injectable({ providedIn: 'root' })
export class KahlaStoreService {
  private readonly api = inject(KahlaApiService);
  private readonly idb = inject(KahlaIndexedDbService);
  private readonly realtime = inject(KahlaRealtimeService);
  private readonly mediaCache = inject(MediaUrlCacheService);
  private readonly themeService = inject(KahlaThemeService);
  private readonly pushService = inject(KahlaPushService);
  private readonly presence = inject(KahlaPresenceService);

  readonly session = signal<SessionMe | null>(null);
  readonly preferences = signal<UserPreferences | null>(null);
  readonly threads = signal<ThreadSummary[]>([]);
  readonly contacts = signal<ContactView[]>([]);
  readonly blocks = signal<BlockView[]>([]);
  readonly activeThreadId = signal<number | null>(null);
  readonly activeMessages = signal<ChatMessageCommit[]>([]);
  readonly activeOutbox = signal<OutboxCommit[]>([]);
  readonly hasMoreHistory = signal<boolean>(false);
  readonly loadingHistory = signal<boolean>(false);
  readonly toastMessage = signal<string | null>(null);
  readonly atMeThreads = signal<Record<number, boolean>>({});
  readonly lastReadCutoff = signal<Record<number, number>>({});
  readonly newGroupModalOpen = signal<boolean>(false);
  readonly pwaInstallPrompt = signal<BeforeInstallPromptEvent | null>(null);
  readonly viewportHeight = signal<number>(typeof window !== 'undefined' ? window.innerHeight : 0);
  readonly csrfToken = signal<string>(
    typeof document !== 'undefined'
      ? document.querySelector('meta[name="csrf-token"]')?.getAttribute('content') ??
        document.getElementById('loc-data')?.getAttribute('data-csrf-token') ??
        ''
      : ''
  );

  // Delegated reactive views from focused core services
  readonly connectionState = this.realtime.connectionState;
  readonly signedUrls = this.mediaCache.signedUrls;
  readonly expiredMediaPaths = this.mediaCache.expiredMediaPaths;
  readonly themeId = this.themeService.themeId;
  readonly darkTheme = this.themeService.darkTheme;
  readonly peerPresence = this.presence.peerPresence;
  readonly typingByThread = this.presence.typingByThread;

  readonly activeThread = computed(() => {
    const id = this.activeThreadId();
    return id === null ? null : this.threads().find((th) => th.id === id) ?? null;
  });

  readonly totalUnreadCount = computed(() =>
    this.threads().reduce((sum, th) => sum + (th.muted ? 0 : Math.max(0, th.unreadCount)), 0)
  );

  readonly joinedThreadIds = computed(() => new Set(this.threads().map((th) => th.id)));

  readonly needsLegalAcceptance = computed(() => {
    const me = this.session();
    if (!me || !me.requiredLegalTermsVersion) {
      return false;
    }
    return me.acceptedLegalTermsVersion !== me.requiredLegalTermsVersion;
  });

  private static readonly MAX_LIVE_MESSAGES_WINDOW = 300;
  private static readonly MAX_IDB_MESSAGES_PER_THREAD = 2500;
  private static readonly MAX_PUSH_BATCH_COMMITS = 50;
  private static readonly MAX_PUSH_BATCH_CHARS = 48 * 1024;
  private static readonly CATCHUP_PAGE_SIZE = 80;
  private static readonly MAX_CONTIGUOUS_CATCHUP_GAP = 200;
  private static readonly READ_MARK_DEBOUNCE_MS = 1500;
  private static readonly THREAD_PERSIST_DEBOUNCE_MS = 150;

  private readonly persistedOutboxIds = new Set<string>();
  private readonly pendingReadMarks = new Map<number, number>();
  private readonly readMarkTimers = new Map<number, ReturnType<typeof setTimeout>>();
  private readonly pendingThreadWrites = new Map<number, ThreadSummary>();
  private threadWriteTimer: ReturnType<typeof setTimeout> | null = null;
  private awaitingCatchUpThreadId: number | null = null;
  private catchUpSeq = 0;
  private lastThreadsRefreshAt = 0;
  private threadsRefreshPromise: Promise<void> | null = null;
  private readonly allOutbox = new Map<string, OutboxCommit>();
  private initialized = false;
  private sessionVerified = false;
  private toastTimer: ReturnType<typeof setTimeout> | null = null;

  constructor() {
    this.realtime.frames$.subscribe((frame) => {
      void this.handleServerFrame(frame);
    });
    this.realtime.connected$.subscribe(() => {
      void this.onSocketConnected();
    });
    this.realtime.disconnected$.subscribe(() => {
      this.onSocketDisconnected();
    });
    if (typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'hidden') {
          this.flushAllPendingReadMarks();
          void this.flushPendingThreadWrites();
        }
      });
    }
    if (typeof window !== 'undefined') {
      window.addEventListener('pagehide', () => {
        this.flushAllPendingReadMarks();
        void this.flushPendingThreadWrites();
      });
    }
  }

  private readBootUserId(): string | null {
    if (typeof document === 'undefined') {
      return null;
    }
    const raw = document.getElementById('loc-data')?.getAttribute('data-user-id')?.trim();
    return raw ? raw : null;
  }

  async initialize(): Promise<void> {
    if (this.initialized) return;
    this.initialized = true;

    const bootUserId = this.readBootUserId();
    if (bootUserId) {
      // 1. Scope IndexedDB strictly to the server-authenticated user ID before reading any offline cache/outbox.
      await this.idb.configureUserScope(bootUserId);

      const [cachedMe, cachedThreads, cachedOutbox, cachedThemeId] = await Promise.all([
        this.idb.getMeta<SessionMe>('session_me'),
        this.idb.getThreads(),
        this.idb.getAllOutbox(),
        this.idb.getMeta<number>('theme_id')
      ]);

      if (cachedMe && cachedMe.id === bootUserId) {
        this.session.set(cachedMe);
        if (cachedThreads.length > 0) {
          this.threads.set(this.sortThreads(cachedThreads));
        }
        for (const item of cachedOutbox) {
          if (item.status === 'sending') {
            const normalized: OutboxCommit = { ...item, status: 'pending' };
            this.allOutbox.set(normalized.id, normalized);
            void this.idb.putOutboxItem(normalized);
          } else {
            this.allOutbox.set(item.id, item);
          }
          this.persistedOutboxIds.add(item.id);
        }
      } else if (cachedMe && cachedMe.id !== bootUserId) {
        await this.idb.clearAll();
      }

      this.applyThemeId(this.themeService.resolveInitialThemeId(cachedThemeId), false);
      this.syncDocumentBadge();

      // 2. Register /app/-scoped Service Worker quietly
      this.pushService.registerServiceWorker();

      // 3. Connect WebSocket and refresh session/threads/contacts in parallel
      this.realtime.start();
      await this.refreshSessionAndThreads();
      return;
    }

    // Fallback when shell HTML did not supply data-user-id (e.g., standalone dev harness):
    // confirm identity via getMe() BEFORE reading any outbox or connecting WebSocket.
    this.applyThemeId(this.themeService.resolveInitialThemeId(null), false);
    this.pushService.registerServiceWorker();
    try {
      const me = await this.api.getMe();
      this.syncCsrfToken(me.csrfToken);
      await this.idb.configureUserScope(me.id);
      this.session.set(me);
      this.sessionVerified = true;
      await this.idb.setMeta('session_me', me);
      const cachedOutbox = await this.idb.getAllOutbox();
      for (const item of cachedOutbox) {
        const normalized: OutboxCommit = item.status === 'sending' ? { ...item, status: 'pending' } : item;
        this.allOutbox.set(normalized.id, normalized);
        this.persistedOutboxIds.add(normalized.id);
      }
      this.realtime.start();
      await this.refreshSessionAndThreads();
    } catch {
      // Auth interceptor handles 401 redirect cleanly.
    }
  }

  async refreshSessionAndThreads(): Promise<void> {
    const previousId = this.session()?.id ?? this.readBootUserId();
    const [meResult] = await Promise.allSettled([
      this.api.getMe(),
      (async () => {
        try {
          const prefs = await this.api.getPreferences();
          this.preferences.set(prefs);
          this.applyThemeId(normalizeThemeId(prefs.themeId), true);
        } catch {
          // Ignore while offline.
        }
      })(),
      this.refreshThreads(true),
      this.refreshContactsAndBlocks()
    ]);

    if (meResult.status === 'fulfilled') {
      const me = meResult.value;
      this.syncCsrfToken(me.csrfToken);
      if (previousId && previousId !== me.id) {
        this.sessionVerified = false;
        this.realtime.stop();
        await this.resetLocalUserData();
        await this.idb.configureUserScope(me.id);
        this.session.set(me);
        await this.idb.setMeta('session_me', me);
        const userOutbox = await this.idb.getAllOutbox();
        for (const item of userOutbox) {
          const normalized: OutboxCommit = item.status === 'sending' ? { ...item, status: 'pending' } : item;
          this.allOutbox.set(normalized.id, normalized);
          this.persistedOutboxIds.add(normalized.id);
        }
        this.sessionVerified = true;
        this.realtime.start();
        await Promise.all([this.refreshThreads(true), this.refreshContactsAndBlocks()]);
        this.flushAllVerifiedOutbox();
        return;
      }
      await this.idb.configureUserScope(me.id);
      this.session.set(me);
      this.sessionVerified = true;
      await this.idb.setMeta('session_me', me);
      this.flushAllVerifiedOutbox();
    }
  }

  private syncCsrfToken(token?: string): void {
    if (!token) {
      return;
    }
    this.csrfToken.set(token);
    if (typeof document !== 'undefined') {
      document.querySelector('meta[name="csrf-token"]')?.setAttribute('content', token);
      document.getElementById('loc-data')?.setAttribute('data-csrf-token', token);
    }
  }

  private flushAllVerifiedOutbox(): void {
    if (!this.sessionVerified || this.connectionState() !== 'connected') {
      return;
    }
    const threadIds = new Set<number>();
    for (const item of this.allOutbox.values()) {
      if (item.status === 'pending' && this.persistedOutboxIds.has(item.id)) {
        threadIds.add(item.threadId);
      }
    }
    for (const tid of threadIds) {
      this.tryFlushOutboxForThread(tid);
    }
  }

  async refreshContactsAndBlocks(): Promise<void> {
    if (typeof navigator !== 'undefined' && navigator.onLine === false) {
      return;
    }
    try {
      const [contactsRes, blocksRes] = await Promise.all([
        this.api.getContacts(),
        this.api.getBlocks()
      ]);
      const contactsList = contactsRes.items ?? [];
      this.presence.seedFromContacts(contactsList);
      this.contacts.set(contactsList);
      this.blocks.set(blocksRes.items ?? []);
    } catch {
      // Keep existing cached lists while offline.
    }
  }

  async refreshThreads(force = true): Promise<void> {
    if (!force && this.threadsRefreshPromise) {
      return this.threadsRefreshPromise;
    }
    if (!force && Date.now() - this.lastThreadsRefreshAt < 2000) {
      return;
    }
    let task!: Promise<void>;
    task = (async () => {
      try {
        const res = await this.api.getMyThreads();
        const sorted = this.sortThreads(res.items ?? []);
        this.presence.seedFromThreads(sorted);
        this.threads.set(sorted);
        this.lastThreadsRefreshAt = Date.now();
        this.syncDocumentBadge();
        this.clearPendingThreadWrites();
        await this.idb.replaceThreads(sorted);
      } catch {
        // Keep cached threads when offline.
      } finally {
        if (this.threadsRefreshPromise === task) {
          this.threadsRefreshPromise = null;
        }
      }
    })();
    this.threadsRefreshPromise = task;
    return task;
  }

  async selectThread(threadId: number | null): Promise<void> {
    const prevId = this.activeThreadId();
    if (prevId !== null && prevId !== threadId) {
      void this.flushReadMark(prevId);
    }
    const seq = ++this.catchUpSeq;
    this.awaitingCatchUpThreadId = null;
    this.activeThreadId.set(threadId);
    if (threadId === null) {
      this.activeMessages.set([]);
      this.activeOutbox.set([]);
      this.hasMoreHistory.set(false);
      this.realtime.send({ type: 'unsubscribe' });
      return;
    }

    // Snapshot unread cutoff for the classic "LAST READ" divider before marking read
    const existing = this.threads().find((th) => th.id === threadId);
    if (!existing && typeof navigator !== 'undefined' && navigator.onLine !== false) {
      void this.refreshThreads(true);
    }
    if (existing && existing.unreadCount > 0 && existing.readMessageIndex > 0) {
      this.lastReadCutoff.update((map) => ({ ...map, [threadId]: existing.readMessageIndex }));
    } else {
      this.lastReadCutoff.update((map) => {
        if (!(threadId in map)) return map;
        const copy = { ...map };
        delete copy[threadId];
        return copy;
      });
    }
    this.clearAtMe(threadId);

    // Step 1: 0ms offline-first read from IndexedDB
    const localTail = await this.idb.getThreadTail(threadId, KahlaStoreService.CATCHUP_PAGE_SIZE);
    if (this.activeThreadId() !== threadId) return;

    this.activeMessages.set(localTail);
    this.syncActiveOutboxSignal(threadId);
    this.hasMoreHistory.set(localTail.length > 0 && localTail[0].offset > 0);
    void this.mediaCache.signMediaInCommits(threadId, localTail);

    // Step 2: 1-RTT multiplexed WS subscribe + exact offset catch-up (or tail jump for huge gaps)
    const pulledOffset = await this.idb.getPulledOffset(threadId);
    if (this.activeThreadId() !== threadId) return;

    const subscribeFrame = this.buildSubscribePayload(threadId, pulledOffset);
    const sent = this.realtime.send(subscribeFrame);
    if (sent) {
      this.awaitingCatchUpThreadId = threadId;
    }

    // Fallback to REST catch-up if socket is still connecting
    if (!sent && navigator.onLine !== false) {
      try {
        const res = subscribeFrame.start !== undefined
          ? await this.api.getMessagesRange(threadId, subscribeFrame.start, subscribeFrame.take)
          : await this.api.getMessagesTail(threadId, subscribeFrame.take);
        if (res.messages.length > 0) {
          await this.ingestConfirmedMessages(threadId, res.messages, res.totalCount);
        }
        const fetchedEnd = res.messages.length > 0
          ? res.messages[res.messages.length - 1].offset + 1
          : res.totalCount;
        const syncedUpTo = await this.completeCatchUpIfNeeded(threadId, fetchedEnd, res.totalCount, seq);
        if (this.activeThreadId() === threadId && syncedUpTo > 0) {
          const current = this.activeMessages();
          this.hasMoreHistory.set(current.length > 0 && current[0].offset > 0);
          await this.markThreadRead(threadId, syncedUpTo);
        }
      } catch {
        // Offline — local IndexedDB messages remain visible and usable.
      }
    }
  }

  async loadOlderMessages(): Promise<void> {
    const threadId = this.activeThreadId();
    if (threadId === null || this.loadingHistory()) return;

    const current = this.activeMessages();
    const earliestOffset = current.length > 0 ? current[0].offset : 0;
    if (earliestOffset <= 0) {
      this.hasMoreHistory.set(false);
      return;
    }

    this.loadingHistory.set(true);
    try {
      const wantStart = Math.max(0, earliestOffset - 50);
      const wantEnd = earliestOffset - 1;

      let older = await this.idb.getThreadRange(threadId, wantStart, wantEnd);
      if (older.length < wantEnd - wantStart + 1 && navigator.onLine !== false) {
        const res = await this.api.getMessagesRange(threadId, wantStart, wantEnd - wantStart + 1);
        if (res.messages.length > 0) {
          await this.idb.putMessagesBatch(res.messages);
          older = res.messages;
        }
      }

      if (this.activeThreadId() === threadId && older.length > 0) {
        const merged = this.mergeSortedCommits(older, this.activeMessages());
        this.activeMessages.set(merged);
        this.hasMoreHistory.set(merged[0].offset > 0);
        void this.mediaCache.signMediaInCommits(threadId, older);
      } else {
        this.hasMoreHistory.set(false);
      }
    } catch {
      this.showToast(t('store.loadEarlierOffline', 'Unable to load earlier messages while offline.'));
    } finally {
      this.loadingHistory.set(false);
    }
  }

  /**
   * Double-Pointer Optimistic Send:
   * 1. Generates client UUID and persists immediately to IndexedDB outbox as 'pending'.
   * 2. Shows immediately in active thread UI.
   * 3. Advances the in-memory LastPushed frontier synchronously by transitioning only 'pending' items to 'sending'.
   */
  async sendMessage(threadId: number, envelope: MessageEnvelopeV2, ats: string[] = []): Promise<void> {
    const commitId = generateUuidV4();
    const content = encodeMessageEnvelope(envelope);
    const preview = envelope.preview || 'Message';

    const outboxItem: OutboxCommit = {
      id: commitId,
      threadId,
      content,
      preview,
      ats,
      flags: 0,
      createdAt: new Date().toISOString(),
      status: 'pending'
    };

    this.allOutbox.set(commitId, outboxItem);
    if (this.activeThreadId() === threadId) {
      this.syncActiveOutboxSignal(threadId);
    }
    this.updateThreadSummaryPreview(threadId, preview, outboxItem.createdAt, this.session()?.id ?? null, 0);

    await this.idb.putOutboxItem(outboxItem);
    if (!this.allOutbox.has(commitId)) {
      return;
    }
    this.persistedOutboxIds.add(commitId);
    this.tryFlushOutboxForThread(threadId);
  }

  async retryOutboxItem(itemId: string): Promise<void> {
    const item = this.allOutbox.get(itemId);
    if (!item) return;
    const updated: OutboxCommit = { ...item, status: 'pending', errorMessage: undefined };
    this.allOutbox.set(itemId, updated);
    if (this.activeThreadId() === item.threadId) {
      this.syncActiveOutboxSignal(item.threadId);
    }
    await this.idb.putOutboxItem(updated);
    if (!this.allOutbox.has(itemId)) {
      return;
    }
    this.persistedOutboxIds.add(itemId);
    this.tryFlushOutboxForThread(item.threadId);
  }

  async discardOutboxItem(itemId: string): Promise<void> {
    const item = this.allOutbox.get(itemId);
    if (!item) return;
    this.allOutbox.delete(itemId);
    this.persistedOutboxIds.delete(itemId);
    await this.idb.deleteOutboxItems([itemId]);
    if (this.activeThreadId() === item.threadId) {
      this.syncActiveOutboxSignal(item.threadId);
    }
  }

  async markThreadRead(threadId: number, readIndex?: number, immediate = true): Promise<void> {
    const thread = this.threads().find((th) => th.id === threadId);
    const target = readIndex ?? thread?.totalMessageCount ?? 0;
    if (target <= 0) return;

    this.clearAtMe(threadId);
    this.patchThreadSummary(threadId, (th) => ({
      ...th,
      readMessageIndex: Math.max(th.readMessageIndex, target),
      unreadCount: Math.max(0, th.totalMessageCount - Math.max(th.readMessageIndex, target))
    }));
    this.syncDocumentBadge();

    const prevPending = this.pendingReadMarks.get(threadId) ?? 0;
    this.pendingReadMarks.set(threadId, Math.max(prevPending, target));

    if (immediate) {
      await this.flushReadMark(threadId);
      return;
    }

    if (!this.readMarkTimers.has(threadId)) {
      const timer = setTimeout(() => {
        this.readMarkTimers.delete(threadId);
        void this.flushReadMark(threadId);
      }, KahlaStoreService.READ_MARK_DEBOUNCE_MS);
      this.readMarkTimers.set(threadId, timer);
    }
  }

  async removeThreadLocally(threadId: number): Promise<void> {
    this.pendingThreadWrites.delete(threadId);
    await this.idb.deleteThreadData(threadId);
    if (this.awaitingCatchUpThreadId === threadId) {
      this.awaitingCatchUpThreadId = null;
    }
    for (const [id, item] of this.allOutbox.entries()) {
      if (item.threadId === threadId) {
        this.allOutbox.delete(id);
        this.persistedOutboxIds.delete(id);
      }
    }
    this.threads.set(this.threads().filter((th) => th.id !== threadId));
    if (this.activeThreadId() === threadId) {
      await this.selectThread(null);
    }
  }

  // Thin delegation facades preserving clean ergonomics for components
  ensureSignedUrls(threadId: number, logicalPaths: string[]): Promise<void> {
    return this.mediaCache.ensureSignedUrls(threadId, logicalPaths);
  }

  getSignedUrl(logicalPath: string): string | null {
    return this.mediaCache.getSignedUrl(logicalPath);
  }

  isMediaExpired(logicalPath: string): boolean {
    return this.mediaCache.isMediaExpired(logicalPath);
  }

  isPeerOnline(thread: ThreadSummary | null | undefined): boolean {
    return this.presence.isPeerOnline(thread);
  }

  isUserOnline(userId: string | null | undefined, fallback?: boolean | null): boolean {
    return this.presence.isUserOnline(userId, fallback);
  }

  sendTyping(threadId: number): void {
    this.presence.sendTyping(threadId);
  }

  async searchThreadMessages(threadId: number, query: string): Promise<ChatMessageCommit[]> {
    return this.idb.searchThreadMessages(threadId, query, 50);
  }

  async ensureOffsetLoaded(threadId: number, targetOffset: number): Promise<boolean> {
    if (this.activeThreadId() !== threadId) {
      return false;
    }
    if (this.activeMessages().some((m) => m.offset === targetOffset)) {
      return true;
    }
    const start = Math.max(0, targetOffset - 20);
    const end = targetOffset + 20;
    let loaded = await this.idb.getThreadRange(threadId, start, end);
    if (!loaded.some((m) => m.offset === targetOffset) && navigator.onLine !== false) {
      try {
        const res = await this.api.getMessagesRange(threadId, start, end - start + 1);
        if (res.messages.length > 0) {
          await this.idb.putMessagesBatch(res.messages);
          loaded = res.messages;
        }
      } catch {
        // Offline — stick with cached subset.
      }
    }
    if (this.activeThreadId() !== threadId) {
      return false;
    }
    if (loaded.length > 0) {
      const merged = this.mergeSortedCommits(this.activeMessages(), loaded);
      this.activeMessages.set(merged);
      this.hasMoreHistory.set(merged[0].offset > 0);
      void this.mediaCache.signMediaInCommits(threadId, loaded);
    }
    return this.activeMessages().some((m) => m.offset === targetOffset);
  }

  applyTheme(dark: boolean): void {
    this.applyThemeId(dark ? 2 : 1, true);
  }

  applyThemeId(rawThemeId: number, persistRemote = false): void {
    const applied = this.themeService.applyThemeId(rawThemeId);
    if (persistRemote) {
      const currentPrefs = this.preferences();
      if (currentPrefs) {
        this.preferences.set({ ...currentPrefs, themeId: applied });
      }
    }
  }

  syncDocumentBadge(): void {
    this.themeService.syncDocumentBadge(this.totalUnreadCount(), this.session()?.projectName);
  }

  showToast(message: string): void {
    this.toastMessage.set(message);
    if (this.toastTimer) clearTimeout(this.toastTimer);
    this.toastTimer = setTimeout(() => {
      this.toastMessage.set(null);
    }, 3500);
  }

  async prepareSignOut(): Promise<void> {
    this.realtime.stop();
    await this.resetLocalUserData();
    await this.idb.deleteCurrentDatabase();
    await clearAppShellCache();
    this.session.set(null);
    this.preferences.set(null);
  }

  enableWebPush(): Promise<boolean> {
    return this.pushService.enableWebPush((msg) => this.showToast(msg));
  }

  sendTestLocalNotification(): Promise<void> {
    return this.pushService.sendTestLocalNotification((msg) => this.showToast(msg));
  }

  private buildSubscribePayload(threadId: number, pulledOffset: number): {
    type: 'subscribe';
    threadId: number;
    start?: number;
    take: number;
  } {
    const knownTotal = this.threads().find((th) => th.id === threadId)?.totalMessageCount ?? 0;
    const useStartCatchUp =
      pulledOffset > 0 &&
      (knownTotal === 0 || knownTotal - pulledOffset <= KahlaStoreService.MAX_CONTIGUOUS_CATCHUP_GAP);
    return {
      type: 'subscribe',
      threadId,
      ...(useStartCatchUp ? { start: pulledOffset } : {}),
      take: KahlaStoreService.CATCHUP_PAGE_SIZE
    };
  }

  private async completeCatchUpIfNeeded(
    threadId: number,
    fetchedEnd: number,
    initialTotal: number,
    seq: number
  ): Promise<number> {
    let total = initialTotal;
    if (total <= fetchedEnd) {
      return total;
    }

    const remaining = total - fetchedEnd;
    if (remaining <= KahlaStoreService.MAX_CONTIGUOUS_CATCHUP_GAP) {
      let cursor = fetchedEnd;
      while (cursor < total && this.catchUpSeq === seq && this.activeThreadId() === threadId) {
        const res = await this.api.getMessagesRange(threadId, cursor, KahlaStoreService.CATCHUP_PAGE_SIZE);
        if (res.messages.length === 0) {
          break;
        }
        total = Math.max(total, res.totalCount);
        await this.ingestConfirmedMessages(threadId, res.messages, total);
        cursor = res.messages[res.messages.length - 1].offset + 1;
      }
      return cursor;
    }

    const tailRes = await this.api.getMessagesTail(threadId, KahlaStoreService.CATCHUP_PAGE_SIZE);
    if (this.catchUpSeq === seq && this.activeThreadId() === threadId && tailRes.messages.length > 0) {
      total = Math.max(total, tailRes.totalCount);
      await this.ingestConfirmedMessages(threadId, tailRes.messages, total, true);
      return tailRes.messages[tailRes.messages.length - 1].offset + 1;
    }
    return fetchedEnd;
  }

  private async flushReadMark(threadId: number): Promise<void> {
    const timer = this.readMarkTimers.get(threadId);
    if (timer) {
      clearTimeout(timer);
      this.readMarkTimers.delete(threadId);
    }

    const target = this.pendingReadMarks.get(threadId);
    if (target == null || target <= 0) {
      return;
    }
    this.pendingReadMarks.delete(threadId);

    const sent = this.realtime.send({
      type: 'mark_read',
      threadId,
      readMessageIndex: target
    });

    if (!sent && navigator.onLine !== false) {
      try {
        await this.api.updateMyThreadState(threadId, { readMessageIndex: target });
      } catch {
        // Retry on next reconnect.
      }
    }
  }

  private flushAllPendingReadMarks(): void {
    const ids = Array.from(this.pendingReadMarks.keys());
    for (const tid of ids) {
      void this.flushReadMark(tid);
    }
  }

  private clearAtMe(threadId: number): void {
    this.atMeThreads.update((map) => {
      if (!map[threadId]) return map;
      const copy = { ...map };
      delete copy[threadId];
      return copy;
    });
  }

  private async resetLocalUserData(): Promise<void> {
    this.allOutbox.clear();
    this.persistedOutboxIds.clear();
    this.awaitingCatchUpThreadId = null;
    for (const timer of this.readMarkTimers.values()) {
      clearTimeout(timer);
    }
    this.readMarkTimers.clear();
    this.pendingReadMarks.clear();
    this.clearPendingThreadWrites();
    this.mediaCache.reset();
    this.presence.reset();
    this.threads.set([]);
    this.contacts.set([]);
    this.blocks.set([]);
    this.activeThreadId.set(null);
    this.activeMessages.set([]);
    this.activeOutbox.set([]);
    this.hasMoreHistory.set(false);
    try {
      await this.idb.clearAll();
    } catch {
      // Ignore storage cleanup errors during sign-out.
    }
  }

  private onSocketDisconnected(): void {
    this.flushAllPendingReadMarks();
    this.catchUpSeq++;
    this.awaitingCatchUpThreadId = null;
    this.resetInFlightOutboxToPending();
  }

  private resetInFlightOutboxToPending(): void {
    const activeId = this.activeThreadId();
    let activeChanged = false;
    for (const [id, item] of this.allOutbox.entries()) {
      if (item.status === 'sending') {
        this.allOutbox.set(id, { ...item, status: 'pending' });
        if (item.threadId === activeId) {
          activeChanged = true;
        }
      }
    }
    if (activeChanged && activeId !== null) {
      this.syncActiveOutboxSignal(activeId);
    }
  }

  private async onSocketConnected(): Promise<void> {
    this.resetInFlightOutboxToPending();
    void this.refreshThreads(false);

    const activeId = this.activeThreadId();
    if (activeId !== null) {
      this.awaitingCatchUpThreadId = activeId;
      const pulledOffset = await this.idb.getPulledOffset(activeId);
      if (this.activeThreadId() === activeId && this.connectionState() === 'connected') {
        const sent = this.realtime.send(this.buildSubscribePayload(activeId, pulledOffset));
        if (!sent && this.awaitingCatchUpThreadId === activeId) {
          this.awaitingCatchUpThreadId = null;
        }
      } else if (this.awaitingCatchUpThreadId === activeId) {
        this.awaitingCatchUpThreadId = null;
      }
    }

    const threadIds = new Set<number>();
    for (const item of this.allOutbox.values()) {
      if (item.status === 'pending' && this.persistedOutboxIds.has(item.id) && item.threadId !== activeId) {
        threadIds.add(item.threadId);
      }
    }
    for (const tid of threadIds) {
      this.tryFlushOutboxForThread(tid);
    }
  }

  private tryFlushOutboxForThread(threadId: number): void {
    // Never flush persisted offline outbox messages until GET /api/session/me has verified the live
    // server identity (protects shared browsers when a cached /app SW shell briefly reports an older user).
    if (!this.sessionVerified || this.awaitingCatchUpThreadId === threadId) {
      return;
    }

    const pending = Array.from(this.allOutbox.values())
      .filter((item) => item.threadId === threadId && item.status === 'pending' && this.persistedOutboxIds.has(item.id))
      .sort((a, b) => a.createdAt.localeCompare(b.createdAt));

    if (pending.length === 0) return;

    let transitioned = false;
    let index = 0;

    while (index < pending.length) {
      const chunk: OutboxCommit[] = [];
      let chunkChars = 0;
      while (index < pending.length && chunk.length < KahlaStoreService.MAX_PUSH_BATCH_COMMITS) {
        const candidate = pending[index];
        const estChars = candidate.content.length + candidate.preview.length + 256;
        if (chunk.length > 0 && chunkChars + estChars > KahlaStoreService.MAX_PUSH_BATCH_CHARS) {
          break;
        }
        chunk.push(candidate);
        chunkChars += estChars;
        index++;
      }

      const commits = chunk.map((item) => ({
        id: item.id,
        content: item.content,
        preview: item.preview,
        ats: item.ats,
        flags: item.flags
      }));

      const sentOverWs = this.realtime.send({
        type: 'push',
        threadId,
        commits
      });

      if (!sentOverWs) {
        break;
      }

      for (const item of chunk) {
        this.allOutbox.set(item.id, { ...item, status: 'sending' });
        transitioned = true;
      }
    }

    if (transitioned && this.activeThreadId() === threadId) {
      this.syncActiveOutboxSignal(threadId);
    }
  }

  private async handleServerFrame(frame: WsServerFrame): Promise<void> {
    switch (frame.type) {
      case 'subscribed': {
        if (frame.threadId == null) return;
        const seq = this.catchUpSeq;
        const total = frame.totalCount ?? 0;
        const incoming = frame.messages ?? [];
        if (incoming.length > 0) {
          await this.ingestConfirmedMessages(frame.threadId, incoming, total);
        }
        const fetchedEnd = incoming.length > 0
          ? incoming[incoming.length - 1].offset + 1
          : total;
        let syncedUpTo = fetchedEnd;
        if (total > fetchedEnd && this.activeThreadId() === frame.threadId) {
          try {
            syncedUpTo = await this.completeCatchUpIfNeeded(frame.threadId, fetchedEnd, total, seq);
          } catch {
            syncedUpTo = fetchedEnd;
          }
        }
        if (this.awaitingCatchUpThreadId === frame.threadId && this.catchUpSeq === seq) {
          this.awaitingCatchUpThreadId = null;
        }
        if (this.activeThreadId() === frame.threadId && this.catchUpSeq === seq) {
          const current = this.activeMessages();
          this.hasMoreHistory.set(current.length > 0 && current[0].offset > 0);
          if (syncedUpTo > 0) {
            await this.markThreadRead(frame.threadId, syncedUpTo);
          }
          this.tryFlushOutboxForThread(frame.threadId);
        }
        break;
      }

      case 'messages': {
        if (frame.threadId == null || !frame.messages || frame.messages.length === 0) return;
        this.presence.clearTypingSenders(frame.threadId, new Set(frame.messages.map((m) => m.senderId)));
        const total = frame.totalCount ?? (frame.messages[frame.messages.length - 1].offset + 1);
        await this.ingestConfirmedMessages(frame.threadId, frame.messages, total);
        if (this.activeThreadId() === frame.threadId) {
          await this.markThreadRead(frame.threadId, total, false);
        }
        break;
      }

      case 'presence': {
        if (!frame.userId) return;
        this.presence.setOnline(frame.userId, Boolean(frame.isOnline));
        break;
      }

      case 'typing': {
        if (!frame.threadId || !frame.userId || frame.userId === this.session()?.id) return;
        this.presence.recordIncomingTyping(frame.threadId, frame.userId, frame.displayName);
        break;
      }

      case 'thread_updated': {
        if (frame.threadId == null) return;
        const existing = this.threads().find((th) => th.id === frame.threadId);
        if (!existing) {
          await this.refreshThreads();
          return;
        }
        const newTotal = frame.totalCount ?? existing.totalMessageCount;
        const isViewing = this.activeThreadId() === frame.threadId;
        const unread = isViewing ? 0 : Math.max(0, newTotal - existing.readMessageIndex);
        if (!isViewing && frame.atMe) {
          this.atMeThreads.update((map) => ({ ...map, [frame.threadId!]: true }));
        }
        this.patchThreadSummary(frame.threadId, (th) => ({
          ...th,
          totalMessageCount: newTotal,
          unreadCount: unread,
          lastMessagePreview: frame.lastMessagePreview ?? th.lastMessagePreview,
          lastMessageTime: frame.lastMessageTime ?? th.lastMessageTime,
          lastMessageSenderId: frame.senderId ?? th.lastMessageSenderId
        }));
        this.syncDocumentBadge();
        break;
      }

      case 'thread_dissolved': {
        if (frame.threadId == null) return;
        const dissolvedId = frame.threadId;
        this.threads.update((list) => list.filter((th) => th.id !== dissolvedId));
        if (this.activeThreadId() === dissolvedId) {
          this.activeThreadId.set(null);
          this.activeMessages.set([]);
          this.activeOutbox.set([]);
        }
        await this.idb.deleteThreadData(dissolvedId);
        this.syncDocumentBadge();
        break;
      }

      case 'read_updated': {
        if (frame.threadId == null) return;
        this.patchThreadSummary(frame.threadId, (th) => ({
          ...th,
          readMessageIndex: frame.readMessageIndex ?? th.readMessageIndex,
          totalMessageCount: frame.totalCount ?? th.totalMessageCount,
          unreadCount: frame.unreadCount ?? 0
        }));
        this.syncDocumentBadge();
        break;
      }

      case 'error': {
        if (frame.message) {
          this.showToast(frame.message);
        }
        if (frame.threadId != null) {
          if (this.awaitingCatchUpThreadId === frame.threadId) {
            this.awaitingCatchUpThreadId = null;
          }
          for (const item of this.allOutbox.values()) {
            if (item.threadId === frame.threadId && item.status === 'sending') {
              const failed: OutboxCommit = {
                ...item,
                status: 'failed',
                errorMessage: frame.message || t('store.sendFailed', 'Send failed')
              };
              this.allOutbox.set(item.id, failed);
              await this.idb.putOutboxItem(failed);
            }
          }
          if (this.activeThreadId() === frame.threadId) {
            this.syncActiveOutboxSignal(frame.threadId);
          }
        }
        break;
      }

      default:
        break;
    }
  }

  private async ingestConfirmedMessages(
    threadId: number,
    commits: ChatMessageCommit[],
    totalCount: number,
    replaceActiveWindow = false
  ): Promise<void> {
    await this.idb.putMessagesBatch(commits);

    const confirmedOutboxIds: string[] = [];
    for (const c of commits) {
      if (this.allOutbox.has(c.id)) {
        this.allOutbox.delete(c.id);
        this.persistedOutboxIds.delete(c.id);
        confirmedOutboxIds.push(c.id);
      }
    }
    if (confirmedOutboxIds.length > 0) {
      await this.idb.deleteOutboxItems(confirmedOutboxIds);
    }

    if (this.activeThreadId() === threadId) {
      const existing = this.activeMessages();
      const hasDiscontinuousJump =
        existing.length > 0 &&
        commits.length > 0 &&
        commits[0].offset > existing[existing.length - 1].offset + 1;
      let merged = replaceActiveWindow || hasDiscontinuousJump
        ? [...commits].sort((x, y) => x.offset - y.offset)
        : this.mergeSortedCommits(existing, commits);
      const lastExistingOffset = existing.length > 0 ? existing[existing.length - 1].offset : -1;
      if (
        !replaceActiveWindow &&
        !hasDiscontinuousJump &&
        merged.length > KahlaStoreService.MAX_LIVE_MESSAGES_WINDOW &&
        commits[0].offset >= lastExistingOffset
      ) {
        merged = merged.slice(-KahlaStoreService.MAX_LIVE_MESSAGES_WINDOW);
        this.hasMoreHistory.set(true);
      }
      if (merged.length > 0 && merged[0].offset > 0) {
        this.hasMoreHistory.set(true);
      }
      this.activeMessages.set(merged);
      this.syncActiveOutboxSignal(threadId);
      void this.mediaCache.signMediaInCommits(threadId, commits);
    }

    if (totalCount > KahlaStoreService.MAX_IDB_MESSAGES_PER_THREAD + 500) {
      const keepFrom = totalCount - KahlaStoreService.MAX_IDB_MESSAGES_PER_THREAD;
      const isNotActive = this.activeThreadId() !== threadId;
      const earliestActive = this.activeMessages()[0]?.offset ?? keepFrom;
      if (isNotActive || earliestActive >= keepFrom) {
        void this.idb.pruneOldMessages(threadId, keepFrom);
      }
    }

    const last = commits[commits.length - 1];
    const isViewing = this.activeThreadId() === threadId;
    this.patchThreadSummary(threadId, (th) => ({
      ...th,
      totalMessageCount: Math.max(th.totalMessageCount, totalCount),
      readMessageIndex: isViewing ? Math.max(th.readMessageIndex, totalCount) : th.readMessageIndex,
      unreadCount: isViewing ? 0 : Math.max(0, Math.max(th.totalMessageCount, totalCount) - th.readMessageIndex),
      lastMessagePreview: last.preview,
      lastMessageTime: last.sendTime,
      lastMessageSenderId: last.senderId
    }));
  }

  private syncActiveOutboxSignal(threadId: number): void {
    const items = Array.from(this.allOutbox.values())
      .filter((i) => i.threadId === threadId)
      .sort((a, b) => a.createdAt.localeCompare(b.createdAt));
    this.activeOutbox.set(items);
  }

  private mergeSortedCommits(a: ChatMessageCommit[], b: ChatMessageCommit[]): ChatMessageCommit[] {
    const map = new Map<number, ChatMessageCommit>();
    for (const m of a) map.set(m.offset, m);
    for (const m of b) map.set(m.offset, m);
    return Array.from(map.values()).sort((x, y) => x.offset - y.offset);
  }

  private updateThreadSummaryPreview(
    threadId: number,
    preview: string,
    time: string,
    senderId: string | null,
    unreadDelta: number
  ): void {
    this.patchThreadSummary(threadId, (th) => ({
      ...th,
      lastMessagePreview: preview,
      lastMessageTime: time,
      lastMessageSenderId: senderId ?? th.lastMessageSenderId,
      unreadCount: Math.max(0, th.unreadCount + unreadDelta)
    }));
  }

  private patchThreadSummary(threadId: number, updater: (t: ThreadSummary) => ThreadSummary): void {
    const current = this.threads();
    const idx = current.findIndex((th) => th.id === threadId);
    if (idx < 0) return;
    const next = [...current];
    const updated = updater(next[idx]);
    next[idx] = updated;
    const needsReorder =
      (idx > 0 && this.compareThreads(next[idx - 1], updated) > 0) ||
      (idx < next.length - 1 && this.compareThreads(updated, next[idx + 1]) > 0);
    this.threads.set(needsReorder ? this.sortThreads(next) : next);
    this.scheduleThreadPersist(updated);
  }

  private scheduleThreadPersist(thread: ThreadSummary): void {
    this.pendingThreadWrites.set(thread.id, thread);
    if (this.threadWriteTimer !== null) return;
    this.threadWriteTimer = setTimeout(() => {
      void this.flushPendingThreadWrites();
    }, KahlaStoreService.THREAD_PERSIST_DEBOUNCE_MS);
  }

  private async flushPendingThreadWrites(): Promise<void> {
    if (this.threadWriteTimer !== null) {
      clearTimeout(this.threadWriteTimer);
      this.threadWriteTimer = null;
    }
    if (this.pendingThreadWrites.size === 0) return;
    const batch = Array.from(this.pendingThreadWrites.values());
    this.pendingThreadWrites.clear();
    await this.idb.putThreadsBatch(batch);
  }

  private clearPendingThreadWrites(): void {
    if (this.threadWriteTimer !== null) {
      clearTimeout(this.threadWriteTimer);
      this.threadWriteTimer = null;
    }
    this.pendingThreadWrites.clear();
  }

  async acceptLegalTerms(): Promise<boolean> {
    const me = this.session();
    const version = me?.requiredLegalTermsVersion;
    if (!me || !version) {
      return true;
    }
    try {
      const res = await this.api.acceptLegalTerms(version);
      if (res.code !== 0 && res.code !== 2) {
        return false;
      }
      const updated: SessionMe = { ...me, acceptedLegalTermsVersion: version };
      this.session.set(updated);
      await this.idb.setMeta('session_me', updated);
      return true;
    } catch {
      return false;
    }
  }

  private compareThreads(a: ThreadSummary, b: ThreadSummary): number {
    if (a.pinned !== b.pinned) return a.pinned ? -1 : 1;
    const ta = a.lastMessageTime || a.createTime;
    const tb = b.lastMessageTime || b.createTime;
    return tb.localeCompare(ta);
  }

  private sortThreads(list: ThreadSummary[]): ThreadSummary[] {
    return [...list].sort((a, b) => this.compareThreads(a, b));
  }
}
