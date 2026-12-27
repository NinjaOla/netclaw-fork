# Proposal

## Why

An operator who uses the web chat must open a shell on the daemon host to change a setting (PRD-003, PRD-009). The page already has a protected link to each daemon, so it can also carry settings when the daemon permits it.

## What Changes

- Add `WebChannel.AllowConfiguration` with the default `false`. `netclaw web join` asks for it, as it asks for approvals.
- Add a **Settings** view to the web chat page. It reads and changes `netclaw.json` of the selected daemon.
- The daemon sends its own configuration schema with the values. The page renders any schema, so a new setting needs no page code and no update of `netclaw-web`.
- The same view edits the prompt files of the agent: `SOUL.md`, `AGENTS.md`, and `TOOLING.md`. A change applies to the next turn without a restart.
- Each schema section is closed by default. The annotation `x-web-editable` opens it.
- The daemon checks each save before it writes the file. The reload check also refuses a value that the runtime types cannot read.

**In scope for MVP:** models, session limits, memory, search on/off and backend, sub-agents, scheduling, skill sync, log level, log retention, and the on/off and mention settings of the chat channels.

**With a separate permission of the link:** providers (`AllowProviders`), and all settings that can give control of the host (`AllowHostSettings`): tool authorization, access lists and audiences, exposure, MCP servers, skill sources, and webhooks. Stored secrets are write-only.

**Out of scope:** `WebChannel` itself, OAuth sign-in, and per-user identity in the page.

## Capabilities

### New Capabilities

- `web-daemon-configuration`: which settings the web chat page can read and change, who permits it, and how a change is checked.

### Modified Capabilities

- `web-daemon-link`: the closed list of link operations gets two configuration operations. The change `standalone-web-chat` adds this capability, so archive that change first.
- `netclaw-config-hot-reload`: the reload check also refuses a value that the runtime types cannot read.

## Impact

- **Security:** a person who can open the page can change the open settings of a daemon that permits it. The daemon owns the permission and the list. The page cannot change either.
- **Operation:** a saved change starts the coordinated restart that a file edit starts today. The link and open chats drop, and then connect again.
- **Code:** `Netclaw.Daemon/WebLink`, the config watcher, `Netclaw.Web`, `netclaw web`, the v1 schema, and the link contract.
- **Dependency:** `Netclaw.Daemon` references `JsonSchema.Net`, which the CLI already uses.
