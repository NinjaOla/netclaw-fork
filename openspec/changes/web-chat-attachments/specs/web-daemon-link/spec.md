# Spec Delta

## ADDED Requirements

### Requirement: Files from the page pass the channel attachment policy

The daemon SHALL apply the attachment policy of the Personal audience and the content scan to each file from a web server. It SHALL NOT trust the declared type or size. When it refuses one file, it SHALL refuse the message and SHALL keep no file of that message.

#### Scenario: File is too large

- **GIVEN** the limit is 25 MiB
- **WHEN** a message has one permitted file and one file of 30 MiB
- **THEN** the daemon refuses the message with the limit in the reason
- **AND** the inbox of the session has no file of that message

#### Scenario: False size

- **WHEN** a web server declares 1 KiB and sends more than the limit
- **THEN** the daemon stops at the limit and refuses the message

#### Scenario: Too many files

- **GIVEN** the limit is 10 files for each message
- **WHEN** a message has 11 files
- **THEN** the daemon refuses the message and reads no file

#### Scenario: Transfer breaks

- **WHEN** the browser closes during the transfer of a file
- **THEN** the session gets no message, and no part of the file stays on the daemon

### Requirement: A web server reads only files that the agent attached

The daemon SHALL give a web server only the content of files that it sent as output in an open chat of the same link. It SHALL refuse a file outside the session folder, a path through a link, and a file larger than 100 MiB.

#### Scenario: Attached file

- **GIVEN** the agent attached a file in an open chat
- **WHEN** the web server reads that file for that chat
- **THEN** the daemon returns the content

#### Scenario: Other path

- **WHEN** the web server asks for `secrets.json`, or for a file that the agent attached in another chat
- **THEN** the daemon refuses the read

#### Scenario: Replaced file

- **GIVEN** the agent attached a file, and a link to another file then replaced it
- **WHEN** the web server reads the file
- **THEN** the daemon refuses the read

### Requirement: Attachments need daemon permission

The daemon SHALL transfer files in both directions only when `AllowAttachments` of the link is `true`. The default SHALL be `true`. A join SHALL keep the value of an existing link.

#### Scenario: Attachments are off

- **GIVEN** `AllowAttachments` of the link is `false`
- **WHEN** the web server sends a message with files, or reads a file of the agent
- **THEN** the daemon refuses the call and names the setting
- **AND** a message without files continues to work

#### Scenario: Join again

- **GIVEN** `AllowAttachments` of the link is `false`
- **WHEN** the operator joins the same web server again
- **THEN** the value stays `false`

## MODIFIED Requirements

### Requirement: Link has a closed list of operations

The web server SHALL be able to list the chats that its link permits, and to open, send to, answer, and close a chat. With permission of the daemon, it SHALL also be able to send files, to read files that the agent attached, and to read and change the open settings. The link SHALL give no other access to the daemon.

#### Scenario: Remote channel session

- **GIVEN** the daemon has a Slack session, and `AllowLocalChats` is `true`
- **WHEN** the web server lists sessions or tries to open that Slack session
- **THEN** the list omits it and the daemon refuses to open it

#### Scenario: Unknown operation

- **WHEN** the web server calls an operation outside the list
- **THEN** the daemon performs no action
