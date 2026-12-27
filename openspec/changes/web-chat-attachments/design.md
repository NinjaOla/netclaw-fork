# Design

## Context

See `proposal.md` for the reason. These parts set the shape:

- `AttachmentIngressPipeline.IngestAsync` owns the policy, the scan, and the inbox write. Its caller supplies a delegate that downloads one file.
- `AttachFileTool` permits only authorized files. It copies a file from another folder into the session first.
- `WebLinkChats` sees each output before the web server gets it.
- The composer belongs to the script of the page, not to Blazor.

## Goals / Non-Goals

**Goals:** the same file rules as the other channels, no file on the disk of the web server, and no file read by a free path.

**Non-Goals:** no resume of a broken transfer, and no list of old files.

## Decisions

### D1. The daemon pulls each file

`SendFiles(chatId, text, attachments)` gives only the name, the type, and the size of each file. The daemon then reads the bytes from the web server.

```text
page           web server                       daemon
 | text, list ->|                                |
 |              | SendFiles(text, list) -------->| policy, declared size
 |              |<-------- ReadAttachment(id) ---|
 |<- open file -|                                |
 | bytes ------>| stream ----------------------->| staging -> scan -> inbox
 |              |                                | admission of the message
 |<-------------|<------------- result ----------|
```

- The pull is the download delegate of the pipeline. The daemon thus stops at its own limit, and a declared size is only a claim. A stream that ends at another size is refused.
- The web server gives a file only during the send that names it. That data is call-local.
- `SendMessage` does not change, so the contract version does not change.
- Rejected: an upload in parts from the web server. The daemon must then keep and clean the state of each upload.
- Rejected: a stream in the opposite direction for downloads. A slow page would hold the output of all chats on the link.

### D2. One refused file refuses the message

The other channels admit the text and post a notice. The web page can keep its input, so a complete refusal is better for the operator. The daemon deletes the files that this message already put into the inbox. It keeps them when the admission is unconfirmed.

- Positive: a text and two PDF files reach the session as one message.
- Negative: one file has 30 MiB. The session gets nothing. The page shows the limit and keeps the input.

### D3. A download names a file that the daemon sent

`WebLinkChats` records the path of each file output in its chat. The record is connection-local.

```text
mayRead(link, chat, path) = link.AllowAttachments
                            and path is in chat.sentFiles
                            and path is in the session folder, without a link
```

`ReadFile(chatId, path, offset)` returns at most 256 KiB, so a slow page holds nothing. The limit for one file is 100 MiB, because the browser keeps the file in memory.

- Positive: the agent attaches `report.pdf`, and the page of that chat reads it.
- Negative: the web server asks for `secrets.json`, or for a file of another chat. The daemon refuses both.
- Negative: a process replaces `report.pdf` with a link to `secrets.json`. The daemon refuses the read.

The browser saves a file and never opens it in the page. The content cannot run with the rights of the page.

### D4. `AllowAttachments` is on by default

The user selected this default. The other permissions of a link give new authority, and they stay off. A person with the page already has Operator tools, which can write and read files. The file rules of the audience still apply.

`netclaw web join` does not ask for the value, and it keeps the value of an existing link. `netclaw web status` shows it. The daemon decides on each call. The value in `Hello` only selects what the page shows. An older daemon does not send it, which reads as `false`.

## Risks / Trade-offs

- [An existing link gets the permission without a question] → `netclaw web status`, the runbook, and the skill show it. Set it to `false` to close both directions.
- [A file gives a prompt injection to the agent] → The same risk exists in the other channels. Tool consent does not change.
- [The download button fails after a reconnect] → The record ends with the connection. The page shows the reason, and the agent can attach the file again.

## Migration Plan

No step is necessary. To go back, install the earlier build and remove `AllowAttachments`, because the earlier schema does not know it.
