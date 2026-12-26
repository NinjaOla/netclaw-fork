# Tasks

## 1. Planning documents

- [x] 1.1 Update PRD-003, PRD-009, SPEC-005, and `PROJECT_CONTEXT.md` so that web chat is in scope and the ops console stays deferred; verify that no document contradicts the `web-chat` spec

## 2. Configuration

- [x] 2.1 Add `WebUiConfig` and `VoiceConfig`, and update the v1 and v2 schemas; verify with tests that both sections pass and an unknown key fails
- [x] 2.2 Add startup validation for the exposure mode, endpoints, and models; verify with one failure test for each rule
- [x] 2.3 Update the `netclaw-operations` skill and `docs/spec/configuration.md`; verify the skill version bump

## 3. Session client seam

- [x] 3.1 Add `SessionClientDirectory` and use it in `SignalRSessionActor`; verify that the existing SignalR tests pass and that an in-process client receives output
- [x] 3.2 Prove admission, rejection, unconfirmed delivery, and session change for an in-process client in `SignalRAdmissionTests` style

## 4. Chat page

- [x] 4.1 Add the page shell, embedded assets, and security headers; verify 404 when off, 200 on loopback, and 401 for a foreign origin on `/` and `/_blazor`
- [x] 4.2 Add `ChatSessionState` for streamed text, tools, errors, and prompts; verify with DTO sequence tests that the final text appears one time
- [x] 4.3 Add the safe Markdown renderer; verify that script, `javascript:` links, raw HTML, and remote images are inert
- [x] 4.4 Add the session list, resume, composer, and approval prompts with light, dark, and mobile layouts; verify with a browser run against a scripted model server
- [x] 4.5 Publish the single file, copy only `netclawd` to an empty folder, and verify that the page loads and sends a message

## 5. Reverse-proxy sign-in

- [x] 5.1 Add the cookie scheme, the web chat policy, and the Origin check; verify that the cookie gives no access to `/hub/session` or lifecycle routes
- [x] 5.2 Add sign-in and sign-out; verify a valid code, a wrong code, the lockout, a foreign origin, and the cookie attributes
- [x] 5.3 Close an open page after device revocation; verify with a live revocation

## 6. Several daemons

- [x] 6.1 Add `IChatConnection` with a local and a remote implementation; verify the remote one against a real hub in a test host
- [x] 6.2 Add the daemon selector and per-daemon status; verify with two running daemons, and with one of them stopped

## 7. Voice

- [x] 7.1 Add provider registration and both voice endpoints; verify auth, size limits, and server failure against a fake speech server
- [x] 7.2 Add the sentence splitter; verify that it skips code blocks and handles split deltas
- [x] 7.3 Add `app.js` with capture, speech detection, ordered playback, and interrupt; verify one full spoken turn in Chromium with a recorded microphone file
- [x] 7.4 Verify in the browser that speech cannot answer an approval prompt and that a failed server leaves text chat available
- [x] 7.5 Add `docs/runbooks/web-chat-and-voice.md` with a self-hosted speech server example; verify the example against real containers

## 8. Fork maintenance

- [ ] 8.1 Document the fork remotes and the upstream sync commands in `docs/runbooks/fork-sync.md`; verify each command

## 9. Integration checks

- [ ] 9.1 Run the daemon, configuration, and actor test projects, `dotnet slopwatch analyze`, the file header check, and `openspec validate --strict`; verify that all pass
