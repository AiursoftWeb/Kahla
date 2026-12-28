let cache: Map<string, string> | null = null;

function loadLocData(): Map<string, string> {
  if (cache) {
    return cache;
  }

  cache = new Map<string, string>();
  if (typeof document === 'undefined') {
    return cache;
  }

  const container = document.getElementById('loc-data');
  if (!container) {
    return cache;
  }

  const spans = container.querySelectorAll('span[data-key]');
  spans.forEach((span) => {
    const key = span.getAttribute('data-key');
    if (key) {
      cache!.set(key, span.textContent ?? '');
    }
  });

  return cache;
}

export function t(key: string, fallback: string, ...args: (string | number)[]): string {
  const localized = loadLocData().get(key);
  const template = localized && localized.length > 0 ? localized : fallback;
  if (args.length === 0) {
    return template;
  }
  return template.replace(/\{(\d+)\}/g, (match, index) => {
    const value = args[Number(index)];
    return value === undefined ? match : String(value);
  });
}

export function getCurrentLocale(): string {
  if (typeof document === 'undefined') {
    return 'en-US';
  }
  const container = document.getElementById('loc-data');
  const fromLocData = container?.getAttribute('data-culture')?.trim();
  if (fromLocData) {
    return fromLocData;
  }
  const fromHtml = document.documentElement.lang?.trim();
  return fromHtml || 'en-US';
}

export async function clearAppShellCache(): Promise<void> {
  if (typeof caches === 'undefined') {
    return;
  }
  try {
    const names = await caches.keys();
    await Promise.all(
      names
        .filter((name) => name.startsWith('kahla-app-shell-'))
        .map(async (name) => {
          const store = await caches.open(name);
          await Promise.all([
            store.delete('/app'),
            store.delete('/app/'),
            store.delete('/app/index.html')
          ]);
        })
    );
  } catch {
    // Ignore CacheStorage restrictions.
  }
}

export function buildSetCultureUrl(culture: string, hashPath = '/settings'): string {
  const normalizedHash = hashPath.startsWith('/') ? hashPath : `/${hashPath}`;
  return `/Culture/Set?culture=${encodeURIComponent(culture)}&returnUrl=${encodeURIComponent(`/app#${normalizedHash}`)}`;
}
