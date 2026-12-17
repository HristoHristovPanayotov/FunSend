using System.Net;
using System.Text.RegularExpressions;
using FunSend.Data.Constants;
using FunSend.Data.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FunSend.IntegrationTests;

/// <summary>
/// The real application, started in memory against the run's real database.
///
/// Nothing is replaced with a double: the same Program runs, with the same
/// middleware, the same Identity configuration and the same antiforgery
/// filter. That is the point of these tests - the service tests already cover
/// the rules, so what is left to check is the pipeline around them, which only
/// a request can exercise.
/// </summary>
public class FunSendWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;

    public FunSendWebApplicationFactory(string connectionString)
    {
        _connectionString = connectionString;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Production);

        builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);

        // No demo accounts in a test database: the seeder skips them when no
        // password is configured, and these tests make the users they need.
        builder.UseSetting("Seed:CreateDemoAccounts", "false");

        // Uploads would otherwise land in the web project's own folders.
        var storage = Path.Combine(Path.GetTempPath(), $"funsend-web-tests-{Guid.NewGuid():N}");
        builder.UseSetting("VideoStorage:RootPath", Path.Combine(storage, "videos"));
        builder.UseSetting("AvatarStorage:RootPath", Path.Combine(storage, "avatars"));
    }

    /// <summary>
    /// A client that keeps cookies and does not follow redirects.
    ///
    /// The base address is https on purpose. The authentication cookie is
    /// issued with CookieSecurePolicy.Always, as it should be, so over http
    /// the cookie container drops it and every signed-in request arrives as a
    /// guest. The test server does no real TLS; the scheme is what matters.
    /// </summary>
    public HttpClient CreateWebClient()
        => CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true,
            BaseAddress = new Uri("https://localhost")
        });

    /// <summary>
    /// Creates an account directly through Identity, because these tests are
    /// about the pipeline rather than about the registration form.
    /// </summary>
    public async Task<ApplicationUser> CreateUserAsync(
        string email,
        string password,
        string displayName,
        params string[] roles)
    {
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();

        foreach (var role in roles)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole(role));
            }
        }

        var user = new ApplicationUser
        {
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            DisplayName = displayName,
            CreatedAt = DateTime.UtcNow
        };

        var created = await users.CreateAsync(user, password);

        if (!created.Succeeded)
        {
            throw new InvalidOperationException(
                $"Could not create {email}: " +
                string.Join("; ", created.Errors.Select(e => e.Description)));
        }

        if (roles.Length > 0)
        {
            await users.AddToRolesAsync(user, roles);
        }

        return user;
    }

    /// <summary>
    /// Signs in the way a browser does: fetch the form, carry its antiforgery
    /// token back with the credentials, and keep the cookie that comes out.
    /// </summary>
    public static async Task SignInAsync(HttpClient client, string email, string password)
    {
        const string loginPath = "/Identity/Account/Login";

        var token = await ReadAntiforgeryTokenAsync(client, loginPath);

        var response = await client.PostAsync(loginPath, new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["Input.Email"] = email,
                ["Input.Password"] = password,
                ["Input.RememberMe"] = "false",
                ["__RequestVerificationToken"] = token
            }));

        if (response.StatusCode != HttpStatusCode.Redirect)
        {
            throw new InvalidOperationException(
                $"Signing in as {email} did not redirect; it answered {(int)response.StatusCode}. " +
                "The credentials were probably refused.");
        }
    }

    /// <summary>Reads the hidden antiforgery field out of a rendered form.</summary>
    public static async Task<string> ReadAntiforgeryTokenAsync(HttpClient client, string path)
    {
        var html = await client.GetStringAsync(path);

        var match = Regex.Match(
            html,
            """<input name="__RequestVerificationToken" type="hidden" value="([^"]+)" """.Trim());

        if (!match.Success)
        {
            throw new InvalidOperationException($"No antiforgery token on {path}.");
        }

        return match.Groups[1].Value;
    }
}
