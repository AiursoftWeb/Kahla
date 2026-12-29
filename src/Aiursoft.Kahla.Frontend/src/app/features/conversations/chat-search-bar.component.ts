import {
  AfterViewInit,
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  ViewChild,
  inject,
  input,
  output,
  signal
} from '@angular/core';
import { FormsModule } from '@angular/forms';
import { getCurrentLocale, t } from '../../core/i18n/i18n';
import { ChatMessageCommit } from '../../core/models/api.models';
import { KahlaStoreService } from '../../core/services/kahla-store.service';

@Component({
  selector: 'kahla-chat-search-bar',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule],
  template: `
    <div id="chat-search-bar" class="chat-search-bar" (click)="$event.stopPropagation()">
      <div class="chat-search-input-row">
        <svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" class="search-icon-muted" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
        <input
          #chatSearchInput
          id="chat-search-input"
          type="text"
          class="chat-search-input"
          [placeholder]="t('chat.searchPlaceholder', 'Search cached messages...')"
          [ngModel]="query()"
          (ngModelChange)="onQueryChanged($event)"
        />
        @if (query().trim()) {
          <span class="chat-search-count">
            {{ results().length === 1 ? t('chat.matchCount', '{0} match', results().length) : t('chat.matchesCount', '{0} matches', results().length) }}
          </span>
        }
        <button
          type="button"
          class="btn btn-sm btn-ghost chat-search-close"
          [attr.aria-label]="t('chat.closeSearch', 'Close search')"
          (click)="closed.emit()"
        >
          {{ t('common.close', 'Close') }}
        </button>
      </div>
      @if (query().trim()) {
        <div class="chat-search-results">
          @if (results().length === 0) {
            <div class="chat-search-empty">{{ t('chat.noSearchMatches', 'No matching cached messages.') }}</div>
          } @else {
            @for (hit of results(); track hit.offset) {
              <button
                type="button"
                class="chat-search-hit"
                [attr.data-search-offset]="hit.offset"
                (click)="hitSelected.emit(hit.offset)"
              >
                <div class="chat-search-hit-top">
                  <span class="chat-search-sender truncate">{{ hit.senderDisplayName }}</span>
                  <span class="chat-search-meta">#{{ hit.offset }} &middot; {{ formatHitTime(hit.sendTime) }}</span>
                </div>
                <div class="chat-search-preview truncate">{{ hit.preview }}</div>
              </button>
            }
          }
        </div>
      }
    </div>
  `,
  styles: [`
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

    @media (max-width: 768px) {
      .chat-search-input {
        font-size: 16px;
        line-height: 22px;
      }
    }
  `]
})
export class ChatSearchBarComponent implements AfterViewInit {
  private readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly threadId = input.required<number>();
  readonly closed = output<void>();
  readonly hitSelected = output<number>();

  @ViewChild('chatSearchInput') private chatSearchInput?: ElementRef<HTMLInputElement>;

  readonly query = signal('');
  readonly results = signal<ChatMessageCommit[]>([]);
  private searchSeq = 0;

  ngAfterViewInit(): void {
    setTimeout(() => this.chatSearchInput?.nativeElement.focus(), 0);
  }

  async onQueryChanged(value: string): Promise<void> {
    const q = value ?? '';
    this.query.set(q);
    const tid = this.threadId();
    const seq = ++this.searchSeq;
    if (!q.trim()) {
      this.results.set([]);
      return;
    }
    const hits = await this.store.searchThreadMessages(tid, q);
    if (seq === this.searchSeq && this.threadId() === tid) {
      this.results.set(hits);
    }
  }

  formatHitTime(iso: string): string {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    return d.toLocaleTimeString(getCurrentLocale(), { hour: 'numeric', minute: '2-digit' });
  }
}
