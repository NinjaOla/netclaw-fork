# Spec Delta

## ADDED Requirements

### Requirement: A daemon can have several named links

The daemon SHALL connect to each enabled link in `WebChannel.Links`. Each link SHALL have its own URL, certificate fingerprint, token, and permissions. A failure of one link SHALL NOT affect another link.

#### Scenario: Two web servers

- **GIVEN** the links `home` and `work`
- **WHEN** the daemon starts
- **THEN** both pages show it as online

#### Scenario: One link is refused

- **GIVEN** the links `home` and `work` are online
- **WHEN** the operator removes the daemon in the page of `work`
- **THEN** the link `work` stops and chats of `home` continue

#### Scenario: Join of a second server

- **GIVEN** the link `home`
- **WHEN** the operator joins another web server with the link name `work`
- **THEN** the daemon keeps `home` and adds `work`

#### Scenario: Link name is in use

- **GIVEN** the link `home` to one web server
- **WHEN** the operator joins another web server with the link name `home`
- **THEN** the command fails before it sends the code and changes no file

#### Scenario: Configuration without a link name

- **GIVEN** `WebChannel.Url` holds a link without a name
- **WHEN** the daemon starts
- **THEN** startup fails and the error names `WebChannel.Links`

### Requirement: A web server sees only its own chats by default

The daemon SHALL list and open only chats that started through the same link, unless `AllowLocalChats` of that link is `true`. The default SHALL be `false`. `netclaw web join` SHALL ask for the value.

#### Scenario: Chat of another link

- **GIVEN** a chat that started through `home`, and `AllowLocalChats` of `work` is `false`
- **WHEN** the web server of `work` lists chats or tries to open that chat
- **THEN** the list omits it and the daemon refuses to open it

#### Scenario: Shared chats

- **GIVEN** `AllowLocalChats` of `home` is `true`
- **WHEN** the web server of `home` lists chats
- **THEN** the list has the chats of the terminal and of each link

### Requirement: Only the host changes a link

The daemon SHALL refuse each change of `WebChannel` from a web server, whatever the permissions of the link are. The page SHALL offer no such change.

#### Scenario: Breached web server with permission for settings

- **GIVEN** `AllowConfiguration` of `home` is `true` and `AllowApprovals` is `false`
- **WHEN** the web server of `home` sends `AllowApprovals` as `true`
- **THEN** the daemon refuses the complete save and writes no file

#### Scenario: Change on the host

- **WHEN** the operator joins again on the host and permits approvals
- **THEN** the daemon uses the new permission after its restart

## MODIFIED Requirements

### Requirement: Link credentials are protected

The link SHALL use HTTPS. The web server SHALL store only a hash of the token. The browser SHALL NOT receive a token.

#### Scenario: Plain HTTP to another host

- **WHEN** the operator runs `netclaw web join http://10.0.0.8:8080`
- **THEN** the command fails before it sends the code and writes no configuration

#### Scenario: Unsafe configured URL

- **GIVEN** `WebChannel.Links.home.Url` is `http://10.0.0.8:8080`
- **WHEN** the daemon starts
- **THEN** startup fails and the error names `WebChannel.Links.home.Url`

### Requirement: Link has a closed list of operations

The web server SHALL be able to list the chats that its link permits, and to open, send to, answer, and close a chat. With permission of the daemon, it SHALL also be able to read and change the open settings. The link SHALL give no other access to the daemon.

#### Scenario: Remote channel session

- **GIVEN** the daemon has a Slack session, and `AllowLocalChats` is `true`
- **WHEN** the web server lists sessions or tries to open that Slack session
- **THEN** the list omits it and the daemon refuses to open it

#### Scenario: Unknown operation

- **WHEN** the web server calls an operation outside the list
- **THEN** the daemon performs no action

### Requirement: Daemon decides the web identity

The daemon SHALL assign the identity of each web message from the name of the link. That identity SHALL differ from the local process identity and from each other link. The link SHALL give the web server no way to select a sender, an audience, or a principal.

#### Scenario: Audit of a web message

- **WHEN** the operator sends a message from the page of the link `home`
- **THEN** the session records the sender as `web-link/home` with verified transport

### Requirement: Approvals from the page need daemon permission

The daemon SHALL accept an approval answer from a link only when `AllowApprovals` of that link is `true`. The default SHALL be `false`. An answer SHALL count only for a prompt of the same link.

#### Scenario: Permitted approval

- **GIVEN** `AllowApprovals` of the link is `true` and a tool call waits for consent
- **WHEN** the operator selects an option in the page
- **THEN** the session gets that answer

#### Scenario: Approval is off

- **GIVEN** `AllowApprovals` of the link is `false`
- **WHEN** a tool call in a web chat needs consent
- **THEN** the daemon denies the call and the tool does not run
- **AND** the page names the setting

#### Scenario: Forged answer

- **GIVEN** `AllowApprovals` of the link is `false`
- **WHEN** the web server sends an approval answer
- **THEN** the daemon refuses it and the tool does not run

#### Scenario: Prompt of another link

- **GIVEN** `home` has `AllowApprovals` and `AllowLocalChats`, and a turn of `work` waits for consent
- **WHEN** the web server of `home` sends an approval answer
- **THEN** the session rejects it and the tool does not run

### Requirement: Either side can end the link

The operator SHALL be able to remove a daemon in the page, and to leave one web server on the daemon. A removed daemon SHALL lose its connection immediately.

#### Scenario: Remove in the page

- **GIVEN** a connected daemon
- **WHEN** the operator removes it in the page
- **THEN** its connection closes and its token no longer works
- **AND** the daemon reports the refused link and stops its attempts

#### Scenario: Leave on the daemon

- **GIVEN** the links `home` and `work`
- **WHEN** the operator runs `netclaw web leave work`
- **THEN** the daemon closes that link, deletes its token, and keeps `home`

#### Scenario: Leave without a name

- **GIVEN** the links `home` and `work`
- **WHEN** the operator runs `netclaw web leave`
- **THEN** the command changes nothing and lists the names

### Requirement: Link state is visible on the daemon

`netclaw status` SHALL show the state of each link. `netclaw doctor` SHALL report each invalid or refused link by its name.

#### Scenario: Refused token

- **GIVEN** the operator removed the daemon in the page of `work`
- **WHEN** the operator runs `netclaw doctor` on the daemon
- **THEN** it reports the refused link `work` and names `netclaw web join`
