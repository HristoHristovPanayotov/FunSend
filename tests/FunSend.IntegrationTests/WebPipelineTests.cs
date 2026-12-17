using System.Net;
using FunSend.Data.Constants;
using FunSend.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace FunSend.IntegrationTests;

/// <summary>
/// The application answering real requests: routing, authentication,
/// authorisation, the antiforgery filter and the error pages.
///
/// The service tests already cover the rules themselves. What these add is
/// everything between the request and the service, which no unit test
/// reaches.
/// </summary>
[TestFixture]
public class WebPipelineTests : SqlServerTestBase
{
    private const string Password = "Integration-Test-2026";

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

    private async Task<HttpClient> SignedInAsync(string email, params string[] roles)
    {
        // Short on purpose: DisplayName is 60 characters and these addresses
        // carry a GUID.
        var displayName = email[..email.IndexOf('-')];

        await _factory.CreateUserAsync(email, Password, displayName, roles);

        var client = _factory.CreateWebClient();
        await FunSendWebApplicationFactory.SignInAsync(client, email, Password);

        return client;
    }

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}@funsend.test";

    // --- Routing and the error pages --------------------------------------

    [Test]
    public async Task The_feed_is_open_to_a_guest()
    {
        var response = await _factory.CreateWebClient().GetAsync("/");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    [Test]
    public async Task An_address_that_does_not_exist_gets_the_custom_404()
    {
        var response = await _factory.CreateWebClient().GetAsync("/no/such/page");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(html, Does.Contain("We could not find that page"));
        });
    }

    [Test]
    public async Task A_video_that_does_not_exist_gets_the_custom_404()
    {
        var response = await _factory.CreateWebClient().GetAsync("/Videos/Details/987654");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
    }

    // --- Authentication and authorisation ---------------------------------

    [Test]
    public async Task A_guest_is_sent_to_the_login_page_from_the_upload_form()
    {
        var response = await _factory.CreateWebClient().GetAsync("/Videos/Upload");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(
                response.Headers.Location?.OriginalString,
                Does.Contain("/Identity/Account/Login"));
        });
    }

    [Test]
    public async Task A_guest_is_sent_to_the_login_page_from_the_dashboard()
    {
        var response = await _factory.CreateWebClient().GetAsync("/Admin");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
    }

    [Test]
    public async Task A_signed_in_user_without_the_role_is_refused_the_dashboard()
    {
        var client = await SignedInAsync(Unique("viewer"), RoleNames.Viewer);

        var dashboard = await client.GetAsync("/Admin");
        var queue = await client.GetAsync("/Admin/Reports");

        Assert.Multiple(() =>
        {
            Assert.That(dashboard.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(
                dashboard.Headers.Location?.OriginalString,
                Does.Contain("/error/403"),
                "the access-denied path is the custom page");
            Assert.That(queue.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        });
    }

    [Test]
    public async Task An_administrator_reaches_the_dashboard_and_the_queue()
    {
        var client = await SignedInAsync(Unique("admin"), RoleNames.Viewer, RoleNames.Admin);

        var dashboard = await client.GetAsync("/Admin");
        var queue = await client.GetAsync("/Admin/Reports");

        Assert.Multiple(() =>
        {
            Assert.That(dashboard.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(queue.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task A_viewer_cannot_reach_the_upload_form_but_a_creator_can()
    {
        var viewer = await SignedInAsync(Unique("viewer"), RoleNames.Viewer);
        var creator = await SignedInAsync(Unique("creator"), RoleNames.Viewer, RoleNames.Creator);

        var refused = await viewer.GetAsync("/Videos/Upload");
        var allowed = await creator.GetAsync("/Videos/Upload");

        Assert.Multiple(() =>
        {
            Assert.That(refused.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(allowed.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public async Task Signing_in_with_the_wrong_password_does_not_sign_anybody_in()
    {
        var email = Unique("wrong");
        await _factory.CreateUserAsync(email, Password, "Wrong password", RoleNames.Viewer);

        var client = _factory.CreateWebClient();

        var token = await FunSendWebApplicationFactory.ReadAntiforgeryTokenAsync(
            client, "/Identity/Account/Login");

        var response = await client.PostAsync("/Identity/Account/Login", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["Input.Email"] = email,
                ["Input.Password"] = "not-the-password",
                ["Input.RememberMe"] = "false",
                ["__RequestVerificationToken"] = token
            }));

        var afterwards = await client.GetAsync("/Videos/Upload");

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK), "the form is redisplayed");
            Assert.That(afterwards.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
        });
    }

    // --- The antiforgery filter -------------------------------------------

    [Test]
    public async Task A_post_without_an_antiforgery_token_is_refused()
    {
        var client = await SignedInAsync(Unique("commenter"), RoleNames.Viewer);

        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var response = await client.PostAsync("/Videos/Comment", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["NewComment.VideoId"] = video.Id.ToString(),
                ["NewComment.Text"] = "Posted without a token"
            }));

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(
                await Db.Comments.CountAsync(),
                Is.Zero,
                "the global filter stops it before the action runs");
        });
    }

    [Test]
    public async Task The_same_post_with_a_token_is_accepted()
    {
        var email = Unique("commenter");
        var client = await SignedInAsync(email, RoleNames.Viewer);

        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var token = await FunSendWebApplicationFactory.ReadAntiforgeryTokenAsync(
            client, $"/Videos/Details/{video.Id}");

        var response = await client.PostAsync("/Videos/Comment", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["NewComment.VideoId"] = video.Id.ToString(),
                ["NewComment.Text"] = "Posted with a token",
                ["__RequestVerificationToken"] = token
            }));

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(await Db.Comments.CountAsync(), Is.EqualTo(1));
        });
    }

    // --- Visibility over HTTP ---------------------------------------------

    [Test]
    public async Task A_private_video_is_not_served_to_a_stranger()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id, VideoVisibility.Private);

        var client = await SignedInAsync(Unique("stranger"), RoleNames.Viewer);

        var details = await client.GetAsync($"/Videos/Details/{video.Id}");
        var file = await client.GetAsync($"/Videos/Stream/{video.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(details.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(
                file.StatusCode,
                Is.EqualTo(HttpStatusCode.NotFound),
                "the file is behind the rule, not a static path");
        });
    }

    [Test]
    public async Task A_private_video_is_not_served_to_a_guest_either()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id, VideoVisibility.Private);

        var client = _factory.CreateWebClient();

        var details = await client.GetAsync($"/Videos/Details/{video.Id}");
        var file = await client.GetAsync($"/Videos/Stream/{video.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(details.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(file.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
        });
    }

    [Test]
    public async Task A_public_video_is_listed_on_the_feed()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        await AddVideoAsync(author.Id, category.Id, title: "A public clip on the feed");

        var html = await _factory.CreateWebClient().GetStringAsync("/");

        Assert.That(html, Does.Contain("A public clip on the feed"));
    }
}
