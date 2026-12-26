# Web chat and voice

> **Out of date.** The daemon does not serve the page now. The program
> `netclaw-web` does, and the daemon ignores `WebUi` and `Voice` in
> `netclaw.json`. Move `Voice` to `netclaw-web.json`, then remove both sections.
> See [the server settings](../spec/configuration.md#web-chat-server). Task 5.3 of
> the change `standalone-web-chat` rewrites this runbook. Until then, only the
> parts about Details and speech servers are correct.

The daemon can serve a chat page at `/`. The page is off by default, because
each user of the page has Operator authority.

## Local use

Add this to `~/.netclaw/config/netclaw.json`, and restart the daemon:

```json
{ "WebUi": { "Enabled": true } }
```

Open `http://127.0.0.1:5199`. The page works only on the daemon host.

## Details

The page shows the reasoning, the tool calls, and the token figures of each
model call. **Details** in the header closes or opens all of them.

A chat that you open again shows its latest 50 stored tool calls, but not its
reasoning or figures. The daemon writes the reasoning only to the text log at
`~/.netclaw/sessions/<session>/logs/session.log`.

## Reverse proxy

```json
{
  "Daemon": {
    "Host": "10.0.0.5",
    "ExposureMode": "reverse-proxy",
    "TrustedProxies": ["10.0.0.2"]
  },
  "WebUi": { "Enabled": true, "PublicOrigin": "https://chat.example.com" }
}
```

`Host` is an internal address of the daemon host. The daemon does not start with a
loopback address in this mode, also when the proxy runs on the same host.
`TrustedProxies` has the address that the proxy connects from. If the proxy runs
on the same host, this is normally the same address as `Host`.

Block the daemon port in the firewall for all other hosts.

`PublicOrigin` must be the exact address in the browser, without a path. The
proxy must forward WebSocket upgrades. Caddy does this by default:

```text
chat.example.com {
    reverse_proxy 10.0.0.5:5199
}
```

For nginx, set the upgrade headers:

```nginx
location / {
    proxy_pass http://10.0.0.5:5199;
    proxy_http_version 1.1;
    proxy_set_header Host $host;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    proxy_set_header X-Forwarded-For $remote_addr;
    proxy_set_header X-Forwarded-Proto $scheme;
    proxy_read_timeout 1h;
    client_max_body_size 11m;
}
```

To sign in:

1. Run `netclaw daemon pair` on the daemon host.
2. Open the page, and enter the code. The code is valid for five minutes.

The browser becomes a paired device. `netclaw daemon devices` lists it.
`netclaw daemon devices revoke <name>` removes it, and an open page closes in
30 seconds or less. **Sign out** in the page removes the device too.

The sign-in cookie is valid for the web chat only. It gives no access to the
session hub or to the lifecycle routes.

## Several daemons

One page can use several daemons. The home daemon connects to the other ones,
so the browser needs only one address and never gets a token.

```json
{
  "WebUi": {
    "Enabled": true,
    "Instances": { "lab": { "Url": "https://lab.example.com" } }
  }
}
```

A daemon that is not on loopback needs HTTPS and a device token. Do a pairing
exchange with that daemon, and put the token in `secrets.json`:

```json
{ "WebUi": { "Instances": { "lab": { "DeviceToken": "<token>" } } } }
```

Caution: a user of the home page also has Operator authority on each daemon in
this list.

## Voice

Select the speech input and the speech output independently:

| Provider | Where the speech work occurs | Interrupt by voice |
|---|---|---|
| `none` | Off | |
| `browser` | In the browser. Some browsers send the audio to their vendor. | No |
| `openai-compatible` | On a server that the daemon calls | Yes |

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
the host has a GPU. For the OpenAI service, use `https://api.openai.com/v1` and
put `Voice.SpeechToText.ApiKey` and `Voice.TextToSpeech.ApiKey` in `secrets.json`.

### Behavior

- A pause of 0.8 seconds ends an utterance.
- The page speaks each sentence when it is complete. It does not speak code.
- Speech cannot answer an approval prompt. The page asks for a click.
- A speech failure shows a message, and text chat continues.
- The daemon does not write audio to disk.
