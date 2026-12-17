using FunSend.Data.Entities;
using FunSend.Data.Enums;
using FunSend.Services.Comments;
using FunSend.Services.Notifications;
using FunSend.Services.Reports;
using FunSend.Services.Videos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FunSend.IntegrationTests;

/// <summary>
/// The report queue against SQL Server. Reports are the one table with a
/// check constraint on which column may be filled, and the queue's rows join
/// through two optional relations at once, so the projection is worth running
/// where it will really run.
/// </summary>
[TestFixture]
public class ReportQueueTests : SqlServerTestBase
{
    private ReportService _service = null!;
    private CommentService _comments = null!;

    [SetUp]
    public void SetUpServices()
    {
        var notifications = new NotificationService(Db);

        var videos = new VideoService(
            Db,
            new TestStorage(),
            new VideoUploadValidator(Options.Create(new VideoUploadLimits())),
            new VideoDurationReader(),
            notifications,
            NullLogger<VideoService>.Instance);

        _comments = new CommentService(Db, notifications, NullLogger<CommentService>.Instance);

        _service = new ReportService(Db, videos, _comments, NullLogger<ReportService>.Instance);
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

    [Test]
    public async Task A_video_report_satisfies_the_one_target_constraint()
    {
        var author = await AddUserAsync("Author");
        var reporter = await AddUserAsync("Reporter");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var result = await _service.ReportVideoAsync(video.Id, reporter.Id, "Breaks the rules");

        var stored = await Db.Reports.SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(stored.VideoId, Is.EqualTo(video.Id));
            Assert.That(stored.CommentId, Is.Null);
        });
    }

    [Test]
    public async Task A_comment_report_satisfies_the_one_target_constraint()
    {
        var author = await AddUserAsync("Author");
        var commenter = await AddUserAsync("Commenter");
        var reporter = await AddUserAsync("Reporter");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        var result = await _service.ReportCommentAsync(comment.Id, reporter.Id, "Rude");

        var stored = await Db.Reports.SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(stored.CommentId, Is.EqualTo(comment.Id));
            Assert.That(stored.VideoId, Is.Null);
        });
    }

    [Test]
    public async Task The_queue_projection_runs_for_both_kinds_at_once()
    {
        var author = await AddUserAsync("The Author");
        var commenter = await AddUserAsync("The Commenter");
        var reporter = await AddUserAsync("The Reporter");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id, title: "The clip");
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
            Assert.That(aboutVideo.TargetAlreadyRemoved, Is.False);
            Assert.That(aboutComment.CommentText, Is.EqualTo("Rude words"));
            Assert.That(aboutComment.TargetAuthorDisplayName, Is.EqualTo("The Commenter"));
            Assert.That(aboutComment.CommentVideoId, Is.EqualTo(video.Id));
            Assert.That(aboutComment.ReporterDisplayName, Is.EqualTo("The Reporter"));
        });
    }

    [Test]
    public async Task The_counts_run_on_SQL_Server()
    {
        var author = await AddUserAsync("Author");
        var reporter = await AddUserAsync("Reporter");
        var admin = await AddUserAsync("Admin");
        var category = await AddCategoryAsync();
        var first = await AddVideoAsync(author.Id, category.Id);
        var second = await AddVideoAsync(author.Id, category.Id, title: "Another");

        await _service.ReportVideoAsync(first.Id, reporter.Id, "One");
        await _service.ReportVideoAsync(second.Id, reporter.Id, "Two");

        var pendingId = await Db.Reports
            .Where(r => r.VideoId == second.Id)
            .Select(r => r.Id)
            .SingleAsync();

        await _service.RejectAsync(pendingId, admin.Id);

        var counts = await _service.GetCountsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(counts.Pending, Is.EqualTo(1));
            Assert.That(counts.Rejected, Is.EqualTo(1));
            Assert.That(counts.Accepted, Is.Zero);
        });
    }

    [Test]
    public async Task Accepting_a_video_report_takes_the_video_down_in_the_database()
    {
        var author = await AddUserAsync("Author");
        var reporter = await AddUserAsync("Reporter");
        var admin = await AddUserAsync("Admin");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, reporter.Id, "Breaks the rules");
        Db.ChangeTracker.Clear();

        var reportId = await Db.Reports.Select(r => r.Id).SingleAsync();
        var result = await _service.AcceptAsync(reportId, admin.Id);

        Db.ChangeTracker.Clear();

        Assert.Multiple(async () =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That((await Db.Videos.SingleAsync()).Status, Is.EqualTo(VideoStatus.Removed));
            Assert.That((await Db.Reports.SingleAsync()).Status, Is.EqualTo(ReportStatus.Accepted));
            Assert.That((await Db.Reports.SingleAsync()).ResolvedAt, Is.Not.Null);
            Assert.That(
                (await Db.Notifications.SingleAsync()).Type,
                Is.EqualTo(NotificationType.VideoRemoved));
        });
    }

    [Test]
    public async Task Accepting_a_comment_report_removes_the_comment_in_the_database()
    {
        var author = await AddUserAsync("Author");
        var commenter = await AddUserAsync("Commenter");
        var reporter = await AddUserAsync("Reporter");
        var admin = await AddUserAsync("Admin");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        await _service.ReportCommentAsync(comment.Id, reporter.Id, "Rude");
        Db.ChangeTracker.Clear();

        var reportId = await Db.Reports.Select(r => r.Id).SingleAsync();
        var result = await _service.AcceptAsync(reportId, admin.Id);

        Db.ChangeTracker.Clear();

        Assert.Multiple(async () =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That((await Db.Comments.SingleAsync()).IsRemoved, Is.True);
            Assert.That((await Db.Reports.SingleAsync()).Status, Is.EqualTo(ReportStatus.Accepted));
        });
    }

    [Test]
    public async Task One_decision_closes_every_open_report_on_that_video()
    {
        var author = await AddUserAsync("Author");
        var first = await AddUserAsync("First");
        var second = await AddUserAsync("Second");
        var admin = await AddUserAsync("Admin");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        await _service.ReportVideoAsync(video.Id, first.Id, "One");
        await _service.ReportVideoAsync(video.Id, second.Id, "Two");
        Db.ChangeTracker.Clear();

        var reportId = await Db.Reports.Select(r => r.Id).FirstAsync();
        await _service.AcceptAsync(reportId, admin.Id);

        Db.ChangeTracker.Clear();

        Assert.Multiple(async () =>
        {
            Assert.That(
                await Db.Reports.CountAsync(r => r.Status == ReportStatus.Accepted),
                Is.EqualTo(2));
            Assert.That(await Db.Reports.CountAsync(r => r.Status == ReportStatus.Pending), Is.Zero);
        });
    }

    [Test]
    public async Task A_decided_report_records_which_moderator_decided_it()
    {
        var author = await AddUserAsync("Author");
        var reporter = await AddUserAsync("Reporter");
        var admin = await AddUserAsync("The Moderator");
        var category = await AddCategoryAsync();
        var accepted = await AddVideoAsync(author.Id, category.Id);
        var rejected = await AddVideoAsync(author.Id, category.Id, title: "Another");

        await _service.ReportVideoAsync(accepted.Id, reporter.Id, "Take it down");
        await _service.ReportVideoAsync(rejected.Id, reporter.Id, "I do not like it");
        Db.ChangeTracker.Clear();

        var acceptedId = await Db.Reports
            .Where(r => r.VideoId == accepted.Id).Select(r => r.Id).SingleAsync();

        var rejectedId = await Db.Reports
            .Where(r => r.VideoId == rejected.Id).Select(r => r.Id).SingleAsync();

        await _service.AcceptAsync(acceptedId, admin.Id);
        await _service.RejectAsync(rejectedId, admin.Id);
        Db.ChangeTracker.Clear();

        var queue = await _service.GetQueueAsync(null, new PageRequest());

        Assert.Multiple(async () =>
        {
            Assert.That(
                await Db.Reports.CountAsync(r => r.ResolvedById == admin.Id),
                Is.EqualTo(2),
                "both decisions carry the moderator");
            Assert.That(
                queue.Items.Select(r => r.ResolvedByDisplayName),
                Is.All.EqualTo("The Moderator"));
        });
    }

    [Test]
    public async Task Deleting_a_reported_video_clears_its_reports()
    {
        var author = await AddUserAsync("Author");
        var reporter = await AddUserAsync("Reporter");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, reporter.Id);

        await _service.ReportVideoAsync(video.Id, reporter.Id, "About the video");

        // A comment report as well, because reports point at comments with
        // NO ACTION and the delete has to clear those by hand.
        var otherCommenter = await AddUserAsync("Other");
        var otherComment = await AddCommentAsync(video.Id, otherCommenter.Id);
        await _service.ReportCommentAsync(otherComment.Id, reporter.Id, "About the comment");

        Db.ChangeTracker.Clear();

        var videos = new VideoService(
            Db,
            new TestStorage(),
            new VideoUploadValidator(Options.Create(new VideoUploadLimits())),
            new VideoDurationReader(),
            new NotificationService(Db),
            NullLogger<VideoService>.Instance);

        var result = await videos.DeleteAsync(video.Id, author.Id);

        Assert.Multiple(async () =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(await Db.Reports.CountAsync(), Is.Zero);
            Assert.That(await Db.Comments.CountAsync(), Is.Zero);
            Assert.That(await Db.Videos.CountAsync(), Is.Zero);
        });
    }
}
