# Spec Delta

## Purpose

Defines how one web chat page works with several Netclaw daemons that the operator configures.

## ADDED Requirements

### Requirement: Operator configures the daemons

The page SHALL offer the home daemon and each daemon in `WebUi.Instances`. It SHALL NOT accept a daemon address from the browser.

#### Scenario: Two daemons

- **GIVEN** `WebUi.Instances` contains `homelab`
- **WHEN** the page loads
- **THEN** the operator can select the home daemon or `homelab`

#### Scenario: Unknown name in the page address

- **WHEN** the page address names a daemon that is not configured
- **THEN** the page shows an error and opens no connection

### Requirement: Remote connection is protected

Startup SHALL fail for a remote daemon URL that does not use HTTPS or has no device token. A loopback URL can use HTTP without a token.

#### Scenario: Plain HTTP to a remote host

- **GIVEN** an instance URL of `http://10.0.0.8:5199`
- **WHEN** the home daemon starts
- **THEN** startup fails and the error names the instance

### Requirement: Tokens stay in the home daemon

The browser SHALL NOT receive the device token of another daemon.

#### Scenario: Inspect browser traffic

- **WHEN** the operator uses a remote daemon in the page
- **THEN** no response to the browser contains its device token

### Requirement: Sessions belong to one daemon

The page SHALL show the sessions of the selected daemon only. Each message and approval SHALL go to the daemon that owns the session.

#### Scenario: Change the daemon

- **GIVEN** a session on the home daemon is open
- **WHEN** the operator selects `homelab`
- **THEN** the page leaves that session and lists the sessions of `homelab`
- **AND** the next message goes to `homelab` only

### Requirement: Daemon failures are isolated

An unavailable daemon SHALL NOT affect the use of another daemon. The page SHALL show the failure.

#### Scenario: Stopped daemon

- **GIVEN** `homelab` is stopped
- **WHEN** the operator selects it
- **THEN** the page shows that `homelab` is unavailable
- **AND** the home daemon continues to work
