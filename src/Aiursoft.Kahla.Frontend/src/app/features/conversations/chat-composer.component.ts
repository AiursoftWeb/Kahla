import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  OnDestroy,
  ViewChild,
  computed,
  inject,
  input,
  output,
  signal
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { t } from '../../core/i18n/i18n';
import { ThreadMember } from '../../core/models/api.models';
import {
  MessageEnvelopeV2,
  MessageReplyTo,
  buildTextEnvelope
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

@Component({
  selector: 'kahla-chat-composer',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule],
  templateUrl: './chat-composer.component.html',
  styleUrl: './chat-composer.component.css'
})
export class ChatComposerComponent implements OnDestroy {
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly threadId = input.required<number>();
  readonly threadMembers = input<ThreadMember[]>([]);
  readonly replyingTo = input<MessageReplyTo | null>(null);
  readonly showScrollDown = input(false);
  readonly hasNewBelow = input(false);

  readonly replyCleared = output<void>();
  readonly scrollBottomClicked = output<void>();
  readonly messageSent = output<void>();
  readonly popoverOpened = output<void>();

  @ViewChild('fileInput') private fileInput?: ElementRef<HTMLInputElement>;
  @ViewChild('cameraInput') private cameraInput?: ElementRef<HTMLInputElement>;
  @ViewChild('composerInput') private composerInput?: ElementRef<HTMLTextAreaElement>;

  readonly draftText = signal('');
  readonly uploadingFile = signal(false);

  readonly emojiGroups = COMMON_EMOJI_GROUPS;
  readonly emojiOpen = signal(false);
  readonly activeEmojiTab = signal(COMMON_EMOJI_GROUPS[0].id);
  readonly mediaPanelOpen = signal(false);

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
  private composerFocusIntentAt = 0;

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

  ngOnDestroy(): void {
    this.cleanupRecorder();
  }

  focusInput(): void {
    this.composerInput?.nativeElement.focus();
  }

  closePopovers(): void {
    this.emojiOpen.set(false);
    this.mediaPanelOpen.set(false);
    this.mentionOpen.set(false);
  }

  resizeInput(): void {
    const el = this.composerInput?.nativeElement;
    if (!el) return;
    el.style.height = 'auto';
    const nextHeight = Math.min(120, Math.max(36, el.scrollHeight));
    el.style.height = `${nextHeight}px`;
    el.style.overflowY = el.scrollHeight > 120 ? 'auto' : 'hidden';
  }

  insertMention(userId: string, displayName: string): void {
    const current = this.draftText();
    const prefix = current && !current.endsWith(' ') ? ' ' : '';
    this.draftText.set(`${current}${prefix}@${displayName} `);
    this.pendingMentions.set(userId, displayName);
    queueMicrotask(() => this.resizeInput());
    this.composerInput?.nativeElement.focus();
  }

  async uploadFiles(threadId: number, files: File[]): Promise<void> {
    for (const file of files) {
      await this.uploadAndSendFile(threadId, file);
    }
  }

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

  onDraftChanged(val: string): void {
    const next = val ?? '';
    this.draftText.set(next);
    queueMicrotask(() => this.resizeInput());
    const tid = this.threadId();
    if (next.trim().length > 0) {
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
    queueMicrotask(() => this.resizeInput());
    this.composerInput?.nativeElement.focus();
  }

  toggleEmoji(event: Event): void {
    event.stopPropagation();
    this.mediaPanelOpen.set(false);
    this.mentionOpen.set(false);
    this.popoverOpened.emit();
    this.emojiOpen.update((v) => !v);
  }

  appendEmoji(emoji: string): void {
    this.draftText.update((cur) => `${cur}${emoji}`);
    queueMicrotask(() => this.resizeInput());
    this.composerInput?.nativeElement.focus();
  }

  toggleMediaPanel(event: Event): void {
    event.stopPropagation();
    this.emojiOpen.set(false);
    this.mentionOpen.set(false);
    this.popoverOpened.emit();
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

  onComposerKeydown(event: KeyboardEvent): void {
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
      void this.sendText();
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

  async sendText(): Promise<void> {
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
    this.replyCleared.emit();
    this.pendingMentions.clear();
    this.closePopovers();
    this.messageSent.emit();
    this.resizeInput();
    if (shouldKeepFocus && composerEl && document.activeElement !== composerEl) {
      composerEl.focus({ preventScroll: true });
    }
    queueMicrotask(() => {
      this.resizeInput();
      if (shouldKeepFocus && composerEl && document.activeElement !== composerEl) {
        composerEl.focus({ preventScroll: true });
      }
    });

    const envelope = buildTextEnvelope(text, reply);
    await this.store.sendMessage(this.threadId(), envelope, ats);
  }

  async onAttachmentSelected(event: Event): Promise<void> {
    const inputEl = event.target as HTMLInputElement;
    const file = inputEl.files?.[0];
    inputEl.value = '';
    inputEl.removeAttribute('accept');
    if (!file) return;
    await this.uploadAndSendFile(this.threadId(), file);
  }

  async onCameraCaptured(event: Event): Promise<void> {
    const inputEl = event.target as HTMLInputElement;
    const file = inputEl.files?.[0];
    inputEl.value = '';
    if (!file) return;
    await this.uploadAndSendFile(this.threadId(), file);
  }

  async onComposerPaste(event: ClipboardEvent): Promise<void> {
    const files = await extractDroppedFiles(event.clipboardData?.items);
    if (files.length === 0) return;
    event.preventDefault();
    await this.uploadFiles(this.threadId(), files);
  }

  async startVoiceRecording(): Promise<void> {
    const threadId = this.threadId();
    if (typeof navigator === 'undefined' || !navigator.mediaDevices?.getUserMedia) {
      this.store.showToast(t('chat.voiceUnsupported', 'Voice recording is not supported in this browser.'));
      return;
    }
    try {
      const stream = await navigator.mediaDevices.getUserMedia({ audio: true });
      const preferredTypes = ['audio/webm;codecs=opus', 'audio/webm', 'audio/ogg;codecs=opus', 'audio/mp4'];
      const mimeType = preferredTypes.find(
        (mime) => typeof MediaRecorder !== 'undefined' && MediaRecorder.isTypeSupported(mime)
      );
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
        stream.getTracks().forEach((track) => track.stop());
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
          this.stopAndSendVoiceRecording();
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

  stopAndSendVoiceRecording(): void {
    this.cancelRecordingFlag = false;
    if (this.mediaRecorder && this.mediaRecorder.state === 'recording') {
      this.mediaRecorder.stop();
    }
  }

  formatRecordingTime(seconds: number): string {
    const m = Math.floor(seconds / 60);
    const s = seconds % 60;
    return `${m}:${String(s).padStart(2, '0')}`;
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

      this.messageSent.emit();
      await this.store.sendMessage(threadId, envelope);
    } catch {
      this.store.showToast(t('chat.uploadFailed', 'Failed to upload attachment.'));
    } finally {
      this.uploadingFile.set(false);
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

  private detectAttachmentKind(file: File): 'image' | 'video' | 'voice' | 'file' {
    const mime = (file.type || '').toLowerCase();
    if (mime.startsWith('image/')) return 'image';
    if (mime.startsWith('video/')) return 'video';
    if (mime.startsWith('audio/')) return 'voice';
    return 'file';
  }
}
