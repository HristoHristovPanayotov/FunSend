using System.Net;
using System.Text.RegularExpressions;

namespace FunSend.IntegrationTests;

/// <summary>
/// The scripts the pages actually ship.
///
/// Both of these failures are silent by construction. The server validates
/// every form again, so a page whose client-side validation never runs looks
/// exactly like one where it does until you watch for the round trip; and an
/// inline script blocked by the Content-Security-Policy leaves nothing behind
/// but a console message nobody is reading. The Identity pages shipped with
/// both for a while, and no test, build or page load complained.
/// </summary>
[TestFixture]
public class ClientScriptTests : SqlServerTestBase
{
    /// <summary>Pages that carry a form, and so need the validation scripts.</summary>
    private static readonly string[] FormPages =
    [
        "/Identity/Account/Login",
        "/Identity/Account/Register"
    ];

    private static readonly string[] AllPublicPages =
    [
        "/",
        "/Videos/Search",
        "/Identity/Account/Login",
        "/Identity/Account/Register",
        "/error/404"
    ];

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

    private async Task<string> GetHtmlAsync(string path)
    {
        var response = await _factory.CreateWebClient().GetAsync(path);

        Assert.That(
            response.StatusCode,
            Is.AnyOf(HttpStatusCode.OK, HttpStatusCode.NotFound),
            $"{path} did not render.");

        return await response.Content.ReadAsStringAsync();
    }

    [Test]
    public async Task Every_page_with_a_form_loads_jquery_before_the_validators()
    {
        // jquery.validate and jquery.validate.unobtrusive both throw
        // "jQuery is not defined" without it, which is what the Identity UI's
        // own partial did here: it assumes a layout that loads jQuery for
        // every page, and this one does not.
        foreach (var path in FormPages)
        {
            var html = await GetHtmlAsync(path);

            var jquery = html.IndexOf("/jquery/3.7.1/jquery.min.js", StringComparison.Ordinal);
            var validate = html.IndexOf("jquery.validate.min.js", StringComparison.Ordinal);
            var unobtrusive = html.IndexOf("jquery.validate.unobtrusive.min.js", StringComparison.Ordinal);

            Assert.Multiple(() =>
            {
                Assert.That(jquery, Is.GreaterThanOrEqualTo(0), $"{path} does not load jQuery at all.");
                Assert.That(validate, Is.GreaterThanOrEqualTo(0), $"{path} does not load jquery.validate.");
                Assert.That(unobtrusive, Is.GreaterThanOrEqualTo(0), $"{path} does not load the unobtrusive adapter.");
            });

            Assert.Multiple(() =>
            {
                Assert.That(jquery, Is.LessThan(validate), $"{path} loads jQuery after jquery.validate.");
                Assert.That(validate, Is.LessThan(unobtrusive), $"{path} loads the adapter before jquery.validate.");
            });
        }
    }

    [Test]
    public async Task No_page_ships_an_inline_script()
    {
        // The policy is script-src 'self' plus the CDN, with no unsafe-inline
        // and no nonce, so an inline script is not merely discouraged here:
        // the browser refuses to run it. Shipping one is shipping dead code
        // that looks alive in the markup.
        var inlineScript = new Regex(
            @"<script(?![^>]*\ssrc\s*=)[^>]*>(?<body>.*?)</script>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase);

        var problems = new List<string>();

        foreach (var path in AllPublicPages)
        {
            var html = await GetHtmlAsync(path);

            foreach (Match match in inlineScript.Matches(html))
            {
                var body = match.Groups["body"].Value.Trim();

                if (body.Length == 0)
                {
                    continue;
                }

                var preview = body.Length > 80 ? body[..80] + "..." : body;
                problems.Add($"{path}: {preview}");
            }
        }

        Assert.That(
            problems,
            Is.Empty,
            "The policy allows no inline script, so these never run:"
            + Environment.NewLine
            + string.Join(Environment.NewLine, problems));
    }
}
