using System.Net;
using FunSend.Data.Constants;
using FunSend.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace FunSend.IntegrationTests;

/// <summary>
/// The two attacks the task names, checked against the running application
/// rather than argued about in the documentation.
///
/// Both defences are supposed to come from the framework: Razor encodes what
/// it writes, and EF Core parameterises what it sends. A test is what tells
/// you that nothing in this project has stepped around either one - a stray
/// Html.Raw or a query built by hand would show up here.
/// </summary>
[TestFixture]
public class SecurityTests : SqlServerTestBase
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

    private static string Unique(string prefix) => $"{prefix}-{Guid.NewGuid():N}@funsend.test";

    private async Task<HttpClient> SignedInAsync(string prefix, params string[] roles)
    {
        var email = Unique(prefix);
        await _factory.CreateUserAsync(email, Password, prefix, roles);

        var client = _factory.CreateWebClient();
        await FunSendWebApplicationFactory.SignInAsync(client, email, Password);

        return client;
    }

    // --- Cross-site scripting ---------------------------------------------

    [Test]
    public async Task A_script_tag_in_a_title_is_written_out_encoded()
    {
        const string payload = "<script>alert('xss')</script>";

        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        await AddVideoAsync(author.Id, category.Id, title: payload);

        var html = await _factory.CreateWebClient().GetStringAsync("/");

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Not.Contain("<script>alert"), "it must not be live markup");
            Assert.That(html, Does.Contain("&lt;script&gt;"), "it is shown as text");
        });
    }

    [Test]
    public async Task A_script_tag_in_a_display_name_is_written_out_encoded()
    {
        const string payload = "<script>alert('name')</script>";

        var author = await AddUserAsync(payload);
        var category = await AddCategoryAsync();
        await AddVideoAsync(author.Id, category.Id);

        var html = await _factory.CreateWebClient().GetStringAsync("/");

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Not.Contain("<script>alert"));
            Assert.That(html, Does.Contain("&lt;script&gt;"));
        });
    }

    [Test]
    public async Task A_script_tag_in_a_comment_is_written_out_encoded()
    {
        const string payload = "<script>alert('comment')</script>";

        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        Db.Comments.Add(new Data.Entities.Comment
        {
            Text = payload,
            VideoId = video.Id,
            UserId = author.Id,
            CreatedAt = DateTime.UtcNow
        });

        await Db.SaveChangesAsync();

        var html = await _factory.CreateWebClient().GetStringAsync($"/Videos/Details/{video.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Not.Contain("<script>alert"));
            Assert.That(html, Does.Contain("&lt;script&gt;"));
        });
    }

    [Test]
    public async Task An_image_tag_with_an_error_handler_in_a_description_is_encoded()
    {
        const string payload = "<img src=x onerror=alert(1)>";

        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id, description: payload);

        var html = await _factory.CreateWebClient().GetStringAsync($"/Videos/Details/{video.Id}");

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.Not.Contain("<img src=x onerror"));
            Assert.That(html, Does.Contain("&lt;img"));
        });
    }

    [Test]
    public async Task A_payload_in_a_search_term_comes_back_encoded()
    {
        const string payload = "<script>alert('search')</script>";

        var client = _factory.CreateWebClient();
        var response = await client.GetAsync($"/Videos/Search?term={Uri.EscapeDataString(payload)}");
        var html = await response.Content.ReadAsStringAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(html, Does.Not.Contain("<script>alert"));
        });
    }

    [Test]
    public async Task Nothing_in_the_project_writes_unencoded_user_text()
    {
        // Html.Raw is how an encoded framework gets bypassed, so the project
        // should simply not use it. This is cheap to check and the reason the
        // tests above pass.
        var views = Directory.GetFiles(FindWebProject(), "*.cshtml", SearchOption.AllDirectories);

        var offenders = views
            .Where(view => File.ReadAllText(view).Contains("Html.Raw"))
            .Select(Path.GetFileName)
            .ToList();

        Assert.That(offenders, Is.Empty, "a view calls Html.Raw and steps around Razor encoding");
    }

    private static string FindWebProject()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "FunSend.Web");

            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find the web project from the test output.");
    }

    // --- SQL injection -----------------------------------------------------

    [TestCase("'; DROP TABLE Videos;--")]
    [TestCase("' OR 1=1--")]
    [TestCase("x'); DELETE FROM Comments;--")]
    [TestCase("100%' UNION SELECT NULL--")]
    public async Task A_search_term_that_looks_like_sql_is_treated_as_text(string payload)
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        await AddVideoAsync(author.Id, category.Id, title: "An ordinary clip");

        var client = _factory.CreateWebClient();
        var response = await client.GetAsync($"/Videos/Search?term={Uri.EscapeDataString(payload)}");

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(
                await Db.Videos.CountAsync(),
                Is.EqualTo(1),
                "the table is still there with its row");
            Assert.That(
                await Db.Users.AnyAsync(u => u.Id == author.Id),
                Is.True);
        });
    }

    [Test]
    public async Task A_quote_in_a_search_term_matches_a_title_containing_it()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        await AddVideoAsync(author.Id, category.Id, title: "Mind the O'Brien quote");

        var html = await _factory.CreateWebClient()
            .GetStringAsync($"/Videos/Search?term={Uri.EscapeDataString("O'Brien")}");

        Assert.That(
            html,
            Does.Contain("O&#x27;Brien").Or.Contain("O'Brien"),
            "an apostrophe is data, so it should find the row rather than break the query");
    }

    [Test]
    public async Task A_payload_in_a_comment_is_stored_as_text_and_breaks_nothing()
    {
        const string payload = "'); DROP TABLE Comments;--";

        var client = await SignedInAsync("commenter", RoleNames.Viewer);

        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var token = await FunSendWebApplicationFactory.ReadAntiforgeryTokenAsync(
            client, $"/Videos/Details/{video.Id}");

        await client.PostAsync("/Videos/Comment", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["NewComment.VideoId"] = video.Id.ToString(),
                ["NewComment.Text"] = payload,
                ["__RequestVerificationToken"] = token
            }));

        var stored = await Db.Comments.SingleAsync();

        Assert.That(stored.Text, Is.EqualTo(payload), "stored verbatim, executed never");
    }

    // --- Direct object access ---------------------------------------------

    [Test]
    public async Task One_user_cannot_delete_another_users_video_by_posting_its_id()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var client = await SignedInAsync("stranger", RoleNames.Viewer, RoleNames.Creator);

        var token = await FunSendWebApplicationFactory.ReadAntiforgeryTokenAsync(
            client, $"/Videos/Details/{video.Id}");

        var response = await client.PostAsync(
            $"/Videos/Delete/{video.Id}",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token
            }));

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(
                response.Headers.Location?.OriginalString,
                Does.Contain("/error/403"));
            Assert.That(await Db.Videos.CountAsync(), Is.EqualTo(1), "the video is still there");
        });
    }

    [Test]
    public async Task One_user_cannot_accept_a_report_without_the_administrator_role()
    {
        var author = await AddUserAsync("Author");
        var reporter = await AddUserAsync("Reporter");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        Db.Reports.Add(new Data.Entities.Report
        {
            Reason = "Something",
            VideoId = video.Id,
            ReporterId = reporter.Id,
            Status = ReportStatus.Pending,
            CreatedAt = DateTime.UtcNow
        });

        await Db.SaveChangesAsync();
        var reportId = await Db.Reports.Select(r => r.Id).SingleAsync();

        var client = await SignedInAsync("notadmin", RoleNames.Viewer);

        var response = await client.PostAsync(
            $"/Admin/AcceptReport?id={reportId}",
            new FormUrlEncodedContent([]));

        Db.ChangeTracker.Clear();

        Assert.Multiple(async () =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(
                (await Db.Reports.SingleAsync()).Status,
                Is.EqualTo(ReportStatus.Pending),
                "the report is untouched");
            Assert.That(
                (await Db.Videos.SingleAsync()).Status,
                Is.EqualTo(VideoStatus.Published));
        });
    }
}
