# Sync protocol

How a client and the server talk over the sync WebSocket. The code is the source: `server/src/Inkpact.Api/Sync/Frame.cs` and `web/src/sync/protocol.ts` hold the same format, and a change to one is a change to both and to this page. The design behind it is in `docs/architecture.md`, "Data model and sync design".

## The connection

- One WebSocket per client session, at `/api/sync`. Every message names its page, so one socket carries every page the tab has open. The web client opens it as the app starts, also when no page is open, because it also says when a page tree changed.
- The request must be signed in (the session cookie) and must come from the app's own pages: the `Origin` header has to equal the scheme and `Host` the server sees. A request without an `Origin` is refused (`403 origin_invalid`).
- The client names its account in a WebSocket subprotocol, `inkpact.user.<user id>`. When that is not the account of the cookie (another tab signed in as someone else), the upgrade is refused with `409 session_changed`.
- Messages are binary. Numbers, strings and byte arrays use the lib0 encoding that Yjs uses: `varuint`, `varstring` (a `varuint` length and UTF-8 bytes) and `varUint8Array` (a `varuint` length and the bytes).

## Messages

A message is `[varuint type][varstring pageId][payload]`. The page id is a UUID in its canonical lower-case form with dashes; any other spelling is a protocol error, so one page never has two names. Ping and Pong are the type byte alone.

| Type | Name | Sent by | Payload |
| --- | --- | --- | --- |
| 0 | Subscribe | client | `varUint8Array`: the client's Yjs state vector, which may be empty |
| 1 | Unsubscribe | client | none |
| 2 | Update | both | `varUint8Array`: one Yjs update. The server stores it and relays it without decoding it |
| 3 | Sync | server | `varUint8Array` state vector, `varuint` count, then that many `varUint8Array` updates. The answer to Subscribe |
| 4 | Awareness | both | `varUint8Array`: a y-protocols awareness update (`varuint` count, then per entry `varuint` client id, `varuint` clock, `varstring` JSON state; the state `null` removes the entry). The server takes the caret from it, adds who it is, relays it and never stores it (see "Who is on a page") |
| 5 | Ping | client | none, and no page id: the one byte |
| 6 | Pong | server | none, and no page id: the one byte |
| 7 | Error | server | `varstring`: an error code about this page |
| 8 | Replaced | server | none: the Sync that follows replaces the page's whole content |
| 9 | TreeChanged | server | `varuint`: the version that a workspace's page tree has now. The id is the workspace's and not a page's (see "When a page tree changes") |
| 10 | ListsChanged | server | `varuint`: which lists beside the page tree changed, a sum of 1 (tags), 2 (favorites) and 4 (sharing). The id is a workspace's, or `00000000-0000-0000-0000-000000000000` for one that is not said (see "When a list changes") |

A client may send only Subscribe, Unsubscribe, Update, Awareness and Ping. Anything else, an unknown type or bytes after the payload closes the connection as a protocol error.

## Opening a page

1. The client sends Subscribe with its state vector.
2. The server checks the person's role on the page and answers with one Sync:
   - **Diff mode** (the usual case): the server's own state vector and one update, the diff the client is missing.
   - **Log mode** (the Yjs sidecar is down, or the page's stored updates are over `Sync:MaxDiffBytes`): an empty state vector and the stored updates in order. The client works out what the server lacks.
3. The client applies the updates and sends, as Update messages, what the server's state vector does not cover.
4. From then on both sides send Update messages as edits happen. The server stores an update before it relays it, so a peer never sees an update the log does not have.

The role is read when the page is subscribed. A viewer receives updates; an Update from a viewer is answered with the error `read_only` and not stored.

## Who is on a page

A client says it has a page open with an Awareness message, a y-protocols awareness update. The server does not pass it on as it came (run 2.7):

- **What a client may send:** a JSON object, of which only `cursor` is used: `{ anchor, head }`, two Yjs relative positions (`item`, `type`, `tname`, `assoc`). A caret that is not that is left out and the client is there without one; a state that is not an object, or longer than 4,096 characters, is dropped. Neither closes the socket.
- **What a client receives:** `{ who: { key, kind, name }, cursor }`. `kind` is `person` or `guest` (of a share link). `name` is the display name, as it was when the client first announced itself on the page. `key` is the person's id, and joins their devices; a guest has a random one.
- **What a guest receives:** the same, without any `name` and with a random `key` for everyone, which stays the same while the page is open somewhere.
- **One entry per connection and page.** What a client says about another client's entry is ignored, a removal too (y-protocols sends one for a peer it has not heard from). A newer state for the same client id is taken from another connection of the same person or guest session, as a reconnect can come before the old socket is given up. A second client id on the same connection replaces the first. A client id stays with the person or guest session that announced it while the page is open somewhere, also after they left, so nobody else can take it (the newest 50 per person). An entry with a clock over 2^52 is ignored: a client takes over the clock it is sent for its own id, and JavaScript cannot count past 2^53.

A client that subscribes gets everyone who is there in one Awareness message after its Sync. When a connection leaves the page, ends or loses access, the server sends the removal.

**What the web client does with it** (`web/src/presence/`, run 2.7):

- It is there while the page is open in a visible tab and in step: it sends `{}`, or `{ cursor }` once the person clicked in the text. A tab that is hidden sends its removal, and is there again when shown; a hidden tab's timers are slowed so much that it would otherwise vanish and return every minute.
- It sends only its own entry, never what y-protocols says about someone else's.
- When the connection drops it forgets everyone else at once, their clocks too: the server sends everyone again after the next Sync, with clocks the client has already seen, which y-protocols would ignore.
- Entries with the same `key` are one person with a caret per device. The person's own other devices are left out. A guest sees "Someone" for everyone, a member sees "Guest" for a guest.

## How large a page may grow

A page is opened by one Sync that can hold all of its stored bytes (its snapshot and its live updates), so live edits may not take them past what that reply can be (run B.10):

- An Update is refused when the page's stored bytes and the update together would be over `MaxStoredBytes`: three quarters of `Sync:MaxQueuedBytes`, 12 MiB by default.
- **Except a small one:** an update of at most 1/4096 of the queue (4 KiB) is still taken up to 13/16 of it (13 MiB). A person at the limit can then delete text, and the next compaction, which drops deleted content, makes the page smaller. The server does not decode updates and cannot tell a deletion from typing; the size keeps a paste out of the margin.
- A refused update gets the error `page_too_large`. It is neither stored nor relayed.
- **Nothing more of that subscription is stored**, and the client is not told again (a Ping is still answered): a later update of the same client may build on the refused one, and the log must never hold an update that points at something it does not have. An Unsubscribe and a new Subscribe start over.

The Joplin import and a restored version keep to the same figure, with the page's stored updates and their replacement together.

**The client** (run B.10, PR 2) puts the page in the state `full`: it sends nothing more for it and counts nothing as confirmed. After a reconnect it subscribes again, to keep showing what others change, and sends nothing back after that Sync either; once the person leaves the page it unsubscribes and stays so until they open it again. The change stays in the tab and in the device's offline copy until the person discards it, which needs the connection; then the client sends Unsubscribe, forgets the page and the device's offline copy of it, tells the browser's other tabs (a tab holding the same refused change discards it too, a tab whose page is fine saves its copy again), and opens the page again with a new Subscribe. A change larger than a message (`tooLarge`, which the client finds itself and never sends) is discarded the same way.

## When the server replaces a page's content

The server sometimes makes an update itself that deletes every block of a page and writes new content: a Joplin re-import of a note that changed there, and a restored version (run B.5b). It is stored under the page's lock, only when no client's update was stored since the page was read, and then sent to everyone who has the page open as two messages, in this order:

1. **Replaced**, with the page id.
2. A **Sync** with the server's state vector right after the replacement and the replacement as its one update.

It is a Sync and not an Update because a client checks a Sync and not an Update: before applying it, the client notes what it made that the server's state vector does not cover, and when the Sync deletes any of that text, it keeps the page as it was as a copy ([offline-copy.md](design-notes/offline-copy.md)). An update that was on its way when the page was replaced is stored after the replacement and is not in that state vector, so its text is found. A client that has the page open handles a Sync at any time, also one it did not ask for.

Replaced widens that check. A client that knows it keeps the copy when it has **any** change the server has not confirmed (text, formatting, a deletion), whatever the Sync deletes: the replacement was made without it. The server reads and answers a socket in order, so a change is unconfirmed exactly when it is not in the replacement. With nothing unconfirmed, the client sends nothing back after this Sync.

A client from before this message ignores a type it does not know, so a tab that was not reloaded still keeps text, but not a change that is only formatting or only a deletion. The same goes for a document that comes back from the browser's storage after the replacement: its Sync is an ordinary one. No text is lost in either case.

## When a page tree changes

Ticking a to-do, a due date, a new page, a title, an icon, a move, the trash: these go over the REST API and are not in any page's document. TreeChanged tells every open socket about them, so that a screen that shows the tree follows within a moment.

- **What it says** is only the workspace and its `tree_version`, which every change of the tree raises. A client that shows an older version reads the tree again (`GET /api/workspaces/{id}/pages`); one that has it already, such as the one that made the change, does nothing.
- **When:** once the change is committed, never before, and not for one that is rolled back. It hangs on the database transaction (`WorkspaceChanges`), so nothing that changes a tree can forget it: the Joplin import and the job that empties the trash are told of as well. Changes that come close together are told once, with the last version.
- **To whom:** everyone who can see something of the tree, as a member or through a share that counts. Someone who could and cannot any more is told once, with version 0. A share link's guest is not told.
- **When a socket opens** it gets the versions of all trees its person can see, so nothing is missed between the client's read of the tree and the opening, or while the connection was away. Not of a tree that never changed: its version is 0, which would say that it is out of sight.

**The client** (`web/src/stores/tree.ts`) does not give up until it has the version it was told of. It waits for a change of its own that is on its way, reads again when a newer version came while it was reading, and tries a failed read again after 1, 2, 4, up to 30 seconds. Between two reads it waits four times as long as the last one took (0.3 to 10 seconds), so that a large tree is not read without end during an import. It also reads the tree when the tab is shown and after a reconnect, because a share does not raise the version. (A reminder does, though it changes the tree of one person only.)

A client from before this message ignores it.

## When a list changes

Tags, favorites and shares go over the REST API too, and do not change the tree's version. ListsChanged tells of them in the same way: after the commit, never for a change that is rolled back, and never with what changed.

| Value | Sent after | To whom |
| --- | --- | --- |
| 1, tags | Tags put on a page or taken off it, a tag renamed, tags from the Joplin import | Everyone who can see something of the workspace |
| 2, favorites | A star put on or taken off | The person's own sockets, and nobody else's |
| 4, sharing | A share or a share link made, changed or taken away, a member who joins, leaves or gets another role | Everyone who can see something of the workspace, whoever just got that, and once more whoever just lost it |

- **Without a version.** These lists have none, so the client that made the change reads once more than it needs to.
- **When a socket opens** it is told of what changed in the last minute, so a change between the client's read and the opening is not missed. Sharing that changed in a workspace the person does not see goes with the empty id: the share that was taken away may have been theirs.
- **After an outage** the client reads all its lists again by itself.
- **A new list** gets the next power of two. A client ignores a value it does not know.

**The client** (`listsChanged` in `web/src/stores/sync.ts`) reads again what it has on the screen. Of the open workspace: the tags (the list, the open page's own, a tag's pages) and the favorites. Of any workspace, for sharing: "Shared with me", the list of workspaces, the open tree and an open share dialog. One read at a time, with the same pauses as the tree, and a failed read is tried again for about a minute (`web/src/composables/keepFresh.ts`). An answer never undoes a change that is still on its way from this device.

## Errors about one page

An Error message leaves the connection open.

| Code | Meaning |
| --- | --- |
| `page_not_found` | No such page, or no access to it. The two are not told apart, as in the REST API |
| `read_only` | The person may read the page but not change it. The update was not stored |
| `too_many_pages` | The connection already receives as many pages as it may (`Sync:MaxPagesPerConnection`) |
| `page_too_large` | The update would take the page past what can be sent to a client that opens it. It was not stored, and nothing more from this subscription is (see "How large a page may grow") |

## Closing

The close reason is a code for the client to act on.

| Close code | Reason | When |
| --- | --- | --- |
| 4401 | `session_ended` | The session was logged out or has expired. The client goes to the login page and does not reconnect |
| 1008 (policy violation) | `protocol_error` | A message the server could not read or may not receive |
| 1008 (policy violation) | `rate_limited` | More messages than `Sync:MessagesPerSecond` allows after the burst |
| 1009 (message too big) | `message_too_big` | One message over `Sync:MaxMessageBytes` |
| 1011 (internal error) | `server_error` | A fault on the server |
| 1001 (endpoint unavailable) | `server_stopping` | The server is shutting down |

A client that falls too far behind (its outgoing queue passes `Sync:MaxQueuedMessages` or `Sync:MaxQueuedBytes`) is dropped without a close message. It reconnects and subscribes again, which brings it up to date.

## Keeping the connection alive

- The client sends Ping and gives up on a connection that stays silent, because a phone that loses its network never closes its socket.
- When the tab is shown, the client sends a Ping at once and replaces a connection that does not answer within 2 seconds: a phone that slept often comes back with a dead one. Without a connection it tries at once, and does not wait for its next attempt.
- The server sends WebSocket pings on an idle socket (`Sync:KeepAliveInterval`) and closes one that does not answer in time (`Sync:KeepAliveTimeout`).
- Every `Sync:SessionCheckInterval` the server checks that the socket's session still exists. A logout closes the person's sockets at once.

## Limits

All in the `Sync` configuration section (`SyncOptions.cs`), with these defaults:

| Setting | Default | What it limits |
| --- | --- | --- |
| `MaxMessageBytes` | 2 MiB | One message from a client |
| `MessagesPerSecond`, `MessageBurst` | 100, 500 | Messages a connection may send |
| `MaxPagesPerConnection` | 100 | Pages one socket receives |
| `MaxConnectionsPerUser` | 50 | Open sockets per person: one for each tab |
| `MaxQueuedMessages`, `MaxQueuedBytes` | 1000, 16 MiB | What may wait to go out to one client |
| `MaxDiffBytes` | 2 MiB | Above this a page is sent as stored, without a diff |

Worked out from `MaxQueuedBytes`, not configured:

| Name | Default | What it is |
| --- | --- | --- |
| `MaxPageBytes` | 8 MiB, half the queue | The largest page state the import and a restore make |
| `MaxStoredBytes` | 12 MiB, three quarters | The most a page's stored bytes may come to: live edits stop here, and the import and a restore keep a page's stored updates and their replacement within it |
| `SmallUpdateBytes`, `MaxStoredBytesForSmallUpdates` | 4 KiB, 13 MiB | An update this small is still taken up to the second figure |
