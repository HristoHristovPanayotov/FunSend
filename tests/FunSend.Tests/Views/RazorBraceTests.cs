namespace FunSend.Tests.Views;

/// <summary>
/// Guards against a closing brace that Razor renders as text.
///
/// This is not a style check. In a view, `@if (x) { ... }` ends at its
/// closing brace and everything after it is markup again, so one brace too
/// many does not fail the build -- it prints a `}` on the page. The dashboard
/// shipped with exactly that, twice: a pager block had been placed after the
/// `else` instead of inside it, and the file's last brace became literal text
/// sitting under "Most watched" and "Most active authors" on the live site.
///
/// Nothing else catches it. The compiler accepts it, and no test that asserts
/// on a status code or a model will ever look at it.
///
/// The rule used here is the one that fails: at the top level of a view --
/// column zero, where these blocks are opened and closed in this project --
/// every closing brace must have an opener before it. Anything indented is
/// inside markup and is not the parser's business.
/// </summary>
[TestFixture]
public class RazorBraceTests
{
    private static readonly string ViewsRoot = FindViewsRoot();

    private static IEnumerable<string> Views()
    {
        var files = Directory
            .EnumerateFiles(ViewsRoot, "*.cshtml", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();

        // A test that silently iterates nothing is the failure mode this is
        // meant to prevent, so an empty sweep is itself a failure.
        Assert.That(files, Is.Not.Empty, $"No views found under {ViewsRoot}.");

        return files;
    }

    [Test]
    public void No_view_has_a_closing_brace_that_would_be_rendered_as_text()
    {
        var problems = new List<string>();

        foreach (var file in Views())
        {
            var depth = 0;
            var lineNumber = 0;

            foreach (var line in File.ReadLines(file))
            {
                lineNumber++;

                // Only column-zero lines: an indented brace belongs to markup
                // or to a nested block and is not what goes wrong here.
                if (line.Length == 0 || char.IsWhiteSpace(line[0]))
                {
                    continue;
                }

                var text = line.TrimEnd();

                if (text.EndsWith('{'))
                {
                    depth++;
                }
                else if (text == "}")
                {
                    depth--;

                    if (depth < 0)
                    {
                        problems.Add(
                            $"{Path.GetRelativePath(ViewsRoot, file)}:{lineNumber} " +
                            "closes a block that was never opened, so Razor renders it as a '}' " +
                            "on the page.");

                        depth = 0;
                    }
                }
            }
        }

        Assert.That(problems, Is.Empty, string.Join(Environment.NewLine, problems));
    }

    /// <summary>
    /// Walks up from the test binaries to the repository, so this works from
    /// the IDE, from `dotnet test` and from CI without a configured path.
    /// </summary>
    private static string FindViewsRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "FunSend.Web", "Views");

            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException(
            "Could not find src/FunSend.Web/Views above " + AppContext.BaseDirectory);
    }
}
