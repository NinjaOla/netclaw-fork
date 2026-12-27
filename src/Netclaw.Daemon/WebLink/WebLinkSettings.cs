// -----------------------------------------------------------------------
// <copyright file="WebLinkSettings.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Schema;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Configuration.Secrets;
using Netclaw.Daemon.Services;

namespace Netclaw.Daemon.WebLink;

/// <summary>
/// Reads and saves the open settings of netclaw.json for the web chat page. It writes only the file. The config
/// watcher sees the change and restarts the daemon, as it does after each other edit.
/// </summary>
/// <param name="paths">The configuration files.</param>
/// <param name="checkCandidate">
/// The check of the config watcher, for the new content of netclaw.json and of secrets.json. Null as the second
/// value means the file. It returns the error text, or null.
/// </param>
/// <param name="logger">Gets the names of the changed settings, never their values.</param>
internal sealed class WebLinkSettings(
    NetclawPaths paths, Func<byte[]?, byte[]?, string?> checkCandidate, ILogger<WebLinkSettings> logger)
{
    private const string NoFile = "none";

    private static readonly JsonDocumentOptions ReadOptions = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private static readonly ConcurrentDictionary<string, JsonObject> OpenSchemas = new();
    private static readonly Lazy<JsonSchema> FullSchema = new(() => JsonSchema.FromText(
        EmbeddedSchemaLoader.LoadConfigSchema(EmbeddedSchemaLoader.CurrentSchemaVersion)!));

    // Two pages can save at the same time, also through two links. The revision check and the write must be one step.
    private readonly Lock _saveLock = new();

    public WebLinkConfiguration Read(NamedWebLink link)
    {
        // Security gate: the page hides the settings, but only this check stops a web server that asks for them.
        // <web-link-read-gate>
        if (!link.Config.AllowConfiguration)
            return Refused(OffNotice(link));
        // </web-link-read-gate>

        try
        {
            var bytes = ConfigReloadBaseline.ReadNetclawJson(paths);
            var schema = SchemaFor(link);
            var values = Parse(bytes);
            OpenSettingsSchema.ToEntries(schema, values);
            return new WebLinkConfiguration(
                Revision(bytes),
                schema.ToJsonString(),
                OpenSettingsSchema.Select(schema, values).ToJsonString(),
                ReadOverriddenKeys(schema, values),
                ReadKeys(schema, values, new ConfigurationBuilder().AddNetclawDaemonSources(paths), secrets: true),
                null);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            return Refused(DaemonConfigurationSources.DescribeLoadFailure("netclaw.json", ex));
        }
    }

    public WebLinkResult Save(NamedWebLink link, string revision, IReadOnlyList<WebLinkSettingChange> changes)
    {
        // Security gate: see Read.
        // <web-link-save-gate>
        if (!link.Config.AllowConfiguration)
            return WebLinkResult.Refused(OffNotice(link));
        // </web-link-save-gate>
        if (changes.Count == 0)
            return WebLinkResult.Refused("The save has no change.");

        var schema = SchemaFor(link);
        lock (_saveLock)
        {
            try
            {
                var bytes = ConfigReloadBaseline.ReadNetclawJson(paths);
                if (Revision(bytes) != revision)
                    return WebLinkResult.Refused("netclaw.json changed after the page read it. Load the settings again.");

                var root = Parse(bytes);
                OpenSettingsSchema.ToEntries(schema, root);
                var outcome = changes.Any(change => OpenSettingsSchema.FindSecretOwner(schema, change.Path) is not null)
                    ? PrepareWithSecrets(schema, root, changes)
                    : Prepare(schema, root, null, changes);
                if (outcome.Json is not { } json)
                    return WebLinkResult.Refused(outcome.Refusal!);

                // The watcher restarts the daemon after this write, also when only secrets.json has a new value.
                AtomicFile.WriteThroughLink(
                    paths.NetclawConfigPath,
                    target => AtomicFile.WriteAllText(target, json, temp => AtomicFile.CopyUnixMode(target, temp)));
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                return WebLinkResult.Refused(DaemonConfigurationSources.DescribeLoadFailure("netclaw.json", ex));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Could not save the settings for the web chat.");
                return WebLinkResult.Refused($"Couldn't save the settings: {ex.Message}");
            }
        }

        logger.LogInformation(
            "The web chat link {Link} changed these settings: {Settings}.", link.Name, string.Join(", ", changes.Select(change => Name(change.Path))));
        return WebLinkResult.Accepted;
    }

    // Writes secrets.json first. A stop between the two writes then leaves a new key at an old address, and never an
    // old key at a new address.
    private (string? Json, string? Refusal) PrepareWithSecrets(JsonObject schema, JsonObject root, IReadOnlyList<WebLinkSettingChange> changes)
        => SecretsFileWriter.Update<(string? Json, string? Refusal)>(
            paths.SecretsPath,
            (secrets, _) =>
            {
                var before = secrets.DeepClone();
                var outcome = Prepare(schema, root, secrets, changes);
                var write = outcome.Json is not null && !JsonNode.DeepEquals(before, secrets);
                return (write ? secrets : null, outcome);
            },
            SecretsProtection.CreateProtector(paths),
            WriteOptions);

    private (string? Json, string? Refusal) Prepare(
        JsonObject schema, JsonObject root, JsonObject? secrets, IReadOnlyList<WebLinkSettingChange> changes)
    {
        var overlay = ReadOverriddenKeys(schema, root);
        foreach (var change in changes.OrderBy(change => Order(schema, change)))
        {
            var refusal = secrets is not null && OpenSettingsSchema.FindSecretOwner(schema, change.Path) is { } owner
                ? ApplySecrets(schema, root, secrets, change, changes, owner.Path, owner.Secrets)
                : null;
            if (refusal is null && FindSecret(schema, change) is null)
                refusal = Apply(schema, root, change, overlay);
            if (refusal is not null)
                return (null, refusal);
        }

        OpenSettingsSchema.ToLists(schema, root);
        var json = root.ToJsonString(WriteOptions);
        if (FindSchemaError(root) is { } error)
            return (null, error);
        var bytes = Encoding.UTF8.GetBytes(json);
        var secretBytes = secrets is null ? null : Encoding.UTF8.GetBytes(secrets.ToJsonString());
        var reason = checkCandidate(bytes, secretBytes);
        // Startup accepts an incomplete search setup and turns the search off. Only a change of the search is refused
        // here, so an old file with this defect does not block each other change.
        if (reason is null && changes.Any(change => change.Path[0] == "Search"))
            reason = CheckSearch(bytes, secretBytes);
        return reason is null ? (json, null) : (null, reason);
    }

    private string? CheckSearch(byte[] netclawJson, byte[]? secretsJson)
    {
        using var configuration = new ConfigurationManager();
        using var netclaw = new MemoryStream(netclawJson, writable: false);
        using var secrets = secretsJson is null ? null : new MemoryStream(secretsJson, writable: false);
        if (secrets is null)
            configuration.AddNetclawDaemonSources(paths, netclaw);
        else
            configuration.AddNetclawDaemonSources(paths, netclaw, secrets);
        return (configuration.GetSection("Search").Get<SearchConfig>() ?? new SearchConfig()).FindMissingSetting() is { } missing
            ? $"The selected search backend needs Search.{missing}. Enter it in the same save, or select a different backend."
            : null;
    }

    // A removed key cannot go to a new address, so a removal comes first. A new address deletes the stored keys, so the
    // new keys come after it.
    private static int Order(JsonObject schema, WebLinkSettingChange change)
        => OpenSettingsSchema.Find(schema, change.Path, change.Json is null) is not { } node || OpenSettingsSchema.IsDestination(node) ? 1
            : change.Json is null ? 0
            : OpenSettingsSchema.IsSecret(node) ? 2 : 1;

    private static JsonObject? FindSecret(JsonObject schema, WebLinkSettingChange change)
        => OpenSettingsSchema.Find(schema, change.Path, remove: false) is { } node && OpenSettingsSchema.IsSecret(node) ? node : null;

    /// <summary>Keeps the secrets of a named entry together with its address. Returns the reason of a refusal, or null.</summary>
    private string? ApplySecrets(
        JsonObject schema, JsonObject root, JsonObject secrets, WebLinkSettingChange change, IReadOnlyList<WebLinkSettingChange> changes,
        IReadOnlyList<string> owner, IReadOnlyList<string> names)
    {
        if (OpenSettingsSchema.Find(schema, change.Path, change.Json is null) is not { } node)
            return $"The web chat cannot change '{Name(change.Path)}'.";

        var environment = new ConfigurationBuilder().AddEnvironmentVariables("NETCLAW_").Build()
            .GetSection(OpenSettingsSchema.ToKey(schema, root, owner));
        if (change.Path.Count == owner.Count)
        {
            if (environment.Exists())
                return $"An environment variable supplies a part of '{Name(owner)}'. Remove it on the computer of the daemon.";
            // `netclaw mcp remove` also deletes the OAuth tokens, the grants, and the saved approvals. A new server with this
            // name would inherit them.
            if (owner[0] == "McpServers")
                return $"The page cannot remove an MCP server. Set {Name(owner)}.Enabled to false, or run `netclaw mcp remove {owner[^1]}` on the computer of the daemon.";
            if (owner[0] == "Providers" && UsesProvider(root["Models"] ?? root[StoredName(root, "Models")], owner[^1]))
                return $"A model uses '{Name(owner)}'. Select a different provider for the model first.";
            if (FindObject(secrets, owner.SkipLast(1)) is { } entries)
                entries.Remove(StoredName(entries, owner[^1]));
            return null;
        }

        if (CheckDestination(root, secrets, schema, change, changes, node, environment, owner, names) is { } refusal)
            return refusal;
        return OpenSettingsSchema.IsSecret(node) ? ApplySecret(schema, root, secrets, change, environment, owner) : null;
    }

    private string? ApplySecret(
        JsonObject schema, JsonObject root, JsonObject secrets, WebLinkSettingChange change, IConfigurationSection environment, IReadOnlyList<string> owner)
    {
        if (environment[string.Join(':', change.Path.Skip(owner.Count))] is not null)
            return $"An environment variable supplies '{Name(change.Path)}'. A change has no effect.";
        var parent = change.Path.SkipLast(1).ToList();
        RemoveSecrets(root, parent, [change.Path[^1]]);
        RemoveSecrets(secrets, parent, [change.Path[^1]]);
        if (change.Json is null)
            return null;
        // The text ENC: starts a value that the daemon encrypted. A page has no such value.
        if (JsonNode.Parse(change.Json) is not JsonValue value || !value.TryGetValue<string>(out var text)
            || string.IsNullOrWhiteSpace(text) || ISecretsProtector.IsEncrypted(text))
            return $"{Name(change.Path)}: Enter the key as text.";
        // secrets.json can address an entry of a list only by its number, so its key stays encrypted in the entry.
        var inList = OpenSettingsSchema.IsListEntry(schema, owner);
        var target = inList ? root : secrets;
        foreach (var segment in parent)
        {
            var key = StoredName(target, segment);
            if (target[key] is not JsonObject child)
                target[key] = child = [];
            target = child;
        }

        target[change.Path[^1]] = inList ? SecretsProtection.CreateProtector(paths).Protect(text) : text;
        return null;
    }

    private static string? CheckDestination(
        JsonObject root, JsonObject secrets, JsonObject schema, WebLinkSettingChange change, IReadOnlyList<WebLinkSettingChange> changes,
        JsonObject node, IConfigurationSection environment, IReadOnlyList<string> owner, IReadOnlyList<string> names)
    {
        // An address can be a secret itself. The answer must not tell if a new one is equal to the stored one.
        names = names.Where(name => name != change.Path[^1]).ToList();
        // Security gate: without this rule, a breached web server could send a stored key to its own address.
        // <web-link-secret-destination>
        if (!OpenSettingsSchema.IsDestination(node) || (!OpenSettingsSchema.IsSecret(node) && IsStoredValue(root, change)))
            return null;
        if (names.Any(name => environment.GetSection(name).Exists()))
            return $"An environment variable supplies the key of '{Name(owner)}'. Change its address on the computer of the daemon.";
        if (!HasSecrets(root, owner, names) && !HasSecrets(secrets, owner, names))
            return null;
        var hasNewSecret = changes.Any(other => other.Json is not null && other != change && FindSecret(schema, other) is not null
                                                && other.Path.Take(owner.Count).SequenceEqual(owner, StringComparer.OrdinalIgnoreCase));
        if (!hasNewSecret)
            return $"'{Name(owner)}' has a stored key. Enter a key together with the new {change.Path[^1]}, so that the stored key does not go to another server.";
        // </web-link-secret-destination>
        RemoveSecrets(root, owner, names);
        RemoveSecrets(secrets, owner, names);
        return null;
    }

    private static bool IsStoredValue(JsonObject root, WebLinkSettingChange change)
        => FindObject(root, change.Path.SkipLast(1)) is { } parent
           && JsonNode.DeepEquals(parent[StoredName(parent, change.Path[^1])], change.Json is null ? null : JsonNode.Parse(change.Json));

    private static bool HasSecrets(JsonObject document, IReadOnlyList<string> owner, IReadOnlyList<string> names)
        => FindObject(document, owner) is { } entry && names.Any(name => entry[StoredName(entry, name)] is { } value and not JsonObject { Count: 0 });

    private static void RemoveSecrets(JsonObject document, IReadOnlyList<string> owner, IReadOnlyList<string> names)
    {
        if (FindObject(document, owner) is not { } entry)
            return;
        foreach (var name in names)
            entry.Remove(StoredName(entry, name));
    }

    private static JsonObject? FindObject(JsonObject document, IEnumerable<string> path)
        => path.Aggregate((JsonObject?)document, (node, name) => node?[StoredName(node, name)] as JsonObject);

    // Without its provider, the main model stops and the daemon only logs it. This covers both shapes of Models.
    private static bool UsesProvider(JsonNode? node, string provider)
        => node is JsonObject values && values.Any(entry =>
            (string.Equals(entry.Key, "Provider", StringComparison.OrdinalIgnoreCase)
             && string.Equals(entry.Value?.ToString(), provider, StringComparison.OrdinalIgnoreCase))
            || UsesProvider(entry.Value, provider));

    internal static string OffNotice(NamedWebLink link)
        => $"This daemon does not permit configuration from this web chat. Set {link.Setting(nameof(WebLinkConfig.AllowConfiguration))} to true in its netclaw.json to permit it.";

    private static JsonObject SchemaFor(NamedWebLink link)
    {
        // Security gate: the schema of a link has only the sections that its permissions open.
        // <web-link-permissions>
        string[] permissions =
        [
            .. link.Config.AllowProviders ? [nameof(WebLinkConfig.AllowProviders)] : Array.Empty<string>(),
            .. link.Config.AllowHostSettings ? [nameof(WebLinkConfig.AllowHostSettings)] : Array.Empty<string>()
        ];
        // </web-link-permissions>
        return OpenSchemas.GetOrAdd(string.Join(',', permissions), _ => OpenSettingsSchema.Load(permissions));
    }

    private static string? Apply(JsonObject openSchema, JsonObject root, WebLinkSettingChange change, IReadOnlyList<string> overlay)
    {
        if (OpenSettingsSchema.Find(openSchema, change.Path, change.Json is null) is not { } schema)
            return $"The web chat cannot change '{Name(change.Path)}'.";
        if (overlay.Contains(string.Join(':', change.Path), StringComparer.OrdinalIgnoreCase))
            return $"An environment variable or secrets.json supplies '{Name(change.Path)}'. A change of netclaw.json has no effect.";

        JsonNode? value = null;
        if (change.Json is not null)
        {
            value = JsonNode.Parse(change.Json);
            var result = JsonSchema.FromText(schema.ToJsonString())
                .Evaluate(value, new EvaluationOptions { OutputFormat = OutputFormat.List });
            if (value is null || !result.IsValid)
            {
                var errors = result.Details.Where(detail => detail.Errors is not null).SelectMany(detail => detail.Errors!.Values);
                return $"{Name(change.Path)}: {string.Join(" ", errors.DefaultIfEmpty("A value is necessary."))}";
            }
        }

        var node = root;
        foreach (var segment in change.Path.SkipLast(1))
        {
            var key = StoredName(node, segment);
            if (node[key] is not JsonObject child)
            {
                if (value is null)
                    return null;
                if (node[key] is not null)
                    return $"'{Name(change.Path)}' is not an object in netclaw.json. Correct the file on the computer of the daemon.";
                child = [];
                node[key] = child;
            }

            node = child;
        }

        var last = StoredName(node, change.Path[^1]);
        if (value is null)
            node.Remove(last);
        else
            node[last] = value;
        return null;
    }

    // Keys bind without letter case. A second spelling of a key would stop the next start.
    private static string StoredName(JsonObject node, string name)
        => node.Select(entry => entry.Key).FirstOrDefault(key => string.Equals(key, name, StringComparison.OrdinalIgnoreCase)) ?? name;

    private static string? FindSchemaError(JsonObject root)
    {
        // The daemon accepts a file without a version, so a missing version is not an error of this save.
        var candidate = root.DeepClone().AsObject();
        candidate.TryAdd("configVersion", EmbeddedSchemaLoader.CurrentSchemaVersion);
        var result = FullSchema.Value.Evaluate(candidate, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (result.IsValid)
            return null;
        // Only the message of a missing key is safe to send. The other messages can contain a value.
        var missing = result.Details
            .Where(detail => detail.Errors?.ContainsKey("required") == true)
            .Select(detail => $"{detail.InstanceLocation}: {detail.Errors!["required"]}")
            .Distinct();
        return string.Join(' ', ["The result does not match the configuration schema.", .. missing,
            "If the page does not show the cause, run `netclaw doctor` on the computer of the daemon."]);
    }

    // A secret belongs in secrets.json, so only the environment overrides it.
    private List<string> ReadOverriddenKeys(JsonObject schema, JsonObject entries)
    {
        var environment = new ConfigurationBuilder().AddEnvironmentVariables("NETCLAW_");
        return ReadKeys(schema, entries, new ConfigurationBuilder().AddNetclawJsonFile(paths.SecretsPath).AddEnvironmentVariables("NETCLAW_"), secrets: false)
            .Concat(ReadKeys(schema, entries, environment, secrets: true))
            .ToList();
    }

    // Only the names leave this method. The values can be secrets.
    private static List<string> ReadKeys(JsonObject schema, JsonObject entries, IConfigurationBuilder sources, bool secrets)
        => sources.Build()
            .AsEnumerable()
            .Where(entry => !string.IsNullOrEmpty(entry.Value))
            .Select(entry => OpenSettingsSchema.ToPath(schema, entries, entry.Key))
            .Where(path => OpenSettingsSchema.Find(schema, path, remove: false) is { } node && OpenSettingsSchema.IsSecret(node) == secrets)
            .Select(path => string.Join(':', path))
            .ToList();

    private static JsonObject Parse(byte[]? bytes)
        => bytes is null ? [] : JsonNode.Parse(bytes, documentOptions: ReadOptions) as JsonObject
                                ?? throw new InvalidDataException("The file is not a JSON object.");

    private static string Revision(byte[]? bytes) => ConfigReloadBaseline.HashNetclawJson(bytes) ?? NoFile;

    private static string Name(IReadOnlyList<string> path) => string.Join('.', path);

    private static WebLinkConfiguration Refused(string reason) => new(null, null, null, [], null, reason);
}
