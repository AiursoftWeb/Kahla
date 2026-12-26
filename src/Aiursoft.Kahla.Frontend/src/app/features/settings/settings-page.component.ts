import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DeviceView } from '../../core/models/api.models';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KAHLA_COLOR_PALETTES, KahlaThemeMode, normalizeThemeId } from '../../core/theme/kahla-themes';

@Component({
  selector: 'kahla-settings-page',
  standalone: true,
  imports: [FormsModule],
  template: `
    <div id="view-settings" class="page-wrap">
      <header class="kahla-topbar">
        <span style="width: 34px;"></span>
        <span class="kahla-topbar-title">Settings</span>
        <span style="width: 34px;"></span>
      </header>

      <div class="page-scroll">
        <div class="page-container">
          @if (store.pwaInstallPrompt()) {
            <div class="card pwa-card">
              <div>
                <div class="card-title">Pin Kahla to Home</div>
                <div class="muted small">Install Kahla as a standalone offline-ready app on this device.</div>
              </div>
              <button type="button" class="btn btn-primary btn-sm" (click)="installPwa()">
                Install App
              </button>
            </div>
          }

          <div class="card">
            <h2 class="section-title">Profile</h2>
            <div class="profile-row">
              @if (store.session(); as me) {
                <img [src]="me.avatarUrl" [alt]="me.displayName" class="avatar avatar-lg profile-avatar" />
                <div class="profile-info">
                  <div class="profile-name">{{ me.displayName }}</div>
                  <div class="muted small">{{ me.email }}</div>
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
          </div>

          <div class="card">
            <h2 class="section-title">Theme</h2>
            <div class="sub-label">Primary Color</div>
            <div class="swatch-grid">
              @for (palette of palettes; track palette.index) {
                <button
                  type="button"
                  class="swatch-btn"
                  [attr.data-theme-color]="palette.key"
                  [class.selected]="selectedColorIndex() === palette.index"
                  (click)="selectColor(palette.index)"
                >
                  <span class="swatch-dot" [style.background]="palette.swatch"></span>
                  <span class="swatch-label">{{ palette.label }}</span>
                  @if (selectedColorIndex() === palette.index) {
                    <svg class="swatch-check" viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="2.6" stroke-linecap="round" stroke-linejoin="round"><polyline points="20 6 9 17 4 12"/></svg>
                  }
                </button>
              }
            </div>

            <div class="sub-label" style="margin-top: 16px;">Appearance</div>
            <div class="mode-group" role="group" aria-label="Appearance mode">
              <button
                type="button"
                class="mode-btn"
                data-theme-mode="auto"
                [class.selected]="selectedMode() === 0"
                (click)="selectMode(0)"
              >
                Auto (System)
              </button>
              <button
                type="button"
                class="mode-btn"
                data-theme-mode="light"
                [class.selected]="selectedMode() === 1"
                (click)="selectMode(1)"
              >
                Light
              </button>
              <button
                type="button"
                class="mode-btn"
                data-theme-mode="dark"
                [class.selected]="selectedMode() === 2"
                (click)="selectMode(2)"
              >
                Dark
              </button>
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
              <input type="checkbox" [(ngModel)]="allowHardInvitation" (ngModelChange)="autoSavePreferences()" />
            </label>

            <label class="switch-row">
              <div>
                <div class="switch-title">Allow others to find me by search</div>
                <div class="muted switch-desc">Show your display name and username in directory search results.</div>
              </div>
              <input type="checkbox" [(ngModel)]="allowSearchByName" (ngModelChange)="autoSavePreferences()" />
            </label>

            <label class="switch-row">
              <div>
                <div class="switch-title">Press Enter to send messages</div>
                <div class="muted switch-desc">Use Shift+Enter for newlines when enabled.</div>
              </div>
              <input type="checkbox" [(ngModel)]="enableEnterToSendMessage" (ngModelChange)="autoSavePreferences()" />
            </label>

            <label class="switch-row">
              <div>
                <div class="switch-title">Enable email notifications</div>
                <div class="muted switch-desc">Receive email digests for unread offline messages.</div>
              </div>
              <input type="checkbox" [(ngModel)]="enableEmailNotification" (ngModelChange)="autoSavePreferences()" />
            </label>

            <label class="switch-row">
              <div>
                <div class="switch-title">Hide my online status</div>
                <div class="muted switch-desc">Keep your presence hidden from other users.</div>
              </div>
              <input type="checkbox" [(ngModel)]="enableHideMyOnlineStatus" (ngModelChange)="autoSavePreferences()" />
            </label>

            <div class="save-bar">
              <button
                id="settings-save-btn"
                type="button"
                class="btn btn-primary"
                [disabled]="saving()"
                (click)="savePreferences(true)"
              >
                {{ saving() ? 'Saving...' : 'Save Preferences' }}
              </button>
            </div>
          </div>

          <div class="card">
            <div class="row-between">
              <div>
                <h2 class="section-title" style="margin-bottom: 4px;">Browser Web Push &amp; Devices</h2>
                <p class="muted section-sub">
                  Receive push notifications even when Kahla is closed using zero-config VAPID keys.
                </p>
              </div>
              <div class="push-actions">
                <button
                  type="button"
                  class="btn btn-sm"
                  (click)="sendTestNotification()"
                >
                  Test Notification
                </button>
                <button
                  type="button"
                  class="btn btn-primary btn-sm"
                  [disabled]="enablingPush()"
                  (click)="enablePush()"
                >
                  {{ enablingPush() ? 'Subscribing...' : 'Enable Push' }}
                </button>
              </div>
            </div>

            @if (devices().length === 0) {
              <p class="muted small" style="margin: 14px 0 0;">No registered push devices yet.</p>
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

    .pwa-card {
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 12px;
      border-color: var(--primary-3);
      flex-wrap: wrap;
    }

    .card-title {
      font-weight: 700;
      font-size: 15px;
    }

    .section-title {
      margin: 0 0 12px;
      font-size: 16px;
      font-weight: 600;
    }

    .section-sub {
      margin: 0;
      font-size: 13px;
    }

    .sub-label {
      font-size: 12px;
      font-weight: 700;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: var(--text-muted);
      margin-bottom: 8px;
    }

    .small {
      font-size: 12.5px;
    }

    .profile-row {
      display: flex;
      align-items: center;
      gap: 16px;
      margin-bottom: 16px;
      flex-wrap: wrap;
    }

    .profile-avatar {
      border-radius: 14px;
      border: 2px solid var(--border-subtle);
    }

    .profile-info {
      display: flex;
      flex-direction: column;
      gap: 3px;
    }

    .profile-name {
      font-size: 16.5px;
      font-weight: 700;
    }

    .profile-actions {
      display: flex;
      gap: 8px;
      margin-top: 6px;
      flex-wrap: wrap;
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

    .swatch-grid {
      display: grid;
      grid-template-columns: repeat(3, minmax(0, 1fr));
      gap: 8px;
    }

    @media (max-width: 520px) {
      .swatch-grid {
        grid-template-columns: repeat(2, minmax(0, 1fr));
      }
    }

    .swatch-btn {
      display: flex;
      align-items: center;
      gap: 8px;
      padding: 9px 12px;
      border-radius: 10px;
      border: 1px solid var(--border-subtle);
      background: var(--bg-surface-2);
      color: var(--text-primary);
      font-weight: 500;
      font-size: 13px;
      transition: border-color 0.14s ease, background 0.14s ease, transform 0.1s ease;
    }

    .swatch-btn:hover {
      background: var(--bg-surface-hover);
    }

    .swatch-btn.selected {
      border-color: var(--primary-3);
      background: var(--accent-soft);
      font-weight: 600;
    }

    .swatch-dot {
      width: 16px;
      height: 16px;
      border-radius: 50%;
      flex-shrink: 0;
      box-shadow: inset 0 0 0 1px rgba(0, 0, 0, 0.15);
    }

    .swatch-label {
      flex: 1;
      text-align: left;
    }

    .swatch-check {
      color: var(--primary-3);
      flex-shrink: 0;
    }

    .mode-group {
      display: grid;
      grid-template-columns: repeat(3, 1fr);
      gap: 6px;
      padding: 4px;
      border-radius: 10px;
      background: var(--bg-surface-2);
      border: 1px solid var(--border-subtle);
    }

    .mode-btn {
      border: none;
      border-radius: 7px;
      padding: 8px 10px;
      background: transparent;
      color: var(--text-secondary);
      font-weight: 500;
      font-size: 13px;
      transition: background 0.14s ease, color 0.14s ease;
    }

    .mode-btn:hover {
      color: var(--text-primary);
    }

    .mode-btn.selected {
      background: var(--primary-3);
      color: var(--text-bubble-out);
      font-weight: 600;
      box-shadow: var(--shadow-sm);
    }

    .switch-title {
      font-weight: 500;
    }

    .switch-desc {
      font-size: 12.5px;
      margin-top: 2px;
    }

    .save-bar {
      margin-top: 14px;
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

    .push-actions {
      display: flex;
      gap: 8px;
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

  readonly palettes = KAHLA_COLOR_PALETTES;

  bio = '';
  readonly themeId = signal<number>(0);
  allowHardInvitation = true;
  allowSearchByName = true;
  enableEmailNotification = false;
  enableEnterToSendMessage = true;
  enableHideMyOnlineStatus = false;

  readonly saving = signal(false);
  readonly uploadingAvatar = signal(false);
  readonly enablingPush = signal(false);
  readonly devices = signal<DeviceView[]>([]);

  readonly selectedColorIndex = computed(() => Math.floor(this.themeId() / 3));
  readonly selectedMode = computed<KahlaThemeMode>(() => (this.themeId() % 3) as KahlaThemeMode);

  ngOnInit(): void {
    this.themeId.set(this.store.themeId());
    void this.loadData();
  }

  private async loadData(): Promise<void> {
    try {
      const prefs = await this.api.getPreferences();
      this.store.preferences.set(prefs);
      this.bio = prefs.bio ?? '';
      const normalized = normalizeThemeId(prefs.themeId);
      this.themeId.set(normalized);
      this.store.applyThemeId(normalized, false);
      this.allowHardInvitation = prefs.allowHardInvitation;
      this.allowSearchByName = prefs.allowSearchByName;
      this.enableEmailNotification = prefs.enableEmailNotification;
      this.enableEnterToSendMessage = prefs.enableEnterToSendMessage;
      this.enableHideMyOnlineStatus = prefs.enableHideMyOnlineStatus;
    } catch {
      const cached = this.store.preferences();
      if (cached) {
        this.bio = cached.bio ?? '';
        this.themeId.set(normalizeThemeId(cached.themeId));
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

  selectColor(colorIndex: number): void {
    const nextId = colorIndex * 3 + this.selectedMode();
    this.applyAndPersistTheme(nextId);
  }

  selectMode(mode: KahlaThemeMode): void {
    const nextId = this.selectedColorIndex() * 3 + mode;
    this.applyAndPersistTheme(nextId);
  }

  private applyAndPersistTheme(nextThemeId: number): void {
    const normalized = normalizeThemeId(nextThemeId);
    this.themeId.set(normalized);
    this.store.applyThemeId(normalized, true);
    void this.savePreferences(false);
  }

  autoSavePreferences(): void {
    void this.savePreferences(false);
  }

  async savePreferences(showSuccessToast: boolean): Promise<void> {
    this.saving.set(true);
    try {
      await this.api.updatePreferences({
        bio: this.bio,
        themeId: this.themeId(),
        allowHardInvitation: this.allowHardInvitation,
        allowSearchByName: this.allowSearchByName,
        enableEmailNotification: this.enableEmailNotification,
        enableEnterToSendMessage: this.enableEnterToSendMessage,
        enableHideMyOnlineStatus: this.enableHideMyOnlineStatus
      });
      this.store.applyThemeId(this.themeId(), true);
      if (showSuccessToast) {
        await this.store.refreshSessionAndThreads();
        this.store.showToast('Preferences saved.');
      }
    } catch {
      if (showSuccessToast) {
        this.store.showToast('Unable to save preferences right now.');
      }
    } finally {
      this.saving.set(false);
    }
  }

  async onAvatarSelected(event: Event): Promise<void> {
    const inputEl = event.target as HTMLInputElement;
    const file = inputEl.files?.[0];
    inputEl.value = '';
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

  async sendTestNotification(): Promise<void> {
    await this.store.sendTestLocalNotification();
  }

  async removeDevice(deviceId: number): Promise<void> {
    try {
      await this.api.deleteDevice(deviceId);
      await this.loadDevices();
      this.store.showToast('Device removed.');
    } catch {
      this.store.showToast('Failed to remove device.');
    }
  }

  async installPwa(): Promise<void> {
    const prompt = this.store.pwaInstallPrompt();
    if (!prompt) return;
    await prompt.prompt();
    this.store.pwaInstallPrompt.set(null);
  }

  formatDate(iso: string): string {
    try {
      return new Date(iso).toLocaleString();
    } catch {
      return iso;
    }
  }
}
