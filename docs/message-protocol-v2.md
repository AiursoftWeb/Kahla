# Kahla Message Protocol v2

Every message stored in ArrayDb (`MessageInDatabaseEntity.Content`) carries a structured UTF-8 JSON envelope while `MessageInDatabaseEntity.PreviewBytes` holds a `Rune`-safe, `<= 100`-byte UTF-8 plain-text summary for O(1) thread list rendering and push notifications.

Plain-text legacy or bot messages that do not parse as JSON MAY be treated by clients as a single `{ "type": "text", "content": "<raw>" }` segment.

## Envelope Schema

```json
{
    "version": 2,
    "preview": "Preview text shown in thread list and notifications",
    "replyTo": {
        "offset": 42,
        "senderId": "user-id",
        "preview": "Snippet of the quoted message"
    },
    "segments": [
        {
            "type": "text",
            "content": "This is a text segment."
        },
        {
            "type": "image",
            "content": {
                "file": "chat/12/2026/12/25/photo.jpg",
                "alt": "Image alt text (optional)",
                "fileName": "photo.jpg",
                "size": 245120,
                "width": 1280,
                "height": 720
            }
        },
        {
            "type": "voice",
            "content": {
                "file": "chat/12/2026/12/25/voice.ogg",
                "alt": "Voice message (optional)",
                "fileName": "voice.ogg",
                "size": 38400,
                "duration": 14.5
            }
        },
        {
            "type": "video",
            "content": {
                "file": "chat/12/2026/12/25/clip.mp4",
                "alt": "Video caption (optional)",
                "fileName": "clip.mp4",
                "size": 4194304,
                "duration": 22.0,
                "width": 1920,
                "height": 1080
            }
        },
        {
            "type": "file",
            "content": {
                "file": "chat/12/2026/12/25/report.pdf",
                "alt": "Quarterly report (optional)",
                "fileName": "report.pdf",
                "size": 1048576
            }
        },
        {
            "type": "contact-card",
            "content": {
                "userid": "user-id",
                "name": "Display Name",
                "userName": "username (optional)",
                "avatar": "avatar/default-avatar.jpg"
            }
        },
        {
            "type": "thread-invitation",
            "content": {
                "token": "signed-soft-invite-token",
                "id": 12,
                "name": "Thread Name",
                "avatar": "thread-icons/12/icon.png",
                "memberCount": 12,
                "inviterName": "Alice",
                "expiresAt": "2027-01-02T08:30:00Z"
            }
        }
    ]
}
```

## Field Rules

### Top-Level Fields
- `version` *(optional integer, default `2`)*: protocol version.
- `preview` *(string)*: human-readable one-line summary. Clients should also pass it in `PushMessageCommitInput.Preview` (server falls back to `Content` and truncates cleanly on Unicode `Rune` boundaries to `<= 100` UTF-8 bytes).
- `replyTo` *(optional object)*: quotes an earlier message in the same thread by its immutable ArrayDb `offset` (`offset`, `senderId`, `preview`), enabling O(1) jump-to-message.
- `segments` *(array)*: ordered list of content blocks rendered inside a single message bubble.

### Media Path Security Rule (`image`, `voice`, `video`, `file`)
- The `file` field **MUST** store only the **Vault logical path** returned by `/upload-private/...` (format: `chat/{threadId}/{yyyy}/{MM}/{dd}/{fileName}`).
- **NEVER** persist signed `/download-private/...?token=...` URLs or external arbitrary URLs inside `file`.
- To render or download media, the client calls `POST /api/storage/threads/{threadId}/sign-download` in batches to exchange logical paths for 60-minute signed URLs. Image previews may append `&w=512` (or `&w=256&square=true`) to the signed URL.
- Optional media metadata (`fileName`, `size`, `duration`, `width`, `height`, `alt`) allows instant layout sizing and download card rendering without extra network requests.

### Forward Compatibility & Graceful Degradation
- Clients **MUST NOT** crash or hide an entire message when encountering an unknown `segment.type`.
- Unknown segments must degrade gracefully (render a neutral fallback label or fall back to the top-level `preview` text).
