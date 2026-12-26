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

3. Enter the code, a name for the daemon, and the answer about approvals.
4. Check the link:

   ```bash
   netclaw web status
   ```

A running daemon applies the join and connects. The daemon connects directly to the
address, and ignores a system proxy. The command checks the certificate before it
sends the code.

Caution: if you permit approvals, a person who can open the page can permit each
tool that needs consent. If you deny them, the daemon denies such a tool call at
once in a web chat. To change the answer, set `WebChannel.AllowApprovals` in
`netclaw.json`.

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

Set `Access.Mode` to `trusted-network`, and set `PublicOrigin` to the address in the
browser, for example `http://10.0.0.5:5280`. Each client that can reach the port then
has Operator authority. A microphone does not work, because it needs HTTPS or a
loopback address.

## Details

The page shows the reasoning, the tool calls, and the token figures of each
model call. **Details** in the header closes or opens all of them.

A chat that you open again shows its latest 50 stored tool calls, but not its
reasoning or figures. The daemon writes the reasoning only to the text log at
`~/.netclaw/sessions/<session>/logs/session.log`.

## Remove a daemon

- In the page: select the daemon, then **Remove**, and confirm. The connection
  closes at once, and the token does not work again. The daemon stops its attempts.
- On the daemon: run `netclaw web leave`. The daemon closes the link and deletes its
  token. The page shows the daemon as offline until you remove it there.

If a web server is compromised, run `netclaw web leave` on each daemon.

## Diagnose the link

`netclaw web status`, `netclaw status`, and `netclaw doctor` show the link.

| State | Meaning | Action |
|---|---|---|
| `healthy` | The link is online. | |
| `connecting` | The first attempt runs. | Wait some seconds. |
| `disconnected` | The connection failed. The text gives the cause. | Start the web server, or correct the network. The daemon tries again, at most 60 seconds later. |
| `auth-failed` | The web server does not know the token. | Join again. |
| `disabled` | The daemon has no link, or it did not apply the configuration. | Run `netclaw doctor`. |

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

Your chats stay in the daemon, and the new page lists them.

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
