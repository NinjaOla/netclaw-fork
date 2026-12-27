# Tasks

## 1. Schema and permission

- [x] 1.1 Add `WebChannel.AllowConfiguration` to the type and the schema; verify the default and the schema test
- [x] 1.2 Add `x-web-editable` to the open sections and to the closed keys in them; verify the exact list of open sections, that named closed settings stay closed, and that each open node has a supported shape
- [x] 1.3 Ask for the permission in `netclaw web join`, and show it in `netclaw web status`; verify both answers and that a refused answer writes nothing

## 2. Daemon

- [x] 2.1 Take the reload check out of `ConfigWatcherActor` and add the bind check; verify the watcher tests and a new case for a value that does not bind
- [x] 2.2 Add the schema projection, the values, and the save to `Netclaw.Daemon/WebLink`; verify a saved change, a closed path, an object value, an old revision, an overridden value, an invalid value, and that an unknown key stays in the file
- [x] 2.3 Add the two operations and the permission check to the link; verify over a real hub that `false` gives no values and writes nothing
- [x] 2.4 Add a focused mutation target for the permission and the path decision; verify that each expected mutant is killed

## 3. Page

- [x] 3.1 Add the draft model that converts text to JSON values and makes the change list; verify each input kind with tests
- [x] 3.2 Add the Settings view with the recursive field; verify in a browser that a change is saved, that the daemon restarts, and that the new value shows
- [ ] 3.3 Verify that the page shows a setting that exists only in the schema of a scripted daemon

- [x] 3.4 Add the prompt files to the daemon, the link, and the Settings view; verify the closed list, the permission, the revision, and in a browser that the next answer uses the new text

## 4. Providers

- [x] 4.1 Add `AllowProviders` to the type, the schema, `join`, and `status`; verify the default and each answer
- [x] 4.2 Add the provider rules to the settings owner; verify the permission, the write-only key, the new address, a removal, and that a refused save changes no file
- [x] 4.3 Show a write-only input in the generic form; verify in a browser that a provider can be added and used, and that a stored key is not in the page
- [x] 4.4 Extend the `web-link` mutation gate to the two secret rules

## 5. Documents

- [x] 5.1 Update the runbook, `docs/spec/configuration.md`, PRD-009, `docs/architecture/tool-authorization.md`, `TOOLING.md`, and the constitution rule for the schema; verify each command and key as written
- [x] 5.2 Update the web chat reference of the `netclaw-operations` skill and its version; verify the skill tests
- [x] 5.3 Run the affected test projects, `dotnet slopwatch analyze`, the header check, and `openspec validate --strict`; verify that all pass

## 6. All settings

- [x] 6.1 Add `AllowHostSettings` to the type, the schema, `join`, and `status`; verify the default and each answer
- [x] 6.2 Open the remaining sections and add the new shapes to the projection; verify the exact list for each permission, and that `WebChannel` stays closed with all permissions
- [x] 6.3 Extend the settings owner to lists, secret maps, and secret addresses; verify that no answer has a secret, and that a new address does not get an old key
- [x] 6.4 Refuse an incomplete search setup, and extend the reload check to the new sections; verify each refusal
- [x] 6.5 Show an empty list, the default of a list, and the names of stored secrets in the form; verify in a browser
- [x] 6.6 Update the documents, the skill, and the mutation gate; run the affected tests

## Workflow follow-up

- Archive `standalone-web-chat` before this change.
