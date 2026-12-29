import { Injectable, inject, signal } from '@angular/core';
import { KahlaIndexedDbService } from '../storage/kahla-idb';
import { normalizeThemeId, resolveKahlaTheme } from '../theme/kahla-themes';

/**
 * Manages Kahla's 12 concrete themes (6 accents x light/dark/system), keeps <meta name="theme-color">
 * aligned with the header top color stop, and updates the browser tab unread badge/favicon.
 */
@Injectable({ providedIn: 'root' })
export class KahlaThemeService {
  private readonly idb = inject(KahlaIndexedDbService);

  readonly themeId = signal<number>(0);
  readonly darkTheme = signal<boolean>(false);

  private mediaQuery: MediaQueryList | null = null;
  private readonly onMediaChange = (): void => {
    if (this.themeId() % 3 === 0) {
      this.applyThemeId(this.themeId());
    }
  };

  resolveInitialThemeId(cachedThemeId: number | null): number {
    try {
      const localRaw = localStorage.getItem('kahla_theme_id');
      if (localRaw !== null) {
        return normalizeThemeId(localRaw);
      }
      if (cachedThemeId !== null) {
        return normalizeThemeId(cachedThemeId);
      }
    } catch {
      if (cachedThemeId !== null) {
        return normalizeThemeId(cachedThemeId);
      }
    }
    return 0;
  }

  applyThemeId(rawThemeId: number): number {
    const id = normalizeThemeId(rawThemeId);
    const prefersDark =
      typeof window !== 'undefined' &&
      typeof window.matchMedia === 'function' &&
      window.matchMedia('(prefers-color-scheme: dark)').matches;
    const resolved = resolveKahlaTheme(id, prefersDark);

    this.themeId.set(resolved.themeId);
    this.darkTheme.set(resolved.isDark);

    if (typeof document !== 'undefined') {
      const root = document.documentElement;
      root.className = resolved.className;
      root.setAttribute('data-theme', resolved.isDark ? 'dark' : 'light');
      const meta = document.querySelector('meta[name="theme-color"]');
      if (meta) {
        meta.setAttribute('content', resolved.themeColor);
      }
    }

    if (typeof window !== 'undefined' && typeof window.matchMedia === 'function') {
      if (resolved.mode === 0) {
        if (!this.mediaQuery) {
          this.mediaQuery = window.matchMedia('(prefers-color-scheme: dark)');
          this.mediaQuery.addEventListener('change', this.onMediaChange);
        }
      } else if (this.mediaQuery) {
        this.mediaQuery.removeEventListener('change', this.onMediaChange);
        this.mediaQuery = null;
      }
    }

    try {
      localStorage.setItem('kahla_theme_id', String(resolved.themeId));
    } catch {
      // Ignore storage restrictions.
    }
    void this.idb.setMeta('theme_id', resolved.themeId);

    return resolved.themeId;
  }

  syncDocumentBadge(unreadCount: number, projectName?: string | null): void {
    if (typeof document === 'undefined') return;
    const project = projectName || 'Aiursoft Kahla';
    document.title = unreadCount > 0 ? `(${unreadCount > 99 ? '99+' : unreadCount}) ${project}` : project;
    const icon = document.getElementById('kahla-favicon') as HTMLLinkElement | null;
    if (icon) {
      icon.href = unreadCount > 0 ? '/favicon_notify.ico' : '/favicon.ico';
    }
  }
}
