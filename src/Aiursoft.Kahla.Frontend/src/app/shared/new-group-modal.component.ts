import { ChangeDetectionStrategy, Component, inject, output, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { t } from '../core/i18n/i18n';
import { KahlaApiService } from '../core/services/kahla-api.service';
import { KahlaStoreService } from '../core/services/kahla-store.service';

@Component({
  selector: 'kahla-new-group-modal',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule],
  templateUrl: './new-group-modal.component.html',
  styleUrl: './new-group-modal.component.css'
})
export class NewGroupModalComponent {
  private readonly api = inject(KahlaApiService);
  private readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly closed = output<void>();
  readonly created = output<number>();

  readonly creating = signal(false);

  groupName = '';
  directJoin = false;
  searchable = true;
  softInvite = true;
  membersSend = true;
  membersList = true;

  async submitCreateGroup(event: Event): Promise<void> {
    event.preventDefault();
    const name = this.groupName.trim();
    if (!name) return;

    this.creating.set(true);
    try {
      const created = await this.api.createGroup({
        name,
        allowDirectJoinWithoutInvitation: this.directJoin,
        allowSearchByName: this.searchable,
        allowMemberSoftInvitation: this.softInvite,
        allowMembersSendMessages: this.membersSend,
        allowMembersEnlistAllMembers: this.membersList
      });
      await this.store.refreshThreads();
      this.created.emit(created.id);
    } catch {
      this.store.showToast(t('group.createFailed', 'Failed to create group. Group creation may be disabled by server policy.'));
    } finally {
      this.creating.set(false);
    }
  }
}
