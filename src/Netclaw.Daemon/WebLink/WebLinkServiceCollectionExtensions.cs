// -----------------------------------------------------------------------
// <copyright file="WebLinkServiceCollectionExtensions.cs" company="Petabridge, LLC">
//      Copyright (C) 2026 - 2026 Petabridge, LLC <https://petabridge.com>
// </copyright>
// -----------------------------------------------------------------------
using Microsoft.Extensions.Options;
using Netclaw.Configuration;

namespace Netclaw.Daemon.WebLink;

internal static class WebLinkServiceCollectionExtensions
{
    public static IServiceCollection AddWebLink(this IServiceCollection services, IConfiguration configuration)
    {
        if (WebChannelConfigValidator.Check(configuration) is { } error)
            throw new OptionsValidationException(Options.DefaultName, typeof(WebChannelConfig), [error]);

        services.AddSingleton(WebChannelConfigValidator.Bind(configuration));
        services.AddSingleton<WebLinkClient>();
        return services.AddHostedService(sp => sp.GetRequiredService<WebLinkClient>());
    }
}
