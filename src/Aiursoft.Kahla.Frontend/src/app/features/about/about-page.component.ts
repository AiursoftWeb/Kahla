import { Component, inject } from '@angular/core';
import { Router } from '@angular/router';
import { t } from '../../core/i18n/i18n';
import { KahlaStoreService } from '../../core/services/kahla-store.service';

@Component({
  selector: 'kahla-about-page',
  standalone: true,
  template: `
    <div id="view-about" class="page-wrap">
      <header class="kahla-topbar kahla-topbar-float">
        <button
          type="button"
          class="kahla-topbar-btn"
          [title]="t('about.close', 'Close about')"
          [attr.aria-label]="t('about.close', 'Close about')"
          (click)="closePage()"
        >
          <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
          <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
        </button>
        <span class="kahla-topbar-title">{{ t('about.title', 'About Kahla') }}</span>
        <span style="width: 34px;" aria-hidden="true"></span>
      </header>

      <div class="page-scroll">
        <div class="about-hero">
          <img src="/logo.svg" [alt]="t('about.logoAlt', 'Kahla logo')" class="hero-logo" />
          <h1 class="hero-title">{{ store.session()?.projectName || 'Aiursoft Kahla' }}</h1>
          <p class="hero-sub">
            {{ t('about.subtitle', 'Cross-platform, offline-first messaging powered by Aiursoft ArrayDb, AiurObserver WebSockets, and browser IndexedDB.') }}
          </p>
        </div>

        <div class="menu-section-title">{{ t('about.sessionRuntime', 'Session & Runtime') }}</div>
        <div class="menu-group">
          <div class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/></svg>
            </span>
            <span class="menu-row-body">
              <span class="menu-row-sub">{{ t('about.signedInAs', 'Signed in as') }}</span>
              <span class="menu-row-title">{{ store.session()?.displayName }} ({{ store.session()?.email }})</span>
            </span>
          </div>

          <div class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
            </span>
            <span class="menu-row-body">
              <span class="menu-row-sub">{{ t('about.authentication', 'Authentication') }}</span>
              <span class="menu-row-title">{{ store.session()?.authProvider || t('about.authLocal', 'Local') }}</span>
            </span>
          </div>

          <div class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="22 12 18 12 15 21 9 3 6 12 2 12"/></svg>
            </span>
            <span class="menu-row-body">
              <span class="menu-row-sub">{{ t('about.realtimeTransport', 'Realtime Transport') }}</span>
              <span class="menu-row-title">{{ t('about.multiplexedWs', 'Multiplexed WebSocket ({0})', store.connectionState()) }}</span>
            </span>
          </div>

          <div class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><ellipse cx="12" cy="5" rx="9" ry="3"/><path d="M21 12c0 1.66-4 3-9 3s-9-1.34-9-3"/><path d="M3 5v14c0 1.66 4 3 9 3s9-1.34 9-3V5"/></svg>
            </span>
            <span class="menu-row-body">
              <span class="menu-row-sub">{{ t('about.offlineStorage', 'Offline Storage') }}</span>
              <span class="menu-row-title">IndexedDB ([threadId, offset] + Outbox) &amp; /app/sw.js</span>
            </span>
          </div>
        </div>

        <div class="menu-section-title">{{ t('about.links', 'Links') }}</div>
        <div class="menu-group">
          <a href="/Manage/Index" class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg>
            </span>
            <span class="menu-row-title" style="flex: 1;">{{ t('about.accountSecurity', 'Account & Security') }}</span>
            <span class="menu-row-chevron" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
            </span>
          </a>

          <a href="https://github.com/aiursoftweb/kahla" target="_blank" rel="noopener noreferrer" class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="16 18 22 12 16 6"/><polyline points="8 6 2 12 8 18"/></svg>
            </span>
            <span class="menu-row-title" style="flex: 1;">{{ t('about.sourceCode', 'Source Code on GitHub') }}</span>
            <span class="menu-row-chevron" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
            </span>
          </a>
        </div>

        @if (store.session()?.canAccessAdmin) {
          <div id="about-admin-section">
            <div class="menu-section-title">{{ t('about.serverAdmin', 'Server Administration') }}</div>
            <div class="menu-group">
              <a id="about-admin-btn" class="menu-row" href="/Dashboard/Index">
                <span class="menu-icon" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="3" width="7" height="7"/><rect x="14" y="3" width="7" height="7"/><rect x="14" y="14" width="7" height="7"/><rect x="3" y="14" width="7" height="7"/></svg>
                </span>
                <span class="menu-row-body">
                  <span class="menu-row-title" style="font-weight: 600;">{{ t('about.adminDashboard', 'Admin Dashboard') }}</span>
                  <span class="menu-row-sub">{{ t('about.adminDashboardDesc', 'Open the ERP portal to manage users, roles, jobs, and server configuration') }}</span>
                </span>
                <span class="menu-row-chevron" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
                </span>
              </a>
            </div>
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

    .about-hero {
      display: flex;
      flex-direction: column;
      align-items: center;
      text-align: center;
      padding: 36px 24px 16px;
      gap: 10px;
    }

    .hero-logo {
      width: 78px;
      height: 78px;
      border-radius: 50%;
      background: #ffffff;
      box-shadow: 0 4px 16px rgba(0, 0, 0, 0.14);
      padding: 6px;
    }

    .hero-title {
      margin: 4px 0 0;
      font-size: 22px;
      font-weight: 600;
      color: var(--text-primary);
    }

    .hero-sub {
      margin: 0;
      max-width: 440px;
      font-size: 13.5px;
      color: var(--text-muted);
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
export class AboutPageComponent {
  private readonly router = inject(Router);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  closePage(): void {
    if (typeof window !== 'undefined' && window.innerWidth <= 768) {
      void this.router.navigate(['/me']);
    } else {
      void this.router.navigate(['/conversations']);
    }
  }
}
