using FunSend.Data.Entities;
using FunSend.Data.Enums;
using FunSend.Services.Comments;
using FunSend.Services.Common;
using FunSend.Services.Reports;
using FunSend.Services.Videos;
using FunSend.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace FunSend.Tests.Reports;

[TestFixture]
public class ReportServiceTests : DatabaseTestBase
{
    private ReportService _service = null!;
    private CommentService _comments = null!;

    [SetUp]
    public void SetUpService()
    {
        var notifications = BuildNotifications();

        var videos = new VideoService(
            Db,
            new InMemoryVideoStorage(),
            BuildValidator(),
            new VideoDurationReader(),
            notifications,
            NullLogger<VideoService>.Instance);

        _comments = new CommentService(Db, notifications, NullLogger<CommentService>.Instance);

        _service = new ReportService(
            Db,
            videos,
            _comments,
            NullLogger<ReportService>.Instance);
    }

    private async Task<Comment> AddCommentAsync(int videoId, string userId, string text = "A comment")
    {
        var comment = new Comment
        {
            Text = text,
            VideoId = videoId,
            UserId = userId,
            CreatedAt = DateTime.UtcNow
        };

        Db.Comments.Add(comment);
        await Db.SaveChangesAsync();

        return comment;
    }

    // --- Reporting a video ------------------------------------------------

    [Test]
    public async Task A_video_report_is_stored_as_pending()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var reporter = AddUser("reporter");
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.ReportVideoAsync(video.Id, reporter.Id, "  Breaks the rules  ");

        var report = Db.Reports.Single();

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(report.Status, Is.EqualTo(ReportStatus.Pending));
            Assert.That(report.Reason, Is.EqualTo("Breaks the rules"));
            Assert.That(report.VideoId, Is.EqualTo(video.Id));
            Assert.That(report.CommentId, Is.Null);
            Assert.That(report.ResolvedAt, Is.Null);
        });
    }

    [Test]
    public async Task You_cannot_report_your_own_video()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.ReportVideoAsync(video.Id, author.Id, "Mine is bad");

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(Db.Reports.Count(), Is.Zero);
        });
    }

    [Test]
    public async Task The_same_video_cannot_be_reported_twice_while_one_is_open()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var reporter = AddUser("reporter");
        var video = AddVideo(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, reporter.Id, "First");
        var second = await _service.ReportVideoAsync(video.Id, reporter.Id, "Again");

        Assert.Multiple(() =>
        {
            Assert.That(second.ErrorKind, Is.EqualTo(ServiceErrorKind.Conflict));
            Assert.That(Db.Reports.Count(), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Two_different_people_may_report_the_same_video()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var first = AddUser("first");
        var second = AddUser("second");
        var video = AddVideo(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, first.Id, "One");
        var result = await _service.ReportVideoAsync(video.Id, second.Id, "Two");

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Reports.Count(), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task A_video_the_reporter_cannot_see_is_NotFound()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var stranger = AddUser("stranger");
        var video = AddVideo(author.Id, category.Id, VideoVisibility.Private);

        var result = await _service.ReportVideoAsync(video.Id, stranger.Id, "Something");

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.NotFound));
    }

    [TestCase("")]
    [TestCase("   ")]
    public async Task A_report_without_a_reason_is_refused(string reason)
    {
        var category = AddCategory();
        var author = AddUser("author");
        var reporter = AddUser("reporter");
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.ReportVideoAsync(video.Id, reporter.Id, reason);

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(Db.Reports.Count(), Is.Zero);
        });
    }

    [Test]
    public async Task A_reason_longer_than_the_column_is_refused()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var reporter = AddUser("reporter");
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.ReportVideoAsync(
            video.Id,
            reporter.Id,
            new string('x', Report.ReasonMaxLength + 1));

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
    }

    [Test]
    public async Task A_blocked_user_cannot_report()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var blocked = AddUser("blocked", isBlocked: true);
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.ReportVideoAsync(video.Id, blocked.Id, "Something");

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Forbidden));
    }

    // --- Reporting a comment ----------------------------------------------

    [Test]
    public async Task A_comment_report_is_stored_against_the_comment()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var reporter = AddUser("reporter");
        var video = AddVideo(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        var result = await _service.ReportCommentAsync(comment.Id, reporter.Id, "Rude");

        var report = Db.Reports.Single();

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(report.CommentId, Is.EqualTo(comment.Id));
            Assert.That(report.VideoId, Is.Null, "exactly one target, as the schema demands");
        });
    }

    [Test]
    public async Task You_cannot_report_your_own_comment()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var video = AddVideo(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        var result = await _service.ReportCommentAsync(comment.Id, commenter.Id, "Mine is rude");

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
    }

    [Test]
    public async Task A_comment_under_a_video_the_reporter_cannot_see_is_NotFound()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var stranger = AddUser("stranger");
        var video = AddVideo(author.Id, category.Id, VideoVisibility.Private);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        var result = await _service.ReportCommentAsync(comment.Id, stranger.Id, "Rude");

        Assert.That(
            result.ErrorKind,
            Is.EqualTo(ServiceErrorKind.NotFound),
            "a private video must not be reachable through its comments");
    }

    [Test]
    public async Task A_comment_that_is_already_down_cannot_be_reported()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var reporter = AddUser("reporter");
        var video = AddVideo(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        await _comments.RemoveAsync(comment.Id, author.Id);

        var result = await _service.ReportCommentAsync(comment.Id, reporter.Id, "Rude");

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.NotFound));
    }

    // --- The queue --------------------------------------------------------

    [Test]
    public async Task The_queue_describes_both_kinds_of_report()
    {
        var category = AddCategory();
        var author = AddUser("author", "The Author");
        var commenter = AddUser("commenter", "The Commenter");
        var reporter = AddUser("reporter", "The Reporter");
        var video = AddVideo(author.Id, category.Id, title: "The clip");
        var comment = await AddCommentAsync(video.Id, commenter.Id, "Rude words");

        await _service.ReportVideoAsync(video.Id, reporter.Id, "Bad video");
        await _service.ReportCommentAsync(comment.Id, reporter.Id, "Bad comment");

        var queue = await _service.GetQueueAsync(ReportStatus.Pending, new PageRequest());

        var aboutVideo = queue.Items.Single(r => r.IsAboutVideo);
        var aboutComment = queue.Items.Single(r => !r.IsAboutVideo);

        Assert.Multiple(() =>
        {
            Assert.That(queue.TotalCount, Is.EqualTo(2));
            Assert.That(aboutVideo.VideoTitle, Is.EqualTo("The clip"));
            Assert.That(aboutVideo.TargetAuthorDisplayName, Is.EqualTo("The Author"));
            Assert.That(aboutVideo.ReporterDisplayName, Is.EqualTo("The Reporter"));
            Assert.That(aboutComment.CommentText, Is.EqualTo("Rude words"));
            Assert.That(aboutComment.TargetAuthorDisplayName, Is.EqualTo("The Commenter"));
            Assert.That(aboutComment.CommentVideoId, Is.EqualTo(video.Id));
        });
    }

    [Test]
    public async Task The_queue_can_be_narrowed_to_one_state()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var first = AddUser("first");
        var second = AddUser("second");
        var admin = AddUser("admin");
        var video = AddVideo(author.Id, category.Id);
        var other = AddVideo(author.Id, category.Id, title: "Another");

        await _service.ReportVideoAsync(video.Id, first.Id, "One");
        await _service.ReportVideoAsync(other.Id, second.Id, "Two");
        await _service.RejectAsync(Db.Reports.First().Id, admin.Id);

        var pending = await _service.GetQueueAsync(ReportStatus.Pending, new PageRequest());
        var rejected = await _service.GetQueueAsync(ReportStatus.Rejected, new PageRequest());
        var all = await _service.GetQueueAsync(null, new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(pending.TotalCount, Is.EqualTo(1));
            Assert.That(rejected.TotalCount, Is.EqualTo(1));
            Assert.That(all.TotalCount, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task The_counts_follow_what_was_decided()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var reporter = AddUser("reporter");
        var admin = AddUser("admin");
        var video = AddVideo(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, reporter.Id, "One");
        var before = await _service.GetCountsAsync();

        await _service.AcceptAsync(Db.Reports.First().Id, admin.Id);
        var after = await _service.GetCountsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(before.Pending, Is.EqualTo(1));
            Assert.That(before.Accepted, Is.Zero);
            Assert.That(after.Pending, Is.Zero);
            Assert.That(after.Accepted, Is.EqualTo(1));
        });
    }

    // --- Resolving --------------------------------------------------------

    [Test]
    public async Task Accepting_a_video_report_takes_the_video_down_and_tells_the_author()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var reporter = AddUser("reporter");
        var admin = AddUser("admin");
        var video = AddVideo(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, reporter.Id, "Breaks the rules");
        var result = await _service.AcceptAsync(Db.Reports.Single().Id, admin.Id);

        var notification = Db.Notifications.Single();

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Videos.Single().Status, Is.EqualTo(VideoStatus.Removed));
            Assert.That(Db.Reports.Single().Status, Is.EqualTo(ReportStatus.Accepted));
            Assert.That(Db.Reports.Single().ResolvedAt, Is.Not.Null);
            Assert.That(notification.UserId, Is.EqualTo(author.Id));
            Assert.That(notification.Type, Is.EqualTo(NotificationType.VideoRemoved));
        });
    }

    [Test]
    public async Task Accepting_one_report_closes_the_others_about_the_same_video()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var first = AddUser("first");
        var second = AddUser("second");
        var admin = AddUser("admin");
        var video = AddVideo(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, first.Id, "One");
        await _service.ReportVideoAsync(video.Id, second.Id, "Two");

        await _service.AcceptAsync(Db.Reports.First().Id, admin.Id);

        Assert.Multiple(() =>
        {
            Assert.That(
                Db.Reports.Count(r => r.Status == ReportStatus.Accepted),
                Is.EqualTo(2),
                "one decision closes every open report about that video");
            Assert.That(Db.Reports.Count(r => r.Status == ReportStatus.Pending), Is.Zero);
        });
    }

    [Test]
    public async Task Accepting_a_comment_report_removes_the_comment_and_keeps_the_row()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var reporter = AddUser("reporter");
        var admin = AddUser("admin");
        var video = AddVideo(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        await _service.ReportCommentAsync(comment.Id, reporter.Id, "Rude");
        var result = await _service.AcceptAsync(Db.Reports.Single().Id, admin.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Comments.Single().IsRemoved, Is.True);
            Assert.That(Db.Comments.Count(), Is.EqualTo(1));
            Assert.That(Db.Reports.Single().Status, Is.EqualTo(ReportStatus.Accepted));
        });
    }

    [Test]
    public async Task Rejecting_a_report_leaves_the_video_alone()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var reporter = AddUser("reporter");
        var admin = AddUser("admin");
        var video = AddVideo(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, reporter.Id, "I do not like it");
        var result = await _service.RejectAsync(Db.Reports.Single().Id, admin.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Videos.Single().Status, Is.EqualTo(VideoStatus.Published));
            Assert.That(Db.Reports.Single().Status, Is.EqualTo(ReportStatus.Rejected));
            Assert.That(Db.Reports.Single().ResolvedAt, Is.Not.Null);
            Assert.That(Db.Notifications.Count(), Is.Zero, "nothing happened to tell anyone about");
        });
    }

    [Test]
    public async Task A_report_cannot_be_decided_twice()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var reporter = AddUser("reporter");
        var admin = AddUser("admin");
        var video = AddVideo(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, reporter.Id, "Something");
        var id = Db.Reports.Single().Id;

        await _service.RejectAsync(id, admin.Id);
        var again = await _service.AcceptAsync(id, admin.Id);

        Assert.Multiple(() =>
        {
            Assert.That(again.ErrorKind, Is.EqualTo(ServiceErrorKind.Conflict));
            Assert.That(Db.Reports.Single().Status, Is.EqualTo(ReportStatus.Rejected));
        });
    }

    [Test]
    public async Task Accepting_a_report_on_a_video_that_is_already_down_still_closes_it()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var reporter = AddUser("reporter");
        var admin = AddUser("admin");
        var video = AddVideo(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, reporter.Id, "Something");

        // Taken down by hand first, which resolves nothing that came later.
        var report = Db.Reports.Single();
        report.Status = ReportStatus.Pending;
        Db.Videos.Single().Status = VideoStatus.Removed;
        Db.SaveChanges();

        var result = await _service.AcceptAsync(report.Id, admin.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Reports.Single().Status, Is.EqualTo(ReportStatus.Accepted));
        });
    }

    [Test]
    public async Task Deciding_a_report_that_does_not_exist_is_NotFound()
    {
        var admin = AddUser("admin");

        var accepted = await _service.AcceptAsync(404, admin.Id);
        var rejected = await _service.RejectAsync(404, admin.Id);

        Assert.Multiple(() =>
        {
            Assert.That(accepted.ErrorKind, Is.EqualTo(ServiceErrorKind.NotFound));
            Assert.That(rejected.ErrorKind, Is.EqualTo(ServiceErrorKind.NotFound));
        });
    }
}
