// -----------------------------------------------------------------------
// <copyright file="SettingsDraftTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Netclaw.Actors.Protocol;
using Netclaw.Web.Components;
using Xunit;

namespace Netclaw.Web.Tests;

/// <summary>The form must work for settings that this program does not know, so the tests use an invented schema.</summary>
public sealed class SettingsDraftTests
{
    private const string Schema = """
        {"type":"object","properties":{"Future":{"type":"object","properties":{
          "Mode":{"type":"string","enum":["fast","slow"]},
          "On":{"type":["boolean","null"]},
          "Count":{"type":"integer","minimum":1},
          "Ratio":{"type":"number"},
          "Tags":{"type":"array","items":{"type":"string"}},
          "Name":{"type":["string","null"]},
          "Items":{"type":"object","additionalProperties":{"type":"object","properties":{"Size":{"type":"integer"}}}}
        }}}}
        """;

    private const string Values = """
        {"Future":{"Mode":"fast","On":true,"Count":3,"Ratio":0.5,"Tags":["a","b"],"Items":{"v1.5":{"Size":1},"old":{"Size":2}}}}
        """;

    private readonly SettingsDraft _draft = new(new WebLinkConfiguration("r1", Schema, Values, ["future:name"], null, null));

    [Theory]
    [InlineData("Mode", "fast", "slow", "\"slow\"")]
    [InlineData("On", "true", "false", "false")]
    [InlineData("Count", "3", " 7 ", "7")]
    [InlineData("Ratio", "0.5", "0.25", "0.25")]
    [InlineData("Tags", "a\nb", "a\r\n\n c ", "[\"a\",\"c\"]")]
    [InlineData("Tags", "a\nb", "", "[]")]
    [InlineData("Name", "", "x \"y\"", "\"x \\u0022y\\u0022\"")]
    [InlineData("Count", "3", "", null)]
    public void Text_becomes_the_json_type_of_the_schema(string name, string shown, string typed, string? json)
    {
        Assert.Equal(shown, _draft.Text(["Future", name]));
        Set(typed, "Future", name);

        var change = Assert.Single(_draft.GetChanges());
        Assert.Equal(["Future", name], change.Path);
        Assert.Equal(json, change.Json);
        Assert.Equal(typed, _draft.Text(["Future", name]));

        Set(shown, "Future", name);
        Assert.False(_draft.HasChanges);
    }

    [Theory]
    [InlineData("Count", "1.5")]
    [InlineData("Count", "many")]
    [InlineData("Ratio", "0,5")]
    public void Text_of_another_type_names_the_setting(string name, string typed)
    {
        Set(typed, "Future", name);
        Assert.Contains($"Future.{name}", Assert.Throws<FormatException>(() => _draft.GetChanges()).Message);
    }

    [Fact]
    public void Named_entries_can_be_added_changed_and_removed()
    {
        string[] items = ["Future", "Items"];
        Assert.NotNull(_draft.Add(items, "OLD"));
        Assert.NotNull(_draft.Add(items, "a:b"));
        Assert.NotNull(_draft.Add(items, " "));
        Assert.Null(_draft.Add(items, "new"));
        Set("9", "Future", "Items", "new", "Size");
        Set("5", "Future", "Items", "old", "Size");
        _draft.Remove(["Future", "Items", "old"]);

        Assert.Equal(["v1.5", "new"], _draft.Entries(items));
        // The change of the removed entry is gone, because it would create the entry again.
        Assert.Equal(["Future/Items/old=", "Future/Items/new/Size=9"], _draft.GetChanges().Select(change => $"{string.Join('/', change.Path)}={change.Json}"));

        _draft.Remove(["Future", "Items", "new"]);
        Assert.Null(_draft.Add(items, "old"));
        Assert.False(_draft.HasChanges);
        Assert.Equal("2", _draft.Text(["Future", "Items", "old", "Size"]));
    }

    [Fact]
    public void Default_of_a_list_is_not_an_empty_list()
    {
        var schema = (JsonObject)_draft.Schema["properties"]!["Future"]!["properties"]!["Tags"]!;
        Assert.True(_draft.IsSet(["Future", "Tags"]));
        _draft.UseDefault(["Future", "Tags"], schema);

        Assert.Equal((false, ""), (_draft.IsSet(["Future", "Tags"]), _draft.Text(["Future", "Tags"])));
        Assert.Null(Assert.Single(_draft.GetChanges()).Json);
        _draft.Set(["Future", "Tags"], schema, "a\nb");
        Assert.False(_draft.HasChanges);
    }

    [Fact]
    public void Entry_that_has_only_secrets_is_shown()
    {
        var draft = new SettingsDraft(new WebLinkConfiguration(
            "r1", """{"properties":{"Hooks":{"type":"object"}}}""", """{"Hooks":{"a":{}}}""", [], ["hooks:A:Url", "Hooks:b:Headers:X", "Hooks:b:Url"], null));

        Assert.Equal(["a", "b"], draft.Entries(["Hooks"]));
        Assert.Equal(["X"], draft.Entries(["Hooks", "b", "Headers"]));
        draft.Remove(["Hooks", "b"]);
        Assert.Equal(["a"], draft.Entries(["Hooks"]));
    }

    [Fact]
    public void Value_of_another_source_is_marked()
    {
        Assert.True(_draft.IsOverridden(["Future", "Name"]));
        Assert.False(_draft.IsOverridden(["Future", "Mode"]));
    }

    [Theory]
    [InlineData("MaxToolIterationsPerTurn", "Max tool iterations per turn")]
    [InlineData("ModelId", "Model id")]
    [InlineData("LLMTimeout", "LLM timeout")]
    [InlineData("Enabled", "Enabled")]
    public void Key_becomes_a_readable_label(string name, string label) => Assert.Equal(label, SettingsDraft.Label(name));

    private void Set(string text, params string[] path)
    {
        var node = _draft.Schema;
        foreach (var name in path)
            node = (JsonObject)(node["properties"]?[name] ?? node["additionalProperties"])!;
        _draft.Set(path, node, text);
    }
}

/// <summary>Reads and saves the settings of a scripted daemon over a real link.</summary>
public sealed class DaemonSettingsTests : IAsyncDisposable
{
    private readonly WebServerFixture _server = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask DisposeAsync() => _server.DisposeAsync();

    [Fact]
    public async Task Save_sends_the_changes_with_the_revision_and_shows_a_refusal()
    {
        await _server.StartAsync();
        var configuration = new WebLinkConfiguration("r1", """{"properties":{"New":{"type":"integer"}}}""", "{}", [], null, null);
        var daemon = await _server.ConnectAsync(await _server.JoinAsync("homelab"), configuration: configuration);
        Assert.True(Assert.Single(_server.Links.List()).AllowsConfiguration);

        var draft = await _server.Links.GetSettingsAsync("homelab", Ct);
        draft.Set(["New"], (JsonObject)draft.Schema["properties"]!["New"]!, "5");
        daemon.SendResult.SetResult(WebLinkResult.Refused("the daemon says no"));
        var error = await Assert.ThrowsAsync<ChatConnectionException>(
            () => _server.Links.SaveSettingsAsync("homelab", draft.Revision, draft.GetChanges(), Ct));

        Assert.Equal("the daemon says no", error.Message);
        var (revision, changes) = await daemon.Saves.Reader.ReadAsync(Ct);
        Assert.Equal("r1", revision);
        var change = Assert.Single(changes);
        Assert.Equal(["New"], change.Path);
        Assert.Equal("5", change.Json);
    }

    [Fact]
    public async Task Page_shows_a_setting_that_only_the_daemon_knows()
    {
        await _server.StartAsync();
        var configuration = new WebLinkConfiguration(
            "r1",
            """{"properties":{"Invented":{"type":"object","properties":{"WarpFactor":{"type":"integer","minimum":1,"maximum":9}}}}}""",
            """{"Invented":{"WarpFactor":7}}""", [], null, null);
        await _server.ConnectAsync(await _server.JoinAsync("homelab"), configuration: configuration);

        await using var services = new ServiceCollection().AddLogging().AddSingleton(_server.Links).BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var page = await renderer.RenderComponentAsync<SettingsPanel>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(SettingsPanel.Daemon)] = Assert.Single(_server.Links.List()) }));
            return page.ToHtmlString();
        });

        Assert.Contains("<summary>Invented</summary>", html);
        Assert.Contains("""<label for="setting-Invented-WarpFactor">Warp factor</label>""", html);
        Assert.Matches("""<input id="setting-Invented-WarpFactor"[^>]* value="7"[^>]*>""", html);
        Assert.Contains("From 1 to 9.", html);
    }

    [Fact]
    public async Task Prompt_file_goes_back_with_its_name_and_revision()
    {
        await _server.StartAsync();
        await _server.ConnectAsync(await _server.JoinAsync("homelab"));

        var file = Assert.Single(await _server.Links.GetPromptFilesAsync("homelab", Ct));
        // The largest text that a daemon accepts must fit in one message.
        var text = new string('å', 64 * 1024);
        var error = await Assert.ThrowsAsync<ChatConnectionException>(
            () => _server.Links.SavePromptFileAsync("homelab", file, text, Ct));
        Assert.Equal($"NEW.md/r1/{text}", error.Message);
    }

    [Fact]
    public void Secret_shows_only_that_it_is_stored_and_an_empty_input_changes_nothing()
    {
        var draft = new SettingsDraft(new WebLinkConfiguration(
            "r1", """{"properties":{"New":{"type":"string","x-web-secret":true}}}""", "{}", [], ["new"], null));
        var schema = (JsonObject)draft.Schema["properties"]!["New"]!;

        Assert.Equal(SettingKind.Secret, SettingsDraft.Kind(schema));
        Assert.Equal((true, ""), (draft.IsSecretStored(["New"]), draft.Text(["New"])));
        draft.Set(["New"], schema, "");
        Assert.False(draft.HasChanges);
        draft.Set(["New"], schema, "k");
        Assert.Equal("\"k\"", Assert.Single(draft.GetChanges()).Json);
    }

    [Fact]
    public async Task Daemon_without_permission_gives_its_reason()
    {
        await _server.StartAsync();
        await _server.ConnectAsync(await _server.JoinAsync("homelab"));

        Assert.False(Assert.Single(_server.Links.List()).AllowsConfiguration);
        var error = await Assert.ThrowsAsync<ChatConnectionException>(() => _server.Links.GetSettingsAsync("homelab", Ct));
        Assert.Equal("configuration is off", error.Message);
    }
}
