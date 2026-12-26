# Spec Delta

## MODIFIED Requirements

### Requirement: Phase 5 deferral

The ops console implementation SHALL be deferred to Phase 5. Its MVP
deliverable is a specification and mockup only. The `web-chat` capability
is not part of this deferral. No ops console runtime code SHALL be included
in the MVP build.

#### Scenario: MVP excludes UI runtime code

- **WHEN** the MVP is built
- **THEN** no ops console runtime code is included in the build artifacts
- **AND** the UI specification and mockups exist as planning documents

#### Scenario: UI specs maintained for Phase 5

- **GIVEN** the ops console is deferred to Phase 5
- **WHEN** UI-related capability specs are updated
- **THEN** the specs define future behavior for Phase 5 implementation

#### Scenario: Web chat is present

- **WHEN** the daemon and the web server are built
- **THEN** only the web server includes the `web-chat` page
