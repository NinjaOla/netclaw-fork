# Proposal

## Why

Today one daemon serves the web chat page, and it connects to each other daemon.
Each other daemon must therefore accept network connections, with a proxy, a certificate, and a device token.
The operator wants the reverse: one web server on the network, and daemons that connect outbound to it.

Source PRDs: PRD-009 (Web Chat Adapter), PRD-003 (UX-008 UI stack), and PRD-002 SEC-005 (exposure policy).
The operator asked for this change. It updates PRD-009, because the page leaves the daemon process.

Terms: this change uses [the engineering glossary](../../../docs/spec/GLOSSARY.md) for shared terms.

## What Changes

- A new program, `netclaw-web`, serves the chat page and the voice endpoints. It runs without a daemon on its host.
- A daemon opens one outbound connection to the web server, directly on the local network. The daemon can stay in `local` exposure mode.
- The web server has a separate HTTPS port for daemons. A daemon pins the certificate of that port when it joins.
- The operator adds a daemon with a one-time code: `netclaw web join <url>`.
- The page can answer approval prompts. Each daemon must permit this with `WebChannel.AllowApprovals`. The default is `false`.
- The web server has no user accounts. It accepts loopback, an authenticated proxy, or a network that the operator explicitly trusts.
- The daemon decides the identity of web messages in one place. A later change can add user identity there.
- **BREAKING**: the daemon no longer serves the page. The `WebUi` and `Voice` config sections leave the daemon.
- **BREAKING**: the browser sign-in with a pairing code and the `WebUi.Instances` list are removed.

In scope: one operator, one web server for each daemon, many daemons for each web server, chat, approvals, and voice.

Out of scope:

- user accounts, user identity from the proxy, and access rules for each user
- more than one web server process for the same data folder
- a passkey for each approval
- the ops console, file transfer, and remote configuration of a daemon
- end-to-end encryption between the browser and the daemon

## Capabilities

### New Capabilities

- `web-chat-server`: the standalone web server, who can open it, and what it stores.
- `web-chat`: the chat page: sessions, live output, approval prompts, and safe display of model text.
- `voice-conversation`: speech input, speech output, provider selection, and the spoken turn loop.
- `web-daemon-link`: the outbound connection of a daemon: enrollment, permitted operations, identity, approvals, and recovery.

### Modified Capabilities

- `netclaw-operator-ui`: the Phase 5 deferral excludes the web chat page. The page is not part of the daemon build.

This change replaces `add-web-chat-and-voice`, which was never archived. The rules that still apply moved here.

## Impact

- Code: a new `Netclaw.Web` project. `Netclaw.Daemon` loses the page and gets the link client. `Netclaw.Cli` gets `netclaw web`.
- Schema: `netclaw-config.v1.schema.json` loses `WebUi` and `Voice`, and gets `WebChannel`.
- Release: a second server binary and a second container image.
- Security: the web server gets Operator authority on each daemon that joins it. The design lists the limits.
  The daemon opens no new port. `docs/architecture/tool-authorization.md` changes, because the link is a new consent surface.
- Operations: a new runbook covers the web server, its two ports, and revocation. The `netclaw-operations` skill changes.
- Fork: most web code leaves the daemon project, so a Netclaw release touches less of it.
