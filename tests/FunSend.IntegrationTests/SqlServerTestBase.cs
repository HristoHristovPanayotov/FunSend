using FunSend.Data;
using FunSend.Data.Entities;
using FunSend.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace FunSend.IntegrationTests;

/// <summary>
/// A context on the run's real database, with the tables emptied before each
/// test so counting queries see only their own rows.
/// </summary>
public abstract class SqlServerTestBase
{
    protected FunSendDbContext Db { get; private set; } = null!;

    [SetUp]
    public async Task SetUpDatabaseAsync()
    {
        if (SqlServerFixture.ConnectionString is null)
        {
            Assert.Ignore(SqlServerFixture.SkipReason ?? "No SQL Server available.");
        }

        Db = SqlServerFixture.CreateContext(SqlServerFixture.ConnectionString!);
        await ClearAsync();
    }

    [TearDown]
    public async Task TearDownDatabaseAsync()
    {
        if (Db is not null)
        {
            await Db.DisposeAsync();
        }
    }

    /// <summary>
    /// Empties the tables, children first, so the foreign keys allow it. The
    /// roles created by the migration are left alone; nothing here depends on
    /// them.
    /// </summary>
    private async Task ClearAsync()
    {
        await Db.Database.ExecuteSqlRawAsync(
            """
            DELETE FROM [Reports];
            DELETE FROM [Notifications];
            DELETE FROM [VideoViews];
            DELETE FROM [VideoHashtags];
            DELETE FROM [Hashtags];
            DELETE FROM [SavedVideos];
            DELETE FROM [Likes];
            DELETE FROM [Comments];
            DELETE FROM [Follows];
            DELETE FROM [Videos];
            DELETE FROM [Categories];
            DELETE FROM [AspNetUserRoles];
            DELETE FROM [AspNetUsers];
            """);

        Db.ChangeTracker.Clear();
    }

    // --- Builders ---------------------------------------------------------

    protected async Task<ApplicationUser> AddUserAsync(
        string displayName,
        bool isBlocked = false)
    {
        var id = Guid.NewGuid().ToString();

        var user = new ApplicationUser
        {
            Id = id,
            UserName = $"{id}@funsend.test",
            NormalizedUserName = $"{id}@FUNSEND.TEST",
            Email = $"{id}@funsend.test",
            NormalizedEmail = $"{id}@FUNSEND.TEST",
            SecurityStamp = Guid.NewGuid().ToString(),
            DisplayName = displayName,
            IsBlocked = isBlocked,
            CreatedAt = DateTime.UtcNow
        };

        Db.Users.Add(user);
        await Db.SaveChangesAsync();

        return user;
    }

    /// <summary>
    /// A category with this name, reused when it is already there. The web
    /// application seeds the standard categories when its host starts, which
    /// happens part way through a run, so creating one blindly collides with
    /// the unique index depending on the order tests ran in.
    /// </summary>
    protected async Task<Category> AddCategoryAsync(string name = "Comedy")
    {
        var existing = await Db.Categories.FirstOrDefaultAsync(c => c.Name == name);

        if (existing is not null)
        {
            return existing;
        }

        var category = new Category { Name = name };

        Db.Categories.Add(category);
        await Db.SaveChangesAsync();

        return category;
    }

    protected async Task<Video> AddVideoAsync(
        string userId,
        int categoryId,
        VideoVisibility visibility = VideoVisibility.Public,
        VideoStatus status = VideoStatus.Published,
        string title = "A video",
        string? description = null,
        DateTime? createdAt = null)
    {
        var video = new Video
        {
            Title = title,
            Description = description,
            StoredFileName = $"{Guid.NewGuid():N}.mp4",
            FileSizeBytes = 4096,
            DurationSeconds = 30,
            Visibility = visibility,
            Status = status,
            UserId = userId,
            CategoryId = categoryId,
            CreatedAt = createdAt ?? DateTime.UtcNow
        };

        Db.Videos.Add(video);
        await Db.SaveChangesAsync();

        return video;
    }

    protected async Task AddFollowAsync(string followerId, string followingId)
    {
        Db.Follows.Add(new Follow
        {
            FollowerId = followerId,
            FollowingId = followingId,
            CreatedAt = DateTime.UtcNow
        });

        await Db.SaveChangesAsync();
    }

    protected async Task AddLikeAsync(int videoId, string userId)
    {
        Db.Likes.Add(new Like
        {
            VideoId = videoId,
            UserId = userId,
            CreatedAt = DateTime.UtcNow
        });

        await Db.SaveChangesAsync();
    }

    protected async Task AddViewAsync(int videoId, string? userId = null, DateTime? viewedAt = null)
    {
        Db.VideoViews.Add(new VideoView
        {
            VideoId = videoId,
            UserId = userId,
            ViewedAt = viewedAt ?? DateTime.UtcNow
        });

        await Db.SaveChangesAsync();
    }
}
