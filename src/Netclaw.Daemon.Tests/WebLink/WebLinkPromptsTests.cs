// -----------------------------------------------------------------------
// <copyright file="WebLinkPromptsTests.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Microsoft.Extensions.Logging.Abstractions;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Daemon.WebLink;
using Netclaw.Tests.Utilities;
using Xunit;

namespace Netclaw.Daemon.Tests.WebLink;

// Netclaw.Actors.MutationTests compiles this file too, for the web-link gate.
public sealed class WebLinkPromptsTests : IDisposable
{
    private static readonly NamedWebLink Permitted = new("home", new WebLinkConfig { AllowConfiguration = true });
    private static readonly NamedWebLink Denied = new("work", new WebLinkConfig());

    private readonly DisposableTempDir _directory = new();
    private readonly NetclawPaths _paths;
    private readonly WebLinkPrompts _prompts;

    public WebLinkPromptsTests()
    {
        _paths = new NetclawPaths(_directory.Path);
        _paths.EnsureDirectoriesExist();
        File.WriteAllText(_paths.SoulPath, "I am Klaw.");
        _prompts = new WebLinkPrompts(_paths, NullLogger<WebLinkPrompts>.Instance);
    }

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void Saved_text_reaches_the_next_system_prompt()
    {
        var provider = new FileSystemPromptProvider(_paths);
        Assert.Equal("I am Klaw.", Get("SOUL.md").Text);

        foreach (var name in new[] { "SOUL.md", "AGENTS.md", "TOOLING.md" })
            Assert.Equal(WebLinkResult.Accepted, _prompts.Save(Permitted, name, Get(name).Revision, $"New text of {name}: æøå"));

        var prompt = provider.GetSystemPrompt(TrustAudience.Personal);
        Assert.All(_prompts.Read(Permitted).Files, file => Assert.Contains($"New text of {file.Name}: æøå", prompt));
        Assert.DoesNotContain("I am Klaw.", prompt);
    }

    [Fact]
    public void Save_of_an_older_revision_is_refused()
    {
        var revision = Get("SOUL.md").Revision;
        File.WriteAllText(_paths.SoulPath, "Changed on the host.");

        var result = _prompts.Save(Permitted, "SOUL.md", revision, "From the page.");

        Assert.Equal(WebLinkStatuses.Refused, result.Status);
        Assert.Contains("Load the files again", result.Reason);
        Assert.Equal("Changed on the host.", File.ReadAllText(_paths.SoulPath));
    }

    [Theory]
    [InlineData("../config/netclaw.json")]
    [InlineData("../config/secrets.json")]
    [InlineData("soul/detail.md")]
    [InlineData("soul.md")]
    [InlineData("")]
    public void Name_outside_the_list_is_refused(string name)
    {
        Assert.Equal(WebLinkStatuses.Refused, _prompts.Save(Permitted, name, "none", "x").Status);
        Assert.False(File.Exists(Path.Combine(_paths.IdentityDirectory, name)));
    }

    [Fact]
    public void Text_over_the_limit_is_refused()
    {
        var revision = Get("SOUL.md").Revision;
        var limit = new string('x', WebLinkPrompts.MaximumBytes);
        Assert.Contains("too large", _prompts.Save(Permitted, "SOUL.md", revision, limit + "x").Reason);
        Assert.Equal(WebLinkResult.Accepted, _prompts.Save(Permitted, "SOUL.md", revision, limit));
    }

    [Fact]
    public void Text_of_an_older_installation_is_shown_until_the_first_save()
    {
        File.Delete(_paths.SoulPath);
        Directory.CreateDirectory(_paths.SoulDirectory);
        File.WriteAllText(_paths.PersonalityPath, "Older text.");

        Assert.Equal("Older text.", Get("SOUL.md").Text);
        Assert.Equal(WebLinkResult.Accepted, _prompts.Save(Permitted, "SOUL.md", Get("SOUL.md").Revision, "New text."));
        Assert.Equal("New text.", Get("SOUL.md").Text);
        Assert.Equal("Older text.", File.ReadAllText(_paths.PersonalityPath));
    }

    [Fact]
    public void Without_permission_nothing_is_read_or_saved()
    {
        var read = _prompts.Read(Denied);
        Assert.Empty(read.Files);
        Assert.Contains("WebChannel.Links.work.AllowConfiguration", read.Refusal);

        var saved = _prompts.Save(Denied, "SOUL.md", Get("SOUL.md").Revision, "x");
        Assert.Equal(WebLinkStatuses.Refused, saved.Status);
        Assert.Contains("WebChannel.Links.work.AllowConfiguration", saved.Reason);
        Assert.Equal("I am Klaw.", File.ReadAllText(_paths.SoulPath));
    }

    private WebLinkPromptFile Get(string name) => _prompts.Read(Permitted).Files.Single(file => file.Name == name);
}
