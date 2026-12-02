using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Faultline.AspNetCore;

/// <summary>
/// Extension methods for wiring Faultline's virtual network transport into ASP.NET Core / Kestrel.
/// </summary>
public static class FaultlineKestrelExtensions
{
    /// <summary>
    /// Replaces Kestrel's default socket <see cref="IConnectionListenerFactory"/> with
    /// <see cref="SimConnectionListenerFactory"/> bound to <paramref name="host"/>.
    /// </summary>
    public static IServiceCollection AddFaultlineTransport(this IServiceCollection services, SimHost host)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(host);

        services.RemoveAll<IConnectionListenerFactory>();
        services.AddSingleton<IConnectionListenerFactory>(new SimConnectionListenerFactory(host));
        return services;
    }
}
