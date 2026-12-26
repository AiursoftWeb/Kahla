import { Component, OnChanges, SimpleChanges, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import {
  CreateSoftInviteResponse,
  ThreadDetail,
  ThreadMember,
  UserPublicView
} from '../../core/models/api.models';
import { MessageEnvelopeV2 } from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';

@Component({
  selector: 'kahla-thread-drawer',
  standalone: true,
  imports: [FormsModule],
  template: `
    <aside class="drawer" aria-label="Conversation info">
      <div class="drawer-header">
        <h3 class="drawer-title">Conversation Info</h3>
        <button type="button" class="btn btn-sm btn-ghost" (click)="closed.emit()">Close</button>
      </div>

      @if (loading()) {
        <div class="empty-state">Loading thread details...</div>
      } @else if (detail(); as d) {
        <div class="drawer-body">
          <div class="thread-hero">
            <img [src]="d.iconUrl" [alt]="d.name" class="avatar avatar-lg" />
            <div class="hero-info">
              <div class="hero-name">{{ d.name }}</div>
              <div class="muted hero-sub">
                {{ d.isDirectMessage ? 'Direct Message' : d.memberCount + ' members' }}
              </div>
              @if (canManage(d)) {
                <label class="btn btn-sm" style="margin-top: 6px;">
                  {{ uploadingIcon() ? 'Uploading...' : 'Change Icon' }}
                  <input
                    type="file"
                    accept="image/*"
                    hidden
                    [disabled]="uploadingIcon()"
                    (change)="onIconSelected($event, d.id)"
                  />
                </label>
              }
            </div>
          </div>

          @if (canManage(d)) {
            <div class="section">
              <div class="section-label">Group Settings</div>
              <input class="input" type="text" [(ngModel)]="editName" maxlength="64" placeholder="Group name" />
              <label class="switch-row">
                <span>Allow direct join without invite</span>
                <input type="checkbox" [(ngModel)]="editAllowDirectJoin" />
              </label>
              <label class="switch-row">
                <span>Allow search by name</span>
                <input type="checkbox" [(ngModel)]="editAllowSearch" />
              </label>
              <label class="switch-row">
                <span>Allow members to create soft invites</span>
                <input type="checkbox" [(ngModel)]="editAllowSoftInvite" />
              </label>
              <label class="switch-row">
                <span>Allow members to send messages</span>
                <input type="checkbox" [(ngModel)]="editAllowSendMessages" />
              </label>
              <label class="switch-row">
                <span>Allow members to list all members</span>
                <input type="checkbox" [(ngModel)]="editAllowListMembers" />
              </label>
              <button
                type="button"
                class="btn btn-primary btn-sm"
                [disabled]="saving()"
                (click)="saveSettings(d.id)"
              >
                {{ saving() ? 'Saving...' : 'Save Settings' }}
              </button>
            </div>
          }

          @if (canSoftInvite(d)) {
            <div class="section">
              <div class="section-label">Stateless Soft Invite</div>
              <form class="inline-row" (submit)="searchInvitees($event)">
                <input
                  class="input"
                  type="search"
                  [(ngModel)]="inviteSearch"
                  name="inviteSearch"
                  placeholder="Find user to invite..."
                />
                <button type="submit" class="btn btn-sm">Find</button>
              </form>

              @for (candidate of inviteCandidates(); track candidate.id) {
                <div class="member-row">
                  <img [src]="candidate.avatarUrl" [alt]="candidate.displayName" class="avatar avatar-sm" />
                  <div class="member-info">
                    <div class="truncate">{{ candidate.displayName }}</div>
                    <div class="muted small">&#64;{{ candidate.userName }}</div>
                  </div>
                  <button
                    type="button"
                    class="btn btn-sm btn-primary"
                    (click)="generateSoftInvite(d.id, candidate)"
                  >
                    Invite
                  </button>
                </div>
              }

              @if (createdInvite(); as inv) {
                <div class="invite-box">
                  <div class="small"><strong>Soft Invite Created</strong> (expires {{ formatDate(inv.expireTime) }})</div>
                  <input class="input small" type="text" readonly [value]="inv.token" />
                  <div class="inline-row">
                    <button type="button" class="btn btn-sm" (click)="copyToken(inv.token)">Copy Token</button>
                    <button
                      type="button"
                      class="btn btn-sm btn-primary"
                      (click)="sendInviteCardInDm(inv)"
                    >
                      Send Card in DM
                    </button>
                  </div>
                </div>
              }
            </div>
          }

          <div class="section">
            <div class="section-label">Members ({{ members().length }})</div>
            @if (membersError()) {
              <p class="muted small">{{ membersError() }}</p>
            } @else {
              <div class="member-list">
                @for (m of members(); track m.user.id) {
                  <div class="member-row">
                    <img [src]="m.user.avatarUrl" [alt]="m.user.displayName" class="avatar avatar-sm" />
                    <div class="member-info">
                      <div class="truncate">
                        {{ m.user.displayName }}
                        @if (m.isOwner) {
                          <span class="role-tag">Owner</span>
                        } @else if (m.role === 1) {
                          <span class="role-tag">Admin</span>
                        }
                      </div>
                      <div class="muted small">&#64;{{ m.user.userName }}</div>
                    </div>
                    @if (canManageMember(d, m)) {
                      <div class="member-actions">
                        @if (isOwner(d)) {
                          <button
                            type="button"
                            class="btn btn-sm btn-ghost"
                            (click)="toggleAdminRole(d.id, m)"
                          >
                            {{ m.role === 1 ? 'Demote' : 'Make Admin' }}
                          </button>
                        }
                        <button
                          type="button"
                          class="btn btn-sm btn-ghost"
                          (click)="kick(d.id, m.user.id)"
                        >
                          Kick
                        </button>
                      </div>
                    }
                  </div>
                }
              </div>
            }
          </div>

          <div class="section danger-zone">
            @if (!d.isDirectMessage && !isOwner(d)) {
              <button type="button" class="btn btn-danger btn-sm" (click)="leave(d.id)">
                Leave Group
              </button>
            }
            @if (!d.isDirectMessage && isOwner(d)) {
              @if (!confirmDissolve()) {
                <button type="button" class="btn btn-danger btn-sm" (click)="confirmDissolve.set(true)">
                  Dissolve Group
                </button>
              } @else {
                <div class="inline-row">
                  <button type="button" class="btn btn-danger btn-sm" (click)="dissolve(d.id)">
                    Confirm Dissolve
                  </button>
                  <button type="button" class="btn btn-sm" (click)="confirmDissolve.set(false)">
                    Cancel
                  </button>
                </div>
              }
            }
          </div>
        </div>
      }
    </aside>
  `,
  styles: [`
    .drawer {
      width: 320px;
      max-width: 100%;
      height: 100%;
      display: flex;
      flex-direction: column;
      background: var(--bg-surface);
      border-left: 1px solid var(--border-subtle);
      flex-shrink: 0;
    }

    .drawer-header {
      height: 48px;
      flex-shrink: 0;
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: 0 14px;
      background: var(--header-bg);
      color: #ffffff;
      box-shadow: var(--shadow-header);
    }

    .drawer-header .btn-ghost {
      color: #ffffff;
    }

    .drawer-header .btn-ghost:hover {
      background: rgba(255, 255, 255, 0.2);
    }

    .drawer-title {
      margin: 0;
      font-size: 15.5px;
      font-weight: 600;
      color: #ffffff;
    }

    .drawer-body {
      flex: 1;
      overflow-y: auto;
      padding: 16px;
      display: flex;
      flex-direction: column;
      gap: 18px;
    }

    .thread-hero {
      display: flex;
      align-items: center;
      gap: 12px;
    }

    .hero-info {
      min-width: 0;
      flex: 1;
    }

    .hero-name {
      font-weight: 700;
      font-size: 16px;
      word-break: break-word;
    }

    .hero-sub {
      font-size: 12.5px;
    }

    .section {
      display: flex;
      flex-direction: column;
      gap: 8px;
      padding-top: 12px;
      border-top: 1px solid var(--border-subtle);
    }

    .section-label {
      font-size: 11.5px;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--text-muted);
    }

    .inline-row {
      display: flex;
      gap: 6px;
      align-items: center;
    }

    .member-list {
      display: flex;
      flex-direction: column;
      gap: 6px;
    }

    .member-row {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 6px 8px;
      border-radius: 8px;
      background: var(--bg-surface-2);
    }

    .member-info {
      flex: 1;
      min-width: 0;
    }

    .member-actions {
      display: flex;
      gap: 4px;
      flex-shrink: 0;
    }

    .role-tag {
      font-size: 10px;
      font-weight: 700;
      padding: 1px 5px;
      border-radius: 999px;
      background: var(--accent-soft);
      color: var(--accent);
      margin-left: 4px;
    }

    .invite-box {
      display: flex;
      flex-direction: column;
      gap: 8px;
      padding: 10px;
      border-radius: 8px;
      background: var(--bg-surface-2);
      border: 1px solid var(--accent);
    }

    .small {
      font-size: 12px;
    }

    .danger-zone {
      padding-bottom: 12px;
    }

    @media (max-width: 960px) {
      .drawer {
        position: fixed;
        top: 0;
        right: 0;
        bottom: 0;
        z-index: 900;
        box-shadow: var(--shadow-md);
      }
    }
  `]
})
export class ThreadDrawerComponent implements OnChanges {
  private readonly api = inject(KahlaApiService);
  private readonly store = inject(KahlaStoreService);

  readonly threadId = input.required<number>();
  readonly closed = output<void>();
  readonly threadRemoved = output<number>();

  readonly loading = signal(false);
  readonly saving = signal(false);
  readonly uploadingIcon = signal(false);
  readonly detail = signal<ThreadDetail | null>(null);
  readonly members = signal<ThreadMember[]>([]);
  readonly membersError = signal<string | null>(null);
  readonly inviteCandidates = signal<UserPublicView[]>([]);
  readonly createdInvite = signal<CreateSoftInviteResponse | null>(null);
  readonly confirmDissolve = signal(false);

  editName = '';
  editAllowDirectJoin = false;
  editAllowSearch = false;
  editAllowSoftInvite = true;
  editAllowSendMessages = true;
  editAllowListMembers = true;
  inviteSearch = '';

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['threadId']) {
      this.confirmDissolve.set(false);
      this.createdInvite.set(null);
      this.inviteCandidates.set([]);
      void this.loadDetails(this.threadId());
    }
  }

  private async loadDetails(id: number): Promise<void> {
    this.loading.set(true);
    this.membersError.set(null);
    try {
      const d = await this.api.getThreadDetails(id);
      this.detail.set(d);
      this.editName = d.name;
      this.editAllowDirectJoin = d.allowDirectJoinWithoutInvitation;
      this.editAllowSearch = d.allowSearchByName;
      this.editAllowSoftInvite = d.allowMemberSoftInvitation;
      this.editAllowSendMessages = d.allowMembersSendMessages;
      this.editAllowListMembers = d.allowMembersEnlistAllMembers;

      try {
        const m = await this.api.getThreadMembers(id);
        this.members.set(m.items ?? []);
      } catch {
        this.members.set([]);
        this.membersError.set('Member list is hidden by group settings.');
      }
    } catch {
      this.store.showToast('Unable to load thread details while offline.');
    } finally {
      this.loading.set(false);
    }
  }

  isOwner(d: ThreadDetail): boolean {
    const me = this.store.session()?.id;
    return !!me && d.ownerUserId === me;
  }

  canManage(d: ThreadDetail): boolean {
    return !d.isDirectMessage && (this.isOwner(d) || d.myRole === 1);
  }

  canSoftInvite(d: ThreadDetail): boolean {
    return !d.isDirectMessage && (this.canManage(d) || d.allowMemberSoftInvitation);
  }

  canManageMember(d: ThreadDetail, m: ThreadMember): boolean {
    const me = this.store.session()?.id;
    if (!this.canManage(d) || m.isOwner || m.user.id === me) return false;
    if (!this.isOwner(d) && m.role === 1) return false;
    return true;
  }

  async saveSettings(threadId: number): Promise<void> {
    this.saving.set(true);
    try {
      const updated = await this.api.updateThread(threadId, {
        name: this.editName.trim(),
        allowDirectJoinWithoutInvitation: this.editAllowDirectJoin,
        allowSearchByName: this.editAllowSearch,
        allowMemberSoftInvitation: this.editAllowSoftInvite,
        allowMembersSendMessages: this.editAllowSendMessages,
        allowMembersEnlistAllMembers: this.editAllowListMembers
      });
      this.detail.set(updated);
      await this.store.refreshThreads();
      this.store.showToast('Group settings updated.');
    } catch {
      this.store.showToast('Failed to save group settings.');
    } finally {
      this.saving.set(false);
    }
  }

  async onIconSelected(event: Event, threadId: number): Promise<void> {
    const inputEl = event.target as HTMLInputElement;
    const file = inputEl.files?.[0];
    inputEl.value = '';
    if (!file) return;

    this.uploadingIcon.set(true);
    try {
      const token = await this.api.getThreadIconUploadToken(threadId);
      const uploaded = await this.api.uploadFileToGrant(token.uploadUrl, file);
      const updated = await this.api.updateThread(threadId, { iconFilePath: uploaded.path });
      this.detail.set(updated);
      await this.store.refreshThreads();
      this.store.showToast('Group icon updated.');
    } catch {
      this.store.showToast('Failed to update group icon.');
    } finally {
      this.uploadingIcon.set(false);
    }
  }

  async searchInvitees(event: Event): Promise<void> {
    event.preventDefault();
    const q = this.inviteSearch.trim();
    if (!q) return;
    try {
      const res = await this.api.search(q);
      this.inviteCandidates.set(res.users ?? []);
    } catch {
      this.store.showToast('User search failed.');
    }
  }

  async generateSoftInvite(threadId: number, user: UserPublicView): Promise<void> {
    try {
      const inv = await this.api.createSoftInvite(threadId, user.id);
      this.createdInvite.set(inv);
      this.store.showToast(`Created soft invite for ${user.displayName}.`);
    } catch {
      this.store.showToast('Unable to create soft invite for that user.');
    }
  }

  async copyToken(token: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(token);
      this.store.showToast('Invite token copied.');
    } catch {
      this.store.showToast('Copy failed; please copy from the text field.');
    }
  }

  async sendInviteCardInDm(inv: CreateSoftInviteResponse): Promise<void> {
    try {
      const dm = await this.api.createOrGetDirect(inv.invitedUserId);
      const envelope: MessageEnvelopeV2 = {
        version: 2,
        preview: `[Group Invite] ${inv.threadName}`,
        segments: [
          {
            type: 'thread-invitation',
            content: {
              token: inv.token,
              id: inv.threadId,
              name: inv.threadName,
              avatar: inv.threadIconUrl
            }
          }
        ]
      };
      await this.store.sendMessage(dm.id, envelope);
      await this.store.refreshThreads();
      this.store.showToast('Invitation card sent in direct message.');
    } catch {
      this.store.showToast('Unable to deliver invite card via direct message.');
    }
  }

  async toggleAdminRole(threadId: number, m: ThreadMember): Promise<void> {
    try {
      const nextRole = m.role === 1 ? 0 : 1;
      await this.api.setMemberRole(threadId, m.user.id, nextRole);
      await this.loadDetails(threadId);
      this.store.showToast('Member role updated.');
    } catch {
      this.store.showToast('Failed to update role.');
    }
  }

  async kick(threadId: number, userId: string): Promise<void> {
    try {
      await this.api.kickMember(threadId, userId);
      await this.loadDetails(threadId);
      this.store.showToast('Member removed.');
    } catch {
      this.store.showToast('Failed to remove member.');
    }
  }

  async leave(threadId: number): Promise<void> {
    try {
      await this.api.leaveThread(threadId);
      await this.store.removeThreadLocally(threadId);
      this.threadRemoved.emit(threadId);
      this.store.showToast('You left the group.');
    } catch {
      this.store.showToast('Failed to leave group.');
    }
  }

  async dissolve(threadId: number): Promise<void> {
    try {
      await this.api.dissolveThread(threadId);
      await this.store.removeThreadLocally(threadId);
      this.threadRemoved.emit(threadId);
      this.store.showToast('Group dissolved.');
    } catch {
      this.store.showToast('Failed to dissolve group.');
    }
  }

  formatDate(iso: string): string {
    try {
      return new Date(iso).toLocaleString();
    } catch {
      return iso;
    }
  }
}
