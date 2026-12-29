export function mapDeviceName(ua: string): string {
  const source = ua || '';
  let os = 'Unknown OS';
  if (/Windows NT/i.test(source)) {
    os = 'Windows';
  } else if (/Android/i.test(source)) {
    os = 'Android';
  } else if (/iPhone|iPad|iPod/i.test(source)) {
    os = 'iOS';
  } else if (/Mac OS X|Macintosh/i.test(source)) {
    os = 'macOS';
  } else if (/CrOS/i.test(source)) {
    os = 'ChromeOS';
  } else if (/Linux/i.test(source)) {
    os = 'Linux';
  }

  let browser = 'Browser';
  if (/Edg\//i.test(source)) {
    browser = 'Edge';
  } else if (/OPR\/|Opera/i.test(source)) {
    browser = 'Opera';
  } else if (/Firefox\//i.test(source)) {
    browser = 'Firefox';
  } else if (/Chrome\//i.test(source) && !/Chromium/i.test(source)) {
    browser = 'Chrome';
  } else if (/Chromium/i.test(source)) {
    browser = 'Chromium';
  } else if (/Safari\//i.test(source)) {
    browser = 'Safari';
  }

  return `${os} · ${browser}`;
}

const SINGLE_EMOJI_RE = /^(?:\p{Extended_Pictographic}(?:\uFE0F|\u200D\p{Extended_Pictographic}|\p{Emoji_Modifier})*[\s]*){1,3}$/u;
// Classic Kahla (2019 checkEmoji) giant bubbleless expressive text:
// 1-2 non-whitespace characters containing iconic symbols, currency (£/¥/€/$/¢/₹/₽/₩),
// punctuation/temperature/arrows (…/。/—/★/♥/℃), or Chinese IME single-keystroke pairs (啥……, 啊——).
// Explicitly excludes invisible spaces (U+2000-U+200F, U+3000) and Japanese Kana (U+3040+).
const CLASSIC_KAHLA_SYMBOL_RE = /[\$\u00a2\u00a3\u00a5\u00a9\u00ae\u2010-\u2bff\u3001-\u303f]/;
const CHINESE_IME_PAIR_EXPRESSIVE_RE = /^(?:[^\s@](?:\u2026{2}|\u2014{2})|(?:\u2026{2}|\u2014{2})[^\s@])$/u;

export function isSingleEmoji(text: string): boolean {
  const trimmed = (text ?? '').trim();
  if (!trimmed || trimmed.length > 24) {
    return false;
  }

  // 1. Pure emoji sequence (1-3 emojis, including ZWJ / skin-tone modifiers)
  if (!/[\p{L}\p{N}]/u.test(trimmed)) {
    try {
      if (SINGLE_EMOJI_RE.test(trimmed)) {
        return true;
      }
    } catch {
      // Fall through to classic symbol check.
    }
  }

  // 2. Classic Kahla expressive short-text easter egg ("……", "啥…", "啥……", "草。", "£5", "€5", "5℃", etc.)
  if (/\s/.test(trimmed) || trimmed.includes('@')) {
    return false;
  }
  const codePointCount = Array.from(trimmed).length;
  if (codePointCount <= 2 && CLASSIC_KAHLA_SYMBOL_RE.test(trimmed)) {
    return true;
  }
  return CHINESE_IME_PAIR_EXPRESSIVE_RE.test(trimmed);
}

function traverseEntry(entry: FileSystemEntry): Promise<File[]> {
  if (entry.isFile) {
    return new Promise((resolve) => {
      (entry as FileSystemFileEntry).file(
        (file) => resolve([file]),
        () => resolve([])
      );
    });
  }
  if (entry.isDirectory) {
    return new Promise((resolve) => {
      const reader = (entry as FileSystemDirectoryEntry).createReader();
      reader.readEntries(
        async (entries) => {
          const nested = await Promise.all(entries.map((child) => traverseEntry(child)));
          resolve(nested.flat());
        },
        () => resolve([])
      );
    });
  }
  return Promise.resolve([]);
}

export async function extractDroppedFiles(items: DataTransferItemList | null | undefined): Promise<File[]> {
  if (!items || items.length === 0) {
    return [];
  }

  const tasks: Promise<File[]>[] = [];
  for (const item of Array.from(items)) {
    if (item.kind !== 'file') {
      continue;
    }
    const entry = typeof item.webkitGetAsEntry === 'function' ? item.webkitGetAsEntry() : null;
    if (entry) {
      tasks.push(traverseEntry(entry));
    } else {
      const file = item.getAsFile();
      if (file) {
        tasks.push(Promise.resolve([file]));
      }
    }
  }

  const results = await Promise.all(tasks);
  return results.flat();
}

export interface MediaDimensions {
  width?: number;
  height?: number;
  duration?: number;
}

export interface MediaDisplayBox {
  width: number;
  height: number;
  aspectRatio: string;
  hasExplicitSize: boolean;
}

export function computeMediaDisplayBox(
  naturalWidth?: number,
  naturalHeight?: number,
  maxWidth = 440,
  maxHeight = 320,
  fallbackWidth = 260,
  fallbackHeight = 195
): MediaDisplayBox {
  const w = typeof naturalWidth === 'number' && Number.isFinite(naturalWidth) ? Math.round(naturalWidth) : 0;
  const h = typeof naturalHeight === 'number' && Number.isFinite(naturalHeight) ? Math.round(naturalHeight) : 0;
  if (w <= 0 || h <= 0) {
    return {
      width: fallbackWidth,
      height: fallbackHeight,
      aspectRatio: `${fallbackWidth} / ${fallbackHeight}`,
      hasExplicitSize: false
    };
  }

  const rawRatio = w / h;
  const clampedRatio = Math.min(3, Math.max(0.4, rawRatio));

  let displayW = Math.min(w, maxWidth);
  let displayH = displayW / clampedRatio;
  if (displayH > maxHeight) {
    displayH = maxHeight;
    displayW = displayH * clampedRatio;
  }

  const finalW = Math.max(16, Math.round(displayW));
  const finalH = Math.max(16, Math.round(displayH));
  return {
    width: finalW,
    height: finalH,
    aspectRatio: `${finalW} / ${finalH}`,
    hasExplicitSize: true
  };
}

export async function probeImageDimensions(file: File): Promise<MediaDimensions> {
  if (typeof window === 'undefined') {
    return {};
  }

  // Prefer createImageBitmap because modern browsers automatically apply EXIF orientation
  if (typeof createImageBitmap === 'function') {
    try {
      const bitmap = await createImageBitmap(file);
      try {
        if (bitmap.width > 0 && bitmap.height > 0) {
          return { width: Math.round(bitmap.width), height: Math.round(bitmap.height) };
        }
      } finally {
        bitmap.close();
      }
    } catch {
      // Fall back to HTMLImageElement for SVG or unsupported bitmap formats.
    }
  }

  if (typeof Image === 'undefined' || typeof URL === 'undefined' || typeof URL.createObjectURL !== 'function') {
    return {};
  }

  return await new Promise<MediaDimensions>((resolve) => {
    const objectUrl = URL.createObjectURL(file);
    const img = new Image();
    let settled = false;

    const finish = (dims: MediaDimensions): void => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      URL.revokeObjectURL(objectUrl);
      resolve(dims);
    };

    const timer = setTimeout(() => finish({}), 3000);
    img.onload = () => {
      const w = img.naturalWidth;
      const h = img.naturalHeight;
      finish(w > 0 && h > 0 ? { width: Math.round(w), height: Math.round(h) } : {});
    };
    img.onerror = () => finish({});
    img.src = objectUrl;
  });
}

export async function probeVideoMetadata(file: File): Promise<MediaDimensions> {
  if (typeof document === 'undefined' || typeof URL === 'undefined' || typeof URL.createObjectURL !== 'function') {
    return {};
  }

  return await new Promise<MediaDimensions>((resolve) => {
    const objectUrl = URL.createObjectURL(file);
    const video = document.createElement('video');
    video.preload = 'metadata';
    video.muted = true;
    video.playsInline = true;
    let settled = false;

    const finish = (dims: MediaDimensions): void => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      video.removeAttribute('src');
      video.load();
      URL.revokeObjectURL(objectUrl);
      resolve(dims);
    };

    const timer = setTimeout(() => finish({}), 4000);
    video.onloadedmetadata = () => {
      const w = video.videoWidth;
      const h = video.videoHeight;
      const duration = Number.isFinite(video.duration) && video.duration > 0
        ? Math.round(video.duration * 10) / 10
        : undefined;
      finish({
        ...(w > 0 && h > 0 ? { width: Math.round(w), height: Math.round(h) } : {}),
        ...(duration !== undefined ? { duration } : {})
      });
    };
    video.onerror = () => finish({});
    video.src = objectUrl;
  });
}

export interface EmojiGroup {
  id: string;
  label: string;
  emojis: string[];
}

export const COMMON_EMOJI_GROUPS: readonly EmojiGroup[] = [
  {
    id: 'smileys',
    label: 'Smileys',
    emojis: [
      '😀', '😁', '😂', '🤣', '😊', '😍', '🥰', '😘', '😎', '🤔',
      '😮', '😴', '😅', '😇', '🙃', '😉', '😌', '🥳', '🤯', '🥺',
      '😭', '😤', '😡', '😱', '🤗', '🤭', '🫡', '🫠', '😬', '🤝'
    ]
  },
  {
    id: 'gestures',
    label: 'Gestures',
    emojis: [
      '👍', '👎', '👏', '🙌', '🙏', '👋', '✌️', '🤞', '🤟', '👌',
      '💪', '🫶', '☝️', '👉', '👈', '✋', '🤚', '🤜', '🤛', '🎉',
      '🎊', '🔥', '✨', '⭐', '💯', '✅', '❌', '⚡', '🚀', '👀'
    ]
  },
  {
    id: 'hearts',
    label: 'Hearts',
    emojis: [
      '❤️', '🧡', '💛', '💚', '💙', '💜', '🩷', '🤍', '🖤', '💔',
      '💖', '💘', '💝', '💞', '💕', '🌸', '🌹', '🌻', '🍀', '🌈',
      '☀️', '🌙', '⭐', '☁️', '❄️', '🌊', '☕', '🍵', '🍕', '🎂'
    ]
  },
  {
    id: 'work',
    label: 'Work',
    emojis: [
      '💻', '🖥️', '📱', '⌨️', '🛠️', '⚙️', '📦', '📁', '📄', '📝',
      '📌', '📎', '🔍', '🔒', '🔑', '💡', '📊', '📈', '🧠', '🧪',
      '🐛', '🚢', '📡', '⏱️', '📅', '💬', '📣', '🎵', '📷', '🎬'
    ]
  }
];
