using System.Net;
using System.Net.Http.Headers;
using FunSend.Data;
using FunSend.Data.Constants;
using FunSend.Services.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FunSend.IntegrationTests;

/// <summary>
/// Profile pictures being served from a folder outside wwwroot.
///
/// This is what a hosted deployment looks like: the application folder is
/// replaced on every deploy, so uploads have to live on a persistent path
/// elsewhere and the application mounts a second static file provider for
/// them. The arrangement is easy to get subtly wrong - a provider on the
/// wrong path serves nothing, and the views keep rendering img tags that
/// quietly 404 - so it is checked by a request rather than by reading the
/// configuration back.
/// </summary>
[TestFixture]
public class AvatarServingTests : SqlServerTestBase
{
    private const string Password = "Integration-Test-2026";

    // A real PNG header. The upload is checked against the magic bytes, not
    // only against the extension, so arbitrary bytes are refused.
    private static readonly byte[] PngBytes =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x01, 0x02, 0x03];

    private FunSendWebApplicationFactory _factory = null!;

    [OneTimeSetUp]
    public void StartApplication()
    {
        if (SqlServerFixture.ConnectionString is null)
        {
            return;
        }

        _factory = new FunSendWebApplicationFactory(SqlServerFixture.ConnectionString);
    }

    [OneTimeTearDown]
    public void StopApplication() => _factory?.Dispose();

    [SetUp]
    public void RequireApplication()
    {
        if (_factory is null)
        {
            Assert.Ignore(SqlServerFixture.SkipReason ?? "No SQL Server available.");
        }
    }

    [Test]
    public void The_test_host_really_does_keep_avatars_outside_wwwroot()
    {
        // Without this the test below would pass against the plain wwwroot
        // provider and prove nothing about the hosted arrangement.
        var options = _factory.Services
            .GetRequiredService<IOptions<LocalAvatarStorageOptions>>().Value;

        var webRoot = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "wwwroot"));

        Assert.That(
            Path.GetFullPath(options.RootPath),
            Does.Not.StartWith(webRoot),
            "The fixture is supposed to put avatars on a temporary path outside wwwroot.");
    }

    [Test]
    public async Task An_uploaded_avatar_is_served_from_the_folder_outside_wwwroot()
    {
        var email = $"avatar-{Guid.NewGuid():N}@funsend.test";
        await _factory.CreateUserAsync(email, Password, "Avatar Test", RoleNames.Viewer);

        var client = _factory.CreateWebClient();
        await FunSendWebApplicationFactory.SignInAsync(client, email, Password);

        var token = await FunSendWebApplicationFactory
            .ReadAntiforgeryTokenAsync(client, "/Profile/Edit");

        var picture = new ByteArrayContent(PngBytes);
        picture.Headers.ContentType = new MediaTypeHeaderValue("image/png");

        var form = new MultipartFormDataContent
        {
            { new StringContent("Avatar Test"), "DisplayName" },
            { new StringContent(string.Empty), "Bio" },
            { new StringContent("false"), "RemoveAvatar" },
            { new StringContent(token), "__RequestVerificationToken" },
            { picture, "Avatar", "picture.png" }
        };

        var posted = await client.PostAsync("/Profile/Edit", form);

        Assert.That(
            posted.StatusCode,
            Is.EqualTo(HttpStatusCode.Redirect),
            "Saving the profile should redirect; a 200 means the form came back with errors.");

        // The stored name comes from the database rather than from the page,
        // so the test does not depend on how the view renders the img tag.
        string? storedName;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FunSendDbContext>();
            storedName = await db.Users
                .Where(u => u.Email == email)
                .Select(u => u.AvatarFileName)
                .SingleAsync();
        }

        Assert.That(storedName, Is.Not.Null, "The upload did not reach the profile.");

        var publicPath = _factory.Services
            .GetRequiredService<IOptions<LocalAvatarStorageOptions>>().Value.PublicPath;

        var response = await client.GetAsync($"{publicPath.TrimEnd('/')}/{storedName}");

        Assert.That(
            response.StatusCode,
            Is.EqualTo(HttpStatusCode.OK),
            "The picture was stored but is not being served at its public address.");

        var served = await response.Content.ReadAsByteArrayAsync();

        Assert.That(served, Is.EqualTo(PngBytes), "The bytes served are not the bytes uploaded.");
    }

    [Test]
    public async Task A_name_that_is_not_there_is_not_found()
    {
        var publicPath = _factory.Services
            .GetRequiredService<IOptions<LocalAvatarStorageOptions>>().Value.PublicPath;

        var response = await _factory.CreateWebClient()
            .GetAsync($"{publicPath.TrimEnd('/')}/{Guid.NewGuid():N}.png");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    [Test]
    public async Task The_public_path_cannot_be_walked_out_of()
    {
        // The static file middleware refuses this, but the provider is
        // mounted by hand here, so it is worth one request to be sure.
        var publicPath = _factory.Services
            .GetRequiredService<IOptions<LocalAvatarStorageOptions>>().Value.PublicPath;

        var response = await _factory.CreateWebClient()
            .GetAsync($"{publicPath.TrimEnd('/')}/..%2F..%2Fappsettings.json");

        Assert.That(
            response.StatusCode,
            Is.Not.EqualTo(HttpStatusCode.OK),
            "A request that walks out of the avatar folder was served.");
    }
}
