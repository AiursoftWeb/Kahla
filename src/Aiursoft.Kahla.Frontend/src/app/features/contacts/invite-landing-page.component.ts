import { Component, OnDestroy, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { t } from '../../core/i18n/i18n';
import { SoftInvitePreviewResponse } from '../../core/models/api.models';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { extractInviteToken, formatInviteRemaining } from '../../core/utils/invite-utils';

@Component({
  selector: 'kahla-invite-landing-page',
  standalone: true,
  template: `
    <div id="view-invite-landing" class="page-wrap">
      <header class="kahla-topbar kahla-topbar-float">
        <button
          type="button"
          id="btn-invite-landing-back"
          class="kahla-topbar-btn"
          [title]="t('invite.backToChats', 'Back to Chats')"
          [attr.aria-label]="t('invite.backToChats', 'Back to Chats')"
          (click)="goHome()"
        >
          <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
          <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
        </button>
        <span class="kahla-topbar-title">{{ t('invite.groupInvitation', 'Group Invitation') }}</span>
        <span style="width: 34px;" aria-hidden="true"></span>
      </header>

      <div class="page-scroll landing-scroll">
        <div class="landing-center">
          @if (loading()) {
            <div class="hero-card state-card">
              <div class="spinner" aria-hidden="true"></div>
              <div class="state-title">{{ t('invite.loadingTitle', 'Loading invitation...') }}</div>
              <div class="state-sub">{{ t('invite.loadingSub', 'Checking group details and availability.') }}</div>
            </div>
          } @else if (error()) {
            <div class="hero-card state-card">
              <div class="state-icon-wrap" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="32" height="32" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="12" y1="8" x2="12" y2="12"/><line x1="12" y1="16" x2="12.01" y2="16"/></svg>
              </div>
              <h2 class="state-title">{{ t('invite.unavailableTitle', 'Invitation Unavailable') }}</h2>
              <p class="state-sub">
                {{ t('invite.unavailableSub', 'This invitation may have expired, been revoked, or was created for a different account.') }}
              </p>
              <button type="button" class="btn btn-primary hero-primary-btn" (click)="goHome()">
                {{ t('invite.backToChats', 'Back to Chats') }}
              </button>
            </div>
          } @else if (preview(); as p) {
            <article id="invite-landing-card" class="hero-card">
              <div class="hero-banner" [class.joined]="p.alreadyJoined"></div>
              <div class="hero-content">
                <img [src]="p.threadIconUrl" [alt]="p.threadName" class="hero-group-avatar" />
                <div class="eyebrow">
                  <svg viewBox="0 0 24 24" width="13" height="13" fill="none" stroke="currentColor" stroke-width="2.1" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M17 21v-2a4 4 0 0 0-4-4H5a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M23 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/></svg>
                  <span>{{ t('invite.groupInvitation', 'Group Invitation') }}</span>
                </div>
                <h2 class="hero-group-name">{{ p.threadName }}</h2>
                <div class="hero-member-count">
                  {{ p.memberCount === 1 ? t('common.memberCount', '{0} member', p.memberCount) : t('common.membersCount', '{0} members', p.memberCount) }}
                </div>

                <div class="inviter-pill">
                  <img [src]="p.inviter.avatarUrl" [alt]="p.inviter.displayName" class="inviter-avatar" />
                  <span class="inviter-text">
                    {{ t('invite.invitedBy', 'Invited by {0}', p.inviter.displayName) }}
                  </span>
                </div>

                @if (expiryLabel(p.expireTime); as exp) {
                  <span class="expiry-chip" [class.expired]="exp.expired">{{ exp.label }}</span>
                }

                <div class="hero-actions">
                  <button
                    type="button"
                    id="btn-invite-landing-join"
                    class="btn btn-primary hero-primary-btn"
                    [disabled]="joining() || (!p.alreadyJoined && expiryLabel(p.expireTime).expired)"
                    (click)="acceptInvite(p)"
                  >
                    @if (p.alreadyJoined) {
                      {{ t('invite.openGroup', 'Go to Group') }}
                    } @else if (joining()) {
                      {{ t('invite.joining', 'Joining...') }}
                    } @else if (expiryLabel(p.expireTime).expired) {
                      {{ t('invite.expired', 'Invitation Expired') }}
                    } @else {
                      {{ t('invite.joinGroup', 'Join Group') }}
                    }
                  </button>
                  <button type="button" class="btn hero-secondary-btn" (click)="goHome()">
                    {{ t('invite.notNow', 'Not Now') }}
                  </button>
                </div>
              </div>
            </article>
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

    .landing-scroll {
      display: flex;
      flex-direction: column;
    }

    .landing-center {
      flex: 1;
      display: flex;
      align-items: center;
      justify-content: center;
      padding: 24px 16px;
    }

    .hero-card {
      width: 100%;
      max-width: 420px;
      background: var(--bg-surface);
      border: 1px solid var(--border-subtle);
      border-radius: 18px;
      box-shadow: var(--shadow-md);
      overflow: hidden;
    }

    .hero-banner {
      height: 84px;
      background: linear-gradient(135deg, var(--primary-3), var(--primary-2));
    }

    .hero-banner.joined {
      background: linear-gradient(135deg, #16a34a, #4ade80);
    }

    .hero-content {
      display: flex;
      flex-direction: column;
      align-items: center;
      text-align: center;
      padding: 0 24px 24px;
      margin-top: -38px;
    }

    .hero-group-avatar {
      width: 76px;
      height: 76px;
      border-radius: 20px;
      object-fit: cover;
      background: var(--bg-surface);
      border: 4px solid var(--bg-surface);
      box-shadow: var(--shadow-sm);
    }

    .eyebrow {
      margin-top: 14px;
      display: inline-flex;
      align-items: center;
      gap: 5px;
      font-size: 11px;
      font-weight: 700;
      letter-spacing: 0.08em;
      text-transform: uppercase;
      color: var(--primary-3);
    }

    .hero-group-name {
      margin: 6px 0 4px;
      font-size: 21px;
      font-weight: 700;
      color: var(--text-primary);
      word-break: break-word;
    }

    .hero-member-count {
      font-size: 13px;
      color: var(--text-muted);
    }

    .inviter-pill {
      margin-top: 14px;
      display: inline-flex;
      align-items: center;
      gap: 8px;
      padding: 6px 12px 6px 6px;
      border-radius: 999px;
      background: var(--bg-surface-2);
      border: 1px solid var(--border-subtle);
      max-width: 100%;
    }

    .inviter-avatar {
      width: 24px;
      height: 24px;
      border-radius: 50%;
      object-fit: cover;
      flex-shrink: 0;
    }

    .inviter-text {
      font-size: 12.5px;
      color: var(--text-secondary);
      overflow: hidden;
      text-overflow: ellipsis;
      white-space: nowrap;
    }

    .expiry-chip {
      margin-top: 10px;
      padding: 3px 10px;
      border-radius: 999px;
      background: var(--accent-soft);
      color: var(--primary-3);
      font-size: 11.5px;
      font-weight: 600;
    }

    .expiry-chip.expired {
      background: var(--bg-surface-2);
      color: var(--text-muted);
    }

    .hero-actions {
      margin-top: 20px;
      width: 100%;
      display: flex;
      flex-direction: column;
      gap: 8px;
    }

    .hero-primary-btn {
      width: 100%;
      height: 44px;
      font-size: 14.5px;
      font-weight: 600;
      background: var(--primary-3);
      color: var(--text-bubble-out);
      border-color: transparent;
    }

    .hero-secondary-btn {
      width: 100%;
      height: 40px;
      background: var(--bg-surface-2);
      color: var(--text-secondary);
      border-color: var(--border-subtle);
    }

    .state-card {
      padding: 36px 24px 28px;
      display: flex;
      flex-direction: column;
      align-items: center;
      text-align: center;
      gap: 10px;
    }

    .state-icon-wrap {
      width: 56px;
      height: 56px;
      border-radius: 50%;
      background: var(--bg-surface-2);
      color: var(--text-muted);
      display: inline-flex;
      align-items: center;
      justify-content: center;
      margin-bottom: 4px;
    }

    .state-title {
      margin: 0;
      font-size: 18px;
      font-weight: 700;
      color: var(--text-primary);
    }

    .state-sub {
      margin: 0 0 10px;
      max-width: 320px;
      font-size: 13.5px;
      color: var(--text-secondary);
      line-height: 1.5;
    }

    .spinner {
      width: 28px;
      height: 28px;
      border-radius: 50%;
      border: 3px solid var(--border-subtle);
      border-top-color: var(--primary-3);
      animation: kahla-spin 0.8s linear infinite;
    }

    @keyframes kahla-spin {
      to { transform: rotate(360deg); }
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
export class InviteLandingPageComponent implements OnInit, OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(KahlaApiService);
  private readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly loading = signal(true);
  readonly joining = signal(false);
  readonly error = signal(false);
  readonly preview = signal<SoftInvitePreviewResponse | null>(null);

  private currentToken = '';
  private querySub?: Subscription;

  ngOnInit(): void {
    this.querySub = this.route.queryParamMap.subscribe((params) => {
      const token = extractInviteToken(params.get('token') ?? '');
      this.currentToken = token;
      if (!token) {
        this.loading.set(false);
        this.error.set(true);
        this.preview.set(null);
        return;
      }
      void this.loadPreview(token);
    });
  }

  ngOnDestroy(): void {
    this.querySub?.unsubscribe();
  }

  expiryLabel(iso?: string): { expired: boolean; label: string } {
    return formatInviteRemaining(iso);
  }

  goHome(): void {
    void this.router.navigate(['/conversations']);
  }

  private async loadPreview(token: string): Promise<void> {
    this.loading.set(true);
    this.error.set(false);
    try {
      const res = await this.api.inspectSoftInvite(token);
      this.preview.set(res);
    } catch {
      this.preview.set(null);
      this.error.set(true);
    } finally {
      this.loading.set(false);
    }
  }

  async acceptInvite(preview: SoftInvitePreviewResponse): Promise<void> {
    if (preview.alreadyJoined) {
      await this.router.navigate(['/conversations', preview.threadId]);
      return;
    }
    this.joining.set(true);
    try {
      const detail = await this.api.completeSoftInvite(this.currentToken);
      await this.store.refreshThreads();
      this.store.showToast(t('toast.joinedGroup', 'Joined {0}.', detail.name));
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      await this.store.refreshThreads();
      if (this.store.threads().some((t) => t.id === preview.threadId)) {
        await this.router.navigate(['/conversations', preview.threadId]);
        return;
      }
      this.error.set(true);
      this.preview.set(null);
    } finally {
      this.joining.set(false);
    }
  }
}
