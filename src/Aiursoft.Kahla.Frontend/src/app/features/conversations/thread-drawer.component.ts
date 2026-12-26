import { Component, OnChanges, SimpleChanges, computed, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import {
  ChatMessageCommit,
  CreateSoftInviteResponse,
  ThreadDetail,
  ThreadMember,
  UserPublicView
} from '../../core/models/api.models';
import { MessageEnvelopeV2, decodeMessageEnvelope, formatBytes } from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';

@Component({
  selector: 'kahla-thread-drawer',
  standalone: true,
  imports: [FormsModule, KahlaThreadAvatarComponent],
  template: `
    <aside class="drawer" aria-label="Conversation info">
      <div class="drawer-header">
        <button
          type="button"
          class="kahla-topbar-btn"
          title="Close conversation info"
          aria-label="Close conversation info"
          (click)="closed.emit()"
        >
          <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
        </button>
        <h3 class="drawer-title">Conversation Info</h3>
        <span style="width: 34px;" aria-hidden="true"></span>
      </div>

      <div class="drawer-tabs" role="tablist" aria-label="Conversation info sections">
        <button
          type="button"
          role="tab"
          class="drawer-tab"
          [class.active]="drawerTab() === 'info'"
          [attr.aria-selected]="drawerTab() === 'info'"
          (click)="drawerTab.set('info')"
        >
          Info
        </button>
        <button
          id="drawer-tab-media"
          type="button"
          role="tab"
          class="drawer-tab"
          [class.active]="drawerTab() === 'media'"
          [attr.aria-selected]="drawerTab() === 'media'"
          (click)="drawerTab.set('media')"
        >
          Media &amp; Files
        </button>
      </div>

      @if (drawerTab() === 'media') {
        <div class="drawer-body media-gallery-body">
          <div class="menu-section-title">Photos &amp; Videos ({{ mediaGalleryItems().length }})</div>
          @if (mediaGalleryItems().length === 0) {
            <div class="menu-group">
              <div class="menu-row"><span class="muted small">No photos or videos loaded yet.</span></div>
            </div>
          } @else {
            <div class="media-grid">
              @for (item of mediaGalleryItems(); track item.key) {
                @if (item.kind === 'image') {
                  @if (isMediaExpired(item.file)) {
                    <div class="media-thumb-placeholder">Expired</div>
                  } @else if (resolveSignedUrl(item.file); as imgUrl) {
                    <button
                      type="button"
                      class="media-thumb-btn"
                      [title]="item.fileName"
                      (click)="openMediaUrl.emit(imgUrl)"
                    >
                      <img [src]="appendWidthParam(imgUrl, 256)" [alt]="item.fileName" class="media-thumb-img" loading="lazy" />
                    </button>
                  } @else {
                    <div class="media-thumb-placeholder">Loading...</div>
                  }
                } @else {
                  @if (isMediaExpired(item.file)) {
                    <div class="media-thumb-placeholder">Expired</div>
                  } @else if (resolveSignedUrl(item.file); as videoUrl) {
                    <video [src]="videoUrl" controls preload="metadata" class="media-thumb-video"></video>
                  } @else {
                    <div class="media-thumb-placeholder">Video</div>
                  }
                }
              }
            </div>
          }

          <div class="menu-section-title">Files &amp; Voice ({{ fileGalleryItems().length }})</div>
          <div class="menu-group">
            @if (fileGalleryItems().length === 0) {
              <div class="menu-row"><span class="muted small">No files or voice messages loaded yet.</span></div>
            } @else {
              @for (item of fileGalleryItems(); track item.key) {
                <div class="menu-row">
                  <span class="menu-icon" aria-hidden="true">
                    @if (item.kind === 'voice') {
                      <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 2a3 3 0 0 0-3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3Z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="22"/></svg>
                    } @else {
                      <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/></svg>
                    }
                  </span>
                  <div class="menu-row-body">
                    <div class="menu-row-title truncate">{{ item.fileName }}</div>
                    <div class="menu-row-sub">{{ item.kind === 'voice' ? 'Voice' : formatFileSize(item.size) }}</div>
                  </div>
                  @if (isMediaExpired(item.file)) {
                    <span class="muted small">Expired</span>
                  } @else if (resolveSignedUrl(item.file); as dlUrl) {
                    <a [href]="dlUrl" target="_blank" rel="noopener noreferrer" class="btn btn-sm" [attr.download]="item.fileName">
                      Open
                    </a>
                  }
                </div>
              }
            }
          </div>

          @if (store.hasMoreHistory()) {
            <div style="padding: 4px 16px 16px;">
              <button
                type="button"
                class="btn btn-sm"
                style="width: 100%;"
                [disabled]="store.loadingHistory()"
                (click)="store.loadOlderMessages()"
              >
                {{ store.loadingHistory() ? 'Loading...' : 'Load earlier messages' }}
              </button>
            </div>
          }
        </div>
      } @else if (loading()) {
        <div class="empty-state">Loading thread details...</div>
      } @else if (detail(); as d) {
        <div class="drawer-body">
          <div class="menu-group hero-group">
            <div class="menu-row thread-hero">
              <kahla-thread-avatar
                [iconUrl]="d.iconUrl"
                [name]="d.name"
                [isDirectMessage]="d.isDirectMessage"
                [hasCustomIcon]="!!d.hasCustomIcon"
                [memberAvatarUrls]="d.memberAvatarUrls ?? []"
                [size]="56"
              />
              <div class="menu-row-body">
                <div class="hero-name">{{ d.name }}</div>
                <div class="menu-row-sub">
                  {{ d.isDirectMessage ? 'Direct Message' : d.memberCount + ' members' }}
                </div>
                @if (canManage(d)) {
                  <div class="inline-row" style="margin-top: 6px; flex-wrap: wrap;">
                    <label class="btn btn-sm">
                      {{ uploadingIcon() ? 'Uploading...' : 'Change Icon' }}
                      <input
                        type="file"
                        accept="image/*"
                        hidden
                        [disabled]="uploadingIcon()"
                        (change)="onIconSelected($event, d.id)"
                      />
                    </label>
                    @if (d.hasCustomIcon) {
                      <button
                        type="button"
                        class="btn btn-sm btn-ghost"
                        [disabled]="uploadingIcon()"
                        (click)="resetIconToDefault(d.id)"
                      >
                        Reset to Grid
                      </button>
                    }
                  </div>
                }
              </div>
            </div>
          </div>

          @if (canManage(d)) {
            <div class="menu-section-title">Group Settings</div>
            <div class="menu-group">
              <div class="menu-row">
                <input class="input" type="text" [(ngModel)]="editName" maxlength="64" placeholder="Group name" />
              </div>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">Allow direct join without invite</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowDirectJoin" />
              </label>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">Allow search by name</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowSearch" />
              </label>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">Allow soft invites</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowSoftInvite" />
              </label>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">Allow members to send</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowSendMessages" />
              </label>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">Allow listing members</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowListMembers" />
              </label>
              <div class="menu-row" style="justify-content: flex-end;">
                <button
                  type="button"
                  class="btn btn-primary btn-sm"
                  [disabled]="saving()"
                  (click)="saveSettings(d.id)"
                >
                  {{ saving() ? 'Saving...' : 'Save Settings' }}
                </button>
              </div>
            </div>
          }

          @if (canSoftInvite(d)) {
            <div class="menu-section-title">Stateless Soft Invite</div>
            <div class="menu-group">
              <div class="menu-row">
                <form class="inline-row" style="width: 100%;" (submit)="searchInvitees($event)">
                  <input
                    class="input"
                    type="search"
                    [(ngModel)]="inviteSearch"
                    name="inviteSearch"
                    placeholder="Find user to invite..."
                  />
                  <button type="submit" class="btn btn-sm">Find</button>
                </form>
              </div>

              @for (candidate of inviteCandidates(); track candidate.id) {
                <div class="menu-row">
                  <img [src]="candidate.avatarUrl" [alt]="candidate.displayName" class="avatar avatar-sm" />
                  <div class="menu-row-body">
                    <div class="menu-row-title truncate">{{ candidate.displayName }}</div>
                    <div class="menu-row-sub truncate">&#64;{{ candidate.userName }}</div>
                  </div>
                  <button
                    type="button"
                    class="btn btn-sm btn-primary"
                    (click)="generateSoftInvite(d.id, candidate)"
                  >
                    Invite
                  </button>
                </div>
              }

              @if (createdInvite(); as inv) {
                <div class="menu-row invite-box">
                  <div class="small"><strong>Soft Invite Created</strong> (expires {{ formatDate(inv.expireTime) }})</div>
                  <input class="input small" type="text" readonly [value]="inv.token" />
                  <div class="inline-row">
                    <button type="button" class="btn btn-sm" (click)="copyToken(inv.token)">Copy Token</button>
                    <button
                      type="button"
                      class="btn btn-sm btn-primary"
                      (click)="sendInviteCardInDm(inv)"
                    >
                      Send Card in DM
                    </button>
                  </div>
                </div>
              }
            </div>
          }

          <div class="menu-section-title">Members ({{ members().length }})</div>
          <div class="menu-group">
            @if (membersError()) {
              <div class="menu-row">
                <span class="muted small">{{ membersError() }}</span>
              </div>
            } @else {
              @for (m of members(); track m.user.id) {
                <div class="menu-row">
                  <img [src]="m.user.avatarUrl" [alt]="m.user.displayName" class="avatar avatar-sm" />
                  <div class="menu-row-body">
                    <div class="member-name-line">
                      <span class="menu-row-title truncate">{{ m.user.displayName }}</span>
                      @if (m.isOwner) {
                        <span class="role-tag">Owner</span>
                      } @else if (m.role === 1) {
                        <span class="role-tag">Admin</span>
                      }
                    </div>
                    <div class="menu-row-sub truncate">&#64;{{ m.user.userName }}</div>
                  </div>
                  <div class="member-actions">
                    <button
                      type="button"
                      class="btn btn-sm btn-ghost action-compact"
                      title="Share contact card"
                      (click)="shareContact.emit(m.user)"
                    >
                      Card
                    </button>
                    @if (canManageMember(d, m)) {
                      @if (isOwner(d)) {
                        <button
                          type="button"
                          class="btn btn-sm btn-ghost action-compact"
                          (click)="toggleAdminRole(d.id, m)"
                        >
                          {{ m.role === 1 ? 'Demote' : 'Admin' }}
                        </button>
                      }
                      <button
                        type="button"
                        class="btn btn-sm btn-ghost action-compact"
                        (click)="kick(d.id, m.user.id)"
                      >
                        Kick
                      </button>
                    }
                  </div>
                </div>
              }
            }
          </div>

          @if (!d.isDirectMessage) {
            <div class="danger-zone">
              @if (!isOwner(d)) {
                <button type="button" class="danger-full-btn" (click)="leave(d.id)">
                  Leave Group
                </button>
              } @else if (!confirmDissolve()) {
                <button type="button" class="danger-full-btn" (click)="confirmDissolve.set(true)">
                  Dissolve Group
                </button>
              } @else {
                <div class="inline-row">
                  <button type="button" class="danger-full-btn" style="flex: 1;" (click)="dissolve(d.id)">
                    Confirm Dissolve
                  </button>
                  <button type="button" class="btn btn-sm" (click)="confirmDissolve.set(false)">
                    Cancel
                  </button>
                </div>
              }
            </div>
          }
        </div>
      }
    </aside>
  `,
  styles: [`
    .drawer {
      width: 320px;
      max-width: 100%;
      height: 100%;
      display: flex;
      flex-direction: column;
      background: var(--bg-app);
      border-left: 1px solid var(--border-subtle);
      box-shadow: var(--pane-divider-shadow);
      flex-shrink: 0;
      z-index: 30;
    }

    .drawer-header {
      height: calc(45px + env(safe-area-inset-top, 0px));
      flex-shrink: 0;
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: env(safe-area-inset-top, 0px) 10px 0;
      background: var(--header-bg);
      color: #ffffff;
      box-shadow: var(--shadow-header);
      z-index: 2;
    }

    .drawer-title {
      margin: 0;
      font-size: 16px;
      font-weight: 500;
      color: #ffffff;
    }

    .drawer-body {
      flex: 1;
      overflow-y: auto;
      overscroll-behavior-y: contain;
      -webkit-overflow-scrolling: touch;
      padding-bottom: calc(24px + env(safe-area-inset-bottom, 0px));
    }

    .hero-group {
      border-top: none;
    }

    .thread-hero {
      padding-top: 14px;
      padding-bottom: 14px;
      gap: 12px;
    }

    .hero-avatar {
      width: 56px;
      height: 56px;
      border-radius: 50%;
      object-fit: cover;
      background: var(--accent-soft);
      flex-shrink: 0;
    }

    .hero-name {
      font-weight: 600;
      font-size: 16px;
      word-break: break-word;
    }

    .toggle-row {
      cursor: pointer;
    }

    .inline-row {
      display: flex;
      gap: 6px;
      align-items: center;
    }

    .drawer-tabs {
      display: grid;
      grid-template-columns: 1fr 1fr;
      background: var(--bg-surface);
      border-bottom: 1px solid var(--border-subtle);
      flex-shrink: 0;
    }

    .drawer-tab {
      height: 38px;
      border: none;
      border-bottom: 2px solid transparent;
      background: transparent;
      color: var(--text-muted);
      font-size: 13px;
      font-weight: 500;
    }

    .drawer-tab.active {
      color: var(--primary-2);
      border-bottom-color: var(--primary-2);
      font-weight: 600;
    }

    .media-grid {
      display: grid;
      grid-template-columns: repeat(3, minmax(0, 1fr));
      gap: 6px;
      padding: 6px 14px 12px;
    }

    .media-thumb-btn,
    .media-thumb-video,
    .media-thumb-placeholder {
      width: 100%;
      aspect-ratio: 1 / 1;
      border-radius: 6px;
      overflow: hidden;
      border: 1px solid var(--border-subtle);
      padding: 0;
      background: var(--bg-surface-2);
      display: flex;
      align-items: center;
      justify-content: center;
      font-size: 11px;
      color: var(--text-muted);
    }

    .media-thumb-img {
      width: 100%;
      height: 100%;
      object-fit: cover;
      display: block;
    }

    .member-name-line {
      display: flex;
      align-items: center;
      gap: 5px;
      min-width: 0;
    }

    .action-compact {
      padding: 3px 6px;
      font-size: 11.5px;
    }

    .member-actions {
      display: flex;
      gap: 2px;
      flex-shrink: 0;
    }

    .role-tag {
      font-size: 10px;
      font-weight: 700;
      padding: 1px 6px;
      border-radius: 999px;
      background: var(--accent-soft);
      color: var(--primary-2);
      white-space: nowrap;
      flex-shrink: 0;
    }

    .invite-box {
      flex-direction: column;
      align-items: stretch;
      gap: 8px;
    }

    .small {
      font-size: 12px;
    }

    .danger-zone {
      margin: 20px 14px 12px;
    }

    .danger-full-btn {
      width: 100%;
      height: 40px;
      border: none;
      border-radius: 6px;
      background: #df534e;
      color: #ffffff;
      font-size: 14px;
      font-weight: 500;
      box-shadow: 0 1px 4px rgba(0, 0, 0, 0.16);
    }

    .danger-full-btn:hover {
      background: #cf443f;
    }

    @media (max-width: 960px) {
      .drawer {
        position: fixed;
        top: var(--app-offset-top, 0px);
        right: 0;
        height: var(--app-height, 100dvh);
        z-index: 900;
        box-shadow: var(--shadow-md);
      }
    }

    @media (max-width: 768px) {
      .drawer {
        left: 0;
        width: 100%;
        border-left: none;
        box-shadow: none;
      }
    }
  `]
})
export class ThreadDrawerComponent implements OnChanges {
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);

  readonly threadId = input.required<number>();
  readonly closed = output<void>();
  readonly threadRemoved = output<number>();
  readonly shareContact = output<UserPublicView>();
  readonly openMediaUrl = output<string>();

  readonly drawerTab = signal<'info' | 'media'>('info');
  readonly loading = signal(false);

  private readonly envelopeCache = new WeakMap<ChatMessageCommit, MessageEnvelopeV2>();

  private getEnvelope(msg: ChatMessageCommit): MessageEnvelopeV2 {
    const cached = this.envelopeCache.get(msg);
    if (cached) return cached;
    const decoded = decodeMessageEnvelope(msg.content, msg.preview);
    this.envelopeCache.set(msg, decoded);
    return decoded;
  }

  readonly mediaGalleryItems = computed(() => {
    if (this.store.activeThreadId() !== this.threadId()) return [];
    const items: { key: string; kind: 'image' | 'video'; file: string; fileName: string }[] = [];
    for (const msg of this.store.activeMessages()) {
      const env = this.getEnvelope(msg);
      env.segments.forEach((seg, idx) => {
        if (seg.type === 'image' || seg.type === 'video') {
          items.push({
            key: `${msg.offset}-${idx}`,
            kind: seg.type,
            file: seg.content.file,
            fileName: seg.content.fileName || seg.type
          });
        }
      });
    }
    return items.reverse();
  });

  readonly fileGalleryItems = computed(() => {
    if (this.store.activeThreadId() !== this.threadId()) return [];
    const items: { key: string; kind: 'file' | 'voice'; file: string; fileName: string; size?: number }[] = [];
    for (const msg of this.store.activeMessages()) {
      const env = this.getEnvelope(msg);
      env.segments.forEach((seg, idx) => {
        if (seg.type === 'file' || seg.type === 'voice') {
          items.push({
            key: `${msg.offset}-${idx}`,
            kind: seg.type,
            file: seg.content.file,
            fileName: seg.content.fileName || seg.content.alt || seg.type,
            size: seg.content.size
          });
        }
      });
    }
    return items.reverse();
  });

  resolveSignedUrl(path: string): string | null {
    return this.store.getSignedUrl(path);
  }

  isMediaExpired(path: string): boolean {
    return this.store.isMediaExpired(path);
  }

  appendWidthParam(url: string, width: number): string {
    return url.includes('?') ? `${url}&w=${width}` : `${url}?w=${width}`;
  }

  formatFileSize(bytes?: number): string {
    return formatBytes(bytes);
  }
  readonly saving = signal(false);
  readonly uploadingIcon = signal(false);
  readonly detail = signal<ThreadDetail | null>(null);
  readonly members = signal<ThreadMember[]>([]);
  readonly membersError = signal<string | null>(null);
  readonly inviteCandidates = signal<UserPublicView[]>([]);
  readonly createdInvite = signal<CreateSoftInviteResponse | null>(null);
  readonly confirmDissolve = signal(false);

  editName = '';
  editAllowDirectJoin = false;
  editAllowSearch = false;
  editAllowSoftInvite = true;
  editAllowSendMessages = true;
  editAllowListMembers = true;
  inviteSearch = '';

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['threadId']) {
      this.confirmDissolve.set(false);
      this.createdInvite.set(null);
      this.inviteCandidates.set([]);
      void this.loadDetails(this.threadId());
    }
  }

  private async loadDetails(id: number): Promise<void> {
    this.loading.set(true);
    this.membersError.set(null);
    try {
      const d = await this.api.getThreadDetails(id);
      this.detail.set(d);
      this.editName = d.name;
      this.editAllowDirectJoin = d.allowDirectJoinWithoutInvitation;
      this.editAllowSearch = d.allowSearchByName;
      this.editAllowSoftInvite = d.allowMemberSoftInvitation;
      this.editAllowSendMessages = d.allowMembersSendMessages;
      this.editAllowListMembers = d.allowMembersEnlistAllMembers;

      try {
        const m = await this.api.getThreadMembers(id);
        this.members.set(m.items ?? []);
      } catch {
        this.members.set([]);
        this.membersError.set('Member list is hidden by group settings.');
      }
    } catch {
      this.store.showToast('Unable to load thread details while offline.');
    } finally {
      this.loading.set(false);
    }
  }

  isOwner(d: ThreadDetail): boolean {
    const me = this.store.session()?.id;
    return !!me && d.ownerUserId === me;
  }

  canManage(d: ThreadDetail): boolean {
    return !d.isDirectMessage && (this.isOwner(d) || d.myRole === 1);
  }

  canSoftInvite(d: ThreadDetail): boolean {
    return !d.isDirectMessage && (this.canManage(d) || d.allowMemberSoftInvitation);
  }

  canManageMember(d: ThreadDetail, m: ThreadMember): boolean {
    const me = this.store.session()?.id;
    if (!this.canManage(d) || m.isOwner || m.user.id === me) return false;
    if (!this.isOwner(d) && m.role === 1) return false;
    return true;
  }

  async saveSettings(threadId: number): Promise<void> {
    this.saving.set(true);
    try {
      const updated = await this.api.updateThread(threadId, {
        name: this.editName.trim(),
        allowDirectJoinWithoutInvitation: this.editAllowDirectJoin,
        allowSearchByName: this.editAllowSearch,
        allowMemberSoftInvitation: this.editAllowSoftInvite,
        allowMembersSendMessages: this.editAllowSendMessages,
        allowMembersEnlistAllMembers: this.editAllowListMembers
      });
      this.detail.set(updated);
      await this.store.refreshThreads();
      this.store.showToast('Group settings updated.');
    } catch {
      this.store.showToast('Failed to save group settings.');
    } finally {
      this.saving.set(false);
    }
  }

  async onIconSelected(event: Event, threadId: number): Promise<void> {
    const inputEl = event.target as HTMLInputElement;
    const file = inputEl.files?.[0];
    inputEl.value = '';
    if (!file) return;

    this.uploadingIcon.set(true);
    try {
      const token = await this.api.getThreadIconUploadToken(threadId);
      const uploaded = await this.api.uploadFileToGrant(token.uploadUrl, file);
      const updated = await this.api.updateThread(threadId, { iconFilePath: uploaded.path });
      this.detail.set(updated);
      await this.store.refreshThreads();
      this.store.showToast('Group icon updated.');
    } catch {
      this.store.showToast('Failed to update group icon.');
    } finally {
      this.uploadingIcon.set(false);
    }
  }

  async resetIconToDefault(threadId: number): Promise<void> {
    this.uploadingIcon.set(true);
    try {
      const updated = await this.api.updateThread(threadId, { iconFilePath: 'avatar/default-avatar.jpg' });
      this.detail.set(updated);
      await this.store.refreshThreads();
      this.store.showToast('Group icon reset to member grid.');
    } catch {
      this.store.showToast('Failed to reset group icon.');
    } finally {
      this.uploadingIcon.set(false);
    }
  }

  async searchInvitees(event: Event): Promise<void> {
    event.preventDefault();
    const q = this.inviteSearch.trim();
    if (!q) return;
    try {
      const res = await this.api.search(q);
      this.inviteCandidates.set(res.users ?? []);
    } catch {
      this.store.showToast('User search failed.');
    }
  }

  async generateSoftInvite(threadId: number, user: UserPublicView): Promise<void> {
    try {
      const inv = await this.api.createSoftInvite(threadId, user.id);
      this.createdInvite.set(inv);
      this.store.showToast(`Created soft invite for ${user.displayName}.`);
    } catch {
      this.store.showToast('Unable to create soft invite for that user.');
    }
  }

  async copyToken(token: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(token);
      this.store.showToast('Invite token copied.');
    } catch {
      this.store.showToast('Copy failed; please copy from the text field.');
    }
  }

  async sendInviteCardInDm(inv: CreateSoftInviteResponse): Promise<void> {
    try {
      const dm = await this.api.createOrGetDirect(inv.invitedUserId);
      const envelope: MessageEnvelopeV2 = {
        version: 2,
        preview: `[Group Invite] ${inv.threadName}`,
        segments: [
          {
            type: 'thread-invitation',
            content: {
              token: inv.token,
              id: inv.threadId,
              name: inv.threadName,
              avatar: inv.threadIconUrl
            }
          }
        ]
      };
      await this.store.sendMessage(dm.id, envelope);
      await this.store.refreshThreads();
      this.store.showToast('Invitation card sent in direct message.');
    } catch {
      this.store.showToast('Unable to deliver invite card via direct message.');
    }
  }

  async toggleAdminRole(threadId: number, m: ThreadMember): Promise<void> {
    try {
      const nextRole = m.role === 1 ? 0 : 1;
      await this.api.setMemberRole(threadId, m.user.id, nextRole);
      await this.loadDetails(threadId);
      this.store.showToast('Member role updated.');
    } catch {
      this.store.showToast('Failed to update role.');
    }
  }

  async kick(threadId: number, userId: string): Promise<void> {
    try {
      await this.api.kickMember(threadId, userId);
      await this.loadDetails(threadId);
      this.store.showToast('Member removed.');
    } catch {
      this.store.showToast('Failed to remove member.');
    }
  }

  async leave(threadId: number): Promise<void> {
    try {
      await this.api.leaveThread(threadId);
      await this.store.removeThreadLocally(threadId);
      this.threadRemoved.emit(threadId);
      this.store.showToast('You left the group.');
    } catch {
      this.store.showToast('Failed to leave group.');
    }
  }

  async dissolve(threadId: number): Promise<void> {
    try {
      await this.api.dissolveThread(threadId);
      await this.store.removeThreadLocally(threadId);
      this.threadRemoved.emit(threadId);
      this.store.showToast('Group dissolved.');
    } catch {
      this.store.showToast('Failed to dissolve group.');
    }
  }

  formatDate(iso: string): string {
    try {
      return new Date(iso).toLocaleString();
    } catch {
      return iso;
    }
  }
}
