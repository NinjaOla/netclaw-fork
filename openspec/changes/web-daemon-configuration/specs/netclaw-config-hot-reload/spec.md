# Spec Delta

## ADDED Requirements

### Requirement: Reload refuses a value that the daemon cannot read

The daemon SHALL refuse a changed configuration when a runtime setting cannot be read as its type. It SHALL keep the running configuration and report the setting.

#### Scenario: Text in a time setting

- **GIVEN** a running daemon
- **WHEN** `Session.IdleTimeout` becomes `soon` in `netclaw.json`
- **THEN** the daemon does not restart and reports the invalid setting

#### Scenario: Valid change

- **WHEN** `Session.IdleTimeout` becomes `02:00:00`
- **THEN** the daemon restarts with the new value
