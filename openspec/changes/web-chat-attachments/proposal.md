# Proposal

## Why

Slack, Discord, and Mattermost users can send files to the agent and get files from it. A web chat user can send only text, and sees only the path of a file that the agent sends (PRD-009).

## What Changes

- The page gets an attach button. It also accepts dropped and pasted files. A message can have files without text.
- The daemon passes each file through the attachment pipeline of the other channels. The policy, the content scan, and the limits of the Personal audience apply.
- The daemon refuses the complete message when it refuses one file. The page then keeps the text and the files.
- The page gets a download button for each file that the agent attaches in an open chat.
- **New setting:** `AllowAttachments` for each link. It controls both directions. The default is `true`. Only the host can change it.

**In scope for MVP:** both directions, for the web chat only.

**Out of scope:** files in the terminal chat, a preview of a file in the page, and downloads after a chat is opened again.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `web-chat`: files in a message, and downloads.
- `web-daemon-link`: two new operations and one new permission.

The changes `standalone-web-chat`, `web-daemon-configuration`, and `multiple-web-links` add these capabilities. Archive them first, in that order.

## Impact

- **Security:** the web server can put files into the inbox of its own chats. It can read only files that the agent attached in an open chat of the same link. The default is on, so an existing link gets this permission with the update.
- **Operation:** a file passes through the web server, which writes nothing to disk. The daemon needs no new port. An older daemon works, and the page then shows no attach button.
- **Code:** the link contract, `Netclaw.Daemon/WebLink`, `SessionRegistry`, `Netclaw.Channels`, `Netclaw.Web`, `netclaw web`, and the v1 schema.
