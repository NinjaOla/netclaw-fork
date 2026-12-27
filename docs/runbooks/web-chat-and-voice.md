# Web chat and voice

The program `netclaw-web` serves the chat page. The daemon does not serve it. Each
daemon opens a connection to the web server, so a daemon needs no open port and
can stay in `local` exposure mode.

```text
browser -> authenticated proxy -> page listener   (HTTP)   \
                                                             netclaw-web
daemon  -> local IP address    -> daemon listener (HTTPS)  /
```

Caution: the page has no sign-in. A person who can open it has Operator authority
on each joined daemon. The authenticated proxy or the loopback address is the only
barrier.

## Install

A release that contains the web server has the archive
`netclaw-web-<version>-<rid>` on its GitHub page. Extract the file `netclaw-web` into
`~/netclaw-web/`. If your release does not have this archive, build the same file from
the source:

```bash
scripts/build/publish-binaries.sh --rid linux-x64 --component web
mkdir -p ~/netclaw-web && cp publish/web/netclaw-web ~/netclaw-web/
```

The file needs no .NET installation. The installer and `netclaw update` do not install
or update the web server. To update it, stop it, replace the file, and start it. To use
a container, see [Container](#container).

Create the data folder and its settings file:

```bash
mkdir -m 700 ~/.netclaw-web
cat > ~/.netclaw-web/netclaw-web.json <<'END'
{
  "DaemonListen": "https://10.0.0.5:5443"
}
END
~/netclaw-web/netclaw-web
```

`10.0.0.5` is the local IP address of the web server host. Open
`http://127.0.0.1:5280` on that host.

To change the name in the browser tab and in the sidebar, add `"Title": "My agents"` to the
file, and restart the server.

[The server settings](../spec/configuration.md#web-chat-server) lists each key. The
server stops at startup and names the key when a value is wrong.

Caution: keep the data folder. `daemon-listener.pem` is the identity of the
server. If it is lost, each daemon refuses the server and must join again.

### Container

Build the image from the source. A release that contains the web server also has it as
`ghcr.io/netclaw-dev/netclaw-web:<version>`.

```bash
IMAGE=web IMAGE_REPO=netclaw-web scripts/docker/build-image.sh dev
docker run -d --name netclaw-web --restart unless-stopped --network host \
  -v netclaw-web:/home/netclaw/.netclaw-web \
  -e NETCLAW_WEB_DaemonListen=https://10.0.0.5:5443 \
  netclaw-web:dev
```

The settings are the same as without a container. Give them as `NETCLAW_WEB_`
variables, or put `netclaw-web.json` in the volume.

- Keep the volume. It holds the certificate and the joined daemons.
- If you mount a folder of the host, its owner must be user ID 1654.
- Use `--network host` on Linux. With `-p`, Docker can replace the address of a client
  with the address of its own gateway.

Caution: do not put the address of the Docker gateway in `TrustedProxies`. Clients that
go around the proxy can then also have that address.

## Join a daemon

1. Select **Add a daemon** in the page. The page shows a command and a code. The
   code works one time, for 10 minutes.
2. Run the command on the host of the daemon:

   ```bash
   netclaw web join https://10.0.0.5:5443 --fingerprint <sha256>
   ```

3. Enter the code, a name for the daemon in the page, and a name for this web server on
   the daemon. Then answer the questions about approvals, configuration, and local chats.
4. Check the link:

   ```bash
   netclaw web status
   ```

A running daemon applies the join and connects. The daemon connects directly to the
address, and ignores a system proxy. The command checks the certificate before it
sends the code.

Caution: if you permit approvals, a person who can open the page can permit each
tool that needs consent. If you deny them, the daemon denies such a tool call at
once in a web chat. To change the answer, set `AllowApprovals` of the link in
`netclaw.json`, under `WebChannel.Links.<name>`.

## Send and download files

Select the paper clip, drop files on the page, or paste them. Remove a file from the list with its **×**. A message can
have files without a text.

- By default, a message can have 10 files, and each file can have 25 MiB. The daemon scans each file. To change
  the limits, set `Tools.AudienceProfiles.Personal.ChannelAttachments` in `netclaw.json` on the daemon.
- If the daemon refuses one file, it refuses the complete message. The page shows the reason and keeps your input.
- The agent finds the files in the `inbox` folder of the session. The model sees an image directly only when it
  accepts images.
- A file that the agent attaches has a **Download** button, up to 100 MiB. The button works while the chat is open.
  After you open the chat again, ask the agent to attach the file again.

A file passes through the web server, but the server does not write it to disk.

`AllowAttachments` of a link controls both directions. This permission is on by default, and the join does not ask for
it. To close it, set `WebChannel.Links.<name>.AllowAttachments` to `false` in `netclaw.json` on the daemon. If the page
has no paper clip, this value is `false`, or the daemon needs an update.

## Use several web servers

One daemon can join several web servers, for example one at home and one at work.
Run the join of each server on the daemon, and give each link its own name. Each link
has its own permissions, and a server that is down does not affect the others.

- A page shows only the chats that started in it. To show all local chats, set
  `AllowLocalChats` of the link to `true`.
- A page can answer only the approval prompts of its own chats.
- A new join to the same address replaces that link and keeps its name.

### Change the providers in a page

Caution: a person who controls the web server can then send all chats of this daemon to
another model server. That model can also use each tool that needs no approval.

1. On the daemon, set `AllowConfiguration` and `AllowProviders` of the link to `true` in
   `netclaw.json`, or answer `y` in the join.
2. In the page, open **Settings**, and then **Providers**.
3. Add a name, or change an entry. Select `ApiKey` as the auth method when you enter a key.
4. Save. The daemon restarts.

- The page shows only that a key is stored. No page can read it. A new key passes through
  the web server while you save it.
- A new address or type needs the key again, because the stored key must not go to another
  server. The daemon deletes the old key.
- A provider that a model uses cannot be removed.
- An OAuth sign-in and `VendorOptions` need `netclaw provider` on the daemon host.

### Change the host settings in a page

Caution: a person who controls the web server can then run commands on this host. An MCP
server is a command, and such a command can also change the links in `netclaw.json`.

`AllowHostSettings` of a link opens the settings that can give control of the host. It also
needs `AllowConfiguration`. It is off by default. The settings are:

- `Security`, `Tools`, `McpServers`, `Daemon`, `ExternalSkills`, `SkillFeeds`, `Notifications`,
  `Webhooks`, `Telemetry`, and `Workspaces`
- the tokens, addresses, direct messages, allowed users and channels, and audiences of Slack,
  Discord, and Mattermost

Some rules apply to these settings:

- A cleared list is saved as an empty list. For a list of allowed tools, this permits none. To
  remove the list, select **Use the default**.
- The page shows the names of stored headers and environment variables, and not their values.
- A new address of an MCP server, a skill feed, a webhook, or Mattermost needs a new key in
  the same save. The daemon deletes the old keys.
- The page cannot remove an MCP server. Set `Enabled` to off, or run `netclaw mcp remove <name>`
  on the daemon host. The command also deletes its tokens and saved approvals.
- If `Notifications.Webhooks` is a list, run `netclaw doctor --fix` on the host first.

Caution: a wrong `Daemon.Host`, `Daemon.Port`, or `Daemon.ExposureMode` can stop the daemon.
You must then correct `netclaw.json` on the host.

A page cannot show or change the links, and the agent cannot run `netclaw web join` or
`netclaw web leave`. To change the permissions of a link, join again on the daemon host, or
edit `netclaw.json` there. Thus a page cannot give itself a permission. This does not
limit a server with `AllowHostSettings`, because it can run commands on the host.

Caution: the links do not separate persons who do not trust each other. Each link has
Operator tools, and those tools can read files of other chats. Use a separate daemon
for each such person.

## Change the settings of a daemon

Caution: if you permit configuration, a person who can open the page can change the
open settings of the daemon. Each save restarts the daemon and closes its open chats.

1. Permit it in the join, or set `AllowConfiguration` of the link to `true` in
   `netclaw.json` on the daemon.
2. Select the daemon in the page, then **Settings**.
3. Change the values. An empty field removes the key, so the default applies.
4. Select **Save and restart the daemon**. The page shows the saved values when the
   daemon is online again.

The daemon checks the values before it writes `netclaw.json`. If it refuses one, it
saves nothing, and the page shows the reason. A save keeps all other keys, but it
removes the comments of the file.

The page shows only the settings that the link permits. Providers need `AllowProviders`, and
the settings with control of the host need `AllowHostSettings`. The links, OAuth tokens,
`VendorOptions`, and the old names of `Session.Tuning` do not show. No page can read a stored
secret. For a search backend, enter its address or key in the same save. A field is locked when an
environment variable or `secrets.json` supplies its value.

### Prompt files

**Settings** also shows the prompt files of the agent. A save applies to the next
message, without a restart.

| File | Content |
|---|---|
| `SOUL.md` | Personality, tone, and what the agent knows about you |
| `AGENTS.md` | Mission, workflows, and rules of this agent |
| `TOOLING.md` | The host, its programs, and how to use them |

Caution: each channel uses these files, not only the web chat. The built-in rules of
Netclaw and the tool permissions are not in them.

If `netclaw.json` has models in the old shape, with `Models.Main`, a change of the
models is refused. Run `netclaw model set` one time to convert them.

## Reverse proxy

The proxy must authenticate each user. In `netclaw-web.json`:

```json
{
  "Listen": "http://10.0.0.5:5280",
  "DaemonListen": "https://10.0.0.5:5443",
  "Access": {
    "Mode": "proxy",
    "PublicOrigin": "https://chat.example.com",
    "TrustedProxies": ["10.0.0.2"]
  }
}
```

`PublicOrigin` must be the exact address in the browser, without a path.
`TrustedProxies` has the address that the proxy connects from.

The proxy must do these two things:

- Keep the original `Host` header.
- Forward WebSocket upgrades.

Caddy does both by default. Add the authentication of your proxy to this example:

```text
chat.example.com {
    reverse_proxy 10.0.0.5:5280
}
```

For nginx, set the headers:

```nginx
location / {
    proxy_pass http://10.0.0.5:5280;
    proxy_http_version 1.1;
    proxy_set_header Host $host;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    proxy_read_timeout 1h;
    client_max_body_size 11m;
}
```

Do not publish port 5443 through the proxy. The daemons use it on the local network.

### Test the barrier

Run this command on a host that is not the proxy. It imitates a client that goes
around the proxy:

```bash
curl -s -o /dev/null -w '%{http_code}\n' -H 'Host: chat.example.com' http://10.0.0.5:5280/
```

The correct answer is `403`. If the answer is `200`, `TrustedProxies` has a range
that is too large. Also open the public address in a private browser window. The
proxy must ask for a sign-in before the page loads.

Block port 5280 in the firewall for all hosts except the proxy.

### Local network without a proxy

Caution: each client in `AllowedNetworks` gets Operator authority, without a sign-in and
without encryption. Name the smallest range that works, or single addresses.

```json
{
  "Listen": "http://10.0.0.5:5280",
  "DaemonListen": "https://10.0.0.5:5443",
  "Access": {
    "Mode": "trusted-network",
    "AllowedNetworks": ["10.0.0.0/24"]
  }
}
```

Open `http://10.0.0.5:5280`. A client outside the range gets `403`.

- To use a name in place of the IP address, set `PublicOrigin` to the exact address in the
  browser, for example `http://netclaw.lan:5280`.
- To use a proxy and also the local network, keep the settings of the proxy and add
  `AllowedNetworks`. The proxy keeps its public name, and a local client opens the IP address.
  Permit these clients in the firewall also.
- A request through a proxy that is not in `TrustedProxies` gets `403`.
- In a container, use `--network host`. With `-p`, all clients can have the address of the
  Docker gateway.
- A microphone does not work, because it needs HTTPS or a loopback address.

## Details

The page shows the reasoning, the tool calls, and the token figures of each
model call. **Details** in the header closes or opens all of them.

A chat that you open again shows its latest 50 stored tool calls, but not its
reasoning or figures. The daemon writes the reasoning only to the text log at
`~/.netclaw/sessions/<session>/logs/session.log`.

## Remove a daemon

- In the page: select the daemon, then **Remove**, and confirm. The connection
  closes at once, and the token does not work again. The daemon stops its attempts.
- On the daemon: run `netclaw web leave <name>`. The daemon closes the link and deletes its
  token. The page shows the daemon as offline until you remove it there.

If a web server is compromised, run `netclaw web leave <name>` on each daemon.

## Diagnose the link

`netclaw web status`, `netclaw status`, and `netclaw doctor` show each link by its name.

| State | Meaning | Action |
|---|---|---|
| `healthy` | The link is online. | |
| `connecting` | The first attempt runs. | Wait some seconds. |
| `disconnected` | The connection failed. The text gives the cause. | Start the web server, or correct the network. The daemon tries again, at most 60 seconds later. |
| `auth-failed` | The web server does not know the token. | Join again. |
| `unknown` | The daemon did not answer, or it did not apply the configuration. | Run `netclaw doctor`. |

The page answers 403 when the request did not come from a trusted proxy, or when
`Host` or `Origin` is not equal to `PublicOrigin`. If the page loads but does not
become active, the proxy does not forward WebSocket upgrades.

## Move from the page in the daemon

An earlier build of the daemon served the page itself. `netclaw doctor` warns when
`netclaw.json` still has its sections.

1. Install `netclaw-web`, and copy the `Voice` section to `netclaw-web.json`. Move
   its API keys too.
2. Remove `WebUi` and `Voice` from `netclaw.json` and from `secrets.json`.
3. Update each daemon, and join it.
4. Remove the old browser devices. `netclaw daemon devices` lists them, and
   `netclaw daemon devices revoke <name>` removes one. Do this on each daemon,
   because the old page also used a device token for each other daemon.

Your chats stay in the daemon. The new page lists them when `AllowLocalChats` of the
link is `true`.

## Voice

Select the speech input and the speech output independently:

| Provider | Where the speech work occurs | Interrupt by voice |
|---|---|---|
| `none` | Off | |
| `browser` | In the browser. Some browsers send the audio to their vendor. | No |
| `openai-compatible` | On a server that the web server calls | Yes |

The interrupt column applies to the speech input. A microphone needs HTTPS or
a loopback address.

### Self-hosted speech server

Speaches gives Whisper transcription and Piper speech in one container:

```bash
docker run -d --name speaches -p 127.0.0.1:8000:8000 \
  -v speaches-models:/home/ubuntu/.cache/huggingface/hub \
  ghcr.io/speaches-ai/speaches:latest-cpu
curl -X POST http://127.0.0.1:8000/v1/models/Systran/faster-whisper-tiny.en
curl -X POST http://127.0.0.1:8000/v1/models/speaches-ai/piper-en_US-amy-low
```

Put this section in `netclaw-web.json`, and restart the web server:

```json
{
  "Voice": {
    "SpeechToText": {
      "Provider": "openai-compatible",
      "Endpoint": "http://127.0.0.1:8000/v1",
      "ModelId": "Systran/faster-whisper-tiny.en"
    },
    "TextToSpeech": {
      "Provider": "openai-compatible",
      "Endpoint": "http://127.0.0.1:8000/v1",
      "ModelId": "speaches-ai/piper-en_US-amy-low",
      "VoiceId": "amy"
    }
  }
}
```

The tiny model is fast, but it makes more errors. Use a larger Whisper model if
the host has a GPU. For the OpenAI service, use `https://api.openai.com/v1`. Give
the keys to the web server in the environment variables
`NETCLAW_WEB_Voice__SpeechToText__ApiKey` and
`NETCLAW_WEB_Voice__TextToSpeech__ApiKey`. The browser never gets a key.

### Behavior

- A pause of 0.8 seconds ends an utterance.
- The page speaks each sentence when it is complete. It does not speak code.
- Speech cannot answer an approval prompt. The page asks for a click.
- A speech failure shows a message, and text chat continues.
- The web server does not write audio to disk, and the daemon gets only text.
