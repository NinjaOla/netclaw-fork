# Design

## Context

`SessionRegistry` owns attachment, identity, and ingress checks for `/hub/session`.
`SignalRSessionActor` sends each output to one connection through the hub context.
The release and the Docker image copy one file, `netclawd`. They copy no `wwwroot` folder.
The daemon also changes its working directory to a runtime folder at startup.
SPEC-005 and PRD-003 select Blazor Server in the daemon process.

A scratch probe on SDK 11.0.100 gave these results:

- `MapRazorComponents().RequireAuthorization()` also protects `/_blazor`. A refused origin got 401 on the page and on the circuit.
- The build exposes the path of `blazor.web.js`, so the build can embed it.

`Microsoft.Extensions.AI` 10.8.3 has `ISpeechToTextClient` and `ITextToSpeechClient`, with OpenAI adapters.

## Goals / Non-Goals

**Goals:** one admission path, one binary, small client script, and speech providers behind existing interfaces.

**Non-Goals:** no new actor, no new persistence record, no change to tool authorization, no Node build.

## Decisions

### D1. Blazor Server in the daemon

The page uses Blazor static render plus the interactive server mode.
WebAssembly needs a runtime download, more release files, and a second client for the hub contract.
A circuit costs daemon memory for each open page. One operator makes that cost small.

### D2. The page is an in-process client of `SessionRegistry`

A singleton `SessionClientDirectory` maps a connection ID to an in-process `ISessionHubClient`.
`SignalRSessionActor` asks it for the output target. The directory returns the in-process client, or the hub client.

```mermaid
sequenceDiagram
    participant B as Browser
    participant P as Chat page (circuit)
    participant R as SessionRegistry
    participant A as SignalRSessionActor
    participant S as LlmSessionActor
    B->>P: Send text
    P->>R: SendMessageAsync(connection ID, session ID, text, user)
    Note over R: Attachment, ingress, identity
    R->>A: EnqueueSignalRInput
    A->>S: ChannelInput
    S-->>R: CommandAck after the journal write
    R-->>P: Admitted
    S-->>A: SessionOutput
    A-->>P: ReceiveOutput(DTO) through SessionClientDirectory
    P-->>B: Render batch
```

The user principal comes from the authentication state of the circuit.
Alternatives:

- A hub connection from the server to its own hub. Rejected: every page would inherit the loopback identity of the daemon process.
- Direct use of `ISessionPipeline`. Rejected: it copies the admission checks.

Each opened session gets a new connection ID. A session change disconnects the old ID first.
A session has one attached client, as today. The last page that opens it receives the output.

A page reload can connect before the daemon sees that the old page closed. `EnsureSessionAsync` therefore ends the attachment of another connection first.
It then waits until the old `SignalRSessionActor` stops, and it starts a new one. The new page gets the session history.
Without this wait, the start message goes to the actor that stops, and the session stays silent. The hub had this race too, so terminal clients get the same fix.

| Component | Decision | State lifetime |
| --- | --- | --- |
| `LoopbackAuthenticationHandler` | Host, Origin, and identity | Call-local |
| `SessionRegistry` | Attachment and ingress | Daemon-local |
| `SessionClientDirectory` | Output target of a connection ID | Daemon-local |
| `ChatSessionState` | Transcript, prompts, turn state | Circuit-local |
| `LlmSessionActor` | Admission and turn | Durable journal |
| `app.js` | Capture, speech detection, playback queue | Page-local |

### D3. Opt-in, and two access rules

The page holds Operator authority, so an operator must enable it.
In `local` mode, the existing loopback scheme decides.
In `reverse-proxy` mode, that scheme gives no identity, and a browser cannot send a bearer token when it opens a page. D9 adds the sign-in.
Startup rejects `WebUi.Enabled` in the tunnel modes. A page that always answers 401 would hide the cause.

Positive: `http://localhost:5199/` through an SSH port forward works, because Host and Origin agree.
Negative: `http://192.168.1.5:5199/` gets 401.

### D4. Embedded assets

The build embeds `blazor.web.js`, the style sheet, and the scripts in the assembly.
An endpoint serves only these fixed resource names with an ETag. It reads no path from the disk.

### D5. Untrusted model text

Markdig renders with raw HTML disabled. A pass over the parsed tree keeps only `http`, `https`, and `mailto` links and turns images into links.
A Content Security Policy is the second barrier: `default-src 'self'`, no inline script, no remote image, and `frame-ancestors 'none'`.

### D6. Speech providers

`openai-compatible` creates `ISpeechToTextClient` and `ITextToSpeechClient` from a configured endpoint. This covers whisper.cpp, Speaches, LocalAI, and OpenAI.
A different vendor needs one new enum value and one client registration. The page and the endpoints do not change.
`browser` uses the Web Speech API. It needs no server, but some browsers send audio to their vendor. The documentation states this.

```jsonc
"WebUi": { "Enabled": true },
"Voice": {
  "SpeechToText": { "Provider": "openai-compatible", "Endpoint": "http://127.0.0.1:8000/v1", "ModelId": "whisper-1", "Language": "en" },
  "TextToSpeech": { "Provider": "openai-compatible", "Endpoint": "http://127.0.0.1:8000/v1", "ModelId": "kokoro", "VoiceId": "af_heart" }
}
```

`ApiKey` is a `SensitiveString` in `secrets.json`.

### D7. Audio over HTTP

- `POST /api/voice/transcriptions`: WAV in, transcript out. Limit: 10 MB, about five minutes.
- `POST /api/voice/speech`: text in, audio out. Limit: 4,000 characters.

Both are POST, so a browser always sends `Origin` on a cross-site call. HTTP keeps audio out of the circuit.
The script sends 16 kHz mono WAV, because whisper.cpp accepts it without a converter.

### D8. Turn loop (schematic)

```text
listen -> speech detected -> silence for 800 ms -> transcribe
  empty transcript   -> listen
  approval is open   -> say "an approval waits for your click" -> listen
  otherwise          -> SendMessageAsync -> speak each complete sentence -> listen
speech detected while the page speaks -> clear the queue -> record   (server speech-to-text only)
```

An energy threshold with a noise floor detects speech. The browser echo cancellation stays on.
The server splits reply text into sentences, so unit tests can cover the splitter.
A transcript uses the same send method as typed text. It carries the same identity.

### D9. Browser sign-in for `reverse-proxy` mode

`/sign-in` accepts a pairing code and uses the existing `PairingActor`, rate limit, and failure lockout.
The daemon stores the new device token in one cookie: `__Host-netclaw-web`, with `HttpOnly`, `Secure`, and `SameSite=Strict`.
Each request looks up the token in `DeviceRegistry`, so a revoked device fails at once. No new store exists.

A new cookie scheme applies only to the web chat policy. The cookie gives no access to `/hub/session`, lifecycle, or pairing routes.
The scheme also checks `Origin` against `WebUi.PublicOrigin`. A header that is present must match. A POST and a WebSocket upgrade must have it.
An open page checks its device before each action and every 30 seconds.

Positive: `https://chat.example.com` with a paired cookie opens the page.
Negative: a page from `https://evil.example` opens a WebSocket with the cookie of the operator. The daemon answers 401.

Alternative: ASP.NET Core cookie tickets. Rejected: they need a second revocation check and hide the device identity.

### D10. Several daemons

The page talks to `IChatConnection`. `LocalChatConnection` uses D2. `RemoteChatConnection` uses `/hub/session` and `/api/sessions` of another daemon, the same contract as the CLI.

```jsonc
"WebUi": {
  "Enabled": true,
  "PublicOrigin": "https://chat.example.com",
  "Instances": { "homelab": { "Url": "https://netclaw.home.example" } }
}
```

`Instances` is a map, so `secrets.json` can supply `DeviceToken` for the same name. The circuit in the home daemon holds the token.
A remote URL must use HTTPS and must have a token. A loopback URL can use HTTP and can omit the token.
Each daemon keeps its own sessions, policy, and approvals. The home daemon relays text and stores nothing.

Alternatives:

- The browser connects to each daemon. Rejected: each daemon needs CORS, a wider Origin rule, and a token in the browser.
- A separate web process. Rejected: it needs its own authentication and a second release binary.

## Failure and Recovery

| Failure | Behavior |
| --- | --- |
| Circuit drops | Blazor reconnects. After expiry, a reload resumes the session from its URL. |
| Daemon restarts | The page reloads and resumes. The journal holds admitted input. |
| Admission is unconfirmed | The page says so and does not resend. |
| Other daemon is down | The page shows the state for that daemon. The other daemons stay available. |
| Device is revoked | The page closes the session connection and shows the sign-in link. |
| Speech server fails | HTTP 502, a visible error, and text chat continues. No provider change. |
| Audio playback is blocked | Voice mode starts from a click, which permits playback. |

The page writes no persistence record. Audio is never written to disk.

## Risks / Trade-offs

- [A script defect in the page holds Operator authority] → D5 has two barriers, and tests cover each one.
- [The home daemon holds tokens for other daemons] → `secrets.json` encrypts them, and each remote daemon can revoke its token.
- [Speaker audio triggers an interrupt] → Echo cancellation plus a higher threshold during speech. Headphones remove the problem.
- [Whisper can invent words for noise] → The detector drops utterances shorter than 300 ms.
- [The speech interfaces are experimental in Microsoft.Extensions.AI] → Two client registrations use them. An upgrade touches one file.
- [The base branch can change before merge] → The change touches channel configuration nowhere. A rebase stays small.

## Migration Plan

Both config sections are optional. An existing configuration keeps its behavior.
Rollback: set `WebUi.Enabled` to `false`, or remove both sections before a downgrade to an older schema.
