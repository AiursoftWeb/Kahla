import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { getCurrentLocale, t } from '../../core/i18n/i18n';
import { USER_THREAD_ROLE, UserProfileResponse } from '../../core/models/api.models';
import { MessageEnvelopeV2 } from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { buildGroupInviteEnvelope, buildInviteUrl, copyTextToClipboard } from '../../core/utils/invite-utils';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';

interface GroupInviteRowState {
  status: 'sending' | 'sent' | 'link-only';
  inviteUrl?: string;
  copied?: boolean;
}

@Component({
  selector: 'kahla-user-profile-page',
  standalone: true,
  imports: [FormsModule, KahlaThreadAvatarComponent],
  templateUrl: './user-profile-page.component.html',
  styleUrl: './user-profile-page.component.css'
})
export class UserProfilePageComponent implements OnInit, OnDestroy {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly profile = signal<UserProfileResponse | null>(null);
  readonly commonGroupsOpen = signal(false);
  readonly shareModalOpen = signal(false);
  readonly shareFilter = signal('');
  readonly inviteGroupModalOpen = signal(false);
  readonly groupInviteStates = signal<ReadonlyMap<number, GroupInviteRowState>>(new Map());
  readonly reportModalOpen = signal(false);

  reportReason = '';
  private returnTo = '/contacts';
  private routeSub?: Subscription;

  readonly isSelf = computed(() => {
    const p = this.profile();
    const me = this.store.session();
    return Boolean(p && me && p.user.id === me.id);
  });

  readonly shareThreads = computed(() => {
    const q = this.shareFilter().trim().toLowerCase();
    const targetUserId = this.profile()?.user.id;
    const list = this.store.threads().filter(
      (t) => !(t.isDirectMessage && targetUserId && t.peerUser?.id === targetUserId)
    );
    if (!q) return list;
    return list.filter((t) => t.name.toLowerCase().includes(q));
  });

  readonly invitableGroups = computed(() => {
    const p = this.profile();
    const me = this.store.session()?.id;
    const commonIds = new Set((p?.commonGroups ?? []).map((g) => g.id));
    return this.store.threads().filter(
      (t) =>
        !t.isDirectMessage &&
        !t.banned &&
        !commonIds.has(t.id) &&
        (t.ownerUserId === me || t.myRole === USER_THREAD_ROLE.Admin || !!t.allowMemberSoftInvitation)
    );
  });

  ngOnInit(): void {
    const state = typeof history !== 'undefined' ? (history.state as { returnTo?: string } | null) : null;
    if (state?.returnTo && state.returnTo.startsWith('/')) {
      this.returnTo = state.returnTo;
    }
    this.routeSub = this.route.paramMap.subscribe((params) => {
      const userId = params.get('userId');
      if (userId) {
        void this.loadProfile(userId);
      }
    });
  }

  ngOnDestroy(): void {
    this.routeSub?.unsubscribe();
  }

  goBack(): void {
    void this.router.navigateByUrl(this.returnTo);
  }

  isOnline(p: UserProfileResponse): boolean {
    return this.store.isUserOnline(p.user.id, p.user.isOnline);
  }

  formatDate(iso: string): string {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    return d.toLocaleDateString(getCurrentLocale(), { year: 'numeric', month: 'short', day: 'numeric' });
  }

  private async loadProfile(userId: string): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    this.commonGroupsOpen.set(false);
    try {
      const res = await this.api.getUserProfile(userId);
      this.profile.set(res);
    } catch {
      this.profile.set(null);
      this.error.set(t('profile.notFound', 'User not found or unavailable.'));
    } finally {
      this.loading.set(false);
    }
  }

  async startDirect(p: UserProfileResponse): Promise<void> {
    if (p.directThreadId) {
      await this.router.navigate(['/conversations', p.directThreadId]);
      return;
    }
    this.busy.set(true);
    try {
      const detail = await this.api.createOrGetDirect(p.user.id);
      await this.store.refreshThreads();
      await this.router.navigate(['/conversations', detail.id]);
    } catch {
      this.store.showToast(t('toast.directFailedRestricted', 'Unable to start direct message (user may disable direct invites or blocked you).'));
    } finally {
      this.busy.set(false);
    }
  }

  async toggleContact(p: UserProfileResponse): Promise<void> {
    this.busy.set(true);
    try {
      if (p.isKnownContact) {
        await this.api.removeContact(p.user.id);
        this.store.showToast(t('profile.contactRemoved', 'Contact removed.'));
      } else {
        await this.api.addContact(p.user.id);
        this.store.showToast(t('profile.contactAdded', 'Contact added.'));
      }
      await Promise.all([this.store.refreshContactsAndBlocks(), this.reloadQuietly(p.user.id)]);
    } catch {
      this.store.showToast(
        p.isKnownContact
          ? t('profile.removeContactFailed', 'Unable to remove contact.')
          : t('profile.addContactFailed', 'Unable to add contact.')
      );
    } finally {
      this.busy.set(false);
    }
  }

  async toggleBlock(p: UserProfileResponse): Promise<void> {
    this.busy.set(true);
    try {
      if (p.isBlockedByMe) {
        await this.api.removeBlock(p.user.id);
        this.store.showToast(t('toast.userUnblocked', 'User unblocked.'));
      } else {
        await this.api.addBlock(p.user.id);
        this.store.showToast(t('profile.userBlocked', 'User blocked.'));
      }
      await Promise.all([this.store.refreshContactsAndBlocks(), this.reloadQuietly(p.user.id)]);
    } catch {
      this.store.showToast(
        p.isBlockedByMe
          ? t('toast.unblockFailed', 'Unable to unblock user.')
          : t('profile.blockFailed', 'Unable to block user.')
      );
    } finally {
      this.busy.set(false);
    }
  }

  private async reloadQuietly(userId: string): Promise<void> {
    try {
      const res = await this.api.getUserProfile(userId);
      this.profile.set(res);
    } catch {
      // Keep current profile snapshot if refresh fails.
    }
  }

  openInviteGroupModal(): void {
    this.groupInviteStates.set(new Map());
    this.inviteGroupModalOpen.set(true);
  }

  getGroupInviteState(groupId: number): GroupInviteRowState | undefined {
    return this.groupInviteStates().get(groupId);
  }

  private setGroupInviteState(groupId: number, state: GroupInviteRowState | undefined): void {
    const next = new Map(this.groupInviteStates());
    if (state) {
      next.set(groupId, state);
    } else {
      next.delete(groupId);
    }
    this.groupInviteStates.set(next);
  }

  async inviteProfileToGroup(groupId: number, p: UserProfileResponse): Promise<void> {
    this.setGroupInviteState(groupId, { status: 'sending' });
    let inv;
    let inviteUrl: string;
    try {
      inv = await this.api.createSoftInvite(groupId, p.user.id);
      inviteUrl = buildInviteUrl(inv.token);
    } catch {
      this.setGroupInviteState(groupId, undefined);
      this.store.showToast(t('toast.inviteFailed', 'Unable to invite {0} right now.', p.user.displayName));
      return;
    }

    if (inv.canSendDirectMessage === false) {
      this.setGroupInviteState(groupId, { status: 'link-only', inviteUrl });
      return;
    }

    try {
      const dm = await this.api.createOrGetDirect(p.user.id);
      await this.store.sendMessage(dm.id, buildGroupInviteEnvelope(inv, this.store.session()?.displayName));
      void this.store.refreshThreads();
      this.setGroupInviteState(groupId, { status: 'sent', inviteUrl });
      this.store.showToast(t('toast.inviteSent', 'Invitation sent to {0}.', p.user.displayName));
    } catch {
      this.setGroupInviteState(groupId, { status: 'link-only', inviteUrl });
    }
  }

  async copyGroupInviteLink(groupId: number, inviteUrl: string): Promise<void> {
    const ok = await copyTextToClipboard(inviteUrl);
    if (!ok) {
      this.store.showToast(t('toast.copyInviteLinkFailed', 'Unable to copy invite link.'));
      return;
    }
    const existing = this.groupInviteStates().get(groupId);
    if (existing) {
      this.setGroupInviteState(groupId, { ...existing, copied: true });
      setTimeout(() => {
        const cur = this.groupInviteStates().get(groupId);
        if (cur) {
          this.setGroupInviteState(groupId, { ...cur, copied: false });
        }
      }, 2000);
    }
    this.store.showToast(t('toast.inviteLinkCopied', 'Invite link copied.'));
  }

  openShareModal(): void {
    this.shareFilter.set('');
    this.shareModalOpen.set(true);
  }

  async sendContactCard(threadId: number, threadName: string, p: UserProfileResponse): Promise<void> {
    try {
      const envelope: MessageEnvelopeV2 = {
        version: 2,
        preview: `Contact: ${p.user.displayName}`,
        segments: [
          {
            type: 'contact-card',
            content: {
              userid: p.user.id,
              name: p.user.displayName,
              userName: p.user.userName,
              avatar: p.user.avatarUrl
            }
          }
        ]
      };
      await this.store.sendMessage(threadId, envelope);
      this.shareModalOpen.set(false);
      this.store.showToast(t('toast.sharedTo', 'Shared {0} to {1}.', p.user.displayName, threadName));
    } catch {
      this.store.showToast(t('profile.shareCardFailed', 'Failed to share contact card.'));
    }
  }

  openReportModal(): void {
    this.reportReason = '';
    this.reportModalOpen.set(true);
  }

  async submitReport(event: Event, userId: string): Promise<void> {
    event.preventDefault();
    const reason = this.reportReason.trim();
    if (!reason) return;
    this.busy.set(true);
    try {
      await this.api.createReport({ targetUserId: userId, reason });
      this.reportModalOpen.set(false);
      this.reportReason = '';
      this.store.showToast(t('profile.reportSubmitted', 'Report submitted.'));
    } catch {
      this.store.showToast(t('profile.reportFailed', 'Unable to submit report.'));
    } finally {
      this.busy.set(false);
    }
  }

  openThread(threadId: number): void {
    void this.router.navigate(['/conversations', threadId]);
  }
}
