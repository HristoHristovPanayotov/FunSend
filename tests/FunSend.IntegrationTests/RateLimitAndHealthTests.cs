using System.Net;
using FunSend.Data.Constants;

namespace FunSend.IntegrationTests;

/// <summary>
/// The limiter on the write actions and the health endpoint a host polls.
/// </summary>
[TestFixture]
public class RateLimitAndHealthTests : SqlServerTestBase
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

    // --- Health -----------------------------------------------------------

    [Test]
    public async Task The_health_endpoint_answers_without_signing_in()
    {
        var response = await _factory.CreateWebClient().GetAsync("/health");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body, Is.EqualTo("Healthy"));
        });
    }

    [Test]
    public async Task The_version_endpoint_answers_without_signing_in()
    {
        // This exists to tell one deployment from another, so it is worth
        // knowing it survives: an endpoint that only ever gets called when
        // something is already wrong is one nobody notices has broken.
        var response = await _factory.CreateWebClient().GetAsync("/version");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(body, Does.Contain("version "));
            Assert.That(body, Does.Contain("built "));
            Assert.That(body, Does.Not.Contain("unknown"), "Neither value could be read.");
        });
    }

    [Test]
    public async Task The_health_endpoint_reports_on_the_database()
    {
        // It answers Healthy only because the DbContext check could reach the
        // database; with the server down this is what a host would see fail.
        var response = await _factory.CreateWebClient().GetAsync("/health");

        Assert.That(await response.Content.ReadAsStringAsync(), Is.EqualTo("Healthy"));
    }

    // --- Rate limiting ----------------------------------------------------

    [Test]
    public async Task Hammering_a_write_action_is_eventually_refused()
    {
        var email = $"flooder-{Guid.NewGuid():N}@funsend.test";
        await _factory.CreateUserAsync(email, Password, "Flooder", RoleNames.Viewer);

        var client = _factory.CreateWebClient();
        await FunSendWebApplicationFactory.SignInAsync(client, email, Password);

        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var token = await FunSendWebApplicationFactory.ReadAntiforgeryTokenAsync(
            client, $"/Videos/Details/{video.Id}");

        var statuses = new List<HttpStatusCode>();

        // The window allows 30 a minute; 40 attempts has to cross it.
        for (var i = 0; i < 40; i++)
        {
            var response = await client.PostAsync("/Videos/Comment", new FormUrlEncodedContent(
                new Dictionary<string, string>
                {
                    ["NewComment.VideoId"] = video.Id.ToString(),
                    ["NewComment.Text"] = $"Comment number {i}",
                    ["__RequestVerificationToken"] = token
                }));

            statuses.Add(response.StatusCode);
        }

        Assert.Multiple(() =>
        {
            Assert.That(
                statuses.Take(10),
                Is.All.EqualTo(HttpStatusCode.Redirect),
                "an ordinary rate goes through");
            Assert.That(
                statuses,
                Does.Contain(HttpStatusCode.TooManyRequests),
                "a flood is refused");
        });
    }

    [Test]
    public async Task Reading_is_not_rate_limited()
    {
        var client = _factory.CreateWebClient();
        var statuses = new List<HttpStatusCode>();

        for (var i = 0; i < 60; i++)
        {
            var response = await client.GetAsync("/");
            statuses.Add(response.StatusCode);
        }

        Assert.That(
            statuses,
            Is.All.EqualTo(HttpStatusCode.OK),
            "watching videos must not be throttled");
    }
}
