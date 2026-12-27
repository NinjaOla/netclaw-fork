# Design

## Context

The page talks to `IChatConnection`. `LocalChatConnection` calls `SessionRegistry` in the daemon process.
`SessionClientDirectory` already sends session output to an in-process client. The daemon side of a link can use the same two parts.

`SessionRegistry` sets `Personal` audience on each message. It takes the principal and the sender ID from a `ClaimsPrincipal`.
`WebUi/` uses types from `Netclaw.Actors` and `Netclaw.Configuration`. The CLI references both projects already.

## Goals / Non-Goals

**Goals:** no inbound port on a daemon, a narrow link contract, one admission path, and one owner for web identity.

**Non-Goals:** no new session actor, no new persistence record, no transcript on the web server, and no generic tunnel.

## Decisions

### D1. The daemon dials out over SignalR

```mermaid
sequenceDiagram
    participant B as Browser
    participant W as netclaw-web
    participant L as WebLinkClient (daemon)
    participant R as SessionRegistry (daemon)
    L->>W: Connect /daemon/hub on the daemon port (pinned HTTPS, token)
    L->>W: Hello(contract version, daemon version)
    B->>W: Open a chat
    W->>L: OpenChat(chat ID, session ID or null)
    L->>R: EnsureSessionAsync(chat ID, session ID, web principal)
    B->>W: Send text
    W->>L: SendMessage(chat ID, text)
    L->>R: SendMessageAsync(chat ID, session ID, text, web principal)
    R-->>L: Admitted
    L-->>W: Admitted
    R-->>L: ReceiveOutput(DTO)
    L->>W: Output(chat ID, DTO)
    W-->>B: Render batch
```

SignalR permits a server call that waits for a client result. The repository has the client package already.
A daemon has one connection. The chat ID separates the chats on it.

Alternatives:

- A generic reverse tunnel to the daemon HTTP port. Rejected: it can expose lifecycle, pairing, and provider routes.
- A private network product such as Tailscale. Rejected as the only way: the daemon must still listen on that network.

### D2. The contract is a closed list

| Caller | Operation | Result |
| --- | --- | --- |
| Web server | `ListSessions(limit)` | Local chat sessions only |
| Web server | `OpenChat(chatId, sessionId?)` | Session ID |
| Web server | `SendMessage(chatId, text)` | Admitted, rejected, or unconfirmed |
| Web server | `Respond(chatId, callId, optionKey)` | Accepted or refused |
| Web server | `CloseChat(chatId)` | None |
| Daemon | `Hello(contractVersion, daemonVersion)` | Accepted, or refused with a reason |
| Daemon | `Output(chatId, SessionOutputDto)` | None |

The contract types live beside `SessionOutputDto` in `Netclaw.Actors/Protocol`. No new contract project exists.
The web server refuses a contract version that it does not know. The page then shows that the daemon needs an update.
The session filter of `ChatInstances.IsLocalChat` moves to the daemon, because the daemon must not trust the web server to filter.

### D3. The daemon owns the web identity

`WebLinkClient` makes the `ClaimsPrincipal` for each call. The web server cannot supply claims.

| Claim | Value |
| --- | --- |
| Principal classification | `Operator` |
| Transport authenticity | `Verified`, never `LocalProcess` |
| Device ID, which becomes the sender ID | `web-link` |

The sender ID is constant, so the same operator can answer a prompt after a reconnect.

Positive: a prompt from a web message gets an answer from the page, and the sender IDs agree.
Negative: a web server that sends an audience or a principal has no field for it. The daemon keeps its own values.

**Later: user identity.** This part is a direction, not work in this change. The contract has no user field today.

1. The web server reads the user from a header of the trusted proxy.
2. A new contract version adds the user to `OpenChat`.
3. `WebChannel` gets `AllowedUserIds` and an audience, with the meaning that they have for Discord.
4. The identity function in this section maps the user to a sender ID and a principal, as `DiscordAclPolicy` does.

A new contract version is necessary, so an old daemon can never ignore a user silently. Only the one function in the daemon changes its decision.

### D4. Approvals need consent of the daemon

`WebChannel.AllowApprovals` is `false` by default. `netclaw web join` asks for the value.
The daemon checks it. The page only shows the result.

```text
prompt for a web chat
  AllowApprovals = true   -> send the prompt -> Respond -> SessionRegistry.RespondToInteractionAsync
  AllowApprovals = false  -> daemon answers with the deny option -> page shows the refused call and the setting name
Respond while false       -> refused; nothing reaches the session
```

The immediate denial prevents a turn that waits for an answer that cannot come.
Tool authorization makes the same decisions as before. The link is only a new place to answer.

### D5. Enrollment and tokens

```text
page:    "Add a daemon" -> one-time code (10 minutes) and the complete join command
daemon:  netclaw web join https://10.0.0.5:5443 --fingerprint <SHA-256> -> code, daemon name, approvals yes/no
CLI:     POST /daemon/enroll (code, name) over the pinned connection -> token
CLI:     netclaw.json: WebChannel.Url, CertificateFingerprint, Enabled, AllowApprovals.  secrets.json: WebChannel.Token
daemon:  config reload -> connects
```

The token has 256 random bits. The web server stores its hash with the name and the date.
Five wrong codes in ten minutes from one address start a lockout. A code works one time.
The URL must use HTTPS, also on the local network. The CLI and the daemon both check this rule.
The web server makes a self-signed certificate at its first start and keeps it in its data folder.
The daemon accepts only the certificate with the pinned SHA-256 fingerprint. Host name, issuer, and expiry do not matter then.
The operator copies the fingerprint from the page, which arrives through the trusted browser path.
A first-use trust without a fingerprint is not offered, because it would accept an attacker during the join.
`Remove` in the page deletes the hash and closes the connection. `netclaw web leave` disables the link and deletes the token on the daemon.
A second connection with the same token replaces the first one, and both sides write a warning.

### D6. Access to the web server

The operator has no account, so the web server must know why a request is trusted. `Access.Mode` states it:

| Mode | Accepts | Use |
| --- | --- | --- |
| `loopback` (default) | Requests from the same host | Test, SSH port forward |
| `proxy` | Connections from `Access.TrustedProxies`, and direct clients in `Access.AllowedNetworks` when it is set | An authenticated proxy |
| `trusted-network` | Direct clients in `Access.AllowedNetworks` | A private network |

`proxy` needs `Access.PublicOrigin` and a proxy. `trusted-network` needs an allowed network. Startup fails without them.
A direct client can use the IP address of the server, because a rebound name is never an IP address. The proxy check runs first, so an allowed network that holds the proxy does not loosen it.
A direct request with a forwarding header comes from a proxy that nobody listed, so the server refuses it.
For all other requests, the server compares `Host` with that origin on each request. It also compares `Origin` when a request has one. A POST and a WebSocket upgrade must have one.
This stops a foreign page and a DNS rebinding attack, which work without a password on a private network.

Positive: the proxy at `10.0.0.2` sends a request for `chat.example.com`. The page opens.
Negative: a laptop on the same network connects to the port directly in `proxy` mode. It gets HTTP 403.

The web server has two listeners:

| Listener | Serves | Protection |
| --- | --- | --- |
| `Listen`, default `http://127.0.0.1:5280` | The page and the voice endpoints | Access mode, `Host`, and `Origin` |
| `DaemonListen`, for example `https://0.0.0.0:5443` | `/daemon/*` only | Pinned certificate, then the code or the token |

Daemons connect directly on the local network and never through the proxy, so the proxy needs no exception.
A request for a page route on the daemon listener gets 404, and the reverse. The server marks each connection with its listener. The `Host` header has no effect on this decision.

### D7. State and owners

| Component | Decision or data | Lifetime |
| --- | --- | --- |
| `PageAccess` (web) | Who can open the page | Call-local |
| `DaemonStore` (web) | Names and token hashes | Durable file |
| `DaemonEnrollment` (web) | The open code and the lockout | Process-local |
| `DaemonLinks` (web) | Live connections and open chats | Process-local |
| `ChatSessionState` (web) | Transcript of the open page | Circuit-local |
| `WebLinkClient` (daemon) | Identity, session filter, approval permission | Process-local |
| `SessionRegistry` (daemon) | Attachment and ingress | Process-local |
| `LlmSessionActor` (daemon) | Admission and turn | Durable journal |

The web server stores no message, no approval, and no audio.
Its page keys stay in memory, so a restart ends each open page.
Its settings are in `netclaw-web.json`. An unknown key stops the start. Environment variables with the prefix `NETCLAW_WEB_` can replace a value.
The `Voice` section keeps its shape and moves to that file.

### D8. One page, in one place

The page moves to `Netclaw.Web`, and the daemon copy is deleted in the same change.
Two hosts for one page need two access rules and two sets of tests.
`LocalChatConnection`, `RemoteChatConnection`, the pairing sign-in, and `ChatInstances` are deleted. `LinkedChatConnection` replaces them.
`SessionClientDirectory` stays. The link client uses it.

An earlier design rejected a separate web process because of its authentication and its second binary.
The proxy now authenticates, and the operator accepts the second binary.

### D9. Page and voice behavior that stays

- Blazor Server renders the page. The assets are embedded, and an endpoint serves only fixed names.
- Markdig renders with raw HTML disabled. Only `http`, `https`, and `mailto` links stay, and images become links. A Content Security Policy is the second barrier.
- `openai-compatible` calls a configured speech server. `browser` uses the Web Speech API, which can send audio to the browser vendor.
- Audio uses two POST endpoints with size limits. The script sends 16 kHz mono WAV.
- A transcript uses the same send method as typed text. Speech never answers an approval prompt.
- The page speaks complete sentences while the reply streams. Operator speech interrupts it with server speech-to-text.

## Failure and Recovery

| Failure | Behavior |
| --- | --- |
| Link drops | The daemon closes its web chats. It connects again after 1 s, with a doubled delay up to 60 s and jitter. |
| Link drops during a send | The page shows that delivery is unconfirmed. It does not send again. |
| Web server restarts | Daemons reconnect. The page reloads and resumes from the daemon journal. |
| Daemon restarts | The page shows the daemon as offline. It opens the chat again after `Hello`. |
| Token is revoked | The web server answers HTTP 401. The daemon logs an error, reports the link as failed, and stops the attempts. |
| Contract version is unknown | The link is refused with a reason. Both sides show it. |
| Page closes without `CloseChat` | The web server closes the chat when the circuit ends. |
| Certificate does not match the pin | The daemon refuses the connection before it sends the token, reports the link as failed, and logs an error. |
| `DaemonStore` file is damaged | Startup fails and names the file. |

`netclaw status` and `netclaw doctor` show the state of the link.

## Risks / Trade-offs

- [A compromised web server can send prompts as the operator to each daemon] → The contract has five operations, approvals are off by default, each daemon can leave, and the audit names `web-link`. A prompt can still use each tool that needs no approval.
- [With `AllowApprovals`, a compromised web server can also approve] → The daemon states this in the join question. A passkey for each approval is possible later, but the server that shows the prompt can still show false text.
- [`Access.AllowedNetworks` gives Operator authority to each client in the range, without a sign-in] → It is empty by default, `trusted-network` does not start without it, and startup writes a warning.
- [A client reaches the page port around the proxy] → `proxy` mode checks the peer address. The runbook gives a test command.
- [The web server loses its certificate file] → Each daemon refuses the new certificate and must join again. The runbook says to keep the data folder.
- [Web and daemon versions differ] → `Hello` compares the contract version. A new version is necessary for each incompatible change.

## Migration Plan

1. Install `netclaw-web`, and copy the `Voice` section to `netclaw-web.json`.
2. Remove `WebUi` and `Voice` from the daemon configuration. `netclaw doctor` names both sections and the new runbook.
3. Update each daemon, and run `netclaw web join`.
4. Revoke the browser devices and the instance device tokens of the old page.

`netclaw doctor` warns about the two old sections. The daemon ignores them, and `netclaw doctor --fix` does not delete them.

Rollback: run `netclaw web leave`, install the earlier daemon, and restore the two sections. The session journal does not change.
