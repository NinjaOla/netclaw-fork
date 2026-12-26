# Spec Delta

## Purpose

Defines how the web chat page reads and changes the settings of a joined daemon, which settings are open to it, and how the daemon checks a change before it writes the file.

## ADDED Requirements

### Requirement: Configuration from the page needs daemon permission

The daemon SHALL give its settings to the link, and SHALL accept a change from it, only when `WebChannel.AllowConfiguration` is `true`. The default SHALL be `false`. `netclaw web join` SHALL ask for the value.

#### Scenario: Permission is off

- **GIVEN** `WebChannel.AllowConfiguration` is `false`
- **WHEN** the operator opens the settings of the daemon in the page
- **THEN** the page shows no values and names the setting

#### Scenario: Forged change

- **GIVEN** `WebChannel.AllowConfiguration` is `false`
- **WHEN** the web server sends a change
- **THEN** the daemon refuses it and does not write `netclaw.json`

### Requirement: Settings are closed by default

The daemon SHALL send and accept only settings that its schema marks as open to the page. A setting that holds a secret, grants authority, runs code, or names a network destination SHALL stay closed.

#### Scenario: Open setting

- **GIVEN** the operator has permission
- **WHEN** the operator changes `Session.MaxToolIterationsPerTurn`
- **THEN** the daemon saves the new value

#### Scenario: Closed setting

- **WHEN** the web server sends a change of `WebChannel.AllowApprovals` or `Tools.ShellMode`
- **THEN** the daemon refuses the complete save and does not write the file

#### Scenario: Secret in the file

- **GIVEN** `netclaw.json` holds an API key
- **WHEN** the page asks for the settings
- **THEN** the answer does not contain the key

### Requirement: Providers need a separate permission

The daemon SHALL send `Providers` to a web server, and SHALL accept a change of it, only when `AllowConfiguration` and `AllowProviders` of the link are `true`. The default of `AllowProviders` SHALL be `false`.

#### Scenario: New provider

- **GIVEN** the link has both permissions
- **WHEN** the operator adds a provider with an address and a key
- **THEN** the daemon saves the key encrypted in `secrets.json`, saves the other values in `netclaw.json`, and restarts

#### Scenario: Permission for settings only

- **GIVEN** `AllowProviders` is `false`
- **WHEN** the web server sends a change of `Providers.lan.Endpoint`
- **THEN** the daemon refuses it and writes no file

#### Scenario: Provider in use

- **WHEN** the operator removes a provider that a model definition names
- **THEN** the daemon refuses it and names the provider

### Requirement: Stored keys are write-only

The daemon SHALL send only the information that a key exists, and SHALL NOT send its value. A changed address or type of a provider SHALL delete the stored keys of that provider, and SHALL need a new key in the same save when a key is stored.

#### Scenario: Read of a stored key

- **GIVEN** a provider has a stored key
- **WHEN** the web server asks for the settings
- **THEN** the answer names the setting as stored and has no part of the key

#### Scenario: Stored key to a new address

- **GIVEN** a provider has a stored key
- **WHEN** a breached web server sends only a new `Endpoint`
- **THEN** the daemon refuses it and writes no file

### Requirement: Page renders the schema of the daemon

The page SHALL build the form only from the schema and the values that the daemon sends. A new open setting SHALL appear without a change of the web server.

#### Scenario: Newer daemon

- **GIVEN** a daemon whose schema has an open setting that the web server does not know
- **WHEN** the operator opens the settings
- **THEN** the page shows an input for that setting with its description, limits, and default

### Requirement: A save is checked before the file changes

The daemon SHALL check a change against the schema and against the checks of the configuration reload. It SHALL write either all changes of a save or none. It SHALL keep each value that the save does not name.

#### Scenario: Value outside the limits

- **WHEN** the operator saves a value that the schema or the reload check refuses
- **THEN** the page shows the reason, and `netclaw.json` does not change

#### Scenario: File changed in the meantime

- **GIVEN** the page shows the settings, and then another program changes `netclaw.json`
- **WHEN** the operator saves
- **THEN** the daemon refuses the save, and the page asks the operator to load the settings again

#### Scenario: Value from another source

- **GIVEN** an environment variable or `secrets.json` supplies a setting
- **WHEN** the operator opens the settings
- **THEN** the page marks that setting as not changeable, because a file value would have no effect

### Requirement: Page edits the prompt files of the agent

With permission of the daemon, the page SHALL show and change `SOUL.md`, `AGENTS.md`, and `TOOLING.md`. The daemon SHALL accept no other file. A change SHALL apply to the next turn without a restart.

#### Scenario: Changed personality

- **WHEN** the operator saves a new text of `SOUL.md` in the page
- **THEN** the next turn of each session uses the new text

#### Scenario: Other file

- **WHEN** the web server sends a save with the name `../config/netclaw.json`
- **THEN** the daemon refuses it and writes no file

#### Scenario: Prompt file changed in the meantime

- **GIVEN** the page shows `AGENTS.md`, and then another program changes it
- **WHEN** the operator saves
- **THEN** the daemon refuses the save, and the page keeps the text of the operator

#### Scenario: No permission

- **GIVEN** the link has no permission for configuration
- **WHEN** the web server asks for the prompt files or sends one
- **THEN** the daemon gives no text and writes no file

### Requirement: The operator sees that the daemon restarts

After a save, the page SHALL state that the daemon restarts to apply it. The daemon SHALL log the names of the changed settings and SHALL NOT log their values.

#### Scenario: Restart after a save

- **WHEN** a save succeeds
- **THEN** the page states the restart, and it shows the saved values when the daemon is online again
