import { Component, OnDestroy, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { t } from '../core/i18n/i18n';
import { UserPublicView } from '../core/models/api.models';
import { KahlaApiService } from '../core/services/kahla-api.service';
import { KahlaStoreService } from '../core/services/kahla-store.service';
import { buildGroupInviteEnvelope, buildInviteUrl, copyTextToClipboard } from '../core/utils/invite-utils';

interface InviteRowState {
  status: 'sending' | 'sent' | 'link-only';
  inviteUrl?: string;
  copied?: boolean;
}

@Component({
  selector: 'kahla-invite-people-modal',
  standalone: true,
  imports: [FormsModule],
  templateUrl: './invite-people-modal.component.html',
  styleUrl: './invite-people-modal.component.css'
})
export class InvitePeopleModalComponent implements OnInit, OnDestroy {
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly threadId = input.required<number>();
  readonly threadName = input.required<string>();
  readonly existingMemberIds = input<ReadonlySet<string>>(new Set());
  readonly closed = output<void>();

  readonly searchQuery = signal('');
  readonly searching = signal(false);
  readonly remoteResults = signal<UserPublicView[]>([]);
  readonly resultsMap = signal<ReadonlyMap<string, InviteRowState>>(new Map());

  private debounceTimer: ReturnType<typeof setTimeout> | null = null;
  private copiedTimers = new Map<string, ReturnType<typeof setTimeout>>();
  private searchSeq = 0;

  readonly filteredContacts = computed(() => {
    const q = this.searchQuery().trim().toLowerCase();
    const me = this.store.session()?.id;
    const contacts = this.store.contacts().map((c) => c.user).filter((u) => u.id !== me);
    if (!q) return contacts;
    return contacts.filter(
      (u) =>
        u.displayName.toLowerCase().includes(q) ||
        u.userName.toLowerCase().includes(q)
    );
  });

  readonly remoteUsers = computed(() => {
    const me = this.store.session()?.id;
    const contactIdSet = new Set(this.filteredContacts().map((c) => c.id));
    return this.remoteResults().filter((u) => u.id !== me && !contactIdSet.has(u.id));
  });

  ngOnInit(): void {
    if (this.store.contacts().length === 0) {
      void this.store.refreshContactsAndBlocks();
    }
  }

  ngOnDestroy(): void {
    if (this.debounceTimer) {
      clearTimeout(this.debounceTimer);
      this.debounceTimer = null;
    }
    for (const t of this.copiedTimers.values()) {
      clearTimeout(t);
    }
    this.copiedTimers.clear();
  }

  onQueryChange(value: string): void {
    this.searchQuery.set(value);
    if (this.debounceTimer) {
      clearTimeout(this.debounceTimer);
      this.debounceTimer = null;
    }
    const trimmed = value.trim();
    if (!trimmed) {
      this.remoteResults.set([]);
      this.searching.set(false);
      return;
    }
    this.debounceTimer = setTimeout(() => {
      void this.executeSearch(trimmed);
    }, 300);
  }

  private async executeSearch(query: string): Promise<void> {
    const seq = ++this.searchSeq;
    this.searching.set(true);
    try {
      const res = await this.api.search(query);
      if (seq !== this.searchSeq) return;
      this.remoteResults.set(res.users ?? []);
    } catch {
      if (seq !== this.searchSeq) return;
      this.remoteResults.set([]);
    } finally {
      if (seq === this.searchSeq) {
        this.searching.set(false);
      }
    }
  }

  getRowState(userId: string): InviteRowState | undefined {
    return this.resultsMap().get(userId);
  }

  private setRowState(userId: string, state: InviteRowState | undefined): void {
    const next = new Map(this.resultsMap());
    if (state) {
      next.set(userId, state);
    } else {
      next.delete(userId);
    }
    this.resultsMap.set(next);
  }

  async inviteUser(user: UserPublicView): Promise<void> {
    this.setRowState(user.id, { status: 'sending' });
    let inviteUrl: string;
    let inv;
    try {
      inv = await this.api.createSoftInvite(this.threadId(), user.id);
      inviteUrl = buildInviteUrl(inv.token);
    } catch {
      this.setRowState(user.id, undefined);
      this.store.showToast(t('toast.inviteFailed', 'Unable to invite {0} right now.', user.displayName));
      return;
    }

    if (inv.canSendDirectMessage === false) {
      this.setRowState(user.id, { status: 'link-only', inviteUrl });
      return;
    }

    try {
      const dm = await this.api.createOrGetDirect(user.id);
      const envelope = buildGroupInviteEnvelope(inv, this.store.session()?.displayName);
      await this.store.sendMessage(dm.id, envelope);
      void this.store.refreshThreads();
      this.setRowState(user.id, { status: 'sent', inviteUrl });
      this.store.showToast(t('toast.inviteSent', 'Invitation sent to {0}.', user.displayName));
    } catch {
      this.setRowState(user.id, { status: 'link-only', inviteUrl });
    }
  }

  async copyLink(userId: string, inviteUrl: string): Promise<void> {
    const ok = await copyTextToClipboard(inviteUrl);
    if (!ok) {
      this.store.showToast(t('toast.copyInviteLinkFailed', 'Unable to copy invite link.'));
      return;
    }
    const existing = this.resultsMap().get(userId);
    if (existing) {
      this.setRowState(userId, { ...existing, copied: true });
      const prevTimer = this.copiedTimers.get(userId);
      if (prevTimer) clearTimeout(prevTimer);
      this.copiedTimers.set(
        userId,
        setTimeout(() => {
          const cur = this.resultsMap().get(userId);
          if (cur) {
            this.setRowState(userId, { ...cur, copied: false });
          }
          this.copiedTimers.delete(userId);
        }, 2000)
      );
    }
    this.store.showToast(t('toast.inviteLinkCopied', 'Invite link copied.'));
  }
}
