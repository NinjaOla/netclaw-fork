// -----------------------------------------------------------------------
// <copyright file="OpenSettingsSchema.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json.Nodes;
using Netclaw.Configuration;

namespace Netclaw.Daemon.WebLink;

/// <summary>
/// The part of the configuration schema that the web chat page can read and change. The schema decides with the
/// annotation <c>x-web-editable</c>, so a new property of an open section needs no code here or in the page.
/// </summary>
internal static class OpenSettingsSchema
{
    public const string Annotation = "x-web-editable";

    /// <summary>Names the link permission that an open section needs in addition.</summary>
    private const string PermissionAnnotation = "x-web-permission";

    /// <summary>Marks a value that the page can set and never read.</summary>
    private const string SecretAnnotation = "x-web-secret";

    /// <summary>Marks a value that decides which server gets the secrets of the same object.</summary>
    private const string DestinationAnnotation = "x-web-destination";

    /// <summary>In the projection only: the names of all secrets of an object, also of the closed ones.</summary>
    private const string SecretNamesKeyword = "x-web-secrets";

    private static readonly string[] StructureKeywords =
        ["$ref", "oneOf", "properties", "additionalProperties", "required", Annotation, PermissionAnnotation];

    /// <summary>The open part of the schema that this daemon uses.</summary>
    /// <param name="permissions">The additional permissions of the link.</param>
    public static JsonObject Load(params string[] permissions)
    {
        var text = EmbeddedSchemaLoader.LoadConfigSchema(EmbeddedSchemaLoader.CurrentSchemaVersion)
                   ?? throw new InvalidOperationException("The configuration schema is missing from the build.");
        return Project(JsonNode.Parse(text)!.AsObject(), permissions);
    }

    /// <summary>
    /// Copies the open nodes and resolves references. A node inherits the annotation of its parent, and the root
    /// is closed, so a new section stays closed until its author opens it.
    /// </summary>
    public static JsonObject Project(JsonObject root, params string[] permissions)
        => Project(root, root, permissions, open: false, "root") ?? new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };

    private static JsonObject? Project(JsonObject root, JsonObject node, string[] permissions, bool open, string path)
    {
        // <web-link-open-node>
        if (node[Annotation] is JsonValue annotation)
            open = annotation.GetValue<bool>();
        if (node[PermissionAnnotation] is JsonValue permission && !permissions.Contains(permission.GetValue<string>()))
            return null;
        // </web-link-open-node>
        if (node["$ref"] is JsonValue reference)
            node = Resolve(root, reference.GetValue<string>());
        if (node["oneOf"] is JsonArray branches)
        {
            // Only one of several shapes can be a form. The annotation names it.
            var branch = branches.OfType<JsonObject>().FirstOrDefault(candidate => candidate.ContainsKey(Annotation));
            return branch is null
                ? open ? throw Unsupported(path) : null
                : WithDescription(Project(root, branch, permissions, open, path), node);
        }

        var properties = new JsonObject();
        foreach (var (name, value) in node["properties"] as JsonObject ?? [])
        {
            if (value is JsonObject child && Project(root, child, permissions, open, $"{path}.{name}") is { } projected)
                properties[name] = projected;
        }

        var entry = node["additionalProperties"] is JsonObject entrySchema ? Project(root, entrySchema, permissions, open, $"{path}.*") : null;
        if (properties.Count == 0 && entry is null)
            return !open ? null : IsValue(node) ? Copy(node) : throw Unsupported(path);

        var result = Copy(node);
        if (properties.Count > 0)
            result["properties"] = properties;
        if (entry is not null)
            result["additionalProperties"] = entry;
        var secrets = (node["properties"] as JsonObject ?? []).Where(property => property.Value is JsonObject child && IsSecret(child)).ToList();
        if (secrets.Count > 0)
            result[SecretNamesKeyword] = new JsonArray(secrets.Select(property => (JsonNode?)property.Key).ToArray());
        return result;
    }

    public static bool IsSecret(JsonObject node) => IsTrue(node, SecretAnnotation);

    public static bool IsDestination(JsonObject node) => IsTrue(node, DestinationAnnotation);

    private static bool IsTrue(JsonObject node, string annotation) => node[annotation] is JsonValue value && value.GetValue<bool>();

    /// <summary>Finds the object with secrets that holds a path, or that is the path. Null when there is none.</summary>
    public static (IReadOnlyList<string> Path, IReadOnlyList<string> Secrets)? FindSecretOwner(JsonObject schema, IReadOnlyList<string> path)
    {
        JsonObject? node = schema;
        for (var i = 0; i < path.Count && node is not null; i++)
        {
            node = ((node["properties"] as JsonObject)?[path[i]] ?? node["additionalProperties"]) as JsonObject;
            if (node?[SecretNamesKeyword] is JsonArray names)
                return (path.Take(i + 1).ToList(), names.Select(name => name!.GetValue<string>()).ToList());
        }

        return null;
    }

    /// <summary>
    /// Finds the schema of an open value. Returns null for each path that a change must not touch. Only a value
    /// counts, because an object from the page could carry a closed key.
    /// </summary>
    /// <param name="schema">The result of <see cref="Project(JsonObject)"/>.</param>
    /// <param name="path">The key of each level, in the letter case of the schema.</param>
    /// <param name="remove">True for the removal of a key. It can also remove a complete named entry.</param>
    public static JsonObject? Find(JsonObject schema, IReadOnlyList<string> path, bool remove)
    {
        // <web-link-open-path>
        var node = schema;
        var isEntry = false;
        foreach (var name in path)
        {
            if ((node["properties"] as JsonObject)?[name] is JsonObject property)
            {
                node = property;
                isEntry = false;
            }
            else if (node["additionalProperties"] is JsonObject entry && IsEntryName(name))
            {
                node = entry;
                isEntry = true;
            }
            else
            {
                return null;
            }
        }

        return IsValue(node) || (remove && isEntry) ? node : null;
        // </web-link-open-path>
    }

    /// <summary>Copies the open values of a configuration, with the key names of the schema.</summary>
    public static JsonObject Select(JsonObject schema, JsonObject values)
    {
        var result = new JsonObject();
        foreach (var (name, value) in values)
        {
            var property = (schema["properties"] as JsonObject)?
                .FirstOrDefault(candidate => string.Equals(candidate.Key, name, StringComparison.OrdinalIgnoreCase));
            var (key, node) = property is { Value: JsonObject known }
                ? (property.Value.Key, known)
                : (name, schema["additionalProperties"] as JsonObject);
            if (node is null || value is null)
                continue;
            if (IsValue(node))
            {
                // Security gate: a page can set a secret, but no answer to a web server has its value.
                // <web-link-secret-value>
                if (IsSecret(node))
                    continue;
                // </web-link-secret-value>
                // An object in the place of a value is a mistake in the file. It could hold a secret, so it stays here.
                if (value is JsonValue || (value is JsonArray items && items.All(item => item is JsonValue)))
                    result[key] = value.DeepClone();
            }
            else if (value is JsonObject child)
            {
                result[key] = Select(node, child);
            }
        }

        return result;
    }

    // A colon separates the levels of a configuration key, so a name with a colon would address another setting.
    private static bool IsEntryName(string name)
        => !string.IsNullOrWhiteSpace(name) && !name.Contains(':', StringComparison.Ordinal);

    private static bool IsValue(JsonObject node)
        => Types(node) switch
        {
            ["string" or "integer" or "number" or "boolean"] => true,
            ["array"] => node["items"] is JsonObject items && Types(items) is ["string"],
            _ => false
        };

    private static string[] Types(JsonObject node)
        => (node["type"] switch
        {
            JsonArray types => types.Select(type => type!.GetValue<string>()),
            JsonValue type => [type.GetValue<string>()],
            _ => []
        }).Where(type => type != "null").ToArray();

    private static JsonObject Resolve(JsonObject root, string reference)
        => reference.Split('/').Skip(1).Aggregate((JsonNode?)root, (node, name) => node?[name]) as JsonObject
           ?? throw new InvalidOperationException($"The configuration schema has no node '{reference}'.");

    private static JsonObject Copy(JsonObject node)
    {
        var copy = node.DeepClone().AsObject();
        foreach (var keyword in StructureKeywords)
            copy.Remove(keyword);
        return copy;
    }

    private static JsonObject? WithDescription(JsonObject? result, JsonObject source)
    {
        if (result is not null && result["description"] is null)
            result["description"] = source["description"]?.DeepClone();
        return result;
    }

    // Silence would hide the setting from the operator. A test loads the schema, so an author sees this in the build.
    private static InvalidOperationException Unsupported(string path)
        => new($"The page cannot show the shape of the open setting '{path}'. Close it with {Annotation}, or add its shape to the page.");
}
