import { Component, computed, inject, input, output } from '@angular/core';
import { ChatMessageCommit, OutboxCommit } from '../../core/models/api.models';
import {
  MessageEnvelopeV2,
  MessageReplyTo,
  decodeMessageEnvelope,
  formatBytes
} from '../../core/protocol/message-protocol';
import { KahlaStoreService } from '../../core/services/kahla-store.service';

interface TextChunk {
  kind: 'text' | 'link';
  value: string;
}

@Component({
  selector: 'kahla-message-bubble',
  standalone: true,
  template: `
    <div
      class="bubble-row"
      [class.mine]="isMine()"
      [class.highlighted]="highlighted()"
      [attr.data-offset]="commit()?.offset ?? null"
      [attr.data-outbox-id]="outbox()?.id ?? null"
      [attr.data-status]="outbox()?.status ?? 'confirmed'"
    >
      @if (!isMine()) {
        <img
          [src]="senderAvatar()"
          [alt]="senderName()"
          class="avatar avatar-sm msg-avatar"
        />
      }

      <div class="bubble-col">
        <div class="bubble-meta">
          <span class="sender-name">{{ senderName() }}</span>
          <span class="msg-time">{{ formattedTime() }}</span>
          @if (commit(); as c) {
            <span class="msg-offset">#{{ c.offset }}</span>
          } @else if (outbox(); as o) {
            <span class="outbox-tag" [attr.data-status]="o.status">
              @switch (o.status) {
                @case ('pending') { Queued offline }
                @case ('sending') { Sending... }
                @case ('failed') { Failed }
              }
            </span>
          }
        </div>

        <div class="bubble-card" [class.mine]="isMine()" [class.pending]="!!outbox()">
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
                <div class="seg-text">
                  @for (chunk of splitTextLinks(seg.content); track $index) {
                    @if (chunk.kind === 'link') {
                      <a [href]="chunk.value" target="_blank" rel="noopener noreferrer" class="msg-link">
                        {{ chunk.value }}
                      </a>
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
                <div class="media-card">
                  <div class="media-label" style="display: inline-flex; align-items: center; gap: 6px;">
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
                  <div class="file-icon" aria-hidden="true" style="display: inline-flex; align-items: center;">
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
                      class="btn btn-sm"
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
      padding: 4px 6px;
      border-radius: 10px;
      transition: background 0.35s ease;
    }

    .bubble-row.mine {
      flex-direction: row-reverse;
    }

    .bubble-row.highlighted {
      background: var(--accent-soft);
    }

    .msg-avatar {
      margin-top: 18px;
    }

    .bubble-col {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      max-width: min(74%, 560px);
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
      flex-wrap: wrap;
    }

    .sender-name {
      font-weight: 600;
      color: var(--text-secondary);
    }

    .msg-offset {
      opacity: 0.7;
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
      padding: 10px 13px;
      border-radius: 14px;
      background: var(--bg-bubble-in);
      color: var(--text-primary);
      border: 1px solid var(--border-subtle);
      box-shadow: var(--shadow-sm);
      display: flex;
      flex-direction: column;
      gap: 8px;
      width: fit-content;
      max-width: 100%;
    }

    .bubble-card.mine {
      background: var(--bg-bubble-out);
      color: var(--text-bubble-out);
      border-color: transparent;
    }

    .bubble-card.pending {
      background: var(--bg-bubble-pending);
      color: #ffffff;
      border-color: transparent;
      opacity: 0.92;
    }

    .reply-quote {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      text-align: left;
      gap: 2px;
      padding: 6px 9px;
      border: none;
      border-left: 3px solid currentColor;
      border-radius: 6px;
      background: rgba(15, 23, 42, 0.08);
      max-width: 100%;
    }

    .bubble-card.mine .reply-quote {
      background: rgba(255, 255, 255, 0.16);
    }

    .reply-author {
      font-size: 11px;
      font-weight: 700;
      opacity: 0.9;
    }

    .reply-preview {
      font-size: 12px;
      opacity: 0.85;
      max-width: 100%;
    }

    .seg-text {
      white-space: pre-wrap;
      word-break: break-word;
      overflow-wrap: anywhere;
    }

    .msg-link {
      text-decoration: underline;
      color: inherit;
    }

    .image-btn {
      padding: 0;
      border: none;
      background: transparent;
      display: inline-block;
      width: fit-content;
      max-width: 100%;
    }

    .seg-image {
      display: block;
      max-width: min(440px, 100%);
      max-height: 320px;
      width: 100%;
      height: auto;
      border-radius: 10px;
      object-fit: cover;
    }

    .media-card {
      display: flex;
      flex-direction: column;
      gap: 6px;
      max-width: 100%;
    }

    .media-label {
      font-size: 12px;
      font-weight: 600;
    }

    .seg-audio {
      max-width: 260px;
      height: 36px;
    }

    .seg-video {
      max-width: min(320px, 100%);
      max-height: 240px;
      border-radius: 8px;
      background: #000000;
    }

    .file-card,
    .rich-card {
      display: flex;
      align-items: center;
      gap: 10px;
      padding: 8px 10px;
      border-radius: 10px;
      background: var(--bg-surface-2);
      color: var(--text-primary);
      border: 1px solid var(--border-subtle);
      min-width: 200px;
      max-width: 100%;
    }

    .file-icon {
      font-size: 20px;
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
      color: var(--text-muted);
    }

    .media-placeholder {
      padding: 8px 10px;
      border-radius: 8px;
      background: rgba(15, 23, 42, 0.08);
      font-size: 12.5px;
    }

    .bubble-actions {
      display: flex;
      align-items: center;
      gap: 8px;
      margin-top: 2px;
      min-height: 18px;
    }

    .action-link {
      border: none;
      background: transparent;
      padding: 0;
      font-size: 11.5px;
      color: var(--text-muted);
    }

    .action-link:hover {
      color: var(--accent);
      text-decoration: underline;
    }

    .action-link.danger {
      color: var(--danger);
    }

    .failed-reason {
      font-size: 11.5px;
      color: var(--danger);
    }

    @media (max-width: 768px) {
      .bubble-col {
        max-width: 86%;
      }
    }
  `]
})
export class MessageBubbleComponent {
  private readonly store = inject(KahlaStoreService);

  readonly commit = input<ChatMessageCommit | null>(null);
  readonly outbox = input<OutboxCommit | null>(null);
  readonly highlighted = input<boolean>(false);

  readonly replyToMessage = output<MessageReplyTo>();
  readonly jumpToOffset = output<number>();
  readonly openLightbox = output<string>();
  readonly startDirectUser = output<string>();
  readonly acceptInviteToken = output<string>();
  readonly retryOutbox = output<string>();
  readonly discardOutbox = output<string>();

  readonly isMine = computed(() => {
    if (this.outbox()) return true;
    const c = this.commit();
    const myId = this.store.session()?.id;
    return !!c && !!myId && c.senderId === myId;
  });

  readonly senderName = computed(() => {
    const c = this.commit();
    if (c) return c.senderDisplayName || 'User';
    return this.store.session()?.displayName || 'Me';
  });

  readonly senderAvatar = computed(() => {
    const c = this.commit();
    if (c) return c.senderAvatarUrl || '/logo.svg';
    return this.store.session()?.avatarUrl || '/logo.svg';
  });

  readonly envelope = computed<MessageEnvelopeV2>(() => {
    const c = this.commit();
    if (c) return decodeMessageEnvelope(c.content, c.preview);
    const o = this.outbox();
    if (o) return decodeMessageEnvelope(o.content, o.preview);
    return { version: 2, preview: '', segments: [] };
  });

  readonly formattedTime = computed(() => {
    const iso = this.commit()?.sendTime ?? this.outbox()?.createdAt ?? '';
    if (!iso) return '';
    try {
      return new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    } catch {
      return '';
    }
  });

  resolveSignedUrl(path: string): string | null {
    if (!path) return null;
    if (path.startsWith('http://') || path.startsWith('https://') || path.startsWith('/')) {
      return path;
    }
    return this.store.signedUrls()[path] ?? null;
  }

  appendWidthParam(url: string, width: number): string {
    return url.includes('?') ? `${url}&w=${width}` : `${url}?w=${width}`;
  }

  formatFileSize(bytes?: number): string {
    return formatBytes(bytes);
  }

  splitTextLinks(text: string): TextChunk[] {
    if (!text) return [];
    const regex = /(https?:\/\/[^\s<>"']+)/g;
    const parts: TextChunk[] = [];
    let lastIndex = 0;
    let match: RegExpExecArray | null;
    while ((match = regex.exec(text)) !== null) {
      if (match.index > lastIndex) {
        parts.push({ kind: 'text', value: text.slice(lastIndex, match.index) });
      }
      parts.push({ kind: 'link', value: match[0] });
      lastIndex = match.index + match[0].length;
    }
    if (lastIndex < text.length) {
      parts.push({ kind: 'text', value: text.slice(lastIndex) });
    }
    return parts;
  }

  emitReply(c: ChatMessageCommit): void {
    this.replyToMessage.emit({
      offset: c.offset,
      senderId: c.senderId,
      senderName: c.senderDisplayName,
      preview: c.preview
    });
  }
}
