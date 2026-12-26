import { Component, HostListener, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { Subscription, filter } from 'rxjs';
import { ThreadSummary } from './core/models/api.models';
import { KahlaApiService } from './core/services/kahla-api.service';
import { BeforeInstallPromptEvent, KahlaStoreService } from './core/services/kahla-store.service';

@Component({
  selector: 'kahla-root',
  standalone: true,
  imports: [FormsModule, RouterOutlet, RouterLink, RouterLinkActive],
  template: `
    <div class="shell" [attr.data-mobile-view]="mobileView()">
      <span id="kahla-user-email" class="sr-only">{{ store.session()?.email || '' }}</span>

      <aside class="left-pane" aria-label="Kahla navigation and conversations">
        <header class="kahla-topbar left-topbar">
          <div class="topbar-left">
            <img src="/logo.svg" alt="Kahla" class="topbar-logo" />
            <span
              id="kahla-conn-status"
              class="conn-indicator"
              [attr.data-state]="store.connectionState()"
              [title]="connectionLabel()"
            >
              <span class="conn-dot"></span>
              @if (store.connectionState() === 'connecting') {
                <span class="conn-spinner" aria-hidden="true"></span>
              }
            </span>
          </div>

          <div class="kahla-topbar-title truncate">{{ headerTitle() }}</div>

          <div class="topbar-right">
            <button
              id="btn-new-group"
              type="button"
              class="kahla-topbar-btn"
              title="Create new group"
              aria-label="Create new group"
              (click)="openNewGroupModal()"
            >
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="12" y1="5" x2="12" y2="19"/><line x1="5" y1="12" x2="19" y2="12"/></svg>
            </button>

            <form
              #signOutForm
              method="post"
              action="/Account/LogOff"
              class="signout-form"
              (submit)="onSignOut($event, signOutForm)"
            >
              <button
                type="submit"
                class="kahla-topbar-btn"
                title="Sign out"
                aria-label="Sign out"
              >
                <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" y1="12" x2="9" y2="12"/></svg>
              </button>
            </form>
          </div>
        </header>

        <div class="left-search">
          <div class="search-box">
            <svg class="search-icon" viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><circle cx="11" cy="11" r="8"/><line x1="21" y1="21" x2="16.65" y2="16.65"/></svg>
            <input
              class="search-input"
              type="search"
              [ngModel]="filterText()"
              (ngModelChange)="filterText.set($event)"
              placeholder="Search conversations..."
              aria-label="Search conversations"
            />
            @if (filterText()) {
              <button
                type="button"
                class="search-clear"
                aria-label="Clear search"
                (click)="filterText.set('')"
              >
                &times;
              </button>
            }
          </div>
        </div>

        <div class="thread-items" role="list">
          @if (filteredThreads().length === 0) {
            <div class="empty-state list-empty">
              <svg viewBox="0 0 24 24" width="32" height="32" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" style="opacity: 0.45;"><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/></svg>
              <div style="font-weight: 500;">No conversations yet</div>
              <div class="muted" style="font-size: 12.5px;">
                Start talking by creating a group or discovering users in Contacts.
              </div>
            </div>
          } @else {
            @for (thread of filteredThreads(); track thread.id) {
              <button
                type="button"
                role="listitem"
                class="thread-item"
                [attr.data-thread-id]="thread.id"
                [class.active]="isThreadSelected(thread.id)"
                [class.pinned]="thread.pinned"
                (click)="openThread(thread.id)"
              >
                <div class="thread-avatar-wrap">
                  <img [src]="thread.iconUrl" [alt]="thread.name" class="thread-avatar" />
                  @if (thread.isDirectMessage) {
                    <span class="presence-dot" [class.online]="store.connectionState() === 'connected'" aria-hidden="true"></span>
                  }
                </div>

                <div class="thread-item-body">
                  <div class="thread-top">
                    <span class="thread-name truncate">
                      @if (thread.pinned) {
                        <span class="pin-icon" title="Pinned" aria-label="Pinned">
                          <svg viewBox="0 0 24 24" width="12" height="12" fill="currentColor" aria-hidden="true"><path d="M16 3a1 1 0 0 1 .707 1.707L15 6.414V11l2.293 2.293A1 1 0 0 1 16.586 15H13v6a1 1 0 1 1-2 0v-6H7.414a1 1 0 0 1-.707-1.707L9 11V6.414L7.293 4.707A1 1 0 0 1 8 3h8z"/></svg>
                        </span>
                      }
                      {{ thread.name }}
                    </span>
                    <span class="thread-time">{{ formatShortTime(thread.lastMessageTime || thread.createTime) }}</span>
                  </div>

                  <div class="thread-bottom">
                    <span class="thread-preview truncate">
                      @if (thread.lastMessagePreview) {
                        <span class="dir-arrow" [class.outgoing]="isMyLastMessage(thread)">
                          {{ isMyLastMessage(thread) ? '›' : '‹' }}
                        </span>
                        <span>{{ thread.lastMessagePreview }}</span>
                      } @else {
                        <span class="preview-empty">No messages yet. Start talking!</span>
                      }
                    </span>

                    <div class="thread-badges">
                      @if (thread.muted) {
                        <span class="muted-icon" title="Muted" aria-label="Muted">
                          <svg viewBox="0 0 24 24" width="12" height="12" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M11 5 6 9H2v6h4l5 4V5Z"/><line x1="22" y1="9" x2="16" y2="15"/><line x1="16" y1="9" x2="22" y2="15"/></svg>
                        </span>
                      }
                      @if (store.atMeThreads()[thread.id]) {
                        <span class="badge badge-at" title="Mentioned you">&#64;</span>
                      }
                      @if (thread.unreadCount > 0) {
                        <span class="badge" [class.badge-muted]="thread.muted">
                          {{ thread.unreadCount > 99 ? '99+' : thread.unreadCount }}
                        </span>
                      }
                    </div>
                  </div>
                </div>
              </button>
            }
          }
        </div>

        <nav class="kahla-bottombar bottom-nav" aria-label="Primary navigation">
          <a
            class="kahla-nav-link"
            data-route="conversations"
            routerLink="/conversations"
            routerLinkActive="active"
          >
            <span class="nav-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/></svg>
              @if (store.totalUnreadCount() > 0) {
                <span class="nav-badge">{{ store.totalUnreadCount() > 99 ? '99+' : store.totalUnreadCount() }}</span>
              }
            </span>
            <span class="nav-label">Kahla</span>
          </a>

          <a
            class="kahla-nav-link"
            data-route="contacts"
            routerLink="/contacts"
            routerLinkActive="active"
          >
            <span class="nav-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M22 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/></svg>
            </span>
            <span class="nav-label">Contacts</span>
          </a>

          <a
            class="kahla-nav-link"
            data-route="settings"
            routerLink="/settings"
            routerLinkActive="active"
          >
            <span class="nav-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="3"/><path d="M19.4 15a1.65 1.65 0 0 0 .33 1.82l.06.06a2 2 0 0 1 0 2.83 2 2 0 0 1-2.83 0l-.06-.06a1.65 1.65 0 0 0-1.82-.33 1.65 1.65 0 0 0-1 1.51V21a2 2 0 0 1-2 2 2 2 0 0 1-2-2v-.09A1.65 1.65 0 0 0 9 19.4a1.65 1.65 0 0 0-1.82.33l-.06.06a2 2 0 0 1-2.83 0 2 2 0 0 1 0-2.83l.06-.06a1.65 1.65 0 0 0 .33-1.82 1.65 1.65 0 0 0-1.51-1H3a2 2 0 0 1-2-2 2 2 0 0 1 2-2h.09A1.65 1.65 0 0 0 4.6 9a1.65 1.65 0 0 0-.33-1.82l-.06-.06a2 2 0 0 1 0-2.83 2 2 0 0 1 2.83 0l.06.06a1.65 1.65 0 0 0 1.82.33H9a1.65 1.65 0 0 0 1-1.51V3a2 2 0 0 1 2-2 2 2 0 0 1 2 2v.09a1.65 1.65 0 0 0 1 1.51 1.65 1.65 0 0 0 1.82-.33l.06-.06a2 2 0 0 1 2.83 0 2 2 0 0 1 0 2.83l-.06.06a1.65 1.65 0 0 0-.33 1.82V9a1.65 1.65 0 0 0 1.51 1H21a2 2 0 0 1 2 2 2 2 0 0 1-2 2h-.09a1.65 1.65 0 0 0-1.51 1z"/></svg>
            </span>
            <span class="nav-label">Settings</span>
          </a>

          <a
            class="kahla-nav-link"
            data-route="about"
            routerLink="/about"
            routerLinkActive="active"
          >
            <span class="nav-icon" aria-hidden="true">
              <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="12" y1="16" x2="12" y2="12"/><line x1="12" y1="8" x2="12.01" y2="8"/></svg>
            </span>
            <span class="nav-label">About</span>
          </a>
        </nav>
      </aside>

      <main class="right-pane">
        <router-outlet />
      </main>

      @if (store.toastMessage(); as toast) {
        <div id="kahla-toast" class="toast" role="status">{{ toast }}</div>
      }
    </div>

    @if (store.newGroupModalOpen()) {
      <div class="modal-backdrop" (click)="closeNewGroupModal()">
        <div class="modal-card" (click)="$event.stopPropagation()">
          <h3 style="margin: 0 0 14px; font-size: 17px;">Create New Group</h3>
          <form (submit)="submitCreateGroup($event)">
            <label style="display: block; margin-bottom: 12px;">
              <div style="font-size: 12.5px; font-weight: 600; margin-bottom: 5px; color: var(--text-secondary);">
                Group Name
              </div>
              <input
                id="new-group-name-input"
                class="input"
                type="text"
                [(ngModel)]="newGroupName"
                name="newGroupName"
                maxlength="64"
                required
                placeholder="e.g. Engineering Team"
              />
            </label>

            <label class="switch-row">
              <span>Allow direct join without invite</span>
              <input type="checkbox" [(ngModel)]="newGroupDirectJoin" name="newGroupDirectJoin" />
            </label>
            <label class="switch-row">
              <span>Allow finding group in search</span>
              <input type="checkbox" [(ngModel)]="newGroupSearchable" name="newGroupSearchable" />
            </label>
            <label class="switch-row">
              <span>Allow members to create soft invites</span>
              <input type="checkbox" [(ngModel)]="newGroupSoftInvite" name="newGroupSoftInvite" />
            </label>
            <label class="switch-row">
              <span>Allow members to send messages</span>
              <input type="checkbox" [(ngModel)]="newGroupMembersSend" name="newGroupMembersSend" />
            </label>
            <label class="switch-row">
              <span>Allow members to view member list</span>
              <input type="checkbox" [(ngModel)]="newGroupMembersList" name="newGroupMembersList" />
            </label>

            <div class="modal-actions">
              <button type="button" class="btn" (click)="closeNewGroupModal()">Cancel</button>
              <button
                id="btn-create-group-submit"
                type="submit"
                class="btn btn-primary"
                [disabled]="creatingGroup() || !newGroupName.trim()"
              >
                {{ creatingGroup() ? 'Creating...' : 'Create Group' }}
              </button>
            </div>
          </form>
        </div>
      </div>
    }
  `,
  styles: [`
    .shell {
      display: flex;
      width: 100%;
      height: 100%;
      overflow: hidden;
      background: var(--bg-app);
    }

    .left-pane {
      width: clamp(320px, 33vw, 420px);
      flex-shrink: 0;
      display: flex;
      flex-direction: column;
      height: 100%;
      background: var(--bg-surface);
      border-right: 1px solid var(--border-subtle);
      z-index: 15;
    }

    .topbar-left {
      display: flex;
      align-items: center;
      gap: 8px;
      min-width: 72px;
    }

    .topbar-logo {
      width: 26px;
      height: 26px;
      border-radius: 50%;
      background: #ffffff;
      box-shadow: 0 1px 4px rgba(0, 0, 0, 0.22);
      flex-shrink: 0;
    }

    .conn-indicator {
      display: inline-flex;
      align-items: center;
      gap: 5px;
    }

    .conn-dot {
      width: 8px;
      height: 8px;
      border-radius: 50%;
      background: rgba(255, 255, 255, 0.55);
      transition: background 0.2s ease, box-shadow 0.2s ease;
    }

    .conn-indicator[data-state='connected'] .conn-dot {
      background: #86efac;
      box-shadow: 0 0 0 3px rgba(134, 239, 172, 0.35);
    }

    .conn-indicator[data-state='connecting'] .conn-dot {
      background: #fde047;
    }

    .conn-indicator[data-state='offline'] .conn-dot {
      background: #fca5a5;
      box-shadow: 0 0 0 3px rgba(252, 165, 165, 0.32);
    }

    .conn-spinner {
      width: 11px;
      height: 11px;
      border: 2px solid rgba(255, 255, 255, 0.35);
      border-top-color: #ffffff;
      border-radius: 50%;
      animation: kahla-spin 0.8s linear infinite;
    }

    @keyframes kahla-spin {
      to {
        transform: rotate(360deg);
      }
    }

    .topbar-right {
      display: flex;
      align-items: center;
      justify-content: flex-end;
      gap: 2px;
      min-width: 72px;
    }

    .signout-form {
      display: inline-flex;
      margin: 0;
    }

    .left-search {
      padding: 10px 12px;
      background: var(--bg-surface);
      border-bottom: 1px solid var(--border-subtle);
      flex-shrink: 0;
    }

    .search-box {
      position: relative;
      display: flex;
      align-items: center;
    }

    .search-icon {
      position: absolute;
      left: 11px;
      color: var(--text-muted);
      pointer-events: none;
    }

    .search-input {
      width: 100%;
      padding: 7px 30px 7px 33px;
      border-radius: 999px;
      border: 1px solid var(--input-border);
      background: var(--input-bg);
      color: var(--text-primary);
      font-size: 13.5px;
      outline: none;
      transition: border-color 0.15s ease, box-shadow 0.15s ease;
    }

    .search-input::placeholder {
      color: var(--text-muted);
    }

    .search-input:focus {
      border-color: var(--primary-3);
      box-shadow: 0 0 0 3px var(--accent-soft);
    }

    .search-clear {
      position: absolute;
      right: 8px;
      width: 20px;
      height: 20px;
      border: none;
      border-radius: 50%;
      background: transparent;
      color: var(--text-muted);
      font-size: 16px;
      line-height: 1;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }

    .search-clear:hover {
      background: var(--bg-surface-hover);
      color: var(--text-primary);
    }

    .thread-items {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      overflow-x: hidden;
      background: var(--bg-surface);
    }

    .list-empty {
      padding: 52px 24px;
    }

    .thread-item {
      width: 100%;
      height: 70px;
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 0 14px;
      border: none;
      border-left: 3px solid transparent;
      border-bottom: 1px solid var(--border-subtle);
      background: transparent;
      text-align: left;
      transition: background 0.12s ease, border-left-color 0.12s ease;
    }

    .thread-item:hover {
      background: var(--bg-surface-hover);
    }

    .thread-item.active {
      background: var(--bg-surface-active);
      border-left-color: var(--primary-3);
    }

    .thread-avatar-wrap {
      position: relative;
      flex-shrink: 0;
      width: 48px;
      height: 48px;
    }

    .thread-avatar {
      width: 48px;
      height: 48px;
      border-radius: 8px;
      object-fit: cover;
      background: var(--accent-soft);
      display: block;
    }

    .presence-dot {
      position: absolute;
      right: -2px;
      bottom: -2px;
      width: 11px;
      height: 11px;
      border-radius: 50%;
      background: #94a3b8;
      border: 2px solid var(--bg-surface);
    }

    .presence-dot.online {
      background: #4ade80;
    }

    .thread-item-body {
      flex: 1;
      min-width: 0;
      display: flex;
      flex-direction: column;
      gap: 4px;
    }

    .thread-top,
    .thread-bottom {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 8px;
    }

    .thread-name {
      font-size: 15px;
      font-weight: 500;
      color: var(--text-primary);
    }

    .thread-item.active .thread-name {
      font-weight: 600;
    }

    .pin-icon {
      display: inline-flex;
      vertical-align: -1px;
      margin-right: 4px;
      color: var(--primary-3);
    }

    .thread-time {
      font-size: 11.5px;
      color: var(--text-muted);
      flex-shrink: 0;
    }

    .thread-preview {
      font-size: 13px;
      color: var(--text-muted);
      min-width: 0;
    }

    .dir-arrow {
      font-weight: 700;
      margin-right: 4px;
      color: var(--primary-2);
    }

    .dir-arrow.outgoing {
      color: var(--text-muted);
    }

    .preview-empty {
      font-style: italic;
      opacity: 0.78;
    }

    .thread-badges {
      display: inline-flex;
      align-items: center;
      gap: 5px;
      flex-shrink: 0;
    }

    .muted-icon {
      display: inline-flex;
      color: var(--text-muted);
      opacity: 0.75;
    }

    .bottom-nav {
      justify-content: space-around;
      padding-left: 4px;
      padding-right: 4px;
    }

    .kahla-nav-link {
      flex: 1;
      height: 100%;
      display: flex;
      flex-direction: column;
      align-items: center;
      justify-content: center;
      gap: 2px;
      color: var(--text-muted);
      font-size: 11.5px;
      font-weight: 500;
      transition: color 0.14s ease, background 0.14s ease;
    }

    .kahla-nav-link:hover {
      color: var(--primary-1);
      background: rgba(148, 163, 184, 0.08);
    }

    .kahla-nav-link.active {
      color: var(--primary-2);
    }

    .nav-icon {
      position: relative;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }

    .nav-badge {
      position: absolute;
      top: -5px;
      right: -11px;
      min-width: 17px;
      height: 17px;
      padding: 0 4px;
      border-radius: 999px;
      background: var(--danger);
      color: #ffffff;
      font-size: 10px;
      font-weight: 700;
      line-height: 17px;
      text-align: center;
    }

    .right-pane {
      flex: 1;
      min-width: 0;
      height: 100%;
      overflow: hidden;
      display: flex;
      flex-direction: column;
      background: var(--bg-app);
      box-shadow: -3px 0 12px rgba(0, 0, 0, 0.1);
      z-index: 16;
    }

    .modal-actions {
      margin-top: 16px;
      display: flex;
      justify-content: flex-end;
      gap: 8px;
    }

    .toast {
      position: fixed;
      top: 58px;
      right: 20px;
      max-width: min(360px, calc(100vw - 32px));
      padding: 10px 16px;
      border-radius: 10px;
      background: rgba(15, 23, 42, 0.92);
      color: #f8fafc;
      font-size: 13px;
      box-shadow: var(--shadow-md);
      backdrop-filter: blur(8px);
      z-index: 2000;
    }

    @media (max-width: 768px) {
      .shell {
        flex-direction: column;
      }

      .left-pane {
        order: 2;
        width: 100%;
        border-right: none;
        box-shadow: none;
      }

      .right-pane {
        order: 1;
        flex: 1;
        width: 100%;
        box-shadow: none;
      }

      .shell[data-mobile-view='list'] .left-pane {
        flex: 1;
        height: 100%;
      }

      .shell[data-mobile-view='list'] .right-pane {
        display: none;
      }

      .shell[data-mobile-view='chat'] .left-pane {
        display: none;
      }

      .shell[data-mobile-view='chat'] .right-pane {
        flex: 1;
        height: 100%;
      }

      .shell[data-mobile-view='tab'] .left-pane {
        height: auto;
        flex-shrink: 0;
      }

      .shell[data-mobile-view='tab'] .left-topbar,
      .shell[data-mobile-view='tab'] .left-search,
      .shell[data-mobile-view='tab'] .thread-items {
        display: none;
      }

      .toast {
        top: 56px;
        right: 12px;
      }
    }
  `]
})
export class AppComponent implements OnInit, OnDestroy {
  private readonly router = inject(Router);
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);

  readonly filterText = signal('');
  readonly currentUrl = signal('/conversations');
  readonly creatingGroup = signal(false);

  newGroupName = '';
  newGroupDirectJoin = false;
  newGroupSearchable = true;
  newGroupSoftInvite = true;
  newGroupMembersSend = true;
  newGroupMembersList = true;

  private navSub?: Subscription;

  readonly filteredThreads = computed(() => {
    const q = this.filterText().trim().toLowerCase();
    const list = this.store.threads();
    if (!q) return list;
    return list.filter(
      (t) =>
        t.name.toLowerCase().includes(q) ||
        (t.lastMessagePreview ?? '').toLowerCase().includes(q)
    );
  });

  readonly mobileView = computed<'list' | 'chat' | 'tab'>(() => {
    const url = this.currentUrl();
    if (/^\/conversations\/\d+/.test(url)) {
      return 'chat';
    }
    if (url === '/' || url === '/conversations' || url.startsWith('/conversations?')) {
      return 'list';
    }
    return 'tab';
  });

  ngOnInit(): void {
    this.currentUrl.set(this.router.url || '/conversations');
    this.navSub = this.router.events
      .pipe(filter((e): e is NavigationEnd => e instanceof NavigationEnd))
      .subscribe((e) => {
        this.currentUrl.set(e.urlAfterRedirects || e.url);
      });
    void this.store.initialize();
  }

  ngOnDestroy(): void {
    this.navSub?.unsubscribe();
  }

  @HostListener('window:beforeinstallprompt', ['$event'])
  onBeforeInstallPrompt(event: Event): void {
    event.preventDefault();
    this.store.pwaInstallPrompt.set(event as BeforeInstallPromptEvent);
  }

  @HostListener('window:keydown.escape')
  onEscape(): void {
    if (this.store.newGroupModalOpen()) {
      this.closeNewGroupModal();
    }
  }

  headerTitle(): string {
    const name = this.store.session()?.projectName?.trim();
    if (!name || name === 'Aiursoft Kahla') {
      return 'Kahla';
    }
    return name;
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

  isThreadSelected(threadId: number): boolean {
    return (
      this.store.activeThreadId() === threadId &&
      /^\/conversations\/\d+/.test(this.currentUrl())
    );
  }

  isMyLastMessage(thread: ThreadSummary): boolean {
    const me = this.store.session()?.id;
    return !!me && thread.lastMessageSenderId === me;
  }

  openThread(threadId: number): void {
    void this.router.navigate(['/conversations', threadId]);
  }

  openNewGroupModal(): void {
    this.newGroupName = '';
    this.newGroupDirectJoin = false;
    this.newGroupSearchable = true;
    this.newGroupSoftInvite = true;
    this.newGroupMembersSend = true;
    this.newGroupMembersList = true;
    this.store.newGroupModalOpen.set(true);
  }

  closeNewGroupModal(): void {
    this.store.newGroupModalOpen.set(false);
  }

  async submitCreateGroup(event: Event): Promise<void> {
    event.preventDefault();
    const name = this.newGroupName.trim();
    if (!name) return;

    this.creatingGroup.set(true);
    try {
      const created = await this.api.createGroup({
        name,
        allowDirectJoinWithoutInvitation: this.newGroupDirectJoin,
        allowSearchByName: this.newGroupSearchable,
        allowMemberSoftInvitation: this.newGroupSoftInvite,
        allowMembersSendMessages: this.newGroupMembersSend,
        allowMembersEnlistAllMembers: this.newGroupMembersList
      });
      this.store.newGroupModalOpen.set(false);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', created.id]);
    } catch {
      this.store.showToast('Failed to create group. Group creation may be disabled by server policy.');
    } finally {
      this.creatingGroup.set(false);
    }
  }

  formatShortTime(iso: string | null): string {
    if (!iso) return '';
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    const now = new Date();
    const sameDay =
      d.getFullYear() === now.getFullYear() &&
      d.getMonth() === now.getMonth() &&
      d.getDate() === now.getDate();
    if (sameDay) {
      return d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    }
    return d.toLocaleDateString([], { month: 'short', day: 'numeric' });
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
