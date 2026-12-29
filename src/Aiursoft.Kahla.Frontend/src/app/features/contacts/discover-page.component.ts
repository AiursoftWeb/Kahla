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
  template: `
    <div id="view-discover" class="page-wrap">
      <header class="kahla-topbar kahla-topbar-float">
        <button
          type="button"
          id="btn-discover-back"
          class="kahla-topbar-btn"
          [title]="t('common.backToContacts', 'Back to Contacts')"
          [attr.aria-label]="t('common.backToContacts', 'Back to Contacts')"
          (click)="closePage()"
        >
          <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
          <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
        </button>
        <span class="kahla-topbar-title">{{ t('common.addNew', 'Add New') }}</span>
        <span style="width: 34px;" aria-hidden="true"></span>
      </header>

      <div class="page-scroll">
        <div class="subtab-bar" role="tablist" [attr.aria-label]="t('discover.sectionsAria', 'Discover sections')">
          <button
            type="button"
            id="discover-tab-users"
            role="tab"
            class="subtab-btn"
            [class.active]="activeTab() === 'users'"
            [attr.aria-selected]="activeTab() === 'users'"
            (click)="activeTab.set('users')"
          >
            <span>{{ t('discover.tabUsers', 'Users') }}</span>
            @if (searchedOnce()) {
              <span class="subtab-count">{{ searchUsers().length }}</span>
            }
          </button>
          <button
            type="button"
            id="discover-tab-groups"
            role="tab"
            class="subtab-btn"
            [class.active]="activeTab() === 'groups'"
            [attr.aria-selected]="activeTab() === 'groups'"
            (click)="activeTab.set('groups')"
          >
            <span>{{ t('discover.tabGroups', 'Public Groups') }}</span>
            @if (searchedOnce()) {
              <span class="subtab-count">{{ searchThreads().length }}</span>
            }
          </button>
          <button
            type="button"
            id="discover-tab-invite"
            role="tab"
            class="subtab-btn"
            [class.active]="activeTab() === 'invite'"
            [attr.aria-selected]="activeTab() === 'invite'"
            (click)="activeTab.set('invite')"
          >
            <span>{{ t('discover.tabInvite', 'Join by Invite') }}</span>
          </button>
        </div>

        @if (activeTab() !== 'invite') {
          <div class="search-panel">
            <form class="search-form" (submit)="submitSearch($event)">
              <div class="search-input-wrap">
                <svg class="search-glyph" viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                <input
                  id="discover-search-input"
                  class="input search-field"
                  type="search"
                  [ngModel]="searchQuery()"
                  (ngModelChange)="onQueryChange($event)"
                  name="searchQuery"
                  [placeholder]="activeTab() === 'users' ? t('discover.searchUsersPlaceholder', 'Search people by name or username...') : t('discover.searchGroupsPlaceholder', 'Search public groups by name...')"
                  autocomplete="off"
                />
                @if (searchQuery()) {
                  <button
                    type="button"
                    class="clear-btn"
                    [attr.aria-label]="t('common.clearSearch', 'Clear search')"
                    (click)="clearSearch()"
                  >
                    &times;
                  </button>
                }
              </div>
              <button
                type="submit"
                id="btn-discover-search"
                class="btn btn-primary"
                [disabled]="searching() || !searchQuery().trim()"
              >
                {{ searching() ? t('common.searching', 'Searching...') : t('common.search', 'Search') }}
              </button>
            </form>
          </div>

          @if (activeTab() === 'users') {
            @if (!searchedOnce() && !searching()) {
              <div class="empty-state discover-empty">
                <svg viewBox="0 0 24 24" width="40" height="40" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" style="opacity: 0.42;"><path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="19" y1="8" x2="19" y2="14"/><line x1="22" y1="11" x2="16" y2="11"/></svg>
                <div style="font-weight: 500;">{{ t('discover.findPeopleTitle', 'Find people on Kahla') }}</div>
                <div class="muted" style="font-size: 13px;">{{ t('discover.findPeopleHint', 'Type a display name or username to start searching.') }}</div>
              </div>
            } @else if (searchUsers().length === 0 && !searching()) {
              <div class="empty-state discover-empty">
                <div style="font-weight: 500;">{{ t('discover.noUsersTitle', 'No matching users') }}</div>
                <div class="muted" style="font-size: 13px;">{{ t('discover.noUsersHint', 'Try a different keyword or check Public Groups.') }}</div>
              </div>
            } @else if (searchUsers().length > 0) {
              <div class="menu-group">
                @for (user of searchUsers(); track user.id) {
                  <div
                    class="menu-row result-row clickable-row"
                    [attr.data-discover-user-id]="user.id"
                    role="button"
                    tabindex="0"
                    (click)="openProfile(user.id)"
                    (keydown.enter)="openProfile(user.id)"
                  >
                    <div class="avatar-presence-wrap">
                      <img [src]="user.avatarUrl" [alt]="user.displayName" class="avatar" />
                      <span
                        class="presence-dot"
                        [class.online]="store.isUserOnline(user.id, user.isOnline)"
                        aria-hidden="true"
                      ></span>
                    </div>
                    <div class="menu-row-body">
                      <div class="result-name-line">
                        <span class="person-name truncate">{{ user.displayName }}</span>
                        @if (contactIds().has(user.id)) {
                          <span class="badge badge-muted">{{ t('common.contact', 'Contact') }}</span>
                        }
                      </div>
                      <div class="menu-row-sub truncate">&#64;{{ user.userName }}</div>
                    </div>
                    <button
                      type="button"
                      class="btn btn-sm btn-primary"
                      (click)="startDirect($event, user.id)"
                    >
                      {{ t('common.message', 'Message') }}
                    </button>
                  </div>
                }
              </div>
            }
          } @else {
            @if (!searchedOnce() && !searching()) {
              <div class="empty-state discover-empty">
                <svg viewBox="0 0 24 24" width="40" height="40" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" style="opacity: 0.42;"><path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M23 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/></svg>
                <div style="font-weight: 500;">{{ t('discover.findGroupsTitle', 'Discover public groups') }}</div>
                <div class="muted" style="font-size: 13px;">{{ t('discover.findGroupsHint', 'Search searchable group chats and join in one click.') }}</div>
              </div>
            } @else if (searchThreads().length === 0 && !searching()) {
              <div class="empty-state discover-empty">
                <div style="font-weight: 500;">{{ t('discover.noGroupsTitle', 'No matching public groups') }}</div>
                <div class="muted" style="font-size: 13px;">{{ t('discover.noGroupsHint', 'Private groups require an invite code from a member.') }}</div>
              </div>
            } @else if (searchThreads().length > 0) {
              <div class="menu-group">
                @for (group of searchThreads(); track group.id) {
                  <div class="menu-row result-row" [attr.data-discover-group-id]="group.id">
                    <img [src]="group.iconUrl" [alt]="group.name" class="avatar" />
                    <div class="menu-row-body">
                      <div class="person-name truncate">{{ group.name }}</div>
                      <div class="menu-row-sub">{{ t('common.membersCount', '{0} members', group.memberCount) }}</div>
                    </div>
                    @if (group.joined) {
                      <button type="button" class="btn btn-sm" (click)="openThread(group.id)">{{ t('common.open', 'Open') }}</button>
                    } @else if (group.allowDirectJoinWithoutInvitation) {
                      <button type="button" class="btn btn-sm btn-primary" (click)="joinGroup(group.id)">{{ t('common.join', 'Join') }}</button>
                    } @else {
                      <span class="badge badge-muted">{{ t('discover.inviteOnly', 'Invite only') }}</span>
                    }
                  </div>
                }
              </div>
            }
          }
        } @else {
          <div class="menu-section-title">{{ t('discover.joinWithInviteTitle', 'Join a Group with an Invite') }}</div>
          <div class="menu-group">
            <div class="menu-row invite-form-row">
              <form class="search-form" (submit)="inspectInvite($event)">
                <input
                  id="soft-invite-token-input"
                  class="input"
                  type="text"
                  [(ngModel)]="inviteToken"
                  name="inviteToken"
                  [placeholder]="t('discover.invitePlaceholder', 'Paste invite link or code...')"
                />
                <button
                  type="submit"
                  id="btn-inspect-invite"
                  class="btn btn-primary"
                  [disabled]="inspectingInvite() || !inviteToken.trim()"
                >
                  {{ inspectingInvite() ? t('discover.checking', 'Checking...') : t('discover.preview', 'Preview') }}
                </button>
              </form>
            </div>
          </div>

          @if (invitePreview(); as preview) {
            <article class="invite-preview-card">
              <div class="invite-preview-bar" [class.joined]="preview.alreadyJoined"></div>
              <div class="invite-preview-eyebrow">
                <span class="eyebrow-text">{{ t('invite.groupInvitation', 'Group Invitation') }}</span>
                @if (preview.alreadyJoined) {
                  <span class="preview-pill joined">{{ t('invite.joinedBadge', 'Joined') }}</span>
                } @else if (expiryLabel(preview.expireTime); as exp) {
                  <span class="preview-pill" [class.expired]="exp.expired">{{ exp.label }}</span>
                }
              </div>
              <div class="invite-preview-body">
                <img [src]="preview.threadIconUrl" [alt]="preview.threadName" class="invite-preview-avatar" />
                <div class="invite-preview-meta">
                  <div class="invite-preview-name truncate">{{ preview.threadName }}</div>
                  <div class="invite-preview-sub">
                    {{ preview.memberCount === 1 ? t('common.memberCount', '{0} member', preview.memberCount) : t('common.membersCount', '{0} members', preview.memberCount) }}
                  </div>
                  <div class="invite-preview-inviter">
                    <img [src]="preview.inviter.avatarUrl" [alt]="preview.inviter.displayName" class="mini-inviter-avatar" />
                    <span class="truncate">{{ t('invite.invitedBy', 'Invited by {0}', preview.inviter.displayName) }}</span>
                  </div>
                </div>
              </div>
              <div class="invite-preview-footer">
                <button
                  type="button"
                  id="btn-accept-invite"
                  class="btn btn-primary invite-preview-cta"
                  [disabled]="completingInvite() || (!preview.alreadyJoined && expiryLabel(preview.expireTime).expired)"
                  (click)="acceptInvite()"
                >
                  {{ preview.alreadyJoined ? t('invite.openGroup', 'Go to Group') : completingInvite() ? t('invite.joining', 'Joining...') : expiryLabel(preview.expireTime).expired ? t('invite.expired', 'Invitation Expired') : t('invite.joinGroup', 'Join Group') }}
                </button>
              </div>
            </article>
          }

          <p class="menu-hint">{{ t('discover.inviteHint', 'Paste an invite link or code shared by a group member to preview the group before joining.') }}</p>
        }
      </div>
    </div>
  `,
  styles: [`
    :host {
      display: flex;
      flex-direction: column;
      flex: 1;
      min-height: 0;
      height: 100%;
      width: 100%;
      overflow: hidden;
    }

    .page-wrap {
      position: relative;
      display: flex;
      flex-direction: column;
      flex: 1;
      min-height: 0;
      height: 100%;
      overflow: hidden;
      background: var(--bg-app);
    }

    .back-icon-mobile {
      display: none;
    }

    .subtab-bar {
      display: flex;
      background: var(--bg-surface);
      border-bottom: 1px solid var(--border-subtle);
      position: sticky;
      top: 0;
      z-index: 5;
    }

    .subtab-btn {
      flex: 1;
      height: 44px;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      gap: 6px;
      border: none;
      border-bottom: 2px solid transparent;
      background: transparent;
      color: var(--text-muted);
      font-size: 13.5px;
      font-weight: 500;
      transition: color 0.14s ease, border-color 0.14s ease, background 0.14s ease;
    }

    .subtab-btn:hover {
      background: var(--bg-surface-hover);
      color: var(--text-primary);
    }

    .subtab-btn.active {
      color: var(--primary-3);
      border-bottom-color: var(--primary-3);
      font-weight: 600;
    }

    .subtab-count {
      min-width: 18px;
      height: 18px;
      padding: 0 5px;
      border-radius: 999px;
      background: var(--accent-soft);
      color: var(--primary-3);
      font-size: 11px;
      font-weight: 700;
      line-height: 18px;
      text-align: center;
    }

    .search-panel {
      padding: 12px 16px;
      background: var(--bg-app);
    }

    .search-form {
      display: flex;
      gap: 8px;
      width: 100%;
      align-items: center;
    }

    .search-input-wrap {
      position: relative;
      flex: 1;
      min-width: 0;
      display: flex;
      align-items: center;
    }

    .search-glyph {
      position: absolute;
      inset-inline-start: 12px;
      color: var(--text-muted);
      pointer-events: none;
    }

    .search-field {
      padding-inline: 36px 30px;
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

    .discover-empty {
      padding: 64px 24px;
    }

    .result-row {
      gap: 12px;
    }

    .clickable-row {
      cursor: pointer;
    }

    .clickable-row:hover {
      background: var(--bg-surface-hover);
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

    .result-name-line {
      display: flex;
      align-items: center;
      gap: 6px;
      min-width: 0;
    }

    .person-name {
      font-weight: 600;
      font-size: 14.5px;
    }

    .invite-form-row {
      padding-top: 12px;
      padding-bottom: 12px;
    }

    .invite-preview-card {
      margin: 14px 16px 6px;
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: 14px;
      overflow: hidden;
      box-shadow: var(--shadow-sm);
    }

    .invite-preview-bar {
      height: 3px;
      background: linear-gradient(90deg, var(--primary-3), var(--primary-2));
    }

    .invite-preview-bar.joined {
      background: #22c55e;
    }

    .invite-preview-eyebrow {
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: 10px 14px 4px;
      font-size: 10.5px;
      font-weight: 700;
      letter-spacing: 0.06em;
      color: var(--primary-3);
    }

    .eyebrow-text {
      text-transform: uppercase;
    }

    .preview-pill {
      padding: 2px 8px;
      border-radius: 999px;
      background: var(--accent-soft);
      color: var(--primary-3);
      font-size: 10.5px;
      font-weight: 600;
      letter-spacing: 0;
    }

    .preview-pill.joined {
      background: rgba(34, 197, 94, 0.14);
      color: #16a34a;
    }

    :host-context([data-theme='dark']) .preview-pill.joined {
      background: rgba(34, 197, 94, 0.2);
      color: #4ade80;
    }

    .preview-pill.expired {
      background: var(--bg-surface-2);
      color: var(--text-muted);
    }

    .invite-preview-body {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 6px 14px 14px;
    }

    .invite-preview-avatar {
      width: 52px;
      height: 52px;
      border-radius: 13px;
      object-fit: cover;
      background: var(--accent-soft);
      border: 1px solid var(--border-subtle);
      flex-shrink: 0;
    }

    .invite-preview-meta {
      flex: 1;
      min-width: 0;
      display: flex;
      flex-direction: column;
      gap: 2px;
    }

    .invite-preview-name {
      font-size: 15.5px;
      font-weight: 700;
      color: var(--text-primary);
    }

    .invite-preview-sub {
      font-size: 12px;
      color: var(--text-muted);
    }

    .invite-preview-inviter {
      display: flex;
      align-items: center;
      gap: 6px;
      margin-top: 2px;
      font-size: 12px;
      color: var(--text-secondary);
      min-width: 0;
    }

    .mini-inviter-avatar {
      width: 18px;
      height: 18px;
      border-radius: 50%;
      object-fit: cover;
      flex-shrink: 0;
    }

    .invite-preview-footer {
      padding: 10px 14px;
      border-top: 1px solid var(--border-subtle);
      background: var(--bg-surface-2);
    }

    .invite-preview-cta {
      width: 100%;
      height: 38px;
      font-weight: 600;
      background: var(--primary-3);
      color: var(--text-bubble-out);
      border-color: transparent;
    }

    @media (max-width: 768px) {
      .close-icon-desktop {
        display: none;
      }

      .back-icon-mobile {
        display: inline;
      }
    }
  `]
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
