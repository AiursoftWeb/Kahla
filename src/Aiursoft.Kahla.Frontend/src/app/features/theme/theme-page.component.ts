import { Component, computed, inject } from '@angular/core';
import { Router } from '@angular/router';
import { t } from '../../core/i18n/i18n';
import { KahlaApiService } from '../../core/services/kahla-api.service';
import { KahlaStoreService } from '../../core/services/kahla-store.service';
import { KAHLA_COLOR_PALETTES, KahlaThemeMode, normalizeThemeId } from '../../core/theme/kahla-themes';

@Component({
  selector: 'kahla-theme-page',
  standalone: true,
  template: `
    <div id="view-theme" class="page-wrap">
      <header class="kahla-topbar kahla-topbar-float">
        <button
          type="button"
          class="kahla-topbar-btn"
          [title]="t('theme.close', 'Close theme settings')"
          [attr.aria-label]="t('theme.close', 'Close theme settings')"
          (click)="closePage()"
        >
          <svg class="close-icon-desktop" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><line x1="18" y1="6" x2="6" y2="18"/><line x1="6" y1="6" x2="18" y2="18"/></svg>
          <svg class="back-icon-mobile" viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><polyline points="15 18 9 12 15 6"/></svg>
        </button>
        <span class="kahla-topbar-title">{{ t('common.theme', 'Theme') }}</span>
        <span style="width: 34px;" aria-hidden="true"></span>
      </header>

      <div class="theme-canvas">
        <div class="theme-section-title">{{ t('theme.primaryColor', 'Primary color') }}</div>
        <div class="chip-row" role="group" [attr.aria-label]="t('theme.primaryColor', 'Primary color')">
          @for (palette of palettes; track palette.index) {
            <button
              type="button"
              class="theme-chip"
              [attr.data-theme-color]="palette.key"
              [class.selected]="selectedColorIndex() === palette.index"
              (click)="selectColor(palette.index)"
            >
              <span class="chip-dot" [style.background]="palette.swatch"></span>
              <span class="chip-label">{{ paletteLabel(palette.key, palette.label) }}</span>
              @if (selectedColorIndex() === palette.index) {
                <svg class="chip-check" viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="20 6 9 17 4 12"/></svg>
              }
            </button>
          }
        </div>

        <div class="theme-section-title" style="margin-top: 22px;">{{ t('theme.appearance', 'Appearance') }}</div>
        <div class="chip-row" role="group" [attr.aria-label]="t('theme.appearance', 'Appearance')">
          <button
            type="button"
            class="theme-chip"
            data-theme-mode="auto"
            [class.selected]="selectedMode() === 0"
            (click)="selectMode(0)"
          >
            <svg class="chip-half-icon" viewBox="0 0 24 24" width="16" height="16" aria-hidden="true">
              <circle cx="12" cy="12" r="9.5" fill="none" stroke="currentColor" stroke-width="2" />
              <path d="M12 2.5a9.5 9.5 0 0 1 0 19z" fill="currentColor" />
            </svg>
            <span class="chip-label">{{ t('theme.modeSystem', 'System') }}</span>
            @if (selectedMode() === 0) {
              <svg class="chip-check" viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="20 6 9 17 4 12"/></svg>
            }
          </button>

          <button
            type="button"
            class="theme-chip"
            data-theme-mode="light"
            [class.selected]="selectedMode() === 1"
            (click)="selectMode(1)"
          >
            <span class="chip-dot chip-dot-light"></span>
            <span class="chip-label">{{ t('theme.modeLight', 'Light') }}</span>
            @if (selectedMode() === 1) {
              <svg class="chip-check" viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="20 6 9 17 4 12"/></svg>
            }
          </button>

          <button
            type="button"
            class="theme-chip"
            data-theme-mode="dark"
            [class.selected]="selectedMode() === 2"
            (click)="selectMode(2)"
          >
            <span class="chip-dot chip-dot-dark"></span>
            <span class="chip-label">{{ t('theme.modeDark', 'Dark') }}</span>
            @if (selectedMode() === 2) {
              <svg class="chip-check" viewBox="0 0 24 24" width="14" height="14" fill="none" stroke="currentColor" stroke-width="2.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><polyline points="20 6 9 17 4 12"/></svg>
            }
          </button>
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

    .theme-canvas {
      flex: 1;
      min-height: 0;
      overflow-y: auto;
      overscroll-behavior-y: contain;
      -webkit-overflow-scrolling: touch;
      padding: calc(45px + env(safe-area-inset-top, 0px) + 17px) 24px calc(36px + env(safe-area-inset-bottom, 0px));
      background: var(--bg-app);
    }

    .theme-section-title {
      font-size: 13.5px;
      font-weight: 500;
      color: var(--primary-2);
      margin-bottom: 12px;
    }

    .chip-row {
      display: flex;
      flex-wrap: wrap;
      gap: 10px;
    }

    .theme-chip {
      height: 34px;
      display: inline-flex;
      align-items: center;
      gap: 8px;
      padding-block: 0;
      padding-inline: 10px 14px;
      border: none;
      border-radius: 17px;
      background: var(--bg-surface);
      color: var(--text-primary);
      font-size: 13.5px;
      font-weight: 500;
      box-shadow: 0 1px 4px rgba(0, 0, 0, 0.08);
      transition: background 0.16s ease, color 0.16s ease, transform 0.1s ease, box-shadow 0.16s ease;
    }

    .theme-chip:hover {
      background: var(--bg-surface-hover);
      box-shadow: 0 2px 8px rgba(0, 0, 0, 0.12);
    }

    .theme-chip:active {
      transform: scale(0.96);
    }

    .theme-chip.selected {
      background: var(--primary-3);
      color: var(--text-bubble-out);
      box-shadow: 0 2px 8px rgba(0, 0, 0, 0.18);
    }

    .chip-dot {
      width: 14px;
      height: 14px;
      border-radius: 50%;
      flex-shrink: 0;
      box-sizing: border-box;
    }

    .chip-dot-light {
      background: #efeff4;
      border: 1px solid rgba(0, 0, 0, 0.14);
    }

    .chip-dot-dark {
      background: #2c3e50;
      border: 1px solid rgba(255, 255, 255, 0.2);
    }

    .theme-chip.selected .chip-dot {
      width: 16px;
      height: 16px;
      border: 2px solid #ffffff;
    }

    .chip-half-icon {
      flex-shrink: 0;
    }

    .chip-label {
      white-space: nowrap;
    }

    .chip-check {
      flex-shrink: 0;
      margin-inline-start: -2px;
    }

    @media (max-width: 768px) {
      .close-icon-desktop {
        display: none;
      }

      .back-icon-mobile {
        display: inline;
      }

      .theme-canvas {
        padding: calc(45px + env(safe-area-inset-top, 0px) + 17px) 16px calc(36px + env(safe-area-inset-bottom, 0px));
      }
    }
  `]
})
export class ThemePageComponent {
  private readonly api = inject(KahlaApiService);
  private readonly router = inject(Router);
  readonly store = inject(KahlaStoreService);
  readonly t = t;

  readonly palettes = KAHLA_COLOR_PALETTES;

  private pendingPersistThemeId: number | null = null;
  private persistingTheme = false;

  readonly selectedColorIndex = computed(() => Math.floor(this.store.themeId() / 3));
  readonly selectedMode = computed<KahlaThemeMode>(() => (this.store.themeId() % 3) as KahlaThemeMode);

  paletteLabel(key: string, fallback: string): string {
    switch (key) {
      case 'sakura':
        return t('theme.colorSakura', fallback);
      case 'violet':
        return t('theme.colorViolet', fallback);
      case 'crimson':
        return t('theme.colorCrimson', fallback);
      case 'grass':
        return t('theme.colorGrass', fallback);
      case 'yellow':
        return t('theme.colorYellow', fallback);
      default:
        return fallback;
    }
  }

  closePage(): void {
    if (typeof window !== 'undefined' && window.innerWidth <= 768) {
      void this.router.navigate(['/me']);
    } else {
      void this.router.navigate(['/conversations']);
    }
  }

  selectColor(colorIndex: number): void {
    this.applyAndPersist(colorIndex * 3 + this.selectedMode());
  }

  selectMode(mode: KahlaThemeMode): void {
    this.applyAndPersist(this.selectedColorIndex() * 3 + mode);
  }

  private applyAndPersist(rawId: number): void {
    const normalized = normalizeThemeId(rawId);
    this.store.applyThemeId(normalized, true);
    if (typeof navigator !== 'undefined' && navigator.onLine === false) {
      return;
    }
    this.pendingPersistThemeId = normalized;
    if (!this.persistingTheme) {
      void this.flushPendingThemePersist();
    }
  }

  private async flushPendingThemePersist(): Promise<void> {
    this.persistingTheme = true;
    try {
      while (this.pendingPersistThemeId !== null) {
        const nextThemeId = this.pendingPersistThemeId;
        this.pendingPersistThemeId = null;
        try {
          await this.api.updatePreferences({ themeId: nextThemeId });
        } catch {
          // Theme remains applied locally when offline
        }
      }
    } finally {
      this.persistingTheme = false;
    }
  }
}
