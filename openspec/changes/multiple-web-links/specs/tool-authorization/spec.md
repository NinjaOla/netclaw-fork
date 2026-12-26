# Spec Delta

## ADDED Requirements

### Requirement: Hard deny refuses web chat link commands

The built-in self-destructive rules of TA-5 SHALL also include `netclaw web join` and `netclaw web leave`. A built-in command rule SHALL also match a program that the command names with its folder. No grant and no approval SHALL permit these commands in a session. `ShellCommandPolicy` owns the rules, and they are process-local policy data.

#### Scenario: Join from a session

- **GIVEN** a person would approve the command
- **WHEN** the model calls `shell_execute` with `netclaw web join https://10.0.0.5:5443`
- **THEN** hard deny refuses the call before any grant lookup, and no prompt appears

#### Scenario: Program with its folder

- **WHEN** the model calls `shell_execute` with `/usr/local/bin/netclaw web leave home`
- **THEN** hard deny refuses the call

#### Scenario: Status from a session

- **WHEN** the model calls `shell_execute` with `netclaw web status`
- **THEN** hard deny does not refuse the call, and the usual consent rules apply
