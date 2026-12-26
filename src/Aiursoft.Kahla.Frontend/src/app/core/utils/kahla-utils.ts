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

export function isSingleEmoji(text: string): boolean {
  const trimmed = (text ?? '').trim();
  if (!trimmed || trimmed.length > 24) {
    return false;
  }
  if (/[\p{L}\p{N}]/u.test(trimmed)) {
    return false;
  }
  try {
    return SINGLE_EMOJI_RE.test(trimmed);
  } catch {
    return false;
  }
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
