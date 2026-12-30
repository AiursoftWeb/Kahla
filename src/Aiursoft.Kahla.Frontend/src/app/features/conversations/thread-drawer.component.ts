import { ChangeDetectionStrategy, Component, OnChanges, SimpleChanges, computed, inject, input, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { getCurrentLocale, t } from '../../core/i18n/i18n';
import {
  ChatMessageCommit,
  ThreadDetail,
  ThreadMember,
  USER_THREAD_ROLE,
  UserPublicView
} from '../../core/models/api.models';
import { MessageEnvelopeV2, decodeMessageEnvelope, formatBytes } from '../../core/protocol/message-protocol';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KahlaThreadAvatarComponent } from '../../shared/thread-avatar.component';

@Component({
  selector: 'kahla-thread-drawer',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, KahlaThreadAvatarComponent],
  templateUrl: './thread-drawer.component.html',
  styleUrl: './thread-drawer.component.css'
})
export class ThreadDrawerComponent implements OnChanges {
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly threadId = input.required<number>();
  readonly closed = output<void>();
  readonly threadRemoved = output<number>();
  readonly viewUserProfile = output<string>();
  readonly openMediaUrl = output<string>();
  readonly openInvitePeople = output<void>();

  readonly directPeer = computed<UserPublicView | null>(() => {
    const d = this.detail();
    if (!d || !d.isDirectMessage) return null;
    if (d.peerUser) return d.peerUser;
    const me = this.store.session()?.id;
    return this.members().find((m) => m.user.id !== me)?.user ?? null;
  });

  readonly drawerTab = signal<'info' | 'media'>('info');
  readonly loading = signal(false);

  private readonly envelopeCache = new WeakMap<ChatMessageCommit, MessageEnvelopeV2>();

  private getEnvelope(msg: ChatMessageCommit): MessageEnvelopeV2 {
    const cached = this.envelopeCache.get(msg);
    if (cached) return cached;
    const decoded = decodeMessageEnvelope(msg.content, msg.preview);
    this.envelopeCache.set(msg, decoded);
    return decoded;
  }

  readonly mediaGalleryItems = computed(() => {
    if (this.store.activeThreadId() !== this.threadId()) return [];
    const items: { key: string; kind: 'image' | 'video'; file: string; fileName: string }[] = [];
    for (const msg of this.store.activeMessages()) {
      const env = this.getEnvelope(msg);
      env.segments.forEach((seg, idx) => {
        if (seg.type === 'image' || seg.type === 'video') {
          items.push({
            key: `${msg.offset}-${idx}`,
            kind: seg.type,
            file: seg.content.file,
            fileName: seg.content.fileName || seg.type
          });
        }
      });
    }
    return items.reverse();
  });

  readonly fileGalleryItems = computed(() => {
    if (this.store.activeThreadId() !== this.threadId()) return [];
    const items: { key: string; kind: 'file' | 'voice'; file: string; fileName: string; size?: number }[] = [];
    for (const msg of this.store.activeMessages()) {
      const env = this.getEnvelope(msg);
      env.segments.forEach((seg, idx) => {
        if (seg.type === 'file' || seg.type === 'voice') {
          items.push({
            key: `${msg.offset}-${idx}`,
            kind: seg.type,
            file: seg.content.file,
            fileName: seg.content.fileName || seg.content.alt || seg.type,
            size: seg.content.size
          });
        }
      });
    }
    return items.reverse();
  });

  resolveSignedUrl(path: string): string | null {
    return this.store.getSignedUrl(path);
  }

  isMediaExpired(path: string): boolean {
    return this.store.isMediaExpired(path);
  }

  appendWidthParam(url: string, width: number): string {
    return url.includes('?') ? `${url}&w=${width}` : `${url}?w=${width}`;
  }

  formatFileSize(bytes?: number): string {
    return formatBytes(bytes);
  }
  readonly saving = signal(false);
  readonly uploadingIcon = signal(false);
  readonly detail = signal<ThreadDetail | null>(null);
  readonly members = signal<ThreadMember[]>([]);
  readonly membersError = signal<string | null>(null);
  readonly confirmDissolve = signal(false);

  editName = '';
  editAllowDirectJoin = false;
  editAllowSearch = false;
  editAllowSoftInvite = true;
  editAllowSendMessages = true;
  editAllowListMembers = true;

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['threadId']) {
      this.confirmDissolve.set(false);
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
        this.membersError.set(t('drawer.membersHidden', 'Member list is hidden by group settings.'));
      }
    } catch {
      this.store.showToast(t('drawer.loadOfflineFailed', 'Unable to load conversation details while offline.'));
    } finally {
      this.loading.set(false);
    }
  }

  readonly USER_THREAD_ROLE = USER_THREAD_ROLE;

  isOwner(d: ThreadDetail): boolean {
    const me = this.store.session()?.id;
    return !!me && d.ownerUserId === me;
  }

  canManage(d: ThreadDetail): boolean {
    return !d.isDirectMessage && (this.isOwner(d) || d.myRole === USER_THREAD_ROLE.Admin);
  }

  canSoftInvite(d: ThreadDetail): boolean {
    return !d.isDirectMessage && (this.canManage(d) || d.allowMemberSoftInvitation);
  }

  canManageMember(d: ThreadDetail, m: ThreadMember): boolean {
    const me = this.store.session()?.id;
    if (!this.canManage(d) || m.isOwner || m.user.id === me) return false;
    if (!this.isOwner(d) && m.role === USER_THREAD_ROLE.Admin) return false;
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
      this.store.showToast(t('drawer.settingsUpdated', 'Group settings updated.'));
    } catch {
      this.store.showToast(t('drawer.settingsFailed', 'Failed to save group settings.'));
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
      this.store.showToast(t('drawer.iconUpdated', 'Group icon updated.'));
    } catch {
      this.store.showToast(t('drawer.iconFailed', 'Failed to update group icon.'));
    } finally {
      this.uploadingIcon.set(false);
    }
  }

  async resetIconToDefault(threadId: number): Promise<void> {
    this.uploadingIcon.set(true);
    try {
      const updated = await this.api.updateThread(threadId, { iconFilePath: 'avatar/default-avatar.jpg' });
      this.detail.set(updated);
      await this.store.refreshThreads();
      this.store.showToast(t('drawer.iconReset', 'Group icon reset to member grid.'));
    } catch {
      this.store.showToast(t('drawer.iconResetFailed', 'Failed to reset group icon.'));
    } finally {
      this.uploadingIcon.set(false);
    }
  }

  async toggleAdminRole(threadId: number, m: ThreadMember): Promise<void> {
    try {
      const nextRole = m.role === USER_THREAD_ROLE.Admin ? USER_THREAD_ROLE.Member : USER_THREAD_ROLE.Admin;
      await this.api.setMemberRole(threadId, m.user.id, nextRole);
      await this.loadDetails(threadId);
      this.store.showToast(t('drawer.roleUpdated', 'Member role updated.'));
    } catch {
      this.store.showToast(t('drawer.roleFailed', 'Failed to update role.'));
    }
  }

  async kick(threadId: number, userId: string): Promise<void> {
    try {
      await this.api.kickMember(threadId, userId);
      await this.loadDetails(threadId);
      this.store.showToast(t('drawer.memberRemoved', 'Member removed.'));
    } catch {
      this.store.showToast(t('drawer.memberRemoveFailed', 'Failed to remove member.'));
    }
  }

  async leave(threadId: number): Promise<void> {
    try {
      await this.api.leaveThread(threadId);
      await this.store.removeThreadLocally(threadId);
      this.threadRemoved.emit(threadId);
      this.store.showToast(t('drawer.leftGroup', 'You left the group.'));
    } catch {
      this.store.showToast(t('drawer.leaveFailed', 'Failed to leave group.'));
    }
  }

  async dissolve(threadId: number): Promise<void> {
    try {
      await this.api.dissolveThread(threadId);
      await this.store.removeThreadLocally(threadId);
      this.threadRemoved.emit(threadId);
      this.store.showToast(t('drawer.dissolved', 'Group dissolved.'));
    } catch {
      this.store.showToast(t('drawer.dissolveFailed', 'Failed to dissolve group.'));
    }
  }

  formatDate(iso: string): string {
    try {
      return new Date(iso).toLocaleString(getCurrentLocale());
    } catch {
      return iso;
    }
  }
}
