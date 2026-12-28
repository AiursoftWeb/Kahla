import { Component, OnInit, inject } from '@angular/core';
import { Router } from '@angular/router';
import { t } from '../../core/i18n/i18n';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';

@Component({
  selector: 'kahla-blocks-page',
  standalone: true,
  template: `
    <div id="view-blocks" class="page-wrap">
      <header class="kahla-topbar kahla-topbar-float">
        <button
          type="button"
          id="btn-blocks-back"
          class="kahla-topbar-btn"
          [title]="t('common.backToContacts', 'Back to Contacts')"
          [attr.aria-label]="t('common.backToContacts', 'Back to Contacts')"
          (click)="closePage()"
        >
          <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
          <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
        </button>
        <span class="kahla-topbar-title">{{ t('blocks.title', 'Blocked Users') }}</span>
        <span style="width: 34px;" aria-hidden="true"></span>
      </header>

      <div class="page-scroll">
        <div class="menu-section-title">{{ t('blocks.countTitle', 'Blocked Users ({0})', store.blocks().length) }}</div>
        @if (store.blocks().length === 0) {
          <div class="empty-state blocks-empty">
            <svg viewBox="0 0 24 24" width="40" height="40" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" style="opacity: 0.42;"><circle cx="12" cy="12" r="10"/><line x1="4.93" y1="4.93" x2="19.07" y2="19.07"/></svg>
            <div style="font-weight: 500;">{{ t('blocks.empty', 'No blocked users') }}</div>
            <div class="muted" style="font-size: 13px;">{{ t('blocks.emptyHint', 'Users you block cannot message you directly or appear in search.') }}</div>
          </div>
        } @else {
          <div class="menu-group">
            @for (blocked of store.blocks(); track blocked.user.id) {
              <div
                class="menu-row block-row"
                [attr.data-blocked-user-id]="blocked.user.id"
                role="button"
                tabindex="0"
                (click)="openProfile(blocked.user.id)"
                (keydown.enter)="openProfile(blocked.user.id)"
              >
                <img [src]="blocked.user.avatarUrl" [alt]="blocked.user.displayName" class="avatar" />
                <div class="menu-row-body">
                  <div class="person-name truncate">{{ blocked.user.displayName }}</div>
                  <div class="menu-row-sub truncate">&#64;{{ blocked.user.userName }}</div>
                </div>
                <button
                  type="button"
                  class="btn btn-sm"
                  (click)="unblockUser($event, blocked.user.id)"
                >
                  {{ t('blocks.unblock', 'Unblock') }}
                </button>
              </div>
            }
          </div>
        }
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

    .blocks-empty {
      padding: 64px 24px;
    }

    .block-row {
      gap: 12px;
      cursor: pointer;
    }

    .block-row:hover {
      background: var(--bg-surface-hover);
    }

    .person-name {
      font-weight: 600;
      font-size: 14.5px;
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
export class BlocksPageComponent implements OnInit {
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);
  private readonly router = inject(Router);
  readonly t = t;

  ngOnInit(): void {
    void this.store.refreshContactsAndBlocks();
  }

  closePage(): void {
    void this.router.navigate(['/contacts']);
  }

  openProfile(userId: string): void {
    void this.router.navigate(['/user', userId], { state: { returnTo: '/blocks' } });
  }

  async unblockUser(event: Event, userId: string): Promise<void> {
    event.stopPropagation();
    try {
      await this.api.removeBlock(userId);
      await this.store.refreshContactsAndBlocks();
      this.store.showToast(t('toast.userUnblocked', 'User unblocked.'));
    } catch {
      this.store.showToast(t('toast.unblockFailed', 'Unable to unblock user.'));
    }
  }
}
