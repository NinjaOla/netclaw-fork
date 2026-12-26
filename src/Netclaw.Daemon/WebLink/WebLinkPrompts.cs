// -----------------------------------------------------------------------
// <copyright file="WebLinkPrompts.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Text;
using Netclaw.Actors.Protocol;
using Netclaw.Configuration;
using Netclaw.Daemon.Services;

namespace Netclaw.Daemon.WebLink;

/// <summary>
/// Reads and saves the prompt files of the agent for the web chat page. A session reads them again for each turn,
/// so a change needs no restart. The built-in operating rules are a part of the program and are not a file.
/// </summary>
/// <param name="paths">The identity files.</param>
/// <param name="logger">Gets the names of the saved files, never their text.</param>
internal sealed class WebLinkPrompts(NetclawPaths paths, ILogger<WebLinkPrompts> logger)
{
    // Each turn sends these files to the model. JSON can make the text three times larger, and the hub of the page
    // accepts 512 KB.
    internal const int MaximumBytes = 128 * 1024;

    private const string NoFile = "none";

    private readonly Lock _saveLock = new();

    // The list is closed. A name from the web server only selects an entry, so it can never become a path.
    private readonly IReadOnlyList<PromptFile> _files =
    [
        new("SOUL.md", "Personality, tone, and what the agent knows about you. Each session uses it, also a public one.",
            paths.SoulPath, paths.PersonalityPath),
        new("AGENTS.md", "Mission, workflows, and rules of this agent. They follow the built-in rules. Each session uses it, also a public one.",
            paths.AgentsPath, null),
        new("TOOLING.md", "The host, its programs, and how to use them. A public session does not get it.",
            paths.ToolingPath, paths.UserPreferencesPath)
    ];

    public WebLinkPromptFiles Read(NamedWebLink link)
    {
        // Security gate: the page hides the files, but only this check stops a web server that asks for them.
        // <web-link-prompts-read-gate>
        if (!link.Config.AllowConfiguration)
            return new WebLinkPromptFiles([], WebLinkSettings.OffNotice(link));
        // </web-link-prompts-read-gate>

        try
        {
            return new WebLinkPromptFiles(_files.Select(file => file.Read()).ToList(), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Could not read the prompt files for the web chat.");
            return new WebLinkPromptFiles([], $"Couldn't read the prompt files: {ex.Message}");
        }
    }

    public WebLinkResult Save(NamedWebLink link, string name, string revision, string text)
    {
        // Security gate: see Read.
        // <web-link-prompts-save-gate>
        if (!link.Config.AllowConfiguration)
            return WebLinkResult.Refused(WebLinkSettings.OffNotice(link));
        // </web-link-prompts-save-gate>
        if (_files.FirstOrDefault(file => file.Name == name) is not { } file)
            return WebLinkResult.Refused($"The web chat cannot change '{name}'.");
        if (Encoding.UTF8.GetByteCount(text) > MaximumBytes)
            return WebLinkResult.Refused($"{name} is too large. The limit is {MaximumBytes / 1024} KB.");

        lock (_saveLock)
        {
            try
            {
                if (file.Read().Revision != revision)
                    return WebLinkResult.Refused($"{name} changed after the page read it. Load the files again.");
                AtomicFile.WriteThroughLink(
                    file.Path,
                    target => AtomicFile.WriteAllText(target, text, temp => AtomicFile.CopyUnixMode(target, temp)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Could not save {File} for the web chat.", name);
                return WebLinkResult.Refused($"Couldn't save {name}: {ex.Message}");
            }
        }

        logger.LogInformation("The web chat link {Link} changed {File}.", link.Name, name);
        return WebLinkResult.Accepted;
    }

    /// <param name="Name">The name on the link.</param>
    /// <param name="Description">The text for the page.</param>
    /// <param name="Path">The file that a save writes.</param>
    /// <param name="OlderPath">The agent uses this file while <paramref name="Path"/> does not exist.</param>
    private sealed record PromptFile(string Name, string Description, string Path, string? OlderPath)
    {
        public WebLinkPromptFile Read()
        {
            var used = File.Exists(Path) || !File.Exists(OlderPath) ? Path : OlderPath;
            if (!File.Exists(used))
                return new WebLinkPromptFile(Name, Description, NoFile, string.Empty);

            var bytes = File.ReadAllBytes(used);
            using var reader = new StreamReader(new MemoryStream(bytes));
            return new WebLinkPromptFile(Name, Description, ConfigReloadBaseline.HashNetclawJson(bytes)!, reader.ReadToEnd());
        }
    }
}
