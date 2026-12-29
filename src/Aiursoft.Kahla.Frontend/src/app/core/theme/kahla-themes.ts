export type KahlaColorKey = 'kahla' | 'sakura' | 'violet' | 'communist' | 'grass' | 'yellow';
export type KahlaThemeMode = 0 | 1 | 2; // 0 = auto, 1 = light, 2 = dark

export interface KahlaColorPalette {
  index: number;
  key: KahlaColorKey;
  label: string;
  swatch: string;
  themeColor: string;
  darkThemeColor: string;
}

export const KAHLA_COLOR_PALETTES: readonly KahlaColorPalette[] = [
  { index: 0, key: 'kahla', label: 'Kahla', swatch: '#38cbf0', themeColor: '#18a4f9', darkThemeColor: '#18a4f9' },
  { index: 1, key: 'sakura', label: 'Sakura', swatch: '#fb7299', themeColor: '#cf4c78', darkThemeColor: '#cf4c78' },
  { index: 2, key: 'violet', label: 'Violet', swatch: '#8e44ad', themeColor: '#5f4b8b', darkThemeColor: '#5f4b8b' },
  { index: 3, key: 'communist', label: 'Communist', swatch: '#bd161e', themeColor: '#df2710', darkThemeColor: '#c92014' },
  { index: 4, key: 'grass', label: 'Grass', swatch: '#4ba950', themeColor: '#409344', darkThemeColor: '#409344' },
  { index: 5, key: 'yellow', label: 'Yellow', swatch: '#f4d03f', themeColor: '#d4a00a', darkThemeColor: '#c99708' }
];

export interface ResolvedKahlaTheme {
  themeId: number;
  colorIndex: number;
  colorKey: KahlaColorKey;
  mode: KahlaThemeMode;
  isDark: boolean;
  className: string;
  themeColor: string;
}

export function normalizeThemeId(raw: unknown): number {
  const num = typeof raw === 'number' ? raw : Number(raw);
  if (!Number.isFinite(num)) {
    return 0;
  }
  const intVal = Math.trunc(num);
  if (intVal < 0 || intVal > 17) {
    return 0;
  }
  return intVal;
}

export function resolveKahlaTheme(themeId: number, prefersDark: boolean): ResolvedKahlaTheme {
  const normalized = normalizeThemeId(themeId);
  const colorIndex = Math.floor(normalized / 3);
  const mode = (normalized % 3) as KahlaThemeMode;
  const palette = KAHLA_COLOR_PALETTES[colorIndex] ?? KAHLA_COLOR_PALETTES[0];
  const isDark = mode === 2 || (mode === 0 && prefersDark);

  return {
    themeId: normalized,
    colorIndex,
    colorKey: palette.key,
    mode,
    isDark,
    className: `theme-${palette.key}-${isDark ? 'dark' : 'light'}`,
    themeColor: isDark ? palette.darkThemeColor : palette.themeColor
  };
}
