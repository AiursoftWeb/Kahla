import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  HostListener,
  OnDestroy,
  OnInit,
  ViewChild,
  computed,
  effect,
  inject,
  signal
} from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { getCurrentLocale, t } from '../../core/i18n/i18n';
import { ChatMessageCommit, ThreadMember, ThreadSummary, USER_THREAD_ROLE } from '../../core/models/api.models';
import { MessageReplyTo } from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { extractDroppedFiles } from '../../core/utils/kahla-utils';
import { InvitePeopleModalComponent } from '../../shared/invite-people-modal.component';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';
import { ChatComposerComponent } from './chat-composer.component';
import { ChatSearchBarComponent } from './chat-search-bar.component';
import { ChatWelcomeComponent } from './chat-welcome.component';
import { ForwardModalComponent } from './forward-modal.component';
import { ImageLightboxComponent } from './image-lightbox.component';
import { MessageBubbleComponent } from './message-bubble.component';
import { ThreadDrawerComponent } from './thread-drawer.component';

interface RenderedMessageItem {
  commit: ChatMessageCommit;
  dateDividerLabel: string | null;
  showLastRead: boolean;
  grouped: boolean;
  isLastInGroup: boolean;
}

@Component({
  selector: 'kahla-conversations-page',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    MessageBubbleComponent,
    ThreadDrawerComponent,
    KahlaThreadAvatarComponent,
    InvitePeopleModalComponent,
    ChatSearchBarComponent,
    ChatComposerComponent,
    ChatWelcomeComponent,
    ForwardModalComponent,
    ImageLightboxComponent
  ],
  templateUrl: './conversations-page.component.html',
  styleUrl: './conversations-page.component.css'
})
export class ConversationsPageComponent implements OnInit, OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  @ViewChild('messageScroll') private messageScroll?: ElementRef<HTMLDivElement>;
  @ViewChild('composer') private composer?: ChatComposerComponent;

  readonly drawerOpen = signal(false);
  readonly headerMenuOpen = signal(false);
  readonly searchOpen = signal(false);
  readonly replyingTo = signal<MessageReplyTo | null>(null);
  readonly highlightedOffset = signal<number | null>(null);
  readonly selectedMessageOffset = signal<number | null>(null);
  readonly lightboxUrl = signal<string | null>(null);
  readonly forwardCommit = signal<ChatMessageCommit | null>(null);
  readonly inviteModalOpen = signal(false);
  readonly inviteModalMemberIds = signal<ReadonlySet<string>>(new Set());
  readonly acceptingInviteTokens = signal<ReadonlySet<string>>(new Set());
  readonly showScrollDown = signal(false);
  readonly hasNewBelow = signal(false);
  readonly dragActive = signal(false);
  readonly threadMembers = signal<ThreadMember[]>([]);

  private routeSub?: Subscription;
  private scrollRafId: number | null = null;
  private lastMessageCount = 0;
  private lastThreadId: number | null = null;
  private lastViewportHeight = 0;
  private stickToBottom = true;

  readonly headerSubtitle = computed<string | null>(() => {
    const active = this.store.activeThread();
    if (!active) return null;
    const typing = this.store.typingByThread()[active.id] ?? [];
    if (typing.length === 1) {
      return t('chat.isTyping', '{0} is typing...', typing[0].displayName);
    }
    if (typing.length >= 2) {
      return t('chat.areTyping', '{0} are typing...', typing.map((x) => x.displayName).slice(0, 2).join(', '));
    }
    if (active.isDirectMessage) {
      return this.store.isPeerOnline(active) ? t('presence.online', 'Online') : t('presence.offline', 'Offline');
    }
    return null;
  });

  readonly renderedMessages = computed<RenderedMessageItem[]>(() => {
    const list = this.store.activeMessages();
    if (list.length === 0) return [];
    const tid = this.store.activeThreadId();
    const cutoff = tid !== null ? this.store.lastReadCutoff()[tid] : undefined;
    const hasCutoff = typeof cutoff === 'number' && cutoff > 0;

    const now = new Date();
    const todayKey = now.getFullYear() * 10000 + now.getMonth() * 100 + now.getDate();
    const yesterday = new Date(now);
    yesterday.setDate(now.getDate() - 1);
    const yesterdayKey = yesterday.getFullYear() * 10000 + yesterday.getMonth() * 100 + yesterday.getDate();

    const rows: RenderedMessageItem[] = new Array(list.length);
    let prevSenderId = '';
    let prevDayKey = -1;
    let prevTimeMs = NaN;

    for (let i = 0; i < list.length; i++) {
      const msg = list[i];
      const d = new Date(msg.sendTime);
      const timeMs = d.getTime();
      const validTime = !Number.isNaN(timeMs);
      const dayKey = validTime ? d.getFullYear() * 10000 + d.getMonth() * 100 + d.getDate() : -2 - i;

      let dateDividerLabel: string | null = null;
      if (i === 0 || dayKey !== prevDayKey) {
        if (!validTime) {
          dateDividerLabel = null;
        } else if (dayKey === todayKey) {
          dateDividerLabel = t('date.today', 'Today');
        } else if (dayKey === yesterdayKey) {
          dateDividerLabel = t('date.yesterday', 'Yesterday');
        } else {
          dateDividerLabel = d.toLocaleDateString(getCurrentLocale(), { year: 'numeric', month: 'short', day: 'numeric' });
        }
      }

      const grouped =
        i > 0 &&
        prevSenderId === msg.senderId &&
        validTime &&
        !Number.isNaN(prevTimeMs) &&
        dayKey === prevDayKey &&
        timeMs - prevTimeMs < 60_000;

      if (grouped) {
        rows[i - 1].isLastInGroup = false;
      }

      rows[i] = {
        commit: msg,
        dateDividerLabel,
        showLastRead: hasCutoff && msg.offset === cutoff,
        grouped,
        isLastInGroup: true
      };

      prevSenderId = msg.senderId;
      prevDayKey = dayKey;
      prevTimeMs = timeMs;
    }

    return rows;
  });

  constructor() {
    effect(() => {
      const tid = this.store.activeThreadId();
      const count = this.store.activeMessages().length + this.store.activeOutbox().length;
      if (tid !== this.lastThreadId) {
        this.lastThreadId = tid;
        this.lastMessageCount = count;
        this.stickToBottom = true;
        this.hasNewBelow.set(false);
        this.showScrollDown.set(false);
        this.selectedMessageOffset.set(null);
        this.inviteModalOpen.set(false);
        this.searchOpen.set(false);
        queueMicrotask(() => {
          this.composer?.resizeInput();
          this.scrollToBottom(false);
        });
        return;
      }

      if (count > this.lastMessageCount) {
        const added = count - this.lastMessageCount;
        this.lastMessageCount = count;
        if (this.stickToBottom) {
          queueMicrotask(() => this.scrollToBottom(added === 1));
        } else {
          this.hasNewBelow.set(true);
        }
      } else {
        this.lastMessageCount = count;
      }
    });

    effect(() => {
      const h = this.store.viewportHeight();
      const prev = this.lastViewportHeight;
      this.lastViewportHeight = h;
      if (h > 0 && prev > 0 && h < prev && this.stickToBottom) {
        queueMicrotask(() => this.scrollToBottom(false));
      }
    });
  }

  @HostListener('document:click')
  onDocumentClick(): void {
    if (this.headerMenuOpen()) {
      this.headerMenuOpen.set(false);
    }
    if (this.selectedMessageOffset() !== null) {
      this.selectedMessageOffset.set(null);
    }
  }

  @HostListener('document:keydown', ['$event'])
  onDocumentKeydown(event: KeyboardEvent): void {
    if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'f' && this.store.activeThread()) {
      event.preventDefault();
      this.openSearchBar();
      return;
    }
    if (event.key !== 'Escape') {
      return;
    }
    if (this.lightboxUrl()) {
      this.lightboxUrl.set(null);
    } else if (this.inviteModalOpen()) {
      this.inviteModalOpen.set(false);
    } else if (this.forwardCommit()) {
      this.forwardCommit.set(null);
    } else if (this.searchOpen()) {
      this.searchOpen.set(false);
    } else if (this.drawerOpen()) {
      this.drawerOpen.set(false);
    } else {
      this.closeFloatingPopovers();
    }
  }

  ngOnInit(): void {
    this.routeSub = this.route.paramMap.subscribe((params) => {
      const idStr = params.get('threadId');
      this.closeFloatingPopovers();
      if (idStr) {
        const id = Number(idStr);
        if (Number.isInteger(id) && id > 0) {
          void this.store.selectThread(id);
          void this.loadMembersForMentions(id);
          return;
        }
      }
      this.threadMembers.set([]);
      void this.store.selectThread(null);
    });
  }

  ngOnDestroy(): void {
    this.routeSub?.unsubscribe();
    if (typeof window !== 'undefined' && this.scrollRafId !== null) {
      window.cancelAnimationFrame(this.scrollRafId);
      this.scrollRafId = null;
    }
  }

  private async loadMembersForMentions(threadId: number): Promise<void> {
    if (typeof navigator !== 'undefined' && navigator.onLine === false) {
      return;
    }
    if (this.store.connectionState() === 'offline') {
      return;
    }
    try {
      const res = await this.api.getThreadMembers(threadId);
      if (this.store.activeThreadId() === threadId) {
        this.threadMembers.set(res.items ?? []);
      }
    } catch {
      this.threadMembers.set([]);
    }
  }

  openSearchBar(): void {
    this.headerMenuOpen.set(false);
    this.searchOpen.set(true);
  }

  async onSearchHitClick(offset: number): Promise<void> {
    this.searchOpen.set(false);
    await this.scrollToOffset(offset);
  }

  toggleHeaderMenu(event: Event): void {
    event.stopPropagation();
    this.composer?.closePopovers();
    this.headerMenuOpen.update((v) => !v);
  }

  openDrawerFromMenu(): void {
    this.headerMenuOpen.set(false);
    this.drawerOpen.update((v) => !v);
  }

  closeActiveThread(): void {
    this.drawerOpen.set(false);
    this.closeFloatingPopovers();
    void this.router.navigate(['/conversations']);
  }

  closeFloatingPopovers(): void {
    this.composer?.closePopovers();
    this.headerMenuOpen.set(false);
    this.selectedMessageOffset.set(null);
  }

  onComposerMessageSent(): void {
    this.headerMenuOpen.set(false);
    this.selectedMessageOffset.set(null);
    this.stickToBottom = true;
  }

  toggleMessageActions(offset: number): void {
    this.selectedMessageOffset.update((cur) => (cur === offset ? null : offset));
  }

  onThreadRemoved(): void {
    this.drawerOpen.set(false);
    void this.router.navigate(['/conversations']);
  }

  onMessageScroll(): void {
    if (typeof window === 'undefined' || this.scrollRafId !== null) {
      return;
    }
    this.scrollRafId = window.requestAnimationFrame(() => {
      this.scrollRafId = null;
      const el = this.messageScroll?.nativeElement;
      if (!el) return;
      const distFromBottom = el.scrollHeight - el.scrollTop - el.clientHeight;
      this.stickToBottom = distFromBottom < 140;
      this.showScrollDown.set(distFromBottom > 180);
      if (this.stickToBottom) {
        this.hasNewBelow.set(false);
      }
      if (this.selectedMessageOffset() !== null) {
        this.selectedMessageOffset.set(null);
      }
    });
  }

  onMediaSettled(): void {
    if (this.stickToBottom) {
      queueMicrotask(() => this.scrollToBottom(false));
    }
  }

  scrollToBottom(smooth: boolean): void {
    const el = this.messageScroll?.nativeElement;
    if (!el) return;
    this.stickToBottom = true;
    this.hasNewBelow.set(false);
    this.showScrollDown.set(false);
    if (smooth && typeof el.scrollTo === 'function') {
      el.scrollTo({ top: el.scrollHeight, behavior: 'smooth' });
    } else {
      el.scrollTop = el.scrollHeight;
    }
  }

  async scrollToOffset(offset: number): Promise<void> {
    if (!Number.isInteger(offset) || offset < 0) {
      return;
    }
    const tid = this.store.activeThreadId();
    if (tid !== null) {
      const ok = await this.store.ensureOffsetLoaded(tid, offset);
      if (!ok) {
        this.store.showToast(t('chat.messageNotLoaded', 'That message is not loaded yet — click "Load earlier messages".'));
        return;
      }
      await new Promise((r) => setTimeout(r, 30));
    }
    const el = this.messageScroll?.nativeElement?.querySelector(`[data-offset="${offset}"]`);
    if (!el) {
      this.store.showToast(t('chat.messageNotLoaded', 'That message is not loaded yet — click "Load earlier messages".'));
      return;
    }
    el.scrollIntoView({ behavior: 'smooth', block: 'center' });
    this.highlightedOffset.set(offset);
    setTimeout(() => {
      if (this.highlightedOffset() === offset) {
        this.highlightedOffset.set(null);
      }
    }, 1800);
  }

  setReply(reply: MessageReplyTo): void {
    this.selectedMessageOffset.set(null);
    this.replyingTo.set(reply);
    this.composer?.focusInput();
  }

  openForwardModal(commit: ChatMessageCommit): void {
    this.selectedMessageOffset.set(null);
    this.forwardCommit.set(commit);
  }

  insertMention(userId: string, displayName: string): void {
    this.composer?.insertMention(userId, displayName);
  }

  onDragOver(event: DragEvent): void {
    if (!this.store.activeThread()) return;
    event.preventDefault();
    this.dragActive.set(true);
  }

  onDragLeave(event: DragEvent): void {
    if (event.currentTarget === event.target) {
      this.dragActive.set(false);
    }
  }

  async onDrop(event: DragEvent): Promise<void> {
    event.preventDefault();
    this.dragActive.set(false);
    const tid = this.store.activeThreadId();
    if (!tid) return;
    const files = await extractDroppedFiles(event.dataTransfer?.items);
    if (files.length > 0) {
      await this.composer?.uploadFiles(tid, files);
    }
  }

  async togglePin(threadId: number, current: boolean): Promise<void> {
    try {
      await this.api.updateMyThreadState(threadId, { pinned: !current });
      await this.store.refreshThreads();
    } catch {
      this.store.showToast(t('chat.pinFailed', 'Failed to update pin status.'));
    }
  }

  async toggleMute(threadId: number, current: boolean): Promise<void> {
    try {
      await this.api.updateMyThreadState(threadId, { muted: !current });
      await this.store.refreshThreads();
    } catch {
      this.store.showToast(t('chat.muteFailed', 'Failed to update mute status.'));
    }
  }

  async startDirectWith(userId: string): Promise<void> {
    try {
      const detail = await this.api.createOrGetDirect(userId);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      this.store.showToast(t('chat.directWithUserFailed', 'Unable to start direct message with this user.'));
    }
  }

  canInviteActive(th: ThreadSummary): boolean {
    const me = this.store.session()?.id;
    return !th.isDirectMessage && !th.banned && (th.ownerUserId === me || th.myRole === USER_THREAD_ROLE.Admin || !!th.allowMemberSoftInvitation);
  }

  async openInvitePeopleModal(threadId: number): Promise<void> {
    this.inviteModalMemberIds.set(new Set());
    this.inviteModalOpen.set(true);
    try {
      const m = await this.api.getThreadMembers(threadId);
      this.inviteModalMemberIds.set(new Set((m.items ?? []).map((x) => x.user.id)));
    } catch {
      // Member list may be hidden by group settings; server still validates duplicate membership.
    }
  }

  openThread(threadId: number): void {
    void this.router.navigate(['/conversations', threadId]);
  }

  openUserProfile(userId: string): void {
    this.drawerOpen.set(false);
    const activeId = this.store.activeThreadId();
    const returnTo = activeId ? `/conversations/${activeId}` : '/conversations';
    void this.router.navigate(['/user', userId], { state: { returnTo } });
  }

  async acceptInviteFromCard(payload: { token: string; threadId?: number }): Promise<void> {
    if (payload.threadId && this.store.threads().some((th) => th.id === payload.threadId)) {
      await this.router.navigate(['/conversations', payload.threadId]);
      return;
    }

    const next = new Set(this.acceptingInviteTokens());
    next.add(payload.token);
    this.acceptingInviteTokens.set(next);
    try {
      const detail = await this.api.completeSoftInvite(payload.token);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', detail.id]);
      this.store.showToast(t('toast.joinedGroup', 'Joined {0}.', detail.name));
    } catch {
      await this.store.refreshThreads();
      if (payload.threadId && this.store.threads().some((th) => th.id === payload.threadId)) {
        await this.router.navigate(['/conversations', payload.threadId]);
        return;
      }
      this.store.showToast(t('toast.inviteInvalid', 'This invitation is no longer valid or has expired.'));
    } finally {
      const after = new Set(this.acceptingInviteTokens());
      after.delete(payload.token);
      this.acceptingInviteTokens.set(after);
    }
  }
}
