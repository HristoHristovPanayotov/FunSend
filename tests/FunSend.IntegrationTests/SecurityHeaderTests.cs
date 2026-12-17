namespace FunSend.IntegrationTests;

/// <summary>
/// The headers the browser is asked to enforce. A policy nobody checks drifts
/// the first time a page needs something new, so each promise has a test.
/// </summary>
[TestFixture]
public class SecurityHeaderTests
{
    private FunSendWebApplicationFactory _factory = null!;
    private HttpClient _client = null!;

    [OneTimeSetUp]
    public void StartApplication()
    {
        if (SqlServerFixture.ConnectionString is null)
        {
            return;
        }

        _factory = new FunSendWebApplicationFactory(SqlServerFixture.ConnectionString);
        _client = _factory.CreateWebClient();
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

    private async Task<string> HeaderAsync(string name, string path = "/")
    {
        var response = await _client.GetAsync(path);

        return response.Headers.TryGetValues(name, out var values)
            ? string.Join(" ", values)
            : string.Empty;
    }

    [Test]
    public async Task Every_page_declares_a_content_security_policy()
    {
        var policy = await HeaderAsync("Content-Security-Policy");

        Assert.That(policy, Is.Not.Empty);
    }

    [Test]
    public async Task The_policy_allows_no_inline_script()
    {
        var policy = await HeaderAsync("Content-Security-Policy");

        Assert.That(
            policy,
            Does.Not.Contain("unsafe-inline"),
            "allowing inline script would give most of the policy away");
    }

    [Test]
    public async Task The_policy_allows_the_cdn_the_validation_scripts_come_from()
    {
        var policy = await HeaderAsync("Content-Security-Policy");

        Assert.That(policy, Does.Contain("script-src 'self' https://cdnjs.cloudflare.com"));
    }

    [Test]
    public async Task The_policy_refuses_framing_and_plugins()
    {
        var policy = await HeaderAsync("Content-Security-Policy");

        Assert.Multiple(() =>
        {
            Assert.That(policy, Does.Contain("frame-ancestors 'none'"));
            Assert.That(policy, Does.Contain("object-src 'none'"));
            Assert.That(policy, Does.Contain("form-action 'self'"));
        });
    }

    [Test]
    public async Task Content_type_sniffing_is_turned_off()
        => Assert.That(await HeaderAsync("X-Content-Type-Options"), Is.EqualTo("nosniff"));

    [Test]
    public async Task The_referrer_is_not_leaked_across_origins()
        => Assert.That(
            await HeaderAsync("Referrer-Policy"),
            Is.EqualTo("strict-origin-when-cross-origin"));

    [Test]
    public async Task The_page_cannot_be_framed()
        => Assert.That(await HeaderAsync("X-Frame-Options"), Is.EqualTo("DENY"));

    [Test]
    public async Task The_camera_microphone_and_location_are_refused()
    {
        var policy = await HeaderAsync("Permissions-Policy");

        Assert.Multiple(() =>
        {
            Assert.That(policy, Does.Contain("camera=()"));
            Assert.That(policy, Does.Contain("microphone=()"));
            Assert.That(policy, Does.Contain("geolocation=()"));
        });
    }

    [Test]
    public async Task A_stylesheet_is_cached_for_a_week()
    {
        var response = await _client.GetAsync("/css/site.css");

        Assert.That(
            response.Headers.CacheControl?.ToString(),
            Does.Contain("max-age=604800"),
            "the address carries a version, so a long cache is safe");
    }

    [Test]
    public async Task A_stylesheet_is_compressed_but_a_page_is_not()
    {
        var css = new HttpRequestMessage(HttpMethod.Get, "/css/site.css");
        css.Headers.AcceptEncoding.ParseAdd("br, gzip");

        var page = new HttpRequestMessage(HttpMethod.Get, "/");
        page.Headers.AcceptEncoding.ParseAdd("br, gzip");

        var cssResponse = await _client.SendAsync(css);
        var pageResponse = await _client.SendAsync(page);

        Assert.Multiple(() =>
        {
            Assert.That(cssResponse.Content.Headers.ContentEncoding, Is.Not.Empty);
            Assert.That(
                pageResponse.Content.Headers.ContentEncoding,
                Is.Empty,
                "a page carries an antiforgery token, which is the shape BREACH attacks");
        });
    }

    [Test]
    public async Task The_error_pages_carry_the_headers_too()
    {
        var policy = await HeaderAsync("Content-Security-Policy", "/no/such/page");

        Assert.That(policy, Is.Not.Empty, "a 404 is a page like any other");
    }

    [Test]
    public async Task Static_files_carry_the_headers_too()
    {
        var policy = await HeaderAsync("Content-Security-Policy", "/css/site.css");

        Assert.That(policy, Is.Not.Empty);
    }
}
