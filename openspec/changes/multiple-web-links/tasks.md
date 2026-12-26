# Tasks

## 1. Configuration

- [x] 1.1 Replace the single link with `WebChannel.Links.<name>` in the config types and the schema, and add `AllowLocalChats`
- [x] 1.2 Validate each enabled link and its name, and refuse the old shape with the fix in the text
- [x] 1.3 Test valid, invalid, and old shapes, and the schema

## 2. Daemon

- [x] 2.1 Run one client for each enabled link, and share one settings owner
- [x] 2.2 Give each link its own sender, and use it in the prompt decision
- [x] 2.3 Make the session ID from the link name, and check it in the list and in the open operation
- [x] 2.4 Check `AllowConfiguration` of the calling link
- [x] 2.5 Show one connector for each link in the runtime status
- [x] 2.6 Test two links on real connections: identity, chats, permissions, and a refusal of one link
- [x] 2.7 Extend the `web-link` mutation gate to the owner check

## 3. Commands

- [x] 3.1 `netclaw web join` asks for the link name and for local chats, and adds or replaces one link
- [x] 3.2 `netclaw web leave [name]` removes one link and only its token
- [x] 3.3 `netclaw web status` and `netclaw doctor` report each link

## 4. Only the host changes a link

- [x] 4.1 Keep `WebChannel` closed to each page, and test a forged change with `AllowConfiguration` on
- [x] 4.2 Add `netclaw web join` and `netclaw web leave` to hard deny, and test direct, piped, and nested forms

## 5. Documents and proof

- [x] 5.1 Update the runbook, the configuration spec, PRD-009, `tool-authorization.md`, `TOOLING.md`, and the `netclaw-operations` skill
- [x] 5.2 Run the affected test projects, slopwatch, the header check, and the mutation gate
- [x] 5.3 Join one daemon to two running web servers, and check chats, settings, and a leave in the browser
