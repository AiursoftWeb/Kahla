import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DeviceView } from '../../core/models/api.models';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';

@Component({
  selector: 'kahla-settings-page',
  standalone: true,
  imports: [FormsModule],
  template: `
    <div id="view-settings" class="page-scroll">
      <div class="page-container">
        <div class="card">
          <h2 class="section-title">Profile &amp; Appearance</h2>
          <div class="profile-row">
            @if (store.session(); as me) {
              <img [src]="me.avatarUrl" [alt]="me.displayName" class="avatar avatar-lg" />
              <div class="profile-info">
                <div class="profile-name">{{ me.displayName }}</div>
                <div class="muted">{{ me.email }}</div>
                <div class="profile-actions">
                  <label class="btn btn-sm">
                    {{ uploadingAvatar() ? 'Uploading...' : 'Change Avatar' }}
                    <input
                      type="file"
                      accept="image/*"
                      hidden
                      [disabled]="uploadingAvatar()"
                      (change)="onAvatarSelected($event)"
                    />
                  </label>
                  <a href="/Manage/Index" class="btn btn-sm">Manage Account</a>
                </div>
              </div>
            }
          </div>

          <div class="form-grid">
            <label class="field">
              <span class="field-label">Bio</span>
              <textarea
                class="textarea"
                rows="2"
                maxlength="200"
                [(ngModel)]="bio"
                placeholder="Tell others a little about yourself..."
              ></textarea>
            </label>

            <label class="field">
              <span class="field-label">Theme</span>
              <select class="input" [(ngModel)]="themeId" (ngModelChange)="onThemeChanged($event)">
                <option [ngValue]="0">Light</option>
                <option [ngValue]="1">Dark</option>
              </select>
            </label>
          </div>
        </div>

        <div class="card">
          <h2 class="section-title">Privacy &amp; Messaging</h2>

          <label class="switch-row">
            <div>
              <div class="switch-title">Allow Direct Message invitations (Hard Invite)</div>
              <div class="muted switch-desc">
                Allow other users to start a 1-on-1 direct message thread with you. Group chats always use
                consent-based Soft Invites.
              </div>
            </div>
            <input type="checkbox" [(ngModel)]="allowHardInvitation" />
          </label>

          <label class="switch-row">
            <div>
              <div class="switch-title">Allow others to find me by search</div>
              <div class="muted switch-desc">Show your display name and username in directory search results.</div>
            </div>
            <input type="checkbox" [(ngModel)]="allowSearchByName" />
          </label>

          <label class="switch-row">
            <div>
              <div class="switch-title">Press Enter to send messages</div>
              <div class="muted switch-desc">Use Shift+Enter for newlines when enabled.</div>
            </div>
            <input type="checkbox" [(ngModel)]="enableEnterToSendMessage" />
          </label>

          <label class="switch-row">
            <div>
              <div class="switch-title">Enable email notifications</div>
              <div class="muted switch-desc">Receive email digests for unread offline messages.</div>
            </div>
            <input type="checkbox" [(ngModel)]="enableEmailNotification" />
          </label>

          <label class="switch-row">
            <div>
              <div class="switch-title">Hide my online status</div>
              <div class="muted switch-desc">Keep your presence hidden from other users.</div>
            </div>
            <input type="checkbox" [(ngModel)]="enableHideMyOnlineStatus" />
          </label>

          <div class="save-bar">
            <button
              id="settings-save-btn"
              type="button"
              class="btn btn-primary"
              [disabled]="saving()"
              (click)="savePreferences()"
            >
              {{ saving() ? 'Saving...' : 'Save Preferences' }}
            </button>
          </div>
        </div>

        <div class="card">
          <div class="row-between">
            <div>
              <h2 class="section-title">Browser Web Push &amp; Devices</h2>
              <p class="muted section-sub">
                Receive push notifications even when Kahla is closed using zero-config VAPID keys.
              </p>
            </div>
            <button
              type="button"
              class="btn btn-primary btn-sm"
              [disabled]="enablingPush()"
              (click)="enablePush()"
            >
              {{ enablingPush() ? 'Subscribing...' : 'Enable Push on This Device' }}
            </button>
          </div>

          @if (devices().length === 0) {
            <p class="muted" style="margin: 12px 0 0;">No registered push devices yet.</p>
          } @else {
            <div class="device-list">
              @for (device of devices(); track device.id) {
                <div class="device-row">
                  <div>
                    <div class="device-name">{{ device.name }}</div>
                    <div class="muted device-meta">{{ device.ipAddress }} &middot; {{ formatDate(device.addTime) }}</div>
                  </div>
                  <button type="button" class="btn btn-sm btn-ghost" (click)="removeDevice(device.id)">
                    Remove
                  </button>
                </div>
              }
            </div>
          }
        </div>
      </div>
    </div>
  `,
  styles: [`
    :host {
      display: block;
      flex: 1;
      min-height: 0;
      height: 100%;
      overflow: hidden;
    }

    .section-title {
      margin: 0 0 12px;
      font-size: 16.5px;
    }

    .section-sub {
      margin: 0;
      font-size: 13px;
    }

    .profile-row {
      display: flex;
      align-items: center;
      gap: 16px;
      margin-bottom: 18px;
      flex-wrap: wrap;
    }

    .profile-info {
      display: flex;
      flex-direction: column;
      gap: 4px;
    }

    .profile-name {
      font-size: 16px;
      font-weight: 700;
    }

    .profile-actions {
      display: flex;
      gap: 8px;
      margin-top: 6px;
      flex-wrap: wrap;
    }

    .form-grid {
      display: grid;
      gap: 14px;
    }

    .field {
      display: flex;
      flex-direction: column;
      gap: 6px;
    }

    .field-label {
      font-size: 12.5px;
      font-weight: 600;
      color: var(--text-secondary);
    }

    .switch-title {
      font-weight: 600;
    }

    .switch-desc {
      font-size: 12.5px;
      margin-top: 2px;
    }

    .save-bar {
      margin-top: 16px;
      display: flex;
      justify-content: flex-end;
    }

    .row-between {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      flex-wrap: wrap;
    }

    .device-list {
      margin-top: 14px;
      display: flex;
      flex-direction: column;
      gap: 8px;
    }

    .device-row {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      padding: 10px 12px;
      border-radius: var(--radius-sm);
      background: var(--bg-surface-2);
      border: 1px solid var(--border-subtle);
    }

    .device-name {
      font-weight: 600;
    }

    .device-meta {
      font-size: 12px;
    }
  `]
})
export class SettingsPageComponent implements OnInit {
  private readonly api = inject(KahlaApiService);
  readonly store = inject(KahlaStoreService);

  bio = '';
  themeId = 0;
  allowHardInvitation = true;
  allowSearchByName = true;
  enableEmailNotification = false;
  enableEnterToSendMessage = true;
  enableHideMyOnlineStatus = false;

  readonly saving = signal(false);
  readonly uploadingAvatar = signal(false);
  readonly enablingPush = signal(false);
  readonly devices = signal<DeviceView[]>([]);

  ngOnInit(): void {
    void this.loadData();
  }

  private async loadData(): Promise<void> {
    try {
      const prefs = await this.api.getPreferences();
      this.store.preferences.set(prefs);
      this.bio = prefs.bio ?? '';
      this.themeId = prefs.themeId ?? 0;
      this.allowHardInvitation = prefs.allowHardInvitation;
      this.allowSearchByName = prefs.allowSearchByName;
      this.enableEmailNotification = prefs.enableEmailNotification;
      this.enableEnterToSendMessage = prefs.enableEnterToSendMessage;
      this.enableHideMyOnlineStatus = prefs.enableHideMyOnlineStatus;
    } catch {
      const cached = this.store.preferences();
      if (cached) {
        this.bio = cached.bio ?? '';
        this.themeId = cached.themeId ?? 0;
        this.allowHardInvitation = cached.allowHardInvitation;
        this.allowSearchByName = cached.allowSearchByName;
        this.enableEmailNotification = cached.enableEmailNotification;
        this.enableEnterToSendMessage = cached.enableEnterToSendMessage;
        this.enableHideMyOnlineStatus = cached.enableHideMyOnlineStatus;
      }
    }

    await this.loadDevices();
  }

  private async loadDevices(): Promise<void> {
    try {
      const res = await this.api.getDevices();
      this.devices.set(res.items ?? []);
    } catch {
      // Offline
    }
  }

  onThemeChanged(nextTheme: number): void {
    this.store.applyTheme(nextTheme === 1);
  }

  async savePreferences(): Promise<void> {
    this.saving.set(true);
    try {
      await this.api.updatePreferences({
        bio: this.bio,
        themeId: this.themeId,
        allowHardInvitation: this.allowHardInvitation,
        allowSearchByName: this.allowSearchByName,
        enableEmailNotification: this.enableEmailNotification,
        enableEnterToSendMessage: this.enableEnterToSendMessage,
        enableHideMyOnlineStatus: this.enableHideMyOnlineStatus
      });
      this.store.applyTheme(this.themeId === 1);
      await this.store.refreshSessionAndThreads();
      this.store.showToast('Preferences saved.');
    } catch {
      this.store.showToast('Unable to save preferences right now.');
    } finally {
      this.saving.set(false);
    }
  }

  async onAvatarSelected(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;

    this.uploadingAvatar.set(true);
    try {
      const token = await this.api.getAvatarUploadToken();
      const uploaded = await this.api.uploadFileToGrant(token.uploadUrl, file);
      await this.api.updatePreferences({ avatarRelativePath: uploaded.path });
      await this.store.refreshSessionAndThreads();
      this.store.showToast('Avatar updated.');
    } catch {
      this.store.showToast('Failed to upload avatar.');
    } finally {
      this.uploadingAvatar.set(false);
    }
  }

  async enablePush(): Promise<void> {
    this.enablingPush.set(true);
    try {
      const ok = await this.store.enableWebPush();
      if (ok) {
        await this.loadDevices();
      }
    } finally {
      this.enablingPush.set(false);
    }
  }

  async removeDevice(deviceId: number): Promise<void> {
    try {
      await this.api.deleteDevice(deviceId);
      this.devices.set(this.devices().filter((d) => d.id !== deviceId));
      this.store.showToast('Device removed.');
    } catch {
      this.store.showToast('Failed to remove device.');
    }
  }

  formatDate(iso: string): string {
    try {
      return new Date(iso).toLocaleDateString();
    } catch {
      return iso;
    }
  }
}
