import {
  Component,
  ElementRef,
  OnDestroy,
  OnInit,
  ViewChild,
  computed,
  effect,
  inject,
  signal
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { ThreadSummary } from '../../core/models/api.models';
import {
  MessageEnvelopeV2,
  MessageReplyTo,
  buildTextEnvelope
} from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { MessageBubbleComponent } from './message-bubble.component';
import { ThreadDrawerComponent } from './thread-drawer.component';

@Component({
  selector: 'kahla-conversations-page',
  standalone: true,
  imports: [FormsModule, MessageBubbleComponent, ThreadDrawerComponent],
  template: `
    <div id="view-conversations" class="workspace" [class.has-active]="store.activeThreadId() !== null">
      <section class="thread-list-pane" aria-label="Conversations">
        <div class="list-header">
          <h2 class="pane-title">Conversations</h2>
          <button
            id="btn-new-group"
            type="button"
            class="btn btn-primary btn-sm"
            (click)="openNewGroupModal()"
          >
            + Group
          </button>
        </div>

        <div class="list-search">
          <input
            class="input"
            type="search"
            [ngModel]="filterText()"
            (ngModelChange)="filterText.set($event)"
            placeholder="Filter conversations..."
          />
        </div>

        <div class="thread-items">
          @if (filteredThreads().length === 0) {
            <div class="empty-state">
              <div>No conversations yet.</div>
              <div class="muted" style="font-size: 12.5px;">
                Create a group or discover users in Contacts.
              </div>
            </div>
          } @else {
            @for (thread of filteredThreads(); track thread.id) {
              <button
                type="button"
                class="thread-item"
                [attr.data-thread-id]="thread.id"
                [class.active]="store.activeThreadId() === thread.id"
                (click)="openThread(thread.id)"
              >
                <img [src]="thread.iconUrl" [alt]="thread.name" class="avatar" />
                <div class="thread-item-body">
                  <div class="thread-top">
                    <span class="thread-name truncate">
                      @if (thread.pinned) {
                        <span class="mini-icon" title="Pinned" aria-label="Pinned">
                          <svg viewBox="0 0 24 24" width="12" height="12" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/></svg>
                        </span>
                      }
                      {{ thread.name }}
                    </span>
                    <span class="thread-time">{{ formatShortTime(thread.lastMessageTime || thread.createTime) }}</span>
                  </div>
                  <div class="thread-bottom">
                    <span class="thread-preview truncate">
                      {{ thread.lastMessagePreview || 'No messages yet' }}
                    </span>
                    @if (thread.unreadCount > 0) {
                      <span class="badge" [class.badge-muted]="thread.muted">{{ thread.unreadCount }}</span>
                    }
                  </div>
                </div>
              </button>
            }
          }
        </div>
      </section>

      <section class="chat-pane" aria-label="Active chat">
        @if (store.activeThread(); as active) {
          <header class="chat-header">
            <button
              type="button"
              class="btn btn-sm btn-ghost mobile-back-btn"
              (click)="closeActiveThread()"
            >
              &larr; Back
            </button>
            <img [src]="active.iconUrl" [alt]="active.name" class="avatar" />
            <div class="chat-header-info">
              <div id="active-thread-name" class="chat-title truncate">{{ active.name }}</div>
              <div class="muted chat-subtitle truncate">
                @if (active.isDirectMessage) {
                  Direct Message
                } @else {
                  {{ active.memberCount }} members
                }
                &middot; {{ store.connectionState() === 'connected' ? 'Synced' : 'Offline mode' }}
              </div>
            </div>
            <div class="chat-header-actions">
              <button
                type="button"
                class="btn btn-sm btn-ghost"
                [title]="active.pinned ? 'Unpin' : 'Pin'"
                (click)="togglePin(active)"
              >
                {{ active.pinned ? 'Unpin' : 'Pin' }}
              </button>
              <button
                type="button"
                class="btn btn-sm btn-ghost"
                [title]="active.muted ? 'Unmute' : 'Mute'"
                (click)="toggleMute(active)"
              >
                {{ active.muted ? 'Unmute' : 'Mute' }}
              </button>
              <button
                id="btn-thread-info"
                type="button"
                class="btn btn-sm"
                (click)="drawerOpen.set(!drawerOpen())"
              >
                Info
              </button>
            </div>
          </header>

          <div #messageScroll class="message-list" id="chat-message-list">
            @if (store.hasMoreHistory()) {
              <div class="history-bar">
                <button
                  type="button"
                  class="btn btn-sm"
                  [disabled]="store.loadingHistory()"
                  (click)="store.loadOlderMessages()"
                >
                  {{ store.loadingHistory() ? 'Loading...' : 'Load earlier messages' }}
                </button>
              </div>
            }

            @if (store.activeMessages().length === 0 && store.activeOutbox().length === 0) {
              <div class="empty-state">
                <div>Start the conversation!</div>
                <div class="muted" style="font-size: 12.5px;">
                  Messages are cached in IndexedDB and synced automatically even across offline tunnels.
                </div>
              </div>
            }

            @for (msg of store.activeMessages(); track msg.offset) {
              <kahla-message-bubble
                [commit]="msg"
                [highlighted]="highlightedOffset() === msg.offset"
                (replyToMessage)="setReply($event)"
                (jumpToOffset)="scrollToOffset($event)"
                (openLightbox)="lightboxUrl.set($event)"
                (startDirectUser)="startDirectWith($event)"
                (acceptInviteToken)="acceptInviteFromCard($event)"
              />
            }

            @for (pending of store.activeOutbox(); track pending.id) {
              <kahla-message-bubble
                [outbox]="pending"
                (retryOutbox)="store.retryOutboxItem($event)"
                (discardOutbox)="store.discardOutboxItem($event)"
              />
            }
          </div>

          <footer class="composer-wrap">
            @if (replyingTo(); as rep) {
              <div class="reply-banner">
                <div class="truncate">
                  <strong>Replying to {{ rep.senderName || 'message' }} #{{ rep.offset }}:</strong>
                  {{ rep.preview }}
                </div>
                <button type="button" class="btn btn-sm btn-ghost" (click)="replyingTo.set(null)">
                  &times;
                </button>
              </div>
            }

            <div class="composer-bar">
              <label class="btn btn-sm attach-btn" [class.disabled]="uploadingFile()">
                {{ uploadingFile() ? 'Uploading...' : 'Attach' }}
                <input
                  id="chat-file-input"
                  type="file"
                  hidden
                  [disabled]="uploadingFile()"
                  (change)="onAttachmentSelected($event, active.id)"
                />
              </label>

              <textarea
                id="chat-composer-input"
                class="textarea composer-input"
                rows="1"
                [(ngModel)]="draftText"
                placeholder="Write a message (works offline too)..."
                (keydown)="onComposerKeydown($event, active.id)"
              ></textarea>

              <button
                id="chat-send-btn"
                type="button"
                class="btn btn-primary"
                [disabled]="!draftText.trim()"
                (click)="sendText(active.id)"
              >
                Send
              </button>
            </div>
          </footer>
        } @else {
          <div class="empty-state full-empty">
            <img src="/logo.svg" alt="Kahla" style="width: 56px; height: 56px; border-radius: 14px;" />
            <h3 style="margin: 8px 0 2px;">Welcome to Kahla</h3>
            <p class="muted" style="max-width: 340px; margin: 0;">
              Select a conversation on the left or create a new group to begin messaging.
            </p>
          </div>
        }
      </section>

      @if (drawerOpen() && store.activeThreadId(); as tid) {
        <kahla-thread-drawer
          [threadId]="tid"
          (closed)="drawerOpen.set(false)"
          (threadRemoved)="onThreadRemoved()"
        />
      }
    </div>

    @if (newGroupOpen()) {
      <div class="modal-backdrop" (click)="newGroupOpen.set(false)">
        <div class="modal-card" (click)="$event.stopPropagation()">
          <h3 style="margin: 0 0 12px;">Create New Group</h3>
          <form (submit)="submitCreateGroup($event)">
            <label style="display: block; margin-bottom: 12px;">
              <div style="font-size: 12.5px; font-weight: 600; margin-bottom: 5px;">Group Name</div>
              <input
                id="new-group-name-input"
                class="input"
                type="text"
                [(ngModel)]="newGroupName"
                name="newGroupName"
                maxlength="64"
                required
                placeholder="e.g. Engineering Team"
              />
            </label>

            <label class="switch-row">
              <span>Allow direct join without invite</span>
              <input type="checkbox" [(ngModel)]="newGroupDirectJoin" name="newGroupDirectJoin" />
            </label>
            <label class="switch-row">
              <span>Allow finding group in search</span>
              <input type="checkbox" [(ngModel)]="newGroupSearchable" name="newGroupSearchable" />
            </label>
            <label class="switch-row">
              <span>Allow members to create soft invites</span>
              <input type="checkbox" [(ngModel)]="newGroupSoftInvite" name="newGroupSoftInvite" />
            </label>
            <label class="switch-row">
              <span>Allow members to send messages</span>
              <input type="checkbox" [(ngModel)]="newGroupMembersSend" name="newGroupMembersSend" />
            </label>
            <label class="switch-row">
              <span>Allow members to view member list</span>
              <input type="checkbox" [(ngModel)]="newGroupMembersList" name="newGroupMembersList" />
            </label>

            <div class="modal-actions">
              <button type="button" class="btn" (click)="newGroupOpen.set(false)">Cancel</button>
              <button
                id="btn-create-group-submit"
                type="submit"
                class="btn btn-primary"
                [disabled]="creatingGroup() || !newGroupName.trim()"
              >
                {{ creatingGroup() ? 'Creating...' : 'Create Group' }}
              </button>
            </div>
          </form>
        </div>
      </div>
    }

    @if (lightboxUrl(); as url) {
      <div class="modal-backdrop" (click)="lightboxUrl.set(null)">
        <div class="lightbox-wrap" (click)="$event.stopPropagation()">
          <img [src]="url" alt="Preview" class="lightbox-img" />
          <div class="lightbox-bar">
            <a [href]="url" target="_blank" rel="noopener noreferrer" class="btn btn-sm">Open Original</a>
            <button type="button" class="btn btn-sm btn-primary" (click)="lightboxUrl.set(null)">Close</button>
          </div>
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
    }

    .workspace {
      display: flex;
      width: 100%;
      height: 100%;
      overflow: hidden;
    }

    .thread-list-pane {
      width: 310px;
      flex-shrink: 0;
      display: flex;
      flex-direction: column;
      background: var(--bg-surface);
      border-right: 1px solid var(--border-subtle);
      height: 100%;
    }

    .list-header {
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: 14px 16px 10px;
    }

    .pane-title {
      margin: 0;
      font-size: 16.5px;
    }

    .list-search {
      padding: 0 12px 10px;
      border-bottom: 1px solid var(--border-subtle);
    }

    .thread-items {
      flex: 1;
      overflow-y: auto;
      padding: 8px;
      display: flex;
      flex-direction: column;
      gap: 4px;
    }

    .thread-item {
      width: 100%;
      display: flex;
      align-items: center;
      gap: 10px;
      padding: 10px;
      border: 1px solid transparent;
      border-radius: 10px;
      background: transparent;
      text-align: left;
      transition: background 0.14s ease, border-color 0.14s ease;
    }

    .thread-item:hover {
      background: var(--bg-surface-2);
    }

    .thread-item.active {
      background: var(--accent-soft);
      border-color: rgba(37, 99, 235, 0.25);
    }

    .thread-item-body {
      flex: 1;
      min-width: 0;
      display: flex;
      flex-direction: column;
      gap: 3px;
    }

    .thread-top,
    .thread-bottom {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
    }

    .thread-name {
      font-weight: 600;
      font-size: 13.5px;
    }

    .mini-icon {
      display: inline-flex;
      align-items: center;
      vertical-align: middle;
      margin-right: 4px;
      color: var(--accent);
    }

    .thread-time {
      font-size: 11px;
      color: var(--text-muted);
      flex-shrink: 0;
    }

    .thread-preview {
      font-size: 12.5px;
      color: var(--text-muted);
    }

    .chat-pane {
      flex: 1;
      min-width: 0;
      display: flex;
      flex-direction: column;
      height: 100%;
      background: var(--bg-app);
    }

    .chat-header {
      display: flex;
      align-items: center;
      gap: 10px;
      padding: 12px 16px;
      background: var(--bg-surface);
      border-bottom: 1px solid var(--border-subtle);
      flex-shrink: 0;
    }

    .mobile-back-btn {
      display: none;
    }

    .chat-header-info {
      flex: 1;
      min-width: 0;
    }

    .chat-title {
      font-weight: 700;
      font-size: 15px;
    }

    .chat-subtitle {
      font-size: 12px;
    }

    .chat-header-actions {
      display: flex;
      gap: 6px;
      flex-shrink: 0;
    }

    .message-list {
      flex: 1;
      overflow-y: auto;
      padding: 16px;
      display: flex;
      flex-direction: column;
      gap: 6px;
    }

    .history-bar {
      display: flex;
      justify-content: center;
      margin-bottom: 8px;
    }

    .composer-wrap {
      background: var(--bg-surface);
      border-top: 1px solid var(--border-subtle);
      padding: 10px 14px;
      display: flex;
      flex-direction: column;
      gap: 8px;
      flex-shrink: 0;
    }

    .reply-banner {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
      padding: 6px 10px;
      border-radius: 8px;
      background: var(--bg-surface-2);
      border-left: 3px solid var(--accent);
      font-size: 12.5px;
    }

    .composer-bar {
      display: flex;
      align-items: flex-end;
      gap: 8px;
    }

    .attach-btn {
      flex-shrink: 0;
      white-space: nowrap;
    }

    .composer-input {
      flex: 1;
      min-height: 38px;
      max-height: 120px;
      resize: none;
    }

    .full-empty {
      flex: 1;
    }

    .modal-actions {
      margin-top: 16px;
      display: flex;
      justify-content: flex-end;
      gap: 8px;
    }

    .lightbox-wrap {
      display: flex;
      flex-direction: column;
      align-items: center;
      gap: 12px;
      max-width: 92vw;
      max-height: 92vh;
    }

    .lightbox-img {
      max-width: 90vw;
      max-height: 80vh;
      border-radius: 10px;
      box-shadow: var(--shadow-md);
    }

    .lightbox-bar {
      display: flex;
      gap: 10px;
    }

    @media (max-width: 768px) {
      .thread-list-pane {
        width: 100%;
        border-right: none;
      }

      .workspace.has-active .thread-list-pane {
        display: none;
      }

      .workspace:not(.has-active) .chat-pane {
        display: none;
      }

      .mobile-back-btn {
        display: inline-flex;
      }

      .chat-header-actions .btn-ghost {
        display: none;
      }
    }
  `]
})
export class ConversationsPageComponent implements OnInit, OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);

  @ViewChild('messageScroll') private messageScroll?: ElementRef<HTMLDivElement>;

  readonly filterText = signal('');
  readonly drawerOpen = signal(false);
  readonly newGroupOpen = signal(false);
  readonly creatingGroup = signal(false);
  readonly uploadingFile = signal(false);
  readonly replyingTo = signal<MessageReplyTo | null>(null);
  readonly highlightedOffset = signal<number | null>(null);
  readonly lightboxUrl = signal<string | null>(null);

  draftText = '';
  newGroupName = '';
  newGroupDirectJoin = false;
  newGroupSearchable = true;
  newGroupSoftInvite = true;
  newGroupMembersSend = true;
  newGroupMembersList = true;

  private routeSub?: Subscription;
  private lastScrollCount = 0;

  readonly filteredThreads = computed(() => {
    const q = this.filterText().trim().toLowerCase();
    const list = this.store.threads();
    if (!q) return list;
    return list.filter(
      (t) =>
        t.name.toLowerCase().includes(q) ||
        (t.lastMessagePreview ?? '').toLowerCase().includes(q)
    );
  });

  constructor() {
    effect(() => {
      const totalVisible = this.store.activeMessages().length + this.store.activeOutbox().length;
      const tid = this.store.activeThreadId();
      if (tid !== null && totalVisible !== this.lastScrollCount) {
        this.lastScrollCount = totalVisible;
        queueMicrotask(() => this.scrollToBottom());
      }
    });
  }

  ngOnInit(): void {
    this.routeSub = this.route.paramMap.subscribe((params) => {
      const raw = params.get('threadId');
      const parsed = raw ? Number(raw) : null;
      const threadId = parsed !== null && Number.isFinite(parsed) && parsed > 0 ? parsed : null;
      this.replyingTo.set(null);
      this.drawerOpen.set(false);
      this.lastScrollCount = 0;
      void this.store.selectThread(threadId);
    });
  }

  ngOnDestroy(): void {
    this.routeSub?.unsubscribe();
  }

  async openThread(threadId: number): Promise<void> {
    await this.router.navigate(['/conversations', threadId]);
  }

  async closeActiveThread(): Promise<void> {
    await this.router.navigate(['/conversations']);
  }

  openNewGroupModal(): void {
    this.newGroupName = '';
    this.newGroupOpen.set(true);
  }

  async submitCreateGroup(event: Event): Promise<void> {
    event.preventDefault();
    const name = this.newGroupName.trim();
    if (!name) return;

    this.creatingGroup.set(true);
    try {
      const created = await this.api.createGroup({
        name,
        allowDirectJoinWithoutInvitation: this.newGroupDirectJoin,
        allowSearchByName: this.newGroupSearchable,
        allowMemberSoftInvitation: this.newGroupSoftInvite,
        allowMembersSendMessages: this.newGroupMembersSend,
        allowMembersEnlistAllMembers: this.newGroupMembersList
      });
      this.newGroupOpen.set(false);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', created.id]);
    } catch {
      this.store.showToast('Failed to create group.');
    } finally {
      this.creatingGroup.set(false);
    }
  }

  onComposerKeydown(event: KeyboardEvent, threadId: number): void {
    const enterSends = this.store.preferences()?.enableEnterToSendMessage ?? true;
    if (enterSends && event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      void this.sendText(threadId);
    }
  }

  async sendText(threadId: number): Promise<void> {
    const text = this.draftText.trim();
    if (!text) return;
    const reply = this.replyingTo() ?? undefined;
    this.draftText = '';
    this.replyingTo.set(null);
    const envelope = buildTextEnvelope(text, reply);
    await this.store.sendMessage(threadId, envelope);
  }

  async onAttachmentSelected(event: Event, threadId: number): Promise<void> {
    const inputEl = event.target as HTMLInputElement;
    const file = inputEl.files?.[0];
    inputEl.value = '';
    if (!file) return;

    const mime = (file.type || '').toLowerCase();
    let kind: 'image' | 'voice' | 'video' | 'file' = 'file';
    if (mime.startsWith('image/')) kind = 'image';
    else if (mime.startsWith('audio/')) kind = 'voice';
    else if (mime.startsWith('video/')) kind = 'video';

    this.uploadingFile.set(true);
    try {
      const grant = await this.api.getChatUploadToken(threadId, kind);
      const uploaded = await this.api.uploadFileToGrant(grant.uploadUrl, file);
      const reply = this.replyingTo() ?? undefined;
      this.replyingTo.set(null);

      let envelope: MessageEnvelopeV2;
      if (kind === 'image') {
        envelope = {
          version: 2,
          preview: `[Image] ${file.name}`,
          ...(reply ? { replyTo: reply } : {}),
          segments: [{ type: 'image', content: { file: uploaded.path, fileName: file.name, size: file.size, alt: file.name } }]
        };
      } else if (kind === 'voice') {
        envelope = {
          version: 2,
          preview: `[Audio] ${file.name}`,
          ...(reply ? { replyTo: reply } : {}),
          segments: [{ type: 'voice', content: { file: uploaded.path, fileName: file.name, size: file.size } }]
        };
      } else if (kind === 'video') {
        envelope = {
          version: 2,
          preview: `[Video] ${file.name}`,
          ...(reply ? { replyTo: reply } : {}),
          segments: [{ type: 'video', content: { file: uploaded.path, fileName: file.name, size: file.size } }]
        };
      } else {
        envelope = {
          version: 2,
          preview: `[File] ${file.name}`,
          ...(reply ? { replyTo: reply } : {}),
          segments: [{ type: 'file', content: { file: uploaded.path, fileName: file.name, size: file.size } }]
        };
      }

      await this.store.sendMessage(threadId, envelope);
    } catch {
      this.store.showToast('Failed to upload attachment.');
    } finally {
      this.uploadingFile.set(false);
    }
  }

  async togglePin(thread: ThreadSummary): Promise<void> {
    try {
      await this.api.updateMyThreadState(thread.id, { pinned: !thread.pinned });
      await this.store.refreshThreads();
    } catch {
      this.store.showToast('Unable to update pin state while offline.');
    }
  }

  async toggleMute(thread: ThreadSummary): Promise<void> {
    try {
      await this.api.updateMyThreadState(thread.id, { muted: !thread.muted });
      await this.store.refreshThreads();
    } catch {
      this.store.showToast('Unable to update mute state while offline.');
    }
  }

  setReply(reply: MessageReplyTo): void {
    this.replyingTo.set(reply);
  }

  scrollToOffset(offset: number): void {
    const container = this.messageScroll?.nativeElement;
    if (!container) return;
    const target = container.querySelector<HTMLElement>(`[data-offset="${offset}"]`);
    if (target) {
      target.scrollIntoView({ behavior: 'smooth', block: 'center' });
      this.highlightedOffset.set(offset);
      setTimeout(() => {
        if (this.highlightedOffset() === offset) {
          this.highlightedOffset.set(null);
        }
      }, 1800);
    }
  }

  async startDirectWith(userId: string): Promise<void> {
    try {
      const dm = await this.api.createOrGetDirect(userId);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', dm.id]);
    } catch {
      this.store.showToast('Unable to start direct message.');
    }
  }

  async acceptInviteFromCard(token: string): Promise<void> {
    try {
      const joined = await this.api.completeSoftInvite(token);
      await this.store.refreshThreads();
      this.store.showToast(`Joined ${joined.name}.`);
      await this.router.navigate(['/conversations', joined.id]);
    } catch {
      this.store.showToast('This group invitation is invalid, expired, or not intended for your account.');
    }
  }

  async onThreadRemoved(): Promise<void> {
    this.drawerOpen.set(false);
    await this.router.navigate(['/conversations']);
  }

  formatShortTime(iso: string | null): string {
    if (!iso) return '';
    try {
      const d = new Date(iso);
      const now = new Date();
      if (d.toDateString() === now.toDateString()) {
        return d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
      }
      return d.toLocaleDateString([], { month: 'short', day: 'numeric' });
    } catch {
      return '';
    }
  }

  private scrollToBottom(): void {
    const el = this.messageScroll?.nativeElement;
    if (el) {
      el.scrollTop = el.scrollHeight;
    }
  }
}
