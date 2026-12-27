// -----------------------------------------------------------------------
// <copyright file="SettingsDraft.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Netclaw.Actors.Protocol;

namespace Netclaw.Web;

public enum SettingKind
{
    Choice,
    Toggle,
    Whole,
    Number,
    Text,

    /// <summary>A text that the page can set and never read.</summary>
    Secret,

    /// <summary>A list of strings, one on each line.</summary>
    Lines,

    /// <summary>Fixed keys.</summary>
    Group,

    /// <summary>Keys that the operator names.</summary>
    Entries
}

/// <summary>
/// The settings form of one daemon. It knows JSON schema and no Netclaw setting: the daemon sends the schema, so
/// a daemon with a new setting needs no change here. The daemon checks each value, so this class only converts.
/// </summary>
public sealed class SettingsDraft
{
    private readonly JsonObject _values;
    private readonly HashSet<string> _overridden;
    private readonly HashSet<string> _storedSecrets;
    private readonly Dictionary<string, Edit> _edits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>> _added = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<string>> _removed = new(StringComparer.Ordinal);

    public SettingsDraft(WebLinkConfiguration configuration)
    {
        Revision = configuration.Revision ?? throw new FormatException("The settings have no revision.");
        Schema = Parse(configuration.Schema);
        _values = Parse(configuration.Values);
        _overridden = new HashSet<string>(configuration.Overridden, StringComparer.OrdinalIgnoreCase);
        _storedSecrets = new HashSet<string>(configuration.StoredSecrets ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public string Revision { get; }

    public JsonObject Schema { get; }

    public bool HasChanges => _edits.Count > 0 || _removed.Count > 0;

    public static SettingKind Kind(JsonObject schema)
        => schema switch
        {
            _ when schema["x-web-secret"] is JsonValue secret && secret.GetValue<bool>() => SettingKind.Secret,
            _ when schema["enum"] is JsonArray => SettingKind.Choice,
            _ when schema["properties"] is JsonObject => SettingKind.Group,
            _ when schema["additionalProperties"] is JsonObject => SettingKind.Entries,
            _ => Types(schema) switch
            {
                ["boolean"] => SettingKind.Toggle,
                ["integer"] => SettingKind.Whole,
                ["number"] => SettingKind.Number,
                ["array"] => SettingKind.Lines,
                _ => SettingKind.Text
            }
        };

    /// <summary>Makes "Max tool iterations per turn" from "MaxToolIterationsPerTurn".</summary>
    public static string Label(string name)
    {
        var label = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var startsWord = i > 0 && char.IsUpper(name[i]) && (!char.IsUpper(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1])));
            if (startsWord)
                label.Append(' ');
            var keepsCase = i == 0 || (i + 1 < name.Length && char.IsUpper(name[i + 1])) || (char.IsUpper(name[i - 1]) && !startsWord);
            label.Append(keepsCase ? name[i] : char.ToLowerInvariant(name[i]));
        }

        return label.ToString();
    }

    /// <summary>Returns the default of the schema as text, or null.</summary>
    public static string? Default(JsonObject schema) => schema["default"] is { } value ? ToText(value) : null;

    /// <summary>Returns the text in the input. An empty text means that the file does not have the setting, or an empty list.</summary>
    public string Text(IReadOnlyList<string> path)
        => _edits.TryGetValue(Key(path), out var edit) ? edit.Text ?? string.Empty : StoredText(path);

    /// <summary>False when the default applies. Only a list needs this, because an empty list is also a value.</summary>
    public bool IsSet(IReadOnlyList<string> path)
        => _edits.TryGetValue(Key(path), out var edit) ? edit.Text is not null : Find(path) is not null;

    /// <summary>Removes the value, so the default applies.</summary>
    public void UseDefault(IReadOnlyList<string> path, JsonObject schema)
    {
        if (Find(path) is null)
            _edits.Remove(Key(path));
        else
            _edits[Key(path)] = new Edit(path, schema, null);
    }

    public void Set(IReadOnlyList<string> path, JsonObject schema, string? text)
    {
        text ??= string.Empty;
        // An entry that the operator removed and then added again starts empty, so its stored text is no longer the base.
        if (text == StoredText(path))
            _edits.Remove(Key(path));
        else
            _edits[Key(path)] = new Edit(path, schema, text);
    }

    /// <summary>True when an environment variable or secrets.json supplies the value, so the file has no effect.</summary>
    public bool IsOverridden(IReadOnlyList<string> path) => _overridden.Contains(string.Join(':', path));

    /// <summary>True when the daemon has a value for this secret. The daemon does not send the value.</summary>
    public bool IsSecretStored(IReadOnlyList<string> path) => _storedSecrets.Contains(string.Join(':', path));

    public IReadOnlyList<string> Entries(IReadOnlyList<string> path)
    {
        var stored = Find(path) is JsonObject entries ? entries.Select(entry => entry.Key).ToList() : [];
        // The daemon does not send a secret, so an entry that has only secrets is known by their names.
        var prefix = string.Join(':', path) + ':';
        stored.AddRange(_storedSecrets
            .Where(secret => secret.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(secret => secret[prefix.Length..].Split(':')[0])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Except(stored, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList());
        var added = _added.Values.Where(entry => IsBelow(entry, path)).Select(entry => entry[^1]);
        return stored.Where(name => !_removed.ContainsKey(Key([.. path, name])))
            .Concat(added)
            .ToList();
    }

    /// <summary>Returns the reason when the name is not usable. A new entry is saved with its first value.</summary>
    public string? Add(IReadOnlyList<string> path, string? name)
    {
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Contains(':', StringComparison.Ordinal))
            return "Enter a name without a colon.";
        if (Entries(path).Contains(name, StringComparer.OrdinalIgnoreCase))
            return $"'{name}' exists already.";

        IReadOnlyList<string> entry = [.. path, name];
        // Add after Remove brings the stored entry back.
        if (!_removed.Remove(Key(entry)))
            _added[Key(entry)] = entry;
        return null;
    }

    public void Remove(IReadOnlyList<string> entry)
    {
        var key = Key(entry);
        foreach (var edit in _edits.Where(edit => edit.Key == key || edit.Key.StartsWith(key + Separator, StringComparison.Ordinal)).ToList())
            _edits.Remove(edit.Key);
        if (!_added.Remove(key))
            _removed[key] = entry;
    }

    /// <summary>Converts the edits to changes. Throws <see cref="FormatException"/> with a text for the operator.</summary>
    public IReadOnlyList<WebLinkSettingChange> GetChanges()
        => _removed.Values.Select(entry => new WebLinkSettingChange(entry, null))
            .Concat(_edits.Values.Select(edit => new WebLinkSettingChange(edit.Path, ToJson(edit))))
            .ToList();

    private static string? ToJson(Edit edit)
    {
        if (edit.Text is null)
            return null;
        // A missing access list can mean "all", so a cleared list must stay a list.
        if (string.IsNullOrWhiteSpace(edit.Text))
            return Kind(edit.Schema) == SettingKind.Lines ? "[]" : null;

        var text = edit.Text.Trim();
        JsonNode? value = Kind(edit.Schema) switch
        {
            SettingKind.Toggle => JsonValue.Create(bool.Parse(text)),
            SettingKind.Whole => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var whole)
                ? JsonValue.Create(whole)
                : throw new FormatException($"{string.Join('.', edit.Path)} must be a whole number."),
            SettingKind.Number => decimal.TryParse(
                text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number)
                ? JsonValue.Create(number)
                : throw new FormatException($"{string.Join('.', edit.Path)} must be a number, for example 0.5."),
            SettingKind.Lines => new JsonArray(text
                .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(line => (JsonNode?)JsonValue.Create(line)).ToArray()),
            _ => JsonValue.Create(text)
        };
        return value!.ToJsonString();
    }

    private string StoredText(IReadOnlyList<string> path) => Find(path) is { } value ? ToText(value) : string.Empty;

    private JsonNode? Find(IReadOnlyList<string> path)
        => path.Aggregate((JsonNode?)_values, (node, name) => (node as JsonObject)?[name]);

    private static string ToText(JsonNode value)
        => value switch
        {
            JsonArray items => string.Join('\n', items.Select(item => item?.ToString())),
            // JsonNode.ToString gives "true" for a boolean, and the content of a string without quotation marks.
            _ => value.ToString()
        };

    private static string[] Types(JsonObject schema)
        => (schema["type"] switch
        {
            JsonArray types => types.Select(type => type!.GetValue<string>()),
            JsonValue type => [type.GetValue<string>()],
            _ => []
        }).Where(type => type != "null").ToArray();

    private static bool IsBelow(IReadOnlyList<string> entry, IReadOnlyList<string> parent)
        => entry.Count == parent.Count + 1 && entry.Take(parent.Count).SequenceEqual(parent, StringComparer.Ordinal);

    // A name can contain each printable character, so a control character separates the levels.
    private const char Separator = '\u001f';

    private static string Key(IReadOnlyList<string> path) => string.Join(Separator, path);

    private static JsonObject Parse(string? json)
        => JsonNode.Parse(json ?? "null") as JsonObject ?? throw new FormatException("The daemon sent settings that are not a JSON object.");

    private sealed record Edit(IReadOnlyList<string> Path, JsonObject Schema, string? Text);
}
