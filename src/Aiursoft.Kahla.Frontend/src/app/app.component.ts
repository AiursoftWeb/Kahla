import { Component, OnInit, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { KahlaStoreService } from './core/services/kahla-store.service';

@Component({
  selector: 'kahla-root',
  standalone: true,
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <div class="shell">
      <aside class="nav-rail" aria-label="Primary navigation">
        <div class="brand-row">
          <div class="brand-mark">
            <img src="/logo.svg" alt="Kahla" class="brand-logo" />
            <div class="brand-copy">
              <div class="brand-name truncate">{{ store.session()?.projectName || 'Kahla' }}</div>
              <div
                id="kahla-conn-status"
                class="conn-pill"
                [attr.data-state]="store.connectionState()"
              >
                <span class="conn-dot"></span>
                <span>{{ connectionLabel() }}</span>
              </div>
            </div>
          </div>
        </div>

        <nav class="nav-links">
          <a
            class="kahla-nav-link"
            data-route="conversations"
            routerLink="/conversations"
            routerLinkActive="active"
          >
            <span class="nav-icon" aria-hidden="true">&#128172;</span>
            <span class="nav-label">Chats</span>
            @if (store.totalUnreadCount() > 0) {
              <span class="badge nav-badge">{{ store.totalUnreadCount() }}</span>
            }
          </a>

          <a
            class="kahla-nav-link"
            data-route="contacts"
            routerLink="/contacts"
            routerLinkActive="active"
          >
            <span class="nav-icon" aria-hidden="true">&#128101;</span>
            <span class="nav-label">Contacts</span>
          </a>

          <a
            class="kahla-nav-link"
            data-route="settings"
            routerLink="/settings"
            routerLinkActive="active"
          >
            <span class="nav-icon" aria-hidden="true">&#9881;</span>
            <span class="nav-label">Settings</span>
          </a>

          <a
            class="kahla-nav-link"
            data-route="about"
            routerLink="/about"
            routerLinkActive="active"
          >
            <span class="nav-icon" aria-hidden="true">&#8505;</span>
            <span class="nav-label">About</span>
          </a>
        </nav>

        <div class="rail-footer">
          @if (store.session(); as me) {
            <div class="user-card">
              <img [src]="me.avatarUrl" [alt]="me.displayName" class="avatar avatar-sm" />
              <div class="user-meta">
                <div class="user-name truncate">{{ me.displayName }}</div>
                <div id="kahla-user-email" class="user-email truncate">{{ me.email }}</div>
              </div>
            </div>
          } @else {
            <div class="user-card">
              <div class="user-meta">
                <div id="kahla-user-email" class="user-email truncate"></div>
              </div>
            </div>
          }

          <div class="footer-actions">
            <a href="/Manage/Index" class="rail-action-btn">Account</a>
            <form
              #signOutForm
              method="post"
              action="/Account/LogOff"
              (submit)="onSignOut($event, signOutForm)"
            >
              <button type="submit" class="rail-action-btn rail-action-danger">Sign out</button>
            </form>
          </div>
        </div>
      </aside>

      <main class="main-stage">
        <router-outlet />
      </main>

      @if (store.toastMessage(); as toast) {
        <div id="kahla-toast" class="toast" role="status">{{ toast }}</div>
      }
    </div>
  `,
  styles: [`
    .shell {
      display: flex;
      width: 100%;
      height: 100%;
      overflow: hidden;
      background: var(--bg-app);
    }

    .nav-rail {
      width: 236px;
      flex-shrink: 0;
      display: flex;
      flex-direction: column;
      background: var(--bg-sidebar);
      color: var(--text-sidebar);
      border-right: 1px solid rgba(148, 163, 184, 0.14);
      padding: 16px 12px;
      gap: 14px;
    }

    .brand-row {
      padding: 2px 6px 10px;
      border-bottom: 1px solid rgba(148, 163, 184, 0.14);
    }

    .brand-mark {
      display: flex;
      align-items: center;
      gap: 10px;
    }

    .brand-logo {
      width: 34px;
      height: 34px;
      border-radius: 10px;
      flex-shrink: 0;
    }

    .brand-copy {
      min-width: 0;
      flex: 1;
    }

    .brand-name {
      color: var(--text-sidebar-strong);
      font-weight: 700;
      font-size: 15px;
    }

    .conn-pill {
      display: inline-flex;
      align-items: center;
      gap: 6px;
      font-size: 11.5px;
      margin-top: 2px;
      color: var(--text-sidebar);
    }

    .conn-dot {
      width: 8px;
      height: 8px;
      border-radius: 50%;
      background: #94a3b8;
    }

    .conn-pill[data-state='connected'] .conn-dot {
      background: #22c55e;
      box-shadow: 0 0 0 3px rgba(34, 197, 94, 0.22);
    }

    .conn-pill[data-state='connecting'] .conn-dot {
      background: #f59e0b;
    }

    .conn-pill[data-state='offline'] .conn-dot {
      background: #ef4444;
    }

    .nav-links {
      display: flex;
      flex-direction: column;
      gap: 4px;
      flex: 1;
    }

    .kahla-nav-link {
      display: flex;
      align-items: center;
      gap: 10px;
      padding: 10px 12px;
      border-radius: 10px;
      color: var(--text-sidebar);
      font-weight: 500;
      transition: background 0.15s ease, color 0.15s ease;
    }

    .kahla-nav-link:hover {
      background: var(--bg-sidebar-hover);
      color: var(--text-sidebar-strong);
    }

    .kahla-nav-link.active {
      background: var(--bg-sidebar-active);
      color: var(--text-sidebar-strong);
    }

    .nav-icon {
      width: 20px;
      text-align: center;
      font-size: 15px;
      flex-shrink: 0;
    }

    .nav-badge {
      margin-left: auto;
    }

    .rail-footer {
      border-top: 1px solid rgba(148, 163, 184, 0.14);
      padding-top: 12px;
      display: flex;
      flex-direction: column;
      gap: 10px;
    }

    .user-card {
      display: flex;
      align-items: center;
      gap: 9px;
      min-width: 0;
    }

    .user-meta {
      min-width: 0;
      flex: 1;
    }

    .user-name {
      color: var(--text-sidebar-strong);
      font-weight: 600;
      font-size: 13px;
    }

    .user-email {
      color: var(--text-sidebar);
      font-size: 11.5px;
    }

    .footer-actions {
      display: flex;
      gap: 6px;
    }

    .footer-actions form {
      flex: 1;
      display: flex;
    }

    .rail-action-btn {
      flex: 1;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      padding: 7px 10px;
      border-radius: 8px;
      border: 1px solid rgba(148, 163, 184, 0.25);
      background: transparent;
      color: var(--text-sidebar-strong);
      font-size: 12px;
      font-weight: 500;
      text-align: center;
    }

    .rail-action-btn:hover {
      background: var(--bg-sidebar-hover);
    }

    .rail-action-danger:hover {
      border-color: rgba(239, 68, 68, 0.55);
      color: #fecaca;
    }

    .main-stage {
      flex: 1;
      min-width: 0;
      height: 100%;
      overflow: hidden;
      display: flex;
      flex-direction: column;
    }

    .toast {
      position: fixed;
      bottom: 20px;
      right: 20px;
      max-width: min(360px, calc(100vw - 32px));
      padding: 11px 16px;
      border-radius: 10px;
      background: #0f172a;
      color: #f8fafc;
      font-size: 13px;
      box-shadow: 0 10px 26px rgba(0, 0, 0, 0.3);
      z-index: 2000;
    }

    @media (max-width: 768px) {
      .shell {
        flex-direction: column-reverse;
      }

      .nav-rail {
        width: 100%;
        flex-direction: row;
        align-items: center;
        padding: 6px 8px;
        gap: 6px;
        border-right: none;
        border-top: 1px solid rgba(148, 163, 184, 0.18);
      }

      .brand-row,
      .rail-footer {
        display: none;
      }

      .nav-links {
        flex-direction: row;
        justify-content: space-around;
        gap: 4px;
      }

      .kahla-nav-link {
        flex: 1;
        flex-direction: column;
        gap: 2px;
        padding: 6px 4px;
        font-size: 11px;
        position: relative;
      }

      .nav-badge {
        position: absolute;
        top: 2px;
        right: 12px;
      }

      .toast {
        bottom: 72px;
        right: 12px;
      }
    }
  `]
})
export class AppComponent implements OnInit {
  readonly store = inject(KahlaStoreService);

  ngOnInit(): void {
    void this.store.initialize();
  }

  connectionLabel(): string {
    switch (this.store.connectionState()) {
      case 'connected':
        return 'Online';
      case 'connecting':
        return 'Reconnecting...';
      default:
        return 'Offline';
    }
  }

  async onSignOut(event: Event, form: HTMLFormElement): Promise<void> {
    event.preventDefault();
    try {
      await this.store.prepareSignOut();
    } finally {
      form.submit();
    }
  }
}
