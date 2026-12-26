import { Component, computed, inject, input, output, signal } from '@angular/core';
import { ChatMessageCommit, OutboxCommit } from '../../core/models/api.models';
import {
  MessageEnvelopeV2,
  MessageReplyTo,
  decodeMessageEnvelope,
  formatBytes
} from '../../core/protocol/message-protocol';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { isSingleEmoji } from '../../core/utils/kahla-utils';

interface TextChunk {
  kind: 'text' | 'link' | 'mention';
  value: string;
}

@Component({
  selector: 'kahla-message-bubble',
  standalone: true,
  template: `
    <div
      class="bubble-row"
      [class.mine]="isMine()"
      [class.grouped]="grouped()"
      [class.highlighted]="highlighted()"
      [attr.data-offset]="commit()?.offset ?? null"
      [attr.data-outbox-id]="outbox()?.id ?? null"
      [attr.data-status]="outbox()?.status ?? 'confirmed'"
    >
      <div class="avatar-gutter">
        @if (!grouped()) {
          <button
            type="button"
            class="avatar-btn"
            [title]="senderName()"
            (click)="toggleAvatarMenu($event)"
          >
            <img [src]="senderAvatar()" [alt]="senderName()" class="msg-avatar" />
          </button>

          @if (avatarMenuOpen() && !isMine() && senderId()) {
            <div class="avatar-menu" (click)="$event.stopPropagation()">
              <button type="button" class="avatar-menu-item" (click)="onMentionClick()">
                Mention &#64;{{ senderName() }}
              </button>
              <button type="button" class="avatar-menu-item" (click)="onDirectClick()">
                Direct Message
              </button>
            </div>
          }
        }
      </div>

      <div class="bubble-col">
        @if (!grouped()) {
          <div class="bubble-meta">
            @if (!isMine()) {
              <span class="sender-name">{{ senderName() }}</span>
            }
            <span class="msg-time">{{ formattedTime() }}</span>
            @if (outbox(); as o) {
              <span class="outbox-tag" [attr.data-status]="o.status">
                @switch (o.status) {
                  @case ('pending') { Queued offline }
                  @case ('sending') { Sending... }
                  @case ('failed') { Failed }
                }
              </span>
            }
          </div>
        }

        <div
          class="bubble-card"
          [class.mine]="isMine()"
          [class.pending]="!!outbox()"
          [class.grouped]="grouped()"
          [class.single-emoji]="singleEmoji()"
        >
          @if (envelope().replyTo; as reply) {
            <button
              type="button"
              class="reply-quote"
              (click)="jumpToOffset.emit(reply.offset)"
            >
              <span class="reply-author">{{ reply.senderName || 'Message' }} #{{ reply.offset }}</span>
              <span class="reply-preview truncate">{{ reply.preview }}</span>
            </button>
          }

          @for (seg of envelope().segments; track $index) {
            @switch (seg.type) {
              @case ('text') {
                <div class="seg-text" [class.emoji-big]="singleEmoji()">
                  @for (chunk of splitTextChunks(seg.content); track $index) {
                    @if (chunk.kind === 'link') {
                      <a [href]="chunk.value" target="_blank" rel="noopener noreferrer" class="msg-link">
                        {{ chunk.value }}
                      </a>
                    } @else if (chunk.kind === 'mention') {
                      <span class="mention-pill">{{ chunk.value }}</span>
                    } @else {
                      <span>{{ chunk.value }}</span>
                    }
                  }
                </div>
              }

              @case ('image') {
                @if (resolveSignedUrl(seg.content.file); as imgUrl) {
                  <button
                    type="button"
                    class="image-btn"
                    (click)="openLightbox.emit(imgUrl)"
                  >
                    <img
                      class="seg-image"
                      [src]="appendWidthParam(imgUrl, 512)"
                      [alt]="seg.content.alt || seg.content.fileName || 'Image'"
                      loading="lazy"
                    />
                  </button>
                } @else {
                  <div class="media-placeholder">Image attachment ({{ seg.content.fileName || 'loading...' }})</div>
                }
              }

              @case ('voice') {
                <div class="voice-card">
                  <div class="media-label">
                    <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 2a3 3 0 0 0-3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3Z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="22"/></svg>
                    <span>{{ seg.content.fileName || 'Voice message' }}</span>
                  </div>
                  @if (resolveSignedUrl(seg.content.file); as audioUrl) {
                    <audio controls preload="metadata" [src]="audioUrl" class="seg-audio"></audio>
                  } @else {
                    <div class="media-placeholder">Audio unavailable offline</div>
                  }
                </div>
              }

              @case ('video') {
                <div class="media-card">
                  @if (resolveSignedUrl(seg.content.file); as videoUrl) {
                    <video controls preload="metadata" [src]="videoUrl" class="seg-video"></video>
                  } @else {
                    <div class="media-placeholder">Video unavailable offline ({{ seg.content.fileName || 'video' }})</div>
                  }
                </div>
              }

              @case ('file') {
                <div class="file-card">
                  <div class="file-icon" aria-hidden="true">
                    <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/></svg>
                  </div>
                  <div class="file-info">
                    <div class="file-name truncate">{{ seg.content.fileName || seg.content.alt || 'Attachment' }}</div>
                    @if (seg.content.size) {
                      <div class="file-size">{{ formatFileSize(seg.content.size) }}</div>
                    }
                  </div>
                  @if (resolveSignedUrl(seg.content.file); as fileUrl) {
                    <a
                      [href]="fileUrl"
                      target="_blank"
                      rel="noopener noreferrer"
                      class="file-download-btn"
                      [attr.download]="seg.content.fileName || null"
                    >
                      Download
                    </a>
                  } @else {
                    <span class="file-size">Signing...</span>
                  }
                </div>
              }

              @case ('contact-card') {
                <div class="rich-card">
                  <img [src]="seg.content.avatar || '/logo.svg'" [alt]="seg.content.name" class="avatar avatar-sm" />
                  <div class="file-info">
                    <div class="file-name truncate">{{ seg.content.name }}</div>
                    <div class="file-size">Contact card</div>
                  </div>
                  <button
                    type="button"
                    class="btn btn-sm btn-primary"
                    (click)="startDirectUser.emit(seg.content.userid)"
                  >
                    Message
                  </button>
                </div>
              }

              @case ('thread-invitation') {
                <div class="rich-card">
                  <img [src]="seg.content.avatar || '/logo.svg'" [alt]="seg.content.name" class="avatar avatar-sm" />
                  <div class="file-info">
                    <div class="file-name truncate">{{ seg.content.name }}</div>
                    <div class="file-size">Group soft invitation</div>
                  </div>
                  <button
                    type="button"
                    class="btn btn-sm btn-primary"
                    (click)="acceptInviteToken.emit(seg.content.token)"
                  >
                    Accept &amp; Join
                  </button>
                </div>
              }

              @default {
                <div class="media-placeholder">{{ seg.fallbackText }}</div>
              }
            }
          }
        </div>

        <div class="bubble-actions">
          @if (commit(); as c) {
            <button type="button" class="action-link" (click)="emitReply(c)">Reply</button>
          } @else if (outbox(); as o) {
            @if (o.status === 'failed') {
              <span class="failed-reason">{{ o.errorMessage || 'Failed to deliver' }}</span>
              <button type="button" class="action-link" (click)="retryOutbox.emit(o.id)">Retry</button>
              <button type="button" class="action-link danger" (click)="discardOutbox.emit(o.id)">Discard</button>
            } @else if (o.status === 'pending') {
              <span class="status-hint">Saved offline · will send when online</span>
            }
          }
        </div>
      </div>
    </div>
  `,
  styles: [`
    .bubble-row {
      display: flex;
      align-items: flex-start;
      gap: 10px;
      margin-top: 14px;
      padding: 1px 4px;
      border-radius: 10px;
      transition: background 0.35s ease;
    }

    .bubble-row.grouped {
      margin-top: 3px;
    }

    .bubble-row.mine {
      flex-direction: row-reverse;
    }

    .bubble-row.highlighted {
      background: var(--accent-soft);
    }

    .avatar-gutter {
      position: relative;
      width: 38px;
      flex-shrink: 0;
      display: flex;
      justify-content: center;
    }

    .avatar-btn {
      padding: 0;
      border: none;
      background: transparent;
      border-radius: 6px;
      margin-top: 2px;
      display: block;
    }

    .msg-avatar {
      width: 38px;
      height: 38px;
      border-radius: 6px;
      object-fit: cover;
      background: var(--accent-soft);
      display: block;
      box-shadow: var(--shadow-sm);
    }

    .avatar-menu {
      position: absolute;
      top: 42px;
      left: 0;
      min-width: 168px;
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: 10px;
      box-shadow: var(--shadow-md);
      padding: 4px;
      z-index: 40;
      display: flex;
      flex-direction: column;
      gap: 2px;
    }

    .avatar-menu-item {
      border: none;
      background: transparent;
      color: var(--text-primary);
      text-align: left;
      font-size: 13px;
      padding: 7px 10px;
      border-radius: 7px;
    }

    .avatar-menu-item:hover {
      background: var(--bg-surface-hover);
    }

    .bubble-col {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      max-width: min(72%, 560px);
      min-width: 0;
    }

    .bubble-row.mine .bubble-col {
      align-items: flex-end;
    }

    .bubble-meta {
      display: flex;
      align-items: center;
      gap: 6px;
      font-size: 11.5px;
      color: var(--text-muted);
      margin-bottom: 3px;
      padding: 0 2px;
    }

    .sender-name {
      font-weight: 600;
      color: var(--text-secondary);
    }

    .outbox-tag {
      padding: 1px 6px;
      border-radius: 999px;
      font-size: 10.5px;
      font-weight: 600;
      background: var(--bg-surface-2);
      border: 1px solid var(--border-subtle);
    }

    .outbox-tag[data-status='pending'] {
      color: var(--warning);
    }

    .outbox-tag[data-status='failed'] {
      color: var(--danger);
    }

    .bubble-card {
      position: relative;
      padding: 9px 13px;
      border-radius: 9px;
      background: var(--bg-bubble-in);
      color: var(--text-primary);
      box-shadow: var(--shadow-sm);
      display: flex;
      flex-direction: column;
      gap: 7px;
      width: fit-content;
      max-width: 100%;
    }

    .bubble-card:not(.grouped):not(.single-emoji)::after {
      content: '';
      position: absolute;
      top: 12px;
      left: -6px;
      width: 0;
      height: 0;
      border-style: solid;
      border-width: 5px 6px 5px 0;
      border-color: transparent var(--bg-bubble-in) transparent transparent;
    }

    .bubble-card.mine {
      background: var(--bg-bubble-out);
      color: var(--text-bubble-out);
    }

    .bubble-card.mine:not(.grouped):not(.single-emoji)::after {
      left: auto;
      right: -6px;
      border-width: 5px 0 5px 6px;
      border-color: transparent transparent transparent var(--bg-bubble-out);
    }

    .bubble-card.pending {
      background: var(--bg-bubble-pending);
      color: #ffffff;
      opacity: 0.92;
    }

    .bubble-card.pending:not(.grouped):not(.single-emoji)::after {
      left: auto;
      right: -6px;
      border-width: 5px 0 5px 6px;
      border-color: transparent transparent transparent var(--bg-bubble-pending);
    }

    .bubble-card.single-emoji {
      background: transparent !important;
      color: var(--text-primary) !important;
      box-shadow: none !important;
      padding: 2px 4px;
    }

    .seg-text {
      white-space: pre-wrap;
      word-break: break-word;
      overflow-wrap: anywhere;
      font-size: 14px;
      line-height: 1.48;
    }

    .seg-text.emoji-big {
      font-size: 52px;
      line-height: 1.1;
    }

    .msg-link {
      text-decoration: underline;
      color: inherit;
      opacity: 0.95;
    }

    .mention-pill {
      display: inline-block;
      padding: 0 4px;
      border-radius: 4px;
      background: rgba(255, 255, 255, 0.22);
      font-weight: 600;
    }

    .bubble-card:not(.mine) .mention-pill {
      background: var(--accent-soft);
      color: var(--primary-3);
    }

    .reply-quote {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      text-align: left;
      gap: 2px;
      padding: 5px 9px;
      border: none;
      border-left: 3px solid currentColor;
      border-radius: 6px;
      background: rgba(15, 23, 42, 0.1);
      max-width: 100%;
    }

    .bubble-card.mine .reply-quote {
      background: rgba(255, 255, 255, 0.18);
    }

    .reply-author {
      font-size: 11px;
      font-weight: 700;
      opacity: 0.92;
    }

    .reply-preview {
      font-size: 12px;
      opacity: 0.85;
      max-width: 100%;
    }

    .image-btn {
      padding: 0;
      border: none;
      background: transparent;
      display: block;
      width: 100%;
      max-width: 440px;
      border-radius: 7px;
      overflow: hidden;
    }

    .seg-image {
      display: block;
      width: 100%;
      height: auto;
      max-width: 440px;
      max-height: 320px;
      border-radius: 7px;
      object-fit: cover;
    }

    .voice-card,
    .media-card {
      display: flex;
      flex-direction: column;
      gap: 6px;
      min-width: 210px;
    }

    .media-label {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      font-size: 12.5px;
      font-weight: 600;
    }

    .seg-audio {
      width: 240px;
      max-width: 100%;
      height: 34px;
    }

    .seg-video {
      max-width: min(420px, 100%);
      max-height: 280px;
      border-radius: 7px;
    }

    .file-card,
    .rich-card {
      display: flex;
      align-items: center;
      gap: 10px;
      min-width: 220px;
      max-width: 100%;
      padding: 6px 8px;
      border-radius: 8px;
      background: rgba(15, 23, 42, 0.12);
    }

    .bubble-card.mine .file-card,
    .bubble-card.mine .rich-card {
      background: rgba(255, 255, 255, 0.16);
    }

    .file-icon {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      width: 34px;
      height: 34px;
      border-radius: 8px;
      background: rgba(255, 255, 255, 0.18);
      flex-shrink: 0;
    }

    .file-info {
      flex: 1;
      min-width: 0;
    }

    .file-name {
      font-weight: 600;
      font-size: 13px;
    }

    .file-size {
      font-size: 11.5px;
      opacity: 0.82;
    }

    .file-download-btn {
      font-size: 12px;
      font-weight: 600;
      padding: 4px 10px;
      border-radius: 6px;
      background: rgba(255, 255, 255, 0.22);
      color: inherit;
      flex-shrink: 0;
    }

    .file-download-btn:hover {
      background: rgba(255, 255, 255, 0.32);
    }

    .media-placeholder {
      font-size: 12.5px;
      opacity: 0.85;
      font-style: italic;
    }

    .bubble-actions {
      display: flex;
      align-items: center;
      gap: 8px;
      min-height: 16px;
      margin-top: 2px;
      padding: 0 2px;
      opacity: 0;
      transition: opacity 0.15s ease;
    }

    .bubble-row:hover .bubble-actions,
    .bubble-row:focus-within .bubble-actions,
    .bubble-row[data-status='failed'] .bubble-actions,
    .bubble-row[data-status='pending'] .bubble-actions {
      opacity: 1;
    }

    .action-link {
      border: none;
      background: transparent;
      color: var(--text-muted);
      font-size: 11.5px;
      padding: 0;
    }

    .action-link:hover {
      color: var(--primary-3);
      text-decoration: underline;
    }

    .action-link.danger {
      color: var(--danger);
    }

    .failed-reason {
      font-size: 11.5px;
      color: var(--danger);
    }

    .status-hint {
      font-size: 11px;
      color: var(--text-muted);
    }

    @media (max-width: 768px) {
      .bubble-col {
        max-width: 82%;
      }
    }
  `]
})
export class MessageBubbleComponent {
  private readonly store = inject(KahlaStoreService);

  readonly commit = input<ChatMessageCommit | null>(null);
  readonly outbox = input<OutboxCommit | null>(null);
  readonly grouped = input<boolean>(false);
  readonly highlighted = input<boolean>(false);

  readonly replyToMessage = output<MessageReplyTo>();
  readonly jumpToOffset = output<number>();
  readonly openLightbox = output<string>();
  readonly retryOutbox = output<string>();
  readonly discardOutbox = output<string>();
  readonly startDirectUser = output<string>();
  readonly acceptInviteToken = output<string>();
  readonly mentionSender = output<{ id: string; name: string }>();

  readonly avatarMenuOpen = signal(false);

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

  readonly senderName = computed(() => {
    const c = this.commit();
    if (c) return c.senderDisplayName;
    return this.store.session()?.displayName || 'You';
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

  readonly singleEmoji = computed(() => {
    const env = this.envelope();
    if (env.replyTo || env.segments.length !== 1) return false;
    const seg = env.segments[0];
    return seg.type === 'text' && isSingleEmoji(seg.content);
  });

  readonly formattedTime = computed(() => {
    const iso = this.commit()?.sendTime || this.outbox()?.createdAt;
    if (!iso) return '';
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    return d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  });

  toggleAvatarMenu(event: Event): void {
    event.stopPropagation();
    if (!this.isMine() && this.senderId()) {
      this.avatarMenuOpen.update((v) => !v);
    }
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
