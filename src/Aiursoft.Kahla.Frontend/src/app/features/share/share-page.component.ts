import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { t } from '../../core/i18n/i18n';
import { buildTextEnvelope } from '../../core/protocol/message-protocol';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';

@Component({
  selector: 'kahla-share-page',
  standalone: true,
  imports: [FormsModule, KahlaThreadAvatarComponent],
  template: `
    <div id="view-share" class="page-wrap">
      <header class="kahla-topbar kahla-topbar-float">
        <button
          type="button"
          class="kahla-topbar-btn"
          [title]="t('share.close', 'Close share view')"
          [attr.aria-label]="t('share.close', 'Close share view')"
          (click)="close()"
        >
          <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
          <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
        </button>
        <span class="kahla-topbar-title">{{ t('share.title', 'Share to Kahla') }}</span>
        <span style="width: 34px;" aria-hidden="true"></span>
      </header>

      <div class="page-scroll">
        <div class="menu-section-title">{{ t('share.messageTitle', 'Message to Share') }}</div>
        <div class="menu-group">
          <div class="menu-row share-editor-row">
            <textarea
              id="share-message-input"
              class="textarea"
              rows="4"
              [(ngModel)]="shareText"
              [placeholder]="t('share.placeholder', 'Write or edit the content to share...')"
            ></textarea>
          </div>
        </div>

        <div class="menu-section-title">{{ t('share.chooseConversation', 'Choose a Conversation') }}</div>
        <div class="menu-group">
          <div class="menu-row search-row">
            <input
              id="share-filter-input"
              class="input"
              type="search"
              [ngModel]="filterQuery()"
              (ngModelChange)="filterQuery.set($event)"
              [placeholder]="t('share.filterPlaceholder', 'Filter conversations...')"
            />
          </div>

          @if (filteredThreads().length === 0) {
            <div class="menu-row">
              <span class="muted">{{ t('share.noMatches', 'No conversations match your filter.') }}</span>
            </div>
          } @else {
            @for (thread of filteredThreads(); track thread.id) {
              <button
                type="button"
                class="menu-row share-target-row"
                [attr.data-share-thread-id]="thread.id"
                [disabled]="sending() || !shareText.trim()"
                (click)="sendToThread(thread.id, thread.name)"
              >
                <kahla-thread-avatar
                  [iconUrl]="thread.iconUrl"
                  [name]="thread.name"
                  [isDirectMessage]="thread.isDirectMessage"
                  [hasCustomIcon]="!!thread.hasCustomIcon"
                  [memberAvatarUrls]="thread.memberAvatarUrls ?? []"
                  [size]="40"
                />
                <span class="menu-row-body">
                  <span class="menu-row-title truncate">{{ thread.name }}</span>
                  <span class="menu-row-sub">
                    {{ thread.isDirectMessage ? t('common.directMessage', 'Direct Message') : t('common.membersCount', '{0} members', thread.memberCount) }}
                  </span>
                </span>
                <span class="btn btn-sm btn-primary">{{ t('common.send', 'Send') }}</span>
              </button>
            }
          }
        </div>
      </div>
    </div>
  `,
  styles: [`
    :host {
      display: flex;
      flex-direction: column;
      flex: 1;
      min-height: 0;
      height: 100%;
      width: 100%;
      overflow: hidden;
    }

    .page-wrap {
      position: relative;
      display: flex;
      flex-direction: column;
      flex: 1;
      min-height: 0;
      height: 100%;
      overflow: hidden;
      background: var(--bg-app);
    }

    .back-icon-mobile {
      display: none;
    }

    .share-editor-row,
    .search-row {
      padding-top: 12px;
      padding-bottom: 12px;
    }

    .share-target-row {
      cursor: pointer;
    }

    @media (max-width: 768px) {
      .close-icon-desktop {
        display: none;
      }

      .back-icon-mobile {
        display: inline;
      }
    }
  `]
})
export class SharePageComponent implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  shareText = '';
  readonly filterQuery = signal('');
  readonly sending = signal(false);

  readonly filteredThreads = computed(() => {
    const q = this.filterQuery().trim().toLowerCase();
    const list = this.store.threads();
    if (!q) return list;
    return list.filter((t) => t.name.toLowerCase().includes(q));
  });

  ngOnInit(): void {
    const params = this.route.snapshot.queryParamMap;
    const parts: string[] = [];
    const title = params.get('title')?.trim();
    const text = params.get('text')?.trim();
    const url = params.get('url')?.trim();
    if (title) parts.push(title);
    if (text && text !== title) parts.push(text);
    if (url && !parts.some((p) => p.includes(url))) parts.push(url);
    this.shareText = parts.join('\n');
  }

  close(): void {
    void this.router.navigate(['/conversations']);
  }

  async sendToThread(threadId: number, threadName: string): Promise<void> {
    const content = this.shareText.trim();
    if (!content) return;
    this.sending.set(true);
    try {
      await this.store.sendMessage(threadId, buildTextEnvelope(content));
      this.store.showToast(t('share.sharedToast', 'Shared to {0}.', threadName));
      await this.router.navigate(['/conversations', threadId]);
    } catch {
      this.store.showToast(t('share.failedToast', 'Failed to share message.'));
    } finally {
      this.sending.set(false);
    }
  }
}
