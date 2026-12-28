const CACHE_NAME = 'kahla-app-shell-v4';
const APP_SHELL_TIMEOUT_MS = 1500;
const APP_SHELL_URLS = [
  '/app',
  '/app/index.html',
  '/app/manifest.webmanifest',
  '/app/icons/192x192.png',
  '/favicon.ico',
  '/favicon_notify.ico',
  '/favicon.svg',
  '/logo.svg'
];

self.addEventListener('install', (event) => {
  self.skipWaiting();
  event.waitUntil(
    caches.open(CACHE_NAME).then((cache) =>
      Promise.allSettled(APP_SHELL_URLS.map((url) => cache.add(url)))
    )
  );
});

self.addEventListener('activate', (event) => {
  event.waitUntil(
    caches.keys().then((keys) =>
      Promise.all(keys.filter((k) => k !== CACHE_NAME).map((k) => caches.delete(k)))
    ).then(() => self.clients.claim())
  );
});

self.addEventListener('fetch', (event) => {
  const req = event.request;
  if (req.method !== 'GET') {
    return;
  }

  const url = new URL(req.url);
  if (url.origin !== self.location.origin) {
    return;
  }

  // Never intercept dynamic redirect routes that rely on auth cookies or query tokens
  if (
    url.pathname === '/app/invite' ||
    url.pathname.startsWith('/app/invite/') ||
    url.pathname === '/app/share-target' ||
    url.pathname.startsWith('/app/share-target/')
  ) {
    return;
  }

  // Strictly limit caching to /app and /app/* assets; never intercept ERP or /api/*
  if (url.pathname === '/app' || url.pathname === '/app/' || url.pathname === '/app/index.html') {
    event.respondWith(
      (async () => {
        const cached =
          (await caches.match(req)) ||
          (await caches.match('/app/index.html')) ||
          (await caches.match('/app'));

        const networkPromise = fetch(req).then((res) => {
          const contentType = res.headers.get('content-type') || '';
          if (res.ok && !res.redirected && contentType.includes('text/html')) {
            const copy = res.clone();
            caches.open(CACHE_NAME).then((cache) => cache.put(req, copy));
          }
          return res;
        });

        if (!cached) {
          return networkPromise;
        }

        // In weak/tunnel networks, serve the cached app shell after 1.5s instead of hanging on TCP timeout,
        // while letting the network request refresh the cache in the background when it resolves.
        const timeoutPromise = new Promise((resolve) =>
          setTimeout(() => resolve(cached), APP_SHELL_TIMEOUT_MS)
        );
        return Promise.race([networkPromise.catch(() => cached), timeoutPromise]);
      })()
    );
    return;
  }

  if (url.pathname.startsWith('/app/')) {
    event.respondWith(
      caches.match(req).then((cached) => {
        if (cached) {
          return cached;
        }
        return fetch(req).then((res) => {
          if (res.ok && !res.redirected) {
            const copy = res.clone();
            caches.open(CACHE_NAME).then((cache) => cache.put(req, copy));
          }
          return res;
        });
      })
    );
  }
});

self.addEventListener('push', (event) => {
  let payload = { title: 'Kahla', body: 'You have a new message.', threadId: null };
  if (event.data) {
    try {
      const parsed = event.data.json();
      payload = {
        title: parsed.title || 'Kahla',
        body: parsed.body || parsed.preview || 'New message',
        threadId: parsed.threadId ?? null
      };
    } catch {
      payload.body = event.data.text();
    }
  }

  const targetSuffix = payload.threadId ? `/app#/conversations/${payload.threadId}` : null;
  const tag = payload.threadId ? `kahla-thread-${payload.threadId}` : 'kahla';

  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((clients) => {
      if (targetSuffix) {
        const alreadyViewing = clients.some(
          (c) => c.focused && typeof c.url === 'string' && c.url.includes(targetSuffix)
        );
        if (alreadyViewing) {
          return undefined;
        }
      }

      return self.registration.showNotification(payload.title, {
        body: payload.body,
        icon: '/app/icons/192x192.png',
        badge: '/favicon.ico',
        tag,
        data: { threadId: payload.threadId }
      });
    })
  );
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  const threadId = event.notification.data?.threadId;
  const targetUrl = threadId ? `/app#/conversations/${threadId}` : '/app#/conversations';

  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((clients) => {
      for (const client of clients) {
        if (client.url.includes('/app') && 'focus' in client) {
          client.navigate(targetUrl);
          return client.focus();
        }
      }
      if (self.clients.openWindow) {
        return self.clients.openWindow(targetUrl);
      }
      return undefined;
    })
  );
});
