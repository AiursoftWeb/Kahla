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
            {{ t('about.subtitle', 'Fast, reliable cross-platform messaging by Aiursoft.') }}
          </p>
        </div>

        <div class="menu-section-title">{{ t('about.sessionRuntime', 'Account & Status') }}</div>
        <div class="menu-group">
          @if (store.session(); as me) {
            <div class="menu-row">
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M20 21v-2a4 4 0 0 0-4-4H8a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/></svg>
              </span>
              <span class="menu-row-body">
                <span class="menu-row-sub">{{ t('about.signedInAs', 'Signed in as') }}</span>
                <span class="menu-row-title">{{ me.displayName }}{{ me.email ? ' (' + me.email + ')' : '' }}</span>
              </span>
            </div>
          }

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
              <span class="menu-row-sub">{{ t('about.connectionStatus', 'Connection') }}</span>
              <span class="menu-row-title">{{ connectionLabel() }}</span>
            </span>
          </div>

          <div class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M3 21h18"/><path d="M5 21V7l8-4v18"/><path d="M19 21V11l-6-4"/><path d="M9 9v.01"/><path d="M9 12v.01"/><path d="M9 15v.01"/><path d="M9 18v.01"/></svg>
            </span>
            <span class="menu-row-body">
              <span class="menu-row-sub">{{ t('about.entity', 'Operated by') }}</span>
              <span class="menu-row-title">AIURSOFT LIMITED</span>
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

          <a href="mailto:leadership@aiursoft.com" class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 4h16c1.1 0 2 .9 2 2v12c0 1.1-.9 2-2 2H4c-1.1 0-2-.9-2-2V6c0-1.1.9-2 2-2z"/><polyline points="22,6 12,13 2,6"/></svg>
            </span>
            <span class="menu-row-body">
              <span class="menu-row-title">{{ t('about.supportContact', 'Safety & Abuse') }}</span>
              <span class="menu-row-sub">leadership&#64;aiursoft.com</span>
            </span>
          </a>

          <a href="/terms" target="_blank" rel="noopener noreferrer" class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M14 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8z"/><polyline points="14 2 14 8 20 8"/><line x1="16" y1="13" x2="8" y2="13"/><line x1="16" y1="17" x2="8" y2="17"/></svg>
            </span>
            <span class="menu-row-title" style="flex: 1;">{{ t('legal.terms', 'Terms of Service') }}</span>
            <span class="menu-row-chevron" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
            </span>
          </a>

          <a href="/aup" target="_blank" rel="noopener noreferrer" class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/><line x1="12" y1="8" x2="12" y2="12"/><line x1="12" y1="16" x2="12.01" y2="16"/></svg>
            </span>
            <span class="menu-row-title" style="flex: 1;">{{ t('legal.aup', 'Acceptable Use & Safety') }}</span>
            <span class="menu-row-chevron" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
            </span>
          </a>

          <a href="/privacy" target="_blank" rel="noopener noreferrer" class="menu-row">
            <span class="menu-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
            </span>
            <span class="menu-row-title" style="flex: 1;">{{ t('legal.privacy', 'Privacy Notice') }}</span>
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
                  <span class="menu-row-sub">{{ t('about.adminDashboardDesc', 'Open the administration portal to manage users, roles, jobs, and server settings') }}</span>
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

  connectionLabel(): string {
    switch (this.store.connectionState()) {
      case 'connected':
        return t('about.statusConnected', 'Connected');
      case 'connecting':
        return t('about.statusConnecting', 'Connecting...');
      default:
        return t('about.statusOffline', 'Offline');
    }
  }

  closePage(): void {
    if (typeof window !== 'undefined' && window.innerWidth <= 768) {
      void this.router.navigate(['/me']);
    } else {
      void this.router.navigate(['/conversations']);
    }
  }
}
