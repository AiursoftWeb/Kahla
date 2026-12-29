import { Injectable, inject } from '@angular/core';
import { t } from '../i18n/i18n';
import { urlBase64ToUint8Array } from '../protocol/message-protocol';
import { mapDeviceName } from '../utils/kahla-utils';
import { KahlaApiService } from './kahla-api.service';

/**
 * Registers the /app/-scoped Service Worker, subscribes browsers to zero-config VAPID Web Push,
 * and dispatches local test notifications.
 */
@Injectable({ providedIn: 'root' })
export class KahlaPushService {
  private readonly api = inject(KahlaApiService);
  private swRegistration: ServiceWorkerRegistration | null = null;

  registerServiceWorker(): void {
    if (typeof navigator !== 'undefined' && 'serviceWorker' in navigator) {
      navigator.serviceWorker
        .register('/app/sw.js', { scope: '/app/' })
        .then((reg) => {
          this.swRegistration = reg;
        })
        .catch(() => {
          // Non-fatal in restricted or insecure contexts.
        });
    }
  }

  async enableWebPush(notify: (message: string) => void): Promise<boolean> {
    if (typeof window === 'undefined' || !('serviceWorker' in navigator) || !('PushManager' in window)) {
      notify(t('store.webPushUnsupported', 'Web Push is not supported in this browser.'));
      return false;
    }

    const permission = await Notification.requestPermission();
    if (permission !== 'granted') {
      notify(t('store.notifPermissionDenied', 'Notification permission was denied.'));
      return false;
    }

    const registration =
      this.swRegistration ??
      (await navigator.serviceWorker.getRegistration('/app/')) ??
      (await navigator.serviceWorker.register('/app/sw.js', { scope: '/app/' }));
    this.swRegistration = registration;

    const vapid = await this.api.getVapidPublicKey();
    const subscription = await registration.pushManager.subscribe({
      userVisibleOnly: true,
      applicationServerKey: urlBase64ToUint8Array(vapid.publicKey)
    });

    const json = subscription.toJSON();
    if (!json.endpoint || !json.keys?.['p256dh'] || !json.keys?.['auth']) {
      notify(t('store.pushKeysFailed', 'Failed to extract browser push keys.'));
      return false;
    }

    await this.api.registerDevice({
      name: mapDeviceName(navigator.userAgent),
      pushEndpoint: json.endpoint,
      pushP256Dh: json.keys['p256dh'],
      pushAuth: json.keys['auth']
    });
    notify(t('store.pushEnabled', 'Browser push notifications enabled.'));
    return true;
  }

  async sendTestLocalNotification(notify: (message: string) => void): Promise<void> {
    if (typeof window === 'undefined' || !('Notification' in window)) {
      notify(t('store.notifUnsupported', 'Notifications are not supported in this browser.'));
      return;
    }

    let permission = Notification.permission;
    if (permission === 'default') {
      permission = await Notification.requestPermission();
    }
    if (permission !== 'granted') {
      notify(t('store.notifPermissionDenied', 'Notification permission was denied.'));
      return;
    }

    try {
      const reg = this.swRegistration ?? (await navigator.serviceWorker?.getRegistration('/app/'));
      if (reg && 'showNotification' in reg) {
        await reg.showNotification(t('store.testNotifTitle', 'Kahla Test Notification'), {
          body: t('store.testNotifBody', 'Push notifications are working on this device.'),
          icon: '/app/icons/192x192.png',
          badge: '/favicon.ico',
          tag: 'kahla-test'
        });
      } else {
        new Notification(t('store.testNotifTitle', 'Kahla Test Notification'), {
          body: t('store.testNotifBody', 'Push notifications are working on this device.'),
          icon: '/app/icons/192x192.png'
        });
      }
      notify(t('store.testNotifSent', 'Test notification sent.'));
    } catch {
      notify(t('store.testNotifFailed', 'Unable to display test notification.'));
    }
  }
}
