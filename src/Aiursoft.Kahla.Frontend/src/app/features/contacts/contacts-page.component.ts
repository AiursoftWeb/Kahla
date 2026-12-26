import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import {
  BlockView,
  ContactView,
  SoftInvitePreviewResponse,
  ThreadPublicView,
  UserPublicView
} from '../../core/models/api.models';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';

@Component({
  selector: 'kahla-contacts-page',
  standalone: true,
  imports: [FormsModule],
  template: `
    <div id="view-contacts" class="page-wrap">
      <header class="kahla-topbar">
        <span style="width: 34px;"></span>
        <span class="kahla-topbar-title">Contacts</span>
        <span style="width: 34px;"></span>
      </header>
      <div class="page-scroll">
        <div class="page-container">
        <div class="card">
          <h2 class="section-title">Discover People &amp; Public Groups</h2>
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

          @if (searchUsers().length > 0) {
            <div class="sub-heading">Users</div>
            <div class="item-list">
              @for (user of searchUsers(); track user.id) {
                <div class="person-row">
                  <img [src]="user.avatarUrl" [alt]="user.displayName" class="avatar" />
                  <div class="person-info">
                    <div class="person-name">{{ user.displayName }}</div>
                    <div class="muted person-meta">&#64;{{ user.userName }}</div>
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
            </div>
          }

          @if (searchThreads().length > 0) {
            <div class="sub-heading">Public Groups</div>
            <div class="item-list">
              @for (group of searchThreads(); track group.id) {
                <div class="person-row">
                  <img [src]="group.iconUrl" [alt]="group.name" class="avatar" />
                  <div class="person-info">
                    <div class="person-name">{{ group.name }}</div>
                    <div class="muted person-meta">{{ group.memberCount }} members</div>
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
            </div>
          }

          @if (searchedOnce() && searchUsers().length === 0 && searchThreads().length === 0) {
            <p class="muted" style="margin: 12px 0 0;">No matching users or public groups found.</p>
          }
        </div>

        <div class="card">
          <h2 class="section-title">Accept a Group Soft Invite Token</h2>
          <p class="muted section-sub">
            Paste a stateless group invitation token to inspect the group before deciding whether to join.
          </p>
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

          @if (invitePreview(); as preview) {
            <div class="invite-preview">
              <img [src]="preview.threadIconUrl" [alt]="preview.threadName" class="avatar" />
              <div class="person-info">
                <div class="person-name">{{ preview.threadName }}</div>
                <div class="muted person-meta">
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

        <div class="card">
          <h2 class="section-title">Contacts ({{ contacts().length }})</h2>
          @if (contacts().length === 0) {
            <p class="muted" style="margin: 0;">No contacts saved yet. Search above to connect with people.</p>
          } @else {
            <div class="item-list">
              @for (contact of contacts(); track contact.user.id) {
                <div class="person-row">
                  <img [src]="contact.user.avatarUrl" [alt]="contact.user.displayName" class="avatar" />
                  <div class="person-info">
                    <div class="person-name">{{ contact.user.displayName }}</div>
                    <div class="muted person-meta">&#64;{{ contact.user.userName }}</div>
                  </div>
                  <div class="row-actions">
                    <button type="button" class="btn btn-sm btn-primary" (click)="startDirect(contact.user.id)">
                      Message
                    </button>
                    <button type="button" class="btn btn-sm btn-ghost" (click)="removeContact(contact.user.id)">
                      Remove
                    </button>
                  </div>
                </div>
              }
            </div>
          }
        </div>

        <div class="card">
          <h2 class="section-title">Blocked Users ({{ blocks().length }})</h2>
          @if (blocks().length === 0) {
            <p class="muted" style="margin: 0;">You have not blocked any users.</p>
          } @else {
            <div class="item-list">
              @for (blocked of blocks(); track blocked.user.id) {
                <div class="person-row">
                  <img [src]="blocked.user.avatarUrl" [alt]="blocked.user.displayName" class="avatar" />
                  <div class="person-info">
                    <div class="person-name">{{ blocked.user.displayName }}</div>
                    <div class="muted person-meta">&#64;{{ blocked.user.userName }}</div>
                  </div>
                  <button type="button" class="btn btn-sm" (click)="unblockUser(blocked.user.id)">
                    Unblock
                  </button>
                </div>
              }
            </div>
          }
        </div>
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

    .section-title {
      margin: 0 0 10px;
      font-size: 16.5px;
    }

    .section-sub {
      margin: 0 0 12px;
      font-size: 13px;
    }

    .inline-form {
      display: flex;
      gap: 8px;
      flex-wrap: wrap;
    }

    .inline-form .input {
      flex: 1;
      min-width: 180px;
    }

    .sub-heading {
      margin: 16px 0 8px;
      font-size: 12px;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--text-muted);
    }

    .item-list {
      display: flex;
      flex-direction: column;
      gap: 8px;
    }

    .person-row,
    .invite-preview {
      display: flex;
      align-items: center;
      gap: 12px;
      padding: 10px 12px;
      border-radius: var(--radius-sm);
      background: var(--bg-surface-2);
      border: 1px solid var(--border-subtle);
      flex-wrap: wrap;
    }

    .invite-preview {
      margin-top: 12px;
      border-color: var(--accent);
    }

    .person-info {
      flex: 1;
      min-width: 120px;
    }

    .person-name {
      font-weight: 600;
    }

    .person-meta {
      font-size: 12px;
    }

    .row-actions {
      display: flex;
      gap: 6px;
      flex-wrap: wrap;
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

  ngOnInit(): void {
    void this.loadLists();
  }

  private async loadLists(): Promise<void> {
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
