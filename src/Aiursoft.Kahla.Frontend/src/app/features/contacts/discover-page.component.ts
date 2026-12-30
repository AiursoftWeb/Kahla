import { Component, OnDestroy, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { t } from '../../core/i18n/i18n';
import {
  SoftInvitePreviewResponse,
  ThreadPublicView,
  UserPublicView
} from '../../core/models/api.models';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { extractInviteToken, formatInviteRemaining } from '../../core/utils/invite-utils';

type DiscoverTab = 'users' | 'groups' | 'invite';

@Component({
  selector: 'kahla-discover-page',
  standalone: true,
  imports: [FormsModule],
  templateUrl: './discover-page.component.html',
  styleUrl: './discover-page.component.css'
})
export class DiscoverPageComponent implements OnDestroy {
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);
  private readonly router = inject(Router);
  readonly t = t;

  readonly activeTab = signal<DiscoverTab>('users');
  readonly searchQuery = signal('');
  readonly searching = signal(false);
  readonly searchedOnce = signal(false);
  readonly searchUsers = signal<UserPublicView[]>([]);
  readonly searchThreads = signal<ThreadPublicView[]>([]);
  readonly inspectingInvite = signal(false);
  readonly completingInvite = signal(false);
  readonly invitePreview = signal<SoftInvitePreviewResponse | null>(null);

  inviteToken = '';

  readonly contactIds = computed(() => new Set(this.store.contacts().map((c) => c.user.id)));

  private debounceTimer: ReturnType<typeof setTimeout> | null = null;
  private searchSeq = 0;

  ngOnDestroy(): void {
    if (this.debounceTimer) {
      clearTimeout(this.debounceTimer);
      this.debounceTimer = null;
    }
  }

  closePage(): void {
    void this.router.navigate(['/contacts']);
  }

  onQueryChange(value: string): void {
    this.searchQuery.set(value);
    if (this.debounceTimer) {
      clearTimeout(this.debounceTimer);
      this.debounceTimer = null;
    }
    const trimmed = value.trim();
    if (!trimmed) {
      this.searchUsers.set([]);
      this.searchThreads.set([]);
      this.searchedOnce.set(false);
      this.searching.set(false);
      return;
    }
    this.debounceTimer = setTimeout(() => {
      void this.executeSearch(trimmed);
    }, 300);
  }

  clearSearch(): void {
    this.onQueryChange('');
  }

  async submitSearch(event: Event): Promise<void> {
    event.preventDefault();
    if (this.debounceTimer) {
      clearTimeout(this.debounceTimer);
      this.debounceTimer = null;
    }
    const trimmed = this.searchQuery().trim();
    if (!trimmed) return;
    await this.executeSearch(trimmed);
  }

  private async executeSearch(query: string): Promise<void> {
    const seq = ++this.searchSeq;
    this.searching.set(true);
    try {
      const res = await this.api.search(query);
      if (seq !== this.searchSeq) return;
      this.searchUsers.set(res.users ?? []);
      this.searchThreads.set(res.threads ?? []);
      this.searchedOnce.set(true);
    } catch {
      if (seq !== this.searchSeq) return;
      this.store.showToast(t('discover.searchFailed', 'Search failed.'));
    } finally {
      if (seq === this.searchSeq) {
        this.searching.set(false);
      }
    }
  }

  openProfile(userId: string): void {
    void this.router.navigate(['/user', userId], { state: { returnTo: '/discover' } });
  }

  async startDirect(event: Event, userId: string): Promise<void> {
    event.stopPropagation();
    try {
      const detail = await this.api.createOrGetDirect(userId);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      this.store.showToast(t('toast.directFailedRestricted', 'Unable to start direct message (user may disable direct invites or blocked you).'));
    }
  }

  async joinGroup(threadId: number): Promise<void> {
    try {
      await this.api.joinPublicThread(threadId);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', threadId]);
    } catch {
      this.store.showToast(t('discover.joinFailed', 'Unable to join group.'));
    }
  }

  async openThread(threadId: number): Promise<void> {
    await this.router.navigate(['/conversations', threadId]);
  }

  expiryLabel(iso?: string): { expired: boolean; label: string } {
    return formatInviteRemaining(iso);
  }

  async inspectInvite(event: Event): Promise<void> {
    event.preventDefault();
    const token = extractInviteToken(this.inviteToken);
    if (!token) return;

    this.inspectingInvite.set(true);
    try {
      const preview = await this.api.inspectSoftInvite(token);
      this.invitePreview.set(preview);
    } catch {
      this.invitePreview.set(null);
      this.store.showToast(t('discover.inviteInspectFailed', 'This invitation is invalid, expired, or was issued for another account.'));
    } finally {
      this.inspectingInvite.set(false);
    }
  }

  async acceptInvite(): Promise<void> {
    const token = extractInviteToken(this.inviteToken);
    if (!token) return;

    const preview = this.invitePreview();
    if (preview?.alreadyJoined) {
      await this.router.navigate(['/conversations', preview.threadId]);
      return;
    }

    this.completingInvite.set(true);
    try {
      const detail = await this.api.completeSoftInvite(token);
      this.inviteToken = '';
      this.invitePreview.set(null);
      await this.store.refreshThreads();
      this.store.showToast(t('toast.joinedGroup', 'Joined {0}.', detail.name));
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      await this.store.refreshThreads();
      if (preview && this.store.threads().some((t) => t.id === preview.threadId)) {
        await this.router.navigate(['/conversations', preview.threadId]);
        return;
      }
      this.store.showToast(t('toast.inviteInvalid', 'This invitation is no longer valid or has expired.'));
    } finally {
      this.completingInvite.set(false);
    }
  }
}
