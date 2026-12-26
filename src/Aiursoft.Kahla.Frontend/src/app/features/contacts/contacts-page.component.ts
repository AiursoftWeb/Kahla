import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import {
  BlockView,
  ContactView,
  SoftInvitePreviewResponse,
  ThreadPublicView,
  UserPublicView
} from '../../core/models/api.models';
import { MessageEnvelopeV2 } from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';

@Component({
  selector: 'kahla-contacts-page',
  standalone: true,
  imports: [FormsModule, KahlaThreadAvatarComponent],
  template: `
    <div id="view-contacts" class="page-wrap">
      <header class="kahla-topbar kahla-topbar-float">
        <button
          type="button"
          class="kahla-topbar-btn"
          title="Close contacts"
          aria-label="Close contacts"
          (click)="closePage()"
        >
          <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
          <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
        </button>
        <span class="kahla-topbar-title">Contacts</span>
        <span style="width: 34px;" aria-hidden="true"></span>
      </header>

      <div class="page-scroll">
        <div class="menu-section-title">Discover People &amp; Public Groups</div>
        <div class="menu-group">
          <div class="menu-row form-row">
            <form class="inline-form" (submit)="runSearch($event)">
              <input
                id="contacts-search-input"
                class="input"
                type="search"
                [(ngModel)]="searchQuery"
                name="searchQuery"
                placeholder="Search users or public groups by name..."
              />
              <button type="submit" class="btn btn-primary" [disabled]="searching()">
                {{ searching() ? 'Searching...' : 'Search' }}
              </button>
            </form>
          </div>

          @for (user of searchUsers(); track user.id) {
            <div class="menu-row person-row">
              <img [src]="user.avatarUrl" [alt]="user.displayName" class="avatar" />
              <div class="menu-row-body">
                <div class="person-name truncate">{{ user.displayName }}</div>
                <div class="menu-row-sub truncate">&#64;{{ user.userName }}</div>
              </div>
              <div class="row-actions">
                <button type="button" class="btn btn-sm btn-primary" (click)="startDirect(user.id)">
                  Message
                </button>
                <button type="button" class="btn btn-sm" (click)="addContact(user.id)">
                  Add
                </button>
                <button type="button" class="btn btn-sm btn-ghost" (click)="blockUser(user.id)">
                  Block
                </button>
              </div>
            </div>
          }

          @for (group of searchThreads(); track group.id) {
            <div class="menu-row person-row">
              <img [src]="group.iconUrl" [alt]="group.name" class="avatar" />
              <div class="menu-row-body">
                <div class="person-name truncate">{{ group.name }}</div>
                <div class="menu-row-sub">{{ group.memberCount }} members</div>
              </div>
              <div class="row-actions">
                @if (group.joined) {
                  <button type="button" class="btn btn-sm" (click)="openThread(group.id)">Open</button>
                } @else if (group.allowDirectJoinWithoutInvitation) {
                  <button type="button" class="btn btn-sm btn-primary" (click)="joinGroup(group.id)">
                    Join
                  </button>
                } @else {
                  <span class="badge badge-muted">Invite only</span>
                }
              </div>
            </div>
          }

          @if (searchedOnce() && searchUsers().length === 0 && searchThreads().length === 0) {
            <div class="menu-row">
              <span class="muted">No matching users or public groups found.</span>
            </div>
          }
        </div>

        <div class="menu-section-title">Accept a Group Soft Invite Token</div>
        <div class="menu-group">
          <div class="menu-row form-row">
            <form class="inline-form" (submit)="inspectInvite($event)">
              <input
                id="soft-invite-token-input"
                class="input"
                type="text"
                [(ngModel)]="inviteToken"
                name="inviteToken"
                placeholder="Paste soft invite token..."
              />
              <button type="submit" class="btn" [disabled]="inspectingInvite() || !inviteToken.trim()">
                {{ inspectingInvite() ? 'Checking...' : 'Preview' }}
              </button>
            </form>
          </div>

          @if (invitePreview(); as preview) {
            <div class="menu-row person-row">
              <img [src]="preview.threadIconUrl" [alt]="preview.threadName" class="avatar" />
              <div class="menu-row-body">
                <div class="person-name truncate">{{ preview.threadName }}</div>
                <div class="menu-row-sub">
                  Invited by {{ preview.inviter.displayName }} &middot; {{ preview.memberCount }} members
                </div>
              </div>
              <button
                type="button"
                class="btn btn-primary btn-sm"
                [disabled]="completingInvite()"
                (click)="acceptInvite()"
              >
                {{ preview.alreadyJoined ? 'Open Group' : completingInvite() ? 'Joining...' : 'Accept & Join' }}
              </button>
            </div>
          }
        </div>
        <p class="menu-hint">Paste a stateless group invitation token to inspect the group before joining.</p>

        <div class="menu-section-title">Contacts ({{ contacts().length }})</div>
        <div class="menu-group">
          @if (contacts().length === 0) {
            <div class="menu-row">
              <span class="muted">No contacts saved yet. Search above to connect with people.</span>
            </div>
          } @else {
            @for (contact of contacts(); track contact.user.id) {
              <div class="menu-row person-row">
                <img [src]="contact.user.avatarUrl" [alt]="contact.user.displayName" class="avatar" />
                <div class="menu-row-body">
                  <div class="person-name truncate">{{ contact.user.displayName }}</div>
                  <div class="menu-row-sub truncate">&#64;{{ contact.user.userName }}</div>
                </div>
                <div class="row-actions">
                  <button type="button" class="btn btn-sm btn-primary" (click)="startDirect(contact.user.id)">
                    Message
                  </button>
                  <button type="button" class="btn btn-sm" (click)="openShareContact(contact.user)">
                    Share
                  </button>
                  <button type="button" class="btn btn-sm btn-ghost" (click)="removeContact(contact.user.id)">
                    Remove
                  </button>
                </div>
              </div>
            }
          }
        </div>

        <div class="menu-section-title">Blocked Users ({{ blocks().length }})</div>
        <div class="menu-group">
          @if (blocks().length === 0) {
            <div class="menu-row">
              <span class="muted">You have not blocked any users.</span>
            </div>
          } @else {
            @for (blocked of blocks(); track blocked.user.id) {
              <div class="menu-row person-row">
                <img [src]="blocked.user.avatarUrl" [alt]="blocked.user.displayName" class="avatar" />
                <div class="menu-row-body">
                  <div class="person-name truncate">{{ blocked.user.displayName }}</div>
                  <div class="menu-row-sub truncate">&#64;{{ blocked.user.userName }}</div>
                </div>
                <button type="button" class="btn btn-sm" (click)="unblockUser(blocked.user.id)">
                  Unblock
                </button>
              </div>
            }
          }
        </div>
      </div>
    </div>

    @if (sharingContact(); as contact) {
      <div class="modal-backdrop" (click)="sharingContact.set(null)">
        <div class="modal-card popup-menu" (click)="$event.stopPropagation()">
          <div style="display: flex; align-items: center; justify-content: space-between;">
            <h3 style="margin: 0; font-size: 16.5px;">Share {{ contact.displayName }}</h3>
            <button type="button" class="btn btn-sm btn-ghost" (click)="sharingContact.set(null)">&times;</button>
          </div>
          <input
            class="input"
            type="search"
            [ngModel]="shareFilter()"
            (ngModelChange)="shareFilter.set($event)"
            placeholder="Search conversation..."
            style="margin: 10px 0;"
          />
          <div class="share-list">
            @for (t of shareThreads(); track t.id) {
              <button
                type="button"
                class="share-row"
                (click)="sendContactCard(t.id, t.name, contact)"
              >
                <kahla-thread-avatar
                  [iconUrl]="t.iconUrl"
                  [name]="t.name"
                  [isDirectMessage]="t.isDirectMessage"
                  [hasCustomIcon]="!!t.hasCustomIcon"
                  [memberAvatarUrls]="t.memberAvatarUrls ?? []"
                  [size]="36"
                />
                <span class="truncate" style="flex: 1; text-align: left; font-weight: 500;">{{ t.name }}</span>
                <span class="btn btn-sm btn-primary">Send</span>
              </button>
            }
          </div>
        </div>
      </div>
    }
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

    .form-row {
      padding-top: 12px;
      padding-bottom: 12px;
    }

    .inline-form {
      display: flex;
      gap: 8px;
      width: 100%;
      flex-wrap: wrap;
    }

    .inline-form .input {
      flex: 1;
      min-width: 180px;
    }

    .person-row {
      flex-wrap: wrap;
      gap: 12px;
    }

    .person-name {
      font-weight: 600;
      font-size: 14.5px;
    }

    .row-actions {
      display: flex;
      gap: 6px;
      flex-wrap: wrap;
    }

    .share-list {
      display: flex;
      flex-direction: column;
      gap: 4px;
      max-height: 300px;
      overflow-y: auto;
    }

    .share-row {
      display: flex;
      align-items: center;
      gap: 10px;
      width: 100%;
      padding: 8px 10px;
      border: 1px solid transparent;
      border-radius: 10px;
      background: transparent;
    }

    .share-row:hover {
      background: var(--bg-surface-hover);
      border-color: var(--border-subtle);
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
export class ContactsPageComponent implements OnInit {
  private readonly api = inject(KahlaApiService);
  private readonly store = inject(KahlaStoreService);
  private readonly router = inject(Router);

  searchQuery = '';
  inviteToken = '';

  readonly searching = signal(false);
  readonly searchedOnce = signal(false);
  readonly searchUsers = signal<UserPublicView[]>([]);
  readonly searchThreads = signal<ThreadPublicView[]>([]);
  readonly contacts = signal<ContactView[]>([]);
  readonly blocks = signal<BlockView[]>([]);
  readonly inspectingInvite = signal(false);
  readonly completingInvite = signal(false);
  readonly invitePreview = signal<SoftInvitePreviewResponse | null>(null);
  readonly sharingContact = signal<UserPublicView | null>(null);
  readonly shareFilter = signal('');

  readonly shareThreads = computed(() => {
    const q = this.shareFilter().trim().toLowerCase();
    const list = this.store.threads();
    if (!q) return list;
    return list.filter((t) => t.name.toLowerCase().includes(q));
  });

  openShareContact(user: UserPublicView): void {
    this.shareFilter.set('');
    this.sharingContact.set(user);
  }

  async sendContactCard(threadId: number, threadName: string, contact: UserPublicView): Promise<void> {
    try {
      const envelope: MessageEnvelopeV2 = {
        version: 2,
        preview: `[Contact] ${contact.displayName}`,
        segments: [
          {
            type: 'contact-card',
            content: {
              userid: contact.id,
              name: contact.displayName,
              avatar: contact.avatarUrl
            }
          }
        ]
      };
      await this.store.sendMessage(threadId, envelope);
      this.sharingContact.set(null);
      this.store.showToast(`Shared ${contact.displayName} to ${threadName}.`);
    } catch {
      this.store.showToast('Failed to share contact card.');
    }
  }

  ngOnInit(): void {
    void this.loadLists();
  }

  closePage(): void {
    void this.router.navigate(['/conversations']);
  }

  private async loadLists(): Promise<void> {
    if (
      (typeof navigator !== 'undefined' && navigator.onLine === false) ||
      this.store.connectionState() === 'offline'
    ) {
      return;
    }
    try {
      const [c, b] = await Promise.all([this.api.getContacts(), this.api.getBlocks()]);
      this.contacts.set(c.items ?? []);
      this.blocks.set(b.items ?? []);
    } catch {
      // Offline
    }
  }

  async runSearch(event: Event): Promise<void> {
    event.preventDefault();
    const q = this.searchQuery.trim();
    if (!q) return;

    this.searching.set(true);
    try {
      const res = await this.api.search(q);
      this.searchUsers.set(res.users ?? []);
      this.searchThreads.set(res.threads ?? []);
      this.searchedOnce.set(true);
    } catch {
      this.store.showToast('Search failed.');
    } finally {
      this.searching.set(false);
    }
  }

  async startDirect(userId: string): Promise<void> {
    try {
      const detail = await this.api.createOrGetDirect(userId);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      this.store.showToast('Unable to start direct message (user may disable direct invites or blocked you).');
    }
  }

  async addContact(userId: string): Promise<void> {
    try {
      await this.api.addContact(userId);
      await this.loadLists();
      this.store.showToast('Contact added.');
    } catch {
      this.store.showToast('Unable to add contact.');
    }
  }

  async removeContact(userId: string): Promise<void> {
    try {
      await this.api.removeContact(userId);
      await this.loadLists();
      this.store.showToast('Contact removed.');
    } catch {
      this.store.showToast('Unable to remove contact.');
    }
  }

  async blockUser(userId: string): Promise<void> {
    try {
      await this.api.addBlock(userId);
      await this.loadLists();
      this.store.showToast('User blocked.');
    } catch {
      this.store.showToast('Unable to block user.');
    }
  }

  async unblockUser(userId: string): Promise<void> {
    try {
      await this.api.removeBlock(userId);
      await this.loadLists();
      this.store.showToast('User unblocked.');
    } catch {
      this.store.showToast('Unable to unblock user.');
    }
  }

  async joinGroup(threadId: number): Promise<void> {
    try {
      await this.api.joinPublicThread(threadId);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', threadId]);
    } catch {
      this.store.showToast('Unable to join group.');
    }
  }

  async openThread(threadId: number): Promise<void> {
    await this.router.navigate(['/conversations', threadId]);
  }

  async inspectInvite(event: Event): Promise<void> {
    event.preventDefault();
    const token = this.inviteToken.trim();
    if (!token) return;

    this.inspectingInvite.set(true);
    try {
      const preview = await this.api.inspectSoftInvite(token);
      this.invitePreview.set(preview);
    } catch {
      this.invitePreview.set(null);
      this.store.showToast('Invalid, expired, or unauthorized soft invite token.');
    } finally {
      this.inspectingInvite.set(false);
    }
  }

  async acceptInvite(): Promise<void> {
    const token = this.inviteToken.trim();
    if (!token) return;

    const preview = this.invitePreview();
    if (preview?.alreadyJoined) {
      await this.router.navigate(['/conversations', preview.threadId]);
      return;
    }

    this.completingInvite.set(true);
    try {
      const detail = await this.api.completeSoftInvite(token);
      this.inviteToken = '';
      this.invitePreview.set(null);
      await this.store.refreshThreads();
      this.store.showToast(`Joined ${detail.name}.`);
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      this.store.showToast('Failed to accept group invitation.');
    } finally {
      this.completingInvite.set(false);
    }
  }
}
