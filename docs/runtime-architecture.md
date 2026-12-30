# Kahla Runtime Architecture

Companion to [design.md](design.md) and [message-protocol-v2.md](message-protocol-v2.md). This document captures the production runtime data flow, storage split, and cache-invalidation invariants that keep Kahla's hot path at **0 relational SQL queries** and **O(1) per-message cost** regardless of history depth.

## 1. Storage Split: Relational DB vs. ArrayDb

| Concern | Store | Invariant / Why |
|---|---|---|
| Users, Contacts, Blocks, Reports, Push Devices, `ChatThread` metadata, `UserThreadRelation` | Relational DB (`MySql` in production, `Sqlite` WAL for single-node/Docker default, `InMemory` for fast UTs) | Needs ACID transactions, unique keys (`DirectMessageKey`, `(UserId, ThreadId)`), and indexed relation lookups (`(ThreadId, JoinTime)`). |
| Append-only chat messages (one partition per `ThreadId`) | **ArrayDb** (`MessageStorageService`) | Message history grows unboundedly; append & tail/range reads stay O(1) without bloating relational tables or locking unrelated threads. |
| Public avatars / group icons & private chat attachments | Local filesystem Workspace / Vault (`StorageService`) | Signed URLs, per-thread vault isolation (`chat/{threadId}/...`), and Skia thumbnail caching. |

## 2. Message Write & Broadcast Hot Path (0 Relational SQL)

```mermaid
flowchart LR
    Client["Client (WebSocket / HTTP)"] --> MsgSvc["ChatMessageService"]
    MsgSvc --> MemCache["ThreadMemberCacheService\n(AccessSnapshot, 0 SQL)"]
    MsgSvc --> UserCache["UserDisplayCacheService\n(DisplayName + Avatar, 0 SQL)"]
    MsgSvc --> ArrayDb["MessageStorageService\n(ArrayDb Append, per-thread lock)"]
    MsgSvc --> HeadBuf["ThreadHeadWriteBehindService\n(Coalesced LastMessage flush)"]
    MsgSvc --> Hub["KahlaRealtimeHub\n(Lock-free COW broadcast, single UTF-8)"]
    MsgSvc -. async .-> WebPush["WebPushSenderService\n(VAPID JWT cache, 5s timeout)"]
```

- **Permission & block checks**: `ChatMessageService` and `StorageApiController` (upload, sign-download, copy-from, icon-upload) validate membership, mute/ban, admin rights, and DM block state from `ThreadMemberCacheService` (`60s` TTL + event-driven invalidation).
- **Read marks**: `PUT /api/threads/{id}/me` without `muted`/`pinned` updates `ReadIndexWriteBehindService` in memory and flushes coalesced batches asynchronously.
- **Thread list (`GET /api/threads`)**: Resolves last-message metadata from `ThreadHeadWriteBehindService` + `ChatThread` denormalized head columns without opening cold ArrayDb partitions; resolves member counts & 9-grid group collage avatars from `ThreadMemberCacheService` + `UserDisplayCacheService` (warm) or `ThreadReadService.LoadGroupCollageMembersAsync` (cold, SQLite/MySQL/InMemory safe without SQL `APPLY`).

## 3. Cache & Lifecycle Invalidation Contract

```mermaid
flowchart TD
    Mut["Mutation Event"] --> Inv["Required Runtime Invalidation"]
    Mut1["Join / Role / TransferOwner / ThreadSettings / Muted"] --> C1["memberCache.Invalidate(threadId)"]
    Mut2["Block / Unblock"] --> C2["memberCache.InvalidateDirectMessageBetween(u1, u2)"]
    Mut3["User Profile / Avatar Change"] --> C3["userDisplayCache.Invalidate(userId)"]
    Mut4["Member Leave (non-last) / Kick"] --> C4["ThreadLifecycleService.OnMemberRemoved(userId, threadId)\n(memberCache + readIndexBuffer + realtimeHub.Detach)"]
    Mut5["Dissolve / Last Member Leave"] --> C5["ThreadLifecycleService.OnThreadDissolvedAsync(threadId)\n(memberCache + readIndexBuffer + threadHeadBuffer +\nrealtimeHub.RemoveChannel + ArrayDb + Vault cleanup)"]
```

## 4. Layer Boundaries

- **`Aiursoft.Kahla.Entities`**: Pure EF Core relational models & indexes only.
- **`Aiursoft.Kahla.SDK`**: Shared input (`AddressModels`) and output (`ViewModels`) DTOs; entities are never serialized directly over HTTP.
- **`KahlaApiMapper`**: Strictly pure in-memory DTO projection (zero database I/O).
- **`ThreadReadService` / `ThreadLifecycleService`**: Shared SQL-provider-safe read queries and centralized post-commit cache/storage cleanup.
- **`Controllers/Api/*`**: Thin HTTP coordinators split by domain (`ThreadsApiController`, `ThreadMembersApiController`, `ThreadInvitesApiController`, `MessagesApiController`, `StorageApiController`, `UsersApiController`, `ContactsApiController`, `BlocksApiController`, `SearchApiController`, `DevicesApiController`, `ReportsApiController`, `WebSocketApiController`).
