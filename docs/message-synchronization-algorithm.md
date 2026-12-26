# Kahla Message Synchronization Algorithm

Kahla uses a **Double Pointer** optimistic synchronization model paired with server-side monotonic ArrayDb offsets and client-side IndexedDB persistence. Users can browse threads, switch chats, and send messages smoothly even when moving through tunnels or unstable mobile networks.

## Core Data Model

### Server Side (`Aiursoft.ArrayDb.Partitions`)
- Every thread is an append-only array of messages indexed by a monotonic 0-based integer **`offset`** (`0, 1, 2, ...`).
- Every message carries a client-generated (or server-generated) unique GUID **`id`** (`commitId`).

### Client Side (`IndexedDB`)
- **Confirmed message store (`messages`)**: keyed by composite primary key **`[threadId, offset]`**, mirroring ArrayDb's exact array layout for O(log N) range queries and single-transaction batch writes.
- **Persistent outbox (`outbox`)**: stores locally created, unconfirmed commits (`id`, `threadId`, `payload`, `createdAt`, `status`) so pending messages survive page reloads, offline tunnels, and process restarts.

## The Two Pointers (Per Thread)

Each thread's synchronization state tracks two logical boundaries:

1. **`LastPulled`** (`pulledOffset`): the highest server-confirmed `offset` stored locally in IndexedDB.
2. **`LastPushed`**: marks how far through the local `outbox` the client has already attempted to transmit over `/api/ws` (or `POST /api/messages/{threadId}`).

## Workflows

### 1. Sending a Message (Optimistic Local Commit)
1. Client generates a UUID v4 **`id`** and persists the commit to IndexedDB `outbox` with status **`pending`** (never pre-marked as in-flight).
2. The UI immediately renders the pending message at the bottom of the active thread (zero network wait).
3. Items are only eligible for push after their initial IndexedDB write finishes, eliminating any delete-before-put resurrection race.

### 2. Pushing to Server (Strict `LastPushed` Frontier & Chunking)
1. Only **`pending`** commits (strictly after `LastPushed`) are transmitted over `/api/ws` (frame `type: "push"`) in bounded chunks (`<= 50` commits and `<= 48 KB` estimated payload per frame).
2. Immediately upon synchronous `ws.send(...)`, transmitted items advance to in-memory status **`sending`** (moving `LastPushed` forward without writing `'sending'` to IndexedDB). Rapid back-to-back sends never re-push already in-flight commits.
3. On WebSocket disconnect or page reload, any remaining in-flight **`sending`** items reset to **`pending`** (pulling `LastPushed` back to the last confirmed boundary). For the active thread, flushing waits until the `subscribe` catch-up frame finishes reconciling any half-open commits that already reached the server.

### 2b. Server-Side O(1) Bounded Idempotency
- Per thread, `MessageStorageService` maintains an in-memory bounded FIFO ring of the most recent **`128`** `(MessageId, SenderId) -> offset` entries (capped at `2048` active threads), warmed lazily on cold start from at most the last `128` records in ArrayDb.
- Retries matching an existing `(MessageId, SenderId)` (including intra-batch duplicates and retries after a container restart) return the original authoritative `offset` without appending duplicate records, re-broadcasting to viewers, or re-triggering Web Push.
- Pure duplicate retries and mixed batches still reconcile the sender socket directly with the existing `offset`.

### 3. Pulling from Server (Sync Down & Reordering)
When confirmed commits arrive from the server (live `messages` frame or `subscribed` catch-up slice):

- **Case A — Confirmation of Local Commit**:
  - The incoming commit's `id` matches a pending commit in `outbox`.
  - Write the confirmed commit into `messages` at `[threadId, offset]`, remove the matching entry from `outbox`, and advance `pulledOffset` to `offset + 1`.
- **Case B — Message from Another Participant (or Another Tab)**:
  - The incoming commit's `id` does not match the head of `outbox`.
  - Write the commit into `messages` at `[threadId, offset]` and advance `pulledOffset`.
  - Because `outbox` items always render *after* all confirmed `[threadId, offset]` items, remote messages that reached the server first automatically slot in **before** local unconfirmed messages — guaranteeing identical global ordering across all clients.

### 4. Multiplexed Thread Switching & Tunnel Reconnect (1 RTT)
- All tabs use a single user-level WebSocket (`/api/ws`).
- Opening or switching to a thread sends `{ "type": "subscribe", "threadId": 42, "start": pulledOffset, "take": 100 }` (or omits `start` when local cache is empty to fetch the latest tail).
- In **1 RTT**, the server switches the `AiurObserver` thread subscription in O(1) and returns only the missing `[pulledOffset .. totalCount - 1]` range.
- Because `[threadId, offset]` writes are idempotent, any overlap between a live broadcast and a catch-up slice deduplicates automatically with zero duplicates or gaps.
