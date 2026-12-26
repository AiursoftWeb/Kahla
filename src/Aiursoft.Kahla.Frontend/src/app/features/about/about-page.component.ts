import { Component, inject } from '@angular/core';
import { KahlaStoreService } from '../../core/services/kahla-store.service';

@Component({
  selector: 'kahla-about-page',
  standalone: true,
  template: `
    <div id="view-about" class="page-wrap">
      <header class="kahla-topbar">
        <span style="width: 34px;"></span>
        <span class="kahla-topbar-title">About Kahla</span>
        <span style="width: 34px;"></span>
      </header>
      <div class="page-scroll">
        <div class="page-container">
        <div class="card hero-card">
          <div class="hero-top">
            <img src="/logo.svg" alt="Kahla logo" class="hero-logo" />
            <div>
              <h1 class="hero-title">{{ store.session()?.projectName || 'Aiursoft Kahla' }}</h1>
              <p class="muted hero-sub">
                Cross-platform, offline-first messaging powered by Aiursoft ArrayDb, AiurObserver WebSockets,
                and browser IndexedDB.
              </p>
            </div>
          </div>

          <div class="meta-grid">
            <div class="meta-item">
              <div class="meta-label">Signed in as</div>
              <div class="meta-value">{{ store.session()?.displayName }} ({{ store.session()?.email }})</div>
            </div>
            <div class="meta-item">
              <div class="meta-label">Authentication</div>
              <div class="meta-value">{{ store.session()?.authProvider || 'Local' }}</div>
            </div>
            <div class="meta-item">
              <div class="meta-label">Realtime Transport</div>
              <div class="meta-value">Multiplexed WebSocket ({{ store.connectionState() }})</div>
            </div>
            <div class="meta-item">
              <div class="meta-label">Offline Storage</div>
              <div class="meta-value">IndexedDB ([threadId, offset] + Outbox) &amp; /app/sw.js</div>
            </div>
          </div>

          <div class="about-links">
            <a href="/Manage/Index" class="btn">Account &amp; Security</a>
            <a href="https://github.com/aiursoftweb/kahla" target="_blank" rel="noopener noreferrer" class="btn">
              Source Code on GitHub
            </a>
          </div>
        </div>

        @if (store.session()?.canAccessAdmin) {
          <div id="about-admin-section" class="card admin-card">
            <div>
              <h2 class="section-title">Server Administration</h2>
              <p class="muted section-sub">
                Your account has administrator permissions for this Kahla instance. Open the ERP management
                portal to manage users, roles, jobs, and server configuration.
              </p>
            </div>
            <a id="about-admin-btn" class="btn btn-primary" href="/Dashboard/Index">
              Admin Dashboard
            </a>
          </div>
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
      display: flex;
      flex-direction: column;
      flex: 1;
      min-height: 0;
      height: 100%;
      overflow: hidden;
    }

    .hero-card {
      display: flex;
      flex-direction: column;
      gap: 20px;
    }

    .hero-top {
      display: flex;
      align-items: center;
      gap: 16px;
    }

    .hero-logo {
      width: 56px;
      height: 56px;
      border-radius: 14px;
      flex-shrink: 0;
    }

    .hero-title {
      margin: 0;
      font-size: 22px;
    }

    .hero-sub {
      margin: 4px 0 0;
    }

    .meta-grid {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
      gap: 12px;
    }

    .meta-item {
      padding: 12px;
      border-radius: var(--radius-sm);
      background: var(--bg-surface-2);
      border: 1px solid var(--border-subtle);
    }

    .meta-label {
      font-size: 11.5px;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--text-muted);
      margin-bottom: 4px;
    }

    .meta-value {
      font-weight: 600;
      word-break: break-word;
    }

    .about-links {
      display: flex;
      flex-wrap: wrap;
      gap: 10px;
    }

    .admin-card {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 16px;
      flex-wrap: wrap;
      border-color: var(--accent);
    }

    .section-title {
      margin: 0;
      font-size: 17px;
    }

    .section-sub {
      margin: 4px 0 0;
      max-width: 540px;
    }
  `]
})
export class AboutPageComponent {
  readonly store = inject(KahlaStoreService);
}
