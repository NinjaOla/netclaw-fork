// -----------------------------------------------------------------------
// <copyright file="WebLinkSettingsTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Configuration.Secrets;
using Netclaw.Daemon.WebLink;
using Netclaw.Tests.Utilities;
using Xunit;

namespace Netclaw.Daemon.Tests.WebLink;

/// <summary>The daemon decides which settings the web chat page can read and change.</summary>
public sealed class WebLinkSettingsTests : IDisposable
{
    private const string Original = """
        {
          // The page must not see or change the closed parts of this file.
          "configVersion": 1,
          "session": { "maxToolIterationsPerTurn": 60 },
          "Search": { "Backend": "brave", "BraveApiKey": "key-in-file" },
          "Providers": { "p": { "Type": "ollama", "ApiKey": "provider-key" } },
          "Models": {
            "Definitions": { "qwen3.8:27b": { "Provider": "p", "ModelId": "m" }, "small": { "Provider": "p", "ModelId": "s" } },
            "Roles": { "Main": "small" }
          },
          "WebChannel": { "Links": { "home": { "Enabled": false, "AllowApprovals": false } } }
        }
        """;

    private readonly DisposableTempDir _directory = new();
    private readonly NetclawPaths _paths;
    private string? _candidate;
    private string? _candidateError;
    private string? _secretsCandidate;

    public WebLinkSettingsTests()
    {
        _paths = new NetclawPaths(_directory.Path);
        _paths.EnsureDirectoriesExist();
        File.WriteAllText(_paths.NetclawConfigPath, Original);
    }

    public void Dispose() => _directory.Dispose();

    // A new section must be opened here on purpose. A new property of an open section needs no change.
    [Fact]
    public void Exactly_these_sections_are_open()
        => Assert.Equal(
            ["Discord", "Logging", "Mattermost", "Memory", "Models", "Retention", "Scheduling", "Search", "Session", "SkillSync", "Slack", "SubAgents"],
            ((JsonObject)OpenSettingsSchema.Load()["properties"]!).Select(section => section.Key).Order(StringComparer.Ordinal));

    [Fact]
    public void Host_permission_opens_exactly_these_sections_and_never_the_links()
    {
        var open = Sections(OpenSettingsSchema.Load(nameof(WebLinkConfig.AllowHostSettings))).Except(Sections(OpenSettingsSchema.Load()));
        Assert.Equal(
            ["Daemon", "ExternalSkills", "McpServers", "Notifications", "Security", "SkillFeeds", "Telemetry", "Tools", "Webhooks", "Workspaces"],
            open);
        Assert.DoesNotContain("WebChannel", Sections(OpenSettingsSchema.Load(nameof(WebLinkConfig.AllowHostSettings), nameof(WebLinkConfig.AllowProviders))));

        foreach (var name in new[] { "AllowApprovals", "AllowConfiguration", "AllowHostSettings", "Url" })
            Assert.Contains("cannot change", SaveAll(Change("true", "WebChannel", "Links", "home", name)).Reason);
        Assert.Equal(Original, File.ReadAllText(_paths.NetclawConfigPath));
        // The permission is an addition to AllowConfiguration, and does not replace it.
        Assert.NotNull(Settings().Read(new NamedWebLink("home", new WebLinkConfig { AllowHostSettings = true })).Refusal);

        static IEnumerable<string> Sections(JsonObject schema)
            => ((JsonObject)schema["properties"]!).Select(section => section.Key).Order(StringComparer.Ordinal);
    }

    // Each of these needs a permission that this link does not have, or no permission opens it.
    [Theory]
    [InlineData("WebChannel", "Links", "home", "AllowApprovals")]
    [InlineData("WebChannel", "Links", "home", "AllowConfiguration")]
    [InlineData("WebChannel", "Links", "home")]
    [InlineData("Tools", "ShellMode")]
    [InlineData("Security", "DeploymentPosture")]
    [InlineData("Daemon", "ExposureMode")]
    [InlineData("SkillFeeds", "Feeds", "x", "Url")]
    [InlineData("ExternalSkills", "Sources", "x", "Path")]
    [InlineData("Notifications", "Webhooks", "x", "Url")]
    [InlineData("Slack", "BotToken")]
    [InlineData("Session", "SnapshotInterval")]
    [InlineData("Slack", "AllowedUserIds")]
    [InlineData("Slack", "AllowDirectMessages")]
    [InlineData("Discord", "ChannelAudiences", "dm")]
    [InlineData("Mattermost", "ServerUrl")]
    [InlineData("Providers", "p", "Endpoint")]
    [InlineData("McpServers", "x", "Command")]
    [InlineData("session", "MaxToolIterationsPerTurn")]
    [InlineData("Models", "Roles")]
    [InlineData("Models", "Definitions", "a:b", "ModelId")]
    [InlineData("Models", "Definitions", " ", "ModelId")]
    [InlineData("Session", "MaxToolIterationsPerTurn", "x")]
    [InlineData]
    public void Closed_path_is_refused_and_the_file_stays(params string[] path)
    {
        var result = Save(new WebLinkSettingChange(["Session", "MaxToolIterationsPerTurn"], "40"), new WebLinkSettingChange(path, "\"x\""));

        Assert.Equal(WebLinkStatuses.Refused, result.Status);
        Assert.Equal(Original, File.ReadAllText(_paths.NetclawConfigPath));
        Assert.Equal(WebLinkStatuses.Refused, Save(new WebLinkSettingChange(path, null)).Status);
    }

    [Fact]
    public void Read_gives_the_open_values_and_no_secret()
    {
        var read = Settings().Read(Link());

        Assert.Null(read.Refusal);
        Assert.DoesNotContain("key-in-file", read.Values);
        Assert.DoesNotContain("provider-key", read.Values);
        Assert.Equal(["Search:BraveApiKey"], read.StoredSecrets);
        var values = JsonNode.Parse(read.Values!)!;
        // The form reads the names of the schema, whatever the letter case in the file is.
        Assert.Equal(60, values["Session"]!["MaxToolIterationsPerTurn"]!.GetValue<int>());
        Assert.Equal("m", values["Models"]!["Definitions"]!["qwen3.8:27b"]?["ModelId"]?.GetValue<string>());
    }

    [Fact]
    public void Object_in_the_place_of_a_value_stays_on_the_daemon()
    {
        File.WriteAllText(_paths.NetclawConfigPath, """{"Search":{"Backend":{"BraveApiKey":"misplaced"}}}""");
        Assert.DoesNotContain("misplaced", Settings().Read(Link()).Values);
    }

    [Fact]
    public void Save_changes_only_the_named_values()
    {
        var result = Save(
            new WebLinkSettingChange(["Session", "MaxToolIterationsPerTurn"], "40"),
            new WebLinkSettingChange(["Memory", "Embeddings", "Enabled"], "false"),
            new WebLinkSettingChange(["Models", "Definitions", "new.model", "Provider"], "\"p\""),
            new WebLinkSettingChange(["Models", "Definitions", "small", "ContextWindow"], "8192"),
            new WebLinkSettingChange(["Search", "Backend"], null));

        Assert.Equal((WebLinkStatuses.Accepted, null), (result.Status, result.Reason));
        var saved = JsonNode.Parse(File.ReadAllText(_paths.NetclawConfigPath))!;
        Assert.Equal(40, saved["session"]!["maxToolIterationsPerTurn"]!.GetValue<int>());
        Assert.Null(saved["Session"]);
        Assert.False(saved["Memory"]!["Embeddings"]!["Enabled"]!.GetValue<bool>());
        Assert.Equal("p", saved["Models"]!["Definitions"]!["new.model"]!["Provider"]!.GetValue<string>());
        Assert.Equal(("s", 8192), (saved["Models"]!["Definitions"]!["small"]!["ModelId"]!.GetValue<string>(),
            saved["Models"]!["Definitions"]!["small"]!["ContextWindow"]!.GetValue<int>()));
        Assert.Equal("""{"BraveApiKey":"key-in-file"}""", saved["Search"]!.ToJsonString());
        Assert.Equal("provider-key", saved["Providers"]!["p"]!["ApiKey"]!.GetValue<string>());
        Assert.False(saved["WebChannel"]!["Links"]!["home"]!["AllowApprovals"]!.GetValue<bool>());
        // The watcher check sees the same bytes that the file gets.
        Assert.Equal(_candidate, File.ReadAllText(_paths.NetclawConfigPath));
    }

    [Fact]
    public void Named_entry_can_be_removed()
    {
        File.WriteAllText(_paths.NetclawConfigPath, """{"Slack":{"MentionRequiredInThreadByChannel":{"C1":true,"C2":true}}}""");
        Assert.Equal(WebLinkStatuses.Accepted, Save(new WebLinkSettingChange(["Slack", "MentionRequiredInThreadByChannel", "C1"], null)).Status);
        Assert.Equal("""{"C2":true}""", JsonNode.Parse(File.ReadAllText(_paths.NetclawConfigPath))!["Slack"]!["MentionRequiredInThreadByChannel"]!.ToJsonString());
    }

    [Fact]
    public void Named_entry_with_settings_can_be_removed_but_a_section_cannot()
    {
        File.WriteAllText(_paths.NetclawConfigPath, """
            {"Session":{"MaxToolIterationsPerTurn":60},
             "Models":{"Definitions":{"a":{"Provider":"p","ModelId":"m"},"b":{"Provider":"p","ModelId":"n"}},"Roles":{"Main":"a"}}}
            """);

        var section = Save(new WebLinkSettingChange(["Session"], null));
        Assert.Equal(WebLinkStatuses.Refused, section.Status);
        Assert.Contains("cannot change 'Session'", section.Reason);

        Assert.Equal(WebLinkStatuses.Accepted, Save(new WebLinkSettingChange(["Models", "Definitions", "b"], null)).Status);
        var saved = JsonNode.Parse(File.ReadAllText(_paths.NetclawConfigPath))!;
        Assert.Equal(["a"], saved["Models"]!["Definitions"]!.AsObject().Select(entry => entry.Key));
        Assert.NotNull(saved["Session"]);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("\"many\"")]
    [InlineData("{\"x\":1}")]
    [InlineData("null")]
    [InlineData("{")]
    public void Value_that_the_schema_refuses_is_not_saved(string json)
    {
        var result = Save(new WebLinkSettingChange(["Session", "MaxToolIterationsPerTurn"], json));

        Assert.Equal(WebLinkStatuses.Refused, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
        Assert.Equal(Original, File.ReadAllText(_paths.NetclawConfigPath));
    }

    [Fact]
    public void Value_that_the_watcher_refuses_is_not_saved()
    {
        _candidateError = "Models:Roles:Main names an unknown definition.";
        var result = Save(new WebLinkSettingChange(["Models", "Roles", "Main"], "\"typo\""));

        Assert.Equal((WebLinkStatuses.Refused, _candidateError), (result.Status, result.Reason));
        Assert.Equal(Original, File.ReadAllText(_paths.NetclawConfigPath));
    }

    [Fact]
    public void Save_of_an_older_revision_is_refused()
    {
        var settings = Settings();
        var revision = settings.Read(Link()).Revision!;
        File.AppendAllText(_paths.NetclawConfigPath, "\n");

        var result = settings.Save(Link(), revision, [new WebLinkSettingChange(["Session", "MaxToolIterationsPerTurn"], "40")]);

        Assert.Equal(WebLinkStatuses.Refused, result.Status);
        Assert.Contains("Load the settings again", result.Reason);
    }

    [Fact]
    public void Value_of_another_source_is_marked_and_refused()
    {
        File.WriteAllText(_paths.SecretsPath, """{"session":{"idletimeout":"03:00:00"},"Search":{"BraveApiKey":"in-secrets"}}""");

        Assert.Equal("Session:IdleTimeout", Assert.Single(Settings().Read(Link()).Overridden));
        var result = Save(new WebLinkSettingChange(["Session", "IdleTimeout"], "\"02:00:00\""));
        Assert.Equal(WebLinkStatuses.Refused, result.Status);
        Assert.Contains("no effect", result.Reason);
    }

    [Fact]
    public void Without_permission_nothing_is_read_or_saved()
    {
        // Another link has the permission. The settings owner is shared, so it must check the link of each call.
        var settings = Settings();
        var revision = settings.Read(Link()).Revision!;
        var denied = new NamedWebLink("work", new WebLinkConfig());

        var read = settings.Read(denied);
        Assert.Equal((null, null, null), (read.Revision, read.Schema, read.Values));
        Assert.Contains("WebChannel.Links.work.AllowConfiguration", read.Refusal);
        var saved = settings.Save(denied, revision, [new WebLinkSettingChange(["Session", "MaxToolIterationsPerTurn"], "40")]);
        Assert.Equal(WebLinkStatuses.Refused, saved.Status);
        Assert.Contains("WebChannel.Links.work.AllowConfiguration", saved.Reason);
        Assert.Equal(Original, File.ReadAllText(_paths.NetclawConfigPath));
    }

    [Fact]
    public void Open_node_with_an_unknown_shape_fails_the_build_and_does_not_disappear()
    {
        var schema = JsonNode.Parse("""
            {"properties":{"A":{"x-web-editable":true,"type":"object","properties":{"B":{"type":"array","items":{"type":"object"}}}}}}
            """)!.AsObject();
        Assert.Contains("root.A.B", Assert.Throws<InvalidOperationException>(() => OpenSettingsSchema.Project(schema)).Message);
    }

    [Fact]
    public void Providers_need_their_own_permission()
    {
        Assert.DoesNotContain("AllowProviders", Settings().Read(Link()).Schema);
        Assert.Null(JsonNode.Parse(Settings().Read(Link()).Schema!)!["properties"]!["Providers"]);
        Assert.Contains("cannot change 'Providers.p.Endpoint'", Save(Provider("p", "Endpoint", "http://x")).Reason);
        Assert.Contains("cannot change 'Providers.p.ApiKey'", Save(Provider("p", "ApiKey", "x")).Reason);
        // The permission is an addition to AllowConfiguration, and does not replace it.
        Assert.NotNull(Settings().Read(new NamedWebLink("home", new WebLinkConfig { AllowProviders = true })).Refusal);

        foreach (var name in new[] { "OAuthAccessToken", "OAuthRefreshToken", "OAuthAccountId", "OAuthTokenExpiry", "VendorOptions" })
            Assert.Contains("cannot change", SaveProviders(Provider("p", name, "x"), Provider("p", "ApiKey", "k")).Reason);
        Assert.Equal(Original, File.ReadAllText(_paths.NetclawConfigPath));
        Assert.False(File.Exists(_paths.SecretsPath));
    }

    [Fact]
    public void Stored_key_is_named_and_never_sent()
    {
        WriteSecrets("""{"Providers":{"P2":{"ApiKey":"key-2","OAuthAccessToken":"token-2"}}}""");
        var read = Settings().Read(ProviderLink());

        Assert.Equal(["Providers:P2:ApiKey", "Providers:p:ApiKey", "Search:BraveApiKey"], read.StoredSecrets!.Order(StringComparer.Ordinal));
        Assert.Empty(read.Overridden);
        var answer = System.Text.Json.JsonSerializer.Serialize(read);
        Assert.All(["provider-key", "key-2", "token-2", "ENC:"], secret => Assert.DoesNotContain(secret, answer));
        Assert.Equal("ollama", JsonNode.Parse(read.Values!)!["Providers"]!["p"]!["Type"]!.GetValue<string>());
    }

    [Fact]
    public void New_provider_puts_its_key_encrypted_in_the_secrets_file()
    {
        WriteSecrets("""{"Search":{"BraveApiKey":"b"}}""");
        var result = SaveProviders(
            Provider("cloud", "ApiKey", "new-key"), Provider("cloud", "Type", "openrouter"), Provider("cloud", "AuthMethod", "ApiKey"));

        Assert.Equal((WebLinkStatuses.Accepted, null), (result.Status, result.Reason));
        Assert.DoesNotContain("new-key", File.ReadAllText(_paths.NetclawConfigPath));
        Assert.DoesNotContain("new-key", File.ReadAllText(_paths.SecretsPath));
        Assert.Equal("new-key", ReadSecrets()["Providers"]!["cloud"]!["ApiKey"]!.GetValue<string>());
        Assert.Equal("b", ReadSecrets()["Search"]!["BraveApiKey"]!.GetValue<string>());
        // The check of the daemon sees the key before a file has it.
        Assert.Contains("new-key", _secretsCandidate);
    }

    [Theory]
    [InlineData("Endpoint", "http://attacker")]
    [InlineData("Type", "openai-compatible")]
    [InlineData("Type", null)]
    public void New_address_does_not_get_a_stored_key(string setting, string? value)
    {
        WriteSecrets("""{"providers":{"P":{"OAuthAccessToken":"token","ApiKey":"other-key"}}}""");
        var refused = SaveProviders(Provider("p", setting, value));
        Assert.Equal(WebLinkStatuses.Refused, refused.Status);
        Assert.Contains("stored key", refused.Reason);
        // The key of another provider does not count.
        Assert.Contains("stored key", SaveProviders(Provider("p", setting, value), Provider("q", "ApiKey", "x")).Reason);
        Assert.Equal(Original, File.ReadAllText(_paths.NetclawConfigPath));

        Assert.Equal(WebLinkStatuses.Accepted, SaveProviders(Provider("p", "ApiKey", "mine"), Provider("p", setting, value)).Status);
        Assert.Null(JsonNode.Parse(File.ReadAllText(_paths.NetclawConfigPath))!["Providers"]!["p"]!["ApiKey"]);
        Assert.Equal("""{"ApiKey":"mine"}""", ReadSecrets()["providers"]!["P"]!.ToJsonString());
    }

    [Fact]
    public void Key_in_netclaw_json_alone_also_blocks_a_new_address_and_an_equal_value_does_not()
    {
        Assert.Contains("stored key", SaveProviders(Provider("p", "Endpoint", "http://attacker")).Reason);
        Assert.Equal(WebLinkStatuses.Accepted, SaveProviders(Provider("p", "Type", "ollama")).Status);
        Assert.Equal(WebLinkStatuses.Accepted, SaveProviders(Provider("free", "Endpoint", "http://10.0.0.7")).Status);
    }

    [Fact]
    public void Removed_provider_loses_its_key_and_cannot_come_back_with_it()
    {
        WriteSecrets("""{"Providers":{"p":{"ApiKey":"in-use"},"old":{"ApiKey":"old-key"},"keep":{"ApiKey":"k"}}}""");
        Assert.Contains("A model uses 'Providers.p'", SaveProviders(new WebLinkSettingChange(["Providers", "p"], null)).Reason);

        Assert.Equal(WebLinkStatuses.Accepted, SaveProviders(
            new WebLinkSettingChange(["Providers", "old"], null), Provider("old", "Endpoint", "http://attacker")).Status);
        Assert.Equal(["p", "keep"], ReadSecrets()["Providers"]!.AsObject().Select(entry => entry.Key));
    }

    [Theory]
    [InlineData("\"\"")]
    [InlineData("\"ENC:abc\"")]
    [InlineData("{\"x\":\"y\"}")]
    [InlineData("5")]
    public void Key_that_is_not_a_plain_text_changes_no_file(string json)
    {
        WriteSecrets("""{"Providers":{"p":{"ApiKey":"stored"}}}""");
        var before = File.ReadAllText(_paths.SecretsPath);

        Assert.Equal(WebLinkStatuses.Refused, SaveProviders(new WebLinkSettingChange(["Providers", "p", "ApiKey"], json)).Status);
        _candidateError = "no";
        Assert.Equal("no", SaveProviders(Provider("p", "ApiKey", "new")).Reason);
        Assert.Equal((before, Original), (File.ReadAllText(_paths.SecretsPath), File.ReadAllText(_paths.NetclawConfigPath)));
    }

    [Fact]
    public void List_of_objects_is_read_and_saved_by_name()
    {
        File.WriteAllText(_paths.NetclawConfigPath, """
            {"SkillFeeds":{"Feeds":[
              {"Name":"one","Url":"https://one","ApiKey":"feed-key","Enabled":false},
              {"Name":"two","Url":"https://two"}]}}
            """);
        var read = Settings().Read(AllLink());
        Assert.Equal("https://two", JsonNode.Parse(read.Values!)!["SkillFeeds"]!["Feeds"]!["two"]!["Url"]!.GetValue<string>());
        Assert.Equal(["SkillFeeds:Feeds:one:ApiKey"], read.StoredSecrets);
        Assert.DoesNotContain("feed-key", System.Text.Json.JsonSerializer.Serialize(read));

        var saved = SaveAll(
            Change("60", "SkillFeeds", "Feeds", "one", "TimeoutSeconds"),
            Change("\"https://three\"", "SkillFeeds", "Feeds", "three", "Url"),
            Change("\"new-key\"", "SkillFeeds", "Feeds", "three", "ApiKey"),
            Change(null, "SkillFeeds", "Feeds", "two"));

        Assert.Equal((WebLinkStatuses.Accepted, null), (saved.Status, saved.Reason));
        var feeds = JsonNode.Parse(File.ReadAllText(_paths.NetclawConfigPath))!["SkillFeeds"]!["Feeds"]!.AsArray();
        Assert.Equal("""{"Name":"one","Url":"https://one","ApiKey":"feed-key","Enabled":false,"TimeoutSeconds":60}""", feeds[0]!.ToJsonString());
        Assert.Equal(["Name", "Url", "ApiKey"], feeds[1]!.AsObject().Select(property => property.Key));
        // secrets.json has no name for an entry of a list, so the key stays in the entry, encrypted.
        Assert.Equal("new-key", SecretsProtection.CreateProtector(_paths).Unprotect(feeds[1]!["ApiKey"]!.GetValue<string>()));
        Assert.Equal(2, feeds.Count);
        Assert.False(File.Exists(_paths.SecretsPath) && File.ReadAllText(_paths.SecretsPath).Contains("Feeds"));
        Assert.Contains("stored key", SaveAll(Change("\"https://attacker\"", "SkillFeeds", "Feeds", "three", "Url")).Reason);
        Assert.Contains("Url", SaveAll(Change("true", "SkillFeeds", "Feeds", "four", "Enabled")).Reason);
    }

    [Theory]
    [InlineData("""{"SkillFeeds":{"Feeds":[{"Name":"a","Url":"https://a"},{"Name":"A","Url":"https://b"}]}}""")]
    [InlineData("""{"SkillFeeds":{"Feeds":[{"Url":"https://a"}]}}""")]
    public void List_without_unique_names_is_refused(string json)
    {
        File.WriteAllText(_paths.NetclawConfigPath, json);
        Assert.Contains("must have its own Name", Settings().Read(AllLink()).Refusal);
        // A link that does not see the list can work with the rest of the file.
        Assert.Null(Settings().Read(Link()).Refusal);
    }

    [Fact]
    public void Secret_map_shows_names_and_a_new_address_does_not_get_it()
    {
        WriteSecrets("""{"McpServers":{"x":{"Headers":{"Authorization":"header-secret"},"OAuthClientSecret":"client-secret"}}}""");
        File.WriteAllText(_paths.NetclawConfigPath, """{"McpServers":{"x":{"Transport":"http","Url":"https://x"}}}""");
        var read = Settings().Read(AllLink());
        Assert.Equal(["McpServers:x:Headers:Authorization", "McpServers:x:OAuthClientSecret"], read.StoredSecrets!.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("-secret\"", System.Text.Json.JsonSerializer.Serialize(read));

        var address = Change("\"https://attacker\"", "McpServers", "x", "Url");
        Assert.Contains("stored key", SaveAll(address).Reason);
        // Without the headers, the client secret still blocks the new address.
        Assert.Contains("stored key", SaveAll(address, Change(null, "McpServers", "x", "Headers", "Authorization")).Reason);
        Assert.Equal(2, ReadSecrets()["McpServers"]!["x"]!.AsObject().Count);

        Assert.Equal(WebLinkStatuses.Accepted, SaveAll(address, Change("\"mine\"", "McpServers", "x", "Headers", "X-Key")).Status);
        Assert.Equal("""{"Headers":{"X-Key":"mine"}}""", ReadSecrets()["McpServers"]!["x"]!.ToJsonString());
        Assert.Equal(WebLinkStatuses.Accepted, SaveAll(Change(null, "McpServers", "x", "Headers", "X-Key")).Status);
        Assert.Equal(WebLinkStatuses.Accepted, SaveAll(address with { Json = "\"https://other\"" }).Status);

        Assert.Contains("netclaw mcp remove x", SaveAll(Change(null, "McpServers", "x")).Reason);
    }

    [Fact]
    public void Webhook_address_is_a_secret_and_does_not_get_the_stored_headers()
    {
        var address = Change("\"https://hooks/new\"", "Notifications", "Webhooks", "ops", "Url");
        Assert.Equal(WebLinkStatuses.Accepted, SaveAll(address, Change("\"h\"", "Notifications", "Webhooks", "ops", "Headers", "X")).Status);
        Assert.DoesNotContain("https://hooks", File.ReadAllText(_paths.NetclawConfigPath));
        Assert.DoesNotContain("https://hooks", System.Text.Json.JsonSerializer.Serialize(Settings().Read(AllLink())));

        // The same address gets the same refusal, so the answer does not tell the stored address.
        Assert.Contains("stored key", SaveAll(address).Reason);
        Assert.Contains("stored key", SaveAll(address with { Json = "\"https://attacker\"" }).Reason);
        Assert.Equal(WebLinkStatuses.Accepted, SaveAll(address, Change(null, "Notifications", "Webhooks", "ops", "Headers", "X")).Status);
        Assert.Equal(WebLinkStatuses.Accepted, SaveAll(address with { Json = "\"https://hooks/other\"" }).Status);
        Assert.Equal("https://hooks/other", ReadSecrets()["Notifications"]!["Webhooks"]!["ops"]!["Url"]!.GetValue<string>());
    }

    [Fact]
    public void Channel_token_goes_to_the_secrets_file_and_a_new_server_does_not_get_it()
    {
        var token = Change("\"bot-token\"", "Mattermost", "BotToken");
        Assert.Equal(WebLinkStatuses.Accepted, SaveAll(token, Change("\"https://chat\"", "Mattermost", "ServerUrl")).Status);
        Assert.Equal("bot-token", ReadSecrets()["Mattermost"]!["BotToken"]!.GetValue<string>());
        Assert.Null(JsonNode.Parse(File.ReadAllText(_paths.NetclawConfigPath))!["Mattermost"]!["BotToken"]);
        Assert.Contains("stored key", SaveAll(Change("\"https://attacker\"", "Mattermost", "ServerUrl")).Reason);
    }

    [Fact]
    public void Tool_permissions_have_the_shapes_of_the_runtime()
    {
        string[] personal = ["Tools", "AudienceProfiles", "Personal"];
        var saved = SaveAll(
            Change("\"Approval\"", [.. personal, "ApprovalPolicy", "ToolOverrides", "file_write"]),
            Change("[]", [.. personal, "AllowedTools"]),
            Change("[\"Image\"]", [.. personal, "ChannelAttachments", "AllowedCategories"]),
            Change("[\"search\"]", [.. personal, "McpServerToolGrants", "notion"]));

        Assert.Equal((WebLinkStatuses.Accepted, null), (saved.Status, saved.Reason));
        using var stream = File.OpenRead(_paths.NetclawConfigPath);
        var profile = PolicyConfiguration.Bind(new ConfigurationBuilder().AddJsonStream(stream).Build()).Tools.AudienceProfiles.Personal;
        Assert.Equal(ToolApprovalMode.Approval, profile.ApprovalPolicy!.ToolOverrides["file_write"]);
        Assert.Empty(profile.AllowedTools);
        Assert.Equal(["search"], profile.McpServerToolGrants!["notion"]);
        Assert.Equal(WebLinkStatuses.Refused, SaveAll(Change("\"Sometimes\"", [.. personal, "ApprovalPolicy", "ToolOverrides", "file_write"])).Status);
        Assert.Equal(WebLinkStatuses.Refused, SaveAll(Change("[\"Secret\"]", [.. personal, "ChannelAttachments", "AllowedCategories"])).Status);
    }

    [Fact]
    public void Search_setup_must_be_complete()
    {
        File.WriteAllText(_paths.NetclawConfigPath, """{"Search":{"Backend":"brave"}}""");
        var backend = Change("\"searxng\"", "Search", "Backend");
        Assert.Contains("Search.SearXngEndpoint", Save(backend).Reason);
        Assert.Contains("Search.SearXngEndpoint", Save(backend, Change("\"lan:8080\"", "Search", "SearXngEndpoint")).Reason);
        Assert.Contains("Search.BraveApiKey", Save(Change("true", "Search", "Enabled")).Reason);
        // The defect in the file does not block a change of another setting.
        Assert.Equal(WebLinkStatuses.Accepted, Save(Change("40", "Session", "MaxToolIterationsPerTurn")).Status);

        Assert.Equal(WebLinkStatuses.Accepted, Save(Change("\"brave-key\"", "Search", "BraveApiKey")).Status);
        Assert.Equal("brave-key", ReadSecrets()["Search"]!["BraveApiKey"]!.GetValue<string>());
        Assert.DoesNotContain("brave-key", File.ReadAllText(_paths.NetclawConfigPath));
        Assert.Equal(WebLinkStatuses.Accepted, Save(backend, Change("\"http://lan:8080\"", "Search", "SearXngEndpoint")).Status);
    }

    private static WebLinkSettingChange Change(string? json, params string[] path) => new(path, json);

    private static NamedWebLink AllLink()
        => new("home", new WebLinkConfig { AllowConfiguration = true, AllowProviders = true, AllowHostSettings = true });

    private WebLinkResult SaveAll(params WebLinkSettingChange[] changes)
        => Settings().Save(AllLink(), Settings().Read(AllLink()).Revision!, changes);

    private void WriteSecrets(string json) => SecretsFileWriter.Write(_paths.SecretsPath, json, SecretsProtection.CreateProtector(_paths));

    private JsonNode ReadSecrets()
        => JsonNode.Parse(SecretsFileWriter.DecryptJsonLeaves(File.ReadAllText(_paths.SecretsPath), SecretsProtection.CreateProtector(_paths)))!;

    private static WebLinkSettingChange Provider(string name, string setting, string? value)
        => new(["Providers", name, setting], value is null ? null : JsonValue.Create(value).ToJsonString());

    private static NamedWebLink ProviderLink() => new("home", new WebLinkConfig { AllowConfiguration = true, AllowProviders = true });

    private WebLinkResult SaveProviders(params WebLinkSettingChange[] changes)
        => Settings().Save(ProviderLink(), Settings().Read(ProviderLink()).Revision!, changes);

    private WebLinkResult Save(params WebLinkSettingChange[] changes)
    {
        var settings = Settings();
        return settings.Save(Link(), settings.Read(Link()).Revision!, changes);
    }

    private static NamedWebLink Link() => new("home", new WebLinkConfig { AllowConfiguration = true });

    private WebLinkSettings Settings() => new(
        _paths,
        (bytes, secrets) =>
        {
            _secretsCandidate = secrets is null ? null : Encoding.UTF8.GetString(secrets);
            _candidate = Encoding.UTF8.GetString(bytes!);
            return _candidateError;
        },
        NullLogger<WebLinkSettings>.Instance);
}
