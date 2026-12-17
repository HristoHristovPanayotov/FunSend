using FunSend.Data.Enums;
using FunSend.Services.Notifications;
using FunSend.Services.Social;
using FunSend.Services.Statistics;
using FunSend.Services.Videos;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace FunSend.IntegrationTests;

/// <summary>
/// Every read query of the service layer, executed by SQL Server.
///
/// This is the fixture that would have caught the two defects found by hand on
/// 13.12.2026: an aggregate nested in a subquery, which SQL Server refuses and
/// the in-memory provider accepts, and EF.Functions.Like, which the in-memory
/// provider cannot translate at all, so searching by title had never been
/// executed in a test before this file existed.
/// </summary>
[TestFixture]
public class ServiceQueryTests : SqlServerTestBase
{
    private TestStorage _storage = null!;
    private VideoService _videos = null!;
    private SocialService _social = null!;
    private StatisticsService _statistics = null!;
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
        _statistics = new StatisticsService(Db);
    }

    // --- The regression that started this fixture -------------------------

    [Test]
    public async Task The_profile_header_counts_likes_without_failing_on_SQL_Server()
    {
        var author = await AddUserAsync("The Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();

        var first = await AddVideoAsync(author.Id, category.Id, title: "One");
        var second = await AddVideoAsync(author.Id, category.Id, title: "Two");

        await AddLikeAsync(first.Id, viewer.Id);
        await AddLikeAsync(second.Id, viewer.Id);
        await AddFollowAsync(viewer.Id, author.Id);

        var result = await _social.GetProfileAsync(author.Id, viewer.Id);
        var profile = result.Value!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(profile.DisplayName, Is.EqualTo("The Author"));
            Assert.That(profile.VideoCount, Is.EqualTo(2));
            Assert.That(profile.FollowerCount, Is.EqualTo(1));
            Assert.That(profile.FollowingCount, Is.Zero);
            Assert.That(profile.TotalLikes, Is.EqualTo(2));
            Assert.That(profile.ViewerFollows, Is.True);
        });
    }

    [Test]
    public async Task The_profile_counts_only_that_authors_likes()
    {
        var author = await AddUserAsync("Author");
        var other = await AddUserAsync("Other author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();

        var mine = await AddVideoAsync(author.Id, category.Id);
        var theirs = await AddVideoAsync(other.Id, category.Id);

        await AddLikeAsync(mine.Id, viewer.Id);
        await AddLikeAsync(theirs.Id, viewer.Id);

        var result = await _social.GetProfileAsync(author.Id, viewer.Id);

        Assert.That(result.Value!.TotalLikes, Is.EqualTo(1));
    }

    [Test]
    public async Task Searching_by_a_word_in_the_title_runs_on_SQL_Server()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();

        await AddVideoAsync(author.Id, category.Id, title: "Skating in the rain");
        await AddVideoAsync(author.Id, category.Id, title: "Cooking a cake");
        await AddVideoAsync(
            author.Id,
            category.Id,
            title: "Nothing to do with it",
            description: "A clip about skating");

        var byTitle = await _videos.SearchAsync(
            "skating", null, null, author.Id, new PageRequest());

        Assert.That(byTitle.TotalCount, Is.EqualTo(2), "the title and the description both match");
    }

    [Test]
    public async Task Searching_is_not_case_sensitive()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();

        await AddVideoAsync(author.Id, category.Id, title: "Skating in the rain");

        var result = await _videos.SearchAsync(
            "SKATING", null, null, author.Id, new PageRequest());

        Assert.That(result.TotalCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Searching_finds_a_video_by_its_authors_name()
    {
        var wanted = await AddUserAsync("Mariya Petrova");
        var other = await AddUserAsync("Someone Else");
        var category = await AddCategoryAsync();

        await AddVideoAsync(wanted.Id, category.Id, title: "A clip with no name in it");
        await AddVideoAsync(other.Id, category.Id, title: "Another clip");

        var result = await _videos.SearchAsync(
            "petrova", null, null, wanted.Id, new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(result.TotalCount, Is.EqualTo(1));
            Assert.That(result.Items[0].AuthorDisplayName, Is.EqualTo("Mariya Petrova"));
        });
    }

    [Test]
    public async Task Search_stays_inside_what_the_viewer_may_see()
    {
        var author = await AddUserAsync("Author");
        var stranger = await AddUserAsync("Stranger");
        var category = await AddCategoryAsync();

        await AddVideoAsync(author.Id, category.Id, title: "Public skating");
        await AddVideoAsync(
            author.Id, category.Id, VideoVisibility.Private, title: "Private skating");

        var asStranger = await _videos.SearchAsync(
            "skating", null, null, stranger.Id, new PageRequest());

        var asAuthor = await _videos.SearchAsync(
            "skating", null, null, author.Id, new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(asStranger.TotalCount, Is.EqualTo(1));
            Assert.That(asAuthor.TotalCount, Is.EqualTo(2));
        });
    }

    // --- Statistics -------------------------------------------------------

    [Test]
    public async Task The_platform_statistics_run_and_count_correctly()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer");
        await AddUserAsync("Blocked", isBlocked: true);
        var category = await AddCategoryAsync();

        var video = await AddVideoAsync(author.Id, category.Id);
        await AddVideoAsync(author.Id, category.Id, status: VideoStatus.Removed);

        await AddLikeAsync(video.Id, viewer.Id);
        await AddViewAsync(video.Id, viewer.Id);
        await AddViewAsync(video.Id, userId: null);
        await AddViewAsync(video.Id, viewer.Id, DateTime.UtcNow.AddDays(-30));

        var stats = await _statistics.GetPlatformStatisticsAsync();

        Assert.Multiple(() =>
        {
            Assert.That(stats.UserCount, Is.EqualTo(3));
            Assert.That(stats.BlockedUserCount, Is.EqualTo(1));
            Assert.That(stats.VideoCount, Is.EqualTo(2));
            Assert.That(stats.RemovedVideoCount, Is.EqualTo(1));
            Assert.That(stats.LikeCount, Is.EqualTo(1));
            Assert.That(stats.ViewCount, Is.EqualTo(3));
            Assert.That(stats.ViewsLast7Days, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task The_most_active_authors_table_runs_on_SQL_Server()
    {
        var author = await AddUserAsync("Busy author");
        var quiet = await AddUserAsync("Quiet author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();

        var first = await AddVideoAsync(author.Id, category.Id);
        var second = await AddVideoAsync(author.Id, category.Id);
        await AddVideoAsync(quiet.Id, category.Id);

        await AddLikeAsync(first.Id, viewer.Id);
        await AddViewAsync(first.Id, viewer.Id);
        await AddViewAsync(second.Id, viewer.Id);

        var creators = await _statistics.GetMostActiveCreatorsAsync(new PageRequest());
        var busy = creators.Items.Single(c => c.UserId == author.Id);

        Assert.Multiple(() =>
        {
            Assert.That(creators.Items, Has.Count.EqualTo(2));
            Assert.That(busy.Videos, Is.EqualTo(2));
            Assert.That(busy.Views, Is.EqualTo(2));
            Assert.That(busy.Likes, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task The_statistics_of_one_author_run_on_SQL_Server()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();

        var video = await AddVideoAsync(author.Id, category.Id);
        await AddLikeAsync(video.Id, viewer.Id);
        await AddViewAsync(video.Id, viewer.Id);

        var result = await _statistics.GetCreatorStatisticsAsync(author.Id, author.Id);

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(result.Value!.Videos, Is.EqualTo(1));
            Assert.That(result.Value.Views, Is.EqualTo(1));
            Assert.That(result.Value.Likes, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task The_most_watched_table_runs_on_SQL_Server()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();

        var popular = await AddVideoAsync(author.Id, category.Id, title: "Popular");
        var quiet = await AddVideoAsync(author.Id, category.Id, title: "Quiet");

        await AddViewAsync(popular.Id, viewer.Id);
        await AddViewAsync(popular.Id, viewer.Id);
        await AddViewAsync(quiet.Id, viewer.Id);

        var mostWatched = await _statistics.GetMostWatchedAsync(new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(mostWatched.Items[0].Title, Is.EqualTo("Popular"));
            Assert.That(mostWatched.Items[0].Views, Is.EqualTo(2));
            Assert.That(mostWatched.Items[0].AuthorDisplayName, Is.EqualTo("Author"));
        });
    }

    [Test]
    public async Task Views_per_day_groups_by_date_on_SQL_Server()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id);

        await AddViewAsync(video.Id, viewer.Id);
        await AddViewAsync(video.Id, viewer.Id);
        await AddViewAsync(video.Id, viewer.Id, DateTime.UtcNow.AddDays(-2));

        var days = await _statistics.GetViewsPerDayAsync(7);

        Assert.Multiple(() =>
        {
            Assert.That(days, Has.Count.EqualTo(7));
            Assert.That(days.Sum(d => d.Views), Is.EqualTo(3));
            Assert.That(days[^1].Views, Is.EqualTo(2), "today");
        });
    }

    // --- Feeds and visibility --------------------------------------------

    [Test]
    public async Task The_feed_shows_a_guest_only_public_published_videos()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();

        await AddVideoAsync(author.Id, category.Id, title: "Public");
        await AddVideoAsync(author.Id, category.Id, VideoVisibility.FollowersOnly);
        await AddVideoAsync(author.Id, category.Id, VideoVisibility.Private);
        await AddVideoAsync(author.Id, category.Id, status: VideoStatus.Removed);

        var feed = await _videos.GetFeedAsync(null, new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(feed.TotalCount, Is.EqualTo(1));
            Assert.That(feed.Items[0].Title, Is.EqualTo("Public"));
        });
    }

    [Test]
    public async Task A_follower_sees_a_followers_only_video_and_a_stranger_does_not()
    {
        var author = await AddUserAsync("Author");
        var follower = await AddUserAsync("Follower");
        var stranger = await AddUserAsync("Stranger");
        var category = await AddCategoryAsync();

        await AddFollowAsync(follower.Id, author.Id);
        await AddVideoAsync(author.Id, category.Id, VideoVisibility.FollowersOnly);

        var asFollower = await _videos.GetFeedAsync(follower.Id, new PageRequest());
        var asStranger = await _videos.GetFeedAsync(stranger.Id, new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(asFollower.TotalCount, Is.EqualTo(1));
            Assert.That(asStranger.TotalCount, Is.Zero);
        });
    }

    [Test]
    public async Task An_administrator_sees_everything_in_the_feed()
    {
        var author = await AddUserAsync("Author");
        var admin = await AddUserAsync("Admin");
        var category = await AddCategoryAsync();

        await AddVideoAsync(author.Id, category.Id, VideoVisibility.Private);
        await AddVideoAsync(author.Id, category.Id, status: VideoStatus.Removed);

        var feed = await _videos.GetFeedAsync(admin.Id, new PageRequest(), isAdmin: true);

        Assert.That(feed.TotalCount, Is.EqualTo(2));
    }

    [Test]
    public async Task The_following_feed_runs_and_holds_only_followed_authors()
    {
        var followed = await AddUserAsync("Followed");
        var other = await AddUserAsync("Other");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();

        await AddFollowAsync(viewer.Id, followed.Id);
        await AddVideoAsync(followed.Id, category.Id, title: "Wanted");
        await AddVideoAsync(other.Id, category.Id, title: "Not wanted");

        var feed = await _videos.GetFollowingFeedAsync(viewer.Id, new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(feed.TotalCount, Is.EqualTo(1));
            Assert.That(feed.Items[0].Title, Is.EqualTo("Wanted"));
        });
    }

    [Test]
    public async Task The_feed_is_newest_first_and_paged()
    {
        var author = await AddUserAsync("Author");
        var category = await AddCategoryAsync();

        for (var i = 0; i < 5; i++)
        {
            await AddVideoAsync(
                author.Id,
                category.Id,
                title: $"Video {i}",
                createdAt: DateTime.UtcNow.AddMinutes(i));
        }

        var page = await _videos.GetFeedAsync(null, new PageRequest(1, 2));

        Assert.Multiple(() =>
        {
            Assert.That(page.TotalCount, Is.EqualTo(5));
            Assert.That(page.TotalPages, Is.EqualTo(3));
            Assert.That(page.Items[0].Title, Is.EqualTo("Video 4"));
            Assert.That(page.Items[1].Title, Is.EqualTo("Video 3"));
        });
    }

    [Test]
    public async Task The_card_carries_the_author_category_and_counts()
    {
        var author = await AddUserAsync("The Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync("Music");
        var video = await AddVideoAsync(author.Id, category.Id);

        await AddLikeAsync(video.Id, viewer.Id);

        var feed = await _videos.GetFeedAsync(null, new PageRequest());
        var card = feed.Items.Single();

        Assert.Multiple(() =>
        {
            Assert.That(card.AuthorDisplayName, Is.EqualTo("The Author"));
            Assert.That(card.CategoryName, Is.EqualTo("Music"));
            Assert.That(card.LikeCount, Is.EqualTo(1));
            Assert.That(card.CommentCount, Is.Zero);
        });
    }

    // --- Details ----------------------------------------------------------

    [Test]
    public async Task The_details_projection_runs_with_every_subquery_it_holds()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync("Music");
        var video = await AddVideoAsync(author.Id, category.Id, description: "A description");

        await AddLikeAsync(video.Id, viewer.Id);
        await AddViewAsync(video.Id, viewer.Id);
        await AddFollowAsync(viewer.Id, author.Id);

        Db.SavedVideos.Add(new Data.Entities.SavedVideo
        {
            VideoId = video.Id,
            UserId = viewer.Id,
            CreatedAt = DateTime.UtcNow
        });
        await Db.SaveChangesAsync();

        var result = await _videos.GetDetailsAsync(video.Id, viewer.Id);
        var details = result.Value!;

        Assert.Multiple(() =>
        {
            Assert.That(result.Succeeded, Is.True, result.FirstError);
            Assert.That(details.AuthorDisplayName, Is.EqualTo("Author"));
            Assert.That(details.CategoryName, Is.EqualTo("Music"));
            Assert.That(details.LikeCount, Is.EqualTo(1));
            Assert.That(details.ViewCount, Is.EqualTo(1));
            Assert.That(details.LikedByViewer, Is.True);
            Assert.That(details.SavedByViewer, Is.True);
            Assert.That(details.ViewerFollowsAuthor, Is.True);
            Assert.That(details.ViewerCanDelete, Is.False);
        });
    }

    [Test]
    public async Task Details_of_a_private_video_are_NotFound_for_a_stranger()
    {
        var author = await AddUserAsync("Author");
        var stranger = await AddUserAsync("Stranger");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id, VideoVisibility.Private);

        var result = await _videos.GetDetailsAsync(video.Id, stranger.Id);

        Assert.That(result.ErrorKind, Is.EqualTo(Services.Common.ServiceErrorKind.NotFound));
    }

    // --- Saved videos and notifications -----------------------------------

    [Test]
    public async Task The_saved_list_runs_and_is_newest_save_first()
    {
        var author = await AddUserAsync("Author");
        var viewer = await AddUserAsync("Viewer");
        var category = await AddCategoryAsync();

        var first = await AddVideoAsync(author.Id, category.Id, title: "Saved first");
        var second = await AddVideoAsync(author.Id, category.Id, title: "Saved second");

        Db.SavedVideos.AddRange(
            new Data.Entities.SavedVideo
            {
                VideoId = first.Id,
                UserId = viewer.Id,
                CreatedAt = DateTime.UtcNow.AddMinutes(-5)
            },
            new Data.Entities.SavedVideo
            {
                VideoId = second.Id,
                UserId = viewer.Id,
                CreatedAt = DateTime.UtcNow
            });

        await Db.SaveChangesAsync();

        var saved = await _social.GetSavedAsync(viewer.Id, new PageRequest());

        Assert.Multiple(() =>
        {
            Assert.That(saved.TotalCount, Is.EqualTo(2));
            Assert.That(saved.Items[0].Title, Is.EqualTo("Saved second"));
        });
    }

    [Test]
    public async Task The_notification_list_runs_with_its_actor_and_video_joins()
    {
        var author = await AddUserAsync("Author");
        var actor = await AddUserAsync("The Actor");
        var category = await AddCategoryAsync();
        var video = await AddVideoAsync(author.Id, category.Id, title: "The video");

        await _notifications.NotifyAsync(
            author.Id,
            NotificationType.VideoLiked,
            "The Actor liked your video.",
            actor.Id,
            video.Id);

        var list = await _notifications.GetForUserAsync(author.Id, new PageRequest());
        var item = list.Items.Single();

        Assert.Multiple(() =>
        {
            Assert.That(item.ActorDisplayName, Is.EqualTo("The Actor"));
            Assert.That(item.VideoTitle, Is.EqualTo("The video"));
            Assert.That(item.IsRead, Is.False);
        });
    }
}
