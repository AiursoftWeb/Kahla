import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { getCurrentLocale, t } from '../../core/i18n/i18n';
import { ChatMessageCommit, OutboxCommit } from '../../core/models/api.models';
import {
  ImageSegmentContent,
  MessageEnvelopeV2,
  MessageReplyTo,
  ThreadInvitationContent,
  VideoSegmentContent,
  decodeMessageEnvelope,
  formatBytes
} from '../../core/protocol/message-protocol';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { formatInviteRemaining } from '../../core/utils/invite-utils';
import { MediaDisplayBox, computeMediaDisplayBox, isSingleEmoji } from '../../core/utils/kahla-utils';

interface TextChunk {
  kind: 'text' | 'link' | 'mention';
  value: string;
}

@Component({
  selector: 'kahla-message-bubble',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './message-bubble.component.html',
  styleUrl: './message-bubble.component.css'
})
export class MessageBubbleComponent {
  private readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly commit = input<ChatMessageCommit | null>(null);
  readonly outbox = input<OutboxCommit | null>(null);
  readonly grouped = input<boolean>(false);
  readonly isLastInGroup = input<boolean>(true);
  readonly isGroupChat = input<boolean>(false);
  readonly highlighted = input<boolean>(false);
  readonly mobileActionsOpen = input<boolean>(false);
  readonly acceptingInviteTokens = input<ReadonlySet<string>>(new Set());

  readonly toggleMobileActions = output<number>();
  readonly replyToMessage = output<MessageReplyTo>();
  readonly forwardMessage = output<ChatMessageCommit>();
  readonly jumpToOffset = output<number>();
  readonly openLightbox = output<string>();
  readonly retryOutbox = output<string>();
  readonly discardOutbox = output<string>();
  readonly startDirectUser = output<string>();
  readonly viewUserProfile = output<string>();
  readonly openThread = output<number>();
  readonly acceptInviteToken = output<{ token: string; threadId?: number }>();
  readonly mentionSender = output<{ id: string; name: string }>();
  readonly mediaSettled = output<void>();

  readonly avatarMenuOpen = signal(false);
  private readonly loadedMediaKeys = signal<ReadonlySet<string>>(new Set());
  private readonly probedDimensions = signal<Readonly<Record<string, { width: number; height: number }>>>({});

  readonly senderId = computed(() => {
    const c = this.commit();
    if (c) return c.senderId;
    return this.store.session()?.id ?? '';
  });

  readonly isMine = computed(() => {
    if (this.outbox()) return true;
    const c = this.commit();
    const me = this.store.session()?.id;
    return !!c && !!me && c.senderId === me;
  });

  readonly isSenderDeleted = computed(() => Boolean(this.commit()?.senderDeleted));

  readonly senderName = computed(() => {
    const c = this.commit();
    if (c) return c.senderDisplayName;
    return this.store.session()?.displayName || t('common.you', 'You');
  });

  readonly senderAvatar = computed(() => {
    const c = this.commit();
    if (c) return c.senderAvatarUrl || '/images/default-avatar.jpg';
    return this.store.session()?.avatarUrl || '/images/default-avatar.jpg';
  });

  readonly envelope = computed<MessageEnvelopeV2>(() => {
    const c = this.commit();
    if (c) return decodeMessageEnvelope(c.content, c.preview);
    const o = this.outbox();
    if (o) return decodeMessageEnvelope(o.content, o.preview);
    return { version: 2, preview: '', segments: [] };
  });

  readonly textChunksByIndex = computed<TextChunk[][]>(() =>
    this.envelope().segments.map((seg) =>
      seg.type === 'text' ? this.splitTextChunks(seg.content) : []
    )
  );

  readonly singleEmoji = computed(() => {
    const env = this.envelope();
    if (env.replyTo || env.segments.length !== 1) return false;
    const seg = env.segments[0];
    return seg.type === 'text' && isSingleEmoji(seg.content);
  });

  readonly isStandaloneCard = computed(() => {
    const env = this.envelope();
    if (env.replyTo || env.segments.length !== 1) return false;
    const type = env.segments[0].type;
    return type === 'thread-invitation' || type === 'contact-card';
  });

  readonly canForward = computed(() => {
    return !this.envelope().segments.some((s) => s.type === 'thread-invitation');
  });

  parseThreadId(id: number | string): number | null {
    const num = typeof id === 'number' ? id : Number(id);
    return Number.isInteger(num) && num > 0 ? num : null;
  }

  isJoinedThread(id: number | string): boolean {
    const tid = this.parseThreadId(id);
    return tid !== null && this.store.joinedThreadIds().has(tid);
  }

  getInviteMeta(expiresAt?: string): { expired: boolean; label: string } {
    return formatInviteRemaining(expiresAt);
  }

  getInviteSubtitle(content: ThreadInvitationContent): string {
    const parts: string[] = [];
    if (typeof content.memberCount === 'number' && content.memberCount > 0) {
      parts.push(
        content.memberCount === 1
          ? t('common.memberCount', '{0} member', content.memberCount)
          : t('common.membersCount', '{0} members', content.memberCount)
      );
    }
    if (content.inviterName?.trim()) {
      parts.push(t('invite.invitedBy', 'Invited by {0}', content.inviterName.trim()));
    }
    return parts.length > 0 ? parts.join(' · ') : t('bubble.tapToJoin', 'Tap below to join this group');
  }

  emitOpenThread(id: number | string): void {
    const tid = this.parseThreadId(id);
    if (tid !== null) {
      this.openThread.emit(tid);
    }
  }

  emitAcceptInvite(content: ThreadInvitationContent): void {
    const tid = this.parseThreadId(content.id);
    this.acceptInviteToken.emit({
      token: content.token,
      ...(tid !== null ? { threadId: tid } : {})
    });
  }

  readonly copyableText = computed(() => {
    const texts = this.envelope().segments
      .filter((s): s is { type: 'text'; content: string } => s.type === 'text' && !!s.content)
      .map((s) => s.content);
    if (texts.length > 0) {
      return texts.join('\n');
    }
    return this.commit()?.preview?.trim() || '';
  });

  async copyMessage(): Promise<void> {
    const text = this.copyableText();
    if (!text) return;
    try {
      if (navigator.clipboard?.writeText) {
        await navigator.clipboard.writeText(text);
      } else {
        const ta = document.createElement('textarea');
        ta.value = text;
        ta.style.position = 'fixed';
        ta.style.opacity = '0';
        document.body.appendChild(ta);
        ta.select();
        document.execCommand('copy');
        document.body.removeChild(ta);
      }
      this.store.showToast(t('bubble.copiedToast', 'Copied to clipboard'));
    } catch {
      this.store.showToast(t('bubble.copyFailedToast', 'Unable to copy text'));
    }
  }

  readonly formattedTime = computed(() => {
    const iso = this.commit()?.sendTime || this.outbox()?.createdAt;
    if (!iso) return '';
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    return d.toLocaleTimeString(getCurrentLocale(), { hour: 'numeric', minute: '2-digit' });
  });

  toggleAvatarMenu(event: Event): void {
    event.stopPropagation();
    if (this.isSenderDeleted()) {
      return;
    }
    if (!this.isMine() && this.senderId()) {
      if (!this.isGroupChat()) {
        this.viewUserProfile.emit(this.senderId());
        return;
      }
      this.avatarMenuOpen.update((v) => !v);
    }
  }

  onViewProfileClick(): void {
    this.avatarMenuOpen.set(false);
    this.viewUserProfile.emit(this.senderId());
  }

  onBubbleTap(event: Event): void {
    const c = this.commit();
    if (!c) return;
    const target = event.target as HTMLElement | null;
    if (target?.closest('a, button, audio, video, input, textarea')) {
      return;
    }
    event.stopPropagation();
    this.toggleMobileActions.emit(c.offset);
  }

  onMentionClick(): void {
    this.avatarMenuOpen.set(false);
    this.mentionSender.emit({ id: this.senderId(), name: this.senderName() });
  }

  onDirectClick(): void {
    this.avatarMenuOpen.set(false);
    this.startDirectUser.emit(this.senderId());
  }

  resolveSignedUrl(logicalPath: string): string | null {
    return this.store.getSignedUrl(logicalPath);
  }

  isMediaExpired(logicalPath: string): boolean {
    return this.store.isMediaExpired(logicalPath);
  }

  isMediaLoaded(logicalPath: string): boolean {
    return this.loadedMediaKeys().has(logicalPath);
  }

  getImageBox(content: ImageSegmentContent): MediaDisplayBox {
    if (content.width && content.height) {
      return computeMediaDisplayBox(content.width, content.height, 440, 320);
    }
    const probed = this.probedDimensions()[content.file];
    if (probed) {
      return computeMediaDisplayBox(probed.width, probed.height, 440, 320);
    }
    return computeMediaDisplayBox(undefined, undefined, 440, 320, 260, 195);
  }

  getVideoBox(content: VideoSegmentContent): MediaDisplayBox {
    if (content.width && content.height) {
      return computeMediaDisplayBox(content.width, content.height, 420, 280);
    }
    const probed = this.probedDimensions()[content.file];
    if (probed) {
      return computeMediaDisplayBox(probed.width, probed.height, 420, 280);
    }
    return computeMediaDisplayBox(undefined, undefined, 420, 280, 320, 180);
  }

  onImageLoaded(content: ImageSegmentContent, event: Event): void {
    const key = content.file;
    if (!this.loadedMediaKeys().has(key)) {
      const next = new Set(this.loadedMediaKeys());
      next.add(key);
      this.loadedMediaKeys.set(next);
    }
    if (!(content.width && content.height)) {
      const img = event.target as HTMLImageElement | null;
      if (img && img.naturalWidth > 0 && img.naturalHeight > 0) {
        this.probedDimensions.update((cur) => ({
          ...cur,
          [key]: { width: img.naturalWidth, height: img.naturalHeight }
        }));
        this.mediaSettled.emit();
      }
    }
  }

  onVideoMetadataLoaded(content: VideoSegmentContent, event: Event): void {
    if (!(content.width && content.height)) {
      const video = event.target as HTMLVideoElement | null;
      if (video && video.videoWidth > 0 && video.videoHeight > 0) {
        this.probedDimensions.update((cur) => ({
          ...cur,
          [content.file]: { width: video.videoWidth, height: video.videoHeight }
        }));
        this.mediaSettled.emit();
      }
    }
  }

  onMediaError(logicalPath: string): void {
    if (!this.loadedMediaKeys().has(logicalPath)) {
      const next = new Set(this.loadedMediaKeys());
      next.add(logicalPath);
      this.loadedMediaKeys.set(next);
    }
  }

  appendWidthParam(url: string, width: number): string {
    return url.includes('?') ? `${url}&w=${width}` : `${url}?w=${width}`;
  }

  formatFileSize(bytes?: number): string {
    return formatBytes(bytes);
  }

  emitReply(commit: ChatMessageCommit): void {
    this.replyToMessage.emit({
      offset: commit.offset,
      senderId: commit.senderId,
      senderName: commit.senderDisplayName,
      preview: commit.preview || 'Message'
    });
  }

  splitTextChunks(text: string): TextChunk[] {
    if (!text) return [];
    const chunks: TextChunk[] = [];
    const pattern = /(https?:\/\/[^\s<>"']+|@[^\s@,;:!?()[\]{}]{1,32})/g;
    let lastIndex = 0;
    let match: RegExpExecArray | null;
    while ((match = pattern.exec(text)) !== null) {
      if (match.index > lastIndex) {
        chunks.push({ kind: 'text', value: text.slice(lastIndex, match.index) });
      }
      const token = match[0];
      if (token.startsWith('http://') || token.startsWith('https://')) {
        chunks.push({ kind: 'link', value: token });
      } else {
        chunks.push({ kind: 'mention', value: token });
      }
      lastIndex = match.index + token.length;
    }
    if (lastIndex < text.length) {
      chunks.push({ kind: 'text', value: text.slice(lastIndex) });
    }
    return chunks;
  }
}
