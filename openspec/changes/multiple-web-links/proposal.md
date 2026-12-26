# Proposal

## Why

A daemon can join only one web chat server, and a second join replaces the first link (PRD-009). Operators need several: another UI, a trusted and a less trusted place, a test version beside the current one, or a backup.

The single-link shape of `WebChannel` is not in a release. A change of the shape costs no migration now.

## What Changes

- **BREAKING (not released):** `WebChannel.Links.<name>` replaces the single link in `WebChannel`. The daemon refuses the old shape and names the fix.
- Each link has its own URL, certificate pin, token, `AllowApprovals`, and `AllowConfiguration`. A failure of one link does not affect the others.
- Each link has its own sender identity, `web-link/<name>`. A link cannot answer a prompt of a turn from another link.
- A web server sees only the chats that started through its link. The new setting `AllowLocalChats` opens all local chats of the daemon to it. The default is `false`.
- No page and no agent chat can change a link. Hard deny gets `netclaw web join` and `netclaw web leave`.
- `netclaw web join` asks for a link name. `leave` takes a name. `status`, `netclaw status`, and `netclaw doctor` show each link.

**In scope for MVP:** several named links, permissions and identity for each link, and own chats by default.

**Out of scope:** an audience or a principal for each link, a view-only permission, a user identity from the page, and links that share one token.

**Later direction:** a link becomes a trust profile with an audience and a principal. That changes tool authorization, so it needs its own change. Until then, each link has Operator authority.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `web-daemon-link`: several named links, a sender for each link, and own chats by default.
- `web-daemon-configuration`: the permission belongs to a link.

The changes `standalone-web-chat` and `web-daemon-configuration` add these capabilities. Archive both changes first, in that order.

## Impact

- **Security:** a server without permissions gets no benefit from another server with permissions. The separation covers the link operations only. A person with a link has Operator tools, and those tools can read files of other chats.
- **Operation:** a join or a leave restarts the daemon, so all links drop and connect again. Chats from the terminal are no longer in the page without `AllowLocalChats`.
- **Code:** `Netclaw.Configuration`, `Netclaw.Daemon/WebLink`, the runtime status, `netclaw web`, `netclaw doctor`, and the v1 schema. The link contract and the web server do not change.
