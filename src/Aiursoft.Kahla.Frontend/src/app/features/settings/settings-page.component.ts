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
  templateUrl: './settings-page.component.html',
  styleUrl: './settings-page.component.css'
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
