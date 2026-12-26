# Spec Delta

## Purpose

Defines how a daemon connects outbound to the web chat server, what that server can ask the daemon to do, and how the operator ends the link.

## ADDED Requirements

### Requirement: Daemon opens the connection

The daemon SHALL open the connection to the web server. The link SHALL work in `local` exposure mode without a new listening port. The link SHALL be off by default.

#### Scenario: Local daemon

- **GIVEN** a joined daemon in `local` exposure mode
- **WHEN** the daemon starts
- **THEN** the page shows it as online
- **AND** the daemon listens only on loopback

#### Scenario: Default configuration

- **GIVEN** a configuration without a `WebChannel` section
- **WHEN** the daemon starts
- **THEN** it opens no connection to a web server

### Requirement: One-time enrollment

A daemon SHALL join with a one-time code from the page. The code SHALL expire after 10 minutes. The web server SHALL limit wrong codes from one address.

#### Scenario: Valid code

- **GIVEN** the page shows a new code
- **WHEN** the operator runs `netclaw web join` with the code and a name
- **THEN** the daemon gets its own token and the page shows it by that name

#### Scenario: Used code

- **GIVEN** a code that a daemon used
- **WHEN** another daemon submits it
- **THEN** the web server refuses it and issues no token

#### Scenario: Name is in use

- **GIVEN** an enrolled daemon with the name `homelab`
- **WHEN** another daemon joins as `homelab`
- **THEN** the web server refuses the name and keeps the first daemon

### Requirement: Link credentials are protected

The link SHALL use HTTPS. The web server SHALL store only a hash of the token. The browser SHALL NOT receive a token.

#### Scenario: Plain HTTP to another host

- **WHEN** the operator runs `netclaw web join http://10.0.0.8:8080`
- **THEN** the command fails before it sends the code and writes no configuration

#### Scenario: Unsafe configured URL

- **GIVEN** `WebChannel.Url` is `http://10.0.0.8:8080`
- **WHEN** the daemon starts
- **THEN** startup fails and the error names `WebChannel.Url`

### Requirement: Daemon pins the web server certificate

The daemon SHALL connect only to a server that presents the certificate with the configured fingerprint. It SHALL check this before it sends a code or a token.

#### Scenario: Matching certificate

- **GIVEN** the web server uses its own self-signed certificate
- **WHEN** a daemon with the fingerprint of that certificate connects on a local IP address
- **THEN** the link opens

#### Scenario: Other certificate

- **WHEN** another host answers with a different certificate
- **THEN** the daemon closes the connection, sends no token, and reports the reason

### Requirement: Link has a closed list of operations

The web server SHALL be able to list local chat sessions, and to open, send to, answer, and close a chat. The link SHALL give no other access to the daemon.

#### Scenario: Remote channel session

- **GIVEN** the daemon has a Slack session
- **WHEN** the web server lists sessions or tries to open that Slack session
- **THEN** the list omits it and the daemon refuses to open it

#### Scenario: Unknown operation

- **WHEN** the web server calls an operation outside the list
- **THEN** the daemon performs no action

### Requirement: Daemon decides the web identity

The daemon SHALL assign the identity of each web message. That identity SHALL differ from the local process identity. The link SHALL give the web server no way to select an audience or a principal.

#### Scenario: Audit of a web message

- **WHEN** the operator sends a message from the page
- **THEN** the session records the sender as `web-link` with verified transport

### Requirement: Approvals from the page need daemon permission

The daemon SHALL accept an approval answer from the link only when `WebChannel.AllowApprovals` is `true`. The default SHALL be `false`.

#### Scenario: Permitted approval

- **GIVEN** `WebChannel.AllowApprovals` is `true` and a tool call waits for consent
- **WHEN** the operator selects an option in the page
- **THEN** the session gets that answer

#### Scenario: Approval is off

- **GIVEN** `WebChannel.AllowApprovals` is `false`
- **WHEN** a tool call in a web chat needs consent
- **THEN** the daemon denies the call and the tool does not run
- **AND** the page names the setting

#### Scenario: Forged answer

- **GIVEN** `WebChannel.AllowApprovals` is `false`
- **WHEN** the web server sends an approval answer
- **THEN** the daemon refuses it and the tool does not run

### Requirement: Link recovers after a failure

After a lost connection, the daemon SHALL connect again with increasing delays. It SHALL close the web chats of the lost connection. The page SHALL NOT resend an unconfirmed message.

#### Scenario: Connection lost during a send

- **WHEN** the link drops before the daemon confirms a message
- **THEN** the page shows that delivery is unconfirmed and does not send the message again

#### Scenario: Web server returns

- **GIVEN** the web server was down
- **WHEN** it starts again
- **THEN** the daemon connects without an operator action

### Requirement: Incompatible versions are refused

The web server SHALL refuse a daemon with an unknown contract version. The page SHALL show the reason.

#### Scenario: Old daemon

- **WHEN** a daemon with an unsupported contract version connects
- **THEN** the web server opens no chat on it and the page shows that it needs an update

### Requirement: Either side can end the link

The operator SHALL be able to remove a daemon in the page, and to leave the web server on the daemon. A removed daemon SHALL lose its connection immediately.

#### Scenario: Remove in the page

- **GIVEN** a connected daemon
- **WHEN** the operator removes it in the page
- **THEN** its connection closes and its token no longer works
- **AND** the daemon reports the refused link and stops its attempts

#### Scenario: Leave on the daemon

- **WHEN** the operator runs `netclaw web leave`
- **THEN** the daemon closes the link and deletes its token

### Requirement: Daemons are isolated

Each message and approval SHALL go only to the daemon that owns the session. An offline daemon SHALL NOT affect the use of another daemon.

#### Scenario: One daemon is offline

- **GIVEN** two joined daemons, and one is stopped
- **WHEN** the operator uses the page
- **THEN** the page shows the stopped daemon as offline
- **AND** chats on the other daemon continue

### Requirement: Link state is visible on the daemon

`netclaw status` SHALL show the state of the link. `netclaw doctor` SHALL report an invalid or refused link.

#### Scenario: Refused token

- **GIVEN** the operator removed the daemon in the page
- **WHEN** the operator runs `netclaw doctor` on the daemon
- **THEN** it reports the refused link and names `netclaw web join`
