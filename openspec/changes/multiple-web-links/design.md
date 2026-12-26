# Design

## Context

See `proposal.md` for the reason. These parts set the shape:

- `WebLinkClient` owns one outbound connection. `WebLinkChats` owns the chats of that connection. Both already have no shared state with another connection.
- `WebLinkPolicy` makes each decision about a web server.
- `SessionToolWorkflow.ValidateResponse` compares the sender of an answer with the requester of the prompt exactly.
- `SessionRegistry.EnsureSessionAsync` starts a session with the ID that a caller gives.

## Goals / Non-Goals

**Goals:** independent links, no permission that crosses links, and no change of the link contract.

**Non-Goals:** no audience or principal for each link, and no separation at the level of tools or files.

## Decisions

### D1. Links are a map with the name as the key

```json
{ "WebChannel": { "Links": {
  "home": { "Enabled": true, "Url": "https://10.0.0.5:5443", "CertificateFingerprint": "…", "AllowApprovals": true },
  "work": { "Enabled": true, "Url": "https://10.1.0.5:5443", "CertificateFingerprint": "…" }
} } }
```

`secrets.json` holds `WebChannel.Links.<name>.Token`. The data is durable, and the daemon reads it one time at the start.

- A name has 1 to 32 lowercase letters, digits, or `-`, and starts with a letter or a digit. The configuration ignores letter case, but a sender comparison does not. One spelling prevents a conflict.
- An array has no stable identity, so a token in `secrets.json` could move to another link.
- A link needs `Enabled: true`. A token that remains alone in `secrets.json` is therefore no link.
- Keys of the old shape fail the validation. A silent ignore would drop the link without a reason.

### D2. The daemon runs one client for each enabled link

```text
WebLinkClients (hosted service)
  ├─ WebLinkClient "home" ── WebLinkChats (one connection)
  └─ WebLinkClient "work" ── WebLinkChats (one connection)
```

Each client has its own state, delay, and refusal. A refused token stops only that client. All clients share one `WebLinkSettings`, because the revision check and the write of `netclaw.json` must be one step for all links. The state is process-local.

### D3. The sender is `web-link/<name>`

`WebLinkPolicy` makes the sender from the configured name. The web server cannot select it.

- Positive: a turn from `home` asks for consent, and `home` has `AllowApprovals`. The answer from `home` counts.
- Negative: a turn from `work` asks for consent. `home` shows the same chat and sends an answer. `ValidateResponse` rejects it as a wrong requester.

The prompt decision uses the same sender. A link denies only its own prompts, and shows a prompt of another link without options.

### D4. The session ID holds the owner of a chat

A new web chat gets the ID `signalr/web-<name>/<guid>`. The ID is durable with the session, so no database change is necessary.

```text
mayOpen(link, id, channel) = local(id, channel) and (link.AllowLocalChats or id starts with "signalr/web-" + link.Name + "/")
```

- `ListSessions` and `OpenChat` use the same function, so the list cannot show a chat that does not open.
- Positive: `work` opens `signalr/web-work/1f…`.
- Negative: `work` asks for `signalr/web-home/2a…`, or for a terminal chat `signalr/3b…`. The daemon refuses both.
- The `/` after the name stops a link `home` from a match with `home-2`.

Alternative: an owner column in the session catalog. It needs a schema migration and a second write path, and it holds the same fact.

A new link with the name of an old link gets the old chats. The operator selects the name on the daemon, so this is the wanted result for a new server in the same place.

### D5. Commands

- `join` offers a default name: the name of a link with the same URL, or else the first free name of `web`, `web-2`, and so on. The same name with the same URL replaces the link. The same name with another URL is an error before the code is used.
- `leave` needs a name only when there are several links.
- The runtime status has one connector for each link, with the key `web-link:<name>`. Without a link, it has none.

### D6. Only the host changes a link

`WebChannel` stays closed to each page. The link contract has no operation that reads or changes a link. The daemon refuses a forged save also when the link has `AllowConfiguration`.

- Positive: the operator runs `netclaw web join` or edits `netclaw.json` on the host.
- Negative: a breached web server sends `AllowApprovals: true` for its own link. `WebLinkSettings` refuses the complete save.
- Negative: a breached web server asks the agent to run `netclaw web join`. Hard deny refuses the command, also with an approval.
- Rejected: a permission for link management in the page. With it, a breached web server gives itself approvals and then controls the host.

## Risks / Trade-offs

- [The operator approves another shell command that writes `netclaw.json`] → Hard deny covers the `netclaw` commands for links, and the file rules cover each path that Netclaw can see. A program that hides its path stays the decision of the person who approves it.

- [An operator reads "own chats" as a strong separation] → The runbook states that each link has Operator tools. Persons who do not trust each other need separate daemons.
- [A join restarts the daemon, and all links drop] → This is the existing apply path. Each link connects again by itself.
- [Two web servers save settings at the same time] → One lock and the revision check. The second save is refused and asks for a new load.
- [A chat that is open in two servers] → The existing rule applies: the last page takes over the chat.

## Migration Plan

No release has the old shape. A test installation removes `WebChannel` from `netclaw.json` and `secrets.json`, and then joins again. A return to an older build needs the same step.
