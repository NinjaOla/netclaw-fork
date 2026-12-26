## Web Chat and Voice

The daemon can serve a chat page at its root address. It is off by default,
because the page has Operator authority.

### Turn it on

Set these keys in `~/.netclaw/config/netclaw.json`. Then restart the daemon.

```json
{ "WebUi": { "Enabled": true } }
```

In `local` exposure mode, open `http://127.0.0.1:5199` on the daemon host.

### Use a reverse proxy

1. Set `Daemon.ExposureMode` to `reverse-proxy`, and set `Daemon.TrustedProxies`.
   Set `Daemon.Host` to an internal address. A loopback address stops startup.
2. Set `WebUi.PublicOrigin` to the HTTPS origin, for example `https://chat.example.com`.
3. Configure the proxy to forward WebSocket upgrades and the original `Host` header.
4. Run `netclaw daemon pair` on the daemon host. Enter the code on the sign-in page.

Each browser is a paired device. Revoke it with
`netclaw daemon devices revoke <name>`. An open page closes in 30 seconds or less.
The page does not start in the Tailscale and Cloudflare exposure modes.

### Add another daemon

Add `WebUi.Instances.<name>.Url` in `netclaw.json`. For an address that is not
loopback, use HTTPS and put `WebUi.Instances.<name>.DeviceToken` in `secrets.json`.

### Voice

Set `Voice.SpeechToText.Provider` and `Voice.TextToSpeech.Provider`:

| Value | Meaning |
|---|---|
| `none` | Off. This is the default. |
| `browser` | The browser does the speech work. It can send audio to its vendor. |
| `openai-compatible` | The daemon calls a speech server. Set `Endpoint` and `ModelId`. |

A microphone needs HTTPS or a loopback address. Speech cannot answer an
approval prompt. The user must click the answer.

### Diagnose

| Symptom | Cause |
|---|---|
| Startup fails and names a `WebUi` or `Voice` key | Correct that key. Startup does not use a default for a bad value. |
| `/` returns 404 | `WebUi.Enabled` is false, or the daemon did not restart. |
| `/` returns 401 on the daemon host | The page address is not a loopback address. |
| The page loads but does not become active | The proxy does not forward WebSocket upgrades, or `PublicOrigin` is wrong. |
| "Speech recognition failed" or "Speech output failed" | The speech server failed. The daemon log has the cause. |
