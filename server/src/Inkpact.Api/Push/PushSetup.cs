using System.Threading.RateLimiting;
using Inkpact.Api.Auth;

namespace Inkpact.Api.Push;

public static class PushSetup
{
    public static IServiceCollection AddPush(this IServiceCollection services, IConfiguration config)
    {
        services.AddSingleton(PushOptions.From(config));
        services.AddSingleton<PushKeyStore>();
        services.AddSingleton<PushSender>();

        // The server's only requests to other hosts. No redirect is followed: a push service answers where it is asked, and
        // one that sends the request on elsewhere is refused. The factory's own handlers would log every request's address,
        // which holds the subscription's secret token, so they are taken out; PushSender logs what may be logged.
        services.AddHttpClient(PushSender.ClientName, client => client.Timeout = PushSender.Timeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(15),
            })
            .RemoveAllLoggers();

        services.AddRateLimiter(limiter => limiter.AddPolicy(PushEndpoints.TestRateLimitPolicy, context =>
            RateLimitPartition.GetFixedWindowLimiter(
                context.User.Identity?.IsAuthenticated == true ? context.User.UserId().ToString() : "anonymous",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = PushEndpoints.TestsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                })));

        return services;
    }
}
