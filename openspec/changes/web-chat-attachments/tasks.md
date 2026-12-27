# Tasks

## 1. Configuration

- [x] 1.1 Add `AllowAttachments` with the default `true` to the link config and the schema, and test both
- [x] 1.2 Keep the value in `netclaw web join`, and show it in `join` and `status`

## 2. Daemon

- [x] 2.1 Add `SendFiles`, `ReadFile`, `ReadAttachment`, and the `Hello` value to the link contract
- [x] 2.2 Pull each file through `AttachmentIngressPipeline`, and refuse the message when one file is refused
- [x] 2.3 Admit text and files as one message through `SessionRegistry`
- [x] 2.4 Record the files of each chat, and check each read
- [x] 2.5 Test both directions on a real connection: limits, false size, broken transfer, cleanup, other paths, links, and the permission
- [x] 2.6 Extend the `web-link` mutation gate to the read check and the permission

## 3. Web server and page

- [x] 3.1 Give a file to the daemon only during its send, and test it on a real connection
- [x] 3.2 Add the attach button, drop, paste, the list of files, and the return of refused files
- [x] 3.3 Add the download button and the reason of a failure

## 4. Documents and proof

- [x] 4.1 Update the runbook, the configuration spec, PRD-009, `tool-authorization.md`, `TOOLING.md`, and the `netclaw-operations` skill
- [x] 4.2 Run the affected test projects, slopwatch, the header check, and the mutation gate
- [x] 4.3 Send and download a file in the browser with a real model
