using System.Text;
using FunSend.Data.Enums;
using FunSend.Services.Common;
using FunSend.Services.Notifications;
using FunSend.Services.Profiles;
using FunSend.Services.Social;
using FunSend.Services.Videos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FunSend.IntegrationTests;

/// <summary>
/// The write paths against a real database, where the unique indexes, the
/// composite keys and the foreign keys are enforced for real. Upload is the
/// interesting one: it inserts a video, reuses existing hashtags and creates
/// the missing ones, all in one SaveChanges against a unique index on the tag
/// name.
/// </summary>
[TestFixture]
public class ServiceWriteTests : SqlServerTestBase
{
    private TestStorage _storage = null!;
    private VideoService _videos = null!;
    private SocialService _social = null!;
    private ProfileService _profiles = null!;
    private NotificationService _notifications = null!;

    [SetUp]
    public void SetUpServices()
    {
        _storage = new TestStorage();
        _notifications = new NotificationService(Db);

        _videos = new VideoService(
            Db,
            _storage,
            new VideoUploadValidator(Options.Create(new VideoUploadLimits())),
            new VideoDurationReader(),
            _notifications,
            NullLogger<VideoService>.Instance);

        _social = new SocialService(Db, _notifications);

        _profiles = new ProfileService(
            Db,
            _storage,
            Options.Create(new AvatarUploadLimits()),
            NullLogger<ProfileService>.Instance);
    }

    private static VideoUploadRequest Upload(
        string userId,
        int categoryId,
        string? hashtags = null,
        VideoVisibility visibility = VideoVisibility.Public,
        string title = "My clip")
        => new()
        {
            UserId = userId,
            Title = title,
            Description = "A description",
            CategoryId = categoryId,
            Visibility = visibility,
            FileName = "clip.mp4",
            ContentType = "video/mp4",
            SizeBytes = 4096,
            DurationSeconds = 30,
            Content = new MemoryStream(Encoding.UTF8.GetBytes("pretend video")),
            HashtagsRaw = hashtags
        };

    // --- Upload -----------------------------------------------------------

    [Test]
    public async Task An_upload_writes_the_row_and_the_file()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();

        var result = await _videos.UploadAsync(Upload(author.Id, category.Id));

        var stored = await Db.Videos.SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(stored.Id, Is.EqualTo(result.Value));
            Assert.That(_storage.Files, Has.Count.EqualTo(1));
            Assert.That(_storage.Files.Keys.Single(), Is.EqualTo(stored.StoredFileName));
        });
    }

    [Test]
    public async Task An_upload_creates_its_hashtags()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();

        await _videos.UploadAsync(Upload(author.Id, category.Id, "skate, Rain, #sun"));

        var names = await Db.Hashtags.Select(h => h.Name).OrderBy(n => n).ToListAsync();
        var links = await Db.VideoHashtags.CountAsync();

        Assert.Multiple(() =>
        {
            Assert.That(names, Is.EqualTo(new[] { "rain", "skate", "sun" }));
            Assert.That(links, Is.EqualTo(3));
        });
    }

    [Test]
    public async Task A_second_upload_reuses_a_hashtag_instead_of_breaking_the_unique_index()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();

        await _videos.UploadAsync(Upload(author.Id, category.Id, "skate, rain"));
        var second = await _videos.UploadAsync(Upload(author.Id, category.Id, "#SKATE, sun"));

        Assert.Multiple(async () =>
        {
            Assert.That(second.Succeeded, Is.True, second.FirstError);
            Assert.That(await Db.Hashtags.CountAsync(), Is.EqualTo(3), "skate must exist once");
            Assert.That(await Db.VideoHashtags.CountAsync(), Is.EqualTo(4));
        });
    }

    [Test]
    public async Task An_upload_by_a_blocked_user_is_refused_and_writes_nothing()
    {
        var author = await AddUserAsync("Blocked author", isBlocked: true);
        var category = await AddCategoryAsync();

        var result = await _videos.UploadAsync(Upload(author.Id, category.Id));

        Assert.Multiple(async () =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Forbidden));
            Assert.That(await Db.Videos.CountAsync(), Is.Zero);
            Assert.That(_storage.Files, Is.Empty);
        });
    }

    [Test]
    public async Task An_upload_into_a_category_that_does_not_exist_is_refused()
    {
        var author = await AddUserAsync("Author");

        var result = await _videos.UploadAsync(Upload(author.Id, categoryId: 987654));

        Assert.Multiple(async () =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(await Db.Videos.CountAsync(), Is.Zero);
        });
    }

    // --- Likes, follows, views -------------------------------------------

    [Test]
    public async Task A_like_is_stored_once_and_taken_back_on_the_second_call()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var first = await _videos.ToggleLikeAsync(video.Id, viewer.Id);
        var afterFirst = await Db.Likes.CountAsync();

        var second = await _videos.ToggleLikeAsync(video.Id, viewer.Id);

        Assert.Multiple(async () =>
        {
            Assert.That(first.Value!.LikedByViewer, Is.True);
            Assert.That(afterFirst, Is.EqualTo(1));
            Assert.That(second.Value!.LikedByViewer, Is.False);
            Assert.That(await Db.Likes.CountAsync(), Is.Zero);
        });
    }

    [Test]
    public async Task A_like_notifies_the_author_in_the_database()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer One");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id, title: "The clip");

        await _videos.ToggleLikeAsync(video.Id, viewer.Id);

        var notification = await Db.Notifications.SingleAsync();

        Assert.Multiple(() =>
        {
            Assert.That(notification.UserId, Is.EqualTo(author.Id));
            Assert.That(notification.ActorId, Is.EqualTo(viewer.Id));
            Assert.That(notification.Type, Is.EqualTo(NotificationType.VideoLiked));
            Assert.That(notification.Message, Does.Contain("Viewer One"));
        });
    }

    [Test]
    public async Task Following_is_stored_and_notifies_once()
    {
        var author = await AddUserAsync("Author");
        var follower = await AddUserAsync("Follower");

        var first = await _social.ToggleFollowAsync(follower.Id, author.Id);
        var second = await _social.ToggleFollowAsync(follower.Id, author.Id);
        var third = await _social.ToggleFollowAsync(follower.Id, author.Id);

        Assert.Multiple(async () =>
        {
            Assert.That(first.Value!.ViewerFollows, Is.True);
            Assert.That(second.Value!.ViewerFollows, Is.False);
            Assert.That(third.Value!.ViewerFollows, Is.True);
            Assert.That(await Db.Follows.CountAsync(), Is.EqualTo(1));
            Assert.That(
                await Db.Notifications.CountAsync(),
                Is.EqualTo(2),
                "a notification for each time the follow was made, none for unfollowing");
        });
    }

    [Test]
    public async Task Following_yourself_is_refused_before_the_check_constraint_is_reached()
    {
        var user = await AddUserAsync("Author");

        var result = await _social.ToggleFollowAsync(user.Id, user.Id);

        Assert.Multiple(async () =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Validation));
            Assert.That(await Db.Follows.CountAsync(), Is.Zero);
        });
    }

    [Test]
    public async Task A_guest_view_is_recorded()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var result = await _videos.RecordViewAsync(video.Id, viewerId: null);

        Assert.Multiple(async () =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That((await Db.VideoViews.SingleAsync()).UserId, Is.Null);
        });
    }

    // --- Delete and moderation -------------------------------------------

    [Test]
    public async Task Deleting_a_video_clears_the_reports_that_point_at_it()
    {
        var author = await AddUserAsync("Author");
        var reporter = await AddUserAsync("Reporter");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var comment = new Data.Entities.Comment
        {
            Text = "A comment",
            VideoId = video.Id,
            UserId = reporter.Id,
            CreatedAt = DateTime.UtcNow
        };

        Db.Comments.Add(comment);
        await Db.SaveChangesAsync();

        Db.Reports.AddRange(
            new Data.Entities.Report
            {
                Reason = "About the video",
                VideoId = video.Id,
                ReporterId = reporter.Id,
                CreatedAt = DateTime.UtcNow
            },
            new Data.Entities.Report
            {
                Reason = "About the comment",
                CommentId = comment.Id,
                ReporterId = reporter.Id,
                CreatedAt = DateTime.UtcNow
            });

        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var result = await _videos.DeleteAsync(video.Id, author.Id);

        Assert.Multiple(async () =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(await Db.Videos.CountAsync(), Is.Zero);
            Assert.That(await Db.Reports.CountAsync(), Is.Zero, "both reports go");
            Assert.That(await Db.Comments.CountAsync(), Is.Zero);
            Assert.That(_storage.Deleted, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task A_stranger_cannot_delete_the_video_and_nothing_changes()
    {
        var author = await AddUserAsync("Author");
        var stranger = await AddUserAsync("Stranger");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        var result = await _videos.DeleteAsync(video.Id, stranger.Id);

        Assert.Multiple(async () =>
        {
            Assert.That(result.ErrorKind, Is.EqualTo(ServiceErrorKind.Forbidden));
            Assert.That(await Db.Videos.CountAsync(), Is.EqualTo(1));
            Assert.That(_storage.Deleted, Is.Empty);
        });
    }

    [Test]
    public async Task Moderation_marks_the_video_removed_and_resolves_its_reports()
    {
        var author = await AddUserAsync("Author");
        var admin = await AddUserAsync("Admin");
        var reporter = await AddUserAsync("Reporter");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id, title: "The clip");

        Db.Reports.Add(new Data.Entities.Report
        {
            Reason = "Breaks the rules",
            VideoId = video.Id,
            ReporterId = reporter.Id,
            Status = ReportStatus.Pending,
            CreatedAt = DateTime.UtcNow
        });

        await Db.SaveChangesAsync();
        Db.ChangeTracker.Clear();

        var result = await _videos.RemoveByModeratorAsync(video.Id, admin.Id, "Breaks the rules");

        Assert.Multiple(async () =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That((await Db.Videos.SingleAsync()).Status, Is.EqualTo(VideoStatus.Removed));
            Assert.That(
                (await Db.Reports.SingleAsync()).Status,
                Is.EqualTo(ReportStatus.Accepted));
            Assert.That(
                (await Db.Notifications.SingleAsync()).Type,
                Is.EqualTo(NotificationType.VideoRemoved));
        });
    }

    // --- Profile ----------------------------------------------------------

    [Test]
    public async Task The_profile_is_saved_with_its_picture()
    {
        var user = await AddUserAsync("Old Name");

        var result = await _profiles.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "New Name",
            Bio = "About me",
            Avatar = new AvatarUpload(
                "face.jpg",
                "image/jpeg",
                1024,
                // Real JPEG signature: the service checks the bytes, not the name.
                new MemoryStream(
                [
                    0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01,
                    .. Encoding.UTF8.GetBytes(" padding after the header")
                ]))
        });

        Db.ChangeTracker.Clear();
        var stored = await Db.Users.SingleAsync(u => u.Id == user.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(stored.DisplayName, Is.EqualTo("New Name"));
            Assert.That(stored.Bio, Is.EqualTo("About me"));
            Assert.That(stored.AvatarFileName, Is.Not.Null);
            Assert.That(_storage.Files.ContainsKey(stored.AvatarFileName!), Is.True);
        });
    }

    [Test]
    public async Task A_display_name_at_the_column_limit_is_accepted()
    {
        var user = await AddUserAsync("Author");
        var name = new string('x', Data.Entities.ApplicationUser.DisplayNameMaxLength);

        var result = await _profiles.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = name
        });

        Assert.Multiple(async () =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That((await Db.Users.SingleAsync(u => u.Id == user.Id)).DisplayName, Has.Length
                .EqualTo(Data.Entities.ApplicationUser.DisplayNameMaxLength));
        });
    }

    [Test]
    public async Task A_biography_at_the_column_limit_is_accepted()
    {
        var user = await AddUserAsync("Author");

        var result = await _profiles.UpdateAsync(new ProfileUpdateRequest
        {
            UserId = user.Id,
            DisplayName = "Author",
            Bio = new string('y', Data.Entities.ApplicationUser.BioMaxLength)
        });

        Assert.That(result.Succeeded, Is.True, result.FirstError);
    }
}
