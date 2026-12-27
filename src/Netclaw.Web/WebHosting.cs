// -----------------------------------------------------------------------
// <copyright file="WebHosting.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Xml.Linq;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Net.Http.Headers;
using Netclaw.Actors.Protocol;
using Netclaw.Web.Components;

namespace Netclaw.Web;

/// <summary>What the page shows for a join. <paramref name="Fingerprint"/> is null when there is no daemon listener.</summary>
internal sealed record DaemonJoinInfo(string Url, string? Fingerprint);

/// <summary>Builds the web server: the page listener for the browser, and the daemon listener for the links.</summary>
internal static class WebHosting
{
    private const string DaemonPath = "/daemon";
    private const int MaxEnrollBytes = 4 * 1024;

    // One frame holds one output, and a joined daemon is trusted to send long replies and tool results.
    private const int MaxDaemonMessageBytes = 16 * 1024 * 1024;

    // Blazor sets styles through the DOM API, which this policy permits. Nothing inline and nothing remote loads.
    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; img-src 'self' data:; " +
        "media-src 'self' blob:; form-action 'self'; base-uri 'self'; frame-ancestors 'none'";

    private static readonly Dictionary<string, string> AssetTypes = new(StringComparer.Ordinal)
    {
        ["app.css"] = "text/css; charset=utf-8",
        ["app.js"] = "text/javascript; charset=utf-8",
        ["capture-worklet.js"] = "text/javascript; charset=utf-8",
        ["blazor.web.js"] = "text/javascript; charset=utf-8",
        ["icon.svg"] = "image/svg+xml",
    };

    /// <param name="config">Settings that passed <see cref="WebServerConfig.Validate"/>.</param>
    /// <param name="configure">Replaces services in a test.</param>
    public static WebApplication Build(WebServerConfig config, Action<IServiceCollection>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = config.Home });
        // Read both files now, so a damaged one stops the start.
        var store = new DaemonStore(config.Home);
        var certificate = config.DaemonListen is null ? null : DaemonCertificate.LoadOrCreate(config.Home, TimeProvider.System);

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Listen(ParseListener(config.Listen, Uri.UriSchemeHttp), listener => Mark(listener, servesDaemons: false));
            if (certificate is not null)
            {
                kestrel.Listen(ParseListener(config.DaemonListen!, Uri.UriSchemeHttps), listener =>
                {
                    Mark(listener, servesDaemons: true);
                    listener.UseHttps(certificate.Certificate);
                });
            }
        });

        var services = builder.Services;
        if (certificate is not null)
            services.AddSingleton(certificate);
        services.AddSingleton(new DaemonJoinInfo(JoinUrl(config), certificate?.Fingerprint));
        services.AddSingleton(config);
        services.AddSingleton(config.Voice);
        services.AddSingleton(new PageAccess(config.Access));
        services.AddSingleton(store);
        services.AddSingleton<DaemonEnrollment>();
        services.AddSingleton<DaemonLinks>();
        services.AddSingleton<SpeechClients>();
        services.AddSingleton(TimeProvider.System);
        // The keys protect only the state of an open page, which a restart ends. The server writes no key file.
        services.AddDataProtection();
        // One line for each request hides the joins and the link changes.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        // It warns that a key is not encrypted on disk. No key goes to disk here.
        builder.Logging.AddFilter("Microsoft.AspNetCore.DataProtection", LogLevel.Error);
        services.Configure<KeyManagementOptions>(options => options.XmlRepository = new MemoryKeyRepository());
        services.AddSignalR().AddHubOptions<WebLinkHub>(options => options.MaximumReceiveMessageSize = MaxDaemonMessageBytes);
        services.AddRazorComponents()
            .AddInteractiveServerComponents()
            // The composer sends its text in one frame. The Blazor default of 32 KB would drop the circuit.
            .AddHubOptions(options => options.MaximumReceiveMessageSize = SessionHubLimits.MaxReceiveMessageBytes);
        configure?.Invoke(services);

        var app = builder.Build();
        app.Use(CheckRequestAsync);
        app.UseAntiforgery();
        foreach (var (name, contentType) in AssetTypes)
            MapAsset(app, name, contentType);
        app.MapRazorComponents<App>()
            .AddInteractiveServerRenderMode(options => options.ContentSecurityFrameAncestorsPolicy = null);
        app.MapVoiceEndpoints();
        app.MapHub<WebLinkHub>(WebLinkContract.HubPath);
        app.MapPost(WebLinkContract.EnrollPath, Enroll).WithMetadata(new RequestSizeLimitAttribute(MaxEnrollBytes));
        return app;
    }

    /// <summary>
    /// Security gate for every request. It runs before each endpoint, so a new route is protected without
    /// its own rule. The listener decides, because a request can choose its <c>Host</c> but not its listener.
    /// </summary>
    private static Task CheckRequestAsync(HttpContext context, RequestDelegate next)
    {
        var isDaemonPath = context.Request.Path.StartsWithSegments(DaemonPath, StringComparison.OrdinalIgnoreCase);
        if (context.Features.Get<ListenerFeature>() is not { } listener)
            return Refuse(context, StatusCodes.Status404NotFound);

        if (listener.ServesDaemons)
        {
            if (!isDaemonPath)
                return Refuse(context, StatusCodes.Status404NotFound);
            return context.Request.Path.StartsWithSegments(WebLinkContract.HubPath, StringComparison.OrdinalIgnoreCase) && !TryIdentifyDaemon(context)
                ? Refuse(context, StatusCodes.Status401Unauthorized)
                : next(context);
        }

        if (!context.RequestServices.GetRequiredService<PageAccess>().IsAllowed(context))
            return Refuse(context, StatusCodes.Status403Forbidden);
        if (isDaemonPath)
            return Refuse(context, StatusCodes.Status404NotFound);

        var headers = context.Response.Headers;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "same-origin";
        if (context.Request.Path == "/")
        {
            headers.ContentSecurityPolicy = ContentSecurityPolicy;
            headers.CacheControl = "no-store";
        }

        return next(context);
    }

    private static bool TryIdentifyDaemon(HttpContext context)
    {
        const string scheme = "Bearer ";
        var header = context.Request.Headers.Authorization.ToString();
        if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)
            || context.RequestServices.GetRequiredService<DaemonStore>().FindByToken(header[scheme.Length..]) is not { } daemon)
            return false;

        context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(DaemonLinks.DaemonClaim, daemon.TokenHash)], "daemon-token"));
        return true;
    }

    private static Task Refuse(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    }

    private static IResult Enroll(
        WebLinkEnrollRequest request, HttpContext context, DaemonEnrollment enrollment, DaemonLinks links, ILoggerFactory loggers)
    {
        var peer = context.Connection.RemoteIpAddress ?? IPAddress.None;
        var (status, token) = enrollment.Join(request, peer);
        var logger = loggers.CreateLogger("Netclaw.Web.Enrollment");
        if (token is not null)
        {
            logger.LogInformation("Daemon {Name} joined from {Peer}.", request.Name, peer);
            links.NotifyJoined();
            return TypedResults.Ok(new WebLinkEnrollResponse(token, null));
        }

        // The name comes from an unknown client, so the log does not get it.
        logger.LogWarning("A join from {Peer} was refused: {Status}.", peer, status);
        var (code, reason) = status switch
        {
            EnrollmentStatus.InvalidName => (StatusCodes.Status400BadRequest,
                "The name must have 1 to 64 letters, digits, dots, hyphens, or underscores, and must start with a letter or a digit."),
            EnrollmentStatus.NameInUse => (StatusCodes.Status409Conflict, "Another daemon has this name."),
            EnrollmentStatus.LockedOut => (StatusCodes.Status429TooManyRequests, "Too many wrong codes. Try again in 10 minutes."),
            _ => (StatusCodes.Status401Unauthorized, "The code is wrong, used, or expired. Create a new code in the page.")
        };
        return TypedResults.Json(new WebLinkEnrollResponse(null, reason), statusCode: code);
    }

    private static void Mark(ListenOptions listener, bool servesDaemons)
        => listener.Use(next => connection =>
        {
            connection.Features.Set(new ListenerFeature(servesDaemons));
            return next(connection);
        });

    private static IPEndPoint ParseListener(string value, string scheme)
        => WebServerConfig.TryParseListener(value, scheme, out var endpoint)
            ? endpoint
            : throw new InvalidOperationException($"The listener address '{value}' is not valid.");

    private static string JoinUrl(WebServerConfig config)
    {
        if (config.DaemonUrl is { } url)
            return url;
        if (config.DaemonListen is not { } listen)
            return string.Empty;
        // A wildcard address is no destination, so the operator must insert the real one.
        var endpoint = ParseListener(listen, Uri.UriSchemeHttps);
        return endpoint.Address.Equals(IPAddress.Any) || endpoint.Address.Equals(IPAddress.IPv6Any)
            ? $"https://<IP address of this server>:{endpoint.Port}"
            : listen.TrimEnd('/');
    }

    // The release is one file, so each asset is an embedded resource with a fixed name.
    private static void MapAsset(IEndpointRouteBuilder app, string name, string contentType)
    {
        using var stream = typeof(WebHosting).Assembly.GetManifestResourceStream($"Netclaw.Web/{name}")
                           ?? throw new InvalidOperationException($"The web chat asset '{name}' is missing from the build.");
        var content = new byte[stream.Length];
        stream.ReadExactly(content);
        var etag = new EntityTagHeaderValue($"\"{Convert.ToHexString(SHA256.HashData(content))[..32]}\"");
        app.MapGet($"/webui/{name}", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-cache";
            return Results.Bytes(content, contentType, entityTag: etag);
        });
    }
}

/// <summary>
/// Keeps the page keys in memory. The ephemeral provider of the framework is not sufficient, because the
/// framework still opens the key folder in the home folder at startup.
/// </summary>
internal sealed class MemoryKeyRepository : IXmlRepository
{
    private readonly ConcurrentQueue<XElement> _elements = new();

    public IReadOnlyCollection<XElement> GetAllElements() => _elements.ToList();

    public void StoreElement(XElement element, string friendlyName) => _elements.Enqueue(element);
}
