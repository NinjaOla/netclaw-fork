# Design

## Context

See `proposal.md` for the reason. Three existing parts set the shape:

- `netclaw-config.v1.schema.json` describes each `*Config` type. The constitution requires a schema update in the same PR as a type change.
- `ConfigWatcherActor` checks a changed `netclaw.json` and starts a coordinated restart.
- `WebLinkChats` owns the operations of the link and enforces `AllowApprovals`.

## Goals / Non-Goals

**Goals:** a new setting reaches the page without page code. The daemon makes each security decision.

**Non-Goals:** no secrets in the page, no second list of settings, and no apply without a restart.

## Decisions

### D1. The schema is the form model

The daemon sends the open part of its embedded schema and the values. The page has one recursive component that maps a schema node to an input.

| Schema node | Input |
| --- | --- |
| `enum`, `boolean` | List, with an entry for the default |
| `integer`, `number`, `string` | Text input with limits and the default |
| Array of strings | Text area, one entry on each line |
| Object with `properties` | Group |
| Object with an `additionalProperties` schema | Named entries, with add and remove |

Alternatives:

- A source generator from the `*Config` types. The generated form would be in `netclaw-web`, so each daemon change would need a web server update. The types also have no limits or descriptions.
- Reflection in the daemon. It has the same lack of limits, and it would be a second description beside the schema.

### D2. `x-web-editable` opens a schema node

The daemon owns this decision. The data is the embedded schema, so no configuration can change it.

```text
editable(node) = node["x-web-editable"] if present, else editable(parent), and false at the root
```

- A new property in an open section appears in the page at once.
- A new section stays closed until its author adds the annotation. This is the one manual step, and it is in the schema, not in the page.
- Positive: `Session` is open, so a new `Session` limit appears.
- Negative: `WebChannel` has no annotation. The daemon does not send it, and it refuses a change of it.

A setting that grants authority, runs code, or names a network destination needs a permission of its own (D7, D8). A secret is write-only. `Search.SearXngEndpoint` is the one exception: `AllowConfiguration` opens it, because it gets search text and no key.

For `oneOf`, the annotated branch is the open shape. `Models` uses this for `Definitions` and `Roles`. The save of a file with the legacy inline shape fails with the text of the model check, which names the conflict.

A test fails when an open node has a shape that the page cannot show. The node cannot disappear silently.

### D3. A save is a list of changes, not a document

```text
page   -> SaveConfiguration(revision, [{ path: ["Session","MaxToolIterationsPerTurn"], json: "40" }])
daemon -> AllowConfiguration?                      no -> refused
          revision = SHA-256 of the file now?      no -> refused, load again
          each path ends at an open value?         no -> refused
          path supplied by secrets.json or env?    yes -> refused
          apply the changes to a copy
          schema valid, and reload check valid?    no -> refused with the reason
          write the file atomically
config watcher -> check again -> coordinated restart
```

A change names one value, or removes one value or one named entry. A change cannot carry an object, because an object could hide a closed key. The daemon keeps all other keys. The path has segments, because a model name can contain a dot.

The settings state is call-local. `netclaw.json` is the only durable data.

### D4. One check for the watcher and the save

`ConfigCandidateCheck` takes the check out of `ConfigWatcherActor`. Both callers use it. It also binds the runtime types of the sections, because a value that does not bind stops the next start. A daemon that does not start would lock the operator out of the page.

### D5. Contract

`IWebLinkDaemon` gets `GetConfiguration` and `SaveConfiguration`. The version stays 1, because no peer reads an old message wrongly:

- `WebLinkHello` gets `AllowsConfiguration`. An old web server ignores it.
- An old daemon does not send it. The page then reads `false` and never calls the new operations.

`AllowsConfiguration` only selects what the page shows. The daemon checks the setting on each call.

### D6. Prompt files

`WebLinkPrompts` owns the closed list of `SOUL.md`, `AGENTS.md`, and `TOOLING.md`. The daemon sends the name, a description, the text, and a revision. The page names no file.

```text
page   -> SavePromptFile(name, revision, text)
daemon -> AllowConfiguration of the link?    no -> refused
          name is in the list?               no -> refused
          text is 128 KB or less?            no -> refused
          revision = SHA-256 of the file?    no -> refused, load again
          write the file atomically
session -> reads the file at the next turn
```

- Positive: `SOUL.md` changes the tone of the next answer.
- Negative: `../config/netclaw.json` is not in the list. The name never becomes a path.
- The permission is `AllowConfiguration`. A separate flag has little use, because a person with the page can already give instructions to the agent. The effect is wider, because each channel uses these files.
- The built-in rules are a part of the program. The page cannot change them. A prompt also cannot change a tool permission, because the daemon enforces those in code.

### D7. Providers and write-only keys

`Providers` is open only when the link has `AllowProviders` and `AllowConfiguration`. The schema marks the rules, so the page names no provider setting:

| Annotation | Meaning |
| --- | --- |
| `x-web-permission` | The section needs this permission of the link |
| `x-web-secret` | The page can set the value. The daemon sends only that a value exists |
| `x-web-destination` | The value selects the server that gets the secrets of the same entry |

```text
page   -> [Providers, lan, Endpoint] = "http://10.0.0.7", [Providers, lan, ApiKey] = "new"
daemon -> both permissions?                                  no -> refused
          new address, and a key is stored?
            the environment supplies the key?                yes -> refused
            the same save has a new key?                     no -> refused
            delete each stored key and OAuth token of the entry
          put the new key in secrets.json (encrypted), never in netclaw.json
          schema and reload check with both new contents     invalid -> no file changes
          write secrets.json, then netclaw.json
```

`WebLinkSettings` owns the decision. The state is call-local. The two files are the durable data.

- Positive: the operator adds `openrouter` with a key. The page then shows "Stored".
- Negative: a breached web server changes only the `Endpoint` of `openrouter`. The daemon refuses it, because the stored key would go to the new address.
- Negative: a breached web server removes `openrouter` and adds it again with its own address. The removal deletes the key.
- A provider that a model uses cannot be removed.
- `VendorOptions` stays closed, because it can hold an address. The OAuth sign-in stays in `netclaw provider`.

Alternative: put `Providers` under `AllowConfiguration` alone. Then each page that can change a limit could also send all chats to another model server.

### D8. Host settings

`AllowHostSettings` opens the settings that can give control of the host. It is off by default, it also needs `AllowConfiguration`, and only the host changes it. An existing link with `AllowConfiguration` gets no new authority.

| Permission | Settings |
| --- | --- |
| `AllowConfiguration` | Search with its address and key, session tuning, default channels |
| `AllowHostSettings` | `Security`, `Tools`, `McpServers`, `Daemon`, `ExternalSkills`, `SkillFeeds`, `Notifications`, `Webhooks`, `Telemetry`, `Workspaces`, and the tokens, addresses, and access lists of the channels |
| None | `WebChannel`, `configVersion`, OAuth tokens, `VendorOptions`, and the legacy names of `Session.Tuning` |

- Positive: with both permissions, the operator adds an MCP server and an approval rule in the page.
- Negative: with `AllowConfiguration` alone, a change of `Tools.ShellMode` is refused.
- Negative: with all permissions, a change of `WebChannel.Links.home.AllowApprovals` is refused.

The page needs no code for a setting. The projection changes each shape to one that the page knows:

| Schema | Form |
| --- | --- |
| `x-web-key` on a list of objects | Named entries. The daemon changes the list to entries before a save, and back after it |
| `anyOf` with one typed branch | The typed branch |
| `enum` with empty values | Only the names |
| `x-web-secret` on the value of a map | Named secrets. The page gets the names and not the values |
| `x-web-secret-properties` | Secrets that `secrets.json` holds and `netclaw.json` must not hold, for example a bot token |

Two rules prevent an unexpected result:

- A cleared list is saved as an empty list. A missing list can mean "all", so a cleared access list must not become a missing one. The page has a separate button for the default.
- The page cannot remove an MCP server. `netclaw mcp remove` also deletes its OAuth tokens, grants, and saved approvals. A new server with the same name would inherit them.

The key of a skill feed goes encrypted into `netclaw.json`, as `netclaw config` stores it. A list entry in `secrets.json` has only a number, so it could join a wrong feed.

Alternative: open all under `AllowConfiguration`. Then a link that exists for a model change could also run commands on the host.

## Risks / Trade-offs

- [A breached web server with `AllowHostSettings` controls the host] → This is inherent in the function: an MCP server is a command. Such a command can also change `WebChannel` in the file. The permission is separate and off by default, and the join text states it.
- [A saved address, port, or exposure stops the daemon or closes the link] → The reload check refuses each error that startup finds without a network test. The operator repairs the remaining ones on the host.

- [A breached web server with `AllowProviders` sends chats to its own model server] → This is inherent in the function. That model can also steer the tools that need no approval. The permission is separate, it is off by default, and only the host changes it.
- [A new key passes through the web server] → The runbook states it. The daemon never sends a stored key.

- [A prompt file changes the agent in each channel] → The flag is off by default, and the join text and the runbook state it. The log has the link and the file name.

- [A person with the page changes settings] → The flag is off by default, and the settings that grant authority need `AllowHostSettings`.
- [A save ends the current turns] → The restart drains sessions, as a file edit does today. The page states the restart.
- [Comments in `netclaw.json` are lost] → The CLI editors do the same. The runbook states it.
- [Another program writes between the revision check and the write] → The window is very short. The CLI editors have the same window.
- [An annotation opens a dangerous setting by mistake] → A test holds the exact list of open sections and a list of names that must stay closed.

## Migration Plan

The flag is absent in an existing `netclaw.json`, so it is `false`. To permit configuration on a joined daemon, set `WebChannel.AllowConfiguration` to `true`. To go back, set it to `false`.
