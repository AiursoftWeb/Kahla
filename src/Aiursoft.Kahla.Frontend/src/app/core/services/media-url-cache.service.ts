import { Injectable, inject, signal } from '@angular/core';
import { ChatMessageCommit } from '../models/api.models';
import { decodeMessageEnvelope, extractVaultPaths } from '../protocol/message-protocol';
import { KahlaApiService } from './kahla-api.service';

interface SignedUrlEntry {
  url: string;
  expiresAtMs: number;
}

/**
 * Manages short-lived signed download URLs and retention-expiry flags for private thread attachments.
 * Deduplicates concurrent signing requests and batches up to 50 paths per call.
 */
@Injectable({ providedIn: 'root' })
export class MediaUrlCacheService {
  private readonly api = inject(KahlaApiService);

  readonly signedUrls = signal<Record<string, string>>({});
  readonly expiredMediaPaths = signal<Record<string, boolean>>({});

  private readonly cache = new Map<string, SignedUrlEntry>();
  private readonly inFlight = new Set<string>();

  async ensureSignedUrls(threadId: number, logicalPaths: string[]): Promise<void> {
    const now = Date.now();
    this.pruneExpiredEntriesIfLarge(now);

    const toSign: string[] = [];
    for (const p of logicalPaths) {
      if (!p || !p.startsWith(`chat/${threadId}/`)) continue;
      const cached = this.cache.get(p);
      if (cached && cached.expiresAtMs > now + 60_000) continue;
      if (this.inFlight.has(p)) continue;
      toSign.push(p);
    }

    if (toSign.length === 0) return;
    const batch = toSign.slice(0, 50);
    for (const p of batch) this.inFlight.add(p);

    try {
      const res = await this.api.signChatDownloads(threadId, batch);
      const expiresAtMs = Date.now() + 50 * 60_000;
      const expiredCacheUntil = Date.now() + 10 * 60_000;
      const updated = { ...this.signedUrls() };
      const expiredMap = { ...this.expiredMediaPaths() };
      let expiredChanged = false;

      for (const item of res.items) {
        if (item.expired || !item.url) {
          this.cache.set(item.path, { url: '', expiresAtMs: expiredCacheUntil });
          delete updated[item.path];
          if (!expiredMap[item.path]) {
            expiredMap[item.path] = true;
            expiredChanged = true;
          }
        } else {
          this.cache.set(item.path, { url: item.url, expiresAtMs });
          updated[item.path] = item.url;
          if (item.path in expiredMap) {
            delete expiredMap[item.path];
            expiredChanged = true;
          }
        }
      }

      this.signedUrls.set(updated);
      if (expiredChanged) {
        this.expiredMediaPaths.set(expiredMap);
      }
    } catch {
      // Ignore while offline; paths will sign once reconnected.
    } finally {
      for (const p of batch) this.inFlight.delete(p);
    }
  }

  async signMediaInCommits(threadId: number, commits: ChatMessageCommit[]): Promise<void> {
    const paths: string[] = [];
    for (const c of commits) {
      const env = decodeMessageEnvelope(c.content, c.preview);
      paths.push(...extractVaultPaths(env));
    }
    if (paths.length > 0) {
      await this.ensureSignedUrls(threadId, paths);
    }
  }

  getSignedUrl(logicalPath: string): string | null {
    return this.signedUrls()[logicalPath] ?? null;
  }

  isMediaExpired(logicalPath: string): boolean {
    return Boolean(this.expiredMediaPaths()[logicalPath]);
  }

  reset(): void {
    this.cache.clear();
    this.inFlight.clear();
    this.signedUrls.set({});
    this.expiredMediaPaths.set({});
  }

  private pruneExpiredEntriesIfLarge(now: number): void {
    if (this.cache.size <= 400) return;

    let pruned = false;
    const currentUrls = { ...this.signedUrls() };
    const currentExpired = { ...this.expiredMediaPaths() };
    for (const [key, entry] of this.cache.entries()) {
      if (entry.expiresAtMs <= now) {
        this.cache.delete(key);
        if (key in currentUrls) {
          delete currentUrls[key];
          pruned = true;
        }
        if (key in currentExpired) {
          delete currentExpired[key];
          pruned = true;
        }
      }
    }

    if (pruned) {
      this.signedUrls.set(currentUrls);
      this.expiredMediaPaths.set(currentExpired);
    }
  }
}
