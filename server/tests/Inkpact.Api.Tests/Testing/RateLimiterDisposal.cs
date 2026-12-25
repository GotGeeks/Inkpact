using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Inkpact.Api.Tests.Testing;

/// <summary>
/// Stops the rate limiter of a finished test app. ASP.NET Core's middleware makes one with a timer that ticks ten times a
/// second, and never disposes it. An app that runs once per process does not notice; here each test has an app, and the
/// timer kept every one of them in memory, ticking, until the test run ended.
/// The middleware keeps the limiter to itself, so this looks it up in the pipeline by name. Should a new version of the
/// framework call it something else, nothing breaks but <see cref="InkpactFactoryTests"/>.
/// </summary>
internal sealed class RateLimiterDisposal : IStartupFilter, IDisposable
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // More than one when a test makes a variant of its factory (WithWebHostBuilder).
    private readonly List<RequestDelegate> _pipelines = [];

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(rest =>
        {
            _pipelines.Add(rest);
            return rest;
        });
        next(app);
    };

    public void Dispose()
    {
        foreach (var pipeline in _pipelines)
        {
            (Limiter(pipeline) as IDisposable)?.Dispose();
        }

        _pipelines.Clear();
    }

    private static object? Limiter(RequestDelegate pipeline)
    {
        // Each step holds the one after it.
        var step = pipeline.Target;
        while (step is not null && step.GetType().Name != "RateLimitingMiddleware")
        {
            step = step.GetType().GetFields(Fields).Select(field => field.GetValue(step)).OfType<RequestDelegate>().FirstOrDefault()?.Target;
        }

        return step?.GetType().GetField("_endpointLimiter", Fields)?.GetValue(step);
    }
}
