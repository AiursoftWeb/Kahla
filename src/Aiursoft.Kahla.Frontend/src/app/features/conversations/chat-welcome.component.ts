import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { t } from '../../core/i18n/i18n';
import { KahlaStoreService } from '../../core/services/kahla-store.service';

@Component({
  selector: 'kahla-chat-welcome',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink],
  template: `
    <section class="welcome-stage" [attr.aria-label]="t('welcome.aria', 'Welcome')">
      <div class="welcome-body">
        <h2 class="welcome-title">
          {{ store.session()?.displayName ? t('welcome.title', 'Welcome back, {0}.', store.session()!.displayName) : t('welcome.titleAnonymous', 'Welcome back.') }}
        </h2>
        <img
          [src]="store.session()?.avatarUrl || '/logo.svg'"
          alt="Kahla"
          class="welcome-avatar"
        />
        <p class="welcome-sub">{{ t('welcome.sub', 'Start talking now!') }}</p>
        <div class="welcome-actions">
          <button
            type="button"
            class="welcome-pill welcome-pill-primary"
            (click)="store.newGroupModalOpen.set(true)"
          >
            {{ t('common.newGroup', 'New Group') }}
          </button>
          <a routerLink="/discover" class="welcome-pill">{{ t('welcome.findContacts', 'Find Contacts') }}</a>
        </div>
      </div>
    </section>
  `,
  styles: [`
    :host {
      display: flex;
      flex: 1;
      min-width: 0;
      height: 100%;
    }

    .welcome-stage {
      flex: 1;
      display: flex;
      flex-direction: column;
      height: 100%;
      background: var(--bg-app);
    }

    .welcome-body {
      flex: 1;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      text-align: center;
      padding: 32px;
      gap: 16px;
    }

    .welcome-avatar {
      width: 96px;
      height: 96px;
      border-radius: 50%;
      object-fit: cover;
      box-shadow: 0 4px 18px rgba(0, 0, 0, 0.16);
      background: var(--bg-surface);
    }

    .welcome-title {
      margin: 0;
      font-size: 22px;
      font-weight: 600;
      color: var(--text-primary);
    }

    .welcome-sub {
      margin: 0;
      font-size: 14.5px;
      font-weight: 600;
      color: var(--text-primary);
    }

    .welcome-actions {
      margin-top: 4px;
      display: flex;
      gap: 10px;
      flex-wrap: wrap;
      justify-content: center;
    }

    .welcome-pill,
    a.welcome-pill,
    a.welcome-pill:visited {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      height: 34px;
      padding: 0 18px;
      border-radius: 17px;
      border: 1px solid var(--border-strong, var(--border-subtle));
      background: var(--bg-surface);
      color: var(--text-primary);
      text-decoration: none;
      font-size: 13px;
      font-weight: 500;
      box-shadow: 0 1px 4px rgba(0, 0, 0, 0.08);
      transition: background 0.14s ease, color 0.14s ease, border-color 0.14s ease;
    }

    .welcome-pill:hover,
    a.welcome-pill:hover {
      background: var(--bg-surface-hover);
      border-color: var(--primary-2);
      color: var(--text-primary);
    }

    .welcome-pill-primary {
      background: var(--primary-3);
      border-color: var(--primary-3);
      color: var(--text-bubble-out);
    }

    .welcome-pill-primary:hover {
      background: var(--primary-2);
      border-color: var(--primary-2);
      color: var(--text-bubble-out);
    }
  `]
})
export class ChatWelcomeComponent {
  readonly store = inject(KahlaStoreService);
  readonly t = t;
}
