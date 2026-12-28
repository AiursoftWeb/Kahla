import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { UserProfileResponse } from '../../core/models/api.models';
import { MessageEnvelopeV2 } from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';

@Component({
  selector: 'kahla-user-profile-page',
  standalone: true,
  imports: [FormsModule, KahlaThreadAvatarComponent],
  template: `
    <div id="view-user-profile" class="page-wrap">
      <header class="kahla-topbar kahla-topbar-float">
        <button
          type="button"
          id="btn-profile-back"
          class="kahla-topbar-btn"
          title="Back"
          aria-label="Back"
          (click)="goBack()"
        >
          <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
          <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
        </button>
        <span class="kahla-topbar-title">Profile</span>
        <span style="width: 34px;" aria-hidden="true"></span>
      </header>

      <div class="page-scroll">
        @if (loading()) {
          <div class="empty-state profile-empty">Loading profile...</div>
        } @else if (error()) {
          <div class="empty-state profile-empty">
            <div style="font-weight: 500;">{{ error() }}</div>
            <button type="button" class="btn btn-sm" (click)="goBack()">Return</button>
          </div>
        } @else if (profile(); as p) {
          <section class="profile-hero">
            <div class="hero-avatar-wrap">
              <img [src]="p.user.avatarUrl" [alt]="p.user.displayName" class="hero-avatar" />
              @if (!p.isBlockedByMe && !p.hasBlockedMe) {
                <span
                  class="hero-presence-dot"
                  [class.online]="isOnline(p)"
                  aria-hidden="true"
                ></span>
              }
            </div>
            <h2 id="profile-display-name" class="hero-name">{{ p.user.displayName }}</h2>
            <div class="hero-handle">&#64;{{ p.user.userName }}</div>
            @if (!p.isBlockedByMe && !p.hasBlockedMe) {
              <div class="hero-status" [class.online]="isOnline(p)">
                {{ isOnline(p) ? 'Online' : 'Offline' }}
              </div>
            }
            @if (p.user.bio) {
              <p class="hero-bio">{{ p.user.bio }}</p>
            }
            <div class="hero-joined">Joined {{ formatDate(p.user.creationTime) }}</div>
          </section>

          @if (p.isBlockedByMe) {
            <div class="profile-banner danger">You have blocked this user. Unblock to message or add as a contact.</div>
          } @else if (p.hasBlockedMe) {
            <div class="profile-banner muted">You cannot send direct messages to this user.</div>
          } @else if (!isSelf() && !p.directThreadId && !p.allowHardInvitation) {
            <div class="profile-banner muted">This user disabled direct invites from non-contacts.</div>
          }

          @if (!isSelf()) {
            <div class="primary-actions">
              <button
                type="button"
                id="btn-profile-message"
                class="btn btn-primary action-btn"
                [disabled]="busy() || p.isBlockedByMe || p.hasBlockedMe"
                (click)="startDirect(p)"
              >
                <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/></svg>
                <span>Message</span>
              </button>
              <button
                type="button"
                id="btn-profile-toggle-contact"
                class="btn action-btn"
                [disabled]="busy() || (!p.isKnownContact && (p.isBlockedByMe || p.hasBlockedMe))"
                (click)="toggleContact(p)"
              >
                @if (p.isKnownContact) {
                  <span>Remove Contact</span>
                } @else {
                  <span>Add Contact</span>
                }
              </button>
            </div>
          }

          <div class="menu-group">
            <button
              type="button"
              id="btn-profile-share"
              class="menu-row"
              (click)="openShareModal()"
            >
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="18" cy="5" r="3"/><circle cx="6" cy="12" r="3"/><circle cx="18" cy="19" r="3"/><line x1="8.59" y1="13.51" x2="15.42" y2="17.49"/><line x1="15.41" y1="6.51" x2="8.59" y2="10.49"/></svg>
              </span>
              <span class="menu-row-title">Share Contact</span>
              <span class="menu-row-chevron" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
              </span>
            </button>

            @if (!isSelf()) {
              <button
                type="button"
                id="btn-profile-common-groups"
                class="menu-row"
                (click)="commonGroupsOpen.set(!commonGroupsOpen())"
              >
                <span class="menu-icon" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M23 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/></svg>
                </span>
                <span class="menu-row-title">Common Groups ({{ p.commonGroups.length }})</span>
                <span class="menu-row-chevron" [class.expanded]="commonGroupsOpen()" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="6 9 12 15 18 9"/></svg>
                </span>
              </button>

              @if (commonGroupsOpen()) {
                @if (p.commonGroups.length === 0) {
                  <div class="menu-row nested-empty">
                    <span class="muted">No common groups yet.</span>
                  </div>
                } @else {
                  @for (g of p.commonGroups; track g.id) {
                    <button
                      type="button"
                      class="menu-row common-group-row"
                      [attr.data-common-group-id]="g.id"
                      (click)="openThread(g.id)"
                    >
                      <kahla-thread-avatar
                        [iconUrl]="g.iconUrl"
                        [name]="g.name"
                        [isDirectMessage]="false"
                        [hasCustomIcon]="g.hasCustomIcon"
                        [memberAvatarUrls]="g.memberAvatarUrls"
                        [size]="36"
                      />
                      <span class="menu-row-body">
                        <span class="menu-row-title truncate">{{ g.name }}</span>
                        <span class="menu-row-sub">{{ g.memberCount }} members</span>
                      </span>
                    </button>
                  }
                }
              }
            }
          </div>

          @if (!isSelf()) {
            <div class="menu-group">
              <button
                type="button"
                id="btn-profile-toggle-block"
                class="menu-row"
                [class.danger-row]="!p.isBlockedByMe"
                [disabled]="busy()"
                (click)="toggleBlock(p)"
              >
                <span class="menu-icon" [class.danger-icon]="!p.isBlockedByMe" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="4.93" y1="4.93" x2="19.07" y2="19.07"/></svg>
                </span>
                <span class="menu-row-title">{{ p.isBlockedByMe ? 'Unblock User' : 'Block User' }}</span>
              </button>

              <button
                type="button"
                id="btn-profile-report"
                class="menu-row danger-row"
                (click)="openReportModal()"
              >
                <span class="menu-icon danger-icon" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 15s1-1 4-1 5 2 8 2 4-1 4-1V3s-1 1-4 1-5-2-8-2-4 1-4 1z"/><line x1="4" y1="22" x2="4" y2="15"/></svg>
                </span>
                <span class="menu-row-title">Report User</span>
              </button>
            </div>
          }
        }
      </div>
    </div>

    @if (shareModalOpen() && profile(); as p) {
      <div class="modal-backdrop" (click)="shareModalOpen.set(false)">
        <div class="modal-card popup-menu" (click)="$event.stopPropagation()">
          <div class="modal-head">
            <h3 style="margin: 0; font-size: 16.5px;">Share {{ p.user.displayName }}</h3>
            <button type="button" class="btn btn-sm btn-ghost" (click)="shareModalOpen.set(false)">&times;</button>
          </div>
          <input
            class="input"
            type="search"
            [ngModel]="shareFilter()"
            (ngModelChange)="shareFilter.set($event)"
            placeholder="Search conversation..."
            style="margin: 10px 0;"
          />
          <div class="share-list">
            @for (t of shareThreads(); track t.id) {
              <button
                type="button"
                class="share-row"
                (click)="sendContactCard(t.id, t.name, p)"
              >
                <kahla-thread-avatar
                  [iconUrl]="t.iconUrl"
                  [name]="t.name"
                  [isDirectMessage]="t.isDirectMessage"
                  [hasCustomIcon]="!!t.hasCustomIcon"
                  [memberAvatarUrls]="t.memberAvatarUrls ?? []"
                  [size]="36"
                />
                <span class="truncate" style="flex: 1; text-align: left; font-weight: 500;">{{ t.name }}</span>
                <span class="btn btn-sm btn-primary">Send</span>
              </button>
            }
          </div>
        </div>
      </div>
    }

    @if (reportModalOpen() && profile(); as p) {
      <div class="modal-backdrop" (click)="reportModalOpen.set(false)">
        <div class="modal-card popup-menu" (click)="$event.stopPropagation()">
          <div class="modal-head">
            <h3 style="margin: 0; font-size: 16.5px;">Report {{ p.user.displayName }}</h3>
            <button type="button" class="btn btn-sm btn-ghost" (click)="reportModalOpen.set(false)">&times;</button>
          </div>
          <form (submit)="submitReport($event, p.user.id)">
            <textarea
              class="textarea"
              rows="4"
              [(ngModel)]="reportReason"
              name="reportReason"
              maxlength="500"
              required
              placeholder="Describe the issue..."
              style="margin: 12px 0;"
            ></textarea>
            <div class="modal-actions">
              <button type="button" class="btn" (click)="reportModalOpen.set(false)">Cancel</button>
              <button
                type="submit"
                class="btn btn-danger"
                [disabled]="busy() || !reportReason.trim()"
              >
                Submit Report
              </button>
            </div>
          </form>
        </div>
      </div>
    }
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

    .profile-empty {
      padding: 64px 24px;
    }

    .profile-hero {
      display: flex;
      flex-direction: column;
      align-items: center;
      text-align: center;
      padding: 28px 24px 22px;
      background: var(--bg-surface);
      border-bottom: 1px solid var(--border-subtle);
      gap: 4px;
    }

    .hero-avatar-wrap {
      position: relative;
      width: 82px;
      height: 82px;
      margin-bottom: 8px;
    }

    .hero-avatar {
      width: 82px;
      height: 82px;
      border-radius: 50%;
      object-fit: cover;
      background: var(--accent-soft);
      box-shadow: var(--shadow-sm);
      display: block;
    }

    .hero-presence-dot {
      position: absolute;
      right: 2px;
      bottom: 2px;
      width: 16px;
      height: 16px;
      border-radius: 50%;
      background: #94a3b8;
      border: 3px solid var(--bg-surface);
    }

    .hero-presence-dot.online {
      background: #4ade80;
    }

    .hero-name {
      margin: 0;
      font-size: 20px;
      font-weight: 700;
      color: var(--text-primary);
    }

    .hero-handle {
      font-size: 13.5px;
      color: var(--text-muted);
    }

    .hero-status {
      font-size: 12.5px;
      font-weight: 600;
      color: var(--text-muted);
      margin-top: 2px;
    }

    .hero-status.online {
      color: #22c55e;
    }

    .hero-bio {
      margin: 10px 0 2px;
      max-width: 440px;
      font-size: 13.5px;
      color: var(--text-secondary);
      white-space: pre-wrap;
    }

    .hero-joined {
      margin-top: 4px;
      font-size: 12px;
      color: var(--text-muted);
    }

    .profile-banner {
      margin: 12px 16px 0;
      padding: 10px 14px;
      border-radius: 10px;
      font-size: 13px;
      text-align: center;
    }

    .profile-banner.danger {
      background: var(--danger-soft);
      color: var(--danger);
    }

    .profile-banner.muted {
      background: var(--bg-surface-2);
      color: var(--text-secondary);
      border: 1px solid var(--border-subtle);
    }

    .primary-actions {
      display: flex;
      gap: 10px;
      padding: 16px 18px;
      max-width: 480px;
      width: 100%;
      margin: 0 auto;
    }

    .action-btn {
      flex: 1;
      height: 42px;
      font-weight: 600;
    }

    .menu-row-chevron.expanded {
      transform: rotate(180deg);
    }

    .nested-empty {
      padding-left: 56px;
      font-size: 13px;
    }

    .common-group-row {
      padding-left: 36px;
      gap: 12px;
    }

    .danger-row .menu-row-title {
      color: var(--danger);
    }

    .danger-icon {
      color: var(--danger);
    }

    .modal-head {
      display: flex;
      align-items: center;
      justify-content: space-between;
    }

    .modal-actions {
      display: flex;
      justify-content: flex-end;
      gap: 8px;
    }

    .share-list {
      display: flex;
      flex-direction: column;
      gap: 4px;
      max-height: 300px;
      overflow-y: auto;
    }

    .share-row {
      display: flex;
      align-items: center;
      gap: 10px;
      width: 100%;
      padding: 8px 10px;
      border: 1px solid transparent;
      border-radius: 10px;
      background: transparent;
    }

    .share-row:hover {
      background: var(--bg-surface-hover);
      border-color: var(--border-subtle);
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
export class UserProfilePageComponent implements OnInit, OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);

  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly profile = signal<UserProfileResponse | null>(null);
  readonly commonGroupsOpen = signal(false);
  readonly shareModalOpen = signal(false);
  readonly shareFilter = signal('');
  readonly reportModalOpen = signal(false);

  reportReason = '';
  private returnTo = '/contacts';
  private routeSub?: Subscription;

  readonly isSelf = computed(() => {
    const p = this.profile();
    const me = this.store.session();
    return Boolean(p && me && p.user.id === me.id);
  });

  readonly shareThreads = computed(() => {
    const q = this.shareFilter().trim().toLowerCase();
    const list = this.store.threads();
    if (!q) return list;
    return list.filter((t) => t.name.toLowerCase().includes(q));
  });

  ngOnInit(): void {
    const state = typeof history !== 'undefined' ? (history.state as { returnTo?: string } | null) : null;
    if (state?.returnTo && state.returnTo.startsWith('/')) {
      this.returnTo = state.returnTo;
    }
    this.routeSub = this.route.paramMap.subscribe((params) => {
      const userId = params.get('userId');
      if (userId) {
        void this.loadProfile(userId);
      }
    });
  }

  ngOnDestroy(): void {
    this.routeSub?.unsubscribe();
  }

  goBack(): void {
    void this.router.navigateByUrl(this.returnTo);
  }

  isOnline(p: UserProfileResponse): boolean {
    return this.store.isUserOnline(p.user.id, p.user.isOnline);
  }

  formatDate(iso: string): string {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    return d.toLocaleDateString([], { year: 'numeric', month: 'short', day: 'numeric' });
  }

  private async loadProfile(userId: string): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    this.commonGroupsOpen.set(false);
    try {
      const res = await this.api.getUserProfile(userId);
      this.profile.set(res);
    } catch {
      this.profile.set(null);
      this.error.set('User not found or unavailable.');
    } finally {
      this.loading.set(false);
    }
  }

  async startDirect(p: UserProfileResponse): Promise<void> {
    if (p.directThreadId) {
      await this.router.navigate(['/conversations', p.directThreadId]);
      return;
    }
    this.busy.set(true);
    try {
      const detail = await this.api.createOrGetDirect(p.user.id);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      this.store.showToast('Unable to start direct message (user may disable direct invites or blocked you).');
    } finally {
      this.busy.set(false);
    }
  }

  async toggleContact(p: UserProfileResponse): Promise<void> {
    this.busy.set(true);
    try {
      if (p.isKnownContact) {
        await this.api.removeContact(p.user.id);
        this.store.showToast('Contact removed.');
      } else {
        await this.api.addContact(p.user.id);
        this.store.showToast('Contact added.');
      }
      await Promise.all([this.store.refreshContactsAndBlocks(), this.reloadQuietly(p.user.id)]);
    } catch {
      this.store.showToast(p.isKnownContact ? 'Unable to remove contact.' : 'Unable to add contact.');
    } finally {
      this.busy.set(false);
    }
  }

  async toggleBlock(p: UserProfileResponse): Promise<void> {
    this.busy.set(true);
    try {
      if (p.isBlockedByMe) {
        await this.api.removeBlock(p.user.id);
        this.store.showToast('User unblocked.');
      } else {
        await this.api.addBlock(p.user.id);
        this.store.showToast('User blocked.');
      }
      await Promise.all([this.store.refreshContactsAndBlocks(), this.reloadQuietly(p.user.id)]);
    } catch {
      this.store.showToast(p.isBlockedByMe ? 'Unable to unblock user.' : 'Unable to block user.');
    } finally {
      this.busy.set(false);
    }
  }

  private async reloadQuietly(userId: string): Promise<void> {
    try {
      const res = await this.api.getUserProfile(userId);
      this.profile.set(res);
    } catch {
      // Keep current profile snapshot if refresh fails.
    }
  }

  openShareModal(): void {
    this.shareFilter.set('');
    this.shareModalOpen.set(true);
  }

  async sendContactCard(threadId: number, threadName: string, p: UserProfileResponse): Promise<void> {
    try {
      const envelope: MessageEnvelopeV2 = {
        version: 2,
        preview: `[Contact] ${p.user.displayName}`,
        segments: [
          {
            type: 'contact-card',
            content: {
              userid: p.user.id,
              name: p.user.displayName,
              avatar: p.user.avatarUrl
            }
          }
        ]
      };
      await this.store.sendMessage(threadId, envelope);
      this.shareModalOpen.set(false);
      this.store.showToast(`Shared ${p.user.displayName} to ${threadName}.`);
    } catch {
      this.store.showToast('Failed to share contact card.');
    }
  }

  openReportModal(): void {
    this.reportReason = '';
    this.reportModalOpen.set(true);
  }

  async submitReport(event: Event, userId: string): Promise<void> {
    event.preventDefault();
    const reason = this.reportReason.trim();
    if (!reason) return;
    this.busy.set(true);
    try {
      await this.api.createReport({ targetUserId: userId, reason });
      this.reportModalOpen.set(false);
      this.reportReason = '';
      this.store.showToast('Report submitted.');
    } catch {
      this.store.showToast('Unable to submit report.');
    } finally {
      this.busy.set(false);
    }
  }

  openThread(threadId: number): void {
    void this.router.navigate(['/conversations', threadId]);
  }
}
