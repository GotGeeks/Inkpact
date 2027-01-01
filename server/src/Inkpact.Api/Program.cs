using Inkpact.Api.Account;
using Inkpact.Api.Admin;
using Inkpact.Api.Attachments;
using Inkpact.Api.Auth;
using Inkpact.Api.Auth.Oidc;
using Inkpact.Api.Backup;
using Inkpact.Api.Compaction;
using Inkpact.Api.Crdt;
using Inkpact.Api.Demo;
using Inkpact.Api.Export;
using Inkpact.Api.Import;
using Inkpact.Api.Links;
using Inkpact.Api.Mail;
using Inkpact.Api.Metrics;
using Inkpact.Api.Pages;
using Inkpact.Api.Permissions;
using Inkpact.Api.Push;
using Inkpact.Api.Reminders;
using Inkpact.Api.Search;
using Inkpact.Api.Security;
using Inkpact.Api.ShareLinks;
using Inkpact.Api.Sync;
using Inkpact.Api.Favorites;
using Inkpact.Api.Health;
using Inkpact.Api.History;
using Inkpact.Api.Tags;
using Inkpact.Api.Versions;
using Inkpact.Api.Web;
using Inkpact.Data;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Net.Http.Headers;

// A command instead of the app: a new password for an account (run B.7). It reads the app's own configuration
// (appsettings and the environment) and opens the database; no web server, no worker and no migration start.
if (ResetPasswordCommand.IsCommand(args))
{
    var configuration = WebApplication.CreateBuilder().Configuration;
    return await ResetPasswordCommand.RunAsync(args, configuration, CommandConsole.System(), TimeProvider.System);
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

// Before anything is written (the services below make the keys folder): a /data the app cannot write, such as a host
// folder that belongs to root, stops it here with one line that says what to run. The app's logging is not built yet, so
// the line goes through a logger of its own, in the same format; disposing it writes the line out.
using (var startupLogs = LoggerFactory.Create(logging => logging.AddConfiguration(builder.Configuration.GetSection("Logging")).AddConsole()))
{
    if (!DataDirectories.Check(builder.Configuration, startupLogs.CreateLogger("Inkpact.Startup")))
    {
        return 1;
    }
}

// The log is one line per entry (appsettings.json). Logging__Console__FormatterName=json gives a log collector one JSON
// object per entry instead, with the scopes (the request's trace id) that the readable format leaves out.
builder.Services.Configure<JsonConsoleFormatterOptions>(options => options.IncludeScopes = true);
builder.Services.AddInkpactData(builder.Configuration);
builder.Services.AddInkpactAuth(builder.Configuration);
builder.Services.AddSingleton(DemoMode.From(builder.Configuration));
builder.Services.AddHostedService<DemoAnnouncer>();
builder.Services.AddInkpactPolicies();
builder.Services.AddCsrfProtection();
builder.Services.AddLoginThrottling(builder.Configuration);
builder.Services.AddAudit(builder.Configuration);
builder.Services.AddScoped<TreeService>();
builder.Services.AddSingleton<FolderConversion>();
builder.Services.AddTrash(builder.Configuration);
builder.Services.AddScoped<TagService>();
builder.Services.AddHistory(builder.Configuration);
builder.Services.AddSearch();
builder.Services.AddYjsSidecar(builder.Configuration);
builder.Services.AddCompaction(builder.Configuration);
builder.Services.AddSync(builder.Configuration);
builder.Services.AddAttachments(builder.Configuration);
builder.Services.AddShareLinks(builder.Configuration);
builder.Services.AddImport(builder.Configuration);
builder.Services.AddExport(builder.Configuration);
builder.Services.AddHealth();
builder.Services.AddSingleton<IDiskSpace, DiskSpace>();
builder.Services.AddSingleton<ServerFolders>();
builder.Services.AddBackups(builder.Configuration);
builder.Services.AddVersions(builder.Configuration);
builder.Services.AddPush(builder.Configuration);
builder.Services.AddReminders(builder.Configuration);
builder.Services.AddMail(builder.Configuration);
builder.Services.AddInkpactMetrics(builder.Configuration);
builder.Services.AddSingleton<PasswordResets>();
builder.Services.AddCompressedAnswers();

var app = builder.Build();

// Applies pending migrations before the first request. Stops the app with a clear message when the
// database is newer than this version, or when the backup before the migration fails.
await app.Services.MigrateInkpactDatabaseAsync();

// A workspace from before folders gets them now, when nobody can change a page yet. A new one has nothing to convert.
await app.Services.GetRequiredService<FolderConversion>().RunAsync();

// Before everything that looks at the scheme or the client address: behind a proxy, what the browser used.
app.UseForwardedHeaders();

// Traefik forwards a WebSocket upgrade as "wss" (or "ws"), not "https". The socket belongs to the page that opened it,
// so it is that page's scheme that counts: for the session cookie's name and for the sync socket's origin check.
app.Use((context, next) =>
{
    if (string.Equals(context.Request.Scheme, "wss", StringComparison.OrdinalIgnoreCase))
    {
        context.Request.Scheme = "https";
    }
    else if (string.Equals(context.Request.Scheme, "ws", StringComparison.OrdinalIgnoreCase))
    {
        context.Request.Scheme = "http";
    }

    return next(context);
});

// Next, so that errors and 404s carry the security headers too.
app.UseSecurityHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler(errors => errors.Run(context =>
        context.Response.WriteAsJsonAsync(new ApiError("server_error"))));
}

// The web bundle: the Vite build, served from the web root (wwwroot, or ASPNETCORE_WEBROOT).
// File names under /assets carry a content hash, so they can be cached for good. The build has compressed them.
app.UseCompressedAssets();
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = new CompressedAssets.ContentTypes(),
    OnPrepareResponse = context =>
    {
        SetCacheHeaders(context);
        CompressedAssets.SetHeaders(context);
    },
});

// A request that no endpoint claims, and no file answered, such as a missing file under /assets, is a plain
// 404. Without this the fallback authorisation policy would answer 401, a misleading answer for a missing file.
// (A catch-all endpoint would not do: static files only serves while no endpoint has been selected.)
app.Use((context, next) =>
{
    if (context.GetEndpoint() is not null)
    {
        return next(context);
    }

    context.Response.StatusCode = StatusCodes.Status404NotFound;
    return Task.CompletedTask;
});

app.UseWebSockets();
app.UseJsonOnlyApi();
app.UseAuthentication();
app.UseMiddleware<ExpectedUserMiddleware>();
app.UseMiddleware<AccountGoneMiddleware>();
// Per address, before anything costly; then the CSRF token, which is checked against the signed-in user.
app.UseRateLimiter();
app.UseCsrfProtection();
app.UseAuthorization();
app.UseCompressedAnswers();

// Every endpoint declares an authorisation policy; one that does not is denied by the fallback policy.
// The health endpoints are anonymous, and say so explicitly.
app.MapHealthEndpoints();
app.MapVersionEndpoints();
app.MapMetricsEndpoints();
app.MapAuthEndpoints();
app.MapPasswordResetEndpoints();
app.MapAccountEndpoints();
app.MapAccountMailEndpoints();
app.MapEmailChangeEndpoints();
app.MapPeopleEndpoints();
app.MapStorageEndpoints();
app.MapStatusEndpoints();
app.MapMailEndpoints();
app.MapAuditEndpoints();
app.MapBackupEndpoints();
app.MapOidcEndpoints();
app.MapPushEndpoints();
app.MapWorkspaceEndpoints();
app.MapInviteEndpoints();
app.MapShareEndpoints();
app.MapLinkShareEndpoints();
app.MapLinkOpenEndpoints();
app.MapLinkGuestEndpoints();
app.MapHistoryPolicyEndpoints();
app.MapHistoryEndpoints();
app.MapPageEndpoints();
app.MapSearchEndpoints();
app.MapBacklinkEndpoints();
app.MapFavoriteEndpoints();
app.MapTagEndpoints();
app.MapAttachmentEndpoints();
app.MapImportEndpoints();
app.MapExportEndpoints();
app.MapSyncEndpoints();

// An unknown API path is a JSON 404 with an error code, never the HTML shell. It takes the HttpContext itself: a handler
// with anything else to bind is one the build writes, and that one forgets that a fallback comes last.
app.MapFallback("/api/{**path}", (HttpContext http) =>
        Results.Json(new ApiError("not_found"), statusCode: StatusCodes.Status404NotFound).ExecuteAsync(http))
    .AllowAnonymous();

// Every other path that is not a file belongs to the client-side router. The shell contains no data,
// so it is anonymous by design.
app.MapFallbackToFile("index.html", new StaticFileOptions { OnPrepareResponse = SetCacheHeaders })
    .AllowAnonymous();

app.Run();
return 0;

static void SetCacheHeaders(StaticFileResponseContext context)
{
    var headers = context.Context.Response.GetTypedHeaders();
    var hashed = context.Context.Request.Path.StartsWithSegments("/assets");
    headers.CacheControl = hashed
        ? new CacheControlHeaderValue { Public = true, MaxAge = TimeSpan.FromDays(365), Extensions = { new NameValueHeaderValue("immutable") } }
        : new CacheControlHeaderValue { NoCache = true };
}

// Lets the integration tests start the app with WebApplicationFactory.
public partial class Program;
