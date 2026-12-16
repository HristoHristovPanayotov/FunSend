using FunSend.Data.Entities;
using FunSend.Data.Enums;
using FunSend.Services.Comments;
using FunSend.Services.Common;
using FunSend.Services.Videos;
using Microsoft.Extensions.Logging.Abstractions;

namespace FunSend.Tests.Comments;

[TestFixture]
public class CommentServiceTests : DatabaseTestBase
{
    private CommentService _service = null!;

    [SetUp]
    public void SetUpService()
        => _service = new CommentService(
            Db,
            BuildNotifications(),
            NullLogger<CommentService>.Instance);

    private async Task<Comment> AddCommentAsync(
        int videoId,
        string userId,
        string text = "A comment",
        bool isRemoved = false)
    {
        var comment = new Comment
        {
            Text = text,
            VideoId = videoId,
            UserId = userId,
            IsRemoved = isRemoved,
            CreatedAt = DateTime.UtcNow
        };

        Db.Comments.Add(comment);
        await Db.SaveChangesAsync();

        return comment;
    }

    // --- Writing ----------------------------------------------------------

    [Test]
    public async Task A_comment_is_stored_trimmed()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var viewer = AddUser("viewer");
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.AddAsync(video.Id, viewer.Id, "  Nice clip  ");

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Comments.Single().Text, Is.EqualTo("Nice clip"));
        });
    }

    [Test]
    public async Task A_comment_notifies_the_author_of_the_video()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var viewer = AddUser("viewer", "Viewer One");
        var video = AddVideo(author.Id, category.Id, title: "The clip");

        await _service.AddAsync(video.Id, viewer.Id, "Nice");

        var notification = Db.Notifications.Single();

        Assert.Multiple(() =>
        {
            Assert.That(notification.UserId, Is.EqualTo(author.Id));
            Assert.That(notification.Type, Is.EqualTo(NotificationType.VideoCommented));
            Assert.That(notification.Message, Does.Contain("Viewer One"));
            Assert.That(notification.VideoId, Is.EqualTo(video.Id));
        });
    }

    [Test]
    public async Task Commenting_on_your_own_video_notifies_nobody()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var video = AddVideo(author.Id, category.Id);

        await _service.AddAsync(video.Id, author.Id, "A note to myself");

        Assert.That(Db.Notifications.Count(), Is.Zero);
    }

    [TestCase("")]
    [TestCase("   ")]
    public async Task An_empty_comment_is_refused(string text)
    {
        var category = AddCategory();
        var author = AddUser("author");
        var viewer = AddUser("viewer");
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.AddAsync(video.Id, viewer.Id, text);

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(Db.Comments.Count(), Is.Zero);
        });
    }

    [Test]
    public async Task A_comment_longer_than_the_column_is_refused()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var viewer = AddUser("viewer");
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.AddAsync(
            video.Id,
            viewer.Id,
            new string('x', Comment.TextMaxLength + 1));

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(Db.Comments.Count(), Is.Zero);
        });
    }

    [Test]
    public async Task A_comment_of_exactly_the_column_length_is_accepted()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var viewer = AddUser("viewer");
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.AddAsync(
            video.Id,
            viewer.Id,
            new string('x', Comment.TextMaxLength));

        Assert.That(result.Succeeded, Is.True, result.FirstError);
    }

    [Test]
    public async Task A_blocked_user_cannot_comment()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var blocked = AddUser("blocked", isBlocked: true);
        var video = AddVideo(author.Id, category.Id);

        var result = await _service.AddAsync(video.Id, blocked.Id, "Let me in");

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Forbidden));
            Assert.That(Db.Comments.Count(), Is.Zero);
        });
    }

    [Test]
    public async Task A_private_video_of_somebody_else_cannot_be_commented_on()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var stranger = AddUser("stranger");
        var video = AddVideo(author.Id, category.Id, VideoVisibility.Private);

        var result = await _service.AddAsync(video.Id, stranger.Id, "Nice");

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.NotFound));
    }

    [Test]
    public async Task A_video_that_was_taken_down_cannot_be_commented_on()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var video = AddVideo(author.Id, category.Id, status: VideoStatus.Removed);

        var result = await _service.AddAsync(video.Id, author.Id, "Still here?");

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Conflict));
            Assert.That(Db.Comments.Count(), Is.Zero);
        });
    }

    // --- Reading ----------------------------------------------------------

    [Test]
    public async Task The_comments_come_back_oldest_first()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var viewer = AddUser("viewer");
        var video = AddVideo(author.Id, category.Id);

        var first = await AddCommentAsync(video.Id, viewer.Id, "First");
        first.CreatedAt = DateTime.UtcNow.AddMinutes(-5);
        await Db.SaveChangesAsync();
        await AddCommentAsync(video.Id, viewer.Id, "Second");

        var result = await _service.GetForVideoAsync(video.Id, viewer.Id, new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(result.Value!.Items[0].Text, Is.EqualTo("First"));
            Assert.That(result.Value.Items[1].Text, Is.EqualTo("Second"));
        });
    }

    [Test]
    public async Task A_comment_that_was_taken_down_is_hidden_from_ordinary_users()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var viewer = AddUser("viewer");
        var video = AddVideo(author.Id, category.Id);

        await AddCommentAsync(video.Id, viewer.Id, "Visible");
        await AddCommentAsync(video.Id, viewer.Id, "Taken down", isRemoved: true);

        var asViewer = await _service.GetForVideoAsync(video.Id, viewer.Id, new PageRequest());
        var asAdmin = await _service.GetForVideoAsync(
            video.Id, author.Id, new PageRequest(), isAdmin: true);

        Assert.Multiple(() =>
        {
            Assert.That(asViewer.Value!.TotalCount, Is.EqualTo(1));
            Assert.That(asAdmin.Value!.TotalCount, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task The_comments_of_a_video_the_viewer_may_not_see_are_NotFound()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var stranger = AddUser("stranger");
        var video = AddVideo(author.Id, category.Id, VideoVisibility.Private);

        var result = await _service.GetForVideoAsync(video.Id, stranger.Id, new PageRequest());

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.NotFound));
    }

    [Test]
    public async Task Each_comment_says_whether_the_viewer_may_remove_it()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var stranger = AddUser("stranger");
        var video = AddVideo(author.Id, category.Id);

        await AddCommentAsync(video.Id, commenter.Id);

        var asCommenter = await _service.GetForVideoAsync(video.Id, commenter.Id, new PageRequest());
        var asVideoAuthor = await _service.GetForVideoAsync(video.Id, author.Id, new PageRequest());
        var asStranger = await _service.GetForVideoAsync(video.Id, stranger.Id, new PageRequest());
        var asGuest = await _service.GetForVideoAsync(video.Id, null, new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(asCommenter.Value!.Items[0].ViewerCanRemove, Is.True, "its own author");
            Assert.That(asVideoAuthor.Value!.Items[0].ViewerCanRemove, Is.True, "the video author");
            Assert.That(asStranger.Value!.Items[0].ViewerCanRemove, Is.False, "a stranger");
            Assert.That(asGuest.Value!.Items[0].ViewerCanRemove, Is.False, "a guest");
        });
    }

    // --- Removing ---------------------------------------------------------

    [Test]
    public async Task The_person_who_wrote_it_can_remove_their_comment()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var video = AddVideo(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        var result = await _service.RemoveAsync(comment.Id, commenter.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Comments.Single().IsRemoved, Is.True);
            Assert.That(Db.Comments.Count(), Is.EqualTo(1), "the row is kept for the record");
        });
    }

    [Test]
    public async Task The_author_of_the_video_can_remove_a_comment_under_it()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var video = AddVideo(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        var result = await _service.RemoveAsync(comment.Id, author.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(Db.Comments.Single().IsRemoved, Is.True);
        });
    }

    [Test]
    public async Task An_administrator_can_remove_any_comment()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var admin = AddUser("admin");
        var video = AddVideo(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        var result = await _service.RemoveAsync(comment.Id, admin.Id, isAdmin: true);

        Assert.That(result.Succeeded, Is.True, result.FirstError);
    }

    [Test]
    public async Task A_stranger_cannot_remove_somebody_elses_comment()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var stranger = AddUser("stranger");
        var video = AddVideo(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        var result = await _service.RemoveAsync(comment.Id, stranger.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Forbidden));
            Assert.That(Db.Comments.Single().IsRemoved, Is.False);
        });
    }

    [Test]
    public async Task Removing_a_comment_that_does_not_exist_is_NotFound()
    {
        var user = AddUser("user");

        var result = await _service.RemoveAsync(404, user.Id);

        Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.NotFound));
    }

    [Test]
    public async Task Removing_a_comment_twice_changes_nothing_the_second_time()
    {
        var category = AddCategory();
        var author = AddUser("author");
        var commenter = AddUser("commenter");
        var video = AddVideo(author.Id, category.Id);
        var comment = await AddCommentAsync(video.Id, commenter.Id);

        await _service.RemoveAsync(comment.Id, commenter.Id);
        var second = await _service.RemoveAsync(comment.Id, commenter.Id);

        Assert.That(second.Succeeded, Is.True, second.FirstError);
    }
}
