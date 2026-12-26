# Spec Delta

## MODIFIED Requirements

### Requirement: Link has a closed list of operations

The web server SHALL be able to list local chat sessions, and to open, send to, answer, and close a chat. With permission of the daemon, it SHALL also be able to read and change the open settings. The link SHALL give no other access to the daemon.

#### Scenario: Remote channel session

- **GIVEN** the daemon has a Slack session
- **WHEN** the web server lists sessions or tries to open that Slack session
- **THEN** the list omits it and the daemon refuses to open it

#### Scenario: Unknown operation

- **WHEN** the web server calls an operation outside the list
- **THEN** the daemon performs no action
