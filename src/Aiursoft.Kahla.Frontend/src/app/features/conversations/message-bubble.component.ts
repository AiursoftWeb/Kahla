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
  template: `
    <div
      class="bubble-row"
      [class.mine]="isMine()"
      [class.grouped]="grouped()"
      [class.highlighted]="highlighted()"
      [class.mobile-actions-open]="mobileActionsOpen()"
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
            <div class="popup-menu avatar-menu" (click)="$event.stopPropagation()">
              <button type="button" class="avatar-menu-item" data-avatar-action="profile" (click)="onViewProfileClick()">
                {{ t('bubble.viewProfile', 'View Profile') }}
              </button>
              @if (isGroupChat()) {
                <button type="button" class="avatar-menu-item" data-avatar-action="mention" (click)="onMentionClick()">
                  {{ t('bubble.mention', 'Mention @{0}', senderName()) }}
                </button>
                <button type="button" class="avatar-menu-item" data-avatar-action="direct" (click)="onDirectClick()">
                  {{ t('common.directMessage', 'Direct Message') }}
                </button>
              }
            </div>
          }
        }
      </div>

      <div class="bubble-col">
        <div class="bubble-line" [class.mine]="isMine()">
          <div
            class="bubble-card"
            [class.mine]="isMine()"
            [class.pending]="!!outbox()"
            [class.failed-shake]="outbox()?.status === 'failed'"
            [class.grouped]="grouped()"
            [class.single-emoji]="singleEmoji()"
            [class.standalone-card]="isStandaloneCard()"
            (click)="onBubbleTap($event)"
          >
            @if (isGroupChat() && !isMine() && !grouped() && !singleEmoji()) {
              <div class="group-sender-name">{{ senderName() }}</div>
            }

            @if (envelope().replyTo; as reply) {
              <button
                type="button"
                class="reply-quote"
                (click)="jumpToOffset.emit(reply.offset)"
              >
                <span class="reply-author">{{ reply.senderName || t('common.message', 'Message') }} #{{ reply.offset }}</span>
                <span class="reply-preview truncate">{{ reply.preview }}</span>
              </button>
            }

            @for (seg of envelope().segments; track $index) {
              @switch (seg.type) {
                @case ('text') {
                  <div class="seg-text" [class.emoji-big]="singleEmoji()">
                    @for (chunk of textChunksByIndex()[$index]; track $index) {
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
                  @if (isMediaExpired(seg.content.file)) {
                    <div class="media-placeholder">{{ t('media.expiredRetention', 'Expired · Removed after retention period') }}</div>
                  } @else {
                    @let imgUrl = resolveSignedUrl(seg.content.file);
                    @let imgBox = getImageBox(seg.content);
                    @let loaded = isMediaLoaded(seg.content.file);
                    <button
                      type="button"
                      class="image-btn"
                      [class.image-loading]="!imgUrl || !loaded"
                      [style.width.px]="imgBox.width"
                      [style.aspect-ratio]="imgBox.aspectRatio"
                      [attr.data-img-width]="seg.content.width ?? null"
                      [attr.data-img-height]="seg.content.height ?? null"
                      [attr.data-explicit-size]="imgBox.hasExplicitSize ? 'true' : 'false'"
                      [disabled]="!imgUrl"
                      [attr.aria-label]="imgUrl ? (seg.content.alt || seg.content.fileName || t('common.image', 'Image')) : t('bubble.imageAttachment', 'Image attachment ({0})', seg.content.fileName || t('common.loading', 'Loading...'))"
                      (click)="imgUrl && openLightbox.emit(imgUrl)"
                    >
                      @if (!imgUrl || !loaded) {
                        <span class="media-skeleton" aria-hidden="true">
                          <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="3" width="18" height="18" rx="2" ry="2"/><circle cx="8.5" cy="8.5" r="1.5"/><polyline points="21 15 16 10 5 21"/></svg>
                        </span>
                      }
                      @if (imgUrl) {
                        <img
                          class="seg-image"
                          [class.loaded]="loaded"
                          [src]="appendWidthParam(imgUrl, 512)"
                          [alt]="seg.content.alt || seg.content.fileName || t('common.image', 'Image')"
                          [attr.width]="imgBox.width"
                          [attr.height]="imgBox.height"
                          loading="lazy"
                          decoding="async"
                          (load)="onImageLoaded(seg.content, $event)"
                          (error)="onMediaError(seg.content.file)"
                        />
                      }
                    </button>
                  }
                }

                @case ('voice') {
                  <div class="voice-card">
                    <div class="media-label">
                      <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 2a3 3 0 0 0-3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3Z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="22"/></svg>
                      <span>{{ seg.content.fileName || t('bubble.voiceMessage', 'Voice message') }}</span>
                    </div>
                    @if (isMediaExpired(seg.content.file)) {
                      <div class="media-placeholder">{{ t('media.expiredRetention', 'Expired · Removed after retention period') }}</div>
                    } @else if (resolveSignedUrl(seg.content.file); as audioUrl) {
                      <audio controls preload="metadata" [src]="audioUrl" class="seg-audio"></audio>
                    } @else {
                      <div class="media-placeholder">{{ t('bubble.audioOffline', 'Audio unavailable offline') }}</div>
                    }
                  </div>
                }

                @case ('video') {
                  <div class="media-card">
                    @if (isMediaExpired(seg.content.file)) {
                      <div class="media-placeholder">{{ t('media.expiredRetention', 'Expired · Removed after retention period') }}</div>
                    } @else {
                      @let videoUrl = resolveSignedUrl(seg.content.file);
                      @let videoBox = getVideoBox(seg.content);
                      <div
                        class="video-frame"
                        [style.width.px]="videoBox.width"
                        [style.aspect-ratio]="videoBox.aspectRatio"
                        [attr.data-video-width]="seg.content.width ?? null"
                        [attr.data-video-height]="seg.content.height ?? null"
                      >
                        @if (videoUrl) {
                          <video
                            controls
                            preload="metadata"
                            [src]="videoUrl"
                            class="seg-video"
                            (loadedmetadata)="onVideoMetadataLoaded(seg.content, $event)"
                          ></video>
                        } @else {
                          <div class="media-placeholder video-offline-label">{{ t('bubble.videoOffline', 'Video unavailable offline ({0})', seg.content.fileName || t('common.video', 'Video')) }}</div>
                        }
                      </div>
                    }
                  </div>
                }

                @case ('file') {
                  <div class="file-card">
                    <div class="file-icon" aria-hidden="true">
                      <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/></svg>
                    </div>
                    <div class="file-info">
                      <div class="file-name truncate">{{ seg.content.fileName || seg.content.alt || t('bubble.attachment', 'Attachment') }}</div>
                      @if (seg.content.size) {
                        <div class="file-size">{{ formatFileSize(seg.content.size) }}</div>
                      }
                    </div>
                    @if (isMediaExpired(seg.content.file)) {
                      <span class="file-size">{{ t('common.expired', 'Expired') }}</span>
                    } @else if (resolveSignedUrl(seg.content.file); as fileUrl) {
                      <a
                        [href]="fileUrl"
                        target="_blank"
                        rel="noopener noreferrer"
                        class="file-download-btn"
                        [attr.download]="seg.content.fileName || null"
                      >
                        {{ t('bubble.download', 'Download') }}
                      </a>
                    } @else {
                      <span class="file-size">{{ t('bubble.signing', 'Signing...') }}</span>
                    }
                  </div>
                }

                @case ('contact-card') {
                  <article class="standalone-rich-card contact-card-v2" data-card-type="contact">
                    <div class="card-eyebrow">
                      <svg viewBox="0 0 24 24" width="12" height="12" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/></svg>
                      <span>{{ t('common.contact', 'Contact') }}</span>
                    </div>
                    <div class="card-body">
                      <img [src]="seg.content.avatar || '/logo.svg'" [alt]="seg.content.name" class="contact-card-avatar" />
                      <div class="card-meta">
                        <div class="card-title truncate">{{ seg.content.name }}</div>
                        <div class="card-subtitle truncate">
                          {{ seg.content.userName ? '@' + seg.content.userName : t('bubble.kahlaContact', 'Kahla contact') }}
                        </div>
                      </div>
                    </div>
                    <div class="contact-card-footer">
                      <button
                        type="button"
                        class="card-split-btn"
                        (click)="viewUserProfile.emit(seg.content.userid)"
                      >
                        {{ t('bubble.viewProfile', 'View Profile') }}
                      </button>
                      <span class="card-split-divider" aria-hidden="true"></span>
                      <button
                        type="button"
                        class="card-split-btn accent"
                        (click)="startDirectUser.emit(seg.content.userid)"
                      >
                        {{ t('common.message', 'Message') }}
                      </button>
                    </div>
                  </article>
                }

                @case ('thread-invitation') {
                  <article class="standalone-rich-card invite-card" data-card-type="group-invitation">
                    <div
                      class="invite-accent-bar"
                      [class.joined]="!isMine() && isJoinedThread(seg.content.id)"
                      [class.expired]="!isMine() && !isJoinedThread(seg.content.id) && getInviteMeta(seg.content.expiresAt).expired"
                    ></div>
                    <div class="card-eyebrow invite-eyebrow">
                      <span class="eyebrow-left">
                        <svg viewBox="0 0 24 24" width="12" height="12" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M23 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/></svg>
                        <span>{{ t('invite.groupInvitation', 'Group Invitation') }}</span>
                      </span>
                      @if (isMine()) {
                        <span class="invite-pill sent">{{ t('bubble.sentBadge', 'Sent') }}</span>
                      } @else if (isJoinedThread(seg.content.id)) {
                        <span class="invite-pill joined">{{ t('invite.joinedBadge', 'Joined') }}</span>
                      } @else if (getInviteMeta(seg.content.expiresAt); as meta) {
                        @if (meta.label) {
                          <span class="invite-pill" [class.expired]="meta.expired">{{ meta.label }}</span>
                        }
                      }
                    </div>
                    <div class="card-body">
                      <img [src]="seg.content.avatar || '/logo.svg'" [alt]="seg.content.name" class="invite-group-avatar" />
                      <div class="card-meta">
                        <div class="card-title invite-group-name">{{ seg.content.name }}</div>
                        <div class="card-subtitle">{{ getInviteSubtitle(seg.content) }}</div>
                      </div>
                    </div>
                    <div class="invite-card-footer">
                      @if (isMine()) {
                        @if (parseThreadId(seg.content.id); as tid) {
                          @if (isJoinedThread(seg.content.id)) {
                            <button
                              type="button"
                              class="card-btn card-btn-tonal"
                              data-invite-state="sent"
                              (click)="openThread.emit(tid)"
                            >
                              {{ t('invite.openGroup', 'Go to Group') }} <span class="dir-glyph" aria-hidden="true">&rarr;</span>
                            </button>
                          } @else {
                            <div class="invite-sent-label" data-invite-state="sent">{{ t('bubble.invitationSent', 'Invitation sent') }}</div>
                          }
                        } @else {
                          <div class="invite-sent-label" data-invite-state="sent">{{ t('bubble.invitationSent', 'Invitation sent') }}</div>
                        }
                      } @else if (isJoinedThread(seg.content.id)) {
                        <button
                          type="button"
                          class="card-btn card-btn-joined"
                          data-invite-state="joined"
                          (click)="emitOpenThread(seg.content.id)"
                        >
                          {{ t('invite.joinedBadge', 'Joined') }} &middot; {{ t('invite.openGroup', 'Go to Group') }} <span class="dir-glyph" aria-hidden="true">&rarr;</span>
                        </button>
                      } @else if (getInviteMeta(seg.content.expiresAt).expired) {
                        <button
                          type="button"
                          class="card-btn card-btn-muted"
                          data-invite-state="expired"
                          disabled
                        >
                          {{ t('invite.expired', 'Invitation Expired') }}
                        </button>
                      } @else {
                        <button
                          type="button"
                          class="card-btn card-btn-primary"
                          data-invite-state="actionable"
                          data-invite-accept="true"
                          [disabled]="acceptingInviteTokens().has(seg.content.token)"
                          (click)="emitAcceptInvite(seg.content)"
                        >
                          {{ acceptingInviteTokens().has(seg.content.token) ? t('invite.joining', 'Joining...') : t('invite.joinGroup', 'Join Group') }}
                        </button>
                      }
                    </div>
                  </article>
                }

                @default {
                  <div class="media-placeholder">{{ seg.fallbackText }}</div>
                }
              }
            }
          </div>

          <div class="bubble-side-meta">
            @if (commit(); as c) {
              <div class="side-action-row">
                <button
                  type="button"
                  class="side-reply-btn"
                  [title]="t('bubble.reply', 'Reply')"
                  [attr.aria-label]="t('bubble.replyAria', 'Reply to message')"
                  (click)="emitReply(c)"
                >
                  <svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="9 17 4 12 9 7"/><path d="M20 18v-2a4 4 0 0 0-4-4H4"/></svg>
                </button>
                @if (canForward()) {
                  <button
                    type="button"
                    class="side-reply-btn side-forward-btn"
                    [title]="t('bubble.forward', 'Forward')"
                    [attr.aria-label]="t('chat.forwardMessage', 'Forward message')"
                    (click)="forwardMessage.emit(c)"
                  >
                    <svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="15 17 20 12 15 7"/><path d="M4 18v-2a4 4 0 0 1 4-4h12"/></svg>
                  </button>
                }
                @if (copyableText()) {
                  <button
                    type="button"
                    class="side-reply-btn side-copy-btn"
                    [title]="t('common.copy', 'Copy')"
                    [attr.aria-label]="t('bubble.copyAria', 'Copy message')"
                    (click)="copyMessage()"
                  >
                    <svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="9" y="9" width="13" height="13" rx="2" ry="2"/><path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1"/></svg>
                  </button>
                }
              </div>
              @if (isLastInGroup()) {
                <span class="side-time-row">
                  <span>{{ formattedTime() }}</span>
                  @if (isMine()) {
                    <svg class="delivered-check" viewBox="0 0 16 16" width="13" height="13" aria-hidden="true">
                      <circle cx="8" cy="8" r="7" fill="currentColor" opacity="0.55" />
                      <polyline points="4.8 8.3 7 10.5 11.4 5.8" fill="none" stroke="#ffffff" stroke-width="1.6" stroke-linecap="round" stroke-linejoin="round" />
                    </svg>
                  }
                </span>
              }
            } @else if (outbox(); as o) {
              @switch (o.status) {
                @case ('pending') {
                  <span class="side-status" [title]="t('bubble.queuedTitle', 'Saved offline · will send when online')">
                    <svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="10"/><polyline points="12 6 12 12 16 14"/></svg>
                    <span>{{ t('bubble.queued', 'Queued') }}</span>
                  </span>
                }
                @case ('sending') {
                  <span class="side-status">{{ t('bubble.sending', 'Sending...') }}</span>
                }
                @case ('failed') {
                  <span class="side-status failed" [title]="t('bubble.failedTitle', 'Failed to send')">
                    <svg viewBox="0 0 24 24" width="15" height="15" fill="currentColor" aria-hidden="true"><circle cx="12" cy="12" r="10"/><line x1="12" y1="8" x2="12" y2="12" stroke="#ffffff" stroke-width="2.2" stroke-linecap="round"/><circle cx="12" cy="16" r="1.2" fill="#ffffff"/></svg>
                  </span>
                }
              }
            }
          </div>
        </div>

        @if (outbox(); as o) {
          @if (o.status === 'failed') {
            <div class="outbox-failed-actions">
              <span class="failed-reason">{{ o.errorMessage || t('bubble.failedToDeliver', 'Failed to deliver') }}</span>
              <button type="button" class="action-link" (click)="retryOutbox.emit(o.id)">{{ t('bubble.retry', 'Retry') }}</button>
              <button type="button" class="action-link danger" (click)="discardOutbox.emit(o.id)">{{ t('bubble.discard', 'Discard') }}</button>
            </div>
          }
        }
      </div>
    </div>
  `,
  styles: [`
    .bubble-row {
      display: flex;
      align-items: flex-start;
      gap: 10px;
      margin-top: 12px;
      padding: 1px 4px;
      border-radius: 10px;
      contain: layout style;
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
      width: 40px;
      flex-shrink: 0;
      display: flex;
      justify-content: center;
    }

    .avatar-btn {
      padding: 0;
      border: none;
      background: transparent;
      border-radius: 50%;
      margin-top: 0;
      display: block;
    }

    .msg-avatar {
      width: 40px;
      height: 40px;
      border-radius: 50%;
      object-fit: cover;
      background: var(--accent-soft);
      display: block;
      box-shadow: var(--shadow-sm);
    }

    .avatar-menu {
      position: absolute;
      top: 44px;
      inset-inline-start: 0;
      min-width: 168px;
      padding: 5px;
      z-index: 40;
      display: flex;
      flex-direction: column;
      gap: 2px;
      transform-origin: top left;
    }

    :host-context([dir='rtl']) .avatar-menu {
      transform-origin: top right;
    }

    .avatar-menu-item {
      border: none;
      background: transparent;
      color: var(--text-primary);
      text-align: start;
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
      max-width: min(76%, 600px);
      min-width: 0;
    }

    .bubble-row.mine .bubble-col {
      align-items: flex-end;
    }

    .bubble-line {
      display: flex;
      align-items: flex-end;
      gap: 7px;
      max-width: 100%;
    }

    .bubble-line.mine {
      flex-direction: row-reverse;
    }

    .group-sender-name {
      font-size: 11.5px;
      font-weight: 600;
      color: var(--primary-2);
      margin-bottom: -2px;
      line-height: 1.2;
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
      gap: 6px;
      width: fit-content;
      max-width: 100%;
      min-width: 0;
    }

    .bubble-card.failed-shake {
      animation: kahla-shake 0.36s ease;
    }

    /* Tail centered vertically against 40px circular avatar (center = 20px) */
    .bubble-card:not(.grouped):not(.single-emoji):not(.standalone-card)::after {
      content: '';
      position: absolute;
      top: 14px;
      left: -7px;
      width: 0;
      height: 0;
      border-style: solid;
      border-width: 6px 7px 6px 0;
      border-color: transparent var(--bg-bubble-in) transparent transparent;
    }

    .bubble-card.mine {
      background: var(--bg-bubble-out);
      color: var(--text-bubble-out);
    }

    .bubble-card.mine:not(.grouped):not(.single-emoji):not(.standalone-card)::after {
      left: auto;
      right: -7px;
      border-width: 6px 0 6px 7px;
      border-color: transparent transparent transparent var(--bg-bubble-out);
    }

    .bubble-card.pending {
      background: var(--bg-bubble-pending);
      color: #ffffff;
      opacity: 0.92;
    }

    .bubble-card.pending:not(.grouped):not(.single-emoji):not(.standalone-card)::after {
      left: auto;
      right: -7px;
      border-width: 6px 0 6px 7px;
      border-color: transparent transparent transparent var(--bg-bubble-pending);
    }

    :host-context([dir='rtl']) .bubble-card:not(.grouped):not(.single-emoji):not(.standalone-card)::after {
      left: auto;
      right: -7px;
      border-width: 6px 0 6px 7px;
      border-color: transparent transparent transparent var(--bg-bubble-in);
    }

    :host-context([dir='rtl']) .bubble-card.mine:not(.grouped):not(.single-emoji):not(.standalone-card)::after {
      right: auto;
      left: -7px;
      border-width: 6px 7px 6px 0;
      border-color: transparent var(--bg-bubble-out) transparent transparent;
    }

    :host-context([dir='rtl']) .bubble-card.pending:not(.grouped):not(.single-emoji):not(.standalone-card)::after {
      right: auto;
      left: -7px;
      border-width: 6px 7px 6px 0;
      border-color: transparent var(--bg-bubble-pending) transparent transparent;
    }

    .bubble-card.single-emoji {
      background: transparent !important;
      color: var(--text-primary) !important;
      box-shadow: none !important;
      padding: 2px 4px;
    }

    .bubble-card.standalone-card {
      background: transparent !important;
      color: var(--text-primary) !important;
      box-shadow: none !important;
      padding: 0;
      border-radius: 12px;
    }

    .bubble-side-meta {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      gap: 3px;
      flex-shrink: 0;
      padding-bottom: 2px;
      color: var(--text-muted);
      font-size: 11px;
      line-height: 1.1;
      user-select: none;
    }

    .bubble-line.mine .bubble-side-meta {
      align-items: flex-end;
    }

    .side-time-row {
      display: inline-flex;
      align-items: center;
      gap: 4px;
      white-space: nowrap;
      opacity: 0.85;
    }

    .delivered-check {
      color: var(--text-muted);
      flex-shrink: 0;
    }

    .side-status {
      display: inline-flex;
      align-items: center;
      gap: 3px;
      white-space: nowrap;
      font-size: 11px;
      color: var(--text-muted);
    }

    .side-status.failed {
      color: var(--danger);
    }

    .side-action-row {
      display: inline-flex;
      align-items: center;
      gap: 2px;
    }

    .side-reply-btn {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      width: 22px;
      height: 22px;
      padding: 0;
      border: none;
      border-radius: 50%;
      background: transparent;
      color: var(--text-muted);
      opacity: 0;
      pointer-events: none;
      transition: opacity 0.14s ease, background 0.12s ease, color 0.12s ease;
    }

    .bubble-row:hover .side-reply-btn,
    .bubble-row:focus-within .side-reply-btn {
      opacity: 0.85;
      pointer-events: auto;
    }

    .side-reply-btn:hover {
      background: var(--bg-surface-hover);
      color: var(--primary-2);
      opacity: 1;
    }

    .seg-text {
      white-space: pre-wrap;
      word-break: break-word;
      overflow-wrap: anywhere;
      font-size: 14px;
      line-height: 1.48;
    }

    .seg-text.emoji-big {
      font-size: 56px;
      line-height: 1.12;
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
      color: var(--primary-2);
    }

    .reply-quote {
      display: flex;
      flex-direction: column;
      align-items: flex-start;
      text-align: start;
      gap: 2px;
      padding: 5px 9px;
      border: none;
      border-inline-start: 3px solid currentColor;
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
      position: relative;
      appearance: none;
      -webkit-appearance: none;
      padding: 0;
      border: none;
      background: rgba(15, 23, 42, 0.14);
      display: block;
      max-width: 100%;
      line-height: 0;
      font-size: 0;
      border-radius: 7px;
      overflow: hidden;
    }

    .bubble-card.mine .image-btn {
      background: rgba(255, 255, 255, 0.16);
    }

    .image-btn:disabled {
      opacity: 1;
      cursor: default;
    }

    .media-skeleton {
      position: absolute;
      inset: 0;
      display: flex;
      align-items: center;
      justify-content: center;
      color: currentColor;
      opacity: 0.48;
      background: linear-gradient(
        110deg,
        transparent 20%,
        rgba(255, 255, 255, 0.18) 50%,
        transparent 80%
      );
      background-size: 200% 100%;
      animation: kahla-shimmer 1.3s ease-in-out infinite;
      pointer-events: none;
    }

    @keyframes kahla-shimmer {
      0% { background-position: 100% 0; }
      100% { background-position: -100% 0; }
    }

    .seg-image {
      position: absolute;
      inset: 0;
      display: block;
      width: 100%;
      height: 100%;
      border-radius: 7px;
      object-fit: cover;
      opacity: 0;
      transition: opacity 0.16s ease;
    }

    .seg-image.loaded {
      opacity: 1;
    }

    .voice-card {
      display: flex;
      flex-direction: column;
      gap: 6px;
      min-width: 210px;
    }

    .media-card {
      display: flex;
      flex-direction: column;
      gap: 6px;
      max-width: 100%;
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

    .video-frame {
      position: relative;
      max-width: 100%;
      border-radius: 7px;
      overflow: hidden;
      background: rgba(15, 23, 42, 0.24);
    }

    .video-offline-label {
      position: absolute;
      inset: 0;
      display: flex;
      align-items: center;
      justify-content: center;
      text-align: center;
      padding: 12px;
    }

    .seg-video {
      position: absolute;
      inset: 0;
      display: block;
      width: 100%;
      height: 100%;
      border-radius: 7px;
      object-fit: contain;
      background: #000000;
    }

    .standalone-rich-card {
      width: min(300px, 100%);
      min-width: 248px;
      background: var(--bg-surface);
      color: var(--text-primary);
      border: 1px solid var(--border-subtle);
      border-radius: 12px;
      overflow: hidden;
      box-shadow: var(--shadow-sm);
    }

    .contact-card-v2 {
      width: min(300px, 100%);
    }

    .invite-accent-bar {
      height: 4px;
      background: linear-gradient(90deg, var(--primary-3), var(--primary-2));
    }

    .invite-accent-bar.joined {
      background: #22c55e;
    }

    .invite-accent-bar.expired {
      background: var(--border-strong);
    }

    .card-eyebrow {
      display: flex;
      align-items: center;
      gap: 5px;
      padding: 10px 14px 4px;
      font-size: 10.5px;
      font-weight: 700;
      letter-spacing: 0.06em;
      text-transform: uppercase;
      color: var(--primary-3);
    }

    .invite-eyebrow {
      justify-content: space-between;
      gap: 8px;
    }

    .eyebrow-left {
      display: inline-flex;
      align-items: center;
      gap: 5px;
      white-space: nowrap;
    }

    .invite-pill {
      padding: 2px 7px;
      border-radius: 999px;
      background: var(--accent-soft);
      color: var(--primary-3);
      font-size: 10px;
      font-weight: 600;
      letter-spacing: 0;
      text-transform: none;
      white-space: nowrap;
    }

    .invite-pill.joined {
      background: rgba(34, 197, 94, 0.14);
      color: #16a34a;
    }

    .invite-pill.sent,
    .invite-pill.expired {
      background: var(--bg-surface-2);
      color: var(--text-muted);
    }

    .card-body {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 6px 14px 12px;
    }

    .invite-group-avatar {
      width: 50px;
      height: 50px;
      border-radius: 12px;
      object-fit: cover;
      background: var(--accent-soft);
      border: 1px solid var(--border-subtle);
      flex-shrink: 0;
    }

    .contact-card-avatar {
      width: 46px;
      height: 46px;
      border-radius: 50%;
      object-fit: cover;
      background: var(--accent-soft);
      border: 1px solid var(--border-subtle);
      flex-shrink: 0;
    }

    .card-meta {
      flex: 1;
      min-width: 0;
      display: flex;
      flex-direction: column;
      gap: 2px;
    }

    .card-title {
      font-size: 14.5px;
      font-weight: 700;
      color: var(--text-primary);
      line-height: 1.28;
    }

    .invite-group-name {
      font-size: 15px;
      display: -webkit-box;
      -webkit-line-clamp: 2;
      -webkit-box-orient: vertical;
      overflow: hidden;
      word-break: break-word;
    }

    .card-subtitle {
      font-size: 12px;
      color: var(--text-secondary);
      line-height: 1.35;
    }

    .invite-card-footer {
      padding: 9px 12px;
      border-top: 1px solid var(--border-subtle);
      background: var(--bg-surface-2);
    }

    .card-btn {
      width: 100%;
      height: 36px;
      border: none;
      border-radius: 9px;
      font-size: 13px;
      font-weight: 600;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      transition: filter 0.14s ease, background 0.14s ease;
    }

    .card-btn:hover:not(:disabled) {
      filter: brightness(0.96);
    }

    .card-btn-primary {
      background: var(--primary-3);
      color: var(--text-bubble-out);
    }

    .card-btn-joined {
      background: rgba(34, 197, 94, 0.16);
      color: #15803d;
    }

    :host-context([data-theme='dark']) .card-btn-joined,
    :host-context([data-theme='dark']) .invite-pill.joined {
      color: #4ade80;
    }

    .card-btn-tonal {
      background: var(--accent-soft);
      color: var(--primary-3);
    }

    .card-btn-muted {
      background: var(--bg-surface);
      color: var(--text-muted);
      border: 1px solid var(--border-subtle);
    }

    .invite-sent-label {
      height: 30px;
      display: flex;
      align-items: center;
      justify-content: center;
      font-size: 12.5px;
      font-weight: 500;
      color: var(--text-muted);
    }

    .contact-card-footer {
      display: grid;
      grid-template-columns: 1fr 1px 1fr;
      align-items: stretch;
      border-top: 1px solid var(--border-subtle);
      background: var(--bg-surface-2);
    }

    .card-split-divider {
      background: var(--border-subtle);
    }

    .card-split-btn {
      height: 38px;
      border: none;
      background: transparent;
      color: var(--text-secondary);
      font-size: 12.5px;
      font-weight: 600;
      transition: background 0.12s ease;
    }

    .card-split-btn:hover {
      background: var(--bg-surface-hover);
    }

    .card-split-btn.accent {
      color: var(--primary-3);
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

    .outbox-failed-actions {
      display: flex;
      align-items: center;
      gap: 8px;
      margin-top: 3px;
      padding: 0 2px;
    }

    .action-link {
      border: none;
      background: transparent;
      color: var(--primary-2);
      font-size: 11.5px;
      font-weight: 500;
      padding: 0;
    }

    .action-link:hover {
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
        max-width: 82%;
      }

      .avatar-gutter {
        width: 36px;
      }

      .msg-avatar {
        width: 36px;
        height: 36px;
      }

      .bubble-card:not(.grouped):not(.single-emoji)::after {
        top: 12px;
      }
    }

    @media (max-width: 768px), (hover: none) {
      .side-action-row {
        display: none;
      }

      .bubble-row.mobile-actions-open .side-action-row {
        display: inline-flex;
        gap: 4px;
      }

      .bubble-row.mobile-actions-open .side-reply-btn {
        opacity: 1;
        pointer-events: auto;
        width: 30px;
        height: 30px;
        background: var(--bg-surface);
        border: 1px solid var(--border-subtle);
        box-shadow: var(--shadow-sm);
        color: var(--text-primary);
      }
    }
  `]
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
