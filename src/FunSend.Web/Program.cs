using FunSend.Data;
using FunSend.Data.Seeding;
using FunSend.Services.Storage;
using FunSend.Services.Videos;
using FunSend.Web;
using FunSend.Web.Extensions;
using FunSend.Web.Middleware;
using System.Globalization;
using System.Reflection;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddFunSendData(builder.Configuration);
builder.Services.AddFunSendIdentity();
builder.Services.AddFunSendServices(builder.Configuration, builder.Environment.ContentRootPath);

// Writing is rate limited per signed-in user, or per address for a guest.
// Nothing here is expensive on its own, but a comment box and a report form
// are exactly what a script would hammer, and the limit costs an honest user
// nothing: nobody writes thirty comments a minute by hand.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy(RateLimitPolicies.Writes, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.User.Identity?.IsAuthenticated == true
                ? context.User.Identity.Name ?? "signed-in"
                : context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

builder.Services.AddControllersWithViews(options =>
{
    // Every POST is checked for an antiforgery token, so no action can forget it.
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
});

// Compression for the static assets only, deliberately not for HTML.
//
// Compressing a page that carries both an antiforgery token and text the
// visitor supplied is the shape BREACH attacks: the size of the response
// leaks something about the secret inside it. A stylesheet has no secret in
// it, and it is where nearly all the bytes are anyway.
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes =
    [
        "text/css",
        "text/javascript",
        "application/javascript",
        "image/svg+xml",
        "application/json"
    ];
});

// Identity brings its own Razor Pages for register, login and account management.
builder.Services.AddRazorPages();

// Readiness for whatever ends up hosting this: the database is the one
// dependency whose absence the application cannot work around.
builder.Services.AddHealthChecks()
    .AddDbContextCheck<FunSendDbContext>("database");

// The request body limit follows the configured upload limit, with a little
// room for the rest of the multipart form.
var uploadLimits = builder.Configuration
    .GetSection(VideoUploadLimits.SectionName)
    .Get<VideoUploadLimits>() ?? new VideoUploadLimits();

builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = uploadLimits.MaxFileSizeBytes + 1024 * 1024;
});

builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = uploadLimits.MaxFileSizeBytes + 1024 * 1024;
});

var app = builder.Build();

// Behind a reverse proxy, the scheme and the caller's address arrive in
// headers. Without this the application sees plain http from the proxy and
// the HTTPS redirect loops, while every log line records the proxy's address.
//
// Off unless the operator says there is a proxy, because trusting these
// headers when there is none lets any caller claim any address and any
// scheme. The known networks are cleared because a container does not know
// what its proxy's address will be, which is the usual trade and is only
// sound when nothing untrusted can reach the application directly.
if (builder.Configuration.GetValue("ForwardedHeaders:Enabled", false))
{
    var forwarding = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
    };

    forwarding.KnownNetworks.Clear();
    forwarding.KnownProxies.Clear();

    app.UseForwardedHeaders(forwarding);
}

if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/error/500");
    app.UseHsts();
}

// Before anything is written, so every response carries them, the error
// pages and the static files included.
app.UseSecurityHeaders();

// Custom pages for 404, 403 and the other status codes, as the task requires.
app.UseStatusCodePagesWithReExecute("/error/{0}");

app.UseHttpsRedirection();
app.UseResponseCompression();

app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        // The stylesheets and scripts are requested with ?v=<hash> by
        // asp-append-version, so a changed file is a different address and a
        // long cache cannot serve a stale one. Avatars are addressed by a
        // GUID that changes when the picture does, so the same holds.
        context.Context.Response.Headers[HeaderNames.CacheControl] =
            "public,max-age=604800";
    }
});

// Avatars are static files under wwwroot when the application runs from a
// folder it owns. A hosted deployment is the other case: the application
// folder is replaced on every deploy, so anything written into wwwroot is
// lost, and the pictures have to live on whatever persistent path the host
// offers. When the configured folder is outside wwwroot it gets its own
// provider at the same public path, so the views keep building the same URLs
// and nothing else in the application has to know where the files went.
var avatarStorage = app.Services
    .GetRequiredService<IOptions<LocalAvatarStorageOptions>>().Value;

var webRoot = Path.GetFullPath(
    app.Environment.WebRootPath ?? Path.Combine(app.Environment.ContentRootPath, "wwwroot"));

var avatarRoot = Path.GetFullPath(avatarStorage.RootPath);

if (!avatarRoot.StartsWith(webRoot, StringComparison.OrdinalIgnoreCase))
{
    // The folder has to exist before the provider is built, or it serves
    // nothing until the first picture is uploaded and the process restarts.
    Directory.CreateDirectory(avatarRoot);

    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(avatarRoot),
        RequestPath = avatarStorage.PublicPath.TrimEnd('/'),
        OnPrepareResponse = context =>
        {
            // Same reasoning as above: the name carries a GUID that changes
            // when the picture does, so a stale copy cannot be served.
            context.Context.Response.Headers[HeaderNames.CacheControl] =
                "public,max-age=604800";
        }
    });
}

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.UseRateLimiter();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.MapRazorPages();

// Unauthenticated on purpose: a host checks this before anybody can sign in,
// and it answers with nothing but the word.
app.MapHealthChecks("/health");

// Which build is actually serving.
//
// Deploying is two steps on this project's host: a commit is staged first and
// goes live only on a second action, so "did my change land?" comes up at
// every deployment. Answering it by looking for a symptom only works when the
// change happens to have a visible one, and a fix usually does not: the whole
// point of it is that nothing shows. The build time of the running assembly
// settles it in one request.
//
// Unauthenticated, like /health, and it gives away nothing: the repository is
// public and the version is in it.
app.MapGet("/version", () =>
{
    var assembly = typeof(Program).Assembly;

    var version = assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? assembly.GetName().Version?.ToString()
        ?? "unknown";

    // Location is empty for a single-file publish, which this is not, but an
    // endpoint for diagnosing deployments should not be the thing that throws.
    var built = !string.IsNullOrEmpty(assembly.Location) && File.Exists(assembly.Location)
        ? File.GetLastWriteTimeUtc(assembly.Location).ToString("u", CultureInfo.InvariantCulture)
        : "unknown";

    return Results.Text($"version {version}\nbuilt   {built}\n");
});

await ApplyMigrationsAndSeedAsync(app);

app.Run();

// Brings the database up to date and fills in the roles, categories and demo
// accounts. Running this on start-up is what makes the public demo
// reproducible from an empty database.
static async Task ApplyMigrationsAndSeedAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var provider = scope.ServiceProvider;
    var logger = provider.GetRequiredService<ILogger<Program>>();

    try
    {
        var db = provider.GetRequiredService<FunSendDbContext>();
        await db.Database.MigrateAsync();

        var seeder = provider.GetRequiredService<DatabaseSeeder>();
        var options = provider.GetRequiredService<IOptions<SeedOptions>>().Value;
        await seeder.SeedAsync(options);
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Preparing the database failed.");
        throw;
    }
}

/// <summary>
/// Top-level statements compile into an internal Program class, which
/// WebApplicationFactory cannot reach. Declaring it here makes the web
/// application testable end to end without changing how it starts.
/// </summary>
public partial class Program;
