# Spec Delta

## Purpose

Defines the standalone web server of the chat page: where it runs, which requests it trusts, and which data it stores.

## ADDED Requirements

### Requirement: Web server runs without a daemon

The web server SHALL be a separate program that serves the complete page. It SHALL NOT need a daemon on its host.

#### Scenario: Copied binary

- **GIVEN** only the published `netclaw-web` file is on a host
- **WHEN** the operator starts it and opens the page
- **THEN** all scripts and styles load from the web server
- **AND** the page shows that no daemon is connected

### Requirement: Access mode is explicit

The web server SHALL accept page requests only as its access mode permits. The modes SHALL be `loopback`, `proxy`, and `trusted-network`. The default SHALL be `loopback`.

#### Scenario: Default mode

- **GIVEN** a configuration without an access mode
- **WHEN** a client on another host requests the page
- **THEN** the client gets no page

#### Scenario: Request through the proxy

- **GIVEN** the mode is `proxy` and `10.0.0.2` is a trusted proxy
- **WHEN** a request for the public origin comes from `10.0.0.2`
- **THEN** the web server returns the page

#### Scenario: Request around the proxy

- **GIVEN** the mode is `proxy` and `10.0.0.2` is the only trusted proxy
- **WHEN** a request comes directly from `10.0.0.50`
- **THEN** the web server answers HTTP 403

### Requirement: Incomplete access configuration fails startup

Startup SHALL fail when `proxy` or `trusted-network` mode has no public origin, or when `proxy` mode has no trusted proxy. The error SHALL name the setting.

#### Scenario: No trusted proxy

- **GIVEN** the mode is `proxy` with an empty proxy list
- **WHEN** the web server starts
- **THEN** startup fails and the error names `Access.TrustedProxies`

### Requirement: Foreign origins are refused

The web server SHALL refuse a page request with a foreign `Host` or `Origin`. A state-changing request or a WebSocket upgrade SHALL carry the `Origin` of the page.

#### Scenario: Foreign page

- **GIVEN** a page from `https://evil.example` runs in the browser of the operator
- **WHEN** it opens the real-time connection of the web server
- **THEN** the web server refuses the connection

#### Scenario: Rebound name

- **WHEN** a request arrives with a `Host` that is not the public origin
- **THEN** the web server refuses it

### Requirement: Daemons use a separate listener

The web server SHALL serve the daemon routes only on the daemon listener, and the page only on the page listener.

#### Scenario: Page on the daemon port

- **WHEN** a client requests the page on the daemon listener
- **THEN** the web server answers HTTP 404

#### Scenario: Daemon route through the proxy

- **WHEN** a request for a daemon route arrives on the page listener
- **THEN** the web server answers HTTP 404

### Requirement: Web server stores no conversation

The web server SHALL store only its settings and the enrolled daemons. It SHALL NOT write messages, approvals, or audio to disk.

#### Scenario: Web server restart

- **GIVEN** a chat with prior turns
- **WHEN** the web server restarts and the operator opens the chat again
- **THEN** the page gets the recent messages from the daemon

### Requirement: Damaged daemon list fails startup

Startup SHALL fail when the stored daemon list is not readable. The web server SHALL NOT replace it with an empty list.

#### Scenario: Damaged file

- **GIVEN** the stored daemon list has invalid content
- **WHEN** the web server starts
- **THEN** startup fails and the error names the file
