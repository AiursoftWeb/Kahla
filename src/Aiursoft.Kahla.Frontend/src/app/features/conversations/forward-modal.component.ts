import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { t } from '../../core/i18n/i18n';
import { ChatMessageCommit } from '../../core/models/api.models';
import { MessageEnvelopeV2, decodeMessageEnvelope } from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';

@Component({
  selector: 'kahla-forward-modal',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, KahlaThreadAvatarComponent],
  template: `
    <div class="modal-backdrop" (click)="closed.emit()">
      <div id="forward-modal" class="modal-card popup-menu" (click)="$event.stopPropagation()">
        <div class="forward-header">
          <h3 class="forward-title">{{ t('chat.forwardMessage', 'Forward message') }}</h3>
          <button type="button" class="btn btn-sm btn-ghost" (click)="closed.emit()">&times;</button>
        </div>
        <input
          class="input forward-filter"
          type="search"
          [ngModel]="filterText()"
          (ngModelChange)="filterText.set($event)"
          [placeholder]="t('chat.searchTargetPlaceholder', 'Search target conversation...')"
        />
        <div class="forward-list">
          @for (target of targetThreads(); track target.id) {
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
              <span class="truncate forward-target-name">{{ target.name }}</span>
              <span class="btn btn-sm btn-primary">{{ forwarding() ? '...' : t('common.send', 'Send') }}</span>
            </button>
          }
        </div>
      </div>
    </div>
  `,
  styles: [`
    .forward-header {
      display: flex;
      align-items: center;
      justify-content: space-between;
    }

    .forward-title {
      margin: 0;
      font-size: 16.5px;
    }

    .forward-filter {
      margin: 10px 0;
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

    .forward-target-name {
      flex: 1;
      text-align: start;
      font-weight: 500;
    }
  `]
})
export class ForwardModalComponent {
  private readonly api = inject(KahlaApiService);
  private readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly commit = input.required<ChatMessageCommit>();
  readonly closed = output<void>();

  readonly filterText = signal('');
  readonly forwarding = signal(false);

  readonly targetThreads = computed(() => {
    const q = this.filterText().trim().toLowerCase();
    const list = this.store.threads();
    if (!q) return list;
    return list.filter((th) => th.name.toLowerCase().includes(q));
  });

  async confirmForward(targetThreadId: number, targetThreadName: string): Promise<void> {
    const commit = this.commit();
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
      this.closed.emit();
      this.store.showToast(t('chat.forwardedTo', 'Forwarded to {0}.', targetThreadName));
    } catch {
      this.store.showToast(t('chat.forwardFailed', 'Failed to forward message. You may not have permission in the target conversation.'));
    } finally {
      this.forwarding.set(false);
    }
  }
}
