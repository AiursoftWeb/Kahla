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
  template: `
    <div class="modal-backdrop" (click)="closed.emit()">
      <div
        id="invite-people-modal"
        class="modal-card invite-modal"
        role="dialog"
        aria-modal="true"
        [attr.aria-label]="t('inviteModal.title', 'Invite to {0}', threadName())"
        (click)="$event.stopPropagation()"
      >
        <div class="invite-modal-head">
          <div class="invite-modal-title-wrap">
            <h3 class="invite-modal-title truncate">{{ t('inviteModal.title', 'Invite to {0}', threadName()) }}</h3>
            <p class="invite-modal-sub">{{ t('inviteModal.subtitle', 'Pick a contact or search by name to send an invitation.') }}</p>
          </div>
          <button
            id="btn-invite-modal-close"
            type="button"
            class="btn btn-sm btn-ghost close-btn"
            [attr.aria-label]="t('inviteModal.close', 'Close invite dialog')"
            (click)="closed.emit()"
          >
            &times;
          </button>
        </div>

        <div class="search-wrap">
          <svg class="search-icon" viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
          <input
            id="invite-people-search-input"
            class="input search-input"
            type="search"
            [ngModel]="searchQuery()"
            (ngModelChange)="onQueryChange($event)"
            [placeholder]="t('inviteModal.searchPlaceholder', 'Search contacts or find anyone...')"
            autocomplete="off"
          />
          @if (searchQuery()) {
            <button
              type="button"
              class="clear-btn"
              [attr.aria-label]="t('common.clearSearch', 'Clear search')"
              (click)="onQueryChange('')"
            >
              &times;
            </button>
          }
        </div>

        <div class="invite-list">
          @if (filteredContacts().length > 0) {
            <div class="section-label">
              {{ searchQuery().trim() ? t('inviteModal.matchingContacts', 'Matching Contacts') : t('inviteModal.yourContacts', 'Your Contacts') }}
            </div>
            @for (user of filteredContacts(); track user.id) {
              <div class="candidate-block">
                <div class="candidate-row">
                  <div class="avatar-presence-wrap">
                    <img [src]="user.avatarUrl" [alt]="user.displayName" class="avatar" />
                    <span
                      class="presence-dot"
                      [class.online]="store.isUserOnline(user.id, user.isOnline)"
                      aria-hidden="true"
                    ></span>
                  </div>
                  <div class="candidate-meta">
                    <div class="candidate-name truncate">{{ user.displayName }}</div>
                    <div class="candidate-sub truncate">&#64;{{ user.userName }}</div>
                  </div>
                  @if (existingMemberIds().has(user.id)) {
                    <span class="state-pill muted-pill">{{ t('inviteModal.inGroup', 'In group') }}</span>
                  } @else if (getRowState(user.id); as st) {
                    @if (st.status === 'sending') {
                      <button type="button" class="btn btn-sm" disabled>{{ t('invite.inviting', 'Inviting...') }}</button>
                    } @else if (st.status === 'sent') {
                      <div class="sent-actions">
                        <span class="state-pill sent-pill">{{ t('invite.invitedBadge', 'Invited') }} &#10003;</span>
                        <button
                          type="button"
                          class="btn btn-sm btn-ghost copy-mini-btn"
                          (click)="copyLink(user.id, st.inviteUrl!)"
                        >
                          {{ st.copied ? t('common.copied', 'Copied') : t('invite.copyLink', 'Copy Link') }}
                        </button>
                      </div>
                    } @else {
                      <span class="state-pill link-pill">{{ t('inviteModal.linkReady', 'Link Ready') }}</span>
                    }
                  } @else {
                    <button
                      type="button"
                      class="btn btn-sm btn-primary invite-btn"
                      [attr.data-invite-user-id]="user.id"
                      (click)="inviteUser(user)"
                    >
                      {{ t('common.invite', 'Invite') }}
                    </button>
                  }
                </div>

                @if (getRowState(user.id); as st) {
                  @if (st.status === 'link-only' && st.inviteUrl) {
                    <div class="link-fallback-box">
                      <p class="link-fallback-text">
                        {{ t('inviteModal.linkFallback', '{0} restricts direct messages from non-contacts. Share this personal link directly:', user.displayName) }}
                      </p>
                      <button
                        type="button"
                        class="btn btn-sm btn-primary copy-link-cta"
                        [attr.data-copy-invite-user-id]="user.id"
                        (click)="copyLink(user.id, st.inviteUrl)"
                      >
                        @if (st.copied) {
                          {{ t('common.copied', 'Copied') }} &#10003;
                        } @else {
                          {{ t('invite.copyInviteLink', 'Copy Invite Link') }}
                        }
                      </button>
                    </div>
                  }
                }
              </div>
            }
          }

          @if (searchQuery().trim()) {
            @if (searching()) {
              <div class="list-hint">{{ t('inviteModal.searchingEveryone', 'Searching everyone on Kahla...') }}</div>
            } @else if (remoteUsers().length > 0) {
              <div class="section-label">{{ t('inviteModal.peopleOnKahla', 'People on Kahla') }}</div>
              @for (user of remoteUsers(); track user.id) {
                <div class="candidate-block">
                  <div class="candidate-row">
                    <div class="avatar-presence-wrap">
                      <img [src]="user.avatarUrl" [alt]="user.displayName" class="avatar" />
                      <span
                        class="presence-dot"
                        [class.online]="store.isUserOnline(user.id, user.isOnline)"
                        aria-hidden="true"
                      ></span>
                    </div>
                    <div class="candidate-meta">
                      <div class="candidate-name truncate">{{ user.displayName }}</div>
                      <div class="candidate-sub truncate">&#64;{{ user.userName }}</div>
                    </div>
                    @if (existingMemberIds().has(user.id)) {
                      <span class="state-pill muted-pill">{{ t('inviteModal.inGroup', 'In group') }}</span>
                    } @else if (getRowState(user.id); as st) {
                      @if (st.status === 'sending') {
                        <button type="button" class="btn btn-sm" disabled>{{ t('invite.inviting', 'Inviting...') }}</button>
                      } @else if (st.status === 'sent') {
                        <div class="sent-actions">
                          <span class="state-pill sent-pill">{{ t('invite.invitedBadge', 'Invited') }} &#10003;</span>
                          <button
                            type="button"
                            class="btn btn-sm btn-ghost copy-mini-btn"
                            (click)="copyLink(user.id, st.inviteUrl!)"
                          >
                            {{ st.copied ? t('common.copied', 'Copied') : t('invite.copyLink', 'Copy Link') }}
                          </button>
                        </div>
                      } @else {
                        <span class="state-pill link-pill">{{ t('inviteModal.linkReady', 'Link Ready') }}</span>
                      }
                    } @else {
                      <button
                        type="button"
                        class="btn btn-sm btn-primary invite-btn"
                        [attr.data-invite-user-id]="user.id"
                        (click)="inviteUser(user)"
                      >
                        {{ t('common.invite', 'Invite') }}
                      </button>
                    }
                  </div>

                  @if (getRowState(user.id); as st) {
                    @if (st.status === 'link-only' && st.inviteUrl) {
                      <div class="link-fallback-box">
                        <p class="link-fallback-text">
                          {{ t('inviteModal.linkFallback', '{0} restricts direct messages from non-contacts. Share this personal link directly:', user.displayName) }}
                        </p>
                        <button
                          type="button"
                          class="btn btn-sm btn-primary copy-link-cta"
                          [attr.data-copy-invite-user-id]="user.id"
                          (click)="copyLink(user.id, st.inviteUrl)"
                        >
                          @if (st.copied) {
                            {{ t('common.copied', 'Copied') }} &#10003;
                          } @else {
                            {{ t('invite.copyInviteLink', 'Copy Invite Link') }}
                          }
                        </button>
                      </div>
                    }
                  }
                </div>
              }
            } @else if (filteredContacts().length === 0) {
              <div class="list-hint">{{ t('inviteModal.noMatches', 'No matching users found. Try a different name or username.') }}</div>
            }
          } @else if (filteredContacts().length === 0) {
            <div class="list-hint">
              {{ t('inviteModal.emptyHint', 'Search by display name or username to invite someone.') }}
            </div>
          }
        </div>
      </div>
    </div>
  `,
  styles: [`
    .invite-modal {
      max-width: 440px;
      max-height: min(82dvh, calc(var(--app-height, 100dvh) - 32px));
      padding: 18px 18px 16px;
      display: flex;
      flex-direction: column;
      gap: 12px;
      overflow: hidden;
    }

    .invite-modal-head {
      display: flex;
      align-items: flex-start;
      justify-content: space-between;
      gap: 10px;
      flex-shrink: 0;
    }

    .invite-modal-title-wrap {
      min-width: 0;
      flex: 1;
    }

    .invite-modal-title {
      margin: 0;
      font-size: 16.5px;
      font-weight: 700;
      color: var(--text-primary);
    }

    .invite-modal-sub {
      margin: 2px 0 0;
      font-size: 12.5px;
      color: var(--text-muted);
    }

    .close-btn {
      font-size: 20px;
      line-height: 1;
      padding: 4px 8px;
      flex-shrink: 0;
    }

    .search-wrap {
      position: relative;
      display: flex;
      align-items: center;
      flex-shrink: 0;
    }

    .search-icon {
      position: absolute;
      inset-inline-start: 12px;
      color: var(--text-muted);
      pointer-events: none;
    }

    .search-input {
      padding-inline: 36px 32px;
      height: 40px;
    }

    .clear-btn {
      position: absolute;
      inset-inline-end: 8px;
      width: 22px;
      height: 22px;
      border: none;
      border-radius: 50%;
      background: transparent;
      color: var(--text-muted);
      font-size: 17px;
      line-height: 1;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }

    .clear-btn:hover {
      background: var(--bg-surface-hover);
      color: var(--text-primary);
    }

    .invite-list {
      flex: 1;
      min-height: 140px;
      overflow-y: auto;
      overscroll-behavior-y: contain;
      display: flex;
      flex-direction: column;
      gap: 4px;
      margin: 0 -4px;
      padding: 0 4px 4px;
    }

    .section-label {
      padding: 6px 6px 4px;
      font-size: 11px;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.05em;
      color: var(--text-muted);
    }

    .candidate-block {
      display: flex;
      flex-direction: column;
      border-radius: 10px;
      transition: background 0.12s ease;
    }

    .candidate-block:hover {
      background: var(--bg-surface-hover);
    }

    .candidate-row {
      display: flex;
      align-items: center;
      gap: 10px;
      padding: 8px 8px;
      min-width: 0;
    }

    .avatar-presence-wrap {
      position: relative;
      width: 40px;
      height: 40px;
      flex-shrink: 0;
    }

    .presence-dot {
      position: absolute;
      inset-inline-end: -1px;
      bottom: -1px;
      width: 10px;
      height: 10px;
      border-radius: 50%;
      background: #94a3b8;
      border: 2px solid var(--bg-surface);
    }

    .presence-dot.online {
      background: #4ade80;
    }

    .candidate-meta {
      flex: 1;
      min-width: 0;
    }

    .candidate-name {
      font-weight: 600;
      font-size: 14px;
      color: var(--text-primary);
    }

    .candidate-sub {
      font-size: 12px;
      color: var(--text-muted);
    }

    .invite-btn {
      flex-shrink: 0;
      background: var(--primary-3);
      color: var(--text-bubble-out);
      border-color: transparent;
      font-weight: 600;
    }

    .sent-actions {
      display: flex;
      align-items: center;
      gap: 4px;
      flex-shrink: 0;
    }

    .copy-mini-btn {
      font-size: 11.5px;
      padding: 4px 6px;
    }

    .state-pill {
      display: inline-flex;
      align-items: center;
      padding: 4px 9px;
      border-radius: 999px;
      font-size: 11.5px;
      font-weight: 600;
      white-space: nowrap;
      flex-shrink: 0;
    }

    .muted-pill {
      background: var(--bg-surface-2);
      color: var(--text-muted);
      border: 1px solid var(--border-subtle);
    }

    .sent-pill {
      background: rgba(34, 197, 94, 0.14);
      color: #16a34a;
    }

    :host-context([data-theme='dark']) .sent-pill {
      background: rgba(34, 197, 94, 0.2);
      color: #4ade80;
    }

    .link-pill {
      background: var(--accent-soft);
      color: var(--primary-3);
    }

    .link-fallback-box {
      margin: 0 8px 8px 58px;
      padding: 10px 12px;
      border-radius: 10px;
      background: var(--bg-surface-2);
      border: 1px solid var(--border-subtle);
      display: flex;
      flex-direction: column;
      gap: 8px;
    }

    .link-fallback-text {
      margin: 0;
      font-size: 12px;
      line-height: 1.4;
      color: var(--text-secondary);
    }

    .copy-link-cta {
      align-self: flex-start;
      background: var(--primary-3);
      color: var(--text-bubble-out);
      border-color: transparent;
      font-weight: 600;
    }

    .list-hint {
      padding: 28px 16px;
      text-align: center;
      font-size: 13px;
      color: var(--text-muted);
    }

    @media (max-width: 768px) {
      .search-input {
        font-size: 16px;
      }

      .link-fallback-box {
        margin-inline-start: 8px;
      }
    }
  `]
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
