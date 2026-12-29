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
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { getCurrentLocale, t } from '../../core/i18n/i18n';
import { ChatMessageCommit, ThreadMember, ThreadSummary } from '../../core/models/api.models';
import {
  MessageEnvelopeV2,
  MessageReplyTo,
  buildTextEnvelope,
  decodeMessageEnvelope
} from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import {
  COMMON_EMOJI_GROUPS,
  MediaDimensions,
  extractDroppedFiles,
  probeImageDimensions,
  probeVideoMetadata
} from '../../core/utils/kahla-utils';
import { MessageBubbleComponent } from './message-bubble.component';
import { ThreadDrawerComponent } from './thread-drawer.component';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';
import { InvitePeopleModalComponent } from '../../shared/invite-people-modal.component';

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
  imports: [FormsModule, RouterLink, MessageBubbleComponent, ThreadDrawerComponent, KahlaThreadAvatarComponent, InvitePeopleModalComponent],
  template: `
    <div
      id="view-conversations"
      class="chat-stage"
      (dragover)="onDragOver($event)"
      (dragleave)="onDragLeave($event)"
      (drop)="onDrop($event)"
    >
      @if (store.activeThread(); as active) {
        <section class="chat-pane" [attr.aria-label]="t('chat.activeAria', 'Active chat')">
          <header class="kahla-topbar kahla-topbar-float">
            <button
              type="button"
              class="kahla-topbar-btn"
              [title]="t('chat.closeConversation', 'Close conversation')"
              [attr.aria-label]="t('chat.backToConversations', 'Back to conversations')"
              (click)="closeActiveThread()"
            >
              <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
              <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
            </button>

            <div class="chat-header-center">
              <div id="active-thread-name" class="kahla-topbar-title chat-header-title truncate">{{ active.name }}</div>
              @if (headerSubtitle(); as statusText) {
                <div id="chat-header-status" class="chat-header-sub truncate">{{ statusText }}</div>
              }
            </div>

            <div class="chat-header-actions">
              @if (canInviteActive(active)) {
                <button
                  id="btn-chat-invite-people"
                  type="button"
                  class="kahla-topbar-btn"
                  [title]="t('chat.invitePeople', 'Invite People')"
                  [attr.aria-label]="t('chat.invitePeople', 'Invite People')"
                  (click)="openInvitePeopleModal(active.id)"
                >
                  <svg viewBox="0 0 24 24" width="19" height="19" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="19" y1="8" x2="19" y2="14"/><line x1="22" y1="11" x2="16" y2="11"/></svg>
                </button>
              }
              <div class="chat-menu-anchor">
              <button
                id="btn-thread-menu"
                type="button"
                class="kahla-topbar-btn"
                [title]="t('chat.menuTitle', 'Conversation menu')"
                [attr.aria-label]="t('chat.menuTitle', 'Conversation menu')"
                [attr.aria-expanded]="headerMenuOpen()"
                (click)="toggleHeaderMenu($event)"
              >
                <svg viewBox="0 0 24 24" width="20" height="20" fill="currentColor"><circle cx="5" cy="12" r="1.8"/><circle cx="12" cy="12" r="1.8"/><circle cx="19" cy="12" r="1.8"/></svg>
              </button>

              @if (headerMenuOpen()) {
                <div class="popup-menu header-menu" role="menu" (click)="$event.stopPropagation()">
                  <button
                    id="btn-thread-info"
                    type="button"
                    class="header-menu-item"
                    role="menuitem"
                    (click)="openDrawerFromMenu()"
                  >
                    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="12" cy="12" r="10"/><line x1="12" y1="16" x2="12" y2="12"/><line x1="12" y1="8" x2="12.01" y2="8"/></svg>
                    <span>{{ t('chat.conversationInfo', 'Conversation Info') }}</span>
                  </button>

                  <button
                    id="btn-search-messages"
                    type="button"
                    class="header-menu-item"
                    role="menuitem"
                    (click)="openSearchBar()"
                  >
                    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                    <span>{{ t('chat.searchMessages', 'Search messages') }}</span>
                  </button>

                  <button
                    type="button"
                    class="header-menu-item"
                    role="menuitem"
                    (click)="togglePin(active.id, active.pinned); headerMenuOpen.set(false)"
                  >
                    <svg viewBox="0 0 24 24" width="16" height="16" [attr.fill]="active.pinned ? 'currentColor' : 'none'" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/></svg>
                    <span>{{ active.pinned ? t('chat.unpin', 'Unpin conversation') : t('chat.pin', 'Pin conversation') }}</span>
                  </button>

                  <button
                    type="button"
                    class="header-menu-item"
                    role="menuitem"
                    (click)="toggleMute(active.id, active.muted); headerMenuOpen.set(false)"
                  >
                    @if (active.muted) {
                      <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M11 5 6 9H2v6h4l5 4V5Z"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/><path d="M19.07 4.93a10 10 0 0 1 0 14.14"/></svg>
                      <span>{{ t('chat.unmute', 'Unmute conversation') }}</span>
                    } @else {
                      <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M11 5 6 9H2v6h4l5 4V5Z"/><line x1="22" y1="9" x2="16" y2="15"/><line x1="16" y1="9" x2="22" y2="15"/></svg>
                      <span>{{ t('chat.mute', 'Mute conversation') }}</span>
                    }
                  </button>
                </div>
              }
              </div>
            </div>
          </header>

          @if (searchOpen()) {
            <div id="chat-search-bar" class="chat-search-bar" (click)="$event.stopPropagation()">
              <div class="chat-search-input-row">
                <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" class="search-icon-muted" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
                <input
                  #chatSearchInput
                  id="chat-search-input"
                  type="text"
                  class="chat-search-input"
                  [placeholder]="t('chat.searchPlaceholder', 'Search cached messages...')"
                  [ngModel]="searchQuery()"
                  (ngModelChange)="onSearchQueryChanged($event)"
                />
                @if (searchQuery().trim()) {
                  <span class="chat-search-count">
                    {{ searchResults().length === 1 ? t('chat.matchCount', '{0} match', searchResults().length) : t('chat.matchesCount', '{0} matches', searchResults().length) }}
                  </span>
                }
                <button
                  type="button"
                  class="btn btn-sm btn-ghost chat-search-close"
                  [attr.aria-label]="t('chat.closeSearch', 'Close search')"
                  (click)="closeSearchBar()"
                >
                  {{ t('common.close', 'Close') }}
                </button>
              </div>
              @if (searchQuery().trim()) {
                <div class="chat-search-results">
                  @if (searchResults().length === 0) {
                    <div class="chat-search-empty">{{ t('chat.noSearchMatches', 'No matching cached messages.') }}</div>
                  } @else {
                    @for (hit of searchResults(); track hit.offset) {
                      <button
                        type="button"
                        class="chat-search-hit"
                        [attr.data-search-offset]="hit.offset"
                        (click)="onSearchHitClick(hit.offset)"
                      >
                        <div class="chat-search-hit-top">
                          <span class="chat-search-sender truncate">{{ hit.senderDisplayName }}</span>
                          <span class="chat-search-meta">#{{ hit.offset }} · {{ formatHitTime(hit.sendTime) }}</span>
                        </div>
                        <div class="chat-search-preview truncate">{{ hit.preview }}</div>
                      </button>
                    }
                  }
                </div>
              }
            </div>
          }

          <div
            #messageScroll
            id="chat-message-list"
            class="message-list"
            (scroll)="onMessageScroll()"
            (click)="closeFloatingPopovers()"
          >
            @if (store.hasMoreHistory()) {
              <div class="history-bar">
                <button
                  type="button"
                  class="btn btn-sm"
                  [disabled]="store.loadingHistory()"
                  (click)="store.loadOlderMessages()"
                >
                  {{ store.loadingHistory() ? t('common.loading', 'Loading...') : t('chat.loadEarlier', 'Load earlier messages') }}
                </button>
              </div>
            }

            @if (store.activeMessages().length === 0 && store.activeOutbox().length === 0) {
              <div class="empty-state chat-empty">
                <div class="empty-thread-icon">
                  <kahla-thread-avatar
                    [iconUrl]="active.iconUrl"
                    [name]="active.name"
                    [isDirectMessage]="active.isDirectMessage"
                    [hasCustomIcon]="!!active.hasCustomIcon"
                    [memberAvatarUrls]="active.memberAvatarUrls ?? []"
                    [size]="72"
                  />
                </div>
                <div style="font-size: 16px; font-weight: 600; color: var(--text-primary);">
                  {{ t('chat.startTalkingWith', 'Start talking with {0}', active.name) }}
                </div>
                <div class="muted" style="font-size: 13px; max-width: 340px;">
                  {{ t('chat.localCacheNote', 'Messages are cached locally in IndexedDB and synced in real time via ArrayDb WebSockets.') }}
                </div>
                @if (canInviteActive(active)) {
                  <button
                    id="btn-empty-invite-people"
                    type="button"
                    class="btn btn-primary"
                    style="margin-top: 8px;"
                    (click)="openInvitePeopleModal(active.id)"
                  >
                    <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="19" y1="8" x2="19" y2="14"/><line x1="22" y1="11" x2="16" y2="11"/></svg>
                    <span>{{ t('chat.invitePeople', 'Invite People') }}</span>
                  </button>
                }
              </div>
            }

            @for (row of renderedMessages(); track row.commit.offset) {
              @if (row.dateDividerLabel) {
                <div class="divider-row">
                  <span class="date-bar">{{ row.dateDividerLabel }}</span>
                </div>
              }
              @if (row.showLastRead) {
                <div class="divider-row">
                  <span class="last-read-bar">{{ t('chat.lastRead', 'LAST READ') }}</span>
                </div>
              }
              <kahla-message-bubble
                [commit]="row.commit"
                [grouped]="row.grouped"
                [isLastInGroup]="row.isLastInGroup"
                [isGroupChat]="!active.isDirectMessage"
                [highlighted]="highlightedOffset() === row.commit.offset"
                [mobileActionsOpen]="selectedMessageOffset() === row.commit.offset"
                [acceptingInviteTokens]="acceptingInviteTokens()"
                (toggleMobileActions)="toggleMessageActions($event)"
                (replyToMessage)="setReply($event)"
                (forwardMessage)="openForwardModal($event)"
                (jumpToOffset)="scrollToOffset($event)"
                (openLightbox)="lightboxUrl.set($event)"
                (startDirectUser)="startDirectWith($event)"
                (viewUserProfile)="openUserProfile($event)"
                (openThread)="openThread($event)"
                (acceptInviteToken)="acceptInviteFromCard($event)"
                (mentionSender)="insertMention($event.id, $event.name)"
                (mediaSettled)="onMediaSettled()"
              />
            }

            @for (pending of store.activeOutbox(); track pending.id) {
              <kahla-message-bubble
                [outbox]="pending"
                [isLastInGroup]="true"
                [isGroupChat]="!active.isDirectMessage"
                (retryOutbox)="store.retryOutboxItem($event)"
                (discardOutbox)="store.discardOutboxItem($event)"
                (mediaSettled)="onMediaSettled()"
              />
            }
          </div>

          @if (dragActive()) {
            <div class="drop-overlay">
              <div class="drop-box">
                <svg viewBox="0 0 24 24" width="38" height="38" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="17 8 12 3 7 8"/><line x1="12" y1="3" x2="12" y2="15"/></svg>
                <div style="font-size: 16px; font-weight: 600;">{{ t('chat.dropFilesTitle', 'Drop files to send in {0}', active.name) }}</div>
                <div style="font-size: 12.5px; opacity: 0.8;">{{ t('chat.dropFilesHint', 'Images, videos, audio, and documents supported') }}</div>
              </div>
            </div>
          }

          <footer class="composer-wrap kahla-bottombar-stack">
            @if (showScrollDown()) {
              <button
                id="btn-scroll-bottom"
                type="button"
                class="scroll-fab"
                [class.emphasis]="hasNewBelow()"
                [attr.aria-label]="t('chat.scrollLatestAria', 'Scroll to latest message')"
                [title]="t('chat.jumpLatestTitle', 'Jump to latest')"
                (click)="scrollToBottom(true)"
              >
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"><polyline points="6 9 12 15 18 9"/></svg>
                @if (hasNewBelow()) {
                  <span class="fab-dot"></span>
                }
              </button>
            }
            @if (mentionOpen() && mentionSuggestions().length > 0) {
              <div class="popup-menu floating-popover mention-popover" role="listbox" [attr.aria-label]="t('chat.mentionAria', 'Mention member')">
                @for (m of mentionSuggestions(); track m.user.id; let idx = $index) {
                  <button
                    type="button"
                    class="mention-option"
                    [class.selected]="idx === mentionSelectedIndex()"
                    (pointerdown)="onKeepComposerFocusPointerDown($event)"
                    (mousedown)="onKeepComposerFocusPointerDown($event)"
                    (click)="selectMentionCandidate(m)"
                  >
                    <img [src]="m.user.avatarUrl" [alt]="m.user.displayName" class="avatar avatar-sm" />
                    <span class="mention-name">{{ m.user.displayName }}</span>
                    <span class="muted mention-user">&#64;{{ m.user.userName }}</span>
                  </button>
                }
              </div>
            }

            @if (emojiOpen()) {
              <div class="popup-menu floating-popover emoji-popover" (click)="$event.stopPropagation()">
                <div class="emoji-tabs">
                  @for (group of emojiGroups; track group.id) {
                    <button
                      type="button"
                      class="emoji-tab"
                      [class.active]="activeEmojiTab() === group.id"
                      (click)="activeEmojiTab.set(group.id)"
                    >
                      {{ emojiGroupLabel(group.id, group.label) }}
                    </button>
                  }
                </div>
                <div class="emoji-grid">
                  @for (emoji of currentEmojiList(); track emoji) {
                    <button
                      type="button"
                      class="emoji-cell"
                      (pointerdown)="onKeepComposerFocusPointerDown($event)"
                      (mousedown)="onKeepComposerFocusPointerDown($event)"
                      (click)="appendEmoji(emoji)"
                    >
                      {{ emoji }}
                    </button>
                  }
                </div>
              </div>
            }

            @if (mediaPanelOpen()) {
              <div class="popup-menu floating-popover media-panel" (click)="$event.stopPropagation()">
                <button type="button" class="media-tile" (click)="triggerCameraCapture()">
                  <span class="media-tile-icon" style="background: rgba(236, 72, 153, 0.16); color: #ec4899;">
                    <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M23 19a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h4l2-3h6l2 3h4a2 2 0 0 1 2 2z"/><circle cx="12" cy="13" r="4"/></svg>
                  </span>
                  <span>{{ t('media.camera', 'Camera') }}</span>
                </button>
                <button type="button" class="media-tile" (click)="triggerTypedFilePicker('image/*')">
                  <span class="media-tile-icon" style="background: rgba(255, 152, 0, 0.16); color: #f59e0b;">
                    <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="3" width="18" height="18" rx="2" ry="2"/><circle cx="8.5" cy="8.5" r="1.5"/><polyline points="21 15 16 10 5 21"/></svg>
                  </span>
                  <span>{{ t('common.image', 'Image') }}</span>
                </button>
                <button type="button" class="media-tile" (click)="triggerTypedFilePicker('video/*')">
                  <span class="media-tile-icon" style="background: rgba(16, 185, 129, 0.16); color: #10b981;">
                    <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polygon points="23 7 16 12 23 17 23 7"/><rect x="1" y="5" width="15" height="14" rx="2" ry="2"/></svg>
                  </span>
                  <span>{{ t('common.video', 'Video') }}</span>
                </button>
                <button type="button" class="media-tile" (click)="triggerTypedFilePicker('*/*')">
                  <span class="media-tile-icon" style="background: rgba(59, 130, 246, 0.16); color: #3b82f6;">
                    <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/></svg>
                  </span>
                  <span>{{ t('media.file', 'File') }}</span>
                </button>
              </div>
            }

            @if (replyingTo(); as rep) {
              <div class="reply-banner">
                <div class="truncate">
                  <strong>{{ t('chat.replyingTo', 'Replying to {0} #{1}:', rep.senderName || t('common.message', 'Message'), rep.offset) }}</strong>
                  {{ rep.preview }}
                </div>
                <button type="button" class="btn btn-sm btn-ghost" (click)="replyingTo.set(null)">
                  &times;
                </button>
              </div>
            }

            <input
              #fileInput
              id="chat-file-input"
              type="file"
              hidden
              [disabled]="uploadingFile()"
              (change)="onAttachmentSelected($event, active.id)"
            />

            <input
              #cameraInput
              id="chat-camera-input"
              type="file"
              accept="image/*"
              capture="environment"
              hidden
              [disabled]="uploadingFile()"
              (change)="onCameraCaptured($event, active.id)"
            />

            <div class="composer-bar">
              @if (recording()) {
                <div class="recording-bar">
                  <span class="rec-dot"></span>
                  <span class="rec-text">{{ t('chat.recordingTime', 'Recording {0}', formatRecordingTime(recordingSeconds())) }}</span>
                  <button type="button" class="btn btn-sm btn-ghost" (click)="cancelVoiceRecording()">
                    {{ t('common.cancel', 'Cancel') }}
                  </button>
                  <button type="button" class="btn btn-sm btn-primary" (click)="stopAndSendVoiceRecording(active.id)">
                    {{ t('chat.sendVoice', 'Send Voice') }}
                  </button>
                </div>
              } @else {
                <button
                  type="button"
                  class="composer-icon-btn"
                  [title]="t('chat.emojiTitle', 'Emoji')"
                  [attr.aria-label]="t('chat.emojiAria', 'Emoji picker')"
                  [class.active]="emojiOpen()"
                  (click)="toggleEmoji($event)"
                >
                  <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><path d="M8 14s1.5 2 4 2 4-2 4-2"/><line x1="9" y1="9" x2="9.01" y2="9"/><line x1="15" y1="9" x2="15.01" y2="9"/></svg>
                </button>

                <div class="composer-input-group">
                  <textarea
                    #composerInput
                    id="chat-composer-input"
                    class="composer-input"
                    [class.with-send]="showSendButton()"
                    rows="1"
                    [attr.enterkeyhint]="enterToSendEnabled() ? 'send' : 'enter'"
                    [ngModel]="draftText()"
                    [placeholder]="t('chat.composerPlaceholder', 'Write a message...')"
                    (ngModelChange)="onDraftChanged($event)"
                    (paste)="onComposerPaste($event, active.id)"
                    (keydown)="onComposerKeydown($event, active.id)"
                  ></textarea>

                  @if (showSendButton()) {
                    <button
                      id="chat-send-btn"
                      type="button"
                      class="send-btn-attached"
                      [disabled]="!draftText().trim() && !uploadingFile()"
                      (pointerdown)="onKeepComposerFocusPointerDown($event)"
                      (mousedown)="onKeepComposerFocusPointerDown($event)"
                      (click)="sendText(active.id)"
                    >
                      @if (uploadingFile()) {
                        <span>...</span>
                      } @else {
                        <span>{{ t('common.send', 'Send') }}</span>
                      }
                    </button>
                  }
                </div>

                <button
                  type="button"
                  class="composer-icon-btn"
                  [class.mobile-auto-hide]="draftText().trim().length > 0"
                  [title]="t('chat.recordVoiceAria', 'Record voice message')"
                  [attr.aria-label]="t('chat.recordVoiceAria', 'Record voice message')"
                  (click)="startVoiceRecording(active.id)"
                >
                  <svg viewBox="0 0 24 24" width="21" height="21" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M12 2a3 3 0 0 0-3 3v7a3 3 0 0 0 6 0V5a3 3 0 0 0-3-3Z"/><path d="M19 10v2a7 7 0 0 1-14 0v-2"/><line x1="12" y1="19" x2="12" y2="22"/></svg>
                </button>

                <button
                  type="button"
                  class="composer-icon-btn"
                  [class.mobile-auto-hide]="draftText().trim().length > 0"
                  [title]="t('chat.attachTitle', 'Attach image, video, or file')"
                  [attr.aria-label]="t('chat.attachAria', 'Attach media')"
                  [class.active]="mediaPanelOpen()"
                  (click)="toggleMediaPanel($event)"
                >
                  <svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="12" y1="8" x2="12" y2="16"/><line x1="8" y1="12" x2="16" y2="12"/></svg>
                </button>
              }
            </div>
          </footer>
        </section>

        @if (drawerOpen() && store.activeThreadId(); as tid) {
          <kahla-thread-drawer
            [threadId]="tid"
            (closed)="drawerOpen.set(false)"
            (threadRemoved)="onThreadRemoved()"
            (viewUserProfile)="openUserProfile($event)"
            (openMediaUrl)="lightboxUrl.set($event)"
            (openInvitePeople)="openInvitePeopleModal(tid)"
          />
        }
      } @else {
        <section class="welcome-stage" [attr.aria-label]="t('welcome.aria', 'Welcome')">
          <div class="welcome-body">
            <h2 class="welcome-title">{{ store.session()?.displayName ? t('welcome.title', 'Welcome back, {0}.', store.session()!.displayName) : t('welcome.titleAnonymous', 'Welcome back.') }}</h2>
            <img
              [src]="store.session()?.avatarUrl || '/logo.svg'"
              alt="Kahla"
              class="welcome-avatar"
            />
            <p class="welcome-sub">{{ t('welcome.sub', 'Start talking now!') }}</p>
            <div class="welcome-actions">
              <button
                type="button"
                class="welcome-pill welcome-pill-primary"
                (click)="store.newGroupModalOpen.set(true)"
              >
                {{ t('common.newGroup', 'New Group') }}
              </button>
              <a routerLink="/discover" class="welcome-pill">{{ t('welcome.findContacts', 'Find Contacts') }}</a>
            </div>
          </div>
        </section>
      }
    </div>

    @if (forwardCommit()) {
      <div class="modal-backdrop" (click)="closeForwardModal()">
        <div id="forward-modal" class="modal-card popup-menu" (click)="$event.stopPropagation()">
          <div class="forward-header">
            <h3 style="margin: 0; font-size: 16.5px;">
              {{ t('chat.forwardMessage', 'Forward message') }}
            </h3>
            <button type="button" class="btn btn-sm btn-ghost" (click)="closeForwardModal()">&times;</button>
          </div>
          <input
            class="input"
            type="search"
            [ngModel]="forwardFilter()"
            (ngModelChange)="forwardFilter.set($event)"
            [placeholder]="t('chat.searchTargetPlaceholder', 'Search target conversation...')"
            style="margin: 10px 0;"
          />
          <div class="forward-list">
            @for (target of forwardTargetThreads(); track target.id) {
              <button
                type="button"
                class="forward-row"
                [attr.data-forward-thread-id]="target.id"
                [disabled]="forwarding()"
                (click)="confirmForward(target.id, target.name)"
              >
                <kahla-thread-avatar
                  [iconUrl]="target.iconUrl"
                  [name]="target.name"
                  [isDirectMessage]="target.isDirectMessage"
                  [hasCustomIcon]="!!target.hasCustomIcon"
                  [memberAvatarUrls]="target.memberAvatarUrls ?? []"
                  [size]="36"
                />
                <span class="truncate" style="flex: 1; text-align: start; font-weight: 500;">{{ target.name }}</span>
                <span class="btn btn-sm btn-primary">{{ forwarding() ? '...' : t('common.send', 'Send') }}</span>
              </button>
            }
          </div>
        </div>
      </div>
    }

    @if (inviteModalOpen() && store.activeThread(); as active) {
      <kahla-invite-people-modal
        [threadId]="active.id"
        [threadName]="active.name"
        [existingMemberIds]="inviteModalMemberIds()"
        (closed)="inviteModalOpen.set(false)"
      />
    }

    @if (lightboxUrl(); as url) {
      <div class="modal-backdrop" (click)="lightboxUrl.set(null)">
        <div class="lightbox-wrap" (click)="$event.stopPropagation()">
          <img [src]="url" [alt]="t('discover.preview', 'Preview')" class="lightbox-img" />
          <div class="lightbox-bar">
            <a [href]="url" target="_blank" rel="noopener noreferrer" class="btn btn-sm">{{ t('chat.openOriginal', 'Open Original') }}</a>
            <button type="button" class="btn btn-sm btn-primary" (click)="lightboxUrl.set(null)">{{ t('common.close', 'Close') }}</button>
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
      width: 100%;
    }

    .chat-stage {
      position: relative;
      display: flex;
      width: 100%;
      height: 100%;
      overflow: hidden;
      background: var(--bg-app);
    }

    .chat-pane {
      position: relative;
      flex: 1;
      min-width: 0;
      height: 100%;
      display: flex;
      flex-direction: column;
      overflow: hidden;
    }

    .chat-header-center {
      flex: 1;
      min-width: 0;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 1px;
      padding: 0 8px;
    }

    .chat-header-title {
      max-width: 100%;
      text-align: center;
      font-size: 15px;
      line-height: 1.2;
    }

    .chat-header-sub {
      max-width: 100%;
      font-size: 11px;
      line-height: 1.15;
      color: #ffffff;
      opacity: 0.9;
      font-weight: 400;
      text-shadow: 0 1px 1px rgba(0, 0, 0, 0.14);
    }

    .chat-search-bar {
      position: absolute;
      top: calc(45px + env(safe-area-inset-top, 0px));
      left: 0;
      right: 0;
      z-index: 38;
      background: var(--bg-toolbar);
      backdrop-filter: blur(18px);
      -webkit-backdrop-filter: blur(18px);
      border-bottom: 1px solid var(--border-subtle);
      box-shadow: 0 12px 24px -10px rgba(0, 0, 0, 0.22);
    }

    .chat-search-input-row {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 8px 14px;
    }

    .search-icon-muted {
      color: var(--text-muted);
      flex-shrink: 0;
    }

    .chat-search-input {
      flex: 1;
      min-width: 0;
      border: 1px solid var(--border-subtle);
      border-radius: 8px;
      padding: 6px 10px;
      background: var(--bg-surface);
      color: var(--text-primary);
      font-size: 13px;
      outline: none;
    }

    .chat-search-input:focus {
      border-color: var(--primary-2);
    }

    .chat-search-count {
      font-size: 11.5px;
      color: var(--text-muted);
      white-space: nowrap;
    }

    .chat-search-close {
      flex-shrink: 0;
      font-size: 12px;
      padding: 4px 8px;
    }

    .chat-search-results {
      max-height: 240px;
      overflow-y: auto;
      border-top: 1px solid var(--border-subtle);
      display: flex;
      flex-direction: column;
    }

    .chat-search-empty {
      padding: 12px 16px;
      font-size: 12.5px;
      color: var(--text-muted);
    }

    .chat-search-hit {
      display: flex;
      flex-direction: column;
      gap: 2px;
      padding: 8px 16px;
      border: none;
      border-bottom: 1px solid var(--border-subtle);
      background: transparent;
      color: var(--text-primary);
      text-align: start;
      width: 100%;
    }

    .chat-search-hit:last-child {
      border-bottom: none;
    }

    .chat-search-hit:hover {
      background: var(--bg-surface-hover);
    }

    .chat-search-hit-top {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
    }

    .chat-search-sender {
      font-size: 12.5px;
      font-weight: 600;
    }

    .chat-search-meta {
      font-size: 11px;
      color: var(--text-muted);
      white-space: nowrap;
    }

    .chat-search-preview {
      font-size: 12px;
      color: var(--text-secondary);
    }

    .back-icon-mobile {
      display: none;
    }

    .chat-header-actions {
      display: flex;
      align-items: center;
      gap: 2px;
      flex-shrink: 0;
    }

    .chat-menu-anchor {
      position: relative;
      display: flex;
      align-items: center;
      justify-content: flex-end;
      width: 34px;
      flex-shrink: 0;
    }

    .header-menu {
      position: absolute;
      top: calc(100% + 8px);
      inset-inline-end: 0;
      min-width: 204px;
      padding: 6px;
      display: flex;
      flex-direction: column;
      gap: 2px;
      transform-origin: top right;
      z-index: 45;
    }

    :host-context([dir='rtl']) .header-menu {
      transform-origin: top left;
    }

    .header-menu-item {
      width: 100%;
      display: flex;
      align-items: center;
      gap: 10px;
      padding: 9px 12px;
      border: none;
      border-radius: 7px;
      background: transparent;
      color: var(--text-primary);
      font-size: 13.5px;
      font-weight: 500;
      text-align: start;
      transition: background 0.12s ease;
    }

    .header-menu-item:hover {
      background: var(--bg-surface-hover);
    }

    /* Message list scrolls cleanly beneath floating 45px top bar and above flex composer */
    .message-list {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      overflow-x: hidden;
      overflow-anchor: auto;
      overscroll-behavior-y: contain;
      -webkit-overflow-scrolling: touch;
      padding: calc(45px + env(safe-area-inset-top, 0px) + 14px) 20px 14px;
      display: flex;
      flex-direction: column;
    }

    .history-bar {
      display: flex;
      justify-content: center;
      margin-bottom: 10px;
    }

    .chat-empty {
      margin: auto;
      padding: 40px 24px;
    }

    .empty-thread-icon {
      display: inline-flex;
      margin-bottom: 6px;
      border-radius: 16px;
      box-shadow: var(--shadow-md);
    }

    .divider-row {
      display: flex;
      justify-content: center;
      margin: 14px 0 6px;
    }

    .date-bar,
    .last-read-bar {
      position: relative;
      display: inline-flex;
      align-items: center;
      gap: 12px;
      font-size: 11.5px;
      font-weight: 600;
      color: var(--text-muted);
      letter-spacing: 0.04em;
      user-select: none;
    }

    .date-bar::before,
    .date-bar::after,
    .last-read-bar::before,
    .last-read-bar::after {
      content: '';
      width: 68px;
      border-bottom: 1px solid var(--border-strong);
      opacity: 0.7;
    }

    .last-read-bar {
      color: var(--primary-2);
      font-weight: 700;
    }

    .last-read-bar::before,
    .last-read-bar::after {
      border-bottom: 2px solid var(--primary-2);
      opacity: 0.9;
    }

    .scroll-fab {
      position: absolute;
      inset-inline-end: 16px;
      bottom: calc(100% + 12px);
      width: 40px;
      height: 40px;
      border-radius: 50%;
      border: none;
      background: var(--primary-3);
      color: var(--text-bubble-out);
      box-shadow: var(--shadow-md);
      display: inline-flex;
      align-items: center;
      justify-content: center;
      z-index: 25;
      transition: transform 0.14s ease, background 0.14s ease;
    }

    .scroll-fab:hover {
      background: var(--primary-2);
      transform: translateY(-2px);
    }

    .scroll-fab.emphasis {
      animation: kahla-pulse 1.4s ease-in-out infinite;
    }

    .fab-dot {
      position: absolute;
      top: 4px;
      inset-inline-end: 4px;
      width: 10px;
      height: 10px;
      border-radius: 50%;
      background: var(--danger);
      border: 2px solid var(--primary-3);
    }

    @keyframes kahla-pulse {
      0%, 100% { box-shadow: 0 6px 18px rgba(0, 0, 0, 0.28); }
      50% { box-shadow: 0 0 0 6px var(--accent-soft), 0 6px 18px rgba(0, 0, 0, 0.28); }
    }

    .drop-overlay {
      position: absolute;
      inset: calc(45px + env(safe-area-inset-top, 0px)) 0 0 0;
      background: rgba(15, 23, 42, 0.58);
      backdrop-filter: blur(4px);
      display: flex;
      align-items: center;
      justify-content: center;
      z-index: 35;
      pointer-events: none;
    }

    .drop-box {
      padding: 28px 40px;
      border-radius: 16px;
      border: 2px dashed var(--primary-2);
      background: rgba(15, 23, 42, 0.72);
      color: #ffffff;
      display: flex;
      flex-direction: column;
      align-items: center;
      gap: 8px;
    }

    /* Flex-flow frosted composer bar so message list never hides behind growing drafts or soft keyboards */
    .kahla-bottombar-stack {
      position: relative;
      flex-shrink: 0;
      width: 100%;
      min-height: 54px;
      background: var(--bg-toolbar);
      border-top: 1px solid var(--border-subtle);
      backdrop-filter: blur(10px);
      -webkit-backdrop-filter: blur(10px);
      box-shadow: var(--shadow-toolbar);
      padding: 8px max(10px, env(safe-area-inset-right, 0px)) calc(8px + var(--composer-safe-bottom, env(safe-area-inset-bottom, 0px))) max(10px, env(safe-area-inset-left, 0px));
      display: flex;
      flex-direction: column;
      gap: 8px;
      z-index: 22;
    }

    .floating-popover {
      position: absolute;
      bottom: calc(100% + 8px);
      transform-origin: bottom center;
      z-index: 30;
    }

    .mention-popover {
      inset-inline-start: 12px;
      min-width: 220px;
      max-width: 320px;
      max-height: 240px;
      overflow-y: auto;
      padding: 6px;
      display: flex;
      flex-direction: column;
      gap: 2px;
      transform-origin: bottom left;
    }

    :host-context([dir='rtl']) .mention-popover {
      transform-origin: bottom right;
    }

    .mention-option {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 6px 10px;
      border: none;
      border-radius: 8px;
      background: transparent;
      text-align: start;
    }

    .mention-option:hover,
    .mention-option.selected {
      background: var(--bg-surface-active);
    }

    .mention-name {
      font-weight: 600;
      font-size: 13px;
    }

    .mention-user {
      font-size: 12px;
      margin-inline-start: auto;
    }

    .emoji-popover {
      inset-inline-start: 12px;
      width: min(320px, calc(100% - 24px));
      padding: 10px;
      transform-origin: bottom left;
    }

    :host-context([dir='rtl']) .emoji-popover {
      transform-origin: bottom right;
    }

    .emoji-tabs {
      display: flex;
      gap: 4px;
      margin-bottom: 8px;
      border-bottom: 1px solid var(--border-subtle);
      padding-bottom: 6px;
    }

    .emoji-tab {
      flex: 1;
      border: none;
      border-radius: 6px;
      padding: 4px 6px;
      background: transparent;
      font-size: 11.5px;
      font-weight: 600;
      color: var(--text-muted);
    }

    .emoji-tab.active {
      background: var(--accent-soft);
      color: var(--primary-2);
    }

    .emoji-grid {
      display: grid;
      grid-template-columns: repeat(6, 1fr);
      gap: 4px;
      max-height: 200px;
      overflow-y: auto;
    }

    .emoji-cell {
      border: none;
      background: transparent;
      font-size: 22px;
      padding: 5px 0;
      border-radius: 8px;
    }

    .emoji-cell:hover {
      background: var(--bg-surface-hover);
    }

    .media-panel {
      inset-inline-end: 12px;
      max-width: calc(100vw - 24px);
      padding: 12px;
      display: flex;
      gap: 10px;
      transform-origin: bottom right;
    }

    :host-context([dir='rtl']) .media-panel {
      transform-origin: bottom left;
    }

    .media-tile {
      display: flex;
      flex-direction: column;
      align-items: center;
      gap: 6px;
      width: 78px;
      padding: 10px 6px;
      border: 1px solid var(--border-subtle);
      border-radius: 12px;
      background: var(--bg-surface);
      font-size: 12px;
      font-weight: 500;
    }

    @media (max-width: 420px) {
      .media-panel {
        padding: 10px;
        gap: 8px;
      }

      .media-tile {
        width: 72px;
        padding: 9px 4px;
      }
    }

    .media-tile:hover {
      background: var(--bg-surface-hover);
      border-color: var(--primary-2);
    }

    .media-tile-icon {
      width: 40px;
      height: 40px;
      border-radius: 10px;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }

    .reply-banner {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
      padding: 5px 10px;
      border-radius: 8px;
      background: var(--bg-surface);
      border-inline-start: 3px solid var(--primary-3);
      font-size: 12.5px;
    }

    .composer-bar {
      display: flex;
      align-items: flex-end;
      gap: 6px;
      min-height: 36px;
    }

    .composer-icon-btn {
      width: 34px;
      height: 34px;
      border: none;
      border-radius: 50%;
      background: transparent;
      color: var(--text-secondary);
      display: inline-flex;
      align-items: center;
      justify-content: center;
      flex-shrink: 0;
      transition: background 0.14s ease, color 0.14s ease;
    }

    .composer-icon-btn:hover,
    .composer-icon-btn.active {
      background: var(--accent-soft);
      color: var(--primary-2);
    }

    .composer-input-group {
      flex: 1;
      min-width: 0;
      display: flex;
      align-items: flex-end;
      gap: 6px;
    }

    .composer-input {
      flex: 1;
      min-width: 0;
      height: 36px;
      min-height: 36px;
      max-height: 120px;
      padding: 7px 12px;
      border-radius: 6px;
      border: none;
      background: var(--input-bg);
      color: var(--text-primary);
      font-size: 14px;
      line-height: 22px;
      resize: none;
      outline: none;
      overflow-y: hidden;
      box-shadow: inset 0 1px 2px rgba(0, 0, 0, 0.08);
      transition: border-radius 0.14s ease, box-shadow 0.15s ease;
    }

    .composer-input.with-send {
      border-radius: 6px;
    }

    .composer-input::placeholder {
      color: var(--text-muted);
    }

    .composer-input:focus {
      box-shadow: inset 0 0 0 1.5px var(--primary-3);
    }

    .send-btn-attached {
      height: 36px;
      padding: 0 16px;
      border: none;
      border-radius: 6px;
      background: var(--primary-3);
      color: var(--text-bubble-out);
      font-weight: 600;
      font-size: 13px;
      flex-shrink: 0;
      touch-action: manipulation;
      user-select: none;
      -webkit-user-select: none;
      transition: background 0.14s ease, opacity 0.14s ease;
    }

    .send-btn-attached:hover:not(:disabled) {
      background: var(--primary-2);
    }

    .send-btn-attached:disabled {
      opacity: 0.48;
      cursor: not-allowed;
    }

    .recording-bar {
      flex: 1;
      display: flex;
      align-items: center;
      gap: 10px;
      padding: 4px 10px;
      border-radius: 999px;
      background: var(--danger-soft);
    }

    .rec-dot {
      width: 10px;
      height: 10px;
      border-radius: 50%;
      background: var(--danger);
      animation: kahla-blink 1s infinite;
    }

    @keyframes kahla-blink {
      0%, 100% { opacity: 1; }
      50% { opacity: 0.25; }
    }

    .rec-text {
      flex: 1;
      font-weight: 600;
      font-size: 13px;
      color: var(--danger);
    }

    /* Serene Classic Kahla Empty Welcome Stage (zero redundant header/footer) */
    .welcome-stage {
      flex: 1;
      display: flex;
      flex-direction: column;
      height: 100%;
      background: var(--bg-app);
    }

    .welcome-body {
      flex: 1;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      text-align: center;
      padding: 32px;
      gap: 16px;
    }

    .welcome-avatar {
      width: 96px;
      height: 96px;
      border-radius: 50%;
      object-fit: cover;
      box-shadow: 0 4px 18px rgba(0, 0, 0, 0.16);
      background: var(--bg-surface);
    }

    .welcome-title {
      margin: 0;
      font-size: 22px;
      font-weight: 600;
      color: var(--text-primary);
    }

    .welcome-sub {
      margin: 0;
      font-size: 14.5px;
      font-weight: 600;
      color: var(--text-primary);
    }

    .welcome-actions {
      margin-top: 4px;
      display: flex;
      gap: 10px;
      flex-wrap: wrap;
      justify-content: center;
    }

    .welcome-pill {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      height: 34px;
      padding: 0 18px;
      border-radius: 17px;
      border: 1px solid var(--border-subtle);
      background: var(--bg-surface);
      color: var(--text-secondary);
      font-size: 13px;
      font-weight: 500;
      box-shadow: 0 1px 4px rgba(0, 0, 0, 0.06);
      transition: background 0.14s ease, color 0.14s ease;
    }

    .welcome-pill:hover {
      background: var(--bg-surface-hover);
      color: var(--text-primary);
    }

    .welcome-pill-primary {
      background: var(--primary-3);
      border-color: var(--primary-3);
      color: var(--text-bubble-out);
    }

    .welcome-pill-primary:hover {
      background: var(--primary-2);
      border-color: var(--primary-2);
      color: var(--text-bubble-out);
    }

    .forward-header {
      display: flex;
      align-items: center;
      justify-content: space-between;
    }

    .forward-list {
      display: flex;
      flex-direction: column;
      gap: 4px;
      max-height: 320px;
      overflow-y: auto;
    }

    .forward-row {
      display: flex;
      align-items: center;
      gap: 10px;
      width: 100%;
      padding: 8px 10px;
      border: 1px solid transparent;
      border-radius: 10px;
      background: transparent;
      transition: background 0.12s ease;
    }

    .forward-row:hover {
      background: var(--bg-surface-hover);
      border-color: var(--border-subtle);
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
      .close-icon-desktop {
        display: none;
      }

      .back-icon-mobile {
        display: inline;
      }

      .message-list {
        padding: calc(45px + env(safe-area-inset-top, 0px) + 10px) 10px 10px;
      }

      .kahla-bottombar-stack {
        padding: 8px max(8px, env(safe-area-inset-right, 0px)) calc(8px + var(--composer-safe-bottom, env(safe-area-inset-bottom, 0px))) max(8px, env(safe-area-inset-left, 0px));
      }

      .composer-bar {
        gap: 4px;
      }

      .composer-icon-btn {
        width: 34px;
        height: 36px;
      }

      .composer-icon-btn.mobile-auto-hide {
        display: none;
      }

      .composer-input,
      .chat-search-input {
        font-size: 16px;
        line-height: 22px;
      }

      .send-btn-attached {
        padding: 0 14px;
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
  @ViewChild('fileInput') private fileInput?: ElementRef<HTMLInputElement>;
  @ViewChild('cameraInput') private cameraInput?: ElementRef<HTMLInputElement>;
  @ViewChild('composerInput') private composerInput?: ElementRef<HTMLTextAreaElement>;
  @ViewChild('chatSearchInput') private chatSearchInput?: ElementRef<HTMLInputElement>;

  readonly drawerOpen = signal(false);
  readonly headerMenuOpen = signal(false);
  readonly searchOpen = signal(false);
  readonly searchQuery = signal('');
  readonly searchResults = signal<ChatMessageCommit[]>([]);
  readonly t = t;
  private searchSeq = 0;

  emojiGroupLabel(id: string, fallback: string): string {
    switch (id) {
      case 'smileys':
        return t('emoji.smileys', fallback);
      case 'gestures':
        return t('emoji.gestures', fallback);
      case 'hearts':
        return t('emoji.hearts', fallback);
      case 'work':
        return t('emoji.work', fallback);
      default:
        return fallback;
    }
  }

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
  readonly uploadingFile = signal(false);
  readonly replyingTo = signal<MessageReplyTo | null>(null);
  readonly highlightedOffset = signal<number | null>(null);
  readonly selectedMessageOffset = signal<number | null>(null);
  readonly lightboxUrl = signal<string | null>(null);
  readonly forwardCommit = signal<ChatMessageCommit | null>(null);
  readonly forwardFilter = signal('');
  readonly forwarding = signal(false);
  readonly inviteModalOpen = signal(false);
  readonly inviteModalMemberIds = signal<ReadonlySet<string>>(new Set());
  readonly acceptingInviteTokens = signal<ReadonlySet<string>>(new Set());

  readonly forwardTargetThreads = computed(() => {
    const q = this.forwardFilter().trim().toLowerCase();
    const list = this.store.threads();
    if (!q) return list;
    return list.filter((t) => t.name.toLowerCase().includes(q));
  });
  readonly showScrollDown = signal(false);
  readonly hasNewBelow = signal(false);
  readonly dragActive = signal(false);

  readonly emojiGroups = COMMON_EMOJI_GROUPS;
  readonly emojiOpen = signal(false);
  readonly activeEmojiTab = signal(COMMON_EMOJI_GROUPS[0].id);
  readonly mediaPanelOpen = signal(false);

  readonly threadMembers = signal<ThreadMember[]>([]);
  readonly mentionOpen = signal(false);
  readonly mentionQuery = signal('');
  readonly mentionSelectedIndex = signal(0);
  private readonly pendingMentions = new Map<string, string>();

  readonly recording = signal(false);
  readonly recordingSeconds = signal(0);
  private mediaRecorder: MediaRecorder | null = null;
  private audioChunks: Blob[] = [];
  private recordingTimer: ReturnType<typeof setInterval> | null = null;
  private cancelRecordingFlag = false;

  readonly draftText = signal('');
  private routeSub?: Subscription;
  private scrollRafId: number | null = null;
  private lastMessageCount = 0;
  private lastThreadId: number | null = null;
  private lastViewportHeight = 0;
  private stickToBottom = true;
  private composerFocusIntentAt = 0;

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

  readonly enterToSendEnabled = computed(
    () => this.store.preferences()?.enableEnterToSendMessage ?? true
  );

  readonly showSendButton = computed(
    () => this.draftText().trim().length > 0 || !this.enterToSendEnabled() || this.uploadingFile()
  );

  readonly currentEmojiList = computed(() => {
    const id = this.activeEmojiTab();
    return this.emojiGroups.find((g) => g.id === id)?.emojis ?? this.emojiGroups[0].emojis;
  });

  readonly mentionSuggestions = computed(() => {
    const q = this.mentionQuery().toLowerCase();
    const me = this.store.session()?.id;
    return this.threadMembers()
      .filter((m) => m.user.id !== me)
      .filter(
        (m) =>
          !q ||
          m.user.displayName.toLowerCase().includes(q) ||
          m.user.userName.toLowerCase().includes(q)
      )
      .slice(0, 8);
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
        this.closeSearchBar();
        queueMicrotask(() => {
          this.resizeComposerInput();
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
      this.closeForwardModal();
    } else if (this.searchOpen()) {
      this.closeSearchBar();
    } else if (this.drawerOpen()) {
      this.drawerOpen.set(false);
    } else {
      this.closeFloatingPopovers();
    }
  }

  openSearchBar(): void {
    this.headerMenuOpen.set(false);
    this.searchOpen.set(true);
    setTimeout(() => this.chatSearchInput?.nativeElement.focus(), 0);
  }

  closeSearchBar(): void {
    this.searchOpen.set(false);
    this.searchQuery.set('');
    this.searchResults.set([]);
    this.searchSeq++;
  }

  async onSearchQueryChanged(value: string): Promise<void> {
    const q = value ?? '';
    this.searchQuery.set(q);
    const tid = this.store.activeThreadId();
    const seq = ++this.searchSeq;
    if (!tid || !q.trim()) {
      this.searchResults.set([]);
      return;
    }
    const hits = await this.store.searchThreadMessages(tid, q);
    if (seq === this.searchSeq && this.store.activeThreadId() === tid) {
      this.searchResults.set(hits);
    }
  }

  async onSearchHitClick(offset: number): Promise<void> {
    this.closeSearchBar();
    await this.scrollToOffset(offset);
  }

  formatHitTime(iso: string): string {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    return d.toLocaleTimeString(getCurrentLocale(), { hour: 'numeric', minute: '2-digit' });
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
    this.cleanupRecorder();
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

  toggleHeaderMenu(event: Event): void {
    event.stopPropagation();
    this.emojiOpen.set(false);
    this.mediaPanelOpen.set(false);
    this.mentionOpen.set(false);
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
    this.emojiOpen.set(false);
    this.mediaPanelOpen.set(false);
    this.mentionOpen.set(false);
    this.headerMenuOpen.set(false);
    this.selectedMessageOffset.set(null);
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
    const tid = this.store.activeThreadId();
    if (tid !== null) {
      const ok = await this.store.ensureOffsetLoaded(tid, offset);
      if (!ok) {
        this.store.showToast(t('chat.messageNotLoaded', 'Message #{0} is not loaded yet — click "Load earlier messages".', offset));
        return;
      }
      await new Promise((r) => setTimeout(r, 30));
    }
    const el = this.messageScroll?.nativeElement?.querySelector(`[data-offset="${offset}"]`);
    if (!el) {
      this.store.showToast(t('chat.messageNotLoaded', 'Message #{0} is not loaded yet — click "Load earlier messages".', offset));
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
    this.composerInput?.nativeElement.focus();
  }

  openForwardModal(commit: ChatMessageCommit): void {
    this.selectedMessageOffset.set(null);
    this.forwardCommit.set(commit);
    this.forwardFilter.set('');
  }

  closeForwardModal(): void {
    this.forwardCommit.set(null);
  }

  async confirmForward(targetThreadId: number, targetThreadName: string): Promise<void> {
    const commit = this.forwardCommit();
    if (!commit) return;

    this.forwarding.set(true);
    try {
      const decoded = decodeMessageEnvelope(commit.content, commit.preview);
      const copiedSegments = [];
      for (const seg of decoded.segments) {
        if (seg.type === 'image' || seg.type === 'video' || seg.type === 'voice' || seg.type === 'file') {
          const copied = await this.api.copyChatAttachment(targetThreadId, commit.threadId, seg.content.file);
          copiedSegments.push({
            ...seg,
            content: { ...seg.content, file: copied.path }
          });
        } else {
          copiedSegments.push(seg);
        }
      }
      const forwarded: MessageEnvelopeV2 = {
        version: 2,
        preview: decoded.preview || commit.preview || 'Forwarded message',
        segments: copiedSegments
      };
      await this.store.sendMessage(targetThreadId, forwarded);
      this.closeForwardModal();
      this.store.showToast(t('chat.forwardedTo', 'Forwarded to {0}.', targetThreadName));
    } catch {
      this.store.showToast(t('chat.forwardFailed', 'Failed to forward message. You may not have permission in the target conversation.'));
    } finally {
      this.forwarding.set(false);
    }
  }

  private resizeComposerInput(): void {
    const el = this.composerInput?.nativeElement;
    if (!el) return;
    el.style.height = 'auto';
    const nextHeight = Math.min(120, Math.max(36, el.scrollHeight));
    el.style.height = `${nextHeight}px`;
    el.style.overflowY = el.scrollHeight > 120 ? 'auto' : 'hidden';
  }

  onDraftChanged(val: string): void {
    const next = val ?? '';
    this.draftText.set(next);
    queueMicrotask(() => this.resizeComposerInput());
    const tid = this.store.activeThreadId();
    if (tid !== null && next.trim().length > 0) {
      this.store.sendTyping(tid);
    }
    const match = /(?:^|\s)@([^\s@]{0,24})$/.exec(next);
    if (match && this.threadMembers().length > 0) {
      this.mentionQuery.set(match[1]);
      this.mentionSelectedIndex.set(0);
      this.mentionOpen.set(true);
    } else {
      this.mentionOpen.set(false);
    }
  }

  selectMentionCandidate(member: ThreadMember): void {
    const replaced = this.draftText().replace(/(?:^|\s)@([^\s@]{0,24})$/, (full) => {
      const lead = full.startsWith(' ') ? ' ' : '';
      return `${lead}@${member.user.displayName} `;
    });
    this.draftText.set(replaced);
    this.pendingMentions.set(member.user.id, member.user.displayName);
    this.mentionOpen.set(false);
    queueMicrotask(() => this.resizeComposerInput());
    this.composerInput?.nativeElement.focus();
  }

  insertMention(userId: string, displayName: string): void {
    const current = this.draftText();
    const prefix = current && !current.endsWith(' ') ? ' ' : '';
    this.draftText.set(`${current}${prefix}@${displayName} `);
    this.pendingMentions.set(userId, displayName);
    queueMicrotask(() => this.resizeComposerInput());
    this.composerInput?.nativeElement.focus();
  }

  toggleEmoji(event: Event): void {
    event.stopPropagation();
    this.mediaPanelOpen.set(false);
    this.mentionOpen.set(false);
    this.headerMenuOpen.set(false);
    this.emojiOpen.update((v) => !v);
  }

  appendEmoji(emoji: string): void {
    this.draftText.update((cur) => `${cur}${emoji}`);
    queueMicrotask(() => this.resizeComposerInput());
    this.composerInput?.nativeElement.focus();
  }

  toggleMediaPanel(event: Event): void {
    event.stopPropagation();
    this.emojiOpen.set(false);
    this.mentionOpen.set(false);
    this.headerMenuOpen.set(false);
    this.mediaPanelOpen.update((v) => !v);
  }

  triggerCameraCapture(): void {
    this.mediaPanelOpen.set(false);
    const inputEl = this.cameraInput?.nativeElement;
    if (!inputEl) return;
    inputEl.click();
  }

  triggerTypedFilePicker(accept: string): void {
    this.mediaPanelOpen.set(false);
    const inputEl = this.fileInput?.nativeElement;
    if (!inputEl) return;
    inputEl.accept = accept;
    inputEl.click();
  }

  onComposerKeydown(event: KeyboardEvent, threadId: number): void {
    if (event.isComposing || event.keyCode === 229) {
      return;
    }

    if (this.mentionOpen() && this.mentionSuggestions().length > 0) {
      const len = this.mentionSuggestions().length;
      if (event.key === 'ArrowDown') {
        event.preventDefault();
        this.mentionSelectedIndex.update((i) => (i + 1) % len);
        return;
      }
      if (event.key === 'ArrowUp') {
        event.preventDefault();
        this.mentionSelectedIndex.update((i) => (i - 1 + len) % len);
        return;
      }
      if (event.key === 'Enter' || event.key === 'Tab') {
        event.preventDefault();
        this.selectMentionCandidate(this.mentionSuggestions()[this.mentionSelectedIndex()]);
        return;
      }
      if (event.key === 'Escape') {
        this.mentionOpen.set(false);
        return;
      }
    }

    if (event.key === 'Enter' && !event.shiftKey && !event.ctrlKey && this.enterToSendEnabled()) {
      event.preventDefault();
      void this.sendText(threadId);
    }
  }

  private isComposerFocused(): boolean {
    const el = this.composerInput?.nativeElement;
    return !!el && typeof document !== 'undefined' && document.activeElement === el;
  }

  onKeepComposerFocusPointerDown(event: Event): void {
    if (this.isComposerFocused()) {
      event.preventDefault();
      this.composerFocusIntentAt = Date.now();
    }
  }

  async sendText(threadId: number): Promise<void> {
    const composerEl = this.composerInput?.nativeElement;
    const draft = this.draftText();
    const domVal = composerEl?.value ?? '';
    const rawText = domVal.length > draft.length ? domVal : draft;
    const text = rawText.trim();
    if (!text) return;

    const shouldKeepFocus =
      this.isComposerFocused() ||
      (this.composerFocusIntentAt > 0 && Date.now() - this.composerFocusIntentAt < 1000);
    this.composerFocusIntentAt = 0;

    const reply = this.replyingTo() ?? undefined;
    const ats: string[] = [];
    for (const [uid, name] of this.pendingMentions.entries()) {
      if (text.includes(`@${name}`)) {
        ats.push(uid);
      }
    }

    this.draftText.set('');
    if (composerEl && composerEl.value !== '') {
      composerEl.value = '';
    }
    this.replyingTo.set(null);
    this.pendingMentions.clear();
    this.closeFloatingPopovers();
    this.stickToBottom = true;
    this.resizeComposerInput();
    if (shouldKeepFocus && composerEl && document.activeElement !== composerEl) {
      composerEl.focus({ preventScroll: true });
    }
    queueMicrotask(() => {
      this.resizeComposerInput();
      if (shouldKeepFocus && composerEl && document.activeElement !== composerEl) {
        composerEl.focus({ preventScroll: true });
      }
    });

    const envelope = buildTextEnvelope(text, reply);
    await this.store.sendMessage(threadId, envelope, ats);
  }

  async onAttachmentSelected(event: Event, threadId: number): Promise<void> {
    const inputEl = event.target as HTMLInputElement;
    const file = inputEl.files?.[0];
    inputEl.value = '';
    inputEl.removeAttribute('accept');
    if (!file) return;
    await this.uploadAndSendFile(threadId, file);
  }

  async onCameraCaptured(event: Event, threadId: number): Promise<void> {
    const inputEl = event.target as HTMLInputElement;
    const file = inputEl.files?.[0];
    inputEl.value = '';
    if (!file) return;
    await this.uploadAndSendFile(threadId, file);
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
    for (const file of files) {
      await this.uploadAndSendFile(tid, file);
    }
  }

  async onComposerPaste(event: ClipboardEvent, threadId: number): Promise<void> {
    const files = await extractDroppedFiles(event.clipboardData?.items);
    if (files.length === 0) return;
    event.preventDefault();
    for (const file of files) {
      await this.uploadAndSendFile(threadId, file);
    }
  }

  private async uploadAndSendFile(
    threadId: number,
    file: File,
    explicitKind?: 'image' | 'video' | 'voice' | 'file'
  ): Promise<void> {
    this.uploadingFile.set(true);
    try {
      const kind = explicitKind ?? this.detectAttachmentKind(file);
      const probePromise: Promise<MediaDimensions> =
        kind === 'image'
          ? probeImageDimensions(file)
          : kind === 'video'
            ? probeVideoMetadata(file)
            : Promise.resolve({});

      const [mediaMeta, uploaded] = await Promise.all([
        probePromise,
        this.api
          .getChatUploadToken(threadId, kind)
          .then((token) => this.api.uploadFileToGrant(token.uploadUrl, file))
      ]);

      let envelope: MessageEnvelopeV2;
      if (kind === 'image') {
        envelope = {
          version: 2,
          preview: '[Image]',
          segments: [
            {
              type: 'image',
              content: {
                file: uploaded.path,
                fileName: file.name,
                size: file.size,
                ...(mediaMeta.width && mediaMeta.height
                  ? { width: mediaMeta.width, height: mediaMeta.height }
                  : {})
              }
            }
          ]
        };
      } else if (kind === 'video') {
        envelope = {
          version: 2,
          preview: '[Video]',
          segments: [
            {
              type: 'video',
              content: {
                file: uploaded.path,
                fileName: file.name,
                size: file.size,
                ...(mediaMeta.width && mediaMeta.height
                  ? { width: mediaMeta.width, height: mediaMeta.height }
                  : {}),
                ...(mediaMeta.duration !== undefined ? { duration: mediaMeta.duration } : {})
              }
            }
          ]
        };
      } else if (kind === 'voice') {
        envelope = {
          version: 2,
          preview: '[Voice]',
          segments: [{ type: 'voice', content: { file: uploaded.path, fileName: file.name, size: file.size } }]
        };
      } else {
        envelope = {
          version: 2,
          preview: `[File] ${file.name}`,
          segments: [{ type: 'file', content: { file: uploaded.path, fileName: file.name, size: file.size } }]
        };
      }

      this.stickToBottom = true;
      await this.store.sendMessage(threadId, envelope);
    } catch {
      this.store.showToast(t('chat.uploadFailed', 'Failed to upload attachment.'));
    } finally {
      this.uploadingFile.set(false);
    }
  }

  async startVoiceRecording(threadId: number): Promise<void> {
    if (typeof navigator === 'undefined' || !navigator.mediaDevices?.getUserMedia) {
      this.store.showToast(t('chat.voiceUnsupported', 'Voice recording is not supported in this browser.'));
      return;
    }
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      const preferredTypes = ['audio/webm;codecs=opus', 'audio/webm', 'audio/ogg;codecs=opus', 'audio/mp4'];
      const mimeType = preferredTypes.find((t) => typeof MediaRecorder !== 'undefined' && MediaRecorder.isTypeSupported(t));
      const recorder = mimeType ? new MediaRecorder(stream, { mimeType }) : new MediaRecorder(stream);

      this.audioChunks = [];
      this.cancelRecordingFlag = false;
      this.mediaRecorder = recorder;
      this.recordingSeconds.set(0);
      this.recording.set(true);

      recorder.ondataavailable = (ev) => {
        if (ev.data.size > 0) this.audioChunks.push(ev.data);
      };

      recorder.onstop = () => {
        stream.getTracks().forEach((t) => t.stop());
        const shouldCancel = this.cancelRecordingFlag;
        const chunks = this.audioChunks;
        const actualMime = recorder.mimeType || 'audio/webm';
        this.cleanupRecorder();
        if (shouldCancel || chunks.length === 0) return;

        const ext = actualMime.includes('ogg') ? 'ogg' : actualMime.includes('mp4') ? 'm4a' : 'webm';
        const blob = new Blob(chunks, { type: actualMime });
        const file = new File([blob], `voice-${Date.now()}.${ext}`, { type: actualMime });
        void this.uploadAndSendFile(threadId, file, 'voice');
      };

      recorder.start();
      this.recordingTimer = setInterval(() => {
        const next = this.recordingSeconds() + 1;
        this.recordingSeconds.set(next);
        if (next >= 180) {
          this.stopAndSendVoiceRecording(threadId);
        }
      }, 1000);
    } catch {
      this.cleanupRecorder();
      this.store.showToast(t('chat.micDenied', 'Microphone permission was denied.'));
    }
  }

  cancelVoiceRecording(): void {
    this.cancelRecordingFlag = true;
    if (this.mediaRecorder && this.mediaRecorder.state === 'recording') {
      this.mediaRecorder.stop();
    } else {
      this.cleanupRecorder();
    }
  }

  stopAndSendVoiceRecording(_threadId: number): void {
    this.cancelRecordingFlag = false;
    if (this.mediaRecorder && this.mediaRecorder.state === 'recording') {
      this.mediaRecorder.stop();
    }
  }

  private cleanupRecorder(): void {
    if (this.recordingTimer) {
      clearInterval(this.recordingTimer);
      this.recordingTimer = null;
    }
    this.mediaRecorder = null;
    this.audioChunks = [];
    this.recording.set(false);
    this.recordingSeconds.set(0);
  }

  formatRecordingTime(seconds: number): string {
    const m = Math.floor(seconds / 60);
    const s = seconds % 60;
    return `${m}:${String(s).padStart(2, '0')}`;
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

  canInviteActive(t: ThreadSummary): boolean {
    const me = this.store.session()?.id;
    return !t.isDirectMessage && !t.banned && (t.ownerUserId === me || t.myRole === 1 || !!t.allowMemberSoftInvitation);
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
    if (payload.threadId && this.store.threads().some((t) => t.id === payload.threadId)) {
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
      if (payload.threadId && this.store.threads().some((t) => t.id === payload.threadId)) {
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

  private detectAttachmentKind(file: File): 'image' | 'video' | 'voice' | 'file' {
    const mime = (file.type || '').toLowerCase();
    if (mime.startsWith('image/')) return 'image';
    if (mime.startsWith('video/')) return 'video';
    if (mime.startsWith('audio/')) return 'voice';
    return 'file';
  }
}
