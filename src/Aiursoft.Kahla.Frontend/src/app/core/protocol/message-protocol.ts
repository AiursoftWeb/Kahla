export interface MessageReplyTo {
  offset: number;
  senderId: string;
  senderName?: string;
  preview: string;
}

export interface TextSegment {
  type: 'text';
  content: string;
}

export interface ImageSegmentContent {
  file: string;
  alt?: string;
  fileName?: string;
  size?: number;
  width?: number;
  height?: number;
}

export interface ImageSegment {
  type: 'image';
  content: ImageSegmentContent;
}

export interface VoiceSegmentContent {
  file: string;
  alt?: string;
  fileName?: string;
  size?: number;
  duration?: number;
}

export interface VoiceSegment {
  type: 'voice';
  content: VoiceSegmentContent;
}

export interface VideoSegmentContent {
  file: string;
  alt?: string;
  fileName?: string;
  size?: number;
  duration?: number;
  width?: number;
  height?: number;
}

export interface VideoSegment {
  type: 'video';
  content: VideoSegmentContent;
}

export interface FileSegmentContent {
  file: string;
  alt?: string;
  fileName?: string;
  size?: number;
}

export interface FileSegment {
  type: 'file';
  content: FileSegmentContent;
}

export interface ContactCardContent {
  userid: string;
  name: string;
  userName?: string;
  avatar: string;
}

export interface ContactCardSegment {
  type: 'contact-card';
  content: ContactCardContent;
}

export interface ThreadInvitationContent {
  token: string;
  id: number | string;
  name: string;
  avatar: string;
  memberCount?: number;
  inviterName?: string;
  expiresAt?: string;
}

export interface ThreadInvitationSegment {
  type: 'thread-invitation';
  content: ThreadInvitationContent;
}

export interface UnknownSegment {
  type: 'unknown';
  originalType: string;
  fallbackText: string;
}

export type MessageSegment =
  | TextSegment
  | ImageSegment
  | VoiceSegment
  | VideoSegment
  | FileSegment
  | ContactCardSegment
  | ThreadInvitationSegment
  | UnknownSegment;

export interface MessageEnvelopeV2 {
  version: number;
  preview: string;
  replyTo?: MessageReplyTo;
  segments: MessageSegment[];
}

export function buildTextEnvelope(text: string, replyTo?: MessageReplyTo): MessageEnvelopeV2 {
  const preview = text.trim().replace(/\s+/g, ' ').slice(0, 96);
  return {
    version: 2,
    preview,
    ...(replyTo ? { replyTo } : {}),
    segments: [{ type: 'text', content: text }]
  };
}

export function encodeMessageEnvelope(envelope: MessageEnvelopeV2): string {
  return JSON.stringify(envelope);
}

export function decodeMessageEnvelope(rawContent: string, fallbackPreview = ''): MessageEnvelopeV2 {
  if (!rawContent) {
    return { version: 2, preview: fallbackPreview, segments: [{ type: 'text', content: '' }] };
  }

  const trimmed = rawContent.trim();
  if (trimmed.startsWith('{')) {
    try {
      const parsed = JSON.parse(trimmed) as {
        version?: number;
        preview?: string;
        replyTo?: MessageReplyTo;
        segments?: Array<{ type?: string; content?: unknown }>;
      };

      if (parsed && Array.isArray(parsed.segments) && parsed.segments.length > 0) {
        const preview = typeof parsed.preview === 'string' && parsed.preview.length > 0
          ? parsed.preview
          : fallbackPreview;

        const segments: MessageSegment[] = parsed.segments.map((seg) => {
          switch (seg.type) {
            case 'text':
              return { type: 'text', content: typeof seg.content === 'string' ? seg.content : '' };
            case 'image':
              return { type: 'image', content: seg.content as ImageSegmentContent };
            case 'voice':
              return { type: 'voice', content: seg.content as VoiceSegmentContent };
            case 'video':
              return { type: 'video', content: seg.content as VideoSegmentContent };
            case 'file':
              return { type: 'file', content: seg.content as FileSegmentContent };
            case 'contact-card':
              return { type: 'contact-card', content: seg.content as ContactCardContent };
            case 'thread-invitation':
              return { type: 'thread-invitation', content: seg.content as ThreadInvitationContent };
            default:
              return {
                type: 'unknown',
                originalType: seg.type || 'unknown',
                fallbackText: preview || '[Unsupported message segment]'
              };
          }
        });

        return {
          version: typeof parsed.version === 'number' ? parsed.version : 2,
          preview,
          replyTo: parsed.replyTo,
          segments
        };
      }
    } catch {
      // Non-JSON plain text falls back cleanly below.
    }
  }

  return {
    version: 2,
    preview: fallbackPreview || rawContent.slice(0, 96),
    segments: [{ type: 'text', content: rawContent }]
  };
}

export function extractVaultPaths(envelope: MessageEnvelopeV2): string[] {
  const paths: string[] = [];
  for (const seg of envelope.segments) {
    if (
      (seg.type === 'image' || seg.type === 'voice' || seg.type === 'video' || seg.type === 'file') &&
      seg.content?.file &&
      seg.content.file.startsWith('chat/')
    ) {
      paths.push(seg.content.file);
    }
  }
  return paths;
}

export function formatBytes(bytes?: number): string {
  if (!bytes || bytes <= 0) return '';
  const units = ['B', 'KB', 'MB', 'GB'];
  let idx = 0;
  let value = bytes;
  while (value >= 1024 && idx < units.length - 1) {
    value /= 1024;
    idx++;
  }
  return `${value >= 10 || idx === 0 ? value.toFixed(0) : value.toFixed(1)} ${units[idx]}`;
}

export function generateUuidV4(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  const bytes = new Uint8Array(16);
  crypto.getRandomValues(bytes);
  bytes[6] = (bytes[6] & 0x0f) | 0x40;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

export function urlBase64ToUint8Array(base64String: string): Uint8Array<ArrayBuffer> {
  const padding = '='.repeat((4 - (base64String.length % 4)) % 4);
  const base64 = (base64String + padding).replace(/-/g, '+').replace(/_/g, '/');
  const rawData = atob(base64);
  const buffer = new ArrayBuffer(rawData.length);
  const outputArray = new Uint8Array(buffer);
  for (let i = 0; i < rawData.length; i++) {
    outputArray[i] = rawData.charCodeAt(i);
  }
  return outputArray;
}
