using System.CodeDom.Compiler;
using System.Reflection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Inkpact.Api.Tests.Testing;

/// <summary>
/// The build writes the endpoints' handlers (EnableRequestDelegateGenerator in Inkpact.Api.csproj). ASP.NET compiles a
/// handler that the build left out again in every app a test starts, which made a full run four times as slow, and says
/// nothing about it.
/// </summary>
public class GeneratedHandlerTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Every_handler_of_the_app_was_written_by_the_build()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _ = factory.CreateClient(); // starts the app

        // Only an endpoint with a handler to bind carries its method; one that takes just the HttpContext needs no compiling.
        var handlers = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<MethodInfo>() is not null)
            .ToList();

        handlers.Count.ShouldBeGreaterThan(100); // it really looked at the app
        handlers
            .Where(endpoint => endpoint.Metadata.GetMetadata<GeneratedCodeAttribute>() is null)
            .Select(endpoint => endpoint.DisplayName)
            .ShouldBeEmpty();
    }

    /// <summary>The generator turns a MapFallback with a handler to bind into a plain Map, which loses its place after every other endpoint.</summary>
    [Fact]
    public async Task The_fallbacks_come_after_every_other_endpoint()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync());
        _ = factory.CreateClient();

        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Order == int.MaxValue)
            .Select(endpoint => endpoint.RoutePattern.RawText)
            .ShouldBe(["/api/{**path}", "{*path:nonfile}"], ignoreOrder: true);
    }
}
