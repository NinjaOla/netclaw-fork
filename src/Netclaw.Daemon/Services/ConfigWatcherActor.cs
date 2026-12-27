// -----------------------------------------------------------------------
// <copyright file="ConfigWatcherActor.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Diagnostics;
using System.Security.Cryptography;
using Akka.Actor;
using Akka.DependencyInjection;
using Akka.Event;
using Akka.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netclaw.Configuration;
using Netclaw.Daemon.Configuration;
using Netclaw.Providers;

namespace Netclaw.Daemon.Services;

internal sealed record ConfigReloadBaseline(
    string? NetclawJsonHash,
    IReadOnlyDictionary<string, string?> LowerPriorityConfiguration)
{
    internal static byte[]? ReadNetclawJson(NetclawPaths paths)
    {
        try
        {
            return File.ReadAllBytes(paths.NetclawConfigPath);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"Failed to load configuration from file '{paths.NetclawConfigPath}'.", ex);
        }
    }

    internal static string? HashNetclawJson(byte[]? bytes) =>
        bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));

    internal static ConfigReloadBaseline Load(
        IConfigurationManager configuration, NetclawPaths paths, byte[]? netclawJson)
    {
        var lowerPriority = configuration.AsEnumerable()
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);
        // ConfigurationManager consumes this stream during Add, before its disposal.
        using var stream = netclawJson is null ? null : new MemoryStream(netclawJson, writable: false);
        configuration.AddNetclawDaemonSources(paths, stream);
        return new ConfigReloadBaseline(HashNetclawJson(netclawJson), lowerPriority);
    }
}

/// <summary>
/// Decides if the daemon can start with a new netclaw.json. The config watcher and the settings of the web chat
/// use it, so no save can write a file that the watcher refuses.
/// </summary>
internal sealed class ConfigCandidateCheck(
    NetclawPaths paths,
    ConfigReloadBaseline baseline,
    IEnumerable<ILlmProviderPlugin> plugins,
    IModelCapabilityResolver capabilities,
    ILoggerFactory loggerFactory,
    TimeProvider timeProvider)
{
    private readonly ILogger _logger = loggerFactory.CreateLogger<ConfigCandidateCheck>();

    /// <summary>Returns the error text, or null when the daemon can use the content.</summary>
    /// <param name="netclawJson">The content of netclaw.json, or null when there is no file.</param>
    public string? Check(byte[]? netclawJson) => Check(netclawJson, secretsJson: null);

    /// <param name="netclawJson">The content of netclaw.json, or null when there is no file.</param>
    /// <param name="secretsJson">The new content of secrets.json, or null to use the file.</param>
    public string? Check(byte[]? netclawJson, byte[]? secretsJson)
    {
        try
        {
            using var candidate = new ConfigurationManager();
            candidate.AddInMemoryCollection(baseline.LowerPriorityConfiguration);
            using var stream = netclawJson is null ? null : new MemoryStream(netclawJson, writable: false);
            if (secretsJson is null)
            {
                candidate.AddNetclawDaemonSources(paths, stream);
            }
            else
            {
                using var secrets = new MemoryStream(secretsJson, writable: false);
                candidate.AddNetclawDaemonSources(paths, stream, secrets);
            }

            var check = ModelConfigurationValidation.Check(candidate);
            if (check.Error is not null)
                return check.Error;
            string? reason = null;
            if (check.Valid is { } valid && valid.Validation.Status == ProviderRuntimeStatus.Valid)
                reason = new ProviderPluginFactory(valid.Providers, plugins.ToArray(), capabilities, loggerFactory, timeProvider)
                    .Validate(valid.Models);
            // A webhook with no Url stops the reload, as an invalid model does.
            reason ??= NotificationsConfigValidator.Check(candidate);
            reason ??= WebChannelConfigValidator.Check(candidate);
            reason ??= CheckTelemetry(candidate) ?? CheckExposure(candidate);
            if (reason is null)
                BindStartupSettings(candidate);
            return reason;
        }
        catch (InvalidDataException ex)
        {
            return DaemonConfigurationSources.DescribeLoadFailure(ex);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "The configuration check threw.");
            return $"netclaw.json could not be checked: {FirstLine(ex.Message)}";
        }
    }

    private static string? CheckTelemetry(ConfigurationManager candidate)
    {
        var options = candidate.GetSection(TelemetryOptions.SectionName).Get<TelemetryOptions>() ?? new TelemetryOptions();
        return new TelemetryOptionsValidator().Validate(name: null, options) is { Failed: true } invalid ? invalid.FailureMessage : null;
    }

    // Startup stops on each of these. It also needs a paired device for a remote mode, and it makes one itself.
    private static string? CheckExposure(ConfigurationManager candidate)
    {
        var config = DaemonConfig.BindFromConfiguration(candidate.GetSection("Daemon"));
        var issue = DaemonExposureValidator.Validate(config, hasRemoteAuthenticationPath: true).FirstOrDefault()
                    ?? DaemonExposureValidator.GetMissingRequiredProcessIssue(config, name => Process.GetProcessesByName(name).Length > 0);
        return issue is null ? null : $"{issue.Message} {issue.Remediation}";
    }

    // Startup binds these types before the host runs. A value that does not bind would stop the daemon after the
    // restart, and the watcher could not repair that. The binder names the setting in its exception.
    private static void BindStartupSettings(ConfigurationManager candidate)
    {
        _ = SessionConfig.BindFromConfiguration(candidate.GetSection("Session"));
        _ = candidate.GetSection("Memory").Get<MemoryConfig>();
        _ = candidate.GetSection("Search").Get<SearchConfig>();
        _ = candidate.GetSection("SubAgents").Get<SubAgentConfig>();
        _ = candidate.GetSection("SkillSync").Get<SkillSyncConfig>();
        _ = candidate.GetSection("Scheduling").Get<SchedulingConfig>();
        _ = candidate.GetSection("Webhooks").Get<WebhooksConfig>();
        _ = candidate.GetSection("SkillFeeds").Get<SkillFeedsConfig>();
        _ = candidate.GetSection("ExternalSkills").Get<ExternalSkillsConfig>();
        _ = candidate.GetSection("McpServers").Get<Dictionary<string, McpServerEntry>>();
        _ = PolicyConfiguration.Bind(candidate);
    }

    private static string FirstLine(string message)
    {
        var end = message.IndexOfAny(['\r', '\n']);
        return end < 0 ? message : message[..end];
    }
}

/// <summary>Owns config events, debounce, validation, and restart admission for one host generation.</summary>
internal sealed class ConfigWatcherActor : ReceiveActor, IWithTimers
{
    private const string ReloadTimerKey = "config-reload";
    private readonly ILoggingAdapter _log = Context.GetLogger();
    private readonly NetclawPaths _paths;
    private readonly ConfigReloadBaseline _baseline;
    private readonly IDaemonRestartCoordinator _restartCoordinator;
    private readonly RejectedConfigState _rejectedConfig;
    private readonly ConfigCandidateCheck _candidateCheck;
    private readonly IHostApplicationLifetime _applicationLifetime;
    private readonly Func<string, IActorRef, IDisposable> _subscribeFileEvents;
    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private IDisposable? _watcher;
    private CancellationTokenRegistration _applicationStartedRegistration;
    private (string Reason, string? Content)? _lastRejection;
    private bool _hostStarted;
    private bool _reloadDue;
    private bool _restartRequested;

    public ConfigWatcherActor(
        NetclawPaths paths,
        ConfigReloadBaseline baseline,
        IDaemonRestartCoordinator restartCoordinator,
        RejectedConfigState rejectedConfig,
        ConfigCandidateCheck candidateCheck,
        IHostApplicationLifetime applicationLifetime,
        Func<string, IActorRef, IDisposable> subscribeFileEvents)
    {
        _paths = paths;
        _baseline = baseline;
        _restartCoordinator = restartCoordinator;
        _rejectedConfig = rejectedConfig;
        _candidateCheck = candidateCheck;
        _applicationLifetime = applicationLifetime;
        _subscribeFileEvents = subscribeFileEvents;

        Receive<ConfigChanged>(OnConfigChanged);
        Receive<Status.Failure>(failure => StopHost(failure.Cause));
        ReceiveAsync<HostStarted>(_ =>
        {
            _hostStarted = true;
            return TryReloadAsync();
        });
        ReceiveAsync<ReloadDue>(_ =>
        {
            _reloadDue = true;
            return TryReloadAsync();
        });
    }

    public ITimerScheduler Timers { get; set; } = null!;

    protected override void PreStart()
    {
        base.PreStart();
        var self = Self;
        try
        {
            Directory.CreateDirectory(_paths.ConfigDirectory);
            _watcher = _subscribeFileEvents(_paths.ConfigDirectory, self);
            _log.Info("Config hot-reload watching: {ConfigDir}", _paths.ConfigDirectory);
        }
        catch (Exception ex)
        {
            StopHost(ex);
            return;
        }

        try
        {
            var currentHash = ConfigReloadBaseline.HashNetclawJson(ConfigReloadBaseline.ReadNetclawJson(_paths));
            if (NeedsStartupReload(_baseline.NetclawJsonHash, currentHash))
                ScheduleReload();
        }
        catch (InvalidDataException ex)
        {
            Reject(DaemonConfigurationSources.DescribeLoadFailure(ex), null);
        }

        _applicationStartedRegistration = _applicationLifetime.ApplicationStarted.Register(
            () => self.Tell(HostStarted.Instance));
    }

    internal static bool NeedsStartupReload(string? loadedHash, string? currentHash)
    {
        if (currentHash is null)
            return false;
        // config-startup-reconciliation:begin
        return loadedHash != currentHash;
        // config-startup-reconciliation:end
    }

    private void OnConfigChanged(ConfigChanged change)
    {
        if (_restartRequested)
            return;

        if (change.Name == "netclaw.json" &&
            change.Kind is WatcherChangeTypes.Changed or WatcherChangeTypes.Created or WatcherChangeTypes.Renamed)
            ScheduleReload();
        else if (change.Name == "netclaw.json" && change.Kind == WatcherChangeTypes.Deleted ||
                 change.OldName == "netclaw.json" && change.Kind == WatcherChangeTypes.Renamed)
            _log.Warning("Config file deleted or renamed away. Keeping current config.");
    }

    private void ScheduleReload()
    {
        _reloadDue = false;
        Timers.StartSingleTimer(ReloadTimerKey, ReloadDue.Instance, TimeSpan.FromMilliseconds(500));
    }

    private async Task TryReloadAsync()
    {
        if (!_hostStarted || !_reloadDue || _restartRequested)
            return;
        _reloadDue = false;

        string? contentHash = null;
        string? reason;
        try
        {
            var bytes = ConfigReloadBaseline.ReadNetclawJson(_paths);
            contentHash = ConfigReloadBaseline.HashNetclawJson(bytes);
            reason = _candidateCheck.Check(bytes);
        }
        catch (InvalidDataException ex)
        {
            reason = DaemonConfigurationSources.DescribeLoadFailure(ex);
        }

        if (reason is not null)
        {
            Reject(reason, contentHash);
            return;
        }

        _rejectedConfig.Clear();
        _lastRejection = null;
        _restartRequested = true;
        try
        {
            _log.Info("Config valid. Starting coordinated daemon restart.");
            await _restartCoordinator.RequestConfigRestartAsync(_lifetimeCancellation.Token);
        }
        catch (Exception ex)
        {
            _restartRequested = false;
            _log.Error(ex, "Config reload failed. Keeping previous config.");
        }
    }

    private void Reject(string reason, string? contentHash)
    {
        _rejectedConfig.Reject(reason);
        var rejection = (reason, contentHash);
        if (rejection == _lastRejection)
        {
            _log.Debug("Config is still rejected: {Reason}", reason);
            return;
        }

        _lastRejection = rejection;
        _log.Warning(
            "Config validation failed. {Reason} Keeping the running config: no change from netclaw.json is applied until it is fixed.",
            reason);
    }

    private void StopHost(Exception cause)
    {
        _log.Error(cause, "Config watcher failed. Stopping the daemon.");
        _applicationLifetime.StopApplication();
        Context.Stop(Self);
    }

    protected override void PostStop()
    {
        try
        {
            using (_watcher)
            using (_applicationStartedRegistration)
            using (_lifetimeCancellation)
                _lifetimeCancellation.Cancel();
        }
        finally
        {
            base.PostStop();
        }
    }

    internal sealed record ConfigChanged(WatcherChangeTypes Kind, string? Name, string? OldName)
        : INoSerializationVerificationNeeded;

    internal sealed class HostStarted : INoSerializationVerificationNeeded
    {
        public static HostStarted Instance { get; } = new();
        private HostStarted() { }
    }

    private sealed class ReloadDue : INoSerializationVerificationNeeded
    {
        public static ReloadDue Instance { get; } = new();
        private ReloadDue() { }
    }
}

internal static class ConfigWatcherActorHostingExtensions
{
    public static AkkaConfigurationBuilder WithConfigWatcherActor(this AkkaConfigurationBuilder builder) =>
        builder.StartActors((system, registry, resolver) =>
        {
            var actor = system.ActorOf(resolver.Props<ConfigWatcherActor>(
                (Func<string, IActorRef, IDisposable>)SubscribeFileEvents), "config-watcher");
            registry.Register<ConfigWatcherActor>(actor);
        });

    private static IDisposable SubscribeFileEvents(string directory, IActorRef target)
    {
        var watcher = new FileSystemWatcher(directory);
        try
        {
            watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.FileName;
            watcher.Changed += (_, e) => target.Tell(new ConfigWatcherActor.ConfigChanged(e.ChangeType, e.Name, null));
            watcher.Created += (_, e) => target.Tell(new ConfigWatcherActor.ConfigChanged(e.ChangeType, e.Name, null));
            watcher.Deleted += (_, e) => target.Tell(new ConfigWatcherActor.ConfigChanged(e.ChangeType, e.Name, null));
            watcher.Renamed += (_, e) => target.Tell(new ConfigWatcherActor.ConfigChanged(e.ChangeType, e.Name, e.OldName));
            watcher.Error += (_, e) => target.Tell(new Status.Failure(e.GetException()));
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            watcher.Dispose();
            throw;
        }
    }
}
