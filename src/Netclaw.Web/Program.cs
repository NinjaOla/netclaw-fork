// -----------------------------------------------------------------------
// <copyright file="Program.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Netclaw.Configuration;
using Netclaw.Web;

if (args is ["--version"])
{
    Console.WriteLine(BuildInfo.Version);
    return 0;
}

if (args.Length > 0)
{
    Console.Error.WriteLine("Usage: netclaw-web [--version]. Settings are in netclaw-web.json in the data folder (NETCLAW_WEB_HOME, default ~/.netclaw-web).");
    return 2;
}

var home = Environment.GetEnvironmentVariable($"{WebServerConfig.EnvironmentPrefix}HOME") is { Length: > 0 } folder
    ? Path.GetFullPath(folder)
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".netclaw-web");
WebServerConfig config;
WebApplication app;
try
{
    // The folder holds the certificate key and can hold the key of a speech server.
    if (OperatingSystem.IsWindows())
        Directory.CreateDirectory(home);
    else
        Directory.CreateDirectory(home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    config = WebServerConfig.Load(home);
    app = WebHosting.Build(config);
}
catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
{
    Console.Error.WriteLine($"netclaw-web cannot start.{Environment.NewLine}{ex.Message}");
    return 1;
}

app.Logger.LogInformation("The page is at {Url}. Access mode: {Mode}.", config.Access.PublicOrigin ?? config.Listen, config.Access.Mode);
if (config.Access.AllowedNetworks.Count > 0)
    app.Logger.LogWarning("Each client in {Networks} has Operator authority on each joined daemon, without a sign-in.", string.Join(", ", config.Access.AllowedNetworks));
if (config.DaemonListen is null)
    app.Logger.LogWarning("DaemonListen is not set, so no daemon can connect.");
try
{
    await app.StartAsync();
}
catch (IOException ex)
{
    // A port in use, or an address that this host does not have.
    Console.Error.WriteLine($"netclaw-web cannot start.{Environment.NewLine}{ex.Message}");
    await app.DisposeAsync();
    return 1;
}

await app.WaitForShutdownAsync();
await app.DisposeAsync();
return 0;
