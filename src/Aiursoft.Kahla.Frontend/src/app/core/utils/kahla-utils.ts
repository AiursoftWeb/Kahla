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
// Classic Kahla easter egg (2019 checkEmoji): short expressive messages (<= 2 code points) containing
// general punctuation / symbols / CJK punctuation (e.g. "……", "啥…", "草。", "——", "★") render giant & bubbleless.
const CLASSIC_KAHLA_SYMBOL_RE = /[\u00a9\u00ae\u2010-\u2bff\u3001-\u303f]/;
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

  // 2. Classic Kahla expressive short-text easter egg ("……", "啥…", "啥……", "草。", "啊——", etc.)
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
