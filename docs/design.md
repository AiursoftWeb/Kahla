# Kahla Architecture Design

Aiursoft Kahla is a self-hostable, offline-first instant messaging platform built on top of `Aiursoft.Template` (.NET 10), showcasing the full Aiursoft library ecosystem (`DbTools`, `ArrayDb`, `AiurProtocol`, `AiurObserver`, `Canon`, `UiStack`, `Scanner`, `Dotlang`).

## 1. Single-Domain, Dual-Experience Topology

Kahla runs as a single ASP.NET Core web application and container image served under one domain:

| Route | Experience | Purpose |
| :--- | :--- | :--- |
| `/` | Consumer Entry | Unauthenticated users see the Kahla login page (or trigger an OIDC challenge directly when `AppSettings:AuthProvider=OIDC`); authenticated users redirect `302` to `/app`. |
| `/app#...` | Consumer IM SPA | Hash-routed Angular consumer messaging client served through `Views/App/Index.cshtml` with company-standard `#loc-data` + `IViewLocalizer` localization across 29 languages via `/Culture/Set`, a `/app/`-scoped Service Worker, and local IndexedDB offline store. Users holding any administrative permission (`AppPermissions`) see an **Admin** button in About linking to `/Dashboard`. |
| `/Dashboard`, `/Users`, `/Roles`, `/GlobalSettings`, `/Jobs`, `/System`, `/Manage`, `/Account` | Owner ERP | Standard `Aiursoft.Template` UiStack administration console for server owners, with a sidebar shortcut back to `/app`. |
| `/api/*` | JSON & WebSocket API | `AiurProtocol` REST endpoints + single user-level multiplexed WebSocket (`/api/ws`). Unauthenticated API calls return HTTP `401`/`403` rather than HTML redirects. |
| `/upload`, `/upload-private`, `/download`, `/download-private` | File Gateway | Template's generic, business-agnostic `FilesController` enforcing signed grants, EXIF stripping, thumbnails, and verified inline media playback. |

## 2. Users & Privacy Preferences

Each account extends ASP.NET Core Identity (`User`) with minimal chat preferences:

- `DisplayName`, `Bio`, `AvatarRelativePath`, `ThemeId`
- `AllowHardInvitation` (default `true`): controls whether non-contacts can initiate a new 1v1 direct message thread with this user without prior consent.
- `AllowSearchByName` (default `true`): controls visibility in global user search (`/api/search`).
- `EnableEmailNotification` (default `true`)
- `EnableEnterToSendMessage` (default `true`)
- `EnableHideMyOnlineStatus` (default `false`)

## 3. Threads: 1v1 DM Deduplication & Group Governance

Kahla models conversations as `ChatThread` records linked to users via `UserThreadRelation` (`Member` / `Admin`, `Muted`, `Pinned`, `Banned`, `ReadMessageIndex`):

### 1v1 Direct Messages (Hard Invite)

- Initiated via `POST /api/threads/direct/{targetUserId}`.
- Enforces 1v1 uniqueness with a canonical sorted `DirectMessageKey` (`min(a,b):max(a,b)`).
- Blocked if either user has blocked the other (`BlockRecord`), or if the target disabled `AllowHardInvitation` and does not have the caller in `ContactRecord`.

### Group Threads & Five Boolean Switches

Created via `POST /api/threads/group` with five administrator-controlled toggles:

- `AllowDirectJoinWithoutInvitation`: lets non-members join directly via `POST /api/threads/{id}/join`.
- `AllowSearchByName`: includes the group in `/api/search`.
- `AllowMemberSoftInvitation`: allows non-banned regular members (in addition to owners/admins) to issue soft-invite tokens.
- `AllowMembersSendMessages`: disabling turns the group into an admin-only broadcast channel.
- `AllowMembersEnlistAllMembers`: disabling restricts regular members to seeing only themselves and the owner.

### Group Default 9-Grid Collage Avatar

When a group thread uses the default icon (`IconFilePath == KahlaConsts.DefaultAvatarPath`), the API exposes `HasCustomIcon = false` and up to 9 thumbnail URLs (`?w=64&square=true`) via `MemberAvatarUrls` on `ThreadSummaryView` and `ThreadDetailResponse`:

- **1 member (solo group)**: returns the owner's avatar.
- **2 members**: returns the other member's avatar for each viewer.
- **3–9+ members**: returns up to 9 member avatars ordered deterministically (owner first, then join time, then user ID), rendered by the frontend `<kahla-thread-avatar>` as a centered 2×2 (3–4 members) or 3×3 (5–9 members) rounded-square collage.
- **Privacy rule**: if `AllowMembersEnlistAllMembers` is `false` and the caller is neither the owner nor an admin, or if the caller has not joined the thread (`ThreadPublicView`, `SoftInvitePreviewResponse`), member avatars are withheld and the default icon is shown instead. Uploading a custom group icon sets `HasCustomIcon = true` and hides the collage until reset to default.

### Stateless Soft Invite (Anti-Spam Group Invitations)

Users can **never** be forcibly dragged into a group thread without consent:

1. An authorized member calls `POST /api/threads/{threadId}/soft-invite` with `InvitedUserId`.
2. `SoftInviteTokenService` signs a stateless, user-bound, 5-day time-limited token via ASP.NET Core `ITimeLimitedDataProtector` (`KahlaSoftInvite/v1`) — **zero database tables required**.
3. Even if the recipient disabled `AllowHardInvitation`, soft-invite tokens can still be issued because nothing touches their thread list until they accept.
4. The inviter sends the token inside a `thread-invitation` message segment (see [message-protocol-v2.md](./message-protocol-v2.md)), or shares a clickable `/app/invite?token=...` link (which preserves `ReturnUrl` across login and redirects authenticated visitors to `/app#/invite?token=...`; blank tokens redirect to `/app#/discover`).
5. The recipient previews (`POST /api/threads/soft-invite/inspect`) and explicitly accepts (`POST /api/threads/soft-invite/complete`). On redemption, the server re-verifies token integrity, expiration, target user match, block list, and live inviter permission — so kicking/banning an inviter or toggling `AllowMemberSoftInvitation` off immediately invalidates previously issued member tokens.

## 4. Relational vs. Message Storage Split

- **Relational DB (`TemplateDbContext`, Sqlite / MySQL)**: accounts, roles, permissions, contacts, blocks, thread metadata, memberships, devices, reports, global settings (including auto-generated P-256 VAPID keys).
- **Message Store (`Aiursoft.ArrayDb.Partitions`)**:
  - One append-only partition per `ThreadId` (`MessagesDbFiles/kahla_{threadId}_{structure,string}.dat`).
  - Fixed 216-byte structure rows give O(1) count, O(1) tail/range slicing, and monotonic 0-based `offset` indices.
  - Lazy partition discovery (zero empty files created on reads), 64 KB initial/page size, 4-page cache, bounded 256-partition LRU, per-thread `SemaphoreSlim` append serialization (never held across network I/O), immediate partition deletion on dissolve, and `MessageStorageShutdownHostedService` (`SyncAsync` + `DisposeAsync`) on graceful shutdown.

## 5. Realtime Delivery (`Aiursoft.AiurObserver`)

- Each browser tab opens **one** authenticated user-level multiplexed WebSocket (`GET /api/ws`, accepted via `HttpContext.AcceptWebSocketClient()`).
- `KahlaRealtimeHub` maintains `AsyncObservable<string>` per active thread and `AsyncObservable<UserChannelEvent>` per online user.
- Every WebSocket session drains a bounded `Channel<string>` on a dedicated loop so slow or broken sockets never block or fail group broadcasts.
- Switching chats sends a single `subscribe` frame (`{ type: "subscribe", threadId, start, take }`) that switches the active thread subscription in O(1) and returns missing offsets in 1 RTT.
- Leaving, being kicked from, or dissolving a thread immediately detaches active thread subscriptions.
- Ephemeral `presence` (`userId`, `isOnline`) frames broadcast visible online transitions to direct-message peers while strictly enforcing `EnableHideMyOnlineStatus` (toggling stealth while connected immediately pushes `isOnline: false`/`true` without disconnecting the socket or disabling Web Push suppression).
- Ephemeral `typing` (`threadId`, `userId`, `displayName`) frames relay strictly to the caller's currently subscribed thread with zero database queries and a per-session 2-second throttle.
- In-chat message search queries the browser's local IndexedDB `[threadId, offset]` cache offline (newest-first, matching text segments, file metadata, preview, and sender name) and lazily loads missing offset ranges on click.

## 6. Media & Attachments (`FileStorage`)

Kahla reuses Template's built-in `StorageService` and `FilesController` (kept strictly business-agnostic):

- **Public Workspace (`Workspace`)**:
  - User avatars: `avatar/{userId}/...`
  - Group icons: `thread-icons/{threadId}/...`
  - Served via `/download/{logicalPath}?w=128&square=true` with automatic EXIF stripping and power-of-2 cached thumbnails.
- **Private Vault (`Vault`)**:
  - Chat attachments: `chat/{threadId}/{yyyy}/{MM}/{dd}/{fileName}`
  - Authorized members request a 60-minute upload grant via `POST /api/storage/threads/{threadId}/upload-token` and upload directly to `/upload-private/...`.
  - Forwarding attachments across threads uses `POST /api/storage/threads/{threadId}/copy-from` (re-verifying source and target membership, mute, broadcast, DM-block, path prefix, and `MaxChatAttachmentSizeMb`) so target threads keep independent Vault copies even if the source group is later dissolved.
  - Message payloads store **only the logical path** — never signed URLs or tokens.
  - When rendering media, members batch-request 60-minute signed download URLs via `POST /api/storage/threads/{threadId}/sign-download` (strictly enforcing `chat/{threadId}/` prefix isolation) and fetch `/download-private/...?token=...` (supporting `?w=512` thumbnails and magic-byte-verified inline audio/video with HTTP 206 Range seeking).
- **Web Push & PWA Sharing**:
  - `manifest.webmanifest` declares `share_target` targeting `GET /app/share-target` (redirecting authenticated shares into `/app#/share?...`).
  - `WebPushSenderService` implements pure .NET 10 RFC 8291 (`aes128gcm`) payload encryption and RFC 8292 (ES256 VAPID) signing with strict HTTPS/non-private-IP SSRF validation, dispatching offline non-muted notifications and pruning `404`/`410` subscriptions (`POST /api/devices/test-push`).
- **Cleanup & Retention**:
  - Messages in ArrayDb are **never** expired by age; only chat files/media expire.
  - `ChatAttachmentRetentionDays` (default `120` days; `0` keeps attachments forever; configurable in `/GlobalSettings` or via `GlobalSettings__ChatAttachmentRetentionDays`) removes expired `Vault/chat/{threadId}/{yyyy}/{MM}/{dd}` directories and their `Compressed`/`ClearExif` derived caches.
  - `POST /api/storage/threads/{threadId}/sign-download` returns `expired: true` (empty `url`) when a Vault attachment no longer exists on disk so clients render a graceful expired placeholder without HTTP 404 noise.
  - User avatars (`Workspace/avatar`) and group icons (`Workspace/thread-icons`) never expire by age and are only removed (along with their `Compressed`/`ClearExif` caches) when replaced or orphaned.
  - Dissolving a thread immediately removes its ArrayDb partition, Vault `chat/{threadId}` folder, Workspace `thread-icons/{threadId}` folder, and matching `Compressed`/`ClearExif` caches.
  - Scheduled `OrphanAvatarCleanupJob` and `OrphanChatStorageCleanupJob` periodically reclaim expired chat attachments, unreferenced avatars, replaced thread icons, stale derived image caches, and orphaned chat folders/partitions with a 7-hour upload grace period.

## 7. Anti-Abuse

Kahla relies on `[LimitPerMin]` rate limiting, user-level `BlockRecord` + `AllowHardInvitation`, stateless Soft Invites, and `/api/reports` moderated by server owners in the ERP console.
