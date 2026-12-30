import { Injectable } from '@angular/core';
import { ChatMessageCommit, OutboxCommit, ThreadSummary } from '../models/api.models';
import { decodeMessageEnvelope } from '../protocol/message-protocol';

const LEGACY_DB_NAME = 'kahla-offline-v1';
const DB_PREFIX = 'kahla-offline-v2-';
const DB_VERSION = 1;

const STORE_THREADS = 'threads';
const STORE_MESSAGES = 'messages';
const STORE_OUTBOX = 'outbox';
const STORE_META = 'meta';

function buildScopedDbName(userId: string | null): string | null {
  const trimmed = userId?.trim();
  if (!trimmed) {
    return null;
  }
  const safe = trimmed.replace(/[^a-zA-Z0-9_-]/g, '_').slice(0, 80);
  return safe ? `${DB_PREFIX}${safe}` : null;
}

/**
 * Native browser IndexedDB persistence mirroring ArrayDb's [threadId, offset] layout
 * plus a persistent offline outbox queue, strictly isolated per authenticated user ID so
 * shared browsers never leak cached conversations or flush another user's outbox.
 */
@Injectable({ providedIn: 'root' })
export class KahlaIndexedDbService {
  private activeDbName: string | null = null;
  private dbPromise: Promise<IDBDatabase | null> | null = null;
  private readonly memThreads = new Map<number, ThreadSummary>();
  private readonly memMessages = new Map<number, Map<number, ChatMessageCommit>>();
  private readonly memOutbox = new Map<string, OutboxCommit>();
  private readonly memMeta = new Map<string, unknown>();

  async configureUserScope(userId: string | null): Promise<void> {
    const targetName = buildScopedDbName(userId);
    if (targetName === this.activeDbName) {
      return;
    }

    await this.closeCurrentConnection();
    this.memThreads.clear();
    this.memMessages.clear();
    this.memOutbox.clear();
    this.memMeta.clear();
    this.activeDbName = targetName;
  }

  private async closeCurrentConnection(): Promise<void> {
    const pending = this.dbPromise;
    this.dbPromise = null;
    if (!pending) {
      return;
    }
    try {
      const db = await pending;
      db?.close();
    } catch {
      // Ignore close errors.
    }
  }

  async deleteCurrentDatabase(): Promise<void> {
    const dbName = this.activeDbName;
    await this.closeCurrentConnection();
    this.memThreads.clear();
    this.memMessages.clear();
    this.memOutbox.clear();
    this.memMeta.clear();

    if (typeof indexedDB === 'undefined') {
      return;
    }

    const targets = new Set<string>([LEGACY_DB_NAME]);
    if (dbName) {
      targets.add(dbName);
    }

    await Promise.all(
      Array.from(targets).map(
        (name) =>
          new Promise<void>((resolve) => {
            try {
              const req = indexedDB.deleteDatabase(name);
              req.onsuccess = () => resolve();
              req.onerror = () => resolve();
              req.onblocked = () => resolve();
            } catch {
              resolve();
            }
          })
      )
    );
  }

  private open(): Promise<IDBDatabase | null> {
    if (this.dbPromise) {
      return this.dbPromise;
    }

    if (typeof indexedDB === 'undefined' || !this.activeDbName) {
      return Promise.resolve(null);
    }

    const dbNameToOpen = this.activeDbName;
    this.dbPromise = new Promise<IDBDatabase | null>((resolve) => {
      try {
        const request = indexedDB.open(dbNameToOpen, DB_VERSION);
        request.onupgradeneeded = () => {
          const db = request.result;
          if (!db.objectStoreNames.contains(STORE_THREADS)) {
            db.createObjectStore(STORE_THREADS, { keyPath: 'id' });
          }
          if (!db.objectStoreNames.contains(STORE_MESSAGES)) {
            db.createObjectStore(STORE_MESSAGES, { keyPath: ['threadId', 'offset'] });
          }
          if (!db.objectStoreNames.contains(STORE_OUTBOX)) {
            const outboxStore = db.createObjectStore(STORE_OUTBOX, { keyPath: 'id' });
            outboxStore.createIndex('by_thread', 'threadId', { unique: false });
          }
          if (!db.objectStoreNames.contains(STORE_META)) {
            db.createObjectStore(STORE_META, { keyPath: 'key' });
          }
        };
        request.onsuccess = () => resolve(request.result);
        request.onerror = () => resolve(null);
      } catch {
        resolve(null);
      }
    });

    return this.dbPromise;
  }

  async getMeta<T>(key: string): Promise<T | null> {
    const db = await this.open();
    if (!db) {
      return (this.memMeta.get(key) as T) ?? null;
    }
    return new Promise((resolve) => {
      const tx = db.transaction(STORE_META, 'readonly');
      const req = tx.objectStore(STORE_META).get(key);
      req.onsuccess = () => resolve((req.result?.value as T) ?? null);
      req.onerror = () => resolve(null);
    });
  }

  async setMeta<T>(key: string, value: T): Promise<void> {
    const db = await this.open();
    if (!db) {
      this.memMeta.set(key, value);
      return;
    }
    await new Promise<void>((resolve) => {
      const tx = db.transaction(STORE_META, 'readwrite');
      tx.objectStore(STORE_META).put({ key, value });
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    });
  }

  async getThreads(): Promise<ThreadSummary[]> {
    const db = await this.open();
    if (!db) {
      return Array.from(this.memThreads.values());
    }
    return new Promise((resolve) => {
      const tx = db.transaction(STORE_THREADS, 'readonly');
      const req = tx.objectStore(STORE_THREADS).getAll();
      req.onsuccess = () => resolve((req.result as ThreadSummary[]) ?? []);
      req.onerror = () => resolve([]);
    });
  }

  async replaceThreads(threads: ThreadSummary[]): Promise<void> {
    const db = await this.open();
    if (!db) {
      this.memThreads.clear();
      for (const t of threads) {
        this.memThreads.set(t.id, t);
      }
      return;
    }
    await new Promise<void>((resolve) => {
      const tx = db.transaction(STORE_THREADS, 'readwrite');
      const store = tx.objectStore(STORE_THREADS);
      store.clear();
      for (const t of threads) {
        store.put(t);
      }
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    });
  }

  async putThread(thread: ThreadSummary): Promise<void> {
    await this.putThreadsBatch([thread]);
  }

  async putThreadsBatch(threads: ThreadSummary[]): Promise<void> {
    if (threads.length === 0) return;

    const db = await this.open();
    if (!db) {
      for (const thread of threads) {
        this.memThreads.set(thread.id, thread);
      }
      return;
    }
    await new Promise<void>((resolve) => {
      const tx = db.transaction(STORE_THREADS, 'readwrite');
      const store = tx.objectStore(STORE_THREADS);
      for (const thread of threads) {
        store.put(thread);
      }
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    });
  }

  async deleteThreadData(threadId: number): Promise<void> {
    const db = await this.open();
    if (!db) {
      this.memThreads.delete(threadId);
      this.memMessages.delete(threadId);
      for (const [id, item] of this.memOutbox.entries()) {
        if (item.threadId === threadId) {
          this.memOutbox.delete(id);
        }
      }
      return;
    }
    await new Promise<void>((resolve) => {
      const tx = db.transaction([STORE_THREADS, STORE_MESSAGES, STORE_OUTBOX], 'readwrite');
      tx.objectStore(STORE_THREADS).delete(threadId);
      tx.objectStore(STORE_MESSAGES).delete(IDBKeyRange.bound([threadId, 0], [threadId, Number.MAX_SAFE_INTEGER]));

      const outboxIdx = tx.objectStore(STORE_OUTBOX).index('by_thread');
      const cursorReq = outboxIdx.openKeyCursor(IDBKeyRange.only(threadId));
      cursorReq.onsuccess = () => {
        const cursor = cursorReq.result;
        if (cursor) {
          tx.objectStore(STORE_OUTBOX).delete(cursor.primaryKey);
          cursor.continue();
        }
      };

      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    });
  }

  async putMessagesBatch(commits: ChatMessageCommit[]): Promise<void> {
    if (commits.length === 0) return;

    const db = await this.open();
    if (!db) {
      for (const c of commits) {
        let bucket = this.memMessages.get(c.threadId);
        if (!bucket) {
          bucket = new Map();
          this.memMessages.set(c.threadId, bucket);
        }
        bucket.set(c.offset, c);
      }
      return;
    }

    await new Promise<void>((resolve) => {
      const tx = db.transaction(STORE_MESSAGES, 'readwrite');
      const store = tx.objectStore(STORE_MESSAGES);
      for (const c of commits) {
        store.put(c);
      }
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    });
  }

  async getThreadTail(threadId: number, limit = 80): Promise<ChatMessageCommit[]> {
    const db = await this.open();
    if (!db) {
      const bucket = this.memMessages.get(threadId);
      if (!bucket) return [];
      return Array.from(bucket.values())
        .sort((a, b) => a.offset - b.offset)
        .slice(-limit);
    }

    return new Promise((resolve) => {
      const results: ChatMessageCommit[] = [];
      const tx = db.transaction(STORE_MESSAGES, 'readonly');
      const range = IDBKeyRange.bound([threadId, 0], [threadId, Number.MAX_SAFE_INTEGER]);
      const req = tx.objectStore(STORE_MESSAGES).openCursor(range, 'prev');
      req.onsuccess = () => {
        const cursor = req.result;
        if (cursor && results.length < limit) {
          results.push(cursor.value as ChatMessageCommit);
          cursor.continue();
        } else {
          results.reverse();
          resolve(results);
        }
      };
      req.onerror = () => resolve([]);
    });
  }

  async getThreadRange(threadId: number, startOffset: number, endOffsetInclusive: number): Promise<ChatMessageCommit[]> {
    if (endOffsetInclusive < startOffset) return [];
    const db = await this.open();
    if (!db) {
      const bucket = this.memMessages.get(threadId);
      if (!bucket) return [];
      return Array.from(bucket.values())
        .filter((m) => m.offset >= startOffset && m.offset <= endOffsetInclusive)
        .sort((a, b) => a.offset - b.offset);
    }

    return new Promise((resolve) => {
      const tx = db.transaction(STORE_MESSAGES, 'readonly');
      const range = IDBKeyRange.bound([threadId, startOffset], [threadId, endOffsetInclusive]);
      const req = tx.objectStore(STORE_MESSAGES).getAll(range);
      req.onsuccess = () => resolve((req.result as ChatMessageCommit[]) ?? []);
      req.onerror = () => resolve([]);
    });
  }

  async searchThreadMessages(
    threadId: number,
    query: string,
    limit = 50,
    maxScanned = 2000
  ): Promise<ChatMessageCommit[]> {
    const q = query.trim().toLowerCase();
    if (!q) return [];

    const matches = (commit: ChatMessageCommit): boolean => {
      if (commit.preview?.toLowerCase().includes(q)) return true;
      if (commit.senderDisplayName?.toLowerCase().includes(q)) return true;
      if (!commit.content) return false;
      // Fast raw substring pre-filter skips JSON parsing for almost all non-matching commits.
      if (!commit.content.toLowerCase().includes(q)) return false;
      const env = decodeMessageEnvelope(commit.content, commit.preview);
      for (const seg of env.segments) {
        if (seg.type === 'text' && seg.content.toLowerCase().includes(q)) {
          return true;
        }
        if (
          seg.type === 'image' ||
          seg.type === 'voice' ||
          seg.type === 'video' ||
          seg.type === 'file'
        ) {
          if (
            seg.content?.fileName?.toLowerCase().includes(q) ||
            seg.content?.alt?.toLowerCase().includes(q)
          ) {
            return true;
          }
        }
        if (seg.type === 'contact-card' || seg.type === 'thread-invitation') {
          if (seg.content?.name?.toLowerCase().includes(q)) {
            return true;
          }
        }
      }
      return false;
    };

    const db = await this.open();
    if (!db) {
      const bucket = this.memMessages.get(threadId);
      if (!bucket) return [];
      const hits: ChatMessageCommit[] = [];
      let scanned = 0;
      const sorted = Array.from(bucket.values()).sort((a, b) => b.offset - a.offset);
      for (const m of sorted) {
        if (scanned++ >= maxScanned) break;
        if (matches(m)) {
          hits.push(m);
          if (hits.length >= limit) break;
        }
      }
      return hits;
    }

    return new Promise((resolve) => {
      const results: ChatMessageCommit[] = [];
      let scanned = 0;
      const tx = db.transaction(STORE_MESSAGES, 'readonly');
      const range = IDBKeyRange.bound([threadId, 0], [threadId, Number.MAX_SAFE_INTEGER]);
      const req = tx.objectStore(STORE_MESSAGES).openCursor(range, 'prev');
      req.onsuccess = () => {
        const cursor = req.result;
        if (cursor && results.length < limit && scanned < maxScanned) {
          scanned++;
          const item = cursor.value as ChatMessageCommit;
          if (matches(item)) {
            results.push(item);
          }
          cursor.continue();
        } else {
          resolve(results);
        }
      };
      req.onerror = () => resolve([]);
    });
  }

  async pruneOldMessages(threadId: number, keepFromOffsetInclusive: number): Promise<void> {
    if (keepFromOffsetInclusive <= 0) return;
    const db = await this.open();
    if (!db) {
      const bucket = this.memMessages.get(threadId);
      if (!bucket) return;
      for (const offset of bucket.keys()) {
        if (offset < keepFromOffsetInclusive) {
          bucket.delete(offset);
        }
      }
      return;
    }

    await new Promise<void>((resolve) => {
      const tx = db.transaction(STORE_MESSAGES, 'readwrite');
      tx.objectStore(STORE_MESSAGES).delete(IDBKeyRange.bound([threadId, 0], [threadId, keepFromOffsetInclusive - 1]));
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    });
  }

  /**
   * Returns the next offset to pull (highest cached offset + 1), or 0 if no messages are cached.
   */
  async getPulledOffset(threadId: number): Promise<number> {
    const db = await this.open();
    if (!db) {
      const bucket = this.memMessages.get(threadId);
      if (!bucket || bucket.size === 0) return 0;
      let max = -1;
      for (const offset of bucket.keys()) {
        if (offset > max) max = offset;
      }
      return max + 1;
    }

    return new Promise((resolve) => {
      const tx = db.transaction(STORE_MESSAGES, 'readonly');
      const range = IDBKeyRange.bound([threadId, 0], [threadId, Number.MAX_SAFE_INTEGER]);
      const req = tx.objectStore(STORE_MESSAGES).openKeyCursor(range, 'prev');
      req.onsuccess = () => {
        const cursor = req.result;
        if (!cursor) {
          resolve(0);
          return;
        }
        const key = cursor.key as [number, number];
        resolve(key[1] + 1);
      };
      req.onerror = () => resolve(0);
    });
  }

  async putOutboxItem(item: OutboxCommit): Promise<void> {
    const db = await this.open();
    if (!db) {
      this.memOutbox.set(item.id, item);
      return;
    }
    await new Promise<void>((resolve) => {
      const tx = db.transaction(STORE_OUTBOX, 'readwrite');
      tx.objectStore(STORE_OUTBOX).put(item);
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    });
  }

  async deleteOutboxItems(ids: string[]): Promise<void> {
    if (ids.length === 0) return;
    const db = await this.open();
    if (!db) {
      for (const id of ids) {
        this.memOutbox.delete(id);
      }
      return;
    }
    await new Promise<void>((resolve) => {
      const tx = db.transaction(STORE_OUTBOX, 'readwrite');
      const store = tx.objectStore(STORE_OUTBOX);
      for (const id of ids) {
        store.delete(id);
      }
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    });
  }

  async getAllOutbox(): Promise<OutboxCommit[]> {
    const db = await this.open();
    if (!db) {
      return Array.from(this.memOutbox.values()).sort((a, b) => a.createdAt.localeCompare(b.createdAt));
    }
    return new Promise((resolve) => {
      const tx = db.transaction(STORE_OUTBOX, 'readonly');
      const req = tx.objectStore(STORE_OUTBOX).getAll();
      req.onsuccess = () => {
        const list = ((req.result as OutboxCommit[]) ?? []).sort((a, b) => a.createdAt.localeCompare(b.createdAt));
        resolve(list);
      };
      req.onerror = () => resolve([]);
    });
  }

  async clearAll(): Promise<void> {
    this.memThreads.clear();
    this.memMessages.clear();
    this.memOutbox.clear();
    this.memMeta.clear();
    const db = await this.open();
    if (!db) return;
    await new Promise<void>((resolve) => {
      const tx = db.transaction([STORE_THREADS, STORE_MESSAGES, STORE_OUTBOX, STORE_META], 'readwrite');
      tx.objectStore(STORE_THREADS).clear();
      tx.objectStore(STORE_MESSAGES).clear();
      tx.objectStore(STORE_OUTBOX).clear();
      tx.objectStore(STORE_META).clear();
      tx.oncomplete = () => resolve();
      tx.onerror = () => resolve();
    });
  }
}
