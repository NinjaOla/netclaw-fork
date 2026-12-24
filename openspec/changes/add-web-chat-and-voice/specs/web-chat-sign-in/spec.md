# Spec Delta

## Purpose

Defines how a browser signs in to the web chat through a reverse proxy, and how the operator revokes that access.

## ADDED Requirements

### Requirement: Public origin is explicit

In `reverse-proxy` mode, startup SHALL fail unless `WebUi.PublicOrigin` is an HTTPS origin without a path.

#### Scenario: Missing public origin

- **GIVEN** `WebUi.Enabled` is `true` in `reverse-proxy` mode without `WebUi.PublicOrigin`
- **WHEN** the daemon starts
- **THEN** startup fails and the error names `WebUi.PublicOrigin`

### Requirement: Browser signs in with a pairing code

In `reverse-proxy` mode, the page SHALL require a paired browser. A valid one-time pairing code SHALL pair the browser.

#### Scenario: Browser without sign-in

- **WHEN** an unpaired browser opens `/`
- **THEN** the daemon redirects it to the sign-in page

#### Scenario: Valid code

- **GIVEN** the operator generated a pairing code on the daemon host
- **WHEN** the browser submits the code
- **THEN** the daemon registers the browser as a named device and opens the page

#### Scenario: Wrong code

- **WHEN** a client submits wrong codes repeatedly
- **THEN** the existing pairing lockout refuses more attempts from that address

### Requirement: Sign-in credential is protected

The browser credential SHALL be unavailable to scripts, SHALL travel only over HTTPS, and SHALL give access only to the web chat routes.

#### Scenario: Other daemon routes

- **GIVEN** a signed-in browser
- **WHEN** a request with only its cookie reaches `/hub/session` or a lifecycle route
- **THEN** the daemon answers HTTP 401

### Requirement: Cross-origin requests are refused

With a sign-in cookie, a state-changing request or a WebSocket upgrade SHALL carry an `Origin` equal to `WebUi.PublicOrigin`.

#### Scenario: Foreign WebSocket

- **GIVEN** a signed-in browser opens a page from another origin
- **WHEN** that page opens the real-time connection
- **THEN** the daemon answers HTTP 401

### Requirement: Revocation ends access

A revoked device SHALL lose access to new requests immediately. An open page of that device SHALL stop within 30 seconds.

#### Scenario: Revoked browser

- **GIVEN** a signed-in browser with an open page
- **WHEN** the operator revokes its device
- **THEN** the next message is refused
- **AND** the page stops its session output within 30 seconds

#### Scenario: Sign out

- **WHEN** the operator signs out in the page
- **THEN** the daemon removes the device and the cookie
