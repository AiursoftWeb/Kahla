import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { buildSetCultureUrl, clearAppShellCache, getCurrentLocale, t } from '../../core/i18n/i18n';
import { DeviceView, SupportedCulture } from '../../core/models/api.models';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KAHLA_COLOR_PALETTES, resolveKahlaTheme } from '../../core/theme/kahla-themes';

@Component({
  selector: 'kahla-settings-page',
  standalone: true,
  imports: [FormsModule, RouterLink],
  template: `
    <div id="view-settings" class="page-wrap">
      <header class="kahla-topbar kahla-topbar-float">
        <button
          type="button"
          class="kahla-topbar-btn"
          [title]="t('settings.close', 'Close settings')"
          [attr.aria-label]="t('settings.close', 'Close settings')"
          (click)="closePage()"
        >
          <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
          <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
        </button>
        <span class="kahla-topbar-title">{{ t('settings.title', 'Advanced Settings') }}</span>
        <span style="width: 34px;" aria-hidden="true"></span>
      </header>

      <div class="page-scroll">
        <div class="settings-stream">
          <div class="menu-section-title">{{ t('settings.general', 'General') }}</div>
          <div class="menu-group">
            <a class="menu-row" routerLink="/theme">
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M18.37 2.63 14 7l-1.59-1.59a2 2 0 0 0-2.82 0L8 7l9 9 1.59-1.59a2 2 0 0 0 0-2.82L17 10l4.37-4.37a2.12 2.12 0 1 0-3-3Z"/><path d="M9 8c-2 3-4 3.5-7 4l8 10c2-1 6-5 6-7"/><path d="M14.5 17.5 4.5 15"/></svg>
              </span>
              <span class="menu-row-title" style="flex: 1;">{{ t('common.theme', 'Theme') }}</span>
              <span class="row-meta-label">{{ currentThemeSummary() }}</span>
              <span class="menu-row-chevron" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
              </span>
            </a>

            <label class="menu-row language-row">
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><circle cx="12" cy="12" r="10"/><line x1="2" y1="12" x2="22" y2="12"/><path d="M12 2a15.3 15.3 0 0 1 4 10 15.3 15.3 0 0 1-4 10 15.3 15.3 0 0 1-4-10 15.3 15.3 0 0 1 4-10z"/></svg>
              </span>
              <span class="menu-row-title" style="flex: 1;">{{ t('settings.language', 'Language') }}</span>
              <select
                id="settings-language-select"
                class="language-select"
                [attr.aria-label]="t('settings.language', 'Language')"
                [disabled]="switchingLanguage()"
                [value]="currentCulture()"
                (change)="onLanguageChange($event)"
              >
                @for (lang of supportedCultures(); track lang.code) {
                  <option [value]="lang.code" [selected]="lang.code === currentCulture()">{{ lang.name }}</option>
                }
              </select>
            </label>

            <label class="menu-row toggle-row">
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="17 1 21 5 17 9"/><path d="M3 11V9a4 4 0 0 1 4-4h14"/><polyline points="7 23 3 19 7 15"/><path d="M21 13v2a4 4 0 0 1-4 4H3"/></svg>
              </span>
              <span class="menu-row-title" style="flex: 1;">{{ t('settings.enterToSend', 'Use Enter to send message') }}</span>
              <input
                type="checkbox"
                class="kahla-toggle"
                [(ngModel)]="enableEnterToSendMessage"
                (ngModelChange)="autoSavePreferences()"
              />
            </label>
          </div>
          <p class="menu-hint">{{ t('settings.enterToSendHint', 'You can still insert a line break with Shift+Enter if you enable it.') }}</p>

          <div class="menu-section-title">{{ t('settings.privacy', 'Privacy') }}</div>
          <div class="menu-group">
            <label class="menu-row toggle-row">
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22v-5"/><path d="M9 8V2"/><path d="M15 8V2"/><path d="M18 8v5a4 4 0 0 1-4 4h-4a4 4 0 0 1-4-4V8Z"/></svg>
              </span>
              <span class="menu-row-title" style="flex: 1;">{{ t('settings.showOnlineStatus', 'Show my online status') }}</span>
              <input
                type="checkbox"
                class="kahla-toggle"
                [ngModel]="!enableHideMyOnlineStatus"
                (ngModelChange)="setShowOnlineStatus($event)"
              />
            </label>

            <label class="menu-row toggle-row">
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><line x1="8" y1="6" x2="21" y2="6"/><line x1="8" y1="12" x2="21" y2="12"/><line x1="8" y1="18" x2="21" y2="18"/><line x1="3" y1="6" x2="3.01" y2="6"/><line x1="3" y1="12" x2="3.01" y2="12"/><line x1="3" y1="18" x2="3.01" y2="18"/></svg>
              </span>
              <span class="menu-row-title" style="flex: 1;">{{ t('settings.allowSearch', 'List me in search result') }}</span>
              <input
                type="checkbox"
                class="kahla-toggle"
                [(ngModel)]="allowSearchByName"
                (ngModelChange)="autoSavePreferences()"
              />
            </label>

            <label class="menu-row toggle-row">
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="3" y="11" width="18" height="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/></svg>
              </span>
              <span class="menu-row-title" style="flex: 1;">{{ t('settings.allowDirectInvites', 'Allow anyone to message me directly') }}</span>
              <input
                type="checkbox"
                class="kahla-toggle"
                [(ngModel)]="allowHardInvitation"
                (ngModelChange)="autoSavePreferences()"
              />
            </label>
          </div>

          <div class="menu-section-title">{{ t('settings.notification', 'Notification') }}</div>
          <div class="menu-group">
            <label class="menu-row toggle-row">
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M4 4h16c1.1 0 2 .9 2 2v12c0 1.1-.9 2-2 2H4c-1.1 0-2-.9-2-2V6c0-1.1.9-2 2-2z"/><polyline points="22,6 12,13 2,6"/></svg>
              </span>
              <span class="menu-row-title" style="flex: 1;">{{ t('settings.emailNotifications', 'Enable email notifications') }}</span>
              <input
                type="checkbox"
                class="kahla-toggle"
                [(ngModel)]="enableEmailNotification"
                (ngModelChange)="autoSavePreferences()"
              />
            </label>

            <button
              type="button"
              class="menu-row"
              [disabled]="enablingPush()"
              (click)="enablePush()"
            >
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M18 8A6 6 0 0 0 6 8c0 7-3 9-3 9h18s-3-2-3-9"/><path d="M13.73 21a2 2 0 0 1-3.46 0"/></svg>
              </span>
              <span class="menu-row-body">
                <span class="menu-row-title">{{ enablingPush() ? t('settings.subscribing', 'Subscribing...') : t('settings.pushSettings', 'Push notification settings') }}</span>
                <span class="menu-row-sub">{{ t('settings.pushSettingsSub', 'Register this browser using zero-config VAPID keys') }}</span>
              </span>
            </button>

            <button
              type="button"
              class="menu-row"
              [disabled]="sendingTestPush()"
              (click)="sendTestNotification()"
            >
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polygon points="11 5 6 9 2 9 2 15 6 15 11 19 11 5"/><path d="M15.54 8.46a5 5 0 0 1 0 7.07"/></svg>
              </span>
              <span class="menu-row-body">
                <span class="menu-row-title">{{ sendingTestPush() ? t('settings.sendingTestPush', 'Sending test notification...') : t('settings.sendTestPush', 'Send test notification') }}</span>
                @if (testPushStatus(); as status) {
                  <span class="menu-row-sub">{{ status }}</span>
                }
              </span>
            </button>

            @for (device of devices(); track device.id) {
              <div class="menu-row device-row">
                <span class="menu-icon" aria-hidden="true">
                  <svg viewBox="0 0 24 24" width="18" height="18" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><rect x="5" y="2" width="14" height="20" rx="2" ry="2"/><line x1="12" y1="18" x2="12.01" y2="18"/></svg>
                </span>
                <span class="menu-row-body">
                  <span class="menu-row-title">{{ device.name }}</span>
                  <span class="menu-row-sub">{{ device.ipAddress }} &middot; {{ formatDate(device.addTime) }}</span>
                </span>
                <button type="button" class="btn btn-sm btn-ghost" (click)="removeDevice(device.id)">
                  {{ t('common.remove', 'Remove') }}
                </button>
              </div>
            }
          </div>

          <div class="menu-section-title">{{ t('settings.accountProfile', 'Account & Profile') }}</div>
          <div class="menu-group">
            @if (store.session(); as me) {
              <div class="menu-row profile-row">
                <img [src]="me.avatarUrl" [alt]="me.displayName" class="profile-avatar" />
                <div class="menu-row-body">
                  <div class="profile-name">{{ me.displayName }}</div>
                  <div class="menu-row-sub">{{ me.email }}</div>
                </div>
                <label class="btn btn-sm">
                  {{ uploadingAvatar() ? t('common.uploading', 'Uploading...') : t('settings.changeAvatar', 'Change Avatar') }}
                  <input
                    type="file"
                    accept="image/*"
                    hidden
                    [disabled]="uploadingAvatar()"
                    (change)="onAvatarSelected($event)"
                  />
                </label>
              </div>
            }

            <div class="menu-row bio-row">
              <textarea
                class="textarea"
                rows="2"
                maxlength="200"
                [(ngModel)]="bio"
                [placeholder]="t('settings.bioPlaceholder', 'Bio — tell others a little about yourself...')"
              ></textarea>
              <button
                id="settings-save-btn"
                type="button"
                class="btn btn-primary btn-sm"
                [disabled]="saving()"
                (click)="savePreferences(true)"
              >
                {{ saving() ? t('common.saving', 'Saving...') : t('settings.savePreferences', 'Save Preferences') }}
              </button>
            </div>

            <a class="menu-row" href="/Manage/Index">
              <span class="menu-icon" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"/></svg>
              </span>
              <span class="menu-row-title" style="flex: 1;">{{ t('settings.manageAccount', 'Manage Account & Password') }}</span>
              <span class="menu-row-chevron" aria-hidden="true">
                <svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><polyline points="9 18 15 12 9 6"/></svg>
              </span>
            </a>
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

    .settings-stream {
      width: 100%;
      padding-bottom: 24px;
    }

    .toggle-row,
    .language-row {
      cursor: pointer;
    }

    .language-select {
      width: auto;
      max-width: min(300px, 68vw);
      min-width: 0;
      flex-shrink: 1;
      height: 34px;
      padding-inline: 10px;
      border-radius: 8px;
      border: 1px solid var(--border-subtle);
      background: var(--input-bg);
      color: var(--text-primary);
      font-size: 13px;
      font-family: inherit;
      cursor: pointer;
    }

    .language-select:disabled {
      opacity: 0.65;
      cursor: wait;
    }

    .row-meta-label {
      font-size: 13px;
      color: var(--text-muted);
      margin-inline-end: 4px;
    }

    .profile-row {
      flex-wrap: wrap;
      padding-top: 14px;
      padding-bottom: 14px;
    }

    .profile-avatar {
      width: 52px;
      height: 52px;
      border-radius: 50%;
      object-fit: cover;
      background: var(--accent-soft);
      flex-shrink: 0;
    }

    .profile-name {
      font-size: 15.5px;
      font-weight: 600;
    }

    .bio-row {
      flex-direction: column;
      align-items: flex-end;
      gap: 10px;
      padding-top: 12px;
      padding-bottom: 12px;
    }

    .device-row {
      padding-top: 8px;
      padding-bottom: 8px;
    }

    .menu-row:disabled {
      opacity: 0.65;
      cursor: wait;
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
export class SettingsPageComponent implements OnInit {
  private readonly api = inject(KahlaApiService);
  private readonly router = inject(Router);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  bio = '';
  allowHardInvitation = true;
  allowSearchByName = true;
  enableEmailNotification = false;
  enableEnterToSendMessage = true;
  enableHideMyOnlineStatus = false;

  readonly saving = signal(false);
  readonly uploadingAvatar = signal(false);
  readonly enablingPush = signal(false);
  readonly sendingTestPush = signal(false);
  readonly switchingLanguage = signal(false);
  readonly testPushStatus = signal<string | null>(null);
  readonly devices = signal<DeviceView[]>([]);

  readonly currentCulture = computed(() => getCurrentLocale());
  readonly supportedCultures = computed<SupportedCulture[]>(() => {
    const list = this.store.session()?.supportedCultures;
    if (list && list.length > 0) {
      return list;
    }
    const cur = this.currentCulture();
    return [{ code: cur, name: cur }];
  });

  readonly currentThemeSummary = computed(() => {
    const prefersDark =
      typeof window !== 'undefined' &&
      typeof window.matchMedia === 'function' &&
      window.matchMedia('(prefers-color-scheme: dark)').matches;
    const resolved = resolveKahlaTheme(this.store.themeId(), prefersDark);
    const palette = KAHLA_COLOR_PALETTES[resolved.colorIndex];
    const paletteLabel = this.paletteLabel(palette?.key ?? 'kahla', palette?.label ?? 'Kahla');
    const modeLabel =
      resolved.mode === 0
        ? t('theme.modeSystem', 'System')
        : resolved.mode === 1
          ? t('theme.modeLight', 'Light')
          : t('theme.modeDark', 'Dark');
    return `${paletteLabel} · ${modeLabel}`;
  });

  private paletteLabel(key: string, fallback: string): string {
    switch (key) {
      case 'sakura':
        return t('theme.colorSakura', fallback);
      case 'violet':
        return t('theme.colorViolet', fallback);
      case 'communist':
        return t('theme.colorCommunist', fallback);
      case 'grass':
        return t('theme.colorGrass', fallback);
      case 'yellow':
        return t('theme.colorYellow', fallback);
      default:
        return fallback;
    }
  }

  async onLanguageChange(event: Event): Promise<void> {
    const select = event.target as HTMLSelectElement;
    const targetCulture = select.value;
    const current = this.currentCulture();
    if (!targetCulture || targetCulture === current) {
      return;
    }
    if (this.isOffline()) {
      select.value = current;
      this.store.showToast(t('settings.languageOffline', 'You are offline; reconnect to change language.'));
      return;
    }
    this.switchingLanguage.set(true);
    try {
      await clearAppShellCache();
      window.location.assign(buildSetCultureUrl(targetCulture, '/settings'));
    } catch {
      select.value = current;
      this.switchingLanguage.set(false);
    }
  }

  ngOnInit(): void {
    const cached = this.store.preferences();
    if (cached) {
      this.applyPrefsToForm(cached);
    }
    void this.loadData();
  }

  closePage(): void {
    if (typeof window !== 'undefined' && window.innerWidth <= 768) {
      void this.router.navigate(['/me']);
    } else {
      void this.router.navigate(['/conversations']);
    }
  }

  private applyPrefsToForm(prefs: {
    bio?: string | null;
    allowHardInvitation: boolean;
    allowSearchByName: boolean;
    enableEmailNotification: boolean;
    enableEnterToSendMessage: boolean;
    enableHideMyOnlineStatus: boolean;
  }): void {
    this.bio = prefs.bio ?? '';
    this.allowHardInvitation = prefs.allowHardInvitation;
    this.allowSearchByName = prefs.allowSearchByName;
    this.enableEmailNotification = prefs.enableEmailNotification;
    this.enableEnterToSendMessage = prefs.enableEnterToSendMessage;
    this.enableHideMyOnlineStatus = prefs.enableHideMyOnlineStatus;
  }

  private isOffline(): boolean {
    return (
      (typeof navigator !== 'undefined' && navigator.onLine === false) ||
      this.store.connectionState() === 'offline'
    );
  }

  private async loadData(): Promise<void> {
    if (this.isOffline()) return;
    try {
      const prefs = await this.api.getPreferences();
      this.store.preferences.set(prefs);
      this.applyPrefsToForm(prefs);
    } catch {
      // Cached prefs already applied
    }

    await this.loadDevices();
  }

  private async loadDevices(): Promise<void> {
    if (this.isOffline()) return;
    try {
      const res = await this.api.getDevices();
      this.devices.set(res.items ?? []);
    } catch {
      // Offline
    }
  }

  setShowOnlineStatus(show: boolean): void {
    this.enableHideMyOnlineStatus = !show;
    this.autoSavePreferences();
  }

  autoSavePreferences(): void {
    void this.savePreferences(false);
  }

  async savePreferences(showSuccessToast: boolean): Promise<void> {
    if (this.isOffline()) {
      if (showSuccessToast) {
        this.store.showToast(t('settings.prefsOffline', 'You are offline; preferences will sync once connected.'));
      }
      return;
    }
    this.saving.set(true);
    try {
      await this.api.updatePreferences({
        bio: this.bio,
        themeId: this.store.themeId(),
        allowHardInvitation: this.allowHardInvitation,
        allowSearchByName: this.allowSearchByName,
        enableEmailNotification: this.enableEmailNotification,
        enableEnterToSendMessage: this.enableEnterToSendMessage,
        enableHideMyOnlineStatus: this.enableHideMyOnlineStatus
      });
      if (showSuccessToast) {
        await this.store.refreshSessionAndThreads();
        this.store.showToast(t('settings.prefsSaved', 'Preferences saved.'));
      }
    } catch {
      if (showSuccessToast) {
        this.store.showToast(t('settings.prefsSaveFailed', 'Unable to save preferences right now.'));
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
      this.store.showToast(t('settings.avatarUpdated', 'Avatar updated.'));
    } catch {
      this.store.showToast(t('settings.avatarUploadFailed', 'Failed to upload avatar.'));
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
    if (this.sendingTestPush()) return;
    this.sendingTestPush.set(true);
    try {
      if (!this.isOffline() && this.devices().length > 0) {
        this.testPushStatus.set(t('settings.testPushSendingCount', 'Sending to {0} registered device(s)...', this.devices().length));
        try {
          const res = await this.api.sendTestPush();
          const prunedNote = res.pruned > 0 ? ` ${t('settings.testPushPruned', '({0} expired removed)', res.pruned)}` : '';
          const msg =
            res.attempted > 0 && res.delivered === 0
              ? t('settings.testPushGatewayFailed', '0/{0} delivered{1} — push gateway timed out or unreachable from server.', res.attempted, prunedNote)
              : t('settings.testPushResult', 'Push sent: {0}/{1} delivered{2}.', res.delivered, res.attempted, prunedNote);
          this.testPushStatus.set(msg);
          this.store.showToast(msg);
          setTimeout(() => void this.loadDevices(), 200);
          return;
        } catch {
          const msg = t('settings.testPushRequestFailed', 'Server test push request failed.');
          this.testPushStatus.set(msg);
          this.store.showToast(msg);
          return;
        }
      }
      this.testPushStatus.set(null);
      await this.store.sendTestLocalNotification();
    } finally {
      this.sendingTestPush.set(false);
    }
  }

  async removeDevice(deviceId: number): Promise<void> {
    try {
      await this.api.deleteDevice(deviceId);
      await this.loadDevices();
      this.store.showToast(t('settings.deviceRemoved', 'Device removed.'));
    } catch {
      this.store.showToast(t('settings.deviceRemoveFailed', 'Failed to remove device.'));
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
