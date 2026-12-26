# Spec Delta

## MODIFIED Requirements

### Requirement: Configuration from the page needs daemon permission

The daemon SHALL give its settings to a link, and SHALL accept a change from it, only when `AllowConfiguration` of that link is `true`. The default SHALL be `false`. `netclaw web join` SHALL ask for the value.

#### Scenario: Permission is off

- **GIVEN** `AllowConfiguration` of the link is `false`
- **WHEN** the operator opens the settings of the daemon in the page
- **THEN** the page shows no values and names the setting

#### Scenario: Forged change

- **GIVEN** `AllowConfiguration` of the link is `false`
- **WHEN** the web server sends a change
- **THEN** the daemon refuses it and does not write `netclaw.json`

#### Scenario: Another link has the permission

- **GIVEN** `AllowConfiguration` is `true` for `home` and `false` for `work`
- **WHEN** the web server of `work` asks for the settings
- **THEN** the daemon refuses, and `home` continues to have access
