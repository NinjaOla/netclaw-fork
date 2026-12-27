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
3. The command asks for the code, a name for the daemon, a name for this link, if the
   page can answer approvals, if it can change settings, and if it shows all local chats.

A running daemon applies the change. Do not edit the `WebChannel` keys to make a
join, because the web server must issue the token.

`netclaw web status` shows each link. `netclaw web leave <name>` closes one link and
deletes its token.

A daemon can have several links, one for each web server. They are in `netclaw.json`
under `WebChannel.Links.<name>`. A new join adds a link. A join to the same address
replaces its link.

### Approvals

`AllowApprovals` of a link is false by default. A web chat then
denies each tool call that needs consent, without a prompt. Do not turn it on
unless the user asks for it.

### Settings of the daemon

`AllowConfiguration` of a link is false by default. With `true`, the
user can change open settings of this daemon under "Settings" in the page. Do not
turn it on unless the user asks for it. Each save restarts the daemon.

"Settings" also shows `SOUL.md`, `AGENTS.md`, and `TOOLING.md`. A save of one of these
applies to the next turn, without a restart.

The page can set the search backend, its address, and its key. It never shows a stored
secret. The `WebChannel` keys do not show. The user must change those on the daemon host.

### Providers

`AllowProviders` of a link is false by default. With it and `AllowConfiguration`, the user
can change providers and set API keys under "Settings". The page cannot read a stored key,
and a new address needs the key again. Do not turn it on unless the user asks for it.

### Host settings

`AllowHostSettings` of a link is false by default. With it and `AllowConfiguration`, the user
can change security, tools, MCP servers, skill sources, exposure, webhooks, and the tokens and
access lists of the channels under "Settings". A person who controls the web server can then
run commands on this host. Do not turn it on unless the user asks for it.

The page cannot remove an MCP server. Give the user the command `netclaw mcp remove <name>`.

### Change a link

Only the user can change a link, on the daemon host. Hard deny refuses `netclaw web join`
and `netclaw web leave` in a session. Give the user the command to run in a terminal.

### Chats

A page shows only the chats that started through its link. With `AllowLocalChats` of
the link, it shows all local chats, also those of the terminal and of other links. Do
not turn it on unless the user asks for it.

### Files

`AllowAttachments` of a link is true by default. The user can then send files from the page. They
are in the `inbox` folder of the session. To give a file to the user, use `attach_file`. The page
shows a download button while the chat is open. If the user opened the chat again, attach the file
again. The user can set the value to false on the daemon host to close both directions.

### Settings of the web server

The web server reads `netclaw-web.json` in its own data folder, `~/.netclaw-web`,
on its own host. It does not read `netclaw.json`. `netclaw update` does not update the
web server.

| Key | Meaning |
|---|---|
| `Title` | The name in the browser tab and at the top of the sidebar. Default `Netclaw`. |
| `Listen` | The page listener, HTTP. Default `http://127.0.0.1:5280`. |
| `DaemonListen` | The daemon listener, HTTPS, for example `https://10.0.0.5:5443`. Without it, no daemon can join. |
| `Access.Mode` | `loopback` (default), `proxy`, or `trusted-network`. |
| `Access.PublicOrigin` | The exact origin in the browser. Required for `proxy`. |
| `Access.TrustedProxies` | The addresses of the authenticated proxy. Required for `proxy`. |
| `Access.AllowedNetworks` | The addresses or CIDR ranges of clients that open the IP address of the server directly. They have Operator authority without a sign-in. Required for `trusted-network`, optional for `proxy`. |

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

`netclaw status` shows each link as the connector `web-link:<name>`.

| Symptom | Cause |
|---|---|
| `web-link` is `auth-failed` | The daemon was removed in the page. Join again, or run `netclaw web leave <name>`. |
| `web-link` is `disconnected` | The web server is down or not reachable. The daemon tries again by itself. |
| The reason names another certificate fingerprint | The server has a new certificate, or another host answers. Check this with the user before a new join. |
| A tool is denied in a web chat with no prompt | `AllowApprovals` of the link is false. |
| The page shows no settings of a daemon | `AllowConfiguration` of the link is false, or the daemon needs an update. |
| The page does not show a chat of the terminal or of another page | `AllowLocalChats` of the link is false. |
| An error names `WebChannel.Links.<name>` | The link has the shape of an earlier build. The user removes `WebChannel` from `netclaw.json` and `secrets.json`, and joins again. |
| The page has no paper clip | `AllowAttachments` of the link is false, or the daemon needs an update. |
| The page refuses a message with files | The page shows the reason. The limits are in `Tools.AudienceProfiles.Personal.ChannelAttachments`. |
| The page locks a setting | An environment variable or `secrets.json` supplies the value. |
| The page returns 403 | The request did not come from a trusted proxy, or `Host` is not equal to `PublicOrigin`. |
| The page loads but does not become active | The proxy does not forward WebSocket upgrades. |
| `netclaw doctor` warns about `WebUi` or `Voice` | These sections of an earlier build have no effect. Copy `Voice` to `netclaw-web.json`, then remove both. |
| "Speech recognition failed" or "Speech output failed" | The speech server failed. The log of the web server has the cause. |
