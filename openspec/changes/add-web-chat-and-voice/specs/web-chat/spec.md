# Spec Delta

## Purpose

Defines the local browser chat page: who can open it, how it joins sessions, and how it shows model output safely.

## ADDED Requirements

### Requirement: Web chat is off by default

The daemon SHALL serve the web chat only when `WebUi.Enabled` is `true`. The default SHALL be `false`.

#### Scenario: Default configuration

- **GIVEN** a configuration without a `WebUi` section
- **WHEN** a browser requests `/`
- **THEN** the daemon answers HTTP 404

#### Scenario: Enabled configuration

- **GIVEN** `WebUi.Enabled` is `true` and the exposure mode is `local`
- **WHEN** a browser on the daemon host requests `/`
- **THEN** the daemon returns the chat page

### Requirement: Web chat supports two exposure modes

The web chat SHALL support the `local` and `reverse-proxy` exposure modes. Startup SHALL fail when `WebUi.Enabled` is `true` in another mode. The error SHALL name both settings.

#### Scenario: Tunnel mode

- **GIVEN** `WebUi.Enabled` is `true` and `Daemon.ExposureMode` is `tailscale-funnel`
- **WHEN** the daemon starts
- **THEN** startup fails and the error names `WebUi.Enabled` and `Daemon.ExposureMode`

### Requirement: Local mode requires the local Operator identity

In `local` mode, the page and its real-time connection SHALL require the loopback identity. A request that the loopback Host and Origin rule refuses SHALL get HTTP 401.

#### Scenario: Same-origin page

- **GIVEN** a browser opens `http://localhost:5199/`
- **WHEN** the page opens its real-time connection
- **THEN** the daemon accepts the connection as the local Operator

#### Scenario: Foreign origin

- **GIVEN** a page from `http://evil.example` runs in the browser of the operator
- **WHEN** it tries to open the real-time connection
- **THEN** the daemon answers HTTP 401 and creates no session

### Requirement: Web chat uses the shared admission path

A web chat message SHALL pass the same attachment, identity, and ingress checks as a terminal chat message.

#### Scenario: Admitted message

- **GIVEN** the page is attached to a session
- **WHEN** the operator sends a message
- **THEN** the page confirms the message only after the session admits it

#### Scenario: Closed ingress

- **GIVEN** the daemon drains sessions for a restart
- **WHEN** the operator sends a message
- **THEN** the page shows the reason and keeps the text in the input box

#### Scenario: Unconfirmed admission

- **GIVEN** the daemon cannot confirm admission of a message
- **WHEN** the wait ends
- **THEN** the page tells the operator that delivery is unconfirmed
- **AND** the page does not send the message again

### Requirement: Session list and resume

The page SHALL list recent local chat sessions and SHALL resume a selected session with its recent messages.

#### Scenario: Resume a session

- **GIVEN** a terminal chat session with prior turns
- **WHEN** the operator selects it in the list
- **THEN** the page shows its title and recent messages
- **AND** the next message continues that session

#### Scenario: Session is open in another page

- **GIVEN** a session is open in one page
- **WHEN** the operator opens the same session in a second page
- **THEN** the second page shows the recent messages and receives new output
- **AND** a message from the first page is refused with a visible reason

#### Scenario: Remote channel sessions

- **GIVEN** the catalog contains a Slack session
- **WHEN** the page shows the list
- **THEN** the Slack session is absent

### Requirement: Live turn display

The page SHALL show reply text while it streams. It SHALL also show tool activity, errors, and the end of the turn.

#### Scenario: Streamed reply

- **WHEN** the model streams a reply
- **THEN** the page adds text before the turn completes
- **AND** the final text appears one time

#### Scenario: Failed turn

- **WHEN** a turn ends with an error
- **THEN** the page shows the error and accepts new input

### Requirement: Approval prompts in the page

The page SHALL show each approval prompt with the options that the daemon supplies. Only a click or a key press on an option SHALL answer it.

#### Scenario: Operator approves

- **GIVEN** a tool call waits for consent
- **WHEN** the operator selects an option
- **THEN** the page sends that option for that call and closes the prompt after the daemon confirms

#### Scenario: Prompt withdrawn

- **WHEN** the daemon withdraws a prompt
- **THEN** the page removes its options and shows that the prompt closed

### Requirement: Model text is untrusted content

The page SHALL display model text without script execution, raw HTML, or automatic remote requests.

#### Scenario: Script in a reply

- **WHEN** a reply contains `<script>` or a `javascript:` link
- **THEN** the page shows inert text and runs no script

#### Scenario: Remote image in a reply

- **WHEN** a reply contains a Markdown image with a remote address
- **THEN** the browser sends no request to that address

#### Scenario: Ordinary link

- **WHEN** a reply contains an `https` link
- **THEN** the page shows a link that opens in a new tab

### Requirement: Web chat ships in the single daemon binary

The released daemon binary SHALL serve the complete page without other files.

#### Scenario: Copied binary

- **GIVEN** only the published `netclawd` file is on a host
- **WHEN** the operator enables the web chat and opens the page
- **THEN** all scripts and styles load from the daemon
