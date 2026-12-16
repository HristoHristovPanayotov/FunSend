using FunSend.Data.Entities;
using FunSend.Data.Enums;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FunSend.IntegrationTests;

/// <summary>
/// The schema promises of Chapter 2, checked against the database that makes
/// them. None of this can be tested with the in-memory provider: it has no
/// check constraints, no unique indexes and no delete behaviour.
/// </summary>
[TestFixture]
public class SchemaConstraintTests : SqlServerTestBase
{
    [Test]
    public async Task The_migration_creates_every_table()
    {
        var tables = await Db.Database
            .SqlQuery<string>($"SELECT TABLE_NAME AS Value FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_TYPE = 'BASE TABLE'")
            .ToListAsync();

        Assert.That(tables, Is.SupersetOf(new[]
        {
            "AspNetUsers", "AspNetRoles", "AspNetUserRoles",
            "Categories", "Videos", "Comments", "Likes", "SavedVideos",
            "Follows", "Hashtags", "VideoHashtags", "VideoViews",
            "Notifications", "Reports"
        }));
    }

    // --- Check constraints ------------------------------------------------

    [Test]
    public async Task A_video_with_a_duration_of_zero_is_refused_by_the_database()
    {
        var user = await AddUserAsync("Author");
        var category = await AddCategoryAsync();

        Db.Videos.Add(new Video
        {
            Title = "Bad duration",
            StoredFileName = "x.mp4",
            FileSizeBytes = 100,
            DurationSeconds = 0,
            UserId = user.Id,
            CategoryId = category.Id
        });

        var ex = Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());

        Assert.That(
            ex!.GetBaseException().Message,
            Does.Contain("CK_Videos_DurationSeconds_Positive"));
    }

    [Test]
    public async Task A_video_with_a_file_size_of_zero_is_refused_by_the_database()
    {
        var user = await AddUserAsync("Author");
        var category = await AddCategoryAsync();

        Db.Videos.Add(new Video
        {
            Title = "Bad size",
            StoredFileName = "x.mp4",
            FileSizeBytes = 0,
            DurationSeconds = 10,
            UserId = user.Id,
            CategoryId = category.Id
        });

        var ex = Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());

        Assert.That(
            ex!.GetBaseException().Message,
            Does.Contain("CK_Videos_FileSizeBytes_Positive"));
    }

    [Test]
    public async Task Following_yourself_is_refused_by_the_database()
    {
        var user = await AddUserAsync("Author");

        Db.Follows.Add(new Follow
        {
            FollowerId = user.Id,
            FollowingId = user.Id,
            CreatedAt = DateTime.UtcNow
        });

        var ex = Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());

        Assert.That(ex!.GetBaseException().Message, Does.Contain("CK_Follows_NoSelfFollow"));
    }

    [Test]
    public async Task A_report_that_targets_nothing_is_refused_by_the_database()
    {
        var user = await AddUserAsync("Reporter");

        Db.Reports.Add(new Report
        {
            Reason = "Nothing in particular",
            ReporterId = user.Id,
            Status = ReportStatus.Pending,
            CreatedAt = DateTime.UtcNow
        });

        var ex = Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());

        Assert.That(ex!.GetBaseException().Message, Does.Contain("CK_Reports_ExactlyOneTarget"));
    }

    [Test]
    public async Task A_report_that_targets_both_a_video_and_a_comment_is_refused()
    {
        var user = await AddUserAsync("Reporter");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(user.Id, category.Id);

        var comment = new Comment
        {
            Text = "A comment",
            VideoId = video.Id,
            UserId = user.Id,
            CreatedAt = DateTime.UtcNow
        };

        Db.Comments.Add(comment);
        await Db.SaveChangesAsync();

        Db.Reports.Add(new Report
        {
            Reason = "Both at once",
            ReporterId = user.Id,
            VideoId = video.Id,
            CommentId = comment.Id,
            Status = ReportStatus.Pending,
            CreatedAt = DateTime.UtcNow
        });

        var ex = Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());

        Assert.That(ex!.GetBaseException().Message, Does.Contain("CK_Reports_ExactlyOneTarget"));
    }

    // --- Unique indexes and composite keys --------------------------------

    [Test]
    public async Task Two_categories_cannot_share_a_name()
    {
        await AddCategoryAsync("Music");

        Db.Categories.Add(new Category { Name = "Music" });

        var ex = Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());

        Assert.That(ex!.GetBaseException(), Is.TypeOf<SqlException>());
    }

    [Test]
    public async Task Two_hashtags_cannot_share_a_name()
    {
        Db.Hashtags.Add(new Hashtag { Name = "skate" });
        await Db.SaveChangesAsync();

        Db.Hashtags.Add(new Hashtag { Name = "skate" });

        Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());
    }

    [Test]
    public async Task The_same_user_cannot_like_the_same_video_twice()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        await AddLikeAsync(video.Id, viewer.Id);

        Db.ChangeTracker.Clear();
        Db.Likes.Add(new Like
        {
            VideoId = video.Id,
            UserId = viewer.Id,
            CreatedAt = DateTime.UtcNow
        });

        Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());
    }

    [Test]
    public async Task The_same_user_cannot_follow_the_same_author_twice()
    {
        var author = await AddUserAsync("Author");
        var follower = await AddUserAsync("Follower");

        await AddFollowAsync(follower.Id, author.Id);

        Db.ChangeTracker.Clear();
        Db.Follows.Add(new Follow
        {
            FollowerId = follower.Id,
            FollowingId = author.Id,
            CreatedAt = DateTime.UtcNow
        });

        Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());
    }

    // --- Delete behaviour -------------------------------------------------

    [Test]
    public async Task A_user_with_videos_cannot_be_deleted_by_the_database()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        await AddVideoAsync(author.Id, category.Id);

        // The change tracker has to be cleared first. While the video is
        // tracked, EF severs the relationship itself and sends
        // UPDATE Videos SET UserId = NULL, which the NOT NULL column rejects
        // before the foreign key is ever consulted. Untracked, the only
        // statement sent is the DELETE, so it is SQL Server that refuses it.
        Db.ChangeTracker.Clear();
        var reloaded = await Db.Users.SingleAsync(u => u.Id == author.Id);
        Db.Users.Remove(reloaded);

        var ex = Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());

        Assert.That(
            ex!.GetBaseException().Message,
            Does.Contain("FK_Videos_AspNetUsers_UserId"),
            "the design says every foreign key to a user is NO ACTION");
    }

    [Test]
    public async Task A_tracked_video_also_stops_its_author_being_deleted()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        await AddVideoAsync(author.Id, category.Id);

        // The same attempt with the video tracked. It fails too, but through
        // the required column rather than the foreign key, and it is worth
        // knowing that both roads are closed.
        Db.Users.Remove(author);

        var ex = Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());

        Assert.Multiple(() =>
        {
            Assert.That(ex!.GetBaseException().Message, Does.Contain("NULL"));
            Assert.That(ex.GetBaseException().Message, Does.Contain("Videos"));
        });
    }

    [Test]
    public async Task Deleting_a_video_takes_its_likes_comments_views_and_tags_with_it()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        await AddLikeAsync(video.Id, viewer.Id);
        await AddViewAsync(video.Id, viewer.Id);

        var hashtag = new Hashtag { Name = "skate" };
        Db.Hashtags.Add(hashtag);
        Db.Comments.Add(new Comment
        {
            Text = "Nice",
            VideoId = video.Id,
            UserId = viewer.Id,
            CreatedAt = DateTime.UtcNow
        });
        await Db.SaveChangesAsync();

        Db.VideoHashtags.Add(new VideoHashtag { VideoId = video.Id, HashtagId = hashtag.Id });
        await Db.SaveChangesAsync();

        Db.ChangeTracker.Clear();
        Db.Videos.Remove(await Db.Videos.SingleAsync(v => v.Id == video.Id));
        await Db.SaveChangesAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(await Db.Likes.CountAsync(), Is.Zero, "likes");
            Assert.That(await Db.Comments.CountAsync(), Is.Zero, "comments");
            Assert.That(await Db.VideoViews.CountAsync(), Is.Zero, "views");
            Assert.That(await Db.VideoHashtags.CountAsync(), Is.Zero, "tag links");
            Assert.That(await Db.Hashtags.CountAsync(), Is.EqualTo(1), "the tag itself stays");
            Assert.That(await Db.Users.CountAsync(), Is.EqualTo(2), "the users stay");
        });
    }

    // --- Column limits ----------------------------------------------------

    [Test]
    public async Task A_display_name_longer_than_the_column_is_refused()
    {
        var user = await AddUserAsync("Author");

        user.DisplayName = new string('x', ApplicationUser.DisplayNameMaxLength + 1);

        Assert.ThrowsAsync<DbUpdateException>(() => Db.SaveChangesAsync());
    }

    [Test]
    public async Task A_guest_view_is_stored_with_no_user()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        await AddViewAsync(video.Id, userId: null);

        var stored = await Db.VideoViews.SingleAsync();

        Assert.That(stored.UserId, Is.Null);
    }
}
