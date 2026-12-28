import { t } from '../i18n/i18n';
import { CreateSoftInviteResponse } from '../models/api.models';
import { MessageEnvelopeV2 } from '../protocol/message-protocol';

export function buildInviteUrl(token: string): string {
  const path = `/app/invite?token=${encodeURIComponent(token)}`;
  if (typeof window !== 'undefined' && window.location?.origin) {
    return `${window.location.origin}${path}`;
  }
  return path;
}

export function extractInviteToken(raw: string): string {
  const trimmed = raw.trim();
  if (!trimmed) return '';

  // Match hash-routed or direct invite URLs containing a token query parameter.
  const tokenMatch = trimmed.match(/[?&#]token=([^&#\s]+)/i);
  if (tokenMatch?.[1]) {
    try {
      return decodeURIComponent(tokenMatch[1]).trim();
    } catch {
      return tokenMatch[1].trim();
    }
  }

  return trimmed;
}

export function buildGroupInviteEnvelope(
  inv: CreateSoftInviteResponse,
  fallbackInviterName?: string
): MessageEnvelopeV2 {
  const inviterName = inv.inviterDisplayName?.trim() || fallbackInviterName?.trim() || undefined;
  return {
    version: 2,
    preview: `Group invitation: ${inv.threadName}`,
    segments: [
      {
        type: 'thread-invitation',
        content: {
          token: inv.token,
          id: inv.threadId,
          name: inv.threadName,
          avatar: inv.threadIconUrl,
          ...(typeof inv.memberCount === 'number' && inv.memberCount > 0
            ? { memberCount: inv.memberCount }
            : {}),
          ...(inviterName ? { inviterName } : {}),
          ...(inv.expireTime ? { expiresAt: inv.expireTime } : {})
        }
      }
    ]
  };
}

export function formatInviteRemaining(expiresAt?: string): { expired: boolean; label: string } {
  if (!expiresAt) {
    return { expired: false, label: '' };
  }
  const expMs = Date.parse(expiresAt);
  if (Number.isNaN(expMs)) {
    return { expired: false, label: '' };
  }
  const diffMs = expMs - Date.now();
  if (diffMs <= 0) {
    return { expired: true, label: t('common.expired', 'Expired') };
  }
  const diffHours = diffMs / (1000 * 60 * 60);
  if (diffHours >= 24) {
    const days = Math.ceil(diffHours / 24);
    return { expired: false, label: t('invite.expiresInDays', 'Expires in {0}d', days) };
  }
  if (diffHours >= 1) {
    const hours = Math.ceil(diffHours);
    return { expired: false, label: t('invite.expiresInHours', 'Expires in {0}h', hours) };
  }
  return { expired: false, label: t('invite.expiresSoon', 'Expires soon') };
}

export async function copyTextToClipboard(text: string): Promise<boolean> {
  if (!text) return false;
  try {
    if (typeof navigator !== 'undefined' && navigator.clipboard?.writeText) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // Fall back to execCommand below for restricted contexts.
  }

  try {
    if (typeof document === 'undefined') return false;
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.style.position = 'fixed';
    ta.style.opacity = '0';
    document.body.appendChild(ta);
    ta.focus();
    ta.select();
    const ok = document.execCommand('copy');
    document.body.removeChild(ta);
    return ok;
  } catch {
    return false;
  }
}
