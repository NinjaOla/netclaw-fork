# Proposal

## Why

An operator can talk to Netclaw through Slack, Discord, Mattermost, or the terminal.
No browser client exists, and no client accepts speech.
A web chat gives a rich client with no external account. It is also the base for a voice conversation.

Source PRDs: PRD-009 (Web UI Adapter), PRD-003 (UX-008 UI stack), PRD-002 SEC-005 (exposure policy), and SPEC-006.
PRD-003 and PRD-009 defer the web UI to Phase 5. The operator asked for the chat part now.
This change updates those PRDs. The rest of the ops console stays deferred.

Terms: this change uses [the engineering glossary](../../../docs/spec/GLOSSARY.md) for shared terms.

## What Changes

- The daemon serves a Blazor chat page at `/`. The operator enables it with `WebUi.Enabled`. The default is `false`.
- The page lists recent local sessions, starts and resumes sessions, streams replies, shows tool activity, and answers approval prompts.
- The page uses the existing session admission path. It adds no second path to a session actor.
- The page also works in `reverse-proxy` mode. A browser signs in with a pairing code from the existing device pairing feature.
- One home daemon can show the sessions of several Netclaw daemons. The operator selects the daemon in the page.
- A voice mode runs this loop: microphone, speech-to-text, chat session, text-to-speech, speaker.
- The operator selects speech-to-text and text-to-speech independently. Each one is `none`, `browser`, or `openai-compatible`.
- The `openai-compatible` provider reaches a self-hosted server, for example whisper.cpp or Speaches, or a cloud service.

In scope: one operator, `local` and `reverse-proxy` exposure modes, and a configured list of other daemons.

Out of scope:

- the ops console screens (policy, diagnostics, schedules)
- browser sign-in for the tunnel exposure modes
- discovery of other daemons, and an editor for the daemon list
- file upload and file download
- a wake word, and approval by voice
- voice in Slack, Discord, or Mattermost

## Capabilities

### New Capabilities

- `web-chat`: the browser chat page, its access rule, its session behavior, and its safe display of model text.
- `web-chat-sign-in`: browser sign-in with a pairing code, its cookie, and revocation.
- `web-chat-instances`: connection from one page to several daemons.
- `voice-conversation`: speech input, speech output, provider selection, and the spoken turn loop.

### Modified Capabilities

- `netclaw-operator-ui`: the Phase 5 deferral excludes the web chat page.

## Impact

- Code: `Netclaw.Daemon` (page, assets, voice endpoints, output delivery) and `Netclaw.Configuration` (`WebUi` and `Voice` sections).
- Schema: `netclaw-config.v1.schema.json` and `netclaw-config.v2.schema.json` get both sections.
- Dependency: `Markdig` renders Markdown. `Microsoft.Extensions.AI` already supplies the speech interfaces.
- Security: the page holds Operator authority, the same as `netclaw chat`. In `local` mode, the loopback Host and Origin rule protects the page, its circuit, and the voice endpoints. In `reverse-proxy` mode, a device cookie and an Origin check protect them. A sign-in to the home daemon gives access to each configured daemon. Tool authorization does not change.
- Privacy: a cloud speech server receives audio or reply text. The `browser` provider can also send audio to the browser vendor. No provider is on by default.
- Operations: the release stays one binary, because the web assets are embedded. The `netclaw-operations` skill gets both config sections.
