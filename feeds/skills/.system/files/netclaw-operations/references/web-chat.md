## Web Chat and Voice

The separate program `netclaw-web` serves the chat page. The daemon does not serve
it. The daemon opens the connection to the web server, so it needs no open port.
The link is off by default, because the page has Operator authority.

### Join this daemon

The user must do the join, because the command asks for a one-time code:

1. The user selects "Add a daemon" in the page. The page shows the complete command
   and the code. The code is valid for 10 minutes.
2. The user runs the command in a terminal on the daemon host:
   `netclaw web join <https-url> --fingerprint <sha256>`
3. The command asks for the code, a name, and if the page can answer approvals.

A running daemon applies the change. Do not edit the `WebChannel` keys to make a
join, because the web server must issue the token.

`netclaw web status` shows the link. `netclaw web leave` closes the link and
deletes the token.

### Approvals

`WebChannel.AllowApprovals` in `netclaw.json` is false by default. A web chat then
denies each tool call that needs consent, without a prompt. Do not turn it on
unless the user asks for it.

### Settings of the web server

The web server reads `netclaw-web.json` in its own data folder, `~/.netclaw-web`,
on its own host. It does not read `netclaw.json`. `netclaw update` does not update the
web server.

| Key | Meaning |
|---|---|
| `Listen` | The page listener, HTTP. Default `http://127.0.0.1:5280`. |
| `DaemonListen` | The daemon listener, HTTPS, for example `https://10.0.0.5:5443`. Without it, no daemon can join. |
| `Access.Mode` | `loopback` (default), `proxy`, or `trusted-network`. |
| `Access.PublicOrigin` | The exact origin in the browser. Required for the last two modes. |
| `Access.TrustedProxies` | The addresses of the authenticated proxy. Required for `proxy`. |

The page has no sign-in. Behind a proxy, the proxy must authenticate each user. It
must also keep the `Host` header and forward WebSocket upgrades. Daemons connect to
`DaemonListen` directly, not through the proxy.

### Voice

Set `Voice.SpeechToText.Provider` and `Voice.TextToSpeech.Provider` in
`netclaw-web.json`:

| Value | Meaning |
|---|---|
| `none` | Off. This is the default. |
| `browser` | The browser does the speech work. It can send audio to its vendor. |
| `openai-compatible` | The web server calls a speech server. Set `Endpoint` and `ModelId`. |

A microphone needs HTTPS or a loopback address. Speech cannot answer an
approval prompt. The user must click the answer.

### Diagnose

`netclaw status` shows the link as the connector `web-link`.

| Symptom | Cause |
|---|---|
| `web-link` is `auth-failed` | The daemon was removed in the page. Join again, or run `netclaw web leave`. |
| `web-link` is `disconnected` | The web server is down or not reachable. The daemon tries again by itself. |
| The reason names another certificate fingerprint | The server has a new certificate, or another host answers. Check this with the user before a new join. |
| A tool is denied in a web chat with no prompt | `WebChannel.AllowApprovals` is false. |
| The page returns 403 | The request did not come from a trusted proxy, or `Host` is not equal to `PublicOrigin`. |
| The page loads but does not become active | The proxy does not forward WebSocket upgrades. |
| `netclaw doctor` warns about `WebUi` or `Voice` | These sections of an earlier build have no effect. Copy `Voice` to `netclaw-web.json`, then remove both. |
| "Speech recognition failed" or "Speech output failed" | The speech server failed. The log of the web server has the cause. |
