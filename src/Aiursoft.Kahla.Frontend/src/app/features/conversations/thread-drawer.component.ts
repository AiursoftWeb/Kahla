import { ChangeDetectionStrategy, Component, OnChanges, SimpleChanges, computed, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { getCurrentLocale, t } from '../../core/i18n/i18n';
import {
  ChatMessageCommit,
  ThreadDetail,
  ThreadMember,
  USER_THREAD_ROLE,
  UserPublicView
} from '../../core/models/api.models';
import { MessageEnvelopeV2, decodeMessageEnvelope, formatBytes } from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';

@Component({
  selector: 'kahla-thread-drawer',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, KahlaThreadAvatarComponent],
  template: `
    <aside class="drawer" [attr.aria-label]="t('chat.conversationInfo', 'Conversation Info')">
      <div class="drawer-header">
        <button
          type="button"
          class="kahla-topbar-btn"
          [title]="t('drawer.close', 'Close conversation info')"
          [attr.aria-label]="t('drawer.close', 'Close conversation info')"
          (click)="closed.emit()"
        >
          <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
        </button>
        <h3 class="drawer-title">{{ t('chat.conversationInfo', 'Conversation Info') }}</h3>
        <span style="width: 34px;" aria-hidden="true"></span>
      </div>

      <div class="drawer-tabs" role="tablist" [attr.aria-label]="t('drawer.sectionsAria', 'Conversation info sections')">
        <button
          type="button"
          role="tab"
          class="drawer-tab"
          [class.active]="drawerTab() === 'info'"
          [attr.aria-selected]="drawerTab() === 'info'"
          (click)="drawerTab.set('info')"
        >
          {{ t('drawer.tabInfo', 'Info') }}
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
          {{ t('drawer.tabMedia', 'Media & Files') }}
        </button>
      </div>

      @if (drawerTab() === 'media') {
        <div class="drawer-body media-gallery-body">
          <div class="menu-section-title">{{ t('drawer.photosVideos', 'Photos & Videos ({0})', mediaGalleryItems().length) }}</div>
          @if (mediaGalleryItems().length === 0) {
            <div class="menu-group">
              <div class="menu-row"><span class="muted small">{{ t('drawer.noMedia', 'No photos or videos loaded yet.') }}</span></div>
            </div>
          } @else {
            <div class="media-grid">
              @for (item of mediaGalleryItems(); track item.key) {
                @if (item.kind === 'image') {
                  @if (isMediaExpired(item.file)) {
                    <div class="media-thumb-placeholder">{{ t('common.expired', 'Expired') }}</div>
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
                    <div class="media-thumb-placeholder">{{ t('common.loading', 'Loading...') }}</div>
                  }
                } @else {
                  @if (isMediaExpired(item.file)) {
                    <div class="media-thumb-placeholder">{{ t('common.expired', 'Expired') }}</div>
                  } @else if (resolveSignedUrl(item.file); as videoUrl) {
                    <video [src]="videoUrl" controls preload="metadata" class="media-thumb-video"></video>
                  } @else {
                    <div class="media-thumb-placeholder">{{ t('common.video', 'Video') }}</div>
                  }
                }
              }
            </div>
          }

          <div class="menu-section-title">{{ t('drawer.filesVoice', 'Files & Voice ({0})', fileGalleryItems().length) }}</div>
          <div class="menu-group">
            @if (fileGalleryItems().length === 0) {
              <div class="menu-row"><span class="muted small">{{ t('drawer.noFiles', 'No files or voice messages loaded yet.') }}</span></div>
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
                    <div class="menu-row-sub">{{ item.kind === 'voice' ? t('drawer.voiceLabel', 'Voice') : formatFileSize(item.size) }}</div>
                  </div>
                  @if (isMediaExpired(item.file)) {
                    <span class="muted small">{{ t('common.expired', 'Expired') }}</span>
                  } @else if (resolveSignedUrl(item.file); as dlUrl) {
                    <a [href]="dlUrl" target="_blank" rel="noopener noreferrer" class="btn btn-sm" [attr.download]="item.fileName">
                      {{ t('common.open', 'Open') }}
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
                {{ store.loadingHistory() ? t('common.loading', 'Loading...') : t('chat.loadEarlier', 'Load earlier messages') }}
              </button>
            </div>
          }
        </div>
      } @else if (loading()) {
        <div class="empty-state">{{ t('drawer.loadingDetails', 'Loading conversation details...') }}</div>
      } @else if (detail(); as d) {
        <div class="drawer-body">
          <div class="menu-group hero-group">
            @if (d.isDirectMessage && directPeer(); as peer) {
              <button
                id="btn-drawer-direct-profile"
                type="button"
                class="menu-row thread-hero thread-hero-clickable"
                [attr.aria-label]="t('bubble.viewProfile', 'View Profile')"
                (click)="viewUserProfile.emit(peer.id)"
              >
                <kahla-thread-avatar
                  [iconUrl]="d.iconUrl"
                  [name]="d.name"
                  [isDirectMessage]="true"
                  [hasCustomIcon]="!!d.hasCustomIcon"
                  [memberAvatarUrls]="d.memberAvatarUrls ?? []"
                  [size]="56"
                />
                <span class="menu-row-body">
                  <span class="hero-name">{{ d.name }}</span>
                  <span class="menu-row-sub truncate">&#64;{{ peer.userName }}</span>
                </span>
                <span class="menu-row-chevron" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
                </span>
              </button>
            } @else {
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
                    {{ d.isDirectMessage ? t('common.directMessage', 'Direct Message') : t('common.membersCount', '{0} members', d.memberCount) }}
                  </div>
                  @if (canManage(d)) {
                    <div class="inline-row" style="margin-top: 6px; flex-wrap: wrap;">
                      <label class="btn btn-sm">
                        {{ uploadingIcon() ? t('common.uploading', 'Uploading...') : t('drawer.changeIcon', 'Change Icon') }}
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
                          {{ t('drawer.resetGrid', 'Reset to Grid') }}
                        </button>
                      }
                    </div>
                  }
                </div>
              </div>
            }
          </div>

          @if (canManage(d)) {
            <div class="menu-section-title">{{ t('drawer.groupSettings', 'Group Settings') }}</div>
            <div class="menu-group">
              <div class="menu-row">
                <input class="input" type="text" [(ngModel)]="editName" maxlength="64" [placeholder]="t('group.nameLabel', 'Group Name')" />
              </div>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">{{ t('group.directJoin', 'Anyone can join without an invite') }}</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowDirectJoin" />
              </label>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">{{ t('drawer.allowSearch', 'Allow search by name') }}</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowSearch" />
              </label>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">{{ t('group.membersCanInvite', 'Members can invite others') }}</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowSoftInvite" />
              </label>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">{{ t('drawer.allowSend', 'Allow members to send') }}</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowSendMessages" />
              </label>
              <label class="menu-row toggle-row">
                <span class="menu-row-title" style="flex: 1;">{{ t('drawer.allowListMembers', 'Allow listing members') }}</span>
                <input type="checkbox" class="kahla-toggle" [(ngModel)]="editAllowListMembers" />
              </label>
              <div class="menu-row" style="justify-content: flex-end;">
                <button
                  type="button"
                  class="btn btn-primary btn-sm"
                  [disabled]="saving()"
                  (click)="saveSettings(d.id)"
                >
                  {{ saving() ? t('common.saving', 'Saving...') : t('drawer.saveSettings', 'Save Settings') }}
                </button>
              </div>
            </div>
          }

          @if (canSoftInvite(d)) {
            <div class="menu-group" style="margin-top: 12px;">
              <button
                type="button"
                id="btn-drawer-invite-people"
                class="menu-row invite-action-row"
                (click)="openInvitePeople.emit()"
              >
                <span class="menu-icon invite-accent-icon" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="19" height="19" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="19" y1="8" x2="19" y2="14"/><line x1="22" y1="11" x2="16" y2="11"/></svg>
                </span>
                <span class="menu-row-body">
                  <span class="menu-row-title invite-action-title">{{ t('chat.invitePeople', 'Invite People') }}</span>
                  <span class="menu-row-sub">{{ t('drawer.invitePeopleSub', 'Send a group invitation or link') }}</span>
                </span>
                <span class="menu-row-chevron" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
                </span>
              </button>
            </div>
          }

          <div class="menu-section-title">{{ t('drawer.membersTitle', 'Members ({0})', members().length) }}</div>
          <div class="menu-group">
            @if (membersError()) {
              <div class="menu-row">
                <span class="muted small">{{ membersError() }}</span>
              </div>
            } @else {
              @for (m of members(); track m.user.id) {
                <div class="menu-row member-row">
                  <button
                    type="button"
                    class="member-profile-btn"
                    [attr.data-member-user-id]="m.user.id"
                    [attr.aria-label]="t('bubble.viewProfile', 'View Profile')"
                    (click)="viewUserProfile.emit(m.user.id)"
                  >
                    <img [src]="m.user.avatarUrl" [alt]="m.user.displayName" class="avatar avatar-sm" />
                    <span class="menu-row-body">
                      <span class="member-name-line">
                        <span class="menu-row-title truncate">{{ m.user.displayName }}</span>
                        @if (m.isOwner) {
                          <span class="role-tag">{{ t('common.owner', 'Owner') }}</span>
                        } @else if (m.role === USER_THREAD_ROLE.Admin) {
                          <span class="role-tag">{{ t('common.admin', 'Admin') }}</span>
                        }
                      </span>
                      <span class="menu-row-sub truncate">&#64;{{ m.user.userName }}</span>
                    </span>
                    @if (!canManageMember(d, m)) {
                      <span class="menu-row-chevron" aria-hidden="true">
                        <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
                      </span>
                    }
                  </button>
                  @if (canManageMember(d, m)) {
                    <div class="member-actions">
                      @if (isOwner(d)) {
                        <button
                          type="button"
                          class="btn btn-sm btn-ghost action-compact"
                          (click)="toggleAdminRole(d.id, m)"
                        >
                          {{ m.role === USER_THREAD_ROLE.Admin ? t('drawer.demote', 'Demote') : t('common.admin', 'Admin') }}
                        </button>
                      }
                      <button
                        type="button"
                        class="btn btn-sm btn-ghost action-compact"
                        (click)="kick(d.id, m.user.id)"
                      >
                        {{ t('drawer.kick', 'Kick') }}
                      </button>
                    </div>
                  }
                </div>
              }
            }
          </div>

          @if (!d.isDirectMessage) {
            <div class="danger-zone">
              @if (!isOwner(d)) {
                <button type="button" class="danger-full-btn" (click)="leave(d.id)">
                  {{ t('drawer.leaveGroup', 'Leave Group') }}
                </button>
              } @else if (!confirmDissolve()) {
                <button type="button" class="danger-full-btn" (click)="confirmDissolve.set(true)">
                  {{ t('drawer.dissolveGroup', 'Dissolve Group') }}
                </button>
              } @else {
                <div class="inline-row">
                  <button type="button" class="danger-full-btn" style="flex: 1;" (click)="dissolve(d.id)">
                    {{ t('drawer.confirmDissolve', 'Confirm Dissolve') }}
                  </button>
                  <button type="button" class="btn btn-sm" (click)="confirmDissolve.set(false)">
                    {{ t('common.cancel', 'Cancel') }}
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
      border-inline-start: 1px solid var(--border-subtle);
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

    .thread-hero-clickable {
      width: 100%;
      border: none;
      background: transparent;
      color: inherit;
      text-align: start;
      cursor: pointer;
    }

    .thread-hero-clickable:hover {
      background: var(--bg-surface-2);
    }

    .member-row {
      padding: 0;
      gap: 0;
    }

    .member-profile-btn {
      flex: 1;
      min-width: 0;
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 10px 14px;
      border: none;
      background: transparent;
      color: inherit;
      text-align: start;
      cursor: pointer;
    }

    .member-profile-btn:hover {
      background: var(--bg-surface-2);
    }

    .member-profile-btn .menu-row-body {
      display: flex;
      flex-direction: column;
      min-width: 0;
      flex: 1;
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
      padding-inline-end: 10px;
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

    .invite-action-row {
      cursor: pointer;
    }

    .invite-accent-icon {
      color: var(--primary-3);
    }

    .invite-action-title {
      color: var(--primary-3);
      font-weight: 600;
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
        inset-inline-end: 0;
        height: var(--app-height, 100dvh);
        z-index: 900;
        box-shadow: var(--shadow-md);
      }
    }

    @media (max-width: 768px) {
      .drawer {
        inset-inline-start: 0;
        width: 100%;
        border-inline-start: none;
        box-shadow: none;
      }
    }
  `]
})
export class ThreadDrawerComponent implements OnChanges {
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly threadId = input.required<number>();
  readonly closed = output<void>();
  readonly threadRemoved = output<number>();
  readonly viewUserProfile = output<string>();
  readonly openMediaUrl = output<string>();
  readonly openInvitePeople = output<void>();

  readonly directPeer = computed<UserPublicView | null>(() => {
    const d = this.detail();
    if (!d || !d.isDirectMessage) return null;
    if (d.peerUser) return d.peerUser;
    const me = this.store.session()?.id;
    return this.members().find((m) => m.user.id !== me)?.user ?? null;
  });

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
  readonly confirmDissolve = signal(false);

  editName = '';
  editAllowDirectJoin = false;
  editAllowSearch = false;
  editAllowSoftInvite = true;
  editAllowSendMessages = true;
  editAllowListMembers = true;

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['threadId']) {
      this.confirmDissolve.set(false);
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
        this.membersError.set(t('drawer.membersHidden', 'Member list is hidden by group settings.'));
      }
    } catch {
      this.store.showToast(t('drawer.loadOfflineFailed', 'Unable to load conversation details while offline.'));
    } finally {
      this.loading.set(false);
    }
  }

  readonly USER_THREAD_ROLE = USER_THREAD_ROLE;

  isOwner(d: ThreadDetail): boolean {
    const me = this.store.session()?.id;
    return !!me && d.ownerUserId === me;
  }

  canManage(d: ThreadDetail): boolean {
    return !d.isDirectMessage && (this.isOwner(d) || d.myRole === USER_THREAD_ROLE.Admin);
  }

  canSoftInvite(d: ThreadDetail): boolean {
    return !d.isDirectMessage && (this.canManage(d) || d.allowMemberSoftInvitation);
  }

  canManageMember(d: ThreadDetail, m: ThreadMember): boolean {
    const me = this.store.session()?.id;
    if (!this.canManage(d) || m.isOwner || m.user.id === me) return false;
    if (!this.isOwner(d) && m.role === USER_THREAD_ROLE.Admin) return false;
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
      this.store.showToast(t('drawer.settingsUpdated', 'Group settings updated.'));
    } catch {
      this.store.showToast(t('drawer.settingsFailed', 'Failed to save group settings.'));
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
      this.store.showToast(t('drawer.iconUpdated', 'Group icon updated.'));
    } catch {
      this.store.showToast(t('drawer.iconFailed', 'Failed to update group icon.'));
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
      this.store.showToast(t('drawer.iconReset', 'Group icon reset to member grid.'));
    } catch {
      this.store.showToast(t('drawer.iconResetFailed', 'Failed to reset group icon.'));
    } finally {
      this.uploadingIcon.set(false);
    }
  }

  async toggleAdminRole(threadId: number, m: ThreadMember): Promise<void> {
    try {
      const nextRole = m.role === USER_THREAD_ROLE.Admin ? USER_THREAD_ROLE.Member : USER_THREAD_ROLE.Admin;
      await this.api.setMemberRole(threadId, m.user.id, nextRole);
      await this.loadDetails(threadId);
      this.store.showToast(t('drawer.roleUpdated', 'Member role updated.'));
    } catch {
      this.store.showToast(t('drawer.roleFailed', 'Failed to update role.'));
    }
  }

  async kick(threadId: number, userId: string): Promise<void> {
    try {
      await this.api.kickMember(threadId, userId);
      await this.loadDetails(threadId);
      this.store.showToast(t('drawer.memberRemoved', 'Member removed.'));
    } catch {
      this.store.showToast(t('drawer.memberRemoveFailed', 'Failed to remove member.'));
    }
  }

  async leave(threadId: number): Promise<void> {
    try {
      await this.api.leaveThread(threadId);
      await this.store.removeThreadLocally(threadId);
      this.threadRemoved.emit(threadId);
      this.store.showToast(t('drawer.leftGroup', 'You left the group.'));
    } catch {
      this.store.showToast(t('drawer.leaveFailed', 'Failed to leave group.'));
    }
  }

  async dissolve(threadId: number): Promise<void> {
    try {
      await this.api.dissolveThread(threadId);
      await this.store.removeThreadLocally(threadId);
      this.threadRemoved.emit(threadId);
      this.store.showToast(t('drawer.dissolved', 'Group dissolved.'));
    } catch {
      this.store.showToast(t('drawer.dissolveFailed', 'Failed to dissolve group.'));
    }
  }

  formatDate(iso: string): string {
    try {
      return new Date(iso).toLocaleString(getCurrentLocale());
    } catch {
      return iso;
    }
  }
}
