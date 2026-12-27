# Tasks

## 1. Planning documents

- [x] 1.1 Update PRD-003, PRD-009, SPEC-005, and `PROJECT_CONTEXT.md` for the standalone web server and the outbound link; verify that no document says that the daemon serves the page

## 2. Link contract and daemon side

- [x] 2.1 Add the contract types beside `SessionOutputDto`; verify with JSON round-trip tests for each operation and for a session output
- [x] 2.2 Add `WebChannelConfig`, its validator, and the v1 schema section; verify that startup and config reload refuse HTTP, a missing token, an invalid fingerprint, and an unknown key
- [x] 2.3 Add the web identity function and the session filter in the daemon; verify that a message records `web-link`, and that a Slack session is not listed and cannot be opened
- [x] 2.4 Add `WebLinkClient` with one connection, chat IDs, and `SessionRegistry` calls; verify admission, rejection, unconfirmed delivery, output order, and the certificate pin against a real hub in a test host
- [x] 2.5 Add reconnect with delay and jitter, chat closure on a lost link, and the stop after HTTP 401; verify with virtual time and a fake server failure
- [x] 2.6 Add `AllowApprovals` with the immediate denial and the refusal of a forged answer; verify both values, and that a refused answer never runs the tool
- [x] 2.7 Update `docs/architecture/tool-authorization.md` for the new consent surface; verify that it names the owner and links to the rule
- [x] 2.8 Review the focused mutation scope for the identity function and the approval gate; verify that each added target fails when its check is removed

## 3. Web server

- [x] 3.1 Create `Netclaw.Web` with its settings file, environment prefix, and startup validation; verify one failure test for each rule
- [x] 3.2 Add the access modes and the Host and Origin checks; verify a permitted and a refused request for each mode, a foreign WebSocket, and a rebound name
- [x] 3.3 Add the daemon listener with its generated certificate; verify the 404 in both directions, and that the certificate stays after a restart
- [x] 3.4 Add `DaemonStore`, enrollment codes, and the lockout; verify a valid, wrong, expired, and used code, a duplicate name, a damaged file, and that the file has no raw token
- [x] 3.5 Add the link hub, the token check, `Hello`, and replacement of a duplicate connection; verify revocation of a live connection and an unknown contract version
- [x] 3.6 Add `Access.AllowedNetworks` for direct clients, alone or next to a proxy; verify a client in and outside the range, an unlisted proxy, a proxy inside the range, and the startup errors. Stryker cannot build this Razor project, so verify by hand that the tests reject each unsafe change of the check
- [x] 3.7 Add the `Title` setting for the browser tab and the sidebar; verify the startup errors, and in a browser that both places show the text as plain text

## 4. Move the page

- [x] 4.1 Move the page, assets, Markdown renderer, and their tests to `Netclaw.Web` with `LinkedChatConnection`; verify that the moved tests pass
- [x] 4.2 Add the daemon list, online state, "Add a daemon", and "Remove" to the page; verify in a browser with two daemons, and with one of them stopped
- [x] 4.3 Move the voice endpoints and the `Voice` settings; verify the moved tests and one spoken turn in Chromium with a recorded microphone file
- [x] 4.4 Delete the page, sign-in, instances, and voice code from `Netclaw.Daemon`, and delete `WebUi` and `Voice` from the schema; verify that the daemon answers 404 on `/` and that doctor names the runbook for an old configuration, and that the `web-link` gate and the other `Netclaw.Daemon` mutation gates run again (Stryker cannot compile Razor code in that project)

## 5. CLI and operation

- [x] 5.1 Add `netclaw web join`, `leave`, and `status`; verify that a refused URL or code writes nothing, and that the written configuration passes the daemon validator; name the command in the token messages of the validator and the link client
- [x] 5.2 Show the link in `netclaw status` and `netclaw doctor`; verify online, offline, and refused states
- [x] 5.3 Rewrite `docs/runbooks/web-chat-and-voice.md` with both listeners, migration, and revocation, and update `docs/spec/configuration.md`; verify each command as written
- [ ] 5.4 Update the `netclaw-operations` skill and its web chat reference, and bump its version; verify with the eval suite

## 6. Release

- [x] 6.1 Add the `web` component to `scripts/build/publish-binaries.sh`; verify that the copied single file serves the page from an empty folder
- [x] 6.2 Add a container image for `netclaw-web`; verify that a daemon joins it, and that the enrolled daemon stays after a container restart
- [ ] 6.3 Add both to the release workflow; verify with a workflow run in the fork that publishes no release

## 7. Integration checks

- [ ] 7.1 Run a full pass with an authenticated proxy, one web server, and two daemons in `local` mode; verify a chat, an approval, an interrupted link, a removal, and a direct request that gets 403
- [ ] 7.2 Run all test projects, the native smoke harness, `dotnet slopwatch analyze`, the file header check, and `openspec validate --strict`; verify that all pass

## Workflow follow-up

- Archive this change after the review.
